param(
    [string]$NetchAssemblyPath
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$manifest = Import-PowerShellDataFile -LiteralPath (Join-Path $repoRoot 'Other\versions.psd1')
if ($manifest.ManifestVersion -ne 1 -or $manifest.Architecture -ne 'windows/amd64') {
    throw 'Unsupported Other/versions.psd1 manifest format or architecture.'
}
$expectedCoreHash = $manifest.Mihomo.ArtifactSHA256['mihomo.exe']
if ($expectedCoreHash -notmatch '^[0-9a-f]{64}$') { throw 'Missing pinned Mihomo SHA256 in Other/versions.psd1.' }
$coreSource = Join-Path $repoRoot 'Other\release\mihomo.exe'
if (!(Test-Path -LiteralPath $coreSource -PathType Leaf)) { throw "Missing pinned Mihomo $($manifest.Mihomo.Version) executable: $coreSource" }

$buildRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-mihomo-regression-' + [Guid]::NewGuid().ToString('N'))
$appObj = (Join-Path $buildRoot 'app-obj') + [IO.Path]::DirectorySeparatorChar
$appOut = (Join-Path $buildRoot 'app') + [IO.Path]::DirectorySeparatorChar
$testsObj = (Join-Path $buildRoot 'tests-obj') + [IO.Path]::DirectorySeparatorChar
$testsOut = (Join-Path $buildRoot 'sandbox') + [IO.Path]::DirectorySeparatorChar
$offlineSource = Join-Path $buildRoot 'offline-source'
New-Item -ItemType Directory -Path $buildRoot, $offlineSource | Out-Null
Write-Output "Build and test artifacts: $buildRoot"

$dotnet = (Get-Command -Name dotnet.exe -CommandType Application -TotalCount 1).Source
if ([string]::IsNullOrWhiteSpace($NetchAssemblyPath)) {
    & $dotnet build (Join-Path $repoRoot 'Netch\Netch.csproj') -c Release -p:Platform=x64 `
        "-p:BaseIntermediateOutputPath=$appObj" "-p:MSBuildProjectExtensionsPath=$appObj" `
        "-p:OutputPath=$appOut" '-p:DefaultItemExcludes=obj/**' '-p:NuGetAudit=false' `
        --source $offlineSource -v:quiet
    if ($LASTEXITCODE -ne 0) { throw 'Isolated Netch Release build failed.' }
    $NetchAssemblyPath = Join-Path $appOut 'Netch.dll'
}
if (!(Test-Path -LiteralPath $NetchAssemblyPath -PathType Leaf)) { throw "Netch assembly does not exist: $NetchAssemblyPath" }
$NetchAssemblyPath = (Resolve-Path -LiteralPath $NetchAssemblyPath).Path
if ([IO.Path]::GetFileName($NetchAssemblyPath) -cne 'Netch.dll' -or
    [Reflection.AssemblyName]::GetAssemblyName($NetchAssemblyPath).Name -cne 'Netch') {
    throw 'NetchAssemblyPath must identify the exact prebuilt Netch.dll file.'
}
$assemblyHash = (Get-FileHash -LiteralPath $NetchAssemblyPath -Algorithm SHA256).Hash
Write-Output "Netch source assembly: $NetchAssemblyPath"
Write-Output "Netch SHA256: $assemblyHash"

& $dotnet build (Join-Path $PSScriptRoot 'MihomoRegression.csproj') -c Release `
    "-p:NetchAssemblyPath=$NetchAssemblyPath" "-p:BaseIntermediateOutputPath=$testsObj" `
    "-p:MSBuildProjectExtensionsPath=$testsObj" "-p:OutputPath=$testsOut" '-p:NuGetAudit=false' `
    --source $offlineSource -v:quiet
if ($LASTEXITCODE -ne 0) { throw 'Mihomo regression harness build failed.' }
$harness = Join-Path $testsOut 'MihomoRegression.exe'
if (!(Test-Path -LiteralPath $harness -PathType Leaf)) { throw 'The harness build did not produce MihomoRegression.exe.' }
$sandboxAssembly = Join-Path $testsOut 'Netch.dll'
if (!(Test-Path -LiteralPath $sandboxAssembly -PathType Leaf) -or
    (Get-FileHash -LiteralPath $sandboxAssembly -Algorithm SHA256).Hash -cne $assemblyHash) {
    throw 'The harness sandbox does not contain the exact Netch assembly specified for this run.'
}

# Global.NetchDir is Application.StartupPath. Launch the sandbox apphost itself
# so the core and Guard logs resolve under the sandbox, not under a dotnet host.
$coreSandbox = Join-Path $testsOut 'bin'
$testsTemp = Join-Path $testsOut 'temp'
$testsProfile = Join-Path $testsOut 'profile'
New-Item -ItemType Directory -Path $coreSandbox, $testsTemp, $testsProfile | Out-Null
$core = Join-Path $coreSandbox 'mihomo.exe'
[IO.File]::Copy($coreSource, $core)
$coreHash = (Get-FileHash -LiteralPath $core -Algorithm SHA256).Hash
if ($coreHash -ine $expectedCoreHash) {
    throw "Pinned Mihomo SHA256 mismatch for $coreSource. Expected $expectedCoreHash, got $coreHash. The release file was not changed."
}
Write-Output "Mihomo $($manifest.Mihomo.Version) SHA256: $coreHash"
[IO.File]::WriteAllText((Join-Path $testsOut '.mihomo-regression-sandbox'), $buildRoot)

function Stop-MihomoRegressionProcess([Diagnostics.Process]$Process) {
    if ($Process.HasExited) { return }
    # Windows PowerShell's Process.Kill() cannot kill descendants. Scope the
    # tree termination to this harness PID, never to a core executable name.
    try {
        $taskkill = Join-Path ([Environment]::SystemDirectory) 'taskkill.exe'
        $killer = Start-Process -FilePath $taskkill -ArgumentList @('/PID', $Process.Id, '/T', '/F') -NoNewWindow -PassThru
        try {
            if (!$killer.WaitForExit(5000)) { $killer.Kill() }
        }
        finally { $killer.Dispose() }
    }
    catch { Write-Warning "Mihomo regression process tree cleanup failed: $($_.Exception.Message)" }
    if (!$Process.HasExited) {
        try { $Process.Kill() }
        catch { if (!$Process.HasExited) { throw } }
    }
    if (!$Process.WaitForExit(5000)) { throw "Could not stop Mihomo regression process $($Process.Id)." }
}

$process = New-Object Diagnostics.Process
$started = $false
try {
    $process.StartInfo.FileName = $harness
    $process.StartInfo.WorkingDirectory = $testsOut
    $process.StartInfo.UseShellExecute = $false
    $process.StartInfo.CreateNoWindow = $true
    $process.StartInfo.RedirectStandardOutput = $true
    $process.StartInfo.RedirectStandardError = $true
    # Pass only system paths and sandbox paths, not caller proxy settings,
    # runtime overrides or credentials. Do not modify the parent environment.
    $environment = $process.StartInfo.EnvironmentVariables
    $environment.Clear()
    foreach ($name in @('SystemRoot', 'SystemDrive', 'WINDIR', 'ProgramFiles', 'ProgramW6432')) {
        $value = [Environment]::GetEnvironmentVariable($name)
        if ($value) { $environment[$name] = $value }
    }
    $environment['PATH'] = [Environment]::SystemDirectory
    $dotnetRoot = Split-Path -Parent $dotnet
    if (Test-Path -LiteralPath (Join-Path $dotnetRoot 'host\fxr') -PathType Container) {
        $environment['DOTNET_ROOT_X64'] = $dotnetRoot
    }
    foreach ($name in @('TEMP', 'TMP')) { $environment[$name] = $testsTemp }
    foreach ($name in @('HOME', 'USERPROFILE', 'APPDATA', 'LOCALAPPDATA')) { $environment[$name] = $testsProfile }

    $started = $process.Start()
    if (!$started) { throw 'Could not start the Mihomo regression harness.' }
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $timedOut = !$process.WaitForExit(180000)
    if ($timedOut) { Stop-MihomoRegressionProcess $process }
    $drained = [Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($stdout, $stderr), 5000)
    if ($stdout.IsCompleted -and !$stdout.IsFaulted -and !$stdout.IsCanceled -and $stdout.Result) {
        Write-Output ($stdout.Result.TrimEnd())
    }
    if ($stderr.IsCompleted -and !$stderr.IsFaulted -and !$stderr.IsCanceled -and $stderr.Result) {
        [Console]::Error.WriteLine($stderr.Result.TrimEnd())
    }
    if ($timedOut) { throw "Mihomo regression timed out after 180 seconds. See $testsOut" }
    if (!$drained) { throw "Mihomo regression output did not close after exit. See $testsOut" }
    if ($process.ExitCode -ne 0) { throw "Mihomo regression failed (exit $($process.ExitCode)). See $testsOut" }
}
finally {
    try { if ($started -and !$process.HasExited) { Stop-MihomoRegressionProcess $process } }
    finally { $process.Dispose() }
}
Write-Output "Build and test artifacts: $buildRoot"
