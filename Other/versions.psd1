@{
    ManifestVersion = 1
    Architecture = 'windows/amd64'

    Xray = @{
        Version = '26.11.9'
        Tag = 'v26.11.9'
        Asset = 'Xray-windows-64.zip'
        # SHA256 from the publisher's Xray-windows-64.zip.dgst asset.
        ArchiveSHA256 = '1262522266337b824f07beb8e1375786b437683b3890105469088f8e17e0a69d'
        # Extracted from that verified publisher archive; check caches before
        # executing them, rather than trusting their reported version alone.
        ArtifactSHA256 = @{
            'xray.exe' = '1ca7a2cf61ba2c5d20b21a80d405b57933939751081cb289f07bd8ddf7cc3185'
        }
        DownloadBase = 'https://github.com/XTLS/Xray-core/releases/download'
    }

    SingBox = @{
        Version = '1.14.7'
        Tag = 'v1.14.7'
        Asset = 'sing-box-1.14.7-windows-amd64.zip'
        # SHA256 from the publisher's v1.14.7 release asset digest.
        ArchiveSHA256 = '61b1041bf371c8c275fca15987419110a1a4f4fae3221d89b40c6b4b84cb9924'
        # Both the executable and Naive's runtime DLL belong to this archive.
        ArtifactSHA256 = @{
            'sing-box.exe' = '314ef85ceff7a847c8c44d99cbfabfb906b1c00e227655ad38b1dbbb2aa563a3'
            'libcronet.dll' = '605af9efeb8daeab3926f6c3f34e0f075edf31645e2952be2e2a5dca13a97fc2'
        }
        DownloadBase = 'https://github.com/SagerNet/sing-box/releases/download'
        CompanionDlls = @('libcronet.dll')
        # Preserve the approved Windows build's protocol features when reusing
        # caches or installing the pinned release.
        RequiredBuildTags = @(
            'with_gvisor', 'with_quic', 'with_dhcp', 'with_wireguard',
            'with_utls', 'with_acme', 'with_clash_api', 'with_tailscale',
            'with_ccm', 'with_ocm', 'with_cloudflared', 'with_naive_outbound',
            'with_purego', 'with_usbip', 'with_openvpn', 'with_openconnect'
        )
    }

    Mihomo = @{
        Version = '1.19.34'
        Tag = 'v1.19.34'
        # amd64-v1 is the baseline CPU build for Windows 10, not amd64-v3.
        Asset = 'mihomo-windows-amd64-v1-v1.19.34.zip'
        # SHA256 from the publisher's v1.19.34 release API asset digest.
        ArchiveSHA256 = '703e325bfeee582f874b06d054eaae55ab7c194645d1835411685aafa85da5ea'
        # Official mihomo-windows-amd64-v1.exe, installed as mihomo.exe.
        ArtifactSHA256 = @{
            'mihomo.exe' = '513ec525d782e29e00dd92b25f25623b3811a9b2fc5c51d95e1190bcc7fa0d3c'
        }
        DownloadBase = 'https://github.com/MetaCubeX/mihomo/releases/download'
        RequiredBuildTags = @('with_gvisor')
        # Verbatim GPLv3 license from the same upstream tag, shipped separately
        # from Netch's original author/NOTICE text.
        LicenseFile = 'mihomo/LICENSE'
        LicenseSHA256 = '3972dc9744f6499f0f9b2dbf76696f2ae7ad8af9b23dde66d6af86c9dfb36986'
    }
}
