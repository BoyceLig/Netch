# Run with the .NET SDK and required NuGet packages already installed.
param(
    [Alias('AssemblyPath')]
    [string]$NetchAssemblyPath
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'ShareRegression.csproj'
$buildRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-share-regression-' + [Guid]::NewGuid().ToString('N'))
$offlineSource = Join-Path $buildRoot 'offline-source'
$artifacts = Join-Path $buildRoot 'artifacts'
New-Item -ItemType Directory -Path $offlineSource | Out-Null
Write-Output "Build and test artifacts: $buildRoot"

$assemblyArgument = @()
if (![string]::IsNullOrWhiteSpace($NetchAssemblyPath)) {
    if (!(Test-Path -LiteralPath $NetchAssemblyPath -PathType Leaf)) { throw 'Netch assembly was not found.' }
    $NetchAssemblyPath = (Resolve-Path -LiteralPath $NetchAssemblyPath).Path
    if ([IO.Path]::GetFileName($NetchAssemblyPath) -ine 'Netch.dll' -or
        [Reflection.AssemblyName]::GetAssemblyName($NetchAssemblyPath).Name -ne 'Netch') {
        throw 'NetchAssemblyPath must identify the exact Netch.dll file.'
    }
    $assemblyArgument = @("-p:NetchAssemblyPath=$NetchAssemblyPath")
    Write-Output "Netch source assembly: $NetchAssemblyPath"
    Write-Output "Netch SHA256: $((Get-FileHash -LiteralPath $NetchAssemblyPath -Algorithm SHA256).Hash)"
}

$values = @{
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'; DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1';
    DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
}
$previous = @{}
foreach ($name in $values.Keys) {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    [Environment]::SetEnvironmentVariable($name, $values[$name], 'Process')
}
try {
    # Restore only from the installed package cache or the SDK; never contact a feed.
    & dotnet build $project --artifacts-path $artifacts --source $offlineSource -c Release -p:Platform=x64 `
        -p:SelfContained=false -p:NuGetAudit=false '-p:DefaultItemExcludesInProjectFolder=bin/**%3Bobj/**' @assemblyArgument -v:quiet
    if ($LASTEXITCODE -ne 0) { throw 'Isolated offline build failed. The diagnostics above identify any missing cached dependencies.' }
    $testAssemblies = @(Get-ChildItem (Join-Path $artifacts 'bin\ShareRegression') -Recurse -Filter 'ShareRegression.dll')
    if ($testAssemblies.Count -ne 1) { throw 'Expected exactly one isolated ShareRegression.dll file.' }
    $testAssembly = $testAssemblies[0].FullName
    if ($assemblyArgument.Count) {
        $copy = Join-Path ([IO.Path]::GetDirectoryName($testAssembly)) 'Netch.dll'
        if (!(Test-Path -LiteralPath $copy -PathType Leaf) -or
            (Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $NetchAssemblyPath -Algorithm SHA256).Hash) {
            throw 'The test output does not contain the requested Netch assembly.'
        }
    }
    Push-Location $buildRoot
    try {
        & dotnet $testAssembly
        if ($LASTEXITCODE -ne 0) { throw 'Share regression assertions failed.' }
    } finally {
        Pop-Location
    }
} finally {
    foreach ($name in $values.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
    }
    Write-Output "Build and test artifacts: $buildRoot"
}
