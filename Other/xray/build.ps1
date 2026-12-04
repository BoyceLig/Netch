param (
    [switch] $ValidateOnly,
    [string] $ArtifactDirectory = (Join-Path $PSScriptRoot '..\release')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\build.ps1') -ValidateOnly:$ValidateOnly
$exitCode = 0
$workRoot = $null
$ArtifactDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactDirectory)

Push-Location $PSScriptRoot
try {
    $baseline = $NetchCoreVersions.Xray
    $targetExe = Join-Path $ArtifactDirectory 'xray.exe'
    if (Test-Path -LiteralPath $targetExe -PathType Leaf) {
        Assert-NetchCoreArtifacts xray $ArtifactDirectory
        Write-Host "Using validated Xray $($baseline.Version) cache: $targetExe"
    }
    elseif ($ValidateOnly) {
        throw "Xray cache is missing: $targetExe"
    }
    else {
        $workRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-xray-' + [Guid]::NewGuid().ToString('N'))
        $downloadDir = Join-Path $workRoot 'download'
        $extractDir = Join-Path $workRoot 'extract'
        New-Item -ItemType Directory -Path $downloadDir, $extractDir | Out-Null
        $archivePath = Join-Path $downloadDir $baseline.Asset
        $downloadUri = "$($baseline.DownloadBase)/$($baseline.Tag)/$($baseline.Asset)"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Write-Host "Downloading pinned Xray $($baseline.Version)..."
        Invoke-WebRequest -Uri $downloadUri -OutFile $archivePath -UseBasicParsing -ErrorAction Stop
        $archiveHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($archiveHash -ne $baseline.ArchiveSHA256) { throw 'Xray archive does not match the pinned publisher SHA256.' }
        Expand-Archive -LiteralPath $archivePath -DestinationPath $extractDir -ErrorAction Stop
        $executables = @(Get-ChildItem -LiteralPath $extractDir -Filter 'xray.exe' -File -Recurse)
        if ($executables.Count -ne 1) { throw 'Expected exactly one xray.exe in the pinned archive.' }
        $candidate = $executables[0]
        Assert-NetchCoreArtifacts xray $candidate.DirectoryName
        # Validation completes before any user artifact can be written.
        New-Item -ItemType Directory -Path $ArtifactDirectory -Force | Out-Null
        if (Test-Path -LiteralPath $targetExe) { throw "Refusing to replace an existing Xray binary: $targetExe" }
        Copy-Item -LiteralPath $candidate.FullName -Destination $targetExe -ErrorAction Stop
        Assert-NetchCoreArtifacts xray $ArtifactDirectory
        Write-Host "Installed validated Xray $($baseline.Version) at $targetExe"
    }
}
catch {
    Write-Host "Xray build failed: $($_.Exception.Message)" -ForegroundColor Red
    $exitCode = 1
}
finally {
    if ($workRoot -and (Test-Path -LiteralPath $workRoot)) {
        Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
    Pop-Location
}
exit $exitCode
