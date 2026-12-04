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
    [ValidateSet('NodeEditor', 'Settings', 'Share', 'Endpoint', 'Xray', 'Singbox', 'Runtime', 'HistoricalApp', 'AioDns', 'Mihomo')]
    [string[]]$Suite = @('NodeEditor', 'Settings', 'Share', 'Endpoint', 'Xray', 'Singbox', 'Runtime', 'HistoricalApp', 'AioDns', 'Mihomo'),
    [switch]$SkipRender
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$buildRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-regression-' + [Guid]::NewGuid().ToString('N'))
$appObj = (Join-Path $buildRoot 'app-obj') + [IO.Path]::DirectorySeparatorChar
$appOut = (Join-Path $buildRoot 'app') + [IO.Path]::DirectorySeparatorChar
$offlineSource = Join-Path $buildRoot 'offline-source'
New-Item -ItemType Directory -Path $offlineSource | Out-Null

function Get-SourceFingerprint {
    $paths = & git -C $repoRoot ls-files --cached --others --exclude-standard -- Netch Tests Other common.props build.ps1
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

$sourceFingerprint = Get-SourceFingerprint
Write-Output "Source fingerprint: $sourceFingerprint"
Write-Output "Build and test artifacts: $buildRoot"
& dotnet build (Join-Path $repoRoot 'Netch\Netch.csproj') -c Release -p:Platform=x64 `
    "-p:BaseIntermediateOutputPath=$appObj" "-p:MSBuildProjectExtensionsPath=$appObj" `
    "-p:OutputPath=$appOut" '-p:DefaultItemExcludes=obj/**' '-p:NuGetAudit=false' `
    --source $offlineSource -v:quiet
if ($LASTEXITCODE -ne 0) { throw 'Isolated Netch Release build failed.' }
$assemblyPath = Join-Path $appOut 'Netch.dll'
if (!(Test-Path -LiteralPath $assemblyPath -PathType Leaf)) { throw 'The isolated build did not produce Netch.dll.' }
Write-Output "Netch source assembly: $assemblyPath"
Write-Output "Netch SHA256: $((Get-FileHash -LiteralPath $assemblyPath -Algorithm SHA256).Hash)"

foreach ($name in ($Suite | Select-Object -Unique)) {
    $runner = Join-Path $PSScriptRoot "${name}Regression\Run.ps1"
    if (!(Test-Path -LiteralPath $runner -PathType Leaf)) { throw "Required regression runner is missing: $name" }
    $parameters = (Get-Command -Name $runner -CommandType ExternalScript).Parameters
    $arguments = @()
    if ($parameters.ContainsKey('NetchAssemblyPath')) {
        $arguments += @('-NetchAssemblyPath', $assemblyPath)
    } elseif ($parameters.ContainsKey('AssemblyPath')) {
        $arguments += @('-AssemblyPath', $assemblyPath)
    } elseif ($name -notin @('Endpoint', 'Runtime', 'AioDns')) {
        throw "$name must accept the common Netch assembly path before integrated validation."
    }
    if ($name -eq 'NodeEditor' -and !$SkipRender) { $arguments += '-Render' }
    if ($name -eq 'Settings' -and $SkipRender) { $arguments += '-SkipRender' }
    Write-Output "Running $name regression"
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $runner @arguments
    if ($LASTEXITCODE -ne 0) { throw "$name regression failed." }
}

$after = Get-SourceFingerprint
if ($after -ne $sourceFingerprint) { throw 'Source or core inputs changed during validation; run the suites again against the completed worktree.' }
Write-Output "PASS: $($Suite.Count) requested regression suites; unchanged source fingerprint $sourceFingerprint"
Write-Output "Build and test artifacts: $buildRoot"
