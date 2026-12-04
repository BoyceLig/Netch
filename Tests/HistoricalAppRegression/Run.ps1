<#
.SYNOPSIS
Runs historical subscription and issue4 TLS checks against an isolated app assembly.
.DESCRIPTION
Builds Netch into a fresh temporary directory unless -NetchAssemblyPath is supplied.
Calls parsing/subscription/configuration APIs only; never starts MainController or a
real core. Subscription HTTP fixtures bind only to loopback. No Guard children,
live user processes, adapters, system DNS, routes, or release outputs are changed.
.EXAMPLE
powershell -NoProfile -File Tests/HistoricalAppRegression/Run.ps1
.EXAMPLE
powershell -NoProfile -File Tests/HistoricalAppRegression/Run.ps1 -NetchAssemblyPath C:\temp\isolated-build\Netch.dll
#>
param(
    [Alias('AssemblyPath')]
    [string]$NetchAssemblyPath
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$buildRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('netch-historical-app-regression-' + [Guid]::NewGuid().ToString('N'))
$appObj = (Join-Path $buildRoot 'app-obj') + [System.IO.Path]::DirectorySeparatorChar
$appOut = (Join-Path $buildRoot 'app') + [System.IO.Path]::DirectorySeparatorChar
$testsObj = (Join-Path $buildRoot 'tests-obj') + [System.IO.Path]::DirectorySeparatorChar
$testsOut = (Join-Path $buildRoot 'sandbox') + [System.IO.Path]::DirectorySeparatorChar
New-Item -ItemType Directory -Path $buildRoot | Out-Null
Write-Output "Build and test artifacts: $buildRoot"

if ([string]::IsNullOrWhiteSpace($NetchAssemblyPath)) {
    & dotnet build (Join-Path $repoRoot 'Netch\Netch.csproj') -c Release -p:Platform=x64 `
        "-p:BaseIntermediateOutputPath=$appObj" "-p:MSBuildProjectExtensionsPath=$appObj" `
        "-p:OutputPath=$appOut" '-p:DefaultItemExcludes=obj/**' '-p:NuGetAudit=false' -v:quiet
    if ($LASTEXITCODE -ne 0) { throw 'Isolated Netch Release build failed.' }
    $NetchAssemblyPath = Join-Path $appOut 'Netch.dll'
}
$NetchAssemblyPath = (Resolve-Path $NetchAssemblyPath).Path
Write-Output "Netch source assembly: $NetchAssemblyPath"
Write-Output "Netch SHA256: $((Get-FileHash $NetchAssemblyPath -Algorithm SHA256).Hash)"

& dotnet build (Join-Path $PSScriptRoot 'HistoricalAppRegression.csproj') -c Release `
    "-p:NetchAssemblyPath=$NetchAssemblyPath" "-p:BaseIntermediateOutputPath=$testsObj" `
    "-p:MSBuildProjectExtensionsPath=$testsObj" "-p:OutputPath=$testsOut" '-p:NuGetAudit=false' -v:quiet
if ($LASTEXITCODE -ne 0) { throw 'Historical app regression build failed.' }
[System.IO.File]::WriteAllText((Join-Path $testsOut '.historical-app-regression-sandbox'), $buildRoot)

Push-Location $testsOut
try {
    & dotnet (Join-Path $testsOut 'HistoricalAppRegression.dll')
    $testExitCode = $LASTEXITCODE
}
finally {
    Pop-Location
}
Write-Output "Build and test artifacts: $buildRoot"
if ($testExitCode -ne 0) { throw 'Historical app regression assertions failed. See sandbox/results.json.' }
