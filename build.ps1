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

	# Reuse complete component outputs only when explicitly requested. Local
	# builds compile by default so stale managed or native binaries are never
	# packaged accidentally.
	[Parameter()]
	[switch]
	$UseCache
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

	throw 'MSBuild not found. Install Visual Studio 2026 with the v145 C++ tools, or run from Developer PowerShell for VS.'
}

function Test-ShouldBuild {
	param ([Parameter(Mandatory)][string[]] $Path)

	if (-Not $UseCache) {
		return $True
	}

	foreach ($item in $Path) {
		if (-Not (Test-Path -LiteralPath $item -PathType Leaf)) {
			return $True
		}
	}
	return $False
}

function Test-AioDnsNeedsBuild {
	$binary = '.\Other\release\aiodns.bin'
	if (-Not (Test-Path -LiteralPath $binary -PathType Leaf)) {
		return $True
	}

	$sourceFiles = @(Get-ChildItem -LiteralPath '.\Other\aiodns' -File -Recurse -ErrorAction SilentlyContinue)
	if ($sourceFiles.Count -eq 0) {
		throw 'AioDNS sources are missing from .\Other\aiodns; cannot validate the existing aiodns.bin.'
	}

	$binaryTime = (Get-Item -LiteralPath $binary).LastWriteTimeUtc
	return (@($sourceFiles | Where-Object { $_.LastWriteTimeUtc -gt $binaryTime }).Count -gt 0)
}

function Test-OtherArtifacts {
	$required = @(
		'.\Other\release\aiodns.bin'
		'.\Other\release\GeoLite2-Country.mmdb'
		'.\Other\release\libcronet.dll'
		'.\Other\release\pcap2socks.exe'
		'.\Other\release\sing-box.exe'
		'.\Other\release\wintun.dll'
		'.\Other\release\xray.exe'
	)

	return @($required | Where-Object { -Not (Test-Path -LiteralPath $_ -PathType Leaf) })
}

Push-Location (Split-Path $MyInvocation.MyCommand.Path -Parent)
try {
	if (Test-Path -LiteralPath $OutputPath) {
		Remove-Item -Recurse -Force -LiteralPath $OutputPath
	}
	New-Item -ItemType Directory -Path $OutputPath | Out-Null

	Push-Location $OutputPath
	try {
		New-Item -ItemType Directory -Name 'bin' | Out-Null
		Copy-Item -Recurse -Force '..\Storage\i18n' '.'
		Copy-Item -Recurse -Force '..\Storage\mode' '.'
		Copy-Item -Force '..\Storage\stun.txt' 'bin'
		Copy-Item -Force '..\Storage\nfdriver.sys' 'bin'
		Copy-Item -Force '..\Storage\aiodns.conf' 'bin'
		Copy-Item -Force '..\Storage\tun2socks-windows-amd64-v3.exe' 'bin'
		Copy-Item -Force '..\Storage\README.md' 'bin'
	}
	finally {
		Pop-Location
	}

	$missingOther = @(Test-OtherArtifacts)
	$aiodnsNeedsBuild = Test-AioDnsNeedsBuild
	$otherNeedsBuild = (-Not $UseCache) -or ($missingOther.Count -gt 0) -or $aiodnsNeedsBuild
	if ($otherNeedsBuild) {
		if (-Not (Get-Command 'go' -ErrorAction SilentlyContinue)) {
			throw 'Other components include AioDNS, but Go was not found. Install Go and retry.'
		}
		if (-Not (Get-Command 'gcc' -ErrorAction SilentlyContinue)) {
			throw 'Other components include AioDNS, but gcc was not found. Install MinGW-w64 and ensure gcc is on PATH, then retry.'
		}
		if (-Not (Test-Path -LiteralPath '.\Other\aiodns\go.mod' -PathType Leaf)) {
			throw 'Other components include AioDNS, but .\Other\aiodns\go.mod is missing.'
		}

		Write-Host 'Building Other components'
		Invoke-Native -Name 'Other build' -Command {
			& '.\Other\build.ps1'
		}
	}

	$missingOther = @(Test-OtherArtifacts)
	if ($missingOther.Count -gt 0) {
		throw "Other build did not produce required artifacts: $($missingOther -join ', ')"
	}

	Copy-Item -Force '.\Other\release\*.bin' "$OutputPath\bin"
	Copy-Item -Force '.\Other\release\*.dll' "$OutputPath\bin"
	Copy-Item -Force '.\Other\release\*.exe' "$OutputPath\bin"
	Copy-Item -Force '.\Other\release\GeoLite2-Country.mmdb' "$OutputPath\bin"

	$netchOutput = ".\Netch\bin\$Configuration\Netch.exe"
	if (Test-ShouldBuild @($netchOutput)) {
		if (-Not (Get-Command 'dotnet' -ErrorAction SilentlyContinue)) {
			throw 'dotnet was not found; install the required .NET SDK and retry.'
		}

		Write-Host
		Write-Host 'Building Netch'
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
	}
	Copy-Item -Force $netchOutput $OutputPath

	$redirectorOutputs = @(
		".\Redirector\bin\$Configuration\nfapi.dll"
		".\Redirector\bin\$Configuration\Redirector.bin"
	)
	$routeHelperOutputs = @(".\RouteHelper\bin\$Configuration\RouteHelper.bin")
	$redirectorNeedsBuild = Test-ShouldBuild $redirectorOutputs
	$routeHelperNeedsBuild = Test-ShouldBuild $routeHelperOutputs
	if ($redirectorNeedsBuild -or $routeHelperNeedsBuild) {
		$msbuild = Resolve-MSBuild
		Write-Host "Using MSBuild: $msbuild"
	}

	if ($redirectorNeedsBuild) {
		Write-Host
		Write-Host 'Building Redirector'
		Invoke-Native -Name 'msbuild Redirector' -Command {
			& $msbuild `
				-nologo `
				-property:Configuration=$Configuration `
				-property:Platform=x64 `
				'.\Redirector\Redirector.vcxproj'
		}
	}
	foreach ($file in $redirectorOutputs) {
		if (-Not (Test-Path -LiteralPath $file -PathType Leaf)) {
			throw "Redirector build did not produce required artifact: $file"
		}
		Copy-Item -Force $file "$OutputPath\bin"
	}

	if ($routeHelperNeedsBuild) {
		Write-Host
		Write-Host 'Building RouteHelper'
		Invoke-Native -Name 'msbuild RouteHelper' -Command {
			& $msbuild `
				-nologo `
				-property:Configuration=$Configuration `
				-property:Platform=x64 `
				'.\RouteHelper\RouteHelper.vcxproj'
		}
	}
	foreach ($file in $routeHelperOutputs) {
		if (-Not (Test-Path -LiteralPath $file -PathType Leaf)) {
			throw "RouteHelper build did not produce required artifact: $file"
		}
		Copy-Item -Force $file "$OutputPath\bin"
	}

	if ($Configuration.Equals('Release')) {
		Remove-Item -Force "$OutputPath\*.pdb" -ErrorAction SilentlyContinue
		Remove-Item -Force "$OutputPath\*.xml" -ErrorAction SilentlyContinue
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
