<#
.SYNOPSIS
Runs the AioDNS production module's loopback lifecycle tests with the local Go toolchain.
#>
param([switch]$SkipRace)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$moduleRoot = Join-Path $repoRoot 'Other\aiodns'
if (!(Test-Path -LiteralPath (Join-Path $moduleRoot 'shutdown_test.go') -PathType Leaf)) {
    throw 'AioDNS lifecycle tests are missing from the production module.'
}
$compiler = (Get-Command gcc -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-aiodns-regression-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$values = @{
    GOTOOLCHAIN = 'local'; GOWORK = 'off'; GOPROXY = 'off'; GOSUMDB = 'off';
    CGO_ENABLED = '1'; GOOS = 'windows'; GOARCH = 'amd64'; CC = $compiler;
    GOCACHE = (Join-Path $testRoot 'go-cache')
}
$previous = @{}
foreach ($name in $values.Keys) {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    [Environment]::SetEnvironmentVariable($name, $values[$name], 'Process')
}
try {
    $arguments = @('-C', $moduleRoot, 'test', '-mod=readonly', '-count=1', '-timeout=90s')
    if (!$SkipRace) { $arguments += '-race' }
    $arguments += './...'
    & go @arguments
    if ($LASTEXITCODE -ne 0) { throw 'AioDNS lifecycle tests failed.' }
} finally {
    foreach ($name in $values.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
    }
    Write-Output "Build and test artifacts: $testRoot"
}
