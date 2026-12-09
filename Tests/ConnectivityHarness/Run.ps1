param(
    [Parameter(Mandatory = $true)][string]$AssemblyPath,
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [string]$ManifestPath,
    [string]$ComponentsPath,
    [switch]$EnableModeTests,
    [ValidateRange(60, 7200)][int]$TimeoutSeconds = 1800
)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitProcess) { throw 'Network smoke requires Windows x64 PowerShell.' }
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$AssemblyPath = (Resolve-Path -LiteralPath $AssemblyPath).Path
if ([IO.Path]::GetFileName($AssemblyPath) -ine 'Netch.dll' -or [Reflection.AssemblyName]::GetAssemblyName($AssemblyPath).Name -ne 'Netch') {
    throw 'AssemblyPath must identify the common isolated Netch.dll.'
}
if (![IO.Path]::IsPathRooted($OutputPath)) { throw 'OutputPath must be absolute.' }
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath $OutputPath) { throw 'OutputPath must be new; existing evidence is never overwritten.' }
if ($ManifestPath) {
    $ManifestPath = (Resolve-Path -LiteralPath $ManifestPath).Path
    if ($ManifestPath.StartsWith($repoRoot.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Keep dedicated node credentials in a manifest outside the repository.'
    }
}
if ($ComponentsPath) { $ComponentsPath = (Resolve-Path -LiteralPath $ComponentsPath).Path }
$runId = [Guid]::NewGuid().ToString('N')
$buildRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-network-smoke-' + $runId)
$sandbox = (Join-Path $buildRoot 'sandbox') + [IO.Path]::DirectorySeparatorChar
$probe = (Join-Path $buildRoot 'probe') + [IO.Path]::DirectorySeparatorChar
$offline = Join-Path $buildRoot 'offline-source'
New-Item -ItemType Directory -Path $OutputPath, $sandbox, $probe, $offline | Out-Null
$sha = (Get-FileHash -LiteralPath $AssemblyPath -Algorithm SHA256).Hash
$manifestHash = if ($ManifestPath) { (Get-FileHash -LiteralPath $ManifestPath -Algorithm SHA256).Hash } else { $null }
$summaryPath = Join-Path $OutputPath 'summary.json'
$report = [ordered]@{
    schemaVersion = 1; runId = $runId; status = 'fail'
    startedUtc = [DateTime]::UtcNow.ToString('o'); completedUtc = $null
    assemblyPath = $AssemblyPath; assemblySha256 = $sha; loadedAssemblySha256 = $null
    outputPath = $OutputPath; startupPath = $sandbox; manifestSha256 = $manifestHash
    modeTestsEnabled = [bool]$EnableModeTests; expectedNodeTypes = 0; expectedSupportedCells = 0
    checks = @(); limitations = @(); error = $null
}
$report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $summaryPath -Encoding UTF8
Write-Output "Network smoke evidence: $OutputPath"
Write-Output "Network smoke sandbox: $sandbox"
$process = $null
$job = $null
$started = $false
$baseline = $false
$failure = $null
$exitCode = 1
$environmentScript = Join-Path $PSScriptRoot 'ModeEnvironment.ps1'
$statePath = Join-Path $OutputPath 'mode-state.json'
$elevated = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

try {
    $dotnet = (Get-Command dotnet.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    Write-Output "Network smoke .NET host: $dotnet"
    foreach ($target in @(
        @{ Project = 'Netch.ConnectivityHarness.csproj'; Obj = 'harness-obj'; Out = $sandbox; Log = 'build.log' },
        @{ Project = 'ProbeClient\ProbeClient.csproj'; Obj = 'probe-obj'; Out = $probe; Log = 'probe-build.log' }
    )) {
        $obj = (Join-Path $buildRoot $target.Obj) + [IO.Path]::DirectorySeparatorChar
        & $dotnet build (Join-Path $PSScriptRoot $target.Project) -c Release `
            "-p:NetchAssemblyPath=$AssemblyPath" "-p:BaseIntermediateOutputPath=$obj" `
            "-p:MSBuildProjectExtensionsPath=$obj" "-p:OutputPath=$($target.Out)" `
            '-p:EnableDefaultItems=false' '-p:NuGetAudit=false' --source $offline -v:quiet `
            *> (Join-Path $OutputPath $target.Log)
        if ($LASTEXITCODE -ne 0) { throw "Network smoke host build failed; see $($target.Log)." }
    }
    Get-ChildItem -LiteralPath (Split-Path -Parent $AssemblyPath) -Filter '*.dll' -File | Where-Object { $_.Name -notin @('hostfxr.dll', 'hostpolicy.dll') } | ForEach-Object {
        $destination = Join-Path $sandbox $_.Name
        if (!(Test-Path -LiteralPath $destination)) { Copy-Item -LiteralPath $_.FullName -Destination $destination }
    }
    if ((Get-FileHash -LiteralPath (Join-Path $sandbox 'Netch.dll') -Algorithm SHA256).Hash -cne $sha) { throw 'Sandbox assembly does not match the common build.' }
    $probeExe = Join-Path $probe 'Netch.ConnectivityProbe.exe'
    if (!(Test-Path -LiteralPath $probeExe -PathType Leaf)) { throw 'Standalone probe executable is missing.' }
    $unmatched = Join-Path $probe 'unmatched'
    New-Item -ItemType Directory -Path $unmatched | Out-Null
    Get-ChildItem -LiteralPath $probe -File | Copy-Item -Destination $unmatched

    $bin = Join-Path $sandbox 'bin'
    $temp = Join-Path $buildRoot 'temp'
    $profile = Join-Path $buildRoot 'profile'
    New-Item -ItemType Directory -Path $bin, $temp, $profile | Out-Null
    $versions = Import-PowerShellDataFile (Join-Path $repoRoot 'Other\versions.psd1')
    $coreRoot = if ($ComponentsPath) { $ComponentsPath } else { Join-Path $repoRoot 'Other\release' }
    $componentHashes = @()
    foreach ($core in @('Xray', 'SingBox', 'Mihomo')) {
        foreach ($name in $versions[$core].ArtifactSHA256.Keys) {
            $source = Join-Path $coreRoot $name
            if (!(Test-Path -LiteralPath $source -PathType Leaf) -or
                (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ine $versions[$core].ArtifactSHA256[$name]) {
                throw "Missing or mismatched pinned network component: $name"
            }
            Copy-Item -LiteralPath $source -Destination (Join-Path $bin $name)
            $componentHashes += [ordered]@{ name = $name; sha256 = (Get-FileHash -LiteralPath (Join-Path $bin $name) -Algorithm SHA256).Hash }
        }
    }
    foreach ($entry in @(
        @{ Name = 'nfapi.dll'; Default = 'Redirector\bin\Release\nfapi.dll' },
        @{ Name = 'Redirector.bin'; Default = 'Redirector\bin\Release\Redirector.bin' },
        @{ Name = 'RouteHelper.bin'; Default = 'RouteHelper\bin\Release\RouteHelper.bin' },
        @{ Name = 'nfdriver.sys'; Default = 'Storage\nfdriver.sys' },
        @{ Name = 'wintun.dll'; Default = 'Other\release\wintun.dll' },
        @{ Name = 'tun2socks-windows-amd64-v3.exe'; Default = 'Storage\tun2socks-windows-amd64-v3.exe' }
    )) {
        $source = if ($ComponentsPath) { Join-Path $ComponentsPath $entry.Name } else { Join-Path $repoRoot $entry.Default }
        if (Test-Path -LiteralPath $source -PathType Leaf) {
            Copy-Item -LiteralPath $source -Destination (Join-Path $bin $entry.Name)
            $componentHashes += [ordered]@{ name = $entry.Name; sha256 = (Get-FileHash -LiteralPath (Join-Path $bin $entry.Name) -Algorithm SHA256).Hash }
        }
    }
    $componentHashes | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $OutputPath 'components.json') -Encoding UTF8
    [ordered]@{
        runId = $runId; outputPath = $OutputPath; assemblyPath = $AssemblyPath; assemblySha256 = $sha
        manifestPath = $(if ($ManifestPath) { $ManifestPath } else { $null }); manifestSha256 = $manifestHash; enableModeTests = [bool]$EnableModeTests
        probeExecutable = $probeExe
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $sandbox '.network-smoke-sandbox.json') -Encoding UTF8
    Copy-Item -LiteralPath $environmentScript -Destination (Join-Path $sandbox 'ModeEnvironment.ps1')

    if (!('NetchSmokeJob' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public sealed class NetchSmokeJob : IDisposable {
    [StructLayout(LayoutKind.Sequential)] struct Limits { public long ProcessTime, JobTime; public uint Flags; public UIntPtr Min, Max; public uint Active; public UIntPtr Affinity; public uint Priority, Scheduling; }
    [StructLayout(LayoutKind.Sequential)] struct Counters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
    [StructLayout(LayoutKind.Sequential)] struct Extended { public Limits Limits; public Counters IO; public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob; }
    [StructLayout(LayoutKind.Sequential)] struct Accounting { public long User, Kernel, PeriodUser, PeriodKernel; public uint Faults, Total, Active, Terminated; }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern IntPtr CreateJobObject(IntPtr attributes, string name);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool SetInformationJobObject(IntPtr job, int kind, ref Extended value, int length);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool QueryInformationJobObject(IntPtr job, int kind, out Accounting value, int length, IntPtr returned);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool TerminateJobObject(IntPtr job, uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    IntPtr handle;
    public NetchSmokeJob() {
        handle=CreateJobObject(IntPtr.Zero, null);
        if(handle==IntPtr.Zero) throw new Win32Exception();
        Extended limits=new Extended(); limits.Limits.Flags=0x2000;
        if(!SetInformationJobObject(handle, 9, ref limits, Marshal.SizeOf(typeof(Extended)))) { CloseHandle(handle); handle=IntPtr.Zero; throw new Win32Exception(); }
    }
    public void Add(IntPtr process) { if(!AssignProcessToJobObject(handle,process)) throw new Win32Exception(); }
    public uint ActiveCount { get { Accounting info; if(!QueryInformationJobObject(handle,1,out info,Marshal.SizeOf(typeof(Accounting)),IntPtr.Zero)) throw new Win32Exception(); return info.Active; } }
    public bool StopAndWait(int milliseconds) {
        if(handle==IntPtr.Zero) return true;
        if(ActiveCount>0 && !TerminateJobObject(handle,1)) throw new Win32Exception();
        var timer=System.Diagnostics.Stopwatch.StartNew();
        while(ActiveCount>0 && timer.ElapsedMilliseconds<milliseconds) System.Threading.Thread.Sleep(25);
        return ActiveCount==0;
    }
    public void Dispose() { if(handle!=IntPtr.Zero) { CloseHandle(handle); handle=IntPtr.Zero; } }
}
'@
    }
    $job = New-Object NetchSmokeJob
    if ($EnableModeTests -and $elevated) {
        & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $environmentScript -Action Snapshot -StatePath $statePath -RunId $runId `
            *> (Join-Path $OutputPath 'mode-snapshot.log')
        if ($LASTEXITCODE -ne 0) { throw 'Mode environment snapshot failed; no worker was started.' }
        $baseline = $true
    }
    $workerExe = Join-Path $sandbox 'Netch.ConnectivityHarness.exe'
    if (!(Test-Path -LiteralPath $workerExe -PathType Leaf)) { throw 'Isolated network worker apphost is missing.' }
    $process = New-Object Diagnostics.Process
    $process.StartInfo.FileName = $workerExe
    $process.StartInfo.Arguments = '--output "' + $OutputPath.TrimEnd('\') + '"'
    $process.StartInfo.WorkingDirectory = $sandbox
    $process.StartInfo.UseShellExecute = $false
    $process.StartInfo.CreateNoWindow = $true
    $process.StartInfo.RedirectStandardOutput = $true
    $process.StartInfo.RedirectStandardError = $true
    $environment = $process.StartInfo.EnvironmentVariables
    $environment.Clear()
    foreach ($name in @('SystemRoot', 'SystemDrive', 'WINDIR', 'ProgramFiles', 'ProgramW6432', 'ComSpec')) {
        $value = [Environment]::GetEnvironmentVariable($name)
        if ($value) { $environment[$name] = $value }
    }
    $environment['PATH'] = [Environment]::SystemDirectory
    $environment['DOTNET_ROOT_X64'] = Split-Path -Parent $dotnet
    foreach ($name in @('TEMP', 'TMP')) { $environment[$name] = $temp }
    foreach ($name in @('HOME', 'USERPROFILE', 'APPDATA', 'LOCALAPPDATA')) { $environment[$name] = $profile }
    $started = $process.Start()
    if (!$started) { throw 'Network worker did not start.' }
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $job.Add($process.Handle)
    [IO.File]::WriteAllText((Join-Path $sandbox '.network-smoke-parent-ready'), $runId)
    if (!$process.WaitForExit($TimeoutSeconds * 1000)) { throw "Network smoke timed out after $TimeoutSeconds seconds." }
    $exitCode = $process.ExitCode
    if (![Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($stdout, $stderr), 5000)) { throw 'Network worker output did not close.' }
    [IO.File]::WriteAllText((Join-Path $OutputPath 'stdout.log'), $stdout.Result)
    [IO.File]::WriteAllText((Join-Path $OutputPath 'stderr.log'), $stderr.Result)
    $report = Get-Content -LiteralPath $summaryPath -Raw | ConvertFrom-Json
    $cells = @($report.checks | Where-Object { $_.name -eq 'node-connectivity' -and $_.status -ne 'notApplicable' })
    $modes = @($report.checks | Where-Object { $_.name -in @('application-proxy', 'tun') })
    if ($report.assemblySha256 -cne $sha -or $report.loadedAssemblySha256 -cne $sha -or
        (Get-FileHash -LiteralPath $AssemblyPath -Algorithm SHA256).Hash -cne $sha) { throw 'Network smoke common assembly provenance mismatch.' }
    if ($report.error) { throw $report.error }
    $expectedPairs = @(
        'VMess/Xray','Shadowsocks/Xray','SOCKS/Xray','VLESS/Xray','Trojan/Xray','Hysteria2/Xray','WireGuard/Xray','HTTP/Xray','MASQUE/Xray',
        'VMess/Singbox','Shadowsocks/Singbox','SOCKS/Singbox','VLESS/Singbox','Trojan/Singbox','Hysteria2/Singbox','WireGuard/Singbox','HTTP/Singbox','Anytls/Singbox','TUIC/Singbox','Naive/Singbox','Snell/Singbox','OpenVPN/Singbox','OpenConnect/Singbox',
        'VMess/Mihomo','Shadowsocks/Mihomo','SOCKS/Mihomo','VLESS/Mihomo','Trojan/Mihomo','Hysteria2/Mihomo','WireGuard/Mihomo','HTTP/Mihomo','Anytls/Mihomo','TUIC/Mihomo','Snell/Mihomo','ShadowsocksR/Mihomo','Mihomo/Mihomo'
    )
    $actualPairs = @($cells | ForEach-Object { $_.nodeType + '/' + $_.core })
    $modePairs = @('application-proxy/Xray','application-proxy/Singbox','application-proxy/Mihomo','tun/Xray','tun/Singbox','tun/Mihomo')
    $actualModePairs = @($modes | ForEach-Object { $_.name + '/' + $_.core })
    $actualPairsKey = (@($actualPairs | Sort-Object -Unique) -join '|')
    $expectedPairsKey = (@($expectedPairs | Sort-Object -Unique) -join '|')
    $actualModePairsKey = (@($actualModePairs | Sort-Object -Unique) -join '|')
    $modePairsKey = (@($modePairs | Sort-Object -Unique) -join '|')
    $invalidStatuses = @($cells | Where-Object { $_.status -notin @('pass', 'fail', 'skipped') }).Count +
        @($modes | Where-Object { $_.status -notin @('pass', 'fail', 'skipped') }).Count
    $hasSkipped = @($cells | Where-Object status -eq 'skipped').Count + @($modes | Where-Object status -eq 'skipped').Count -gt 0
    $hasFailures = @($cells | Where-Object status -eq 'fail').Count + @($modes | Where-Object status -eq 'fail').Count -gt 0
    $statusMismatch = ($report.status -eq 'pass' -and ($hasSkipped -or $hasFailures)) -or
        ($report.status -eq 'partial' -and (!$hasSkipped -or $hasFailures)) -or
        ($report.status -eq 'fail' -and !$hasFailures)
    $exitMismatch = ($report.status -eq 'pass' -and $exitCode -ne 0) -or
        ($report.status -eq 'partial' -and $exitCode -ne 2) -or ($report.status -eq 'fail' -and $exitCode -ne 1)
    if ($report.expectedNodeTypes -ne 17 -or $report.expectedSupportedCells -ne 36 -or $cells.Count -ne 36 -or
        $actualPairsKey -cne $expectedPairsKey -or
        $modes.Count -ne 6 -or $actualModePairsKey -cne $modePairsKey -or
        $invalidStatuses -gt 0 -or $statusMismatch -or $exitMismatch) {
        throw 'Network smoke evidence does not include the exact 36-cell matrix, six mode checks and valid status reduction.'
    }
    if ($hasFailures) { throw 'One or more network connectivity or mode checks failed; see the complete network/summary.json report.' }
    if ($report.status -eq 'partial') { $exitCode = 2 }
} catch {
    $failure = $_.Exception.Message
    Write-Warning $failure
} finally {
    $workerStopped = $true
    if ($job) {
        try {
            if ($started -and $process.HasExited -and $job.ActiveCount -gt 0 -and !$failure) { $failure = 'Network worker left child processes running.' }
            $workerStopped = $job.StopAndWait(10000)
            if (!$workerStopped) { $failure = 'Network worker job did not become empty; system recovery was withheld.' }
        } catch { $workerStopped = $false; $failure = 'Network worker process cleanup failed.' }
        finally { $job.Dispose() }
    }
    if ($process) {
        try {
            if ($started -and !$process.HasExited) {
                & taskkill.exe /PID $process.Id /T /F *> (Join-Path $OutputPath 'timeout.log')
                $null = $process.WaitForExit(5000)
            }
            foreach ($entry in @(@{ Name = 'stdout.log'; Task = $stdout }, @{ Name = 'stderr.log'; Task = $stderr })) {
                if ($entry.Task -and $entry.Task.IsCompleted -and !$entry.Task.IsFaulted) {
                    [IO.File]::WriteAllText((Join-Path $OutputPath $entry.Name), $entry.Task.Result)
                }
            }
        } finally { $process.Dispose() }
    }
    if ($baseline -and $workerStopped) {
        & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $environmentScript -Action Recover -StatePath $statePath -RunId $runId -WorkerStopped `
            *> (Join-Path $OutputPath 'mode-recovery.log')
        if ($LASTEXITCODE -ne 0) { $failure = 'Owned mode route recovery failed; inspect mode-recovery.log.' }
        & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $environmentScript -Action Verify -StatePath $statePath -RunId $runId `
            *> (Join-Path $OutputPath 'mode-verification.log')
        if ($LASTEXITCODE -ne 0) { $failure = 'Mode environment differs from baseline; inspect mode-verification.log.' }
    }
    if (Test-Path -LiteralPath $summaryPath) { $report = Get-Content -LiteralPath $summaryPath -Raw | ConvertFrom-Json }
    if ($failure) { $report.status = 'fail'; $report.error = $failure; $exitCode = 1 }
    $report.completedUtc = [DateTime]::UtcNow.ToString('o')
    $report | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $summaryPath -Encoding UTF8
    Write-Output "$($report.status.ToUpperInvariant()): $summaryPath"
}
exit $exitCode
