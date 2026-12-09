# Read-only Snapshot/Plan/Record/Verify; Recover only removes exact, newly owned
# synthetic /32 routes after the runner has terminated the worker Job. No driver,
# profile, adapter, DNS, address, default-route, or user-setting repair is attempted.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateSet('Snapshot', 'Plan', 'Record', 'Verify', 'Recover')][string]$Action,
    [Parameter(Mandatory = $true)][string]$StatePath,
    [Parameter(Mandatory = $true)][string]$RunId,
    [ValidateSet('application-proxy', 'tun')][string]$Mode = 'tun',
    [string]$SandboxPath = '',
    [string]$TunAddress = '198.19.254.10',
    [string]$TunGateway = '198.19.254.1',
    [string]$Netmask = '255.255.255.0',
    [string]$Targets = '198.18.0.11,198.18.0.12,198.18.0.13',
    [switch]$WorkerStopped
)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$script:targetAddresses = @('198.18.0.11', '198.18.0.12', '198.18.0.13')
$script:targetRoutes = @($script:targetAddresses | ForEach-Object { $_ + '/32' })
$script:tunSubnet = '198.19.254.0/24'
$script:profilePaths = @(
    'SOFTWARE\Microsoft\Windows NT\CurrentVersion\NetworkList\Profiles',
    'SOFTWARE\Microsoft\Windows NT\CurrentVersion\NetworkList\Signatures\Unmanaged'
)

function Get-Fingerprint([object[]]$Items) {
    $rows = @($Items | ForEach-Object { ConvertTo-Json -InputObject $_ -Depth 12 -Compress } | Sort-Object)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($rows -join "`n"))))).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

function Get-FileIdentity([string]$Path) {
    if (-not [IO.File]::Exists($Path)) { return [pscustomobject][ordered]@{ Hash = 'missing'; Version = '' } }
    return [pscustomobject][ordered]@{
        Hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
        Version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path).FileVersion
    }
}

function Get-DriverState {
    $system = [Environment]::SystemDirectory
    $service = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Services\netfilter2', $false)
    try {
        $serviceRows = @()
        if ($null -ne $service) {
            $serviceRows = @('ImagePath', 'Start', 'Type', 'ErrorControl') | ForEach-Object {
                [pscustomobject][ordered]@{ Name = $_; Value = $service.GetValue($_) }
            }
        }
        return [pscustomobject][ordered]@{
            Nf = Get-FileIdentity (Join-Path $system 'drivers\netfilter2.sys')
            Wintun = Get-FileIdentity (Join-Path $system 'wintun.dll')
            NfServiceExists = ($null -ne $service)
            NfServiceFingerprint = Get-Fingerprint $serviceRows
        }
    }
    finally { if ($null -ne $service) { $service.Dispose() } }
}

function Get-ProfileState {
    $rows = @()
    $count = 0
    foreach ($path in $script:profilePaths) {
        $root = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($path, $false)
        if ($null -eq $root) { continue }
        try {
            foreach ($name in $root.GetSubKeyNames()) {
                $key = $root.OpenSubKey($name, $false)
                if ($null -eq $key) { throw 'profile_unreadable' }
                try {
                    $description = [string]$key.GetValue('Description', '')
                    $isNetch = [string]::Equals($description, 'Netch', [StringComparison]::OrdinalIgnoreCase)
                    if ($isNetch) { $count++ }
                    # Only digests are persisted, never other profiles' descriptions.
                    $rows += [pscustomobject][ordered]@{ Path = $path; Key = $name; Description = $description; IsNetch = $isNetch }
                }
                finally { $key.Dispose() }
            }
        }
        finally { $root.Dispose() }
    }
    return [pscustomobject][ordered]@{
        NetchCount = $count; Fingerprint = Get-Fingerprint $rows
        NonNetchFingerprint = Get-Fingerprint @($rows | Where-Object { -not $_.IsNetch })
    }
}

