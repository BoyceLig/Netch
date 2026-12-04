param (
    [string] $ArtifactDirectory = (Join-Path $PSScriptRoot 'release'),
    [string] $AioDnsArtifactDirectory,
    [switch] $RecompileAioDns,
    [string] $EvidenceDirectory = (Join-Path ([IO.Path]::GetTempPath()) ('netch-build-regression-' + [Guid]::NewGuid().ToString('N')))
)

# Run with Windows PowerShell 5.1 or PowerShell 7. No Pester, VS, or network is
# needed for the default checks. -RecompileAioDns additionally requires Go/gcc.
# All mutation cases use a disposable checkout; existing outputs are hashed
# before and after, including when a test fails. Evidence is kept for review.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$ArtifactDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactDirectory)
$EvidenceDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($EvidenceDirectory)
if (Test-Path -LiteralPath $EvidenceDirectory) { throw 'EvidenceDirectory must be new, so no existing files can be overwritten.' }
New-Item -ItemType Directory -Path $EvidenceDirectory | Out-Null
$shell = Join-Path $PSHOME 'powershell.exe'
if (-not (Test-Path -LiteralPath $shell)) { $shell = Join-Path $PSHOME 'pwsh.exe' }
$script:passed = 0
$script:skipped = 0

function Assert-Check {
    param ([bool] $Condition, [string] $Message)
    if (-not $Condition) { throw $Message }
}

function Get-ProtectedSnapshot {
    $roots = @('Other\release', 'Other\aiodns', 'Netch\bin', 'Redirector\bin', 'RouteHelper\bin', 'release',
        'Netch\Forms\AboutForm.cs', 'Netch\Forms\AboutForm.Designer.cs', 'Netch\Forms\AboutForm.resx',
        'README.md', 'Storage\README.md', 'Netch\NOTICE.txt', 'Netch\Properties\AssemblyInfo.cs')
    $entries = @(foreach ($relative in $roots) {
        $path = Join-Path $repo $relative
        if (-not (Test-Path -LiteralPath $path)) { "$relative|missing"; continue }
        Get-ChildItem -LiteralPath $path -Recurse -Force -File | Sort-Object FullName | ForEach-Object {
            "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)|$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)"
        }
    })
    return ($entries -join "`n")
}

function Invoke-Check {
    param ([string] $Name, [scriptblock] $Check)
    & $Check
    $script:passed++
    Write-Host "PASS $Name"
}

function Invoke-ScriptCheck {
    param ([string] $Name, [string] $Script, [string[]] $ScriptArguments, [int] $ExpectedExit, [string] $ExpectedText)
    $savedPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = (& $shell -NoProfile -ExecutionPolicy Bypass -File $Script @ScriptArguments 2>&1 | Out-String)
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $savedPreference }
    [IO.File]::WriteAllText((Join-Path $EvidenceDirectory ($Name + '.log')), $output)
    Assert-Check ($code -eq $ExpectedExit) "$Name returned $code, expected $ExpectedExit. $output"
    if ($ExpectedText) { Assert-Check ($output.Contains($ExpectedText)) "$Name did not report '$ExpectedText'. $output" }
    $script:passed++
    Write-Host "PASS $Name (exit $code)"
}

function Assert-Rejected {
    param ([scriptblock] $Action, [string] $ExpectedText)
    $message = $null
    try { & $Action }
    catch { $message = $_.Exception.Message }
    Assert-Check ($null -ne $message -and $message.Contains($ExpectedText)) "Expected rejection '$ExpectedText'; got '$message'."
}

