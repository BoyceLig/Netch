<#
.SYNOPSIS
Runs the Netch delivery smoke checks and preserves per-run evidence.
.EXAMPLE
powershell -NoProfile -File Tests/DeliverySmoke.ps1 -UseCache
.EXAMPLE
powershell -NoProfile -File Tests/DeliverySmoke.ps1 -SkipPackage -SkipRegression -SkipBuildRegression
#>
param(
    [string]$OutputPath,
    [switch]$UseCache,
    [switch]$SkipPackage,
    [switch]$SkipRegression,
    [switch]$SkipBuildRegression,
    [switch]$SkipUi,
    [switch]$SkipNetwork,
    [string]$NetworkManifest,
    [switch]$EnableNetworkModes,
    [ValidateRange(60, 14400)][int]$PhaseTimeoutSeconds = 3600
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ([string]::IsNullOrWhiteSpace($OutputPath)) { $OutputPath = Join-Path $repoRoot 'artifacts\delivery-smoke' }
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
foreach ($relative in @('.git', 'Netch', 'Other', 'Storage', 'Tests', 'Redirector', 'RouteHelper', '.ui-smoke')) {
    $protected = Join-Path $repoRoot $relative
    if ($OutputPath -eq $protected -or $OutputPath.StartsWith($protected + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Smoke evidence must be outside the source and component-cache directories.'
    }
}
$runId = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
$runRoot = Join-Path $OutputPath $runId
New-Item -ItemType Directory -Path $runRoot | Out-Null
$logs = Join-Path $runRoot 'logs'
New-Item -ItemType Directory -Path $logs | Out-Null
$appOut = (Join-Path $runRoot 'app') + [IO.Path]::DirectorySeparatorChar
$appObj = (Join-Path $runRoot 'app-obj') + [IO.Path]::DirectorySeparatorChar
$assemblyPath = Join-Path $appOut 'Netch.dll'
$packagePath = Join-Path $runRoot 'package'
$regressionReport = Join-Path $runRoot 'regressions.json'
$uiOutput = Join-Path $runRoot 'ui'
$networkOutput = Join-Path $runRoot 'network'
$checks = New-Object 'System.Collections.Generic.List[object]'
$report = [ordered]@{
    schemaVersion = 1
    runId = $runId
    status = 'fail'
    fullAutomatedPass = $false
    deliveryReady = $false
    startedUtc = [DateTime]::UtcNow.ToString('o')
    completedUtc = $null
    repository = $repoRoot
    commit = $null
    worktreeStatus = @()
    sourceFingerprint = $null
    sourceUnchanged = $false
    assemblyPath = $assemblyPath
    assemblySha256 = $null
    outputPath = $runRoot
    regressionSummary = $regressionReport
    uiSummary = (Join-Path $uiOutput 'summary.json')
    networkSummary = (Join-Path $networkOutput 'summary.json')
    networkCounts = $null
    buildRegressionEvidence = (Join-Path $runRoot 'build-regressions')
    buildRegressionCounts = $null
    packageManifest = (Join-Path $runRoot 'package-manifest.json')
    archive = $null
    archiveSha256 = $null
    checks = $checks
    manualRequired = @(
        'Clean Windows x64 machine without SDK/runtime: extract the archive and launch the self-contained application with its real manifest.',
        'Real startup, tray, single-instance, settings persistence and normal exit; preserve the local About author credits and links.',
        'Actual Windows DPI 100/125/150/200 percent and screenshots: inspect text clipping, popup lists, keyboard navigation and scrolling.',
        'With an authorized disposable network environment: real nodes, subscriptions, Process/Share/TUN start-stop, DNS/routes/drivers and cleanup.'
    )
    error = $null
}
Write-Host "Delivery smoke evidence: $runRoot"

function Save-Report {
    $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $runRoot 'summary.json') -Encoding UTF8
}

function Get-InputFingerprint {
    $paths = @(& git -C $repoRoot -c core.quotepath=false ls-files --cached --others --exclude-standard -- Netch Tests Other Storage Redirector RouteHelper .ui-smoke common.props global.json build.ps1)
    if ($LASTEXITCODE -ne 0) { throw 'Could not enumerate delivery inputs.' }
    $entries = @($paths | Sort-Object -Unique | ForEach-Object {
        $path = Join-Path $repoRoot $_
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            '{0}:{1}' -f $_, (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        } else { '{0}:missing' -f $_ }
    })
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($entries -join "`n")))).Replace('-', '') }
    finally { $sha.Dispose() }
}

