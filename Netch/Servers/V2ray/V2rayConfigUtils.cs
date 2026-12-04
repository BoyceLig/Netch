using Netch.Enums;
using Netch.Manager;
using Netch.Models;
using Netch.Utils;
using System.Text.Json;
using System.Text.Json.Nodes;

#pragma warning disable VSTHRD200

namespace Netch.Servers;

public static class V2rayConfigUtils
{
    public static async Task<JsonObject> GenerateClientConfigAsync(Server server)
    {
        CoreCapabilities.Validate(server, ECoreType.Xray);
        XrayAdvancedConfig.GetNetwork(server);
        var v2rayConfig = new V2rayConfig();
        v2rayConfig.log = new Log4Ray
        {
            loglevel = Constants.LogLevels[2]
        };

        if (!Utils.Utils.IsIp(server.Address) && 
            Global.Settings.OutboundDNS_Enabled && 
            Global.Settings.OutboundDNS_UseDomainName && 
            !Global.Settings.OutboundDNS.ToLowerInvariant().StartsWith("tls://"))
        {

            v2rayConfig.dns = new Dns4Ray()
            {
                servers = [
                    new DnsServer4Ray
                    {
                        address = Global.Settings.OutboundDNS,
                        domains = [$"domain:{server.Address}"],
                        skipFallback = true
                    }
                ]

            };


        }

        v2rayConfig.inbounds = [GenerateInbound()];

        v2rayConfig.outbounds = [await GenerateOutbound(server)];


        var config = JsonSerializer.SerializeToNode(v2rayConfig, Global.NewCustomJsonSerializerOptions())!.AsObject();
        return XrayAdvancedConfig.ApplyAndValidate(server, config);
    }

