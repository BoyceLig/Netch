param (
	[Parameter()]
	[ValidateSet('Debug', 'Release')]
	[string]
	$Configuration = 'Release',

	[Parameter()]
	[ValidateNotNullOrEmpty()]
	[string]
	$OutputPath = 'release',

	[Parameter()]
	[bool]
	$SelfContained = $True,

	[Parameter()]
	[bool]
	$PublishSingleFile = $True,

	[Parameter()]
	[bool]
	$PublishReadyToRun = $False,

	# Reuse validated Other component caches. Managed and native app outputs
	# have no source/recipe provenance and are always rebuilt before packaging.
	[Parameter()]
	[switch]
	$UseCache,

	# Inspect versions, architecture, features and source provenance only.
	# This mode never creates a release or runs a build.
	[Parameter()]
	[switch]
	$ValidateOnly
)

$ErrorActionPreference = 'Stop'

function Invoke-Native {
	param (
		[Parameter(Mandatory)]
		[scriptblock]
		$Command,

		[Parameter(Mandatory)]
		[string]
		$Name
	)

	& $Command
	if (-Not $?) {
		throw "$Name failed"
	}
	if ($null -ne $LASTEXITCODE -and $LASTEXITCODE -ne 0) {
		throw "$Name failed with exit code $LASTEXITCODE"
	}
}

function Resolve-MSBuild {
	# Prefer the latest VS installation with both MSBuild and C++ tools, then
	# fall back to Developer PowerShell's PATH entry if vswhere is unavailable.
	$programFilesX86 = ${env:ProgramFiles(x86)}
	if ($programFilesX86) {
		$vswhere = Join-Path $programFilesX86 'Microsoft Visual Studio\Installer\vswhere.exe'
		if (Test-Path -LiteralPath $vswhere) {
			$found = @(
				& $vswhere -latest -prerelease -products * `
					-requires Microsoft.Component.MSBuild Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
					-find 'MSBuild\**\Bin\amd64\MSBuild.exe' |
				ForEach-Object { $_.ToString().Trim() } |
				Where-Object { $_ }
			) | Select-Object -First 1
			if ($found) {
				return [string]$found
			}

			$found = @(
				& $vswhere -latest -prerelease -products * -requires Microsoft.Component.MSBuild `
					-find 'MSBuild\**\Bin\MSBuild.exe' |
				ForEach-Object { $_.ToString().Trim() } |
				Where-Object { $_ }
			) | Select-Object -First 1
			if ($found) {
				return [string]$found
			}
		}
	}

	$command = Get-Command 'msbuild' -ErrorAction SilentlyContinue
	if ($command) {
		return $command.Source
	}

	throw 'MSBuild not found. The native projects require Visual Studio with the v145 C++ tools.'
}

