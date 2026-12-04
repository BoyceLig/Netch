param (
    [switch] $UseCache,
    [switch] $ValidateOnly
)

$ErrorActionPreference = 'Stop'
$script:NetchOtherRoot = $PSScriptRoot
$script:NetchCoreVersions = Import-PowerShellDataFile (Join-Path $PSScriptRoot 'versions.psd1')
if ($NetchCoreVersions.ManifestVersion -ne 1 -or $NetchCoreVersions.Architecture -ne 'windows/amd64') {
    throw 'Unsupported Other/versions.psd1 manifest format or architecture.'
}

function Assert-NetchPE {
    param ([Parameter(Mandatory)][string] $Path, [switch] $Dll)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Required Windows artifact is missing: $Path" }
    $stream = [IO.File]::OpenRead($Path)
    $reader = New-Object IO.BinaryReader($stream)
    try {
        if ($stream.Length -lt 64 -or $reader.ReadUInt16() -ne 0x5a4d) {
            throw "Not a Windows PE file: $Path"
        }
        $stream.Position = 0x3c
        $peOffset = $reader.ReadUInt32()
        if ($peOffset -gt ($stream.Length - 26)) { throw "Invalid PE header: $Path" }
        $stream.Position = $peOffset
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) {
            throw "Expected Windows amd64 PE architecture: $Path"
        }
        $stream.Position = $peOffset + 22
        $characteristics = $reader.ReadUInt16()
        if ($Dll -and -not ($characteristics -band 0x2000)) { throw "Expected a DLL: $Path" }
        $stream.Position = $peOffset + 24
        if ($reader.ReadUInt16() -ne 0x20b) { throw "Expected PE32+ format: $Path" }
    }
    finally { $reader.Dispose() }
}

function Get-NetchCoreVersionOutput {
    param (
        [Parameter(Mandatory)][string] $Path,
        [ValidateSet('version', '-v')][string] $VersionArgument = 'version'
    )

    # Only the version command is run, from a new empty working directory.
    # Never start a proxy or load a user's configuration to validate a cache.
    $workRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-version-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $workRoot | Out-Null
    $process = New-Object Diagnostics.Process
    try {
        $process.StartInfo = New-Object Diagnostics.ProcessStartInfo
        $process.StartInfo.FileName = [IO.Path]::GetFullPath($Path)
        $process.StartInfo.Arguments = $VersionArgument
        $process.StartInfo.WorkingDirectory = $workRoot
        $process.StartInfo.UseShellExecute = $false
        $process.StartInfo.CreateNoWindow = $true
        $process.StartInfo.RedirectStandardOutput = $true
        $process.StartInfo.RedirectStandardError = $true
        [void]$process.Start()
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(15000)) {
            $process.Kill()
            throw "Version command timed out: $Path"
        }
        $output = $stdout.Result + $stderr.Result
        if ($process.ExitCode -ne 0) { throw "Version command failed for ${Path}: $output" }
        return $output
    }
    finally {
        $process.Dispose()
        Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Assert-NetchCoreArtifacts {
    param (
        [Parameter(Mandatory)][ValidateSet('xray', 'singbox', 'mihomo')][string] $Component,
        [string] $Directory = (Join-Path $NetchOtherRoot 'release')
    )

    switch ($Component) {
        'xray' { $baseline = $NetchCoreVersions.Xray; $required = @('xray.exe') }
        'singbox' { $baseline = $NetchCoreVersions.SingBox; $required = @('sing-box.exe') + $baseline.CompanionDlls }
        'mihomo' { $baseline = $NetchCoreVersions.Mihomo; $required = @('mihomo.exe') }
    }
    foreach ($name in $required) {
        $expectedHash = $baseline.ArtifactSHA256[$name]
        if ($expectedHash -notmatch '^[0-9a-f]{64}$') { throw "Missing pinned publisher artifact SHA256 for $name in Other/versions.psd1." }
        $path = Join-Path $Directory $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Required Windows artifact is missing: $path" }
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $expectedHash) {
            throw "Pinned publisher SHA256 mismatch for $path. Existing binaries are preserved; supply the artifact from the pinned release."
        }
    }

    if ($Component -eq 'xray') {
        $exe = Join-Path $Directory 'xray.exe'
        Assert-NetchPE $exe
        $output = Get-NetchCoreVersionOutput $exe
        if ($output -notmatch '(?m)^Xray ([^\s]+) ') { throw "Unrecognized Xray version output: $exe" }
        $actualVersion = $Matches[1]
        if ($output -notmatch 'windows/amd64') { throw "Xray must target windows/amd64: $exe" }
    }
    elseif ($Component -eq 'singbox') {
        $exe = Join-Path $Directory 'sing-box.exe'
        Assert-NetchPE $exe
        foreach ($dll in $baseline.CompanionDlls) { Assert-NetchPE (Join-Path $Directory $dll) -Dll }
        $output = Get-NetchCoreVersionOutput $exe
        if ($output -notmatch '(?m)^sing-box version ([^\s]+)') { throw "Unrecognized sing-box version output: $exe" }
        $actualVersion = $Matches[1]
        if ($output -notmatch '(?m)^Environment: .* windows/amd64\s*$') {
            throw "sing-box must target windows/amd64: $exe"
        }
        if ($output -notmatch '(?m)^Tags: ([^\r\n]+)') { throw "sing-box does not report build tags: $exe" }
        $tags = @($Matches[1].Split(',') | ForEach-Object { $_.Trim() })
        $missingTags = @($baseline.RequiredBuildTags | Where-Object { $_ -notin $tags })
        if ($missingTags.Count) { throw "sing-box is missing required build tags: $($missingTags -join ', ')" }
    }
    elseif ($Component -eq 'mihomo') {
        $exe = Join-Path $Directory 'mihomo.exe'
        Assert-NetchPE $exe
        $output = Get-NetchCoreVersionOutput $exe -VersionArgument '-v'
        if ($output -notmatch '(?m)^Mihomo Meta v([^\s]+) windows amd64 ') {
            throw "Unrecognized Mihomo version or windows/amd64 output: $exe"
        }
        $actualVersion = $Matches[1]
        if ($output -notmatch '(?m)^Use tags: ([^\r\n]+)') { throw "Mihomo does not report build tags: $exe" }
        $tags = @($Matches[1] -split '[,\s]+' | Where-Object { $_ })
        $missingTags = @($baseline.RequiredBuildTags | Where-Object { $_ -notin $tags })
        if ($missingTags.Count) { throw "Mihomo is missing required build tags: $($missingTags -join ', ')" }
    }

    if ($actualVersion -cne $baseline.Version) {
        throw "$exe reports $actualVersion; the pinned baseline is $($baseline.Version). Existing binaries are preserved; select any version change explicitly in Other/versions.psd1 and provide matching artifacts."
    }
}