function Get-Capture {
    $adapters = @(Get-NetAdapter -IncludeHidden -ErrorAction Stop | ForEach-Object {
        [pscustomobject][ordered]@{
            Id = ([string]$_.InterfaceGuid).ToLowerInvariant()
            Index = [int]$_.ifIndex
            IsNetch = [string]::Equals([string]$_.Name, 'Netch', [StringComparison]::OrdinalIgnoreCase)
        }
    })
    $routes = @(Get-NetRoute -PolicyStore ActiveStore -ErrorAction Stop | ForEach-Object {
        [pscustomobject][ordered]@{
            DestinationPrefix = [string]$_.DestinationPrefix
            NextHop = [string]$_.NextHop
            InterfaceIndex = [int]$_.InterfaceIndex
            RouteMetric = [int]$_.RouteMetric
            Protocol = [string]$_.Protocol
            PolicyStore = 'ActiveStore'
        }
    })
    $addresses = @(Get-NetIPAddress -PolicyStore ActiveStore -ErrorAction Stop | ForEach-Object {
        [pscustomobject][ordered]@{
            InterfaceIndex = [int]$_.InterfaceIndex; AddressFamily = [string]$_.AddressFamily
            IPAddress = [string]$_.IPAddress; PrefixLength = [int]$_.PrefixLength
            PrefixOrigin = [string]$_.PrefixOrigin; SuffixOrigin = [string]$_.SuffixOrigin
        }
    })
    $dns = @(Get-DnsClientServerAddress -ErrorAction Stop | ForEach-Object {
        [pscustomobject][ordered]@{
            InterfaceIndex = [int]$_.InterfaceIndex; AddressFamily = [string]$_.AddressFamily
            Servers = @($_.ServerAddresses | ForEach-Object { [string]$_ })
        }
    })
    $interfaces = @(Get-NetIPInterface -PolicyStore ActiveStore -ErrorAction Stop | ForEach-Object {
        [pscustomobject][ordered]@{
            InterfaceIndex = [int]$_.InterfaceIndex; AddressFamily = [string]$_.AddressFamily
            InterfaceMetric = [int]$_.InterfaceMetric; AutomaticMetric = [string]$_.AutomaticMetric
            Dhcp = [string]$_.Dhcp
        }
    })
    return [pscustomobject]@{
        Adapters = $adapters; Routes = $routes; Addresses = $addresses; Dns = $dns
        Interfaces = $interfaces; Drivers = Get-DriverState; Profiles = Get-ProfileState
    }
}

function Get-Digests($Capture, [int[]]$ExcludeIndexes = @()) {
    return [pscustomobject][ordered]@{
        Routes = Get-Fingerprint @($Capture.Routes | Where-Object { $ExcludeIndexes -notcontains $_.InterfaceIndex })
        Dns = Get-Fingerprint @($Capture.Dns | Where-Object { $ExcludeIndexes -notcontains $_.InterfaceIndex })
        Addresses = Get-Fingerprint @($Capture.Addresses | Where-Object { $ExcludeIndexes -notcontains $_.InterfaceIndex })
        Interfaces = Get-Fingerprint @($Capture.Interfaces | Where-Object { $ExcludeIndexes -notcontains $_.InterfaceIndex })
        Adapters = Get-Fingerprint @($Capture.Adapters | Where-Object { $ExcludeIndexes -notcontains $_.Index })
        Drivers = Get-Fingerprint @($Capture.Drivers)
        Profiles = $(if ($ExcludeIndexes.Count -gt 0) { $Capture.Profiles.NonNetchFingerprint } else { $Capture.Profiles.Fingerprint })
    }
}

function Get-Comparison($Before, $After) {
    return [pscustomobject][ordered]@{
        RoutesUnchanged = ($Before.Routes -ceq $After.Routes)
        DnsUnchanged = ($Before.Dns -ceq $After.Dns)
        AddressesUnchanged = ($Before.Addresses -ceq $After.Addresses)
        InterfacesUnchanged = ($Before.Interfaces -ceq $After.Interfaces)
        AdaptersUnchanged = ($Before.Adapters -ceq $After.Adapters)
        DriversUnchanged = ($Before.Drivers -ceq $After.Drivers)
        ProfilesUnchanged = ($Before.Profiles -ceq $After.Profiles)
    }
}