$before = Get-ProtectedSnapshot
[IO.File]::WriteAllText((Join-Path $EvidenceDirectory 'protected-before.txt'), $before)
try {
    . (Join-Path $PSScriptRoot 'build.ps1')
    Invoke-Check 'dot-sourcing only defines helpers' {
        Assert-Check ([bool](Get-Command Assert-NetchCoreArtifacts -ErrorAction SilentlyContinue)) 'Shared helpers were not loaded.'
    }
    Invoke-Check 'publisher bytes and required features' {
        Assert-NetchCoreArtifacts xray $ArtifactDirectory
        Assert-NetchCoreArtifacts singbox $ArtifactDirectory
        Assert-NetchCoreArtifacts mihomo $ArtifactDirectory
        Assert-NetchMihomoLicense
    }
    $actualExpectedExit = 0
    $actualExpectedText = 'Build inputs match'
    try { Assert-NetchOtherArtifacts }
    catch { $actualExpectedExit = 1; $actualExpectedText = $_.Exception.Message }
    foreach ($cached in @($false, $true)) {
        $arguments = @('-ValidateOnly', '-OutputPath', (Join-Path $repo 'release'))
        if ($cached) { $arguments += '-UseCache' }
        Invoke-ScriptCheck ("actual-root-validate-cache-$cached") (Join-Path $repo 'build.ps1') $arguments $actualExpectedExit $actualExpectedText
        $otherArguments = @('-ValidateOnly')
        if ($cached) { $otherArguments += '-UseCache' }
        $otherText = $actualExpectedText
        if ($actualExpectedExit -eq 0) { $otherText = 'Other artifacts match' }
        Invoke-ScriptCheck ("actual-other-validate-cache-$cached") (Join-Path $PSScriptRoot 'build.ps1') $otherArguments $actualExpectedExit $otherText
    }

    $fixture = Join-Path $EvidenceDirectory 'checkout'
    $other = Join-Path $fixture 'Other'
    $release = Join-Path $other 'release'
    New-Item -ItemType Directory -Path $release -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $repo 'build.ps1') -Destination $fixture
    foreach ($name in @('build.ps1', 'versions.psd1')) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $other }
    foreach ($component in @('xray', 'singbox', 'mihomo', 'aiodns')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $component) -Destination $other -Recurse
    }
    Get-ChildItem -LiteralPath $ArtifactDirectory -File | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $release }
    Remove-Item -LiteralPath (Join-Path $release 'aiodns.build.json') -Force -ErrorAction SilentlyContinue
    $package = Join-Path $fixture 'release'
    New-Item -ItemType Directory -Path $package | Out-Null
    $sentinel = Join-Path $package 'keep-existing-package.txt'
    [IO.File]::WriteAllText($sentinel, 'existing package must survive validation and failed builds')
    (Get-Item -LiteralPath $sentinel).IsReadOnly = $true
    $sentinelHash = (Get-FileHash -LiteralPath $sentinel -Algorithm SHA256).Hash
    Invoke-ScriptCheck 'fixture-root-missing-provenance' (Join-Path $fixture 'build.ps1') @('-ValidateOnly', '-OutputPath', $package) 1 'provenance is missing or stale'
    Invoke-ScriptCheck 'fixture-other-missing-provenance' (Join-Path $other 'build.ps1') @('-ValidateOnly') 1 'provenance is missing or stale'
    Invoke-Check 'validation preserves existing read-only package' {
        Assert-Check ((Get-FileHash -LiteralPath $sentinel -Algorithm SHA256).Hash -eq $sentinelHash) 'Validation changed the package.'
    }
    foreach ($component in @('xray', 'singbox', 'mihomo')) {
        $scriptPath = Join-Path $other ($component + '\build.ps1')
        Push-Location $fixture
        try { Invoke-ScriptCheck ($component + '-relative-artifact-directory') $scriptPath @('-ValidateOnly', '-ArtifactDirectory', '.\Other\release') 0 'Using validated' }
        finally { Pop-Location }
        $missingDirectory = Join-Path $fixture ($component + '-missing')
        Invoke-ScriptCheck ($component + '-missing-does-not-download') $scriptPath @('-ValidateOnly', '-ArtifactDirectory', $missingDirectory) 1 'cache is missing'
        Assert-Check (-not (Test-Path -LiteralPath $missingDirectory)) 'ValidateOnly created a missing artifact directory.'
    }

    $untrustedArchiveCheck = Join-Path $EvidenceDirectory 'mihomo-untrusted-archive.ps1'
    $archiveCheckScript = @'
