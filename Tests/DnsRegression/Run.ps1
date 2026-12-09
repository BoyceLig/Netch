<#
.SYNOPSIS
Runs subscription DNS regressions against the prebuilt Netch assembly.
.DESCRIPTION
A loopback UDP DNS responder supplies controlled answers; nothing is forwarded to
another server. Core checks only validate generated configuration with the pinned
Xray and sing-box executables copied into a fresh sandbox. No adapter, route,
firewall or user process is touched, and no remote node is contacted.
.EXAMPLE
powershell -NoProfile -File Tests/DnsRegression/Run.ps1 -NetchAssemblyPath <isolated Netch.dll>
#>
param(
    [string]$NetchAssemblyPath
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$manifest = Import-PowerShellDataFile -LiteralPath (Join-Path $repoRoot 'Other\versions.psd1')
$buildRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-dns-regression-' + [Guid]::NewGuid().ToString('N'))
$testsObj = (Join-Path $buildRoot 'tests-obj') + [IO.Path]::DirectorySeparatorChar
$testsOut = (Join-Path $buildRoot 'sandbox') + [IO.Path]::DirectorySeparatorChar
$offlineSource = Join-Path $buildRoot 'offline-source'
New-Item -ItemType Directory -Path $buildRoot, $offlineSource | Out-Null
Write-Output "Build and test artifacts: $buildRoot"

if ([string]::IsNullOrWhiteSpace($NetchAssemblyPath)) { throw 'Supply the isolated Netch.dll built by Tests/Run.ps1.' }
if (!(Test-Path -LiteralPath $NetchAssemblyPath -PathType Leaf)) { throw "Netch assembly does not exist: $NetchAssemblyPath" }
$NetchAssemblyPath = (Resolve-Path -LiteralPath $NetchAssemblyPath).Path
if ([IO.Path]::GetFileName($NetchAssemblyPath) -cne 'Netch.dll' -or
    [Reflection.AssemblyName]::GetAssemblyName($NetchAssemblyPath).Name -cne 'Netch') {
    throw 'NetchAssemblyPath must identify the exact prebuilt Netch.dll file.'
}
$assemblyHash = (Get-FileHash -LiteralPath $NetchAssemblyPath -Algorithm SHA256).Hash
Write-Output "Netch source assembly: $NetchAssemblyPath"
Write-Output "Netch SHA256: $assemblyHash"

& dotnet build (Join-Path $PSScriptRoot 'DnsRegression.csproj') -c Release `
    "-p:NetchAssemblyPath=$NetchAssemblyPath" "-p:BaseIntermediateOutputPath=$testsObj" `
    "-p:MSBuildProjectExtensionsPath=$testsObj" "-p:OutputPath=$testsOut" '-p:NuGetAudit=false' `
    --source $offlineSource -v:quiet
if ($LASTEXITCODE -ne 0) { throw 'DNS regression harness build failed.' }
$harness = Join-Path $testsOut 'DnsRegression.exe'
if (!(Test-Path -LiteralPath $harness -PathType Leaf)) { throw 'The harness build did not produce DnsRegression.exe.' }
if (!(Test-Path -LiteralPath (Join-Path $testsOut 'Netch.dll') -PathType Leaf) -or
    (Get-FileHash -LiteralPath (Join-Path $testsOut 'Netch.dll') -Algorithm SHA256).Hash -cne $assemblyHash) {
    throw 'The harness sandbox does not contain the exact Netch assembly specified for this run.'
}

$coreSandbox = Join-Path $testsOut 'bin'
New-Item -ItemType Directory -Path $coreSandbox | Out-Null
$copied = @{}
foreach ($entry in @(
    @{ Group = $manifest.Xray; Name = 'xray.exe' },
    @{ Group = $manifest.SingBox; Name = 'sing-box.exe' },
    @{ Group = $manifest.SingBox; Name = 'libcronet.dll' }
)) {
    $source = Join-Path $repoRoot ('Other\release\' + $entry.Name)
    if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing pinned core dependency: $source" }
    $expected = $entry.Group.ArtifactSHA256[$entry.Name]
    $actual = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
    if ($expected -notmatch '^[0-9a-f]{64}$' -or $actual -ine $expected) {
        throw "Pinned $($entry.Name) SHA256 mismatch. Expected $expected, got $actual. The release file was not changed."
    }
    [IO.File]::Copy($source, (Join-Path $coreSandbox $entry.Name))
    $copied[$entry.Name] = $actual
}
Write-Output "Xray $($manifest.Xray.Version) SHA256: $($copied['xray.exe'])"
Write-Output "sing-box $($manifest.SingBox.Version) SHA256: $($copied['sing-box.exe'])"
[IO.File]::WriteAllText((Join-Path $testsOut '.dns-regression-sandbox'), $buildRoot)

$process = New-Object Diagnostics.Process
$started = $false
try {
    $process.StartInfo.FileName = $harness
    $process.StartInfo.WorkingDirectory = $testsOut
    $process.StartInfo.UseShellExecute = $false
    $process.StartInfo.CreateNoWindow = $true
    $process.StartInfo.RedirectStandardOutput = $true
    $process.StartInfo.RedirectStandardError = $true
    # Both cores were copied and hash-checked above; the harness accepts only paths inside its sandbox.
    $process.StartInfo.Arguments = '"' + (Join-Path $coreSandbox 'xray.exe') + '" "' + (Join-Path $coreSandbox 'sing-box.exe') + '"'
    # Pass only system paths and sandbox paths, not caller proxy settings,
    # runtime overrides or credentials. Do not modify the parent environment.
    $environment = $process.StartInfo.EnvironmentVariables
    $environment.Clear()
    foreach ($name in @('SystemRoot', 'SystemDrive', 'WINDIR', 'ProgramFiles', 'ProgramW6432')) {
        $value = [Environment]::GetEnvironmentVariable($name)
        if ($value) { $environment[$name] = $value }
    }
    $environment['PATH'] = [Environment]::SystemDirectory
    $dotnet = (Get-Command -Name dotnet.exe -CommandType Application -TotalCount 1).Source
    $dotnetRoot = Split-Path -Parent $dotnet
    if (Test-Path -LiteralPath (Join-Path $dotnetRoot 'host\fxr') -PathType Container) {
        $environment['DOTNET_ROOT_X64'] = $dotnetRoot
    }
    foreach ($name in @('TEMP', 'TMP')) {
        $testsTemp = Join-Path $testsOut 'temp'
        $environment[$name] = $testsTemp
    }
    New-Item -ItemType Directory -Path (Join-Path $testsOut 'temp'), (Join-Path $testsOut 'profile') | Out-Null
    foreach ($name in @('HOME', 'USERPROFILE', 'APPDATA', 'LOCALAPPDATA')) { $environment[$name] = Join-Path $testsOut 'profile' }

    $started = $process.Start()
    if (!$started) { throw 'Could not start the DNS regression harness.' }
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $timedOut = !$process.WaitForExit(240000)
    if ($timedOut -and !$process.HasExited) { $process.Kill(); $process.WaitForExit(5000) | Out-Null }
    $drained = [Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($stdout, $stderr), 5000)
    if ($stdout.IsCompleted -and !$stdout.IsFaulted -and !$stdout.IsCanceled -and $stdout.Result) {
        Write-Output ($stdout.Result.TrimEnd())
    }
    if ($stderr.IsCompleted -and !$stderr.IsFaulted -and !$stderr.IsCanceled -and $stderr.Result) {
        [Console]::Error.WriteLine($stderr.Result.TrimEnd())
    }
    if ($timedOut) { throw "DNS regression timed out after 240 seconds. See $testsOut" }
    if (!$drained) { throw "DNS regression output did not close after exit. See $testsOut" }
    if ($process.ExitCode -ne 0) { throw "DNS regression failed (exit $($process.ExitCode)). See $testsOut" }
}
finally {
    $process.Dispose()
}
Write-Output "Build and test artifacts: $buildRoot"