function Test-AllUnchanged($Comparison) {
    return ($Comparison.RoutesUnchanged -and $Comparison.DnsUnchanged -and $Comparison.AddressesUnchanged -and
        $Comparison.InterfacesUnchanged -and $Comparison.AdaptersUnchanged -and $Comparison.DriversUnchanged -and
        $Comparison.ProfilesUnchanged)
}

function Convert-IPv4Number([string]$Address) {
    $parsed = $null
    if (-not [Net.IPAddress]::TryParse($Address, [ref]$parsed) -or $parsed.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork) { return -1.0 }
    $bytes = $parsed.GetAddressBytes()
    return ([double]$bytes[0] * 16777216 + [double]$bytes[1] * 65536 + [double]$bytes[2] * 256 + [double]$bytes[3])
}

function Test-Contains([string]$Cidr, [string]$Address) {
    $parts = $Cidr.Split('/')
    if ($parts.Length -ne 2) { return $false }
    $prefix = 0
    if (-not [int]::TryParse($parts[1], [ref]$prefix) -or $prefix -lt 0 -or $prefix -gt 32) { return $false }
    $network = Convert-IPv4Number $parts[0]
    $target = Convert-IPv4Number $Address
    if ($network -lt 0 -or $target -lt 0) { return $false }
    $block = [Math]::Pow(2, 32 - $prefix)
    return ([Math]::Floor($network / $block) -eq [Math]::Floor($target / $block))
}

function Test-Overlap([string]$Left, [string]$Right) {
    return ((Test-Contains $Left ($Right.Split('/')[0])) -or (Test-Contains $Right ($Left.Split('/')[0])))
}

function Test-Conflicts($Capture) {
    foreach ($route in $Capture.Routes) {
        if ($route.DestinationPrefix -eq '0.0.0.0/0' -or $route.DestinationPrefix.Contains(':')) { continue }
        if (Test-Overlap $route.DestinationPrefix $script:tunSubnet) { return $true }
        foreach ($target in $script:targetAddresses) { if (Test-Contains $route.DestinationPrefix $target) { return $true } }
    }
    foreach ($address in $Capture.Addresses) {
        if ($address.IPAddress.Contains(':')) { continue }
        $subnet = $address.IPAddress + '/' + $address.PrefixLength
        if (Test-Overlap $subnet $script:tunSubnet) { return $true }
        foreach ($target in $script:targetAddresses) { if (Test-Contains $subnet $target) { return $true } }
    }
    return $false
}

function Save-State($State) {
    $directory = [IO.Path]::GetDirectoryName($script:stateFullPath)
    $null = [IO.Directory]::CreateDirectory($directory)
    $temporary = $script:stateFullPath + '.writing-' + [Guid]::NewGuid().ToString('N')
    try {
        [IO.File]::WriteAllText($temporary, (ConvertTo-Json -InputObject $State -Depth 20), [Text.UTF8Encoding]::new($false))
        if ([IO.File]::Exists($script:stateFullPath)) { [IO.File]::Replace($temporary, $script:stateFullPath, $null) }
        else { [IO.File]::Move($temporary, $script:stateFullPath) }
    }
    finally { if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) } }
}

function Get-OwnedAdapters($State, $Capture) {
    $ids = @($State.Before.Adapters | ForEach-Object { $_.Id })
    $indexes = @($State.Before.Adapters | ForEach-Object { $_.Index })
    $plannedTun = @($State.Plans | Where-Object { $_.Mode -eq 'tun' -and $_.Armed })
    if ($plannedTun.Count -eq 0) { return @() }
    $plan = $plannedTun[-1]
    if ($plan.TunAddress -ne '198.19.254.10' -or $plan.Netmask -ne '255.255.255.0') { return @() }
    $candidates = @($Capture.Adapters | Where-Object {
        $adapter = $_
        $adapter.IsNetch -and $ids -notcontains $adapter.Id -and $indexes -notcontains $adapter.Index -and (
            @($Capture.Addresses | Where-Object { $_.InterfaceIndex -eq $adapter.Index -and $_.IPAddress -eq $plan.TunAddress -and $_.PrefixLength -eq 24 }).Count -eq 1 -or
            @($State.OwnedAdapters | Where-Object { $_.Id -ceq $adapter.Id -and $_.Index -eq $adapter.Index }).Count -eq 1
        )
    })
    if ($candidates.Count -ne 1) { return @() }
    return $candidates
}