function Assert-NetchPackagePath {
	param ([Parameter(Mandatory)][string] $Path)

	$root = [IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\', '/')
	$target = [IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
	# Never let an output cleanup remove the checkout, its ancestors, sources,
	# or protected component caches. The normal top-level release is allowed.
	foreach ($relative in @('', '.git', '.zcode', 'Other', 'Storage', 'Netch', 'Redirector', 'RouteHelper', 'Tests')) {
		$protected = $root
		if ($relative) { $protected = Join-Path $root $relative }
		if ($target -eq $protected -or $protected.StartsWith($target + '\', [StringComparison]::OrdinalIgnoreCase) -or
			($relative -and $target.StartsWith($protected + '\', [StringComparison]::OrdinalIgnoreCase))) {
			throw "OutputPath overlaps protected build inputs or caches: $target"
		}
	}
	if (Test-Path -LiteralPath $target) {
		$item = Get-Item -LiteralPath $target -Force
		if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
			throw "OutputPath must be a regular directory: $target"
		}
	}
	return $target
}

function Test-OtherArtifacts {
	$required = @(
		'.\Other\release\aiodns.bin'
		'.\Other\release\GeoLite2-Country.mmdb'
		'.\Other\release\libcronet.dll'
		'.\Other\release\mihomo.exe'
		'.\Other\release\pcap2socks.exe'
		'.\Other\release\sing-box.exe'
		'.\Other\release\wintun.dll'
		'.\Other\release\xray.exe'
	)

	return @($required | Where-Object { -Not (Test-Path -LiteralPath $_ -PathType Leaf) })
}

Push-Location $PSScriptRoot
try {
	. '.\Other\build.ps1' -UseCache:$UseCache -ValidateOnly:$ValidateOnly
	# Reject mismatched cached cores before deleting or creating any output.
	Assert-NetchCachedCores
	if ($ValidateOnly) {
		Assert-NetchOtherArtifacts
		Write-Host 'Build inputs match the pinned core baseline and AioDNS source provenance.'
		exit 0
	}
	$OutputPath = Assert-NetchPackagePath $OutputPath
	Write-Host "Core baseline: Xray $($NetchCoreVersions.Xray.Version), sing-box $($NetchCoreVersions.SingBox.Version), Mihomo $($NetchCoreVersions.Mihomo.Version)"

	$missingOther = @(Test-OtherArtifacts)
	$otherNeedsBuild = (-Not $UseCache) -or ($missingOther.Count -gt 0) -or (-Not (Test-NetchAioDnsCache))
	if ($otherNeedsBuild) {
		Write-Host 'Building Other components'
		Invoke-Native -Name 'Other build' -Command {
			& '.\Other\build.ps1' -UseCache:$UseCache
		}
	}
	Assert-NetchOtherArtifacts

	if (-Not (Get-Command 'dotnet' -ErrorAction SilentlyContinue)) {
		throw 'dotnet was not found; the managed app requires the .NET SDK.'
	}
	$msbuild = Resolve-MSBuild
	Write-Host "Using MSBuild: $msbuild"
	if ($UseCache) {
		Write-Host 'App/native caches have no source provenance; rebuilding them even with -UseCache.'
	}

	Write-Host 'Building Netch from clean managed outputs'
	Invoke-Native -Name 'dotnet clean' -Command {
		dotnet clean -c $Configuration -r 'win-x64' -p:Platform='x64' '.\Netch\Netch.csproj'
	}
	Invoke-Native -Name 'dotnet publish' -Command {
		dotnet publish `
			-c $Configuration `
			-r 'win-x64' `
			-p:Platform='x64' `
			-p:SelfContained=$SelfContained `
			-p:PublishSingleFile=$PublishSingleFile `
			-p:PublishReadyToRun=$PublishReadyToRun `
			-p:PublishReadyToRunShowWarnings=$PublishReadyToRun `
			-p:IncludeNativeLibrariesForSelfExtract=$SelfContained `
			-o ".\Netch\bin\$Configuration" `
			'.\Netch\Netch.csproj'
	}
	$netchOutput = ".\Netch\bin\$Configuration\Netch.exe"
	if (-Not (Test-Path -LiteralPath $netchOutput -PathType Leaf)) {
		throw "Netch publish did not produce required artifact: $netchOutput"
	}

	Write-Host 'Rebuilding Redirector'
	Invoke-Native -Name 'msbuild Redirector' -Command {
		& $msbuild -nologo -target:Rebuild -property:Configuration=$Configuration `
			-property:Platform=x64 '.\Redirector\Redirector.vcxproj'
	}
	Write-Host 'Rebuilding RouteHelper'
	Invoke-Native -Name 'msbuild RouteHelper' -Command {
		& $msbuild -nologo -target:Rebuild -property:Configuration=$Configuration `
			-property:Platform=x64 '.\RouteHelper\RouteHelper.vcxproj'
	}
	$nativeOutputs = @(
		".\Redirector\bin\$Configuration\nfapi.dll"
		".\Redirector\bin\$Configuration\Redirector.bin"
		".\RouteHelper\bin\$Configuration\RouteHelper.bin"
	)
	foreach ($file in $nativeOutputs) {
		if (-Not (Test-Path -LiteralPath $file -PathType Leaf)) {
			throw "Native build did not produce required artifact: $file"
		}
	}

	# Only replace a package after all builds and validation have succeeded.
	if (Test-Path -LiteralPath $OutputPath) {
		Remove-Item -Recurse -Force -LiteralPath $OutputPath
	}
	New-Item -ItemType Directory -Path (Join-Path $OutputPath 'bin') -Force | Out-Null
	Copy-Item -Recurse -Force (Join-Path $PSScriptRoot 'Storage\i18n') $OutputPath
	Copy-Item -Recurse -Force (Join-Path $PSScriptRoot 'Storage\mode') $OutputPath
	foreach ($name in @('stun.txt', 'nfdriver.sys', 'aiodns.conf', 'tun2socks-windows-amd64-v3.exe', 'README.md')) {
		Copy-Item -LiteralPath (Join-Path $PSScriptRoot ('Storage\' + $name)) -Destination (Join-Path $OutputPath 'bin') -Force
	}
	Copy-Item -Force '.\Other\release\*.bin' (Join-Path $OutputPath 'bin')
	Copy-Item -Force '.\Other\release\*.dll' (Join-Path $OutputPath 'bin')
	Copy-Item -Force '.\Other\release\*.exe' (Join-Path $OutputPath 'bin')
	Copy-Item -Force '.\Other\release\GeoLite2-Country.mmdb' (Join-Path $OutputPath 'bin')
	Copy-Item -LiteralPath (Join-Path $NetchOtherRoot $NetchCoreVersions.Mihomo.LicenseFile) -Destination (Join-Path $OutputPath 'bin\mihomo.LICENSE.txt') -Force
	Copy-Item -LiteralPath $netchOutput -Destination $OutputPath -Force
	foreach ($file in $nativeOutputs) {
		Copy-Item -LiteralPath $file -Destination (Join-Path $OutputPath 'bin') -Force
	}
}
catch {
	Write-Host "Build failed: $_" -ForegroundColor Red
	exit 1
}
finally {
	Pop-Location
}

exit 0