    private static async Task<Outbounds4Ray> GenerateOutbound(Server server)
    {
        var outbound = new Outbounds4Ray
        {
            settings = new Outboundsettings4Ray(),
        };

        var ipAddress = server.Address;

        if (Global.Settings.OutboundDNS_Enabled)
        {
            if (!Global.Settings.OutboundDNS_UseDomainName ||
                (Global.Settings.OutboundDNS_UseDomainName && Global.Settings.OutboundDNS.ToLowerInvariant().StartsWith("tls://")))
                ipAddress = (await DnsUtils.LookupAsync(server.Address)).ToString();
        }
        var muxEnabled = server.MuxEnabled ?? Global.Settings.V2RayConfig.CoreBasicItem.MuxEnabled;
        GenOutboundMux(outbound);
        switch (server)
        {
            case SocksServer socks:
            case HttpServer http:
                {
                    outbound.protocol = server is SocksServer ? "socks" : "http";
                    var authServer = server as dynamic;
                    outbound.settings.servers = [
                        new ServersItem4Ray
                        {
                            address = ipAddress,
                            port = server.Port,
                            users = authServer.Auth() ? [
                            new SocksUsersItem4Ray
                            {
                                    user = server.Username,
                                    pass = server.Password,
                                    level = 1
                            }]: null
                        }
                    ];
                    //没有mux选项，强制关闭
                    GenOutboundMux(outbound);
                    break;
                }
            case VLESSServer vless:
                {
                    outbound.protocol = "vless";
                    outbound.settings.address = ipAddress;
                    outbound.settings.port = server.Port;
                    outbound.settings.id = vless.Password;
                    outbound.settings.encryption = vless.ProtoExtra.VlessEncryption;
                    if (!string.IsNullOrWhiteSpace(vless.ProtoExtra.Flow))
                        outbound.settings.flow = vless.ProtoExtra.Flow;

                    GenOutboundMux(outbound, false, muxEnabled);
                    break;
                }
            case VMessServer vmess:
                {
                    outbound.protocol = "vmess";
                    outbound.settings.vnext = [
                        new VnextItem4Ray
                        {
                            address = ipAddress,
                            port = server.Port,
                            users = [
                                new UsersItem4Ray()
                                {
                                    id = vmess.Password,
                                    alterId = vmess.ProtoExtra.AlterId??0,
                                    security = vmess.ProtoExtra.VmessSecurity
                                }
                            ]
                        }
                    ];

                    GenOutboundMux(outbound, muxEnabled, muxEnabled);
                    break;
                }
            case ShadowsocksServer ss:
                outbound.protocol = "shadowsocks";
                outbound.settings.servers =
                [
                    new ServersItem4Ray
                    {
                        address = ipAddress,
                        port = server.Port,
                        password = ss.Password,
                        method = Constants.SsSecuritiesInXray.Contains( ss.ProtoExtra.SsMethod)?ss.ProtoExtra.SsMethod:"none",
                        ota = false,
                        level = 1
                    }
                ];
                //没有mux选项，强制关闭
                GenOutboundMux(outbound);
                break;
            case TrojanServer trojan:
                outbound.protocol = "trojan";
                outbound.settings.servers = [

                    new ServersItem4Ray() // I'm not serious
                    {
                        address = ipAddress,
                        port = server.Port,
                        password = trojan.Password,
                        ota = false,
                        level = 1
                    }
                ];

                if (!string.IsNullOrWhiteSpace(trojan.ProtoExtra.Flow))
                {
                    outbound.settings.servers[0].flow = trojan.ProtoExtra.Flow;
                }

                //没有mux选项，强制关闭
                GenOutboundMux(outbound);
                break;
            case WireGuardServer wg:
                outbound.protocol = "wireguard";
                var address = ipAddress;
                if (Utils.Utils.IsIpv6(address))
                {
                    address = $"[{address}]";
                }
                outbound.settings.address = Utils.Utils.String2List(wg.ProtoExtra.WgInterfaceAddress);
                outbound.settings.secretKey = wg.Password;
                outbound.settings.reserved = XrayAdvancedConfig.ParseWireGuardReserved(wg.ProtoExtra.WgReserved);
                outbound.settings.mtu = wg.ProtoExtra.WgMtu > 0 ? wg.ProtoExtra.WgMtu : Constants.TunMtus.First();
                outbound.settings.peers = [
                    new WireguardPeer4Ray
                    {
                        publicKey = string.IsNullOrWhiteSpace(wg.ProtoExtra.WgPublicKey) ? wg.PublicKey : wg.ProtoExtra.WgPublicKey,
                        preSharedKey = string.IsNullOrWhiteSpace(wg.ProtoExtra.WgPresharedKey) ? null : wg.ProtoExtra.WgPresharedKey,
                        endpoint = address + ":" + server.Port.ToString()
                    }
                ];
                break;
            case Hysteria2Server hysteria2Server:
                outbound.protocol = "hysteria";
                outbound.settings.address = ipAddress;
                outbound.settings.port = server.Port;
                outbound.settings.version = 2;
                break;
            case MASQUEServer masque:
                outbound.protocol = "masque";
                outbound.settings.address = ipAddress;
                outbound.settings.port = server.Port;
                break;
        }

        outbound.streamSettings = GenBoundStreamSettings(server, outbound);

        return outbound;
    }

