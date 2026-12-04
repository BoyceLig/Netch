param(
    [string]$NetchAssemblyPath,
    # Optional matching v1.14.7 source tree: read-only constructor/schema assertions.
    [string]$SingboxSourcePath
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
if (![string]::IsNullOrWhiteSpace($NetchAssemblyPath)) {
    if (!(Test-Path -LiteralPath $NetchAssemblyPath -PathType Leaf)) { throw "Netch assembly does not exist: $NetchAssemblyPath" }
    $NetchAssemblyPath = (Resolve-Path -LiteralPath $NetchAssemblyPath).Path
    if ([IO.Path]::GetFileName($NetchAssemblyPath) -cne 'Netch.dll') { throw 'NetchAssemblyPath must identify the exact prebuilt Netch.dll file.' }
    if ([Reflection.AssemblyName]::GetAssemblyName($NetchAssemblyPath).Name -cne 'Netch') { throw 'NetchAssemblyPath is not a Netch assembly.' }
}
if (![string]::IsNullOrWhiteSpace($SingboxSourcePath)) {
    if (!(Test-Path -LiteralPath (Join-Path $SingboxSourcePath 'option\hysteria2.go') -PathType Leaf)) { throw 'SingboxSourcePath must be the matching sing-box v1.14.7 source root.' }
    $SingboxSourcePath = (Resolve-Path -LiteralPath $SingboxSourcePath).Path
}
$buildRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-singbox-regression-' + [Guid]::NewGuid().ToString('N'))
$appObj = (Join-Path $buildRoot 'app-obj') + [IO.Path]::DirectorySeparatorChar
$appOut = (Join-Path $buildRoot 'app') + [IO.Path]::DirectorySeparatorChar
$testsObj = (Join-Path $buildRoot 'tests-obj') + [IO.Path]::DirectorySeparatorChar
$testsOut = (Join-Path $buildRoot 'sandbox') + [IO.Path]::DirectorySeparatorChar
New-Item -ItemType Directory -Path $buildRoot | Out-Null
Write-Output "Build and test artifacts: $buildRoot"
if ([string]::IsNullOrWhiteSpace($NetchAssemblyPath)) {
    & dotnet build (Join-Path $repoRoot 'Netch\Netch.csproj') -c Release -p:Platform=x64 `
        "-p:BaseIntermediateOutputPath=$appObj" "-p:MSBuildProjectExtensionsPath=$appObj" `
        "-p:OutputPath=$appOut" '-p:DefaultItemExcludes=obj/**' -v:quiet
    if ($LASTEXITCODE -ne 0) { throw 'Isolated Netch build failed.' }
    $NetchAssemblyPath = Join-Path $appOut 'Netch.dll'
}
Write-Output "Netch source assembly: $NetchAssemblyPath"
Write-Output "Netch SHA256: $((Get-FileHash -LiteralPath $NetchAssemblyPath -Algorithm SHA256).Hash)"
& dotnet build (Join-Path $PSScriptRoot 'SingboxRegression.csproj') -c Release `
    "-p:NetchAssemblyPath=$NetchAssemblyPath" "-p:BaseIntermediateOutputPath=$testsObj" `
    "-p:MSBuildProjectExtensionsPath=$testsObj" "-p:OutputPath=$testsOut" -v:quiet
if ($LASTEXITCODE -ne 0) { throw 'Sing-box regression harness build failed.' }
$coreSandbox = Join-Path $testsOut 'bin'
New-Item -ItemType Directory -Path $coreSandbox | Out-Null
foreach ($name in @('sing-box.exe', 'libcronet.dll')) {
    $source = Join-Path $repoRoot "Other\release\$name"
    if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing fixed-core dependency: $source" }
    Copy-Item -LiteralPath $source -Destination (Join-Path $coreSandbox $name)
    Write-Output "$name SHA256: $((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash)"
}
[IO.File]::WriteAllText((Join-Path $testsOut '.singbox-regression-sandbox'), $buildRoot)
$arguments = @()
if (![string]::IsNullOrWhiteSpace($SingboxSourcePath)) { $arguments += @('--source', $SingboxSourcePath) }
Push-Location $testsOut
try {
    & (Join-Path $testsOut 'SingboxRegression.exe') @arguments
    $testExitCode = $LASTEXITCODE
}
finally { Pop-Location }
Write-Output "Build and test artifacts: $buildRoot"
if ($testExitCode -ne 0) { throw 'Sing-box regression assertions failed. See sandbox/results.json.' }
