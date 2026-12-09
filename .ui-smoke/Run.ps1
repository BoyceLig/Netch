param(
    [Parameter(Mandatory = $true)][string]$AssemblyPath,
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [ValidateRange(30, 600)][int]$TimeoutSeconds = 240
)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'UI smoke requires an interactive Windows desktop.' }
if (![IO.Path]::IsPathRooted($OutputPath)) { throw 'OutputPath must be absolute.' }
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath $OutputPath) { throw 'OutputPath must be new; existing evidence is never overwritten.' }
$AssemblyPath = (Resolve-Path -LiteralPath $AssemblyPath).Path
if ([IO.Path]::GetFileName($AssemblyPath) -ine 'Netch.dll' -or
    [Reflection.AssemblyName]::GetAssemblyName($AssemblyPath).Name -ne 'Netch') {
    throw 'AssemblyPath must identify the common isolated Netch.dll.'
}

$runId = [Guid]::NewGuid().ToString('N')
$buildRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-ui-smoke-' + $runId)
$obj = (Join-Path $buildRoot 'obj') + [IO.Path]::DirectorySeparatorChar
$sandbox = (Join-Path $buildRoot 'sandbox') + [IO.Path]::DirectorySeparatorChar
$offline = Join-Path $buildRoot 'offline-source'
New-Item -ItemType Directory -Path $OutputPath, $sandbox, $offline | Out-Null
$sha = (Get-FileHash -LiteralPath $AssemblyPath -Algorithm SHA256).Hash
$summaryPath = Join-Path $OutputPath 'summary.json'
$report = [ordered]@{
    schemaVersion = 1; status = 'fail'; runId = $runId
    startedUtc = [DateTime]::UtcNow.ToString('o'); completedUtc = $null
    assemblyPath = $AssemblyPath; assemblySha256 = $sha
    sourceAssemblySha256 = $sha; loadedAssemblySha256 = $null
    startupPath = $sandbox; outputPath = $OutputPath
    checks = @(); captures = @(); warnings = @(); manualLimitations = @()
    exceptions = @(); error = $null
}
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $summaryPath -Encoding UTF8
Write-Output "UI smoke evidence: $OutputPath"
Write-Output "UI smoke startup sandbox: $sandbox"

try {
    $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    Write-Output "UI smoke .NET host: $dotnet"
    # Reuse only cached packages, exactly as the integrated regression hosts do.
    & $dotnet build (Join-Path $PSScriptRoot 'UiSmoke.csproj') -c Release `
        "-p:NetchAssemblyPath=$AssemblyPath" "-p:BaseIntermediateOutputPath=$obj" `
        "-p:MSBuildProjectExtensionsPath=$obj" "-p:OutputPath=$sandbox" `
        '-p:EnableDefaultItems=false' '-p:NuGetAudit=false' --source $offline -v:quiet `
        *> (Join-Path $OutputPath 'build.log')
    if ($LASTEXITCODE -ne 0) { throw 'UI smoke host build failed; see build.log.' }
    # ResolveAssemblyReference already copies managed dependencies. Preserve its
    # selected package versions, supplementing only missing top-level DLLs.
    Get-ChildItem -LiteralPath (Split-Path -Parent $AssemblyPath) -Filter '*.dll' -File | ForEach-Object {
        $destination = Join-Path $sandbox $_.Name
        if (!(Test-Path -LiteralPath $destination)) { Copy-Item -LiteralPath $_.FullName -Destination $destination }
    }
    $loaded = Join-Path $sandbox 'Netch.dll'
    if (!(Test-Path -LiteralPath $loaded) -or (Get-FileHash -LiteralPath $loaded -Algorithm SHA256).Hash -cne $sha) {
        throw 'UI smoke host did not copy the exact common Netch assembly.'
    }
    # No application EXE, cores, user data, config, modes, or normal startup are copied.
    [ordered]@{ runId = $runId; outputPath = $OutputPath; assemblyPath = $AssemblyPath; assemblySha256 = $sha } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $sandbox '.ui-smoke-sandbox.json') -Encoding UTF8
    # Use the SDK host explicitly: copied self-contained dependencies can include
    # hostfxr.dll, which makes UiSmoke.exe look for frameworks inside the sandbox.
    $arguments = '"' + (Join-Path $sandbox 'UiSmoke.dll') + '" --output "' + $OutputPath.TrimEnd('\') + '"'
    $process = Start-Process -FilePath $dotnet -ArgumentList $arguments `
        -WorkingDirectory $sandbox -RedirectStandardOutput (Join-Path $OutputPath 'stdout.log') `
        -RedirectStandardError (Join-Path $OutputPath 'stderr.log') -PassThru
    $null = $process.Handle
    if (!$process.WaitForExit($TimeoutSeconds * 1000)) {
        & taskkill.exe /PID $process.Id /T /F *> (Join-Path $OutputPath 'timeout.log')
        throw "UI smoke exceeded $TimeoutSeconds seconds."
    }
    $process.WaitForExit()
    $report = Get-Content -LiteralPath $summaryPath -Raw | ConvertFrom-Json
    if ($process.ExitCode -ne 0 -or $report.status -ne 'pass') { throw 'UI smoke assertions failed; see summary.json and stderr.log.' }
    if ($report.sourceAssemblySha256 -cne $sha -or $report.loadedAssemblySha256 -cne $sha -or
        $report.assemblySha256 -cne $sha -or (Get-FileHash -LiteralPath $AssemblyPath -Algorithm SHA256).Hash -cne $sha) {
        throw 'UI smoke assembly provenance changed or does not match the common assembly.'
    }
    if (@($report.captures).Count -eq 0 -or @($report.checks | Where-Object { $_.status -eq 'fail' }).Count -gt 0) {
        throw 'UI smoke returned incomplete evidence or failed checks.'
    }
    foreach ($capture in $report.captures) {
        foreach ($name in @('screenshot', 'layout')) {
            $path = $capture.$name
            if (![IO.Path]::IsPathRooted($path)) { $path = Join-Path $OutputPath $path }
            if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
                throw "Missing UI evidence: $path"
            }
        }
    }
    Write-Output "PASS: $(@($report.captures).Count) captures; common assembly SHA256 $sha"
} catch {
    $failure = $_.Exception.Message
    if (Test-Path -LiteralPath $summaryPath) { $report = Get-Content -LiteralPath $summaryPath -Raw | ConvertFrom-Json }
    $report.status = 'fail'
    $report.completedUtc = [DateTime]::UtcNow.ToString('o')
    $report.error = $failure
    $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $summaryPath -Encoding UTF8
    Write-Error $failure
    exit 1
}
