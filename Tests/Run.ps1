<#
.SYNOPSIS
Builds an isolated Netch Release assembly and runs the current regression suites.
.DESCRIPTION
Application-based suites use the same assembly. Source-linked runtime and endpoint
checks build in their own temporary directories. Core checks use Other/release.
A source fingerprint rejects results if the worktree changes during the run.
.EXAMPLE
powershell -NoProfile -File Tests/Run.ps1
.EXAMPLE
.\Tests\Run.ps1 -Suite NodeEditor,Settings -SkipRender
#>
param(
    [ValidateSet('NodeEditor', 'Settings', 'Share', 'Endpoint', 'Xray', 'Singbox', 'Runtime', 'HistoricalApp', 'AioDns', 'Mihomo', 'Dns')]
    [string[]]$Suite = @('NodeEditor', 'Settings', 'Share', 'Endpoint', 'Xray', 'Singbox', 'Runtime', 'HistoricalApp', 'AioDns', 'Mihomo', 'Dns'),
    [switch]$SkipRender,
    [string]$AssemblyPath,
    [string]$ReportPath,
    [switch]$ContinueOnFailure
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$buildRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-regression-' + [Guid]::NewGuid().ToString('N'))
$appObj = (Join-Path $buildRoot 'app-obj') + [IO.Path]::DirectorySeparatorChar
$appOut = (Join-Path $buildRoot 'app') + [IO.Path]::DirectorySeparatorChar
$offlineSource = Join-Path $buildRoot 'offline-source'
New-Item -ItemType Directory -Path $offlineSource | Out-Null
if ([string]::IsNullOrWhiteSpace($ReportPath)) { $ReportPath = Join-Path $buildRoot 'summary.json' }
$ReportPath = [IO.Path]::GetFullPath($ReportPath)
New-Item -ItemType Directory -Path (Split-Path -Parent $ReportPath) -Force | Out-Null
$requested = @($Suite | Select-Object -Unique)
$results = New-Object 'System.Collections.Generic.List[object]'
$report = [ordered]@{
    schemaVersion = 1
    status = 'fail'
    startedUtc = [DateTime]::UtcNow.ToString('o')
    completedUtc = $null
    assemblyPath = $null
    assemblySha256 = $null
    sourceFingerprint = $null
    sourceUnchanged = $false
    renderEnabled = !$SkipRender
    artifactRoot = $buildRoot
    suites = $results
    error = $null
}

function Get-SourceFingerprint {
    $paths = & git -C $repoRoot -c core.quotepath=false ls-files --cached --others --exclude-standard -- Netch Tests Other common.props build.ps1
    if ($LASTEXITCODE -ne 0) { throw 'Could not enumerate the source worktree.' }
    $entries = foreach ($path in ($paths | Sort-Object -Unique)) {
        $fullPath = Join-Path $repoRoot $path
        if (Test-Path -LiteralPath $fullPath -PathType Leaf) {
            '{0}:{1}' -f $path, (Get-FileHash -LiteralPath $fullPath -Algorithm SHA256).Hash
        } else {
            '{0}:missing' -f $path
        }
    }
    foreach ($name in @('xray.exe', 'sing-box.exe', 'libcronet.dll', 'aiodns.bin', 'mihomo.exe')) {
        $fullPath = Join-Path $repoRoot "Other\release\$name"
        if (Test-Path -LiteralPath $fullPath -PathType Leaf) {
            $entries += '{0}:{1}' -f $name, (Get-FileHash -LiteralPath $fullPath -Algorithm SHA256).Hash
        }
    }
    $hash = [Security.Cryptography.SHA256]::Create()
    try {
        [BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes(($entries -join "`n")))).Replace('-', '')
    } finally {
        $hash.Dispose()
    }
}

