param(
    [switch]$Render,
    [Alias('AssemblyPath')]
    [string]$NetchAssemblyPath
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$buildRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('netch-node-editor-' + [Guid]::NewGuid().ToString('N'))
$appProject = Join-Path $repoRoot 'Netch\Netch.csproj'
$appObj = (Join-Path $buildRoot 'app-obj') + [System.IO.Path]::DirectorySeparatorChar
$appOut = (Join-Path $buildRoot 'app') + [System.IO.Path]::DirectorySeparatorChar
$testsObj = (Join-Path $buildRoot 'tests-obj') + [System.IO.Path]::DirectorySeparatorChar
$testsOut = (Join-Path $buildRoot 'tests') + [System.IO.Path]::DirectorySeparatorChar
New-Item -ItemType Directory -Path $buildRoot | Out-Null

if ([string]::IsNullOrWhiteSpace($NetchAssemblyPath)) {
    & dotnet build $appProject -c Release -p:Platform=x64 "-p:BaseIntermediateOutputPath=$appObj" `
        "-p:MSBuildProjectExtensionsPath=$appObj" "-p:OutputPath=$appOut" '-p:DefaultItemExcludes=obj/**' -v:quiet
    if ($LASTEXITCODE -ne 0) { throw 'Isolated Netch Release build failed.' }
    $NetchAssemblyPath = Join-Path $appOut 'Netch.dll'
}
if (!(Test-Path -LiteralPath $NetchAssemblyPath -PathType Leaf)) { throw 'Netch assembly was not found.' }
$NetchAssemblyPath = (Resolve-Path -LiteralPath $NetchAssemblyPath).Path
if ([IO.Path]::GetFileName($NetchAssemblyPath) -ine 'Netch.dll' -or
    [Reflection.AssemblyName]::GetAssemblyName($NetchAssemblyPath).Name -ne 'Netch') {
    throw 'NetchAssemblyPath must identify the exact Netch.dll file.'
}
Write-Output "Netch source assembly: $NetchAssemblyPath"
Write-Output "Netch SHA256: $((Get-FileHash -LiteralPath $NetchAssemblyPath -Algorithm SHA256).Hash)"

$runArguments = @(
    'run', '--project', (Join-Path $PSScriptRoot 'NodeEditorRegression.csproj'), '-c', 'Release',
    "-p:NetchAssemblyPath=$NetchAssemblyPath", "-p:BaseIntermediateOutputPath=$testsObj",
    "-p:MSBuildProjectExtensionsPath=$testsObj", "-p:OutputPath=$testsOut", '-v:quiet'
)
if ($Render) { $runArguments += @('--', '--render') }
& dotnet @runArguments
if ($LASTEXITCODE -ne 0) { throw 'Node editor regression assertions failed.' }
Write-Output "Build and test artifacts: $buildRoot"