function ConvertTo-NativeArgument([string]$Value) {
    # Windows argv quoting, including backslashes before quotes and a closing quote.
    if ($Value.Length -gt 0 -and $Value -notmatch '[\s"]') { return $Value }
    return '"' + ([regex]::Replace(([regex]::Replace($Value, '(\\*)"', '$1$1\"')), '(\\+)$', '$1$1')) + '"'
}

function Invoke-LoggedProcess([string]$Name, [string]$FilePath, [string[]]$Arguments, [int[]]$AcceptedExitCodes = @(0)) {
    $stdout = Join-Path $logs ($Name + '.stdout.log')
    $stderr = Join-Path $logs ($Name + '.stderr.log')
    $argumentLine = ($Arguments | ForEach-Object { ConvertTo-NativeArgument $_ }) -join ' '
    $process = Start-Process -FilePath $FilePath -ArgumentList $argumentLine -WorkingDirectory $repoRoot `
        -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru -WindowStyle Hidden
    $null = $process.Handle
    if (!$process.WaitForExit($PhaseTimeoutSeconds * 1000)) {
        & taskkill.exe /PID $process.Id /T /F | Out-Null
        if (!$process.WaitForExit(10000)) { throw "$Name timed out and its process could not be stopped. PID $($process.Id); see $stdout and $stderr" }
        throw "$Name timed out after $PhaseTimeoutSeconds seconds. See $stdout and $stderr"
    }
    $process.WaitForExit()
    $process.Refresh()
    if ($process.ExitCode -notin $AcceptedExitCodes) { throw "$Name exited $($process.ExitCode). See $stdout and $stderr" }
    return [int]$process.ExitCode
}

function Invoke-Phase([string]$Name, [bool]$Skip, [string]$Reason, [scriptblock]$Action) {
    $started = [DateTime]::UtcNow
    $check = [ordered]@{ name = $Name; status = 'skipped'; detail = $Reason; durationSeconds = 0 }
    if (!$Skip) {
        Write-Host "Running $Name"
        try {
            $outcome = & $Action
            if ($outcome -is [System.Collections.IDictionary] -and $outcome['phaseStatus'] -eq 'partial') {
                $check.status = 'partial'; $check.detail = $outcome.detail
            } else {
                $check.status = 'pass'; $check.detail = 'Completed successfully.'
            }
        }
        catch { $check.status = 'fail'; $check.detail = $_.Exception.Message; Write-Warning $check.detail }
    }
    $check.durationSeconds = [Math]::Round(([DateTime]::UtcNow - $started).TotalSeconds, 3)
    $checks.Add($check)
    Save-Report
}

function Test-PhasePassed([string]$Name) {
    return @($checks | Where-Object { $_.name -eq $Name -and $_.status -eq 'pass' }).Count -eq 1
}

function Assert-X64Pe([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $reader = New-Object IO.BinaryReader($stream)
    try {
        if ($reader.ReadUInt16() -ne 0x5a4d) { throw "Missing PE header: $Path" }
        $stream.Position = 0x3c
        $peOffset = $reader.ReadInt32()
        if ($peOffset -lt 0 -or $peOffset -gt $stream.Length - 6) { throw "Invalid PE offset: $Path" }
        $stream.Position = $peOffset
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) { throw "Expected x64 PE: $Path" }
    } finally { $reader.Dispose(); $stream.Dispose() }
}

function Write-PackageEvidence {
    $required = @('Netch.exe', 'bin\nfapi.dll', 'bin\Redirector.bin', 'bin\RouteHelper.bin',
        'bin\nfdriver.sys', 'bin\wintun.dll', 'bin\aiodns.bin', 'bin\aiodns.conf',
        'bin\xray.exe', 'bin\sing-box.exe', 'bin\libcronet.dll', 'bin\mihomo.exe',
        'bin\mihomo.LICENSE.txt', 'bin\pcap2socks.exe', 'bin\GeoLite2-Country.mmdb',
        'bin\tun2socks-windows-amd64-v3.exe', 'bin\stun.txt', 'bin\README.md')
    foreach ($relative in $required) {
        $path = Join-Path $packagePath $relative
        if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
            throw "Missing or empty package file: $relative"
        }
    }
    foreach ($folder in @('mode', 'i18n')) {
        if (@(Get-ChildItem -LiteralPath (Join-Path $packagePath $folder) -File -Recurse).Count -eq 0) { throw "Empty package assets: $folder" }
    }
    $files = @(Get-ChildItem -LiteralPath $packagePath -File -Recurse -Force)
    if (@($files | Where-Object { $_.Extension -in @('.pdb', '.log') -or $_.Name -eq 'settings.json' }).Count -gt 0 -or
        (Test-Path -LiteralPath (Join-Path $packagePath 'data'))) { throw 'Package contains debug files, logs or user configuration.' }
    foreach ($relative in @('Netch.exe', 'bin\nfapi.dll', 'bin\Redirector.bin', 'bin\RouteHelper.bin',
        'bin\xray.exe', 'bin\sing-box.exe', 'bin\mihomo.exe', 'bin\libcronet.dll', 'bin\wintun.dll', 'bin\aiodns.bin')) {
        Assert-X64Pe (Join-Path $packagePath $relative)
    }
    $versions = Import-PowerShellDataFile (Join-Path $repoRoot 'Other\versions.psd1')
    foreach ($core in @('Xray', 'SingBox', 'Mihomo')) {
        foreach ($name in $versions[$core].ArtifactSHA256.Keys) {
            if ((Get-FileHash -LiteralPath (Join-Path $packagePath "bin\$name") -Algorithm SHA256).Hash -ine $versions[$core].ArtifactSHA256[$name]) {
                throw "Packaged $name does not match Other/versions.psd1."
            }
        }
    }
    if ((Get-FileHash -LiteralPath (Join-Path $packagePath 'bin\mihomo.LICENSE.txt')).Hash -ine $versions.Mihomo.LicenseSHA256) { throw 'Mihomo license checksum mismatch.' }
    $rebuilt = @{
        'Netch.exe' = 'Netch\bin\Release\Netch.exe'
        'bin\nfapi.dll' = 'Redirector\bin\Release\nfapi.dll'
        'bin\Redirector.bin' = 'Redirector\bin\Release\Redirector.bin'
        'bin\RouteHelper.bin' = 'RouteHelper\bin\Release\RouteHelper.bin'
        'bin\aiodns.bin' = 'Other\release\aiodns.bin'
    }
    foreach ($relative in $rebuilt.Keys) {
        if ((Get-FileHash -LiteralPath (Join-Path $packagePath $relative)).Hash -ne
            (Get-FileHash -LiteralPath (Join-Path $repoRoot $rebuilt[$relative])).Hash) { throw "Package differs from rebuilt artifact: $relative" }
    }
    $appInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $packagePath 'Netch.exe'))
    $assemblyInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($assemblyPath)
    $source = Get-Content -LiteralPath (Join-Path $repoRoot 'Netch\Controllers\UpdateChecker.cs') -Raw
    $versionMatch = [regex]::Match($source, 'public const string AssemblyVersion\s*=\s*@?"([0-9.]+)"')
    if (!$versionMatch.Success) { throw 'Could not find the source application version.' }
    $expectedVersion = [Version]$versionMatch.Groups[1].Value
    $actualVersion = [Version]$appInfo.FileVersion
    if ($actualVersion.Major -ne $expectedVersion.Major -or $actualVersion.Minor -ne $expectedVersion.Minor -or
        $actualVersion.Build -ne $expectedVersion.Build -or $appInfo.ProductName -ne 'Netch' -or $assemblyInfo.FileVersion -ne $appInfo.FileVersion) {
        throw 'Package product/version attributes do not match the common test assembly and source.'
    }
    $manifest = @($files | Sort-Object FullName | ForEach-Object {
        [ordered]@{ path = $_.FullName.Substring($packagePath.Length + 1).Replace('\', '/'); bytes = $_.Length; sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
    })
    [ordered]@{ product = $appInfo.ProductName; fileVersion = $appInfo.FileVersion; productVersion = $appInfo.ProductVersion; files = $manifest } |
        ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $report.packageManifest -Encoding UTF8
    $archive = Join-Path $runRoot ("Netch-$($versionMatch.Groups[1].Value)-win-x64.zip")
    Compress-Archive -Path (Join-Path $packagePath '*') -DestinationPath $archive -CompressionLevel Optimal
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $entries = @($zip.Entries | Where-Object { $_.Name })
        if ($entries.Count -ne $manifest.Count) { throw 'Archive file count differs from the package manifest.' }
        foreach ($file in $manifest) {
            $entry = $zip.GetEntry($file.path)
            if ($null -eq $entry) { $entry = $zip.GetEntry($file.path.Replace('/', '\')) }
            if ($null -eq $entry -or $entry.Length -ne $file.bytes) { throw "Archive entry mismatch: $($file.path)" }
            $input = $entry.Open()
            $sha = [Security.Cryptography.SHA256]::Create()
            try { $actual = [BitConverter]::ToString($sha.ComputeHash($input)).Replace('-', '') }
            finally { $sha.Dispose(); $input.Dispose() }
            if ($actual -ne $file.sha256) { throw "Archive checksum mismatch: $($file.path)" }
        }
    } finally { $zip.Dispose() }
    $report.archive = $archive
    $report.archiveSha256 = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
    "$($report.archiveSha256)  $([IO.Path]::GetFileName($archive))" | Set-Content -LiteralPath ($archive + '.sha256') -Encoding ASCII
}

try {
    if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitProcess) { throw 'Run in Windows x64 PowerShell.' }
    foreach ($name in @('git', 'dotnet', 'powershell.exe')) { $null = Get-Command $name -ErrorAction Stop }
    $report.commit = (& git -C $repoRoot rev-parse HEAD | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Could not read the repository commit.' }
    $report.worktreeStatus = @(& git -C $repoRoot status --short)
    $report.sourceFingerprint = Get-InputFingerprint
    & dotnet --info | Set-Content -LiteralPath (Join-Path $logs 'dotnet-info.log') -Encoding UTF8
    if ($LASTEXITCODE -ne 0) { throw 'dotnet --info failed.' }
    Save-Report

    Invoke-Phase 'package-build' ([bool]$SkipPackage) 'Disabled by -SkipPackage.' {
        $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $repoRoot 'build.ps1'), '-Configuration', 'Release', '-OutputPath', $packagePath)
        if ($UseCache) { $arguments += '-UseCache' }
        Invoke-LoggedProcess 'package-build' 'powershell.exe' $arguments
    }
    Invoke-Phase 'managed-build' $false '' {
        $offline = Join-Path $runRoot 'offline-source'
        New-Item -ItemType Directory -Path $offline | Out-Null
        Invoke-LoggedProcess 'managed-build' 'dotnet' @('build', (Join-Path $repoRoot 'Netch\Netch.csproj'), '-c', 'Release', '-p:Platform=x64',
            "-p:BaseIntermediateOutputPath=$appObj", "-p:MSBuildProjectExtensionsPath=$appObj", "-p:OutputPath=$appOut",
            '-p:DefaultItemExcludes=obj/**', '-p:NuGetAudit=false', '--source', $offline, '-v:quiet')
        if (!(Test-Path -LiteralPath $assemblyPath -PathType Leaf)) { throw 'Managed build did not produce Netch.dll.' }
        $report.assemblySha256 = (Get-FileHash -LiteralPath $assemblyPath -Algorithm SHA256).Hash
    }
    Invoke-Phase 'regressions' ([bool]($SkipRegression -or !(Test-PhasePassed 'managed-build'))) 'Disabled or the common assembly build failed.' {
        Invoke-LoggedProcess 'regressions' 'powershell.exe' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
            (Join-Path $PSScriptRoot 'Run.ps1'), '-AssemblyPath', $assemblyPath, '-ReportPath', $regressionReport, '-ContinueOnFailure')
        $regressions = Get-Content -LiteralPath $regressionReport -Raw | ConvertFrom-Json
        if ($regressions.status -ne 'pass' -or @($regressions.suites).Count -ne 11 -or !$regressions.renderEnabled -or
            !$regressions.sourceUnchanged -or $regressions.assemblySha256 -ne $report.assemblySha256 -or
            @($regressions.suites | Where-Object { $_.status -ne 'pass' }).Count -gt 0) { throw 'Regression report is incomplete or does not match the common assembly.' }
    }
    Invoke-Phase 'build-regressions' ([bool]$SkipBuildRegression) 'Disabled by -SkipBuildRegression.' {
        Invoke-LoggedProcess 'build-regressions' 'powershell.exe' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
            (Join-Path $repoRoot 'Other\build.regression.ps1'), '-AioDnsArtifactDirectory', (Join-Path $repoRoot 'Other\release'),
            '-EvidenceDirectory', $report.buildRegressionEvidence)
        $output = Get-Content -LiteralPath (Join-Path $logs 'build-regressions.stdout.log') -Raw
        $counts = [regex]::Match($output, 'Build regression: (\d+) passed, (\d+) optional groups skipped\.')
        if (!$counts.Success) { throw 'Build regression did not emit its final counts.' }
        $report.buildRegressionCounts = [ordered]@{ passed = [int]$counts.Groups[1].Value; skipped = [int]$counts.Groups[2].Value }
        if ($report.buildRegressionCounts.skipped -ne 0) { throw 'Build regression skipped required valid-input/provenance checks.' }
    }
    Invoke-Phase 'ui-smoke' ([bool]($SkipUi -or !(Test-PhasePassed 'managed-build'))) 'Disabled or the common assembly build failed.' {
        Invoke-LoggedProcess 'ui-smoke' 'powershell.exe' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
            (Join-Path $repoRoot '.ui-smoke\Run.ps1'), '-AssemblyPath', $assemblyPath, '-OutputPath', $uiOutput)
        $ui = Get-Content -LiteralPath $report.uiSummary -Raw | ConvertFrom-Json
        if ($ui.status -ne 'pass' -or @($ui.captures).Count -eq 0 -or $ui.sourceAssemblySha256 -ne $report.assemblySha256 -or
            $ui.loadedAssemblySha256 -ne $report.assemblySha256 -or @($ui.checks | Where-Object { $_.status -eq 'fail' }).Count -gt 0) {
            throw 'UI smoke report is incomplete or contains failures.'
        }
        foreach ($capture in $ui.captures) {
            foreach ($name in @('screenshot', 'layout')) {
                $path = $capture.$name
                if (![IO.Path]::IsPathRooted($path)) { $path = Join-Path $uiOutput $path }
                if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) { throw "Missing UI evidence: $path" }
            }
        }
    }
    Invoke-Phase 'network-smoke' ([bool]($SkipNetwork -or !(Test-PhasePassed 'managed-build'))) 'Disabled or the common assembly build failed.' {
        $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
            (Join-Path $PSScriptRoot 'ConnectivityHarness\Run.ps1'), '-AssemblyPath', $assemblyPath, '-OutputPath', $networkOutput)
        if ($NetworkManifest) { $arguments += @('-ManifestPath', $NetworkManifest) }
        if ($EnableNetworkModes) { $arguments += '-EnableModeTests' }
        if (Test-PhasePassed 'package-build') { $arguments += @('-ComponentsPath', (Join-Path $packagePath 'bin')) }
        # Leave time for the network runner's own watchdog and route recovery.
        $arguments += @('-TimeoutSeconds', [string][Math]::Max(60, [Math]::Min(1800, $PhaseTimeoutSeconds - 60)))
        $networkExitCode = Invoke-LoggedProcess 'network-smoke' 'powershell.exe' $arguments @(0, 1, 2)
        if (!(Test-Path -LiteralPath $report.networkSummary -PathType Leaf)) {
            throw "Network smoke report is missing. See $($logs)\network-smoke.stdout.log and network-smoke.stderr.log"
        }
        $network = Get-Content -LiteralPath $report.networkSummary -Raw | ConvertFrom-Json
        $cells = @($network.checks | Where-Object { $_.name -eq 'node-connectivity' -and $_.status -ne 'notApplicable' })
        $modes = @($network.checks | Where-Object { $_.name -in @('application-proxy', 'tun') })
        $nodePairs = @($cells | ForEach-Object { $_.nodeType + '/' + $_.core })
        $uniqueNodePairs = @($nodePairs | Sort-Object -Unique)
        $modePairs = @($modes | ForEach-Object { $_.name + '/' + $_.core })
        $uniqueModePairs = @($modePairs | Sort-Object -Unique)
        $failedCells = @($cells | Where-Object { $_.status -eq 'fail' }).Count
        $skippedCells = @($cells | Where-Object { $_.status -eq 'skipped' }).Count
        $failedModes = @($modes | Where-Object { $_.status -eq 'fail' }).Count
        $skippedModes = @($modes | Where-Object { $_.status -eq 'skipped' }).Count
        $otherFailures = @($network.checks | Where-Object { $_.name -notin @('node-connectivity', 'application-proxy', 'tun') -and $_.status -eq 'fail' }).Count
        $otherSkipped = @($network.checks | Where-Object { $_.status -eq 'skipped' }).Count - $skippedCells - $skippedModes
        if ($network.assemblySha256 -ne $report.assemblySha256 -or $network.loadedAssemblySha256 -ne $report.assemblySha256 -or
            $network.expectedNodeTypes -ne 17 -or $network.expectedSupportedCells -ne 36 -or
            $cells.Count -ne 36 -or $uniqueNodePairs.Count -ne 36 -or @($cells | Group-Object nodeType).Count -ne 17 -or
            $modes.Count -ne 6 -or $uniqueModePairs.Count -ne 6 -or
            @($network.checks | Where-Object { $_.status -notin @('pass', 'fail', 'skipped', 'notApplicable') }).Count -gt 0) {
            throw 'Network smoke report is structurally incomplete or does not match the common assembly. See network/summary.json.'
        }
        $hasFailures = $failedCells + $failedModes + $otherFailures -gt 0
        $hasSkipped = $skippedCells + $skippedModes + $otherSkipped -gt 0
        $report.networkCounts = [ordered]@{
            nodeTypes = $network.expectedNodeTypes; supportedCells = $cells.Count
            passedCells = @($cells | Where-Object { $_.status -eq 'pass' }).Count
            failedCells = $failedCells; skippedCells = $skippedCells
            passedModes = @($modes | Where-Object { $_.status -eq 'pass' }).Count
            failedModes = $failedModes; skippedModes = $skippedModes
        }
        $expectedNetworkStatus = if ($hasFailures) { 'fail' } elseif ($hasSkipped) { 'partial' } else { 'pass' }
        $expectedNetworkExit = if ($hasFailures) { 1 } elseif ($hasSkipped) { 2 } else { 0 }
        if ($network.status -ne $expectedNetworkStatus -or $networkExitCode -ne $expectedNetworkExit) {
            throw "Network smoke report status/exit mismatch (report=$($network.status), exit=$networkExitCode). See network/summary.json and network-smoke.stdout.log."
        }
        if ($network.status -eq 'fail') {
            $detail = if ($network.error) { $network.error } else { "$failedCells node cells and $failedModes mode checks failed." }
            throw "Network smoke failed: $detail See network summary: $($report.networkSummary)"
        }
        if ($network.status -eq 'partial') {
            @{ phaseStatus = 'partial'; detail = 'Network matrix or real mode checks remain unexecuted. See network/summary.json.' }
        }
    }
    Invoke-Phase 'package-audit-and-archive' ([bool](!(Test-PhasePassed 'package-build') -or !(Test-PhasePassed 'managed-build'))) 'Requires successful package and managed builds.' {
        Write-PackageEvidence
    }
    Invoke-Phase 'source-consistency' $false '' {
        $report.sourceUnchanged = (Get-InputFingerprint) -eq $report.sourceFingerprint
        if (!$report.sourceUnchanged) { throw 'Delivery inputs changed during validation. Repeat after all source edits are complete.' }
    }
    if (@($checks | Where-Object { $_.status -eq 'fail' }).Count -gt 0) { $report.status = 'fail' }
    elseif (@($checks | Where-Object { $_.status -in @('skipped', 'partial') }).Count -gt 0) { $report.status = 'partial' }
    else { $report.status = 'pass'; $report.fullAutomatedPass = $true }
} catch {
    $report.error = $_.Exception.Message
    Write-Warning $report.error
} finally {
    $report.completedUtc = [DateTime]::UtcNow.ToString('o')
    Save-Report
    Write-Host "$($report.status.ToUpperInvariant()): $runRoot"
    Write-Host 'Manual delivery gates remain required; see the release guide in docs and summary.json.'
}
if ($report.status -eq 'fail') { exit 1 }
if ($report.status -eq 'partial') { exit 2 }
exit 0