    private static StreamSettings4Ray GenBoundStreamSettings(Server server, Outbounds4Ray outbound)
    {
        var streamSettings = new StreamSettings4Ray();
        {
            var network = XrayAdvancedConfig.GetNetwork(server);
            streamSettings.network = network;
            var host = server.RequestHost.TrimEx();
            var path = server.Path.TrimEx();
            var sni = server.Sni.TrimEx();
            var useragent = "";
            if (!Global.Settings.V2RayConfig.CoreBasicItem.DefFingerprint.IsNullOrEmpty())
            {
                try
                {
                    useragent = Constants.UserAgentTexts[Global.Settings.V2RayConfig.CoreBasicItem.DefFingerprint];
                }
                catch (KeyNotFoundException)
                {
                    useragent = Constants.UserAgentTexts["chrome"];
                }
            }

            //if tls
            if (server.StreamSecurity == Constants.StreamSecurity)
            {
                streamSettings.security = server.StreamSecurity;

                TlsSettings4Ray tlsSettings = new()
                {
                    alpn = server.GetAlpn(),
                    fingerprint = server.Fingerprint.IsNullOrEmpty() ? Global.Settings.V2RayConfig.CoreBasicItem.DefFingerprint : server.Fingerprint,
                    echConfigList = server.EchConfigList
                };
                if (!string.IsNullOrWhiteSpace(sni))
                {
                    tlsSettings.serverName = sni;
                }
                else if (!string.IsNullOrWhiteSpace(host))
                {
                    tlsSettings.serverName = Utils.Utils.String2List(host)?.First();
                }
                var certs = CertPemManager.ParsePemChain(server.Cert);
                if (!string.IsNullOrWhiteSpace(server.Cert) && certs.Count == 0)
                    throw new MessageException("Xray TLS: Cert must contain a valid PEM certificate chain.");
                if (certs.Count > 0)
                {
                    var certsettings = new List<CertificateSettings4Ray>();
                    foreach (var cert in certs)
                    {
                        var certPerLine = cert.Split("\n").ToList();
                        certsettings.Add(new CertificateSettings4Ray
                        {
                            certificate = certPerLine,
                            usage = "verify",
                        });
                    }
                    tlsSettings.certificates = certsettings;
                    tlsSettings.disableSystemRoot = true;
                }
                else if (!server.CertSha.IsNullOrEmpty())
                {
                    tlsSettings.pinnedPeerCertSha256 = server.CertSha;
                }
                else if (server.AllowInsecure ?? Global.Settings.V2RayConfig.CoreBasicItem.DefAllowInsecure)
                {
                    Log.Warning("Xray no longer supports skipping TLS certificate verification. Certificate verification is enabled; configure a trusted certificate or SHA-256 certificate pin for self-signed servers.");
                }
                streamSettings.tlsSettings = tlsSettings;
            }

            //if Reality
            if (server.StreamSecurity == Constants.StreamSecurityReality)
            {
                streamSettings.security = server.StreamSecurity;

                TlsSettings4Ray realitySettings = new()
                {
                    fingerprint = server.Fingerprint.IsNullOrEmpty() ? Global.Settings.V2RayConfig.CoreBasicItem.DefFingerprint : server.Fingerprint,
                    serverName = sni,
                    publicKey = server.PublicKey,
                    shortId = server.ShortId,
                    spiderX = server.SpiderX,
                    mldsa65Verify = server.Mldsa65Verify,
                    show = false,
                };

                streamSettings.realitySettings = realitySettings;
            }

            //streamSettings
            switch (network)
            {
                case nameof(ETransport.kcp):
                    KcpSettings4Ray kcpSettings = new()
                    {
                        mtu = Global.Settings.V2RayConfig.KcpItem.Mtu,
                        tti = Global.Settings.V2RayConfig.KcpItem.Tti
                    };

                    kcpSettings.uplinkCapacity = Global.Settings.V2RayConfig.KcpItem.UplinkCapacity;
                    kcpSettings.downlinkCapacity = Global.Settings.V2RayConfig.KcpItem.DownlinkCapacity;

                    streamSettings.finalmask = new FinalMask4Ray { udp = [] };
                    if (!string.IsNullOrWhiteSpace(server.HeaderType) && server.HeaderType != "none")
                    {
                        streamSettings.finalmask.udp.Add(new Mask4Ray
                        {
                            type = "mkcp-legacy",
                            settings = new MaskSettings4Ray
                            {
                                header = server.HeaderType == "wechat-video" ? "wechat" : server.HeaderType,
                                value = server.HeaderType == "dns" ? host : null
                            }
                        });
                    }
                    streamSettings.finalmask.udp.Add(new Mask4Ray
                    {
                        type = "mkcp-legacy",
                        settings = new MaskSettings4Ray { value = string.IsNullOrEmpty(path) ? null : path }
                    });
                    streamSettings.kcpSettings = kcpSettings;
                    break;
                //ws
                case nameof(ETransport.ws):
                    WsSettings4Ray wsSettings = new();
                    wsSettings.headers = new Headers4Ray();

                    if (!string.IsNullOrWhiteSpace(host))
                    {
                        wsSettings.host = host;
                    }
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        wsSettings.path = path;
                    }
                    if (!string.IsNullOrWhiteSpace(useragent))
                    {
                        wsSettings.headers.UserAgent = useragent;
                    }
                    streamSettings.wsSettings = wsSettings;

                    break;
                //httpupgrade
                case nameof(ETransport.httpupgrade):
                    HttpupgradeSettings4Ray httpupgradeSettings = new();

                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        httpupgradeSettings.path = path;
                    }
                    if (!string.IsNullOrWhiteSpace(host))
                    {
                        httpupgradeSettings.host = host;
                    }
                    streamSettings.httpupgradeSettings = httpupgradeSettings;

                    break;
                //xhttp
                case nameof(ETransport.xhttp):
                    streamSettings.network = ETransport.xhttp.ToString();
                    XhttpSettings4Ray xhttpSettings = new();

                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        xhttpSettings.path = path;
                    }
                    if (!string.IsNullOrWhiteSpace(host))
                    {
                        xhttpSettings.host = host;
                    }
                    if (!string.IsNullOrWhiteSpace(server.HeaderType) && Constants.XhttpMode.Contains(server.HeaderType))
                    {
                        xhttpSettings.mode = server.HeaderType;
                    }
                    if (!string.IsNullOrWhiteSpace(server.Extra))
                    {
                        xhttpSettings.extra = CoreProfileOptions.ParseObject(server.Extra, "Xray XHTTP Extra");
                    }