function Assert-NetchCachedCores {
    $releaseDir = Join-Path $NetchOtherRoot 'release'
    if (Test-Path -LiteralPath (Join-Path $releaseDir 'xray.exe') -PathType Leaf) {
        Assert-NetchCoreArtifacts xray $releaseDir
    }
    if (Test-Path -LiteralPath (Join-Path $releaseDir 'sing-box.exe') -PathType Leaf) {
        Assert-NetchCoreArtifacts singbox $releaseDir
    }
    if (Test-Path -LiteralPath (Join-Path $releaseDir 'mihomo.exe') -PathType Leaf) {
        Assert-NetchCoreArtifacts mihomo $releaseDir
    }
}

function Assert-NetchMihomoLicense {
    $license = Join-Path $NetchOtherRoot $NetchCoreVersions.Mihomo.LicenseFile
    if (-not (Test-Path -LiteralPath $license -PathType Leaf)) { throw "Required Mihomo license is missing: $license" }
    if ($NetchCoreVersions.Mihomo.LicenseSHA256 -notmatch '^[0-9a-f]{64}$' -or
        (Get-FileHash -LiteralPath $license -Algorithm SHA256).Hash.ToLowerInvariant() -cne $NetchCoreVersions.Mihomo.LicenseSHA256) {
        throw "Pinned upstream Mihomo license SHA256 mismatch: $license"
    }
}

function Get-NetchAioDnsInputs {
    $sourceRoot = Join-Path $NetchOtherRoot 'aiodns'
    $files = @(Get-ChildItem -LiteralPath $sourceRoot -File -Recurse | Sort-Object FullName | ForEach-Object {
        [ordered]@{
            Path = $_.FullName.Substring($sourceRoot.Length + 1).Replace('\', '/')
            SHA256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    })
    if (-not $files.Count) { throw "AioDNS sources are missing: $sourceRoot" }
    $text = ($files | ForEach-Object { $_.SHA256 + '  ' + $_.Path }) -join "`n"
    $hasher = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($hasher.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))).Replace('-', '').ToLowerInvariant() }
    finally { $hasher.Dispose() }
    return @{ SourceSHA256 = $hash; Files = $files }
}

function Test-NetchAioDnsBuildInfo {
    param ([string] $BuildInfo)

    foreach ($pattern in @('(?m)^\s*path\s+aiodns\s*$', '(?m)^\s*build\s+-buildmode=c-shared\s*$',
        '(?m)^\s*build\s+CGO_ENABLED=1\s*$', '(?m)^\s*build\s+GOARCH=amd64\s*$',
        '(?m)^\s*build\s+GOOS=windows\s*$')) {
        if ($BuildInfo -notmatch $pattern) { return $false }
    }
    return $true
}