try {
    $sourceFingerprint = Get-SourceFingerprint
    $report.sourceFingerprint = $sourceFingerprint
    Write-Output "Source fingerprint: $sourceFingerprint"
    Write-Output "Build and test artifacts: $buildRoot"
    if ([string]::IsNullOrWhiteSpace($AssemblyPath)) {
        & dotnet build (Join-Path $repoRoot 'Netch\Netch.csproj') -c Release -p:Platform=x64 `
            "-p:BaseIntermediateOutputPath=$appObj" "-p:MSBuildProjectExtensionsPath=$appObj" `
            "-p:OutputPath=$appOut" '-p:DefaultItemExcludes=obj/**' '-p:NuGetAudit=false' `
            --source $offlineSource -v:quiet
        if ($LASTEXITCODE -ne 0) { throw 'Isolated Netch Release build failed.' }
        $AssemblyPath = Join-Path $appOut 'Netch.dll'
    }
    $AssemblyPath = (Resolve-Path -LiteralPath $AssemblyPath).Path
    $report.assemblyPath = $AssemblyPath
    $report.assemblySha256 = (Get-FileHash -LiteralPath $AssemblyPath -Algorithm SHA256).Hash
    Write-Output "Netch source assembly: $AssemblyPath"
    Write-Output "Netch SHA256: $($report.assemblySha256)"

    foreach ($name in $requested) {
        $started = [DateTime]::UtcNow
        $suiteOutput = @()
        $result = [ordered]@{ name = $name; status = 'fail'; durationSeconds = 0; artifactRoots = @(); error = $null }
        try {
            $runner = Join-Path $PSScriptRoot "${name}Regression\Run.ps1"
            if (!(Test-Path -LiteralPath $runner -PathType Leaf)) { throw "Required regression runner is missing: $name" }
            $parameters = (Get-Command -Name $runner -CommandType ExternalScript).Parameters
            $arguments = @()
            if ($parameters.ContainsKey('NetchAssemblyPath')) {
                $arguments += @('-NetchAssemblyPath', $AssemblyPath)
            } elseif ($parameters.ContainsKey('AssemblyPath')) {
                $arguments += @('-AssemblyPath', $AssemblyPath)
            } elseif ($name -notin @('Endpoint', 'Runtime', 'AioDns')) {
                throw "$name must accept the common Netch assembly path before integrated validation."
            }
            if ($name -eq 'NodeEditor' -and !$SkipRender) { $arguments += '-Render' }
            if ($name -eq 'Settings' -and $SkipRender) { $arguments += '-SkipRender' }
            Write-Output "Running $name regression"
            & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $runner @arguments | Tee-Object -Variable suiteOutput
            $suiteExitCode = $LASTEXITCODE
            if ($suiteExitCode -ne 0) { throw "$name regression failed (exit $suiteExitCode)." }
            $result.status = 'pass'
        } catch {
            $result.error = $_.Exception.Message
            Write-Warning $result.error
            if (!$ContinueOnFailure) { throw }
        } finally {
            $result.artifactRoots = @($suiteOutput | ForEach-Object {
                if ("$_" -match '^(?:Build and test artifacts|Test artifacts|Artifacts|Evidence):\s*(.+)$') { $matches[1].Trim() }
            } | Select-Object -Unique)
            $result.durationSeconds = [Math]::Round(([DateTime]::UtcNow - $started).TotalSeconds, 3)
            $results.Add($result)
        }
    }

    $report.sourceUnchanged = (Get-SourceFingerprint) -eq $sourceFingerprint
    if (!$report.sourceUnchanged) { throw 'Source or core inputs changed during validation; run the suites again against the completed worktree.' }
    if (@($results | Where-Object { $_.status -ne 'pass' }).Count -gt 0) { throw 'One or more regression suites failed. See the JSON summary.' }
    $report.status = 'pass'
    Write-Output "PASS: $($requested.Count) requested regression suites; unchanged source fingerprint $sourceFingerprint"
} catch {
    $report.error = $_.Exception.Message
    throw
} finally {
    foreach ($name in $requested) {
        if (@($results | Where-Object { $_.name -eq $name }).Count -eq 0) {
            $results.Add([ordered]@{ name = $name; status = 'skipped'; durationSeconds = 0; artifactRoots = @(); error = 'An earlier failure prevented execution.' })
        }
    }
    $report.completedUtc = [DateTime]::UtcNow.ToString('o')
    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $ReportPath -Encoding UTF8
    Write-Output "Regression summary: $ReportPath"
    Write-Output "Build and test artifacts: $buildRoot"
}