function Get-ExactOwnedRoutes($State, $Capture, [object[]]$Adapters) {
    $indexes = @($Adapters | ForEach-Object { $_.Index })
    $beforeKeys = @($State.Before.ScopedRoutes | ForEach-Object { ConvertTo-Json -InputObject $_ -Compress })
    return @($Capture.Routes | Where-Object {
        $route = $_
        $indexes -contains $route.InterfaceIndex -and $script:targetRoutes -contains $route.DestinationPrefix -and
        $route.NextHop -eq '198.19.254.1' -and $route.RouteMetric -eq 1 -and $route.Protocol -eq 'NetMgmt' -and
        $route.PolicyStore -eq 'ActiveStore' -and $beforeKeys -cnotcontains (ConvertTo-Json -InputObject $route -Compress)
    })
}

function New-Result([string]$Status, [string]$Category, $Comparison) {
    $result = [ordered]@{ schemaVersion = 1; status = $Status; failureCategory = $Category }
    if ($null -ne $Comparison) {
        foreach ($property in $Comparison.PSObject.Properties) {
            $name = $property.Name.Substring(0, 1).ToLowerInvariant() + $property.Name.Substring(1)
            $result[$name] = [bool]$property.Value
        }
    }
    return $result
}

try {
    if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT -or $RunId -notmatch '^[a-zA-Z0-9_-]{1,100}$' -or
        $Targets -cne '198.18.0.11,198.18.0.12,198.18.0.13' -or $TunAddress -ne '198.19.254.10' -or
        $TunGateway -ne '198.19.254.1' -or $Netmask -ne '255.255.255.0') { throw 'invalid_arguments' }
    $script:stateFullPath = [IO.Path]::GetFullPath($StatePath)
    $capture = Get-Capture
    $digests = Get-Digests $capture
    if ($Action -eq 'Snapshot') {
        if ([IO.File]::Exists($script:stateFullPath)) { throw 'snapshot_already_exists' }
        $state = [pscustomobject][ordered]@{
            SchemaVersion = 1; RunId = $RunId; CreatedUtc = [DateTime]::UtcNow.ToString('O')
            Before = [pscustomobject][ordered]@{
                Digests = $digests; Adapters = @($capture.Adapters)
                ScopedRoutes = @($capture.Routes | Where-Object {
                    $script:targetRoutes -contains $_.DestinationPrefix -or $_.DestinationPrefix -eq $script:tunSubnet
                })
                NetchProfileCount = $capture.Profiles.NetchCount
                Drivers = $capture.Drivers
            }
            Plans = @(); OwnedAdapters = @(); OwnedRoutes = @(); Recovery = $null
        }
        Save-State $state
        $result = New-Result 'pass' '' $null
    }
    else {
        $state = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($script:stateFullPath))
        if ($state.SchemaVersion -ne 1 -or $state.RunId -cne $RunId) { throw 'snapshot_identity_mismatch' }
        $comparison = Get-Comparison $state.Before.Digests $digests
        $result = New-Result 'pass' '' $comparison
        if ($Action -eq 'Plan') {
            $result['canStart'] = $false
            $result['nfReady'] = $false
            $result['tunReady'] = $false
            if (-not (Test-AllUnchanged $comparison)) {
                $result['status'] = 'skipped'; $result['failureCategory'] = 'environment_changed'
            }
            elseif (@($capture.Adapters | Where-Object { $_.IsNetch }).Count -ne 0 -or $capture.Profiles.NetchCount -ne 0) {
                $result['status'] = 'skipped'; $result['failureCategory'] = 'existing_netch_state'
            }
            elseif (Test-Conflicts $capture) {
                $result['status'] = 'skipped'; $result['failureCategory'] = 'synthetic_subnet_conflict'
            }
            elseif (-not [IO.Directory]::Exists($SandboxPath)) { throw 'sandbox_missing' }
            else {
                $packageNf = Get-FileIdentity (Join-Path $SandboxPath 'bin\nfdriver.sys')
                $packageWintun = Get-FileIdentity (Join-Path $SandboxPath 'bin\wintun.dll')
                $nf = $capture.Drivers.Nf
                $wt = $capture.Drivers.Wintun
                $result['nfReady'] = ($capture.Drivers.NfServiceExists -and $nf.Hash -ne 'missing' -and $packageNf.Hash -ne 'missing' -and
                    ($nf.Hash -ceq $packageNf.Hash -or (-not [string]::IsNullOrWhiteSpace($nf.Version) -and $nf.Version -ceq $packageNf.Version)))
                $result['tunReady'] = ($wt.Hash -ne 'missing' -and $wt.Hash -ceq $packageWintun.Hash -and
                    [IO.File]::Exists((Join-Path $SandboxPath 'bin\tun2socks-windows-amd64-v3.exe')) -and
                    @($capture.Routes | Where-Object { $_.DestinationPrefix -eq '0.0.0.0/0' }).Count -gt 0)
                $ready = if ($Mode -eq 'tun') { $result['tunReady'] } else { $result['nfReady'] }
                if (-not $ready) {
                    $result['status'] = 'skipped'; $result['failureCategory'] = 'installed_driver_not_ready'
                }
                else {
                    $state.Plans = @($state.Plans) + [pscustomobject][ordered]@{
                        Id = [Guid]::NewGuid().ToString('N'); Mode = $Mode; Armed = $true; Phase = 'armed'
                        TunAddress = $TunAddress; TunGateway = $TunGateway; Netmask = $Netmask
                        TargetRoutes = $script:targetRoutes; CreatedUtc = [DateTime]::UtcNow.ToString('O')
                    }
                    Save-State $state
                    $result['canStart'] = $true
                }
            }
        }
        elseif ($Action -eq 'Record') {
            if (@($state.Plans).Count -eq 0) { throw 'mode_not_armed' }
            $plan = @($state.Plans)[-1]
            if ($plan.Mode -ne $Mode -or -not $plan.Armed) { throw 'mode_not_armed' }
            $ownedAdapters = @(Get-OwnedAdapters $state $capture)
            $ownedRoutes = @(Get-ExactOwnedRoutes $state $capture $ownedAdapters)
            $state.OwnedAdapters = @($ownedAdapters)
            $state.OwnedRoutes = @($ownedRoutes)
            $plan.Phase = 'active'
            Save-State $state
            $ownedIndexes = @($ownedAdapters | ForEach-Object { [int]$_.Index })
            $nonowned = Get-Comparison $state.Before.Digests (Get-Digests $capture $ownedIndexes)
            $valid = Test-AllUnchanged $nonowned
            if ($Mode -eq 'tun') {
                $valid = $valid -and $ownedAdapters.Count -eq 1 -and $ownedRoutes.Count -eq 3
                if ($ownedAdapters.Count -eq 1) {
                    $index = $ownedAdapters[0].Index
                    $v4Dns = @($capture.Dns | Where-Object { $_.InterfaceIndex -eq $index -and ($_.AddressFamily -eq 'IPv4' -or $_.AddressFamily -eq '2') })
                    $v4Interface = @($capture.Interfaces | Where-Object { $_.InterfaceIndex -eq $index -and $_.AddressFamily -eq 'IPv4' })
                    $valid = $valid -and $v4Dns.Count -eq 1 -and @($v4Dns[0].Servers).Count -eq 1 -and
                        $v4Dns[0].Servers[0] -eq '198.18.0.13' -and $v4Interface.Count -eq 1 -and $v4Interface[0].InterfaceMetric -eq 0
                    $unexpected = @($capture.Routes | Where-Object {
                        $_.InterfaceIndex -eq $index -and $script:targetRoutes -notcontains $_.DestinationPrefix -and
                        $_.Protocol -ne 'Local'
                    })
                    $valid = $valid -and $unexpected.Count -eq 0
                }
            }
            else { $valid = $valid -and $ownedAdapters.Count -eq 0 }
            $result = New-Result $(if ($valid) { 'pass' } else { 'fail' }) $(if ($valid) { '' } else { 'active_state_mismatch' }) $nonowned
            $result['activeValid'] = [bool]$valid
            $result['ownedRouteCount'] = $ownedRoutes.Count
            $result['ownedAdapterCount'] = $ownedAdapters.Count
        }
        elseif ($Action -eq 'Recover') {
            if (-not $WorkerStopped) { throw 'worker_must_be_stopped' }
            # Reconstruct only the three known tuples if the worker was killed
            # between StartAsync and Record. A name or destination alone is never ownership.
            $ownedAdapters = @(Get-OwnedAdapters $state $capture)
            $ownedRoutes = @(Get-ExactOwnedRoutes $state $capture $ownedAdapters)
            $state.OwnedAdapters = @($ownedAdapters)
            $state.OwnedRoutes = @($ownedRoutes)
            Save-State $state
            $removed = 0
            foreach ($route in $ownedRoutes) {
                $current = @(Get-NetRoute -PolicyStore ActiveStore -DestinationPrefix $route.DestinationPrefix -InterfaceIndex $route.InterfaceIndex -ErrorAction Stop | Where-Object {
                    $_.NextHop -eq $route.NextHop -and [int]$_.RouteMetric -eq $route.RouteMetric -and [string]$_.Protocol -eq $route.Protocol
                })
                foreach ($entry in $current) { $entry | Remove-NetRoute -Confirm:$false -ErrorAction Stop; $removed++ }
            }
            $capture = Get-Capture
            $comparison = Get-Comparison $state.Before.Digests (Get-Digests $capture)
            $state.Recovery = [pscustomobject][ordered]@{
                CompletedUtc = [DateTime]::UtcNow.ToString('O'); RemovedOwnedRouteCount = $removed
                Comparison = $comparison
            }
            Save-State $state
            $restored = Test-AllUnchanged $comparison
            $result = New-Result $(if ($restored) { 'pass' } else { 'fail' }) $(if ($restored) { '' } else { 'environment_drift' }) $comparison
            $result['removedOwnedRouteCount'] = $removed
            $result['ownedAdapterCount'] = @(Get-OwnedAdapters $state $capture).Count
            $result['exactRecoveryOnly'] = $true
        }
        elseif ($Action -eq 'Verify') {
            $restored = Test-AllUnchanged $comparison
            $result = New-Result $(if ($restored) { 'pass' } else { 'fail' }) $(if ($restored) { '' } else { 'environment_drift' }) $comparison
            $result['ownedAdapterCount'] = @(Get-OwnedAdapters $state $capture).Count
            $result['ownedRouteCount'] = @(Get-ExactOwnedRoutes $state $capture @(Get-OwnedAdapters $state $capture)).Count
            if (@($state.Plans).Count -gt 0) { @($state.Plans)[-1].Phase = 'stopped'; Save-State $state }
        }
    }
    ConvertTo-Json -InputObject $result -Depth 8 -Compress
    # The parent runner uses LASTEXITCODE to detect drift during Recover/Verify.
    if ($result['status'] -eq 'fail') { exit 1 }
    exit 0
}
catch {
    # Never print exception text, CIM objects, paths, registry data, or user IPs.
    ConvertTo-Json -InputObject ([ordered]@{ schemaVersion = 1; status = 'fail'; failureCategory = 'mode_environment_unavailable' }) -Compress
    exit 1
}