                    streamSettings.xhttpSettings = xhttpSettings;
                    GenOutboundMux(outbound);

                    break;
                case "xdrive":
                    // XDRIVE requires Mux.Cool even when the ordinary VLESS mux preference is off.
                    outbound.mux = new Mux4Ray
                    {
                        enabled = true,
                        concurrency = Global.Settings.V2RayConfig.Mux4RayItem.Concurrency ?? 8,
                        xudpConcurrency = Global.Settings.V2RayConfig.Mux4RayItem.XudpConcurrency ?? 16,
                        xudpProxyUDP443 = Global.Settings.V2RayConfig.Mux4RayItem.XudpProxyUDP443 ?? "reject"
                    };
                    break;

                case nameof(ETransport.grpc):
                    GrpcSettings4Ray grpcSettings = new()
                    {
                        authority = host ?? string.Empty,
                        serviceName = path,
                        multiMode = server.HeaderType == Constants.GrpcMultiMode,
                        idle_timeout = Global.Settings.V2RayConfig.GrpcItem.IdleTimeout,
                        health_check_timeout = Global.Settings.V2RayConfig.GrpcItem.HealthCheckTimeout,
                        permit_without_stream = Global.Settings.V2RayConfig.GrpcItem.PermitWithoutStream,
                        initial_windows_size = Global.Settings.V2RayConfig.GrpcItem.InitialWindowsSize,
                    };
                    streamSettings.grpcSettings = grpcSettings;
                    break;

                case "hysteria":
                    var protocolExtra = server.ProtoExtra;
                    var ports = protocolExtra?.Ports;
                    int? upMbps = protocolExtra?.UpMbps is { } su and >= 0
                        ? su
                        : Global.Settings.HysteriaItem.UpMbps;
                    int? downMbps = protocolExtra?.DownMbps is { } sd and >= 0
                        ? sd
                        : Global.Settings.HysteriaItem.DownMbps;
                    var hopInterval = !protocolExtra.HopInterval.IsNullOrEmpty()
                        ? protocolExtra.HopInterval
                        : (Global.Settings.HysteriaItem.HopInterval >= 5
                            ? Global.Settings.HysteriaItem.HopInterval
                            : Constants.Hysteria2DefaultHopInt).ToString();
                    streamSettings.hysteriaSettings = new()
                    {
                        version = 2,
                        auth = server.Password
                    };
                    streamSettings.finalmask = new FinalMask4Ray
                    {
                        quicParams = new QuicParams4Ray
                        {
                            brutalUp = upMbps > 0 ? $"{upMbps}mbps" : null,
                            brutalDown = downMbps > 0 ? $"{downMbps}mbps" : null
                        },
                        udp = []
                    };
                    if (!protocolExtra.SalamanderPass.IsNullOrEmpty() || protocolExtra.Obfs == "gecko")
                    {
                        streamSettings.finalmask.udp.Add(new Mask4Ray
                        {
                            type = "salamander",
                            settings = new MaskSettings4Ray
                            {
                                password = protocolExtra.SalamanderPass.TrimEx(),
                                packetSize = XrayAdvancedConfig.GeckoPacketSize(protocolExtra)
                            }
                        });
                    }
                    if (!string.IsNullOrWhiteSpace(protocolExtra.Hy2RealmUrl))
                    {
                        streamSettings.finalmask.udp.Add(new Mask4Ray
                        {
                            type = "realm",
                            settings = new MaskSettings4Ray { url = protocolExtra.Hy2RealmUrl }
                        });
                    }
                    if (!ports.IsNullOrEmpty() && (ports.Contains(':') || ports.Contains('-') || ports.Contains(',')))
                    {
                        streamSettings.finalmask.udp.Add(new Mask4Ray
                        {
                            type = "udphop",
                            settings = new MaskSettings4Ray
                            {
                                mode = "intervalremote",
                                remotePorts = ports.Replace(':', '-'),
                                interval = XrayAdvancedConfig.HopInterval(hopInterval)
                            }
                        });
                    }
                    break;

