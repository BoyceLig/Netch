# 强制UTF8编码，避免解析错误
[Console]::InputEncoding = [System.Text.Encoding]::UTF8
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$ErrorActionPreference = 'Stop'
$scriptRoot = Split-Path $MyInvocation.MyCommand.Path -Parent
$exitCode = 0
$workRoot = $null

Push-Location $scriptRoot
try {
    $repoOwner = 'SagerNet'
    $repoName = 'sing-box'
    $releaseUri = "https://api.github.com/repos/$repoOwner/$repoName/releases/latest"
    $targetReleaseDir = Join-Path $scriptRoot '..\release'

    # Keep downloads and extraction outside the repository in a new, empty
    # directory. The archive is inspected only; no downloaded file is run.
    $workRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-singbox-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $workRoot -ErrorAction Stop | Out-Null
    $downloadDir = Join-Path $workRoot 'download'
    $extractDir = Join-Path $workRoot 'extract'
    New-Item -ItemType Directory -Path $downloadDir -ErrorAction Stop | Out-Null
    New-Item -ItemType Directory -Path $extractDir -ErrorAction Stop | Out-Null

    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Write-Host 'Fetching latest sing-box release metadata...'
    $latestRelease = Invoke-RestMethod -Uri $releaseUri -UseBasicParsing -ErrorAction Stop
    $tagName = [string]$latestRelease.tag_name
    if ([string]::IsNullOrWhiteSpace($tagName)) {
        throw 'The sing-box release metadata did not contain a tag name.'
    }

    $version = $tagName.TrimStart('v', 'V')
    try {
        $parsedVersion = [Version]$version
    }
    catch {
        throw "Unsupported sing-box release tag: $tagName"
    }
    if ($parsedVersion -lt [Version]'1.13.0') {
        throw "sing-box $version is too old for Naive support; version 1.13.0 or newer is required."
    }

    $assetName = "sing-box-$version-windows-amd64.zip"
    $asset = @($latestRelease.assets | Where-Object { $_.name -eq $assetName }) | Select-Object -First 1
    if (-Not $asset -or [string]::IsNullOrWhiteSpace([string]$asset.browser_download_url)) {
        throw "Failed to find the official Windows amd64 asset $assetName in release $tagName."
    }

    $archivePath = Join-Path $downloadDir $assetName
    Write-Host "Downloading $assetName..."
    Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $archivePath -UseBasicParsing -ErrorAction Stop
    if (-Not (Test-Path -LiteralPath $archivePath -PathType Leaf)) {
        throw "Download failed: $archivePath was not created."
    }

    Write-Host 'Extracting sing-box archive...'
    Expand-Archive -LiteralPath $archivePath -DestinationPath $extractDir -Force -ErrorAction Stop

    $archiveExe = Get-ChildItem -LiteralPath $extractDir -Filter 'sing-box.exe' -File -Recurse |
        Select-Object -First 1
    if (-Not $archiveExe) {
        throw "Extraction failed: sing-box.exe was not found in $assetName."
    }

    # Windows Naive support requires libcronet.dll next to sing-box.exe. Copy
    # every DLL shipped beside the official executable, plus libcronet.dll if
    # the archive places it elsewhere, so future companion DLLs are retained.
    $companionDlls = @(Get-ChildItem -LiteralPath $archiveExe.DirectoryName -Filter '*.dll' -File)
    $cronet = Get-ChildItem -LiteralPath $extractDir -Filter 'libcronet.dll' -File -Recurse |
        Select-Object -First 1
    if (-Not $cronet) {
        throw "The official $assetName archive does not contain required libcronet.dll."
    }
    if (-Not (@($companionDlls | Where-Object { $_.FullName -eq $cronet.FullName }).Count)) {
        $companionDlls += $cronet
    }

    New-Item -ItemType Directory -Path $targetReleaseDir -Force | Out-Null
    $targetExePath = Join-Path $targetReleaseDir 'sing-box.exe'
    Copy-Item -LiteralPath $archiveExe.FullName -Destination $targetExePath -Force -ErrorAction Stop
    foreach ($dll in $companionDlls) {
        Copy-Item -LiteralPath $dll.FullName -Destination (Join-Path $targetReleaseDir $dll.Name) -Force -ErrorAction Stop
    }

    if (-Not (Test-Path -LiteralPath $targetExePath -PathType Leaf)) {
        throw "Failed to install sing-box.exe at $targetExePath."
    }
    $targetCronetPath = Join-Path $targetReleaseDir 'libcronet.dll'
    if (-Not (Test-Path -LiteralPath $targetCronetPath -PathType Leaf)) {
        throw "Failed to install required libcronet.dll at $targetCronetPath."
    }

    Write-Host "Success: sing-box $version and companion DLLs installed in $targetReleaseDir"
}
catch {
    Write-Host "sing-box build failed: $($_.Exception.Message)" -ForegroundColor Red
    $exitCode = 1
}
finally {
    if ($workRoot -and (Test-Path -LiteralPath $workRoot)) {
        Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
    Pop-Location
}

exit $exitCode