function Test-NetchAioDnsCache {
    param ([string] $Directory = (Join-Path $NetchOtherRoot 'release'))

    $binary = Join-Path $Directory 'aiodns.bin'
    $provenancePath = Join-Path $Directory 'aiodns.build.json'
    if (-not (Test-Path -LiteralPath $binary -PathType Leaf) -or -not (Test-Path -LiteralPath $provenancePath -PathType Leaf)) {
        return $false
    }
    try {
        $provenance = Get-Content -LiteralPath $provenancePath -Raw | ConvertFrom-Json
        if ($provenance.FormatVersion -ne 2 -or $provenance.Architecture -ne 'windows/amd64') { return $false }
        $recipeHash = (Get-FileHash -LiteralPath (Join-Path $NetchOtherRoot 'build.ps1') -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($provenance.BuildRecipeSHA256 -cne $recipeHash -or -not (Test-NetchAioDnsBuildInfo $provenance.BuildInfo)) { return $false }
        Assert-NetchPE $binary -Dll
        $source = Get-NetchAioDnsInputs
        return ($provenance.SourceSHA256 -eq $source.SourceSHA256 -and
            $provenance.BinarySHA256 -eq (Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash.ToLowerInvariant())
    }
    catch { return $false }
}

function Invoke-NetchAioDnsBuild {
    param ([string] $DestinationDirectory = (Join-Path $NetchOtherRoot 'release'))

    if (-not (Get-Command go -ErrorAction SilentlyContinue)) { throw 'AioDNS requires Go on PATH.' }
    if (-not (Get-Command gcc -ErrorAction SilentlyContinue)) { throw 'AioDNS requires MinGW-w64 gcc on PATH.' }
    $source = Get-NetchAioDnsInputs
    $goVersion = (& go version) -join ' '
    if ($LASTEXITCODE -ne 0) { throw 'Could not determine the Go version.' }
    $compiler = (Get-Command gcc).Source
    $compilerVersion = @(& $compiler --version)[0]
    if ($LASTEXITCODE -ne 0) { throw 'Could not determine the gcc version.' }
    $recipeHash = (Get-FileHash -LiteralPath (Join-Path $NetchOtherRoot 'build.ps1') -Algorithm SHA256).Hash.ToLowerInvariant()
    $workRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-aiodns-' + [Guid]::NewGuid().ToString('N'))
    $sourceRoot = Join-Path $workRoot 'aiodns'
    $outputRoot = Join-Path $workRoot 'release'
    New-Item -ItemType Directory -Path $sourceRoot, $outputRoot | Out-Null
    $savedEnvironment = @{}
    foreach ($name in @('CGO_ENABLED', 'GOROOT_FINAL', 'GOOS', 'GOARCH', 'CC', 'GOCACHE', 'GOWORK', 'GOFLAGS', 'GOTOOLCHAIN')) {
        $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    }
    Push-Location $workRoot
    try {
        # Do not consume a workspace, compiler selection, flags, or compiled
        # cache from the caller, and never auto-install another Go toolchain.
        $env:CC = $compiler
        $env:GOCACHE = Join-Path $workRoot 'go-cache'
        $env:GOWORK = 'off'
        $env:GOFLAGS = ''
        $env:GOTOOLCHAIN = 'local'
        Copy-Item -Path (Join-Path $NetchOtherRoot 'aiodns\*') -Destination $sourceRoot -Recurse -Force
        foreach ($file in $source.Files) {
            if ((Get-FileHash -LiteralPath (Join-Path $sourceRoot $file.Path) -Algorithm SHA256).Hash.ToLowerInvariant() -ne $file.SHA256) {
                throw "AioDNS source changed while taking the build snapshot: $($file.Path)"
            }
        }
        Write-Host 'Building AioDNS from a verified source snapshot in isolated output'
        & (Join-Path $sourceRoot 'build.ps1')
        if (-not $? -or $LASTEXITCODE -ne 0) { throw "AioDNS build failed with exit code $LASTEXITCODE" }
        $binary = Join-Path $outputRoot 'aiodns.bin'
        Assert-NetchPE $binary -Dll
        $buildInfo = (& go version -m $binary) -join "`n"
        if ($LASTEXITCODE -ne 0 -or -not (Test-NetchAioDnsBuildInfo $buildInfo)) {
            throw 'The isolated AioDNS output has unexpected Go build metadata.'
        }
        if ((Get-NetchAioDnsInputs).SourceSHA256 -ne $source.SourceSHA256) { throw 'AioDNS source changed during the build; retry.' }
        $provenance = [ordered]@{
            FormatVersion = 2
            Architecture = 'windows/amd64'
            BuildRecipeSHA256 = $recipeHash
            SourceSHA256 = $source.SourceSHA256
            Sources = $source.Files
            BinarySHA256 = (Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash.ToLowerInvariant()
            GoVersion = $goVersion
            CompilerVersion = $compilerVersion
            BuildScript = 'Other/aiodns/build.ps1'
            BuildInfo = $buildInfo
        }
        $provenancePath = Join-Path $outputRoot 'aiodns.build.json'
        [IO.File]::WriteAllText($provenancePath, ($provenance | ConvertTo-Json -Depth 8), (New-Object Text.UTF8Encoding($false)))
        if (-not (Test-NetchAioDnsCache $outputRoot)) { throw 'AioDNS output failed source/provenance validation.' }
        New-Item -ItemType Directory -Path $DestinationDirectory -Force | Out-Null
        Copy-Item -LiteralPath $binary -Destination (Join-Path $DestinationDirectory 'aiodns.bin') -Force
        $header = Join-Path $outputRoot 'aiodns.h'
        if (Test-Path -LiteralPath $header -PathType Leaf) { Copy-Item -LiteralPath $header -Destination $DestinationDirectory -Force }
        # Write provenance last so interrupted copies can never validate as a cache hit.
        Copy-Item -LiteralPath $provenancePath -Destination (Join-Path $DestinationDirectory 'aiodns.build.json') -Force
        Write-Host "Validated AioDNS source $($source.SourceSHA256), binary $($provenance.BinarySHA256)"
    }
    finally {
        foreach ($name in $savedEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process') }
        Pop-Location
        Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Assert-NetchOtherArtifacts {
    $releaseDir = Join-Path $NetchOtherRoot 'release'
    foreach ($name in @('aiodns.bin', 'GeoLite2-Country.mmdb', 'pcap2socks.exe', 'wintun.dll', 'xray.exe', 'sing-box.exe', 'mihomo.exe') + $NetchCoreVersions.SingBox.CompanionDlls) {
        if (-not (Test-Path -LiteralPath (Join-Path $releaseDir $name) -PathType Leaf)) { throw "Missing required Other artifact: $name" }
    }
    Assert-NetchCoreArtifacts xray $releaseDir
    Assert-NetchCoreArtifacts singbox $releaseDir
    Assert-NetchCoreArtifacts mihomo $releaseDir
    Assert-NetchMihomoLicense
    Assert-NetchPE (Join-Path $releaseDir 'pcap2socks.exe')
    Assert-NetchPE (Join-Path $releaseDir 'wintun.dll') -Dll
    if (-not (Test-NetchAioDnsCache $releaseDir)) { throw 'AioDNS source/binary provenance is missing or stale; rebuild Other components before packaging.' }
}

# The root and core scripts dot-source these shared manifest/validation helpers.
# Dot-sourcing does not clean, download, build, or modify any artifact.
if ($MyInvocation.InvocationName -eq '.') { return }

Push-Location $PSScriptRoot
try {
    Assert-NetchCachedCores
    if ($ValidateOnly) {
        Assert-NetchOtherArtifacts
        Write-Host 'Other artifacts match the pinned versions, architecture, features and AioDNS provenance.'
    }
    else {
        # Never clean release here: it may contain explicitly supplied user cores.
        New-Item -ItemType Directory -Path 'release' -Force | Out-Null
        if (-not $UseCache -or -not (Test-NetchAioDnsCache)) { Invoke-NetchAioDnsBuild }
        else { Write-Host 'Using source-verified AioDNS cache' }

        $components = @(
            @{ Name = 'GeoLite2-Country'; Output = 'GeoLite2-Country.mmdb' },
            @{ Name = 'pcap2socks'; Output = 'pcap2socks.exe' },
            @{ Name = 'mihomo'; Output = 'mihomo.exe' },
            @{ Name = 'singbox'; Output = 'sing-box.exe' },
            @{ Name = 'wintun'; Output = 'wintun.dll' },
            @{ Name = 'xray'; Output = 'xray.exe' }
        )
        foreach ($component in $components) {
            # Core scripts always validate/reuse existing binaries, even without
            # UseCache. A mismatched user core is never replaced or downgraded.
            if ($component.Name -in @('xray', 'singbox', 'mihomo') -or -not $UseCache -or
                -not (Test-Path -LiteralPath (Join-Path 'release' $component.Output) -PathType Leaf)) {
                Write-Host "Building $($component.Name)"
                & (Join-Path $PSScriptRoot ($component.Name + '\build.ps1'))
                if (-not $? -or $LASTEXITCODE -ne 0) { throw "Build $($component.Name) failed with exit code $LASTEXITCODE" }
                Set-Location $PSScriptRoot
            }
        }
        Assert-NetchOtherArtifacts
        Get-ChildItem -LiteralPath 'release' -File | ForEach-Object {
            Write-Host "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()) $($_.Name)"
        }
    }
}
catch {
    Write-Host "Other build failed: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
finally { Pop-Location }
exit 0