                case "masque":
                    var masqueHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Authorization"] = $"Basic {Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{server.Username}:{server.Password}"))}"
                    };
                    if (server.ProtoExtra.MasqueHeaders.IsNotEmpty())
                    {
                        foreach (var line in server.ProtoExtra.MasqueHeaders.Split(['\r', '\n', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            var index = line.IndexOf(':');
                            if (index > 0 && index < line.Length - 1)
                            {
                                masqueHeaders[line[..index].Trim()] = line[(index + 1)..].Trim();
                            }
                        }
                    }
                    streamSettings.masqueSettings = new MasqueSettings4Ray
                    {
                        path = server.ProtoExtra.MasquePath.IsNullOrEmpty() ? "/" : server.ProtoExtra.MasquePath,
                        headers = masqueHeaders
                    };
                    break;

                default:
                    //tcp
                    if (server.HeaderType == Constants.TcpHeaderHttp)
                    {
                        TcpSettings4Ray tcpSettings = new()
                        {
                            header = new Header4Ray
                            {
                                type = server.HeaderType
                            }
                        };

                        //request Host
                        var request = EmbedUtils.GetEmbedText(Constants.V2raySampleHttpRequestFileName);
                        var arrHost = host.Split(',');
                        var host2 = string.Join(",".AppendQuotes(), arrHost);
                        request = request.Replace("$requestHost$", $"{host2.AppendQuotes()}");
                        request = request.Replace("$requestUserAgent$", $"{useragent.AppendQuotes()}");
                        //Path
                        var pathHttp = @"/";
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            var arrPath = path.Split(',');
                            pathHttp = string.Join(",".AppendQuotes(), arrPath);
                        }
                        request = request.Replace("$requestPath$", $"{pathHttp.AppendQuotes()}");
                        tcpSettings.header.request = JsonUtils.Deserialize<object>(request);

                        streamSettings.tcpSettings = tcpSettings;
                    }
                    break;
            }
        }

        return streamSettings;
    }

    public static string getUUID(string uuid)
    {
        if (uuid.Length == 36 || uuid.Length == 32)
        {
            return uuid;
        }
        return uuid.GenerateUUIDv5();
    }

    private static Inbounds4Ray GenerateInbound()
    {
        var inbound = new Inbounds4Ray();
        inbound.tag = EInboundProtocol.mixed.ToString();
        inbound.port = Global.Settings.Socks5LocalPort;
        inbound.protocol = EInboundProtocol.mixed.ToString();
        inbound.listen = Global.Settings.LocalAddress;

        inbound.settings = new Inboundsettings4Ray();
        inbound.settings.auth = "noauth";
        inbound.settings.udp = true;

        return inbound;
    }

    private static void GenOutboundMux(Outbounds4Ray outbound, bool enabledTCP = false, bool enabledUDP = false)
    {
        {
            outbound.mux = new Mux4Ray();
            outbound.mux.enabled = false;
            outbound.mux.concurrency = -1;

            if (enabledTCP)
            {
                outbound.mux.enabled = true;
                outbound.mux.concurrency = Global.Settings.V2RayConfig.Mux4RayItem.Concurrency;
            }
            else if (enabledUDP)
            {
                outbound.mux.enabled = true;
                outbound.mux.xudpConcurrency = Global.Settings.V2RayConfig.Mux4RayItem.XudpConcurrency;
                outbound.mux.xudpProxyUDP443 = Global.Settings.V2RayConfig.Mux4RayItem.XudpProxyUDP443;
            }
        }
    }
}