param ([string] $Helper, [string] $OutputDirectory)
function Invoke-WebRequest {
    param ($Uri, $OutFile, $Proxy, [switch] $UseBasicParsing, $ErrorAction)
    [IO.File]::WriteAllText($OutFile, 'untrusted archive fixture')
}
function Expand-Archive { throw 'An unverified archive was extracted.' }
& $Helper -ArtifactDirectory $OutputDirectory
exit $LASTEXITCODE
'@
    [IO.File]::WriteAllText($untrustedArchiveCheck, $archiveCheckScript)
    $untrustedOutput = Join-Path $fixture 'untrusted-mihomo-output'
    Invoke-ScriptCheck 'mihomo-archive-hash-before-extraction' $untrustedArchiveCheck @('-Helper', (Join-Path $other 'mihomo\build.ps1'), '-OutputDirectory', $untrustedOutput) 1 'Mihomo archive does not match the pinned publisher SHA256'
    Assert-Check (-not (Test-Path -LiteralPath $untrustedOutput)) 'An unverified Mihomo archive created an artifact directory.'
    Invoke-ScriptCheck 'mihomo-build-reuses-verified-cache' (Join-Path $other 'mihomo\build.ps1') @() 0 'Using validated Mihomo'

    foreach ($name in @('xray.exe', 'sing-box.exe', 'libcronet.dll', 'mihomo.exe')) {
        $path = Join-Path $release $name
        $backup = Join-Path $EvidenceDirectory ($name + '.original')
        Copy-Item -LiteralPath $path -Destination $backup
        try {
            $stream = [IO.File]::Open($path, [IO.FileMode]::Append, [IO.FileAccess]::Write)
            try { $stream.WriteByte(0x42) }
            finally { $stream.Dispose() }
            $tamperedHash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
            $component = switch ($name) {
                'xray.exe' { 'xray' }
                'sing-box.exe' { 'singbox' }
                'libcronet.dll' { 'singbox' }
                'mihomo.exe' { 'mihomo' }
            }
            Invoke-ScriptCheck ($name + '-changed-publisher-bytes') (Join-Path $other ($component + '\build.ps1')) @('-ValidateOnly') 1 'Pinned publisher SHA256 mismatch'
            if ($component -eq 'mihomo') {
                Invoke-ScriptCheck 'mihomo-build-preserves-mismatched-core' (Join-Path $other 'mihomo\build.ps1') @() 1 'Pinned publisher SHA256 mismatch'
                Invoke-ScriptCheck 'root-rejects-mismatched-mihomo-before-build' (Join-Path $fixture 'build.ps1') @('-UseCache', '-OutputPath', $package) 1 'Pinned publisher SHA256 mismatch'
                Invoke-ScriptCheck 'other-rejects-mismatched-mihomo-before-build' (Join-Path $other 'build.ps1') @('-UseCache') 1 'Pinned publisher SHA256 mismatch'
                Assert-Check ((Get-FileHash -LiteralPath $sentinel -Algorithm SHA256).Hash -eq $sentinelHash) 'Mihomo rejection changed the existing package.'
            }
            Invoke-Check ($name + '-failed-cache-is-preserved') {
                Assert-Check ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -eq $tamperedHash) 'Validation replaced a mismatched user artifact.'
            }
        }
        finally { Copy-Item -LiteralPath $backup -Destination $path -Force }
    }
    $manifestPath = Join-Path $other 'versions.psd1'
    $manifest = [IO.File]::ReadAllText($manifestPath)
    try {
        [IO.File]::WriteAllText($manifestPath, $manifest.Replace("'26.11.9'", "'26.11.8'"))
        Invoke-ScriptCheck 'xray-wrong-reported-version' (Join-Path $other 'xray\build.ps1') @('-ValidateOnly') 1 'the pinned baseline is 26.11.8'
        [IO.File]::WriteAllText($manifestPath, $manifest.Replace("'with_naive_outbound'", "'with_naive_outbound', 'with_netch_regression_missing'"))
        Invoke-ScriptCheck 'singbox-required-tags-enforced' (Join-Path $other 'singbox\build.ps1') @('-ValidateOnly') 1 'missing required build tags: with_netch_regression_missing'
        [IO.File]::WriteAllText($manifestPath, $manifest.Replace("'1.19.34'", "'1.19.33'"))
        Invoke-ScriptCheck 'mihomo-wrong-reported-version' (Join-Path $other 'mihomo\build.ps1') @('-ValidateOnly') 1 'the pinned baseline is 1.19.33'
        [IO.File]::WriteAllText($manifestPath, $manifest.Replace("RequiredBuildTags = @('with_gvisor')", "RequiredBuildTags = @('with_gvisor', 'with_netch_regression_missing')"))
        Invoke-ScriptCheck 'mihomo-required-tags-enforced' (Join-Path $other 'mihomo\build.ps1') @('-ValidateOnly') 1 'missing required build tags: with_netch_regression_missing'
    }
    finally { [IO.File]::WriteAllText($manifestPath, $manifest) }
    $cronet = Join-Path $release 'libcronet.dll'
    Move-Item -LiteralPath $cronet -Destination ($cronet + '.absent')
    try { Invoke-ScriptCheck 'singbox-naive-dll-required' (Join-Path $other 'singbox\build.ps1') @('-ValidateOnly') 1 'Required Windows artifact is missing' }
    finally { Move-Item -LiteralPath ($cronet + '.absent') -Destination $cronet }

    $mihomo = Join-Path $release 'mihomo.exe'
    Move-Item -LiteralPath $mihomo -Destination ($mihomo + '.absent')
    try {
        Invoke-ScriptCheck 'root-mihomo-artifact-required' (Join-Path $fixture 'build.ps1') @('-ValidateOnly', '-OutputPath', $package) 1 'Missing required Other artifact: mihomo.exe'
        Invoke-ScriptCheck 'other-mihomo-artifact-required' (Join-Path $other 'build.ps1') @('-ValidateOnly') 1 'Missing required Other artifact: mihomo.exe'
        Assert-Check ((Get-FileHash -LiteralPath $sentinel -Algorithm SHA256).Hash -eq $sentinelHash) 'Missing Mihomo validation changed the existing package.'
    }
    finally { Move-Item -LiteralPath ($mihomo + '.absent') -Destination $mihomo }

    $licensePath = Join-Path $other $NetchCoreVersions.Mihomo.LicenseFile
    $licenseBytes = [IO.File]::ReadAllBytes($licensePath)
    try {
        [IO.File]::AppendAllText($licensePath, "`nregression license change`n")
        Invoke-ScriptCheck 'mihomo-license-publisher-bytes-required' (Join-Path $other 'mihomo\build.ps1') @('-ValidateOnly') 1 'Mihomo license SHA256 mismatch'
        Invoke-ScriptCheck 'root-rejects-changed-mihomo-license' (Join-Path $fixture 'build.ps1') @('-ValidateOnly', '-OutputPath', $package) 1 'Mihomo license SHA256 mismatch'
    }
    finally { [IO.File]::WriteAllBytes($licensePath, $licenseBytes) }
    Move-Item -LiteralPath $licensePath -Destination ($licensePath + '.absent')
    try {
        Invoke-ScriptCheck 'mihomo-license-required' (Join-Path $other 'mihomo\build.ps1') @('-ValidateOnly') 1 'Required Mihomo license is missing'
        Invoke-ScriptCheck 'root-mihomo-license-required' (Join-Path $fixture 'build.ps1') @('-ValidateOnly', '-OutputPath', $package) 1 'Required Mihomo license is missing'
    }
    finally { Move-Item -LiteralPath ($licensePath + '.absent') -Destination $licensePath }

    Invoke-Check 'PE architecture and DLL validation' {
        $pePath = Join-Path $EvidenceDirectory 'fixture.dll'
        $bytes = New-Object byte[] 256
        [BitConverter]::GetBytes([uint16]0x5a4d).CopyTo($bytes, 0)
        [BitConverter]::GetBytes([uint32]0x80).CopyTo($bytes, 0x3c)
        [BitConverter]::GetBytes([uint32]0x4550).CopyTo($bytes, 0x80)
        [BitConverter]::GetBytes([uint16]0x8664).CopyTo($bytes, 0x84)
        [BitConverter]::GetBytes([uint16]0x2000).CopyTo($bytes, 0x96)
        [BitConverter]::GetBytes([uint16]0x20b).CopyTo($bytes, 0x98)
        [IO.File]::WriteAllBytes($pePath, $bytes)
        Assert-NetchPE $pePath -Dll
        $bytes[0x96] = 0; $bytes[0x97] = 0
        [IO.File]::WriteAllBytes($pePath, $bytes)
        Assert-Rejected { Assert-NetchPE $pePath -Dll } 'Expected a DLL'
        [BitConverter]::GetBytes([uint16]0x14c).CopyTo($bytes, 0x84)
        [IO.File]::WriteAllBytes($pePath, $bytes)
        Assert-Rejected { Assert-NetchPE $pePath } 'Expected Windows amd64'
    }

    if ($RecompileAioDns) {
        $AioDnsArtifactDirectory = Join-Path $EvidenceDirectory 'fresh-aiodns'
        Invoke-NetchAioDnsBuild -DestinationDirectory $AioDnsArtifactDirectory
    }
    if ($AioDnsArtifactDirectory) {
        $AioDnsArtifactDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($AioDnsArtifactDirectory)
        Assert-Check (Test-NetchAioDnsCache $AioDnsArtifactDirectory) 'Supplied AioDNS artifacts do not prove a build of the current source and recipe.'
        foreach ($name in @('aiodns.bin', 'aiodns.build.json')) { Copy-Item -LiteralPath (Join-Path $AioDnsArtifactDirectory $name) -Destination $release -Force }
        Invoke-ScriptCheck 'fixture-root-valid-inputs' (Join-Path $fixture 'build.ps1') @('-ValidateOnly', '-OutputPath', $package, '-UseCache') 0 'Build inputs match'
        Invoke-ScriptCheck 'fixture-other-valid-inputs' (Join-Path $other 'build.ps1') @('-ValidateOnly') 0 'Other artifacts match'
        Assert-Check ((Get-FileHash -LiteralPath $sentinel -Algorithm SHA256).Hash -eq $sentinelHash) 'Successful validation changed the package.'
        $savedOtherRoot = $script:NetchOtherRoot
        $script:NetchOtherRoot = $other
        try {
            $sourceFile = Join-Path $other 'aiodns\main.go'
            $sourceBytes = [IO.File]::ReadAllBytes($sourceFile)
            $sourceTime = (Get-Item -LiteralPath $sourceFile).LastWriteTimeUtc
            try {
                [IO.File]::AppendAllText($sourceFile, "`n// regression source change`n")
                (Get-Item -LiteralPath $sourceFile).LastWriteTimeUtc = $sourceTime
                Invoke-Check 'AioDNS source changes cannot hide behind timestamps' { Assert-Check (-not (Test-NetchAioDnsCache $release)) 'Changed sources accepted as a cache hit.' }
            }
            finally { [IO.File]::WriteAllBytes($sourceFile, $sourceBytes); (Get-Item -LiteralPath $sourceFile).LastWriteTimeUtc = $sourceTime }
            $recipePath = Join-Path $other 'build.ps1'
            $recipeBytes = [IO.File]::ReadAllBytes($recipePath)
            try {
                [IO.File]::AppendAllText($recipePath, "`n# regression recipe change`n")
                Invoke-Check 'AioDNS changed build recipe is stale' { Assert-Check (-not (Test-NetchAioDnsCache $release)) 'Changed build recipe accepted as a cache hit.' }
            }
            finally { [IO.File]::WriteAllBytes($recipePath, $recipeBytes) }
            $binaryPath = Join-Path $release 'aiodns.bin'
            $binaryBytes = [IO.File]::ReadAllBytes($binaryPath)
            try {
                $stream = [IO.File]::Open($binaryPath, [IO.FileMode]::Append, [IO.FileAccess]::Write)
                try { $stream.WriteByte(0x42) } finally { $stream.Dispose() }
                Invoke-Check 'AioDNS changed binary is stale' { Assert-Check (-not (Test-NetchAioDnsCache $release)) 'Changed binary accepted as a cache hit.' }
            }
            finally { [IO.File]::WriteAllBytes($binaryPath, $binaryBytes) }
            $proofPath = Join-Path $release 'aiodns.build.json'
            $proofBytes = [IO.File]::ReadAllBytes($proofPath)
            try {
                [IO.File]::WriteAllText($proofPath, '{not-json')
                Invoke-Check 'malformed AioDNS provenance fails closed' { Assert-Check (-not (Test-NetchAioDnsCache $release)) 'Malformed proof accepted.' }
            }
            finally { [IO.File]::WriteAllBytes($proofPath, $proofBytes) }
            Invoke-Check 'restored AioDNS fixture validates' { Assert-Check (Test-NetchAioDnsCache $release) 'Restored provenance did not validate.' }
        }
        finally { $script:NetchOtherRoot = $savedOtherRoot }

        # These tool stubs exercise orchestration and failure preservation only;
        # they are never presented as actual compilation evidence.
        Copy-Item -LiteralPath (Join-Path $repo 'Storage') -Destination $fixture -Recurse
        foreach ($component in @('Netch', 'Redirector', 'RouteHelper')) {
            $bin = Join-Path $fixture ($component + '\bin\Release')
            New-Item -ItemType Directory -Path $bin -Force | Out-Null
        }
        [IO.File]::WriteAllText((Join-Path $fixture 'Netch\bin\Release\Netch.exe'), 'stale-managed')
        [IO.File]::WriteAllText((Join-Path $fixture 'Redirector\bin\Release\Redirector.bin'), 'stale-native')
        [IO.File]::WriteAllText((Join-Path $fixture 'Redirector\bin\Release\nfapi.dll'), 'stale-nfapi')
        [IO.File]::WriteAllText((Join-Path $fixture 'RouteHelper\bin\Release\RouteHelper.bin'), 'stale-route')
        $tools = Join-Path $EvidenceDirectory 'stub-tools'
        New-Item -ItemType Directory -Path $tools | Out-Null
        $dotnetStub = @'
@echo off
>>"%NETCH_BUILD_REGRESSION_LOG%" echo dotnet %*
if "%1"=="clean" exit /b 0
if "%NETCH_BUILD_REGRESSION_FAIL%"=="dotnet" exit /b 7
>"Netch\bin\Release\Netch.exe" echo fresh-managed
exit /b 0
'@
        $msbuildStub = @'
@echo off
>>"%NETCH_BUILD_REGRESSION_LOG%" echo msbuild %*
if "%NETCH_BUILD_REGRESSION_FAIL%"=="native" exit /b 9
>"Redirector\bin\Release\Redirector.bin" echo fresh-native
>"Redirector\bin\Release\nfapi.dll" echo fresh-nfapi
>"RouteHelper\bin\Release\RouteHelper.bin" echo fresh-route
exit /b 0
'@
        [IO.File]::WriteAllText((Join-Path $tools 'dotnet.cmd'), $dotnetStub.Replace("`n", "`r`n"), [Text.Encoding]::ASCII)
        [IO.File]::WriteAllText((Join-Path $tools 'msbuild.cmd'), $msbuildStub.Replace("`n", "`r`n"), [Text.Encoding]::ASCII)
        $savedEnv = @{}
        foreach ($name in @('PATH', 'ProgramFiles(x86)', 'NETCH_BUILD_REGRESSION_LOG', 'NETCH_BUILD_REGRESSION_FAIL')) { $savedEnv[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
        try {
            $env:PATH = $tools + ';' + $env:PATH
            [Environment]::SetEnvironmentVariable('ProgramFiles(x86)', $tools, 'Process')
            $env:NETCH_BUILD_REGRESSION_LOG = Join-Path $EvidenceDirectory 'stub-invocations.log'
            foreach ($failure in @('dotnet', 'native')) {
                $env:NETCH_BUILD_REGRESSION_FAIL = $failure
                Invoke-ScriptCheck ("failed-$failure-preserves-package") (Join-Path $fixture 'build.ps1') @('-UseCache', '-OutputPath', $package) 1 'failed'
                Assert-Check ((Get-FileHash -LiteralPath $sentinel -Algorithm SHA256).Hash -eq $sentinelHash) 'A failed build deleted the previous package.'
            }
            $env:NETCH_BUILD_REGRESSION_FAIL = ''
            $newPackage = Join-Path $EvidenceDirectory 'nested\fresh-package'
            Invoke-ScriptCheck 'UseCache-rebuilds-app-and-native' (Join-Path $fixture 'build.ps1') @('-UseCache', '-OutputPath', $newPackage) 0 'rebuilding them even with -UseCache'
            Invoke-Check 'absolute nested package uses fresh outputs' {
                Assert-Check ([IO.File]::ReadAllText((Join-Path $newPackage 'Netch.exe')).Contains('fresh-managed')) 'Stale managed cache was packaged.'
                Assert-Check ([IO.File]::ReadAllText((Join-Path $newPackage 'bin\Redirector.bin')).Contains('fresh-native')) 'Stale native cache was packaged.'
                Assert-Check (Test-Path -LiteralPath (Join-Path $newPackage 'bin\libcronet.dll')) 'Naive DLL was omitted from the package.'
                Assert-Check ((Get-FileHash -LiteralPath (Join-Path $newPackage 'bin\mihomo.exe') -Algorithm SHA256).Hash.ToLowerInvariant() -ceq $NetchCoreVersions.Mihomo.ArtifactSHA256['mihomo.exe']) 'Pinned Mihomo binary was omitted or changed in the package.'
                Assert-Check ((Get-FileHash -LiteralPath (Join-Path $newPackage 'bin\mihomo.LICENSE.txt') -Algorithm SHA256).Hash.ToLowerInvariant() -ceq $NetchCoreVersions.Mihomo.LicenseSHA256) 'Upstream Mihomo license was omitted or changed in the package.'
                $invocations = [IO.File]::ReadAllText($env:NETCH_BUILD_REGRESSION_LOG)
                Assert-Check ($invocations.Contains('dotnet clean') -and $invocations.Contains('dotnet publish') -and $invocations.Contains('-target:Rebuild')) 'Fresh build commands were not invoked.'
            }
            Invoke-ScriptCheck 'package-path-cannot-delete-Other' (Join-Path $fixture 'build.ps1') @('-UseCache', '-OutputPath', $other) 1 'overlaps protected build inputs or caches'
        }
        finally { foreach ($name in $savedEnv.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnv[$name], 'Process') } }
    }
    else {
        $script:skipped++
        Write-Host 'SKIP full valid-input/AioDNS/orchestration checks: use -RecompileAioDns or -AioDnsArtifactDirectory with a fresh source/recipe-verified build.'
    }
}
catch {
    Write-Host "Build regression failed: $($_.Exception.Message)" -ForegroundColor Red
    throw
}
finally {
    $after = Get-ProtectedSnapshot
    [IO.File]::WriteAllText((Join-Path $EvidenceDirectory 'protected-after.txt'), $after)
    Assert-Check ($before -ceq $after) 'Protected release outputs, source, or identity files changed during regression checks.'
    Write-Host 'PASS protected release outputs, AioDNS sources and identity files unchanged'
    Write-Host "Evidence: $EvidenceDirectory"
}
Write-Host "Build regression: $script:passed passed, $script:skipped optional groups skipped."
