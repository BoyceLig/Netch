param(
    # Optional: exercise an existing integrated assembly without rebuilding it.
    [string]$AssemblyPath,
    [switch]$ProbeOnly,
    [switch]$SkipRender,
    [string]$Filter
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$buildRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('netch-settings-regression-' + [Guid]::NewGuid().ToString('N'))
$appObj = (Join-Path $buildRoot 'app-obj') + [System.IO.Path]::DirectorySeparatorChar
$appOut = (Join-Path $buildRoot 'app') + [System.IO.Path]::DirectorySeparatorChar
$testsObj = (Join-Path $buildRoot 'tests-obj') + [System.IO.Path]::DirectorySeparatorChar
$testsOut = (Join-Path $buildRoot 'sandbox') + [System.IO.Path]::DirectorySeparatorChar
New-Item -ItemType Directory -Path $buildRoot | Out-Null
Write-Output "Build and test artifacts: $buildRoot"

if ([string]::IsNullOrWhiteSpace($AssemblyPath)) {
    & dotnet build (Join-Path $repoRoot 'Netch\Netch.csproj') -c Release -p:Platform=x64 `
        "-p:BaseIntermediateOutputPath=$appObj" "-p:MSBuildProjectExtensionsPath=$appObj" `
        "-p:OutputPath=$appOut" '-p:DefaultItemExcludes=obj/**' -v:quiet
    if ($LASTEXITCODE -ne 0) { throw 'Isolated Netch Release build failed.' }
    $AssemblyPath = Join-Path $appOut 'Netch.dll'
}
$AssemblyPath = (Resolve-Path $AssemblyPath).Path
$assemblyHash = (Get-FileHash -LiteralPath $AssemblyPath -Algorithm SHA256).Hash
Write-Output "Netch source assembly: $AssemblyPath"
Write-Output "Netch SHA256: $assemblyHash"

& dotnet build (Join-Path $PSScriptRoot 'SettingsRegression.csproj') -c Release `
    "-p:NetchAssemblyPath=$AssemblyPath" "-p:BaseIntermediateOutputPath=$testsObj" `
    "-p:MSBuildProjectExtensionsPath=$testsObj" "-p:OutputPath=$testsOut" '-p:EnableDefaultItems=false' -v:quiet
if ($LASTEXITCODE -ne 0) { throw 'Settings regression harness build failed.' }
$sandboxAssembly = Join-Path $testsOut 'Netch.dll'
if (!(Test-Path -LiteralPath $sandboxAssembly -PathType Leaf) -or
    (Get-FileHash -LiteralPath $sandboxAssembly -Algorithm SHA256).Hash -cne $assemblyHash) {
    throw 'The settings sandbox does not contain the specified Netch assembly.'
}

# Only the two real cores are executable by the tests. The cronet companion is
# copied so VerifyAsync can also inspect the Naive feature without connecting.
$coreSandbox = Join-Path $testsOut 'bin'
New-Item -ItemType Directory -Path $coreSandbox | Out-Null
foreach ($name in @('xray.exe', 'sing-box.exe', 'libcronet.dll')) {
    $source = Join-Path $repoRoot "Other\release\$name"
    if (!(Test-Path $source -PathType Leaf)) { throw "Missing test core dependency: $source" }
    Copy-Item $source (Join-Path $coreSandbox $name)
}
[System.IO.File]::WriteAllText((Join-Path $testsOut '.settings-regression-sandbox'), $buildRoot)

$arguments = @()
if ($ProbeOnly) { $arguments += '--probe-only' }
if ($SkipRender) { $arguments += '--skip-render' }
if (![string]::IsNullOrWhiteSpace($Filter)) { $arguments += "--filter=$Filter" }
Push-Location $testsOut
try {
    & (Join-Path $testsOut 'SettingsRegression.exe') @arguments
    $testExitCode = $LASTEXITCODE
}
finally {
    Pop-Location
}
Write-Output "Build and test artifacts: $buildRoot"
if ($testExitCode -ne 0) { throw 'Settings regression assertions failed. See sandbox/results.json.' }
