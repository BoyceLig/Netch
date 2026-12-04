<#
.SYNOPSIS
Runs simulated runtime regressions against linked current production controller sources.
.DESCRIPTION
Requires a .NET SDK supporting net8.0. All build artifacts go to a fresh temporary
folder. No Netch application, core, native DLL, adapter, route table, external DNS,
firewall, process priority, or user process is touched. Native init is intercepted
before adapter discovery; private route setup/cleanup is exercised with reflection.
These simulations do not prove real Windows routing or native-core behavior.
.EXAMPLE
powershell -NoProfile -File Tests/RuntimeRegression/Run.ps1
#>
param()

$ErrorActionPreference = 'Stop'
$buildRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('netch-runtime-regression-' + [Guid]::NewGuid().ToString('N'))
$intermediate = (Join-Path $buildRoot 'obj') + [System.IO.Path]::DirectorySeparatorChar
$output = (Join-Path $buildRoot 'out') + [System.IO.Path]::DirectorySeparatorChar
New-Item -ItemType Directory -Path $buildRoot | Out-Null
Write-Output "Build and test artifacts: $buildRoot"

& dotnet build (Join-Path $PSScriptRoot 'RuntimeRegression.csproj') -c Release `
    "-p:BaseIntermediateOutputPath=$intermediate" "-p:MSBuildProjectExtensionsPath=$intermediate" `
    "-p:OutputPath=$output" '-p:NuGetAudit=false' -v:quiet
if ($LASTEXITCODE -ne 0) { throw 'Runtime regression build failed.' }

Push-Location $buildRoot
try {
    & dotnet (Join-Path $output 'RuntimeRegression.dll')
    $testExitCode = $LASTEXITCODE
}
finally {
    Pop-Location
}
if ($testExitCode -ne 0) { throw 'Runtime regression assertions failed.' }
Write-Output "Build and test artifacts: $buildRoot"
