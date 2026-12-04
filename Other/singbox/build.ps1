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
    $baseline = $NetchCoreVersions.SingBox
    $targetExe = Join-Path $ArtifactDirectory 'sing-box.exe'
    if (Test-Path -LiteralPath $targetExe -PathType Leaf) {
        Assert-NetchCoreArtifacts singbox $ArtifactDirectory
        Write-Host "Using validated sing-box $($baseline.Version) cache: $targetExe"
    }
    elseif ($ValidateOnly) {
        throw "sing-box cache is missing: $targetExe"
    }
    else {
        $workRoot = Join-Path ([IO.Path]::GetTempPath()) ('netch-singbox-' + [Guid]::NewGuid().ToString('N'))
        $downloadDir = Join-Path $workRoot 'download'
        $extractDir = Join-Path $workRoot 'extract'
        $verifyDir = Join-Path $workRoot 'verify'
        New-Item -ItemType Directory -Path $downloadDir, $extractDir, $verifyDir | Out-Null
        $archivePath = Join-Path $downloadDir $baseline.Asset
        $downloadUri = "$($baseline.DownloadBase)/$($baseline.Tag)/$($baseline.Asset)"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Write-Host "Downloading pinned sing-box $($baseline.Version)..."
        Invoke-WebRequest -Uri $downloadUri -OutFile $archivePath -UseBasicParsing -ErrorAction Stop
        $archiveHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($archiveHash -ne $baseline.ArchiveSHA256) { throw 'sing-box archive does not match the pinned publisher SHA256.' }
        Expand-Archive -LiteralPath $archivePath -DestinationPath $extractDir -ErrorAction Stop
        $executables = @(Get-ChildItem -LiteralPath $extractDir -Filter 'sing-box.exe' -File -Recurse)
        if ($executables.Count -ne 1) { throw 'Expected exactly one sing-box.exe in the pinned archive.' }
        $candidate = $executables[0]
        $companionDlls = @(Get-ChildItem -LiteralPath $candidate.DirectoryName -Filter '*.dll' -File)
        foreach ($name in $baseline.CompanionDlls) {
            $requiredDll = @(Get-ChildItem -LiteralPath $extractDir -Filter $name -File -Recurse)
            if ($requiredDll.Count -ne 1) { throw "Expected exactly one required $name in the pinned archive." }
            if ($requiredDll[0].FullName -notin $companionDlls.FullName) { $companionDlls += $requiredDll[0] }
        }
        Copy-Item -LiteralPath $candidate.FullName -Destination (Join-Path $verifyDir 'sing-box.exe')
        foreach ($dll in $companionDlls) {
            Assert-NetchPE $dll.FullName -Dll
            Copy-Item -LiteralPath $dll.FullName -Destination (Join-Path $verifyDir $dll.Name)
        }
        Assert-NetchCoreArtifacts singbox $verifyDir
        # Preserve any existing companion DLL. A partial cache may be completed
        # only when its DLLs match the validated pinned archive byte-for-byte.
        foreach ($dll in $companionDlls) {
            $targetDll = Join-Path $ArtifactDirectory $dll.Name
            if ((Test-Path -LiteralPath $targetDll) -and
                (Get-FileHash -LiteralPath $targetDll -Algorithm SHA256).Hash -ne
                (Get-FileHash -LiteralPath $dll.FullName -Algorithm SHA256).Hash) {
                throw "Refusing to replace an existing companion DLL: $targetDll"
            }
        }
        New-Item -ItemType Directory -Path $ArtifactDirectory -Force | Out-Null
        if (Test-Path -LiteralPath $targetExe) { throw "Refusing to replace an existing sing-box binary: $targetExe" }
        foreach ($dll in $companionDlls) {
            $targetDll = Join-Path $ArtifactDirectory $dll.Name
            if (-not (Test-Path -LiteralPath $targetDll)) { Copy-Item -LiteralPath $dll.FullName -Destination $targetDll }
        }
        Copy-Item -LiteralPath (Join-Path $verifyDir 'sing-box.exe') -Destination $targetExe
        Assert-NetchCoreArtifacts singbox $ArtifactDirectory
        Write-Host "Installed validated sing-box $($baseline.Version) and companion DLLs in $ArtifactDirectory"
    }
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
