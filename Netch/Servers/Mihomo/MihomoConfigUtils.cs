using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Netch.Enums;
using Netch.Models;
using Netch.Utils;

namespace Netch.Servers;

public static class MihomoConfigUtils
{
    public const string ProxyName = "SSR_SELECTED";

    public static JsonObject BuildProxy(Server server)
    {
        ArgumentNullException.ThrowIfNull(server);
        var proxy = BuildBaseProxy(server);
        ValidateNodeOptions(server.MihomoOptions);
        CoreProfileOptions.MergeObject(proxy, server.MihomoOptions);
        return proxy;
    }

    internal static void ValidateNodeOptions(JsonObject? options)
    {
        if (options == null)
            return;

        foreach (var (key, value) in options)
        {
            var valid = key switch
            {
                "udp" or "tfo" or "mptcp" => value is JsonValue flag && flag.TryGetValue<bool>(out _),
                "ip-version" => value is JsonValue ip && ip.TryGetValue<string>(out var version) &&
                    version is "dual" or "ipv4" or "ipv6" or "ipv4-prefer" or "ipv6-prefer",
                _ => false
            };
            if (!valid)
                throw new MessageException("Mihomo 高级只接受 udp、tfo、mptcp 布尔值和有效的 ip-version。");
        }
    }

    private static JsonObject BuildBaseProxy(Server server)
    {
        if (server is MihomoServer raw)
            return BuildRawProxy(raw, raw.Proxy);
        if (server.ClashProxy is { } imported)
            return BuildRawProxy(server, imported);

        // Keep VMess subclasses ahead of the base pattern so each protocol uses its own mapping.
        JsonObject proxy = server switch
        {
            ShadowsocksRServer ssr => BuildShadowsocksR(ssr),
            VLESSServer vless => BuildVless(vless),
            TUICServer tuic => BuildTuic(tuic),
            AnytlsServer anytls => BuildAnytls(anytls),
            VMessServer vmess => BuildVmess(vmess),
            ShadowsocksServer shadowsocks => BuildShadowsocks(shadowsocks),
            SocksServer socks => BuildSocks(socks),
            HttpServer http => BuildHttp(http),
            TrojanServer trojan => BuildTrojan(trojan),
            Hysteria2Server hysteria2 => BuildHysteria2(hysteria2),
            WireGuardServer wireGuard => BuildWireGuard(wireGuard),
            SnellServer snell => BuildSnell(snell),
            _ => throw new MessageException($"Mihomo: {server.ConfigType} has no typed Mihomo mapping. Use a native Mihomo single-proxy node.")
        };

        if (server.MuxEnabled == true)
            throw new MessageException($"Mihomo: mux options for {server.ConfigType} are not represented by this typed mapping; use a native Mihomo single-proxy node.");
        if (server.ProtoExtra?.Uot == true && server.ConfigType == EConfigType.TUIC)
            throw new MessageException("Mihomo: TUIC udp-over-stream is not represented by this typed mapping; use a native Mihomo single-proxy node.");
        ApplyTls(server, proxy);
        if (server.ConfigType is EConfigType.VMess or EConfigType.VLESS or EConfigType.Trojan)
            ApplyTransport(server, proxy);
        else if (server is not (SnellServer or MihomoServer) &&
                 CoreCapabilities.NormalizeTransport(server.Network, ECoreType.Mihomo) is not ("" or "tcp"))
            throw new MessageException($"Mihomo: {server.ConfigType} does not support the imported transport field.");

        MihomoProxySupport.Validate(proxy);
        return proxy;
    }

    public static Task<JsonObject> GenerateClientConfigAsync(Server server, ushort? socksPort = null, CancellationToken cancellationToken = default)
    {
        return GenerateClientConfigAsync(server, socksPort, false, cancellationToken);
    }

