param (
    [switch] $ValidateOnly,
    [string] $ArtifactDirectory = (Join-Path $PSScriptRoot '..\release'),
    [uri] $Proxy = 'http://127.0.0.1:7897'
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\build.ps1') -ValidateOnly:$ValidateOnly
$exitCode = 0
$workRoot = $null
$ArtifactDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactDirectory)

Push-Location $PSScriptRoot
try {
    $baseline = $NetchCoreVersions.Mihomo
    $targetExe = Join-Path $ArtifactDirectory 'mihomo.exe'
    Assert-NetchMihomoLicense
    if (Test-Path -LiteralPath $targetExe) {
        Assert-NetchCoreArtifacts mihomo $ArtifactDirectory
        Write-Host "Using validated Mihomo $($baseline.Version) cache: $targetExe"
    }
    elseif ($ValidateOnly) {
        throw "Mihomo cache is missing: $targetExe"
    }
    else {
        $workRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-mihomo-' + [Guid]::NewGuid().ToString('N'))
        $downloadDir = Join-Path $workRoot 'download'
        $extractDir = Join-Path $workRoot 'extract'
        $verifyDir = Join-Path $workRoot 'verify'
        New-Item -ItemType Directory -Path $downloadDir, $extractDir, $verifyDir | Out-Null
        $archivePath = Join-Path $downloadDir $baseline.Asset
        $downloadUri = "$($baseline.DownloadBase)/$($baseline.Tag)/$($baseline.Asset)"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Write-Host "Downloading pinned Mihomo $($baseline.Version)..."
        Invoke-WebRequest -Uri $downloadUri -OutFile $archivePath -Proxy $Proxy -UseBasicParsing -ErrorAction Stop
        $archiveHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($archiveHash -cne $baseline.ArchiveSHA256) { throw 'Mihomo archive does not match the pinned publisher SHA256.' }
        Expand-Archive -LiteralPath $archivePath -DestinationPath $extractDir -ErrorAction Stop
        $executables = @(Get-ChildItem -LiteralPath $extractDir -Filter 'mihomo-windows-amd64-v1.exe' -File -Recurse)
        if ($executables.Count -ne 1) { throw 'Expected exactly one mihomo-windows-amd64-v1.exe in the pinned archive.' }
        $candidate = Join-Path $verifyDir 'mihomo.exe'
        [IO.File]::Copy($executables[0].FullName, $candidate, $false)
        Assert-NetchCoreArtifacts mihomo $verifyDir
        # Validate before creating output, then use a non-overwriting copy so
        # even a concurrently supplied user core cannot be replaced.
        New-Item -ItemType Directory -Path $ArtifactDirectory -Force | Out-Null
        if (Test-Path -LiteralPath $targetExe) { throw "Refusing to replace an existing Mihomo binary: $targetExe" }
        [IO.File]::Copy($candidate, $targetExe, $false)
        Assert-NetchCoreArtifacts mihomo $ArtifactDirectory
        Write-Host "Installed validated Mihomo $($baseline.Version) at $targetExe"
    }
}
catch {
    Write-Host "Mihomo build failed: $($_.Exception.Message)" -ForegroundColor Red
    $exitCode = 1
}
finally {
    if ($workRoot -and (Test-Path -LiteralPath $workRoot)) {
        Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
    Pop-Location
}
exit $exitCode
