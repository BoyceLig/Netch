param(
    [string]$NetchAssemblyPath,
    [string]$XrayPath
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$buildRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('netch-xray-regression-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $buildRoot | Out-Null
if (-not $XrayPath) { $XrayPath = Join-Path $repoRoot 'Other\release\xray.exe' }
$XrayPath = (Resolve-Path -LiteralPath $XrayPath).Path
if (-not $NetchAssemblyPath) {
    $appObj = (Join-Path $buildRoot 'app-obj') + [System.IO.Path]::DirectorySeparatorChar
    $appOut = (Join-Path $buildRoot 'app') + [System.IO.Path]::DirectorySeparatorChar
    & dotnet build (Join-Path $repoRoot 'Netch\Netch.csproj') -c Release -p:Platform=x64 `
        "-p:BaseIntermediateOutputPath=$appObj" "-p:MSBuildProjectExtensionsPath=$appObj" `
        "-p:OutputPath=$appOut" '-p:DefaultItemExcludes=obj/**' -v:quiet
    if ($LASTEXITCODE -ne 0) { throw 'Isolated Netch Release build failed.' }
    $NetchAssemblyPath = Join-Path $appOut 'Netch.dll'
}
$NetchAssemblyPath = (Resolve-Path -LiteralPath $NetchAssemblyPath).Path
Write-Output "Netch assembly: $NetchAssemblyPath"
Write-Output "Netch SHA-256: $((Get-FileHash -LiteralPath $NetchAssemblyPath -Algorithm SHA256).Hash)"
Write-Output "Xray executable: $XrayPath"
Write-Output "Xray SHA-256: $((Get-FileHash -LiteralPath $XrayPath -Algorithm SHA256).Hash)"
$testsObj = (Join-Path $buildRoot 'tests-obj') + [System.IO.Path]::DirectorySeparatorChar
$testsOut = (Join-Path $buildRoot 'tests') + [System.IO.Path]::DirectorySeparatorChar
& dotnet build (Join-Path $PSScriptRoot 'XrayRegression.csproj') -c Release `
    "-p:NetchAssemblyPath=$NetchAssemblyPath" "-p:BaseIntermediateOutputPath=$testsObj" `
    "-p:MSBuildProjectExtensionsPath=$testsObj" "-p:OutputPath=$testsOut" -v:quiet
if ($LASTEXITCODE -ne 0) { throw 'Xray regression harness build failed.' }
& dotnet (Join-Path $testsOut 'XrayRegression.dll') $XrayPath (Join-Path $buildRoot 'cases')
if ($LASTEXITCODE -ne 0) { throw 'Xray regression assertions failed.' }
Write-Output "Build and test artifacts: $buildRoot"