    internal static async Task<JsonObject> GenerateClientConfigAsync(Server server, ushort? socksPort, bool useTunRouting, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (CoreCapabilities.Resolve(server) != ECoreType.Mihomo)
            throw new MessageException(i18N.Translate("Mihomo: the selected node does not use Mihomo."));

        var proxy = BuildProxy(server);
        var name = MihomoProxySupport.GetString(proxy, "name") ?? ProxyName;
        var port = socksPort is { } selectedPort ? selectedPort : server.PreSocksPort ?? Global.Settings.Socks5LocalPort;
        if (port is < 1 or > 65535)
            throw new MessageException(i18N.Translate("Mihomo: a valid local SOCKS port is required."));

        var dnsProfile = EffectiveDnsProfile.Resolve(server);
        var root = new JsonObject
        {
            ["socks-port"] = port,
            ["allow-lan"] = false,
            ["bind-address"] = IPAddress.Loopback.ToString(),
            ["mode"] = "rule",
            ["log-level"] = Global.Settings.MihomoLogLevel == "debug" ? "debug" : "info",
            ["ipv6"] = Global.Settings.MihomoIpv6,
            ["dns"] = BuildMihomoDns(dnsProfile),
            ["tun"] = new JsonObject { ["enable"] = false },
            ["geo-auto-update"] = false,
            ["proxies"] = new JsonArray(proxy),
            ["rules"] = new JsonArray($"MATCH,{name}")
        };

        ApplyKeepAlive(root, server);

        var targets = CoreConnectionTargets.GetTargets(server);
        var dns = server.EffectiveDns;
        var hosts = new JsonObject();
        foreach (var target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IPAddress.TryParse(target.Host, out _))
                continue;

            var addresses = await DnsUtils.LookupServerFamiliesAsync(target.Host, dns, Global.Settings.MihomoIpv6, cancellationToken);
            if (useTunRouting && addresses[0] != null && addresses[1] is { } ipv6 && !IPAddress.IsLoopback(ipv6))
            {
                try
                {
                    NetRoute.GetBestRouteTemplate(AddressFamily.InterNetworkV6);
                }
                catch (MessageException)
                {
                    // Keep proxied IPv6 available, but bootstrap over IPv4 only.
                    addresses[1] = null;
                    if (proxy["type"]?.GetValue<string>() == "ssr")
                        proxy["ip-version"] = "ipv4";
                }
            }

            var resolved = addresses.OfType<IPAddress>().Select(address => address.ToString()).Distinct().ToArray();
            if (resolved.Length == 0)
                throw new MessageException(i18N.Translate("Mihomo: a proxy server address could not be resolved before startup."));
            hosts[target.Host] = new JsonArray(resolved.Select(address => (JsonNode?)JsonValue.Create(address)).ToArray());
        }
        // 订阅 hosts 仅作为静态映射补充；节点预解析的 hosts 优先，确保节点地址始终可用。
        // 节点没有 hosts 时不写入，让 Mihomo 走系统 hosts。
        foreach (var (domain, addresses) in dnsProfile.Hosts)
            if (!hosts.ContainsKey(domain) && addresses.Count > 0)
                hosts[domain] = new JsonArray(addresses.Select(ip => (JsonNode?)JsonValue.Create(ip)).ToArray());
        if (hosts.Count > 0)
            root["hosts"] = hosts;
        return root;
    }

    /// <summary>
    ///     构造 Mihomo 的 dns 段。数据来自核心无关的 <see cref="EffectiveDnsProfile"/>：
    ///     节点订阅快照优先，节点没有 DNS 时回退到设置里的全局 DNS。
    ///     强制 redir-host，避免 fake-ip 与节点 IP 预解析冲突。
    /// </summary>
    private static JsonObject BuildMihomoDns(EffectiveDnsProfile profile)
    {
        if (profile.IsEmpty)
            return new JsonObject { ["enable"] = false };

        var dns = new JsonObject();
        if (profile.Nameservers.Count > 0)
            dns["nameserver"] = new JsonArray(profile.Nameservers.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray());
        if (profile.Fallback.Count > 0)
        {
            dns["fallback"] = new JsonArray(profile.Fallback.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray());
            if (profile.FallbackFilter != null)
                dns["fallback-filter"] = profile.FallbackFilter.DeepClone();
            if (profile.FallbackLazyQuery is { } lazy)
                dns["fallback-lazy-query"] = lazy;
        }
        if (profile.DefaultNameservers.Count > 0)
            dns["default-nameserver"] = new JsonArray(profile.DefaultNameservers.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray());
        if (profile.DirectNameservers.Count > 0)
        {
            dns["direct-nameserver"] = new JsonArray(profile.DirectNameservers.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray());
            if (profile.DirectNameserversFollowPolicy is { } followPolicy)
                dns["direct-nameserver-follow-policy"] = followPolicy;
        }
        if (profile.Policy.Count > 0)
        {
            var policy = new JsonObject();
            foreach (var (pattern, servers) in profile.Policy)
                policy[pattern] = new JsonArray(servers.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray());
            dns["nameserver-policy"] = policy;
        }
        dns["enable"] = true;
        dns["enhanced-mode"] = "redir-host";
        return dns;
    }

    private static void ApplyKeepAlive(JsonObject root, Server server)
    {
        var keepAlive = KeepAliveOptions.Resolve(server);
        if (!keepAlive.Enabled)
            return;
        root["keep-alive-idle"] = keepAlive.Idle;
        root["keep-alive-interval"] = keepAlive.Interval;
        root["disable-keep-alive"] = false;
    }

    private static JsonObject BuildRawProxy(Server server, JsonObject source)
    {
        var proxy = source.DeepClone().AsObject();
        var type = MihomoProxySupport.GetString(proxy, "type");
        if (!MihomoProxySupport.IsSupported(type))
            throw new MessageException("Mihomo: select a supported proxy type.");
        if (type == "openvpn" && string.IsNullOrWhiteSpace(MihomoProxySupport.GetString(proxy, "ca")))
            throw new MessageException("Mihomo: OpenVPN requires a CA certificate in its native proxy JSON.");

        proxy["name"] = ProxyNameFor(server);
        var hasCompositeEndpoint = proxy["peers"] is JsonArray || proxy["servers"] is JsonArray ||
                                  proxy["endpoints"] is JsonArray || proxy["endpoint"] != null;
        var hasScalarHost = !hasCompositeEndpoint && MihomoProxySupport.GetString(proxy, "server") != null;
        if (!MihomoProxySupport.HasOptionalEndpoint(type) && !hasScalarHost)
            throw new MessageException("Mihomo: this proxy type requires a scalar server endpoint.");
        if (hasScalarHost)
        {
            if (!string.IsNullOrWhiteSpace(server.Address))
                proxy["server"] = CoreConnectionTargets.GetHost(server.Address)
                    ?? throw new MessageException("Mihomo: server must be a valid host name or IP address.");
            if (server.Port is >= 1 and <= 65535)
                proxy["port"] = server.Port;
        }

        MihomoProxySupport.Validate(proxy);
        return proxy;
    }

    private static JsonObject BuildShadowsocksR(ShadowsocksRServer server)
    {
        ShadowsocksRUtil.Validate(server);
        var proxy = HostProxy(server, "ssr");
        proxy["password"] = server.Password;
        proxy["cipher"] = server.EncryptMethod.Trim().ToLowerInvariant();
        proxy["protocol"] = server.Protocol;
        proxy["protocol-param"] = server.ProtocolParam ?? string.Empty;
        proxy["obfs"] = server.OBFS;
        proxy["obfs-param"] = server.OBFSParam ?? string.Empty;
        proxy["udp"] = server.UdpEnabled;
        proxy["ip-version"] = "ipv4-prefer";
        return proxy;
    }

    private static JsonObject BuildShadowsocks(ShadowsocksServer server)
    {
        EnsureNoOpaqueExtra(server);
        var proxy = HostProxy(server, "ss");
        proxy["cipher"] = Required(server.ProtoExtra?.SsMethod, "Shadowsocks cipher");
        proxy["password"] = Required(server.Password, "Shadowsocks password");
        proxy["udp"] = true;
        return proxy;
    }

    private static JsonObject BuildSocks(SocksServer server)
    {
        EnsureNoOpaqueExtra(server);
        var proxy = HostProxy(server, "socks5");
        if (!string.IsNullOrWhiteSpace(server.Username)) proxy["username"] = server.Username;
        if (!string.IsNullOrWhiteSpace(server.Password)) proxy["password"] = server.Password;
        proxy["udp"] = true;
        return proxy;
    }

    private static JsonObject BuildHttp(HttpServer server)
    {
        EnsureNoOpaqueExtra(server);
        var proxy = HostProxy(server, "http");
        if (!string.IsNullOrWhiteSpace(server.Username)) proxy["username"] = server.Username;
        if (!string.IsNullOrWhiteSpace(server.Password)) proxy["password"] = server.Password;
        return proxy;
    }

    private static JsonObject BuildVmess(VMessServer server)
    {
        EnsureNoOpaqueExtra(server);
        var proxy = HostProxy(server, "vmess");
        proxy["uuid"] = Required(server.Password, "VMess user ID");
        proxy["alterId"] = server.ProtoExtra?.AlterId ?? 0;
        proxy["cipher"] = string.IsNullOrWhiteSpace(server.ProtoExtra?.VmessSecurity) ? "auto" : server.ProtoExtra.VmessSecurity;
        proxy["udp"] = true;
        return proxy;
    }

    private static JsonObject BuildVless(VLESSServer server)
    {
        EnsureNoOpaqueExtra(server);
        var proxy = HostProxy(server, "vless");
        proxy["uuid"] = Required(server.Password, "VLESS user ID");
        if (!string.IsNullOrWhiteSpace(server.ProtoExtra?.VlessEncryption) && server.ProtoExtra.VlessEncryption != "none")
            proxy["encryption"] = server.ProtoExtra.VlessEncryption;
        if (!string.IsNullOrWhiteSpace(server.ProtoExtra?.Flow))
            proxy["flow"] = server.ProtoExtra.Flow;
        proxy["udp"] = true;
        return proxy;
    }

    private static JsonObject BuildTrojan(TrojanServer server)
    {
        EnsureNoOpaqueExtra(server);
        var proxy = HostProxy(server, "trojan");
        proxy["password"] = Required(server.Password, "Trojan password");
        if (!string.IsNullOrWhiteSpace(server.ProtoExtra?.Flow))
            proxy["flow"] = server.ProtoExtra.Flow;
        proxy["udp"] = true;
        return proxy;
    }

    private static JsonObject BuildHysteria2(Hysteria2Server server)
    {
        EnsureNoOpaqueExtra(server, allowCertSha: true);
        var defaultPort = !string.IsNullOrWhiteSpace(server.ProtoExtra?.Ports) ? FirstPort(server.ProtoExtra.Ports) : null;
        var proxy = HostProxy(server, "hysteria2", defaultPort);
        proxy["password"] = Required(server.Password, "Hysteria2 password");
        proxy["up"] = $"{server.ProtoExtra?.UpMbps ?? Global.Settings.HysteriaItem.UpMbps} Mbps";
        proxy["down"] = $"{server.ProtoExtra?.DownMbps ?? Global.Settings.HysteriaItem.DownMbps} Mbps";
        if (!string.IsNullOrWhiteSpace(server.ProtoExtra?.Ports))
            proxy["ports"] = server.ProtoExtra.Ports;
        if (!string.IsNullOrWhiteSpace(server.ProtoExtra?.HopInterval))
            proxy["hop-interval"] = server.ProtoExtra.HopInterval;
        if (!string.IsNullOrWhiteSpace(server.ProtoExtra?.SalamanderPass))
        {
            proxy["obfs"] = "salamander";
            proxy["obfs-password"] = server.ProtoExtra.SalamanderPass;
        }
        if (!string.IsNullOrWhiteSpace(server.ProtoExtra?.GeckoMinPacketSize) ||
            !string.IsNullOrWhiteSpace(server.ProtoExtra?.GeckoMaxPacketSize))
            throw new MessageException("Mihomo: Hysteria2 Gecko obfuscation is not represented by this typed mapping; use a native Mihomo single-proxy node.");
        if (!string.IsNullOrWhiteSpace(server.CertSha)) proxy["fingerprint"] = server.CertSha;
        return proxy;
    }

    private static JsonObject BuildWireGuard(WireGuardServer server)
    {
        EnsureNoOpaqueExtra(server);
        if (server.SingboxOptions?.Endpoint is { Count: > 0 })
            throw new MessageException("Mihomo: WireGuard sing-box endpoint JSON is not a Mihomo proxy; use a native Mihomo single-proxy node.");
        var publicKey = string.IsNullOrWhiteSpace(server.ProtoExtra?.WgPublicKey) ? server.PublicKey : server.ProtoExtra.WgPublicKey;
        var proxy = HostProxy(server, "wireguard");
        proxy["private-key"] = Required(server.Password, "WireGuard private key");
        proxy["public-key"] = Required(publicKey, "WireGuard peer public key");
        proxy["udp"] = true;
        if (!string.IsNullOrWhiteSpace(server.ProtoExtra?.WgPresharedKey))
            proxy["pre-shared-key"] = server.ProtoExtra.WgPresharedKey;
        if (!string.IsNullOrWhiteSpace(server.ProtoExtra?.WgInterfaceAddress))
        {
            var addresses = SplitValues(server.ProtoExtra.WgInterfaceAddress);
            var ipv4 = addresses.FirstOrDefault(value => !value.Contains(':'));
            var ipv6 = addresses.FirstOrDefault(value => value.Contains(':'));
            if (ipv4 != null) proxy["ip"] = ipv4;
            if (ipv6 != null) proxy["ipv6"] = ipv6;
        }
        if (server.ProtoExtra?.WgMtu is > 0)
            proxy["mtu"] = server.ProtoExtra.WgMtu;
        if (!string.IsNullOrWhiteSpace(server.ProtoExtra?.WgReserved))
            proxy["reserved"] = ParseReserved(server.ProtoExtra.WgReserved);
        return proxy;
    }

    private static JsonObject BuildTuic(TUICServer server)
    {
        EnsureNoOpaqueExtra(server);
        var proxy = HostProxy(server, "tuic");
        proxy["uuid"] = Required(server.Username, "TUIC UUID");
        proxy["password"] = Required(server.Password, "TUIC password");
        if (!string.IsNullOrWhiteSpace(server.HeaderType))
            proxy["congestion-controller"] = server.HeaderType;
        proxy["udp-relay-mode"] = "native";
        return proxy;
    }

    private static JsonObject BuildAnytls(AnytlsServer server)
    {
        EnsureNoOpaqueExtra(server);
        var proxy = HostProxy(server, "anytls");
        proxy["password"] = Required(server.Password, "AnyTLS password");
        proxy["udp"] = true;
        return proxy;
    }

    private static JsonObject BuildSnell(SnellServer server)
    {
        EnsureNoOpaqueExtra(server);
        if (server.Version != 4)
            throw new MessageException("Mihomo: this Snell mapping supports version 4 only; use a native Mihomo proxy for other versions.");
        if (!string.IsNullOrWhiteSpace(server.Network))
            throw new MessageException("Mihomo: the Snell network field is not represented by this typed mapping; use a native Mihomo single-proxy node.");
        var proxy = HostProxy(server, "snell");
        proxy["psk"] = Required(server.Password, "Snell PSK");
        proxy["version"] = server.Version;
        if (!string.IsNullOrWhiteSpace(server.UserKey)) proxy["userkey"] = server.UserKey;
        if (server.Reuse) proxy["reuse"] = true;
        if (!string.IsNullOrWhiteSpace(server.ObfsMode) || !string.IsNullOrWhiteSpace(server.ObfsHost))
        {
            var obfs = new JsonObject();
            if (!string.IsNullOrWhiteSpace(server.ObfsMode)) obfs["mode"] = server.ObfsMode;
            if (!string.IsNullOrWhiteSpace(server.ObfsHost)) obfs["host"] = server.ObfsHost;
            proxy["obfs-opts"] = obfs;
        }
        return proxy;
    }

    private static JsonObject HostProxy(Server server, string type, int? defaultPort = null)
    {
        var address = CoreConnectionTargets.GetHost(server.Address)
            ?? throw new MessageException($"Mihomo: {server.ConfigType} requires a valid server address.");
        var port = server.Port is >= 1 and <= 65535 ? server.Port : defaultPort;
        if (port is null)
            throw new MessageException($"Mihomo: {server.ConfigType} requires a valid server port.");
        return new JsonObject
        {
            ["name"] = ProxyNameFor(server),
            ["type"] = type,
            ["server"] = address,
            ["port"] = port.Value
        };
    }

    private static void ApplyTls(Server server, JsonObject proxy)
    {
        var type = MihomoProxySupport.GetString(proxy, "type") ?? string.Empty;
        if (type == "openvpn")
            return;
        var supportsTls = type is "http" or "vmess" or "vless" or "trojan" or "hysteria2" or "tuic" or "anytls" or "masque";
        var requiresTls = type is "trojan" or "hysteria2" or "tuic" or "anytls" or "masque";
        var reality = string.Equals(server.StreamSecurity, Constants.StreamSecurityReality, StringComparison.OrdinalIgnoreCase);
        var tlsRequested = requiresTls || string.Equals(server.StreamSecurity, Constants.StreamSecurity, StringComparison.OrdinalIgnoreCase) || reality;

        if (!string.IsNullOrWhiteSpace(server.StreamSecurity) &&
            !string.Equals(server.StreamSecurity, Constants.StreamSecurity, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(server.StreamSecurity, Constants.StreamSecurityReality, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(server.StreamSecurity, "none", StringComparison.OrdinalIgnoreCase) &&
            type is not ("openvpn" or "snell"))
            throw new MessageException($"Mihomo: unsupported TLS mode for {server.ConfigType}.");
        if (reality && type != "vless")
            throw new MessageException("Mihomo: REALITY mapping is available only for VLESS nodes.");
        if (reality && server.AllowInsecure == true)
            throw new MessageException("Mihomo: VLESS REALITY cannot skip certificate verification.");

        var tlsFieldsPresent = !string.IsNullOrWhiteSpace(server.Sni) || !string.IsNullOrWhiteSpace(server.Alpn) ||
            !string.IsNullOrWhiteSpace(server.Fingerprint) || server.AllowInsecure == true || reality;
        if ((!supportsTls && tlsFieldsPresent) || (!tlsRequested && tlsFieldsPresent))
            throw new MessageException($"Mihomo: TLS fields are incompatible with the {server.ConfigType} proxy.");

        if (!supportsTls || !tlsRequested)
            return;
        proxy["tls"] = true;
        if (!string.IsNullOrWhiteSpace(server.Sni)) proxy["servername"] = server.Sni;
        if (server.AllowInsecure == true) proxy["skip-cert-verify"] = true;
        if (server.GetAlpn() is { Count: > 0 } alpn)
            proxy["alpn"] = new JsonArray(alpn.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
        if (!string.IsNullOrWhiteSpace(server.Fingerprint)) proxy["client-fingerprint"] = server.Fingerprint;
        if (reality)
        {
            if (string.IsNullOrWhiteSpace(server.PublicKey) || string.IsNullOrWhiteSpace(server.ShortId))
                throw new MessageException("Mihomo: VLESS REALITY requires a public key and short ID.");
            proxy["reality-opts"] = new JsonObject { ["public-key"] = server.PublicKey, ["short-id"] = server.ShortId };
        }
    }

    private static void ApplyTransport(Server server, JsonObject proxy)
    {
        CoreCapabilities.ValidateTransport(server, ECoreType.Mihomo);
        var network = CoreCapabilities.NormalizeTransport(server.Network, ECoreType.Mihomo);
        if (server.HeaderType == Constants.TcpHeaderHttp && network == "tcp")
            network = "http";
        if (!CoreCapabilities.AvailableTransports(server.ConfigType, ECoreType.Mihomo).Contains(network))
            throw new MessageException($"Mihomo: the selected transport is not supported by {server.ConfigType}.");
        proxy["network"] = network;

        switch (network)
        {
            case "tcp":
                break;
            case "ws":
                proxy["ws-opts"] = TransportOptions(server, includeServiceName: false);
                break;
            case "h2":
                proxy["h2-opts"] = Http2Options(server);
                break;
            case "http":
                proxy["http-opts"] = HttpOptions(server);
                break;
            case "grpc":
                var grpc = new JsonObject();
                if (!string.IsNullOrWhiteSpace(server.Path)) grpc["grpc-service-name"] = server.Path;
                if (server.HeaderType is Constants.GrpcGunMode or Constants.GrpcMultiMode)
                    grpc["grpc-mode"] = server.HeaderType;
                proxy["grpc-opts"] = grpc;
                break;
            case "httpupgrade":
                proxy["network"] = "ws";
                var upgrade = TransportOptions(server, includeServiceName: false);
                upgrade["v2ray-http-upgrade"] = true;
                proxy["ws-opts"] = upgrade;
                break;
            default:
                throw new MessageException($"Mihomo: unsupported transport {network}.");
        }
    }

    private static JsonObject Http2Options(Server server)
    {
        var options = new JsonObject();
        if (!string.IsNullOrWhiteSpace(server.Path))
            options["path"] = server.Path;
        if (!string.IsNullOrWhiteSpace(server.RequestHost))
            options["host"] = new JsonArray(SplitValues(server.RequestHost).Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
        return options;
    }

    private static JsonObject HttpOptions(Server server)
    {
        var options = new JsonObject();
        if (!string.IsNullOrWhiteSpace(server.Path))
            options["path"] = new JsonArray(SplitValues(server.Path).Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
        if (!string.IsNullOrWhiteSpace(server.RequestHost))
            options["headers"] = new JsonObject
            {
                ["Host"] = new JsonArray(SplitValues(server.RequestHost).Select(value => (JsonNode?)JsonValue.Create(value)).ToArray())
            };
        return options;
    }

    private static JsonObject TransportOptions(Server server, bool includeServiceName)
    {
        var options = new JsonObject();
        if (!string.IsNullOrWhiteSpace(server.Path)) options["path"] = server.Path;
        if (!string.IsNullOrWhiteSpace(server.RequestHost))
            options["headers"] = new JsonObject { ["Host"] = server.RequestHost };
        if (includeServiceName && !string.IsNullOrWhiteSpace(server.Path)) options["grpc-service-name"] = server.Path;
        return options;
    }

    private static JsonArray ParseReserved(string text)
    {
        var result = new JsonArray();
        foreach (var value in SplitValues(text))
        {
            if (!byte.TryParse(value, out var parsed))
                throw new MessageException("Mihomo: WireGuard reserved values must be bytes from 0 to 255.");
            result.Add(parsed);
        }
        return result;
    }

    private static string[] SplitValues(string value) => value.Split([',', ';', ' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static int? FirstPort(string value)
    {
        var first = value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(first)) return null;
        var separator = first.IndexOfAny(['-', ':']);
        if (separator > 0) first = first[..separator].Trim();
        return int.TryParse(first, out var port) && port is >= 1 and <= 65535 ? port : null;
    }

    private static void EnsureNoOpaqueExtra(Server server, bool allowCertSha = false)
    {
        if (!string.IsNullOrWhiteSpace(server.Extra))
            throw new MessageException($"Mihomo: {server.ConfigType} Extra is not a Mihomo proxy object. Use a native Mihomo single-proxy node.");
        if (!string.IsNullOrWhiteSpace(server.Cert) || !allowCertSha && !string.IsNullOrWhiteSpace(server.CertSha) ||
            !string.IsNullOrWhiteSpace(server.EchConfigList) || !string.IsNullOrWhiteSpace(server.EchForceQuery) ||
            !string.IsNullOrWhiteSpace(server.Mldsa65Verify) || !string.IsNullOrWhiteSpace(server.SpiderX))
            throw new MessageException($"Mihomo: imported certificate/ECH/REALITY fields need an explicit {server.ConfigType} mapping.");
    }

    private static string Required(string? value, string field) => !string.IsNullOrWhiteSpace(value)
        ? value
        : throw new MessageException($"Mihomo: {field} is required.");

    private static string ProxyNameFor(Server server)
    {
        var value = string.IsNullOrWhiteSpace(server.Remarks) ? ProxyName : server.Remarks.Trim();
        value = value.Replace(',', '_').Replace('\r', ' ').Replace('\n', ' ');
        return value is "DIRECT" or "REJECT" or "REJECT-DROP" or "COMPATIBLE" or "PASS" or "PASS-RULE" or "GLOBAL"
            ? "NETCH_" + value
            : value;
    }
}
