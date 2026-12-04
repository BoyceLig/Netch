<#
.SYNOPSIS
Runs endpoint-auth protocol, controller/UI, and isolated sing-box 1.14.7 API regressions.
.DESCRIPTION
Requires the .NET 8 Windows desktop runtime/targeting pack and an SDK that supports it.
All build/runtime artifacts go to a new temporary directory. The real core only runs
version, check via stdin, and an API-only daemon with loopback listeners, no endpoints,
no route/DNS configuration, and no remote VPN connection. Raw core output and API
responses are never printed. Synthetic challenges use only invented test values.
.EXAMPLE
powershell -NoProfile -File Tests/EndpointRegression/Run.ps1
.EXAMPLE
powershell -NoProfile -File Tests/EndpointRegression/Run.ps1 -SyntheticOnly
#>
param(
    [string]$CorePath,
    [switch]$SyntheticOnly
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$buildRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('netch-endpoint-regression-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $buildRoot | Out-Null
Write-Output "Build and test artifacts: $buildRoot"

foreach ($name in @('Protocol', 'Controller')) {
    $project = Join-Path $PSScriptRoot "$name\Endpoint${name}Checks.csproj"
    $intermediate = (Join-Path $buildRoot "$name-obj") + [System.IO.Path]::DirectorySeparatorChar
    $output = (Join-Path $buildRoot $name) + [System.IO.Path]::DirectorySeparatorChar
    & dotnet build $project -c Release "-p:BaseIntermediateOutputPath=$intermediate" `
        "-p:MSBuildProjectExtensionsPath=$intermediate" "-p:OutputPath=$output" '-p:NuGetAudit=false' -v:quiet
    if ($LASTEXITCODE -ne 0) { throw "$name endpoint regression build failed." }
}

$protocolAssembly = Join-Path $buildRoot 'Protocol\EndpointProtocolChecks.dll'
$controllerAssembly = Join-Path $buildRoot 'Controller\EndpointControllerChecks.dll'
Push-Location $buildRoot
try {
    & dotnet $protocolAssembly
    if ($LASTEXITCODE -ne 0) { throw 'Synthetic endpoint protocol/lifecycle regressions failed.' }
    & dotnet $controllerAssembly
    if ($LASTEXITCODE -ne 0) { throw 'Endpoint controller/UI regressions failed.' }

    if (!$SyntheticOnly) {
        if ([string]::IsNullOrWhiteSpace($CorePath)) {
            $CorePath = Join-Path $repoRoot 'Other\release\sing-box.exe'
        }
        $CorePath = (Resolve-Path $CorePath).Path
        $daemonDirectory = Join-Path $buildRoot 'daemon-empty'
        New-Item -ItemType Directory -Path $daemonDirectory | Out-Null
        & dotnet $protocolAssembly $CorePath $daemonDirectory
        if ($LASTEXITCODE -ne 0) { throw 'Isolated real sing-box 1.14.7 API regressions failed.' }
    }
}
finally {
    Pop-Location
}
Write-Output "Build and test artifacts: $buildRoot"
