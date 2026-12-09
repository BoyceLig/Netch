using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Netch.Enums;
using Netch.Manager;
using Netch.Models;
using Netch.Utils;

#pragma warning disable VSTHRD200

namespace Netch.Servers;

public static class SingboxConfigUtils
{
    private const string MixedTag = "mixed";
    private const string ProxyTag = "proxy";
    private const string EndpointTag = "vpn-endpoint";
    private const string WireGuardTag = "wireguard-endpoint";

    public static async Task<JsonObject> GenerateClientConfigAsync(Server server)
    {
        var options = SingboxAdvancedConfig.Effective(server);
        var isEndpoint = CoreCapabilities.IsEndpoint(server);
        var hysteriaOverrides = server.ConfigType == EConfigType.Hysteria2 ? GetHysteria2Overrides(server, options) : null;
        var realm = GetHysteria2Realm(hysteriaOverrides);
        var root = new JsonObject
        {
            // Guard waits for sing-box's "started" message, which is emitted at info level.
            ["log"] = new JsonObject { ["level"] = isEndpoint ? "warning" : "info" },
            ["inbounds"] = new JsonArray(GenerateInbound()),
            ["outbounds"] = new JsonArray(),
            ["route"] = new JsonObject()
        };

        var nodeDns = server.EffectiveDns;
        if (isEndpoint)
        {
            var endpoint = BuildEndpoint(await ResolvedEndpointNodeAsync(server, nodeDns), options);
            SingboxAdvancedConfig.ValidateEndpoint(endpoint, server.ConfigType);
            root["endpoints"] = new JsonArray(endpoint);
        }
        else
        {
            AddDns(root, realm == null ? Text(hysteriaOverrides ?? new JsonObject(), "server").NullIfEmpty() ?? server.Address : CoreConnectionTargets.GetHost(Text(realm, "server_url")));
            ApplyImportedDns(root, server);
            root["outbounds"] = new JsonArray(await GenerateOutboundAsync(server, options, root, hysteriaOverrides, realm != null, nodeDns));
        }

        SingboxAdvancedConfig.ApplyRoot(root, options, server.ConfigType is EConfigType.OpenVPN or EConfigType.OpenConnect);
        if (root["route"] is not JsonObject route)
            throw Error("Root.route must be a JSON object.");
        route["final"] = isEndpoint ? GetEndpointTag(server.ConfigType) : ProxyTag;
        return root;
    }

    private static JsonObject GenerateInbound() => new()
    {
        ["type"] = "mixed",
        ["tag"] = MixedTag,
        ["listen"] = Global.Settings.LocalAddress,
        ["listen_port"] = Global.Settings.Socks5LocalPort
    };

    private static void AddDns(JsonObject root, string? address)
    {
        if (address != null && Utils.Utils.IsIp(address))
            return;
        if (!Global.Settings.OutboundDNS_Enabled)
            return;
        var resolver = Global.Settings.OutboundDNS_UseDomainName
            ? ParseDnsAddress(Global.Settings.OutboundDNS)
            : new JsonObject { ["type"] = "local" };
        if (resolver == null)
            return;

        resolver["tag"] = "OutboundServer";
        var dns = new JsonObject { ["servers"] = new JsonArray(resolver) };
        if (Text(resolver, "type") != "dhcp" && !string.IsNullOrEmpty(Text(resolver, "server")) &&
            !Utils.Utils.IsIp(Text(resolver, "server")))
        {
            resolver["domain_resolver"] = "Bootstrap";
            ((JsonArray)dns["servers"]!).Add(new JsonObject { ["type"] = "local", ["tag"] = "Bootstrap" });
        }
        root["dns"] = dns;
        ((JsonObject)root["route"]!)["default_domain_resolver"] = "OutboundServer";

        // ECH query resolvers are merged into the generated DNS server list.
    }

    /// <summary>
    ///     把核心无关的 <see cref="EffectiveDnsProfile"/> 转换成 sing-box dns 段。
    ///     DNS 来源为节点订阅快照或设置里的全局 DNS；hosts 只在节点提供时用 predefined 规则表达，
    ///     位于 fake-ip / local 等规则之前，节点没有时走系统 hosts。
    /// </summary>
    private static void ApplyImportedDns(JsonObject root, Server server)
    {
        var profile = EffectiveDnsProfile.Resolve(server);
        if (profile.IsEmpty)
            return;

        var dns = root["dns"] as JsonObject ?? new JsonObject();
        var servers = dns["servers"] as JsonArray ?? new JsonArray();

        // bootstrap：优先用 default-nameserver / 全局 DNS 里的 IP；都没有时用 local（走系统解析）。
        string? bootstrapTag = null;
        var bootstrapAddress = profile.DefaultNameservers.Concat(profile.Nameservers)
            .Concat(Global.Settings.OutboundDNSs)
            .Select(ClashDnsAddress.Normalize)
            .FirstOrDefault(address => address != null && Utils.Utils.IsIp(address));
        bootstrapTag = "DnsBootstrap";
        servers.Add(bootstrapAddress != null
            ? new JsonObject { ["type"] = "udp", ["server"] = bootstrapAddress, ["tag"] = bootstrapTag }
            : new JsonObject { ["type"] = "local", ["tag"] = bootstrapTag });

        string? AddServers(IEnumerable<string> addresses, string? firstTag = null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in addresses)
            {
                if (!ClashDnsAddress.TrySingbox(raw, out var type, out var address))
                    continue;
                // sing-box 1.14 的 DNS server 统一用 server 字段（server_url 仅用于 Hysteria2 realm）。
                var item = new JsonObject { ["type"] = type, ["server"] = address };
                if (type is "https" or "h3")
                {
                    var (host, _, port, path) = Utils.Utils.ParseUrl(address);
                    if (host.IsNotEmpty())
                    {
                        item["server"] = host;
                        if (port != 0)
                            item["server_port"] = port;
                        if (path.IsNotEmpty() && path != "/")
                            item["path"] = path;
                    }
                }
                else if (address.StartsWith("[") && TrySplitBracketedIpv6(address, out var ipv6, out var port6))
                {
                    item["server"] = ipv6;
                    if (port6 != 0)
                        item["server_port"] = port6;
                }
                else if (!IPAddress.TryParse(address, out _))
                {
                    // tls:// / tcp:// / 裸地址的 host:port 拆成 server + server_port。
                    var separator = address.LastIndexOf(':');
                    if (separator > 0 && int.TryParse(address[(separator + 1)..], out var port) &&
                        !address.Contains(']'))
                    {
                        item["server"] = address[..separator];
                        item["server_port"] = port;
                    }
                }
                // 域名型 DNS server 需要 domain_resolver 指定由谁解析其自身域名。
                if (!Utils.Utils.IsIp(Text(item, "server")))
                    item["domain_resolver"] = bootstrapTag;
                // 主列表 / fallback / 引导 DNS 重叠时只保留一份解析器。
                if (!seen.Add($"{type}|{Text(item, "server")}|{Text(item, "server_port")}|{Text(item, "path")}"))
                    continue;
                if (firstTag != null && !servers.OfType<JsonObject>().Any(existing => Text(existing, "tag") == firstTag))
                    item["tag"] = firstTag;
                servers.Add(item);
            }
            return firstTag != null && servers.OfType<JsonObject>().Any(item => Text(item, "tag") == firstTag) ? firstTag : null;
        }

        if (AddServers(profile.Nameservers, "ImportedServer") is { } primaryTag)
            dns["final"] = primaryTag;
        var rules = dns["rules"] as JsonArray ?? new JsonArray();
        var policyIndex = 0;
        foreach (var (pattern, addresses) in profile.Policy.OrderBy(pair => pair.Key.StartsWith("+.", StringComparison.Ordinal) ||
                     pair.Key.StartsWith("*.", StringComparison.Ordinal) || pair.Key.StartsWith('.'))
                     .ThenByDescending(pair => pair.Key.Length))
        {
            // A sing-box DNS rule selects one server. Keep policy servers scoped to their rule.
            var tag = AddServers(addresses.Take(1), "ImportedPolicy" + ++policyIndex);
            if (tag == null)
                continue;
            var rule = new JsonObject { ["action"] = "route", ["server"] = tag };
            if (pattern.StartsWith("+.", StringComparison.Ordinal))
                rule["domain_suffix"] = pattern[2..];
            else if (pattern.StartsWith("*.", StringComparison.Ordinal))
                rule["domain_regex"] = @"^[^.]+\." + Regex.Escape(pattern[2..]) + "$";
            else if (pattern.StartsWith('.'))
                rule["domain_regex"] = @"\." + Regex.Escape(pattern[1..]) + "$";
            else
                rule["domain"] = pattern;
            rules.Add(rule);
        }
        if (profile.Fallback.Count > 0 || profile.DirectNameservers.Count > 0 || profile.Policy.Values.Any(list => list.Count > 1))
            Log.Warning("sing-box cannot reproduce Mihomo DNS fallback-filter, direct-nameserver or multi-server policy selection. Use Mihomo for these rules.");
        dns["servers"] = servers;

        if (profile.Hosts.Count > 0)
        {
            foreach (var (domain, addresses) in profile.Hosts)
            {
                var answers = HostAnswers(domain, addresses);
                if (answers.Count == 0)
                    continue;
                rules.Insert(0, new JsonObject
                {
                    ["domain"] = new JsonArray(JsonValue.Create(domain)),
                    ["action"] = "predefined",
                    ["answer"] = new JsonArray(answers.Select(answer => (JsonNode?)JsonValue.Create(answer)).ToArray())
                });
            }
        }
        if (rules.Count > 0)
            dns["rules"] = rules;

        root["dns"] = dns;
        // 让默认域名解析使用导入的 DNS 服务器。已有 OutboundServer 时沿用其 tag；否则挑第一台
        // 无 tag 的服务器打上 ImportedServer（不能覆盖 bootstrap 等已有 tag，避免引用悬空）。
        if (root["route"] is JsonObject route && !route.ContainsKey("default_domain_resolver") && servers.Count > 0)
        {
            if (servers.OfType<JsonObject>().Any(item => Text(item, "tag") == "OutboundServer"))
                route["default_domain_resolver"] = "OutboundServer";
            else if (servers.OfType<JsonObject>().Any(item => Text(item, "tag") == "ImportedServer"))
                route["default_domain_resolver"] = "ImportedServer";
        }
    }

    /// <summary>把 hosts 的 IP 列表转成 sing-box predefined 规则的 RR 字符串数组。仅接受 IP 字面量。</summary>
    private static List<string> HostAnswers(string domain, IReadOnlyList<string> addresses)
    {
        var answers = new List<string>();
        foreach (var value in addresses)
        {
            if (string.IsNullOrWhiteSpace(value) || !IPAddress.TryParse(value, out var ip))
                continue;
            var recordType = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "AAAA" : "A";
            answers.Add($"{domain}. 300 IN {recordType} {ip}");
        }
        return answers;
    }

    /// <summary>拆分 [IPv6]:port 形式的地址。</summary>
    private static bool TrySplitBracketedIpv6(string text, out string host, out int port)
    {
        host = text;
        port = 0;
        var close = text.IndexOf(']');
        if (close < 0)
            return false;
        host = text[1..close];
        if (close + 1 < text.Length && text[close + 1] == ':' && int.TryParse(text[(close + 2)..], out port))
            return true;
        port = 0;
        return true;
    }

    private static async Task<JsonObject> GenerateOutboundAsync(Server node, CoreProfileOptions options, JsonObject root,
        JsonObject? hysteriaOverrides, bool useRealm, string? nodeDns)
    {
        var type = ProtocolType(node.ConfigType);
        var outbound = new JsonObject { ["type"] = type, ["tag"] = ProxyTag };
        if (!useRealm)
        {
            var address = Text(hysteriaOverrides ?? new JsonObject(), "server").NullIfEmpty() ?? node.Address;
            if (nodeDns != null)
            {
                if (address.IsNotEmpty())
                    address = await DnsUtils.ResolveNodeAddressAsync(address, nodeDns);
            }
            else if (address.IsNotEmpty() && Global.Settings.OutboundDNS_Enabled &&
                (!Global.Settings.OutboundDNS_UseDomainName || Global.Settings.OutboundDNS.StartsWith("tls://", StringComparison.OrdinalIgnoreCase)))
                address = (await DnsUtils.LookupAsync(address)).ToString();
            outbound["server"] = address;
            outbound["server_port"] = node.Port;
        }

        switch (node.ConfigType)
        {
            case EConfigType.VMess:
                outbound["uuid"] = node.Password;
                outbound["alter_id"] = node.ProtoExtra.AlterId ?? 0;
                outbound["security"] = Constants.VmessSecurities.Contains(node.ProtoExtra.VmessSecurity)
                    ? node.ProtoExtra.VmessSecurity : Constants.DefaultSecurity;
                ApplyMux(node, outbound);
                ApplyTransport(node, outbound);
                break;
            case EConfigType.Shadowsocks:
                outbound["method"] = Constants.SsSecuritiesInSingbox.Contains(node.ProtoExtra.SsMethod)
                    ? node.ProtoExtra.SsMethod : Constants.None;
                outbound["password"] = node.Password;
                ApplyShadowsocksPlugin(node, outbound);
                ApplyMux(node, outbound);
                break;
            case EConfigType.SOCKS:
                outbound["version"] = "5";
                AddCredentials(outbound, node);
                break;
            case EConfigType.HTTP:
                AddCredentials(outbound, node);
                break;
            case EConfigType.VLESS:
                outbound["uuid"] = node.Password;
                outbound["packet_encoding"] = "xudp";
                if (!string.IsNullOrEmpty(node.ProtoExtra.Flow))
                    outbound["flow"] = node.ProtoExtra.Flow;
                else
                    ApplyMux(node, outbound);
                ApplyTransport(node, outbound);
                break;
            case EConfigType.Trojan:
                outbound["password"] = node.Password;
                ApplyMux(node, outbound);
                ApplyTransport(node, outbound);
                break;
            case EConfigType.Hysteria2:
                ApplyHysteria2(node, outbound);
                break;
            case EConfigType.TUIC:
                outbound["uuid"] = node.Username;
                outbound["password"] = node.Password;
                outbound["congestion_control"] = string.IsNullOrWhiteSpace(node.HeaderType) ? "bbr" : node.HeaderType;
                if (node.ProtoExtra.Uot == true)
                    outbound["udp_over_stream"] = true;
                break;
            case EConfigType.Anytls:
                outbound["password"] = node.Password;
                break;
            case EConfigType.Naive:
                ApplyNaive(node, outbound);
                break;
            case EConfigType.MASQUE:
                outbound["username"] = node.Username;
                outbound["password"] = node.Password;
                outbound["path"] = node.ProtoExtra.MasquePath ?? "/";
                ApplyHeaders(outbound, node.ProtoExtra.MasqueHeaders);
                break;
            case EConfigType.Snell:
                ApplySnell((SnellServer)node, outbound);
                break;
            default:
                throw Error($"{node.ConfigType} is not a sing-box outbound protocol.");
        }

        ApplyTls(node, outbound, root, useRealm);
        if (hysteriaOverrides != null)
            CoreProfileOptions.MergeObject(outbound, hysteriaOverrides);
        ApplyProtocolExtra(node, outbound);
        // TCP 保活：sing-box 的 keep-alive 属于 Dial 字段，直接写在 outbound 顶层（非 dial_options）。
        // 高级 Dial 选项随后可覆盖这里的值。
        var keepAlive = KeepAliveOptions.Resolve(node);
        if (keepAlive.Enabled)
        {
            outbound["disable_tcp_keep_alive"] = false;
            outbound["tcp_keep_alive"] = $"{keepAlive.Idle}s";
            outbound["tcp_keep_alive_interval"] = $"{keepAlive.Interval}s";
        }

        SingboxAdvancedConfig.ApplyOutbound(outbound, options, node.ConfigType);
        if (!useRealm && node.ConfigType == EConfigType.Hysteria2)
        {
            if (hysteriaOverrides?.ContainsKey("server_port") == true && !hysteriaOverrides.ContainsKey("server_ports"))
            {
                outbound.Remove("server_ports");
                outbound.Remove("hop_interval");
                outbound.Remove("hop_interval_max");
            }
            if (outbound["server_ports"] != null)
            {
                outbound["server_ports"] = NormalizeHysteria2Ports(outbound["server_ports"]!);
                if (((JsonArray)outbound["server_ports"]!).Count > 0)
                    outbound.Remove("server_port");
            }
        }
        SingboxAdvancedConfig.ProtectOutbound(outbound, ProxyTag, type);
        return outbound;
    }

    internal static JsonObject BuildEndpoint(Server node, CoreProfileOptions options)
    {
        var (type, endpoint) = node switch
        {
            WireGuardServer wireGuard => ("wireguard", GenerateWireGuardEndpoint(wireGuard)),
            OpenVPNServer openVpn => ("openvpn-client", GenerateOpenVpnEndpoint(openVpn)),
            OpenConnectServer openConnect => ("openconnect", GenerateOpenConnectEndpoint(openConnect)),
            _ => throw Error($"{node.ConfigType} is not a sing-box endpoint protocol.")
        };
        if (node.ConfigType is EConfigType.OpenVPN or EConfigType.OpenConnect)
            MergeEndpointOptions(endpoint, ParseOptionalObject(node.Extra, $"{node.ConfigType} Extra"));
        var endpointOptions = options.Clone();
        if (node.ConfigType == EConfigType.OpenVPN && endpointOptions.Endpoint != null)
        {
            // A node can switch the native remote form inherited from global defaults.
            SelectOpenVpnRemote(endpointOptions.Endpoint, node.SingboxOptions?.Endpoint);
            SelectOpenVpnRemote(endpoint, endpointOptions.Endpoint);
        }
        SingboxAdvancedConfig.ApplyEndpoint(endpoint, endpointOptions, node.ConfigType);
        SingboxAdvancedConfig.ProtectEndpoint(endpoint, GetEndpointTag(node.ConfigType), type);
        return endpoint;
    }

    private static async Task<Server> ResolvedEndpointNodeAsync(Server node, string? nodeDns)
    {
        // 只改写纯主机名地址；IP 字面量和带路径的 URL 形式（如 OpenConnect）保持不变
        if (nodeDns == null || node.Address.IsNullOrEmpty() || Utils.Utils.IsIp(node.Address.Trim('[', ']')) ||
            !string.Equals(CoreConnectionTargets.GetHost(node.Address), node.Address, StringComparison.OrdinalIgnoreCase))
            return node;
        // 端点直接连接 server / peers[].address：交给它解析后的 IP，并保留域名用于 OpenConnect 的 TLS 校验
        var resolved = (Server)node.Clone();
        resolved.Address = await DnsUtils.ResolveNodeAddressAsync(node.Address, nodeDns);
        if (resolved.Sni.IsNullOrEmpty())
            resolved.Sni = TlsServerName(node);
        return resolved;
    }

    private static string GetEndpointTag(EConfigType type) => type == EConfigType.WireGuard ? WireGuardTag : EndpointTag;

    private static JsonObject GenerateWireGuardEndpoint(WireGuardServer node)
    {
        var addresses = SplitList(node.ProtoExtra.WgInterfaceAddress);
        var publicKey = node.ProtoExtra.WgPublicKey.NullIfEmpty() ?? node.PublicKey;
        var peers = new JsonArray();
        if (node.Address.IsNotEmpty() && node.Port is > 0 and <= 65535 && publicKey.IsNotEmpty())
        {
            var peer = new JsonObject
            {
                ["address"] = node.Address,
                ["port"] = node.Port,
                ["public_key"] = publicKey,
                ["allowed_ips"] = new JsonArray("0.0.0.0/0", "::/0")
            };
            if (!string.IsNullOrWhiteSpace(node.ProtoExtra.WgPresharedKey))
                peer["pre_shared_key"] = node.ProtoExtra.WgPresharedKey;
            if (node.ProtoExtra.WgReserved.IsNotEmpty())
                peer["reserved"] = new JsonArray(SplitList(node.ProtoExtra.WgReserved).Select(ParseByte).Select(i => (JsonNode)i).ToArray());
            peers.Add(peer);
        }
        return new JsonObject
        {
            ["mtu"] = node.ProtoExtra.WgMtu is > 0 ? node.ProtoExtra.WgMtu : 1280,
            ["address"] = new JsonArray(addresses.Select(value => (JsonNode)value).ToArray()),
            ["private_key"] = node.Password,
            ["peers"] = peers
        };
    }

    private static JsonObject GenerateOpenVpnEndpoint(OpenVPNServer node)
    {
        var endpoint = new JsonObject
        {
            ["type"] = "openvpn-client",
            ["tag"] = EndpointTag,
            ["system"] = false
        };
        if (node.Address.IsNotEmpty()) endpoint["server"] = node.Address;
        if (node.Port is > 0 and <= 65535) endpoint["server_port"] = node.Port;
        AddCredentials(endpoint, node);
        AddCertificateTrust(endpoint, node);
        return endpoint;
    }

    private static JsonObject GenerateOpenConnectEndpoint(OpenConnectServer node)
    {
        var endpoint = new JsonObject
        {
            ["type"] = "openconnect",
            ["tag"] = EndpointTag,
            ["system"] = false,
            ["server"] = OpenConnectServerAddress(node)
        };
        AddCredentials(endpoint, node);
        var tls = new JsonObject();
        if (node.AllowInsecure == true) tls["insecure"] = true;
        if (node.Sni.IsNotEmpty()) tls["server_name"] = node.Sni;
        if (node.Cert.IsNotEmpty()) tls["certificate_authority"] = new JsonArray(node.Cert);
        if (node.CertSha.IsNotEmpty()) tls["peer_fingerprint"] = new JsonArray(node.CertSha);
        if (tls.Count > 0) endpoint["tls"] = tls;
        return endpoint;
    }

    private static string OpenConnectServerAddress(OpenConnectServer node)
    {
        if (node.Address?.Contains("://", StringComparison.Ordinal) == true && Uri.TryCreate(node.Address, UriKind.Absolute, out var uri))
        {
            if (!uri.IsDefaultPort || node.Port is < 1 or > 65535)
                return uri.ToString();
            return new UriBuilder(uri) { Port = node.Port }.Uri.ToString();
        }
        var host = Utils.Utils.IsIpv6(node.Address) ? $"[{node.Address.Trim('[', ']')}]" : node.Address;
        return $"https://{host}:{(node.Port is > 0 and <= 65535 ? node.Port : 443)}";
    }

    private static void AddCertificateTrust(JsonObject endpoint, Server node)
    {
        if (node.Cert.IsNotEmpty())
        {
            endpoint["tls"] = new JsonObject
            {
                ["certificate"] = new JsonArray(node.Cert)
            };
        }
        else if (node.CertSha.IsNotEmpty())
        {
            endpoint["tls"] = new JsonObject
            {
                ["peer_fingerprint"] = new JsonArray(node.CertSha)
            };
        }
    }

    private static void ApplySnell(SnellServer node, JsonObject outbound)
    {
        if (node.Version is not (4 or 6))
            throw Error("Snell version must be 4 or 6.");
        outbound["version"] = node.Version;
        outbound["psk"] = node.Password;
        if (node.UserKey.IsNotEmpty()) outbound["userkey"] = node.UserKey;
        if (node.Reuse) outbound["reuse"] = true;
        if (node.Network.IsNotEmpty()) outbound["network"] = new JsonArray(SplitList(node.Network).Select(value => (JsonNode)value).ToArray());
        if (node.Version == 4)
        {
            if (node.ObfsMode.IsNotEmpty()) outbound["obfs_mode"] = node.ObfsMode;
            if (node.ObfsHost.IsNotEmpty()) outbound["obfs_host"] = node.ObfsHost;
        }
        else if (node.Mode.IsNotEmpty())
            outbound["mode"] = node.Mode;
    }

    private static void ApplyNaive(Server node, JsonObject outbound)
    {
        outbound["username"] = node.Username;
        outbound["password"] = node.Password;
        if (node.ProtoExtra.NaiveQuic == true)
        {
            outbound["quic"] = true;
            if (node.ProtoExtra.CongestionControl.IsNotEmpty())
                outbound["quic_congestion_control"] = node.ProtoExtra.CongestionControl;
        }
        if (node.ProtoExtra.InsecureConcurrency is > 0)
            outbound["insecure_concurrency"] = node.ProtoExtra.InsecureConcurrency;
        if (node.ProtoExtra.Uot == true)
            outbound["udp_over_tcp"] = true;
        ApplyHeaders(outbound, node.ProtoExtra.HttpHeaders);
    }

    private static void ApplyHysteria2(Server node, JsonObject outbound)
    {
        outbound["password"] = node.Password;
        if (!string.IsNullOrWhiteSpace(node.ProtoExtra.SalamanderPass))
        {
            outbound["obfs"] = new JsonObject { ["type"] = "salamander", ["password"] = node.ProtoExtra.SalamanderPass };
        }
        else if (node.ProtoExtra.GeckoMinPacketSize.IsNotEmpty() || node.ProtoExtra.GeckoMaxPacketSize.IsNotEmpty())
        {
            if (!int.TryParse(node.ProtoExtra.GeckoMinPacketSize, out var min) || !int.TryParse(node.ProtoExtra.GeckoMaxPacketSize, out var max) || min < 1 || max < min || max > 2048)
                throw Error("Hysteria2 Gecko packet sizes must be an ordered range from 1 to 2048.");
            outbound["obfs"] = new JsonObject { ["type"] = "gecko", ["min_packet_size"] = min, ["max_packet_size"] = max };
        }
        outbound["up_mbps"] = node.ProtoExtra.UpMbps ?? Global.Settings.HysteriaItem.UpMbps;
        outbound["down_mbps"] = node.ProtoExtra.DownMbps ?? Global.Settings.HysteriaItem.DownMbps;
        var ports = node.ProtoExtra.Ports;
        if (ports.IsNotEmpty() && outbound.ContainsKey("server"))
        {
            outbound["server_ports"] = NormalizeHysteria2Ports(JsonValue.Create(ports)!);
            var defaultHop = Math.Max(5, Global.Settings.HysteriaItem.HopInterval);
            outbound["hop_interval"] = $"{defaultHop}s";
            var interval = node.ProtoExtra.HopInterval?.Split('-', 2, StringSplitOptions.TrimEntries);
            if (interval is { Length: > 0 } && int.TryParse(interval[0], out var hop))
            {
                outbound["hop_interval"] = $"{Math.Max(5, hop)}s";
                if (interval.Length == 2)
                {
                    if (!int.TryParse(interval[1], out var maxHop) || maxHop < Math.Max(5, hop))
                        throw Error("Hysteria2 hop interval must be an ordered range of at least five seconds.");
                    outbound["hop_interval_max"] = $"{maxHop}s";
                }
            }
            else if (node.ProtoExtra.HopInterval.IsNotEmpty())
                outbound["hop_interval"] = node.ProtoExtra.HopInterval;
        }
    }

    internal static JsonArray NormalizeHysteria2Ports(JsonNode value)
    {
        var values = value is JsonArray array ? array.ToArray() : new[] { value };
        var result = new JsonArray();
        foreach (var item in values)
        {
            if (item is not JsonValue scalar || !scalar.TryGetValue<string>(out var text))
                throw Error("Hysteria2 server_ports must contain port or port-range strings.");
            foreach (var entry in text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var match = Regex.Match(entry, @"^(\d+)(?:\s*[:-]\s*(\d+))?$");
                if (!match.Success || !int.TryParse(match.Groups[1].Value, out var first) || first is < 1 or > 65535)
                    throw Error("Hysteria2 ports must be between 1 and 65535.");
                var last = first;
                if (match.Groups[2].Success && (!int.TryParse(match.Groups[2].Value, out last) || last < first || last > 65535))
                    throw Error("Hysteria2 port ranges must be ordered and between 1 and 65535.");
                result.Add($"{first}:{last}");
            }
        }
        return result;
    }

    internal static int? GetHysteria2Port(Server node, JsonObject overrides)
    {
        var ports = overrides["server_ports"];
        if (ports == null && !overrides.ContainsKey("server_ports") && !overrides.ContainsKey("server_port") && node.ProtoExtra.Ports.IsNotEmpty())
            ports = JsonValue.Create(node.ProtoExtra.Ports);
        if (ports != null && NormalizeHysteria2Ports(ports).FirstOrDefault() is JsonValue first)
            return int.Parse(first.GetValue<string>().Split(':')[0], CultureInfo.InvariantCulture);
        if (overrides["server_port"] is JsonValue port && port.TryGetValue<int>(out var number))
            return number is > 0 and <= 65535 ? number : null;
        return node.Port is > 0 and <= 65535 ? node.Port : null;
    }

    internal static JsonObject GetHysteria2Overrides(Server node, CoreProfileOptions options)
    {
        var overrides = new JsonObject();
        if (node.ProtoExtra?.Hy2RealmUrl.IsNotEmpty() == true)
            overrides["realm"] = new JsonObject { ["server_url"] = node.ProtoExtra.Hy2RealmUrl };
        CoreProfileOptions.MergeObject(overrides, ParseOptionalObject(node.Extra, "Hysteria2 Extra"));
        CoreProfileOptions.MergeObject(overrides, options.Outbound);
        foreach (var group in new[] { options.Dial, options.Quic })
            if (group != null && new[] { "realm", "server", "server_port", "server_ports" }.Any(group.ContainsKey))
                throw Error("Hysteria2 server and realm fields belong in the Outbound group.");
        return overrides;
    }

    internal static JsonObject? GetHysteria2Realm(JsonObject? overrides)
    {
        if (overrides?["realm"] == null)
            return null;
        if (overrides["realm"] is not JsonObject realm ||
            !Uri.TryCreate(Text(realm, "server_url"), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "http") || string.IsNullOrEmpty(uri.Host))
            throw Error("Hysteria2 Outbound.realm.server_url must be an HTTP(S) URL with a host.");
        if (new[] { "server", "server_port", "server_ports" }.Any(field => overrides[field] != null))
            throw Error("Hysteria2 Outbound.realm cannot be combined with server, server_port or server_ports.");
        if (string.IsNullOrWhiteSpace(Text(realm, "realm_id")))
            throw Error("Hysteria2 Outbound.realm.realm_id is required.");
        var stun = realm["stun_servers"];
        var stunServers = stun is JsonArray array ? array.ToArray() : new[] { stun };
        if (stunServers.Length == 0 || stunServers.Any(value => value is not JsonValue scalar ||
                !scalar.TryGetValue<string>(out var address) || CoreConnectionTargets.GetHost(address) == null))
            throw Error("Hysteria2 Outbound.realm.stun_servers requires at least one STUN host.");
        return realm;
    }

    private static void ApplyTls(Server node, JsonObject outbound, JsonObject root, bool useRealm)
    {
        if (node.ConfigType is EConfigType.SOCKS or EConfigType.HTTP or EConfigType.Shadowsocks or EConfigType.WireGuard or EConfigType.Snell)
            return;
        if (node.ConfigType == EConfigType.Naive)
        {
            if (node.AllowInsecure == true || node.GetAlpn() is { Count: > 0 } || node.Fingerprint.IsNotEmpty() ||
                node.StreamSecurity == Constants.StreamSecurityReality || node.CertSha.IsNotEmpty())
                throw Error("Naive does not support skipping verification, ALPN overrides, fingerprints, REALITY or certificate pins. Use a trusted certificate instead.");
            var naiveTls = new JsonObject { ["enabled"] = true, ["server_name"] = TlsServerName(node) };
            if (node.Cert.IsNotEmpty())
            {
                var certificates = CertPemManager.ParsePemChain(node.Cert);
                if (certificates.Count == 0)
                    throw Error("Naive TLS.certificate requires a PEM certificate.");
                naiveTls["certificate"] = new JsonArray(certificates.Select(value => (JsonNode)value).ToArray());
            }
            var naiveEch = ParseEch(node.EchConfigList);
            if (naiveEch != null) naiveTls["ech"] = naiveEch.Config;
            if (naiveEch?.Resolver != null) AddEchResolver(root, naiveEch.Resolver);
            outbound["tls"] = naiveTls;
            return;
        }
        if (node.StreamSecurity is not (Constants.StreamSecurityReality or Constants.StreamSecurity) && node.ConfigType is not (EConfigType.TUIC or EConfigType.Anytls or EConfigType.Hysteria2))
            return;
        if (node.CertSha.IsNotEmpty() && node.Cert.IsNullOrEmpty())
            throw Error("The legacy Xray certificate fingerprint is not a sing-box public-key pin. Clear the legacy pin and configure TLS.certificate_public_key_sha256 or a trusted certificate.");
        var tls = new JsonObject { ["enabled"] = true };
        var serverName = TlsServerName(node, !useRealm);
        if (serverName.IsNotEmpty()) tls["server_name"] = serverName;
        if (node.AllowInsecure ?? Global.Settings.V2RayConfig.CoreBasicItem.DefAllowInsecure) tls["insecure"] = true;
        if (Global.Settings.V2RayConfig.CoreBasicItem.EnableFragment) tls["record_fragment"] = true;
        if (node.GetAlpn() is { } alpn) tls["alpn"] = new JsonArray(alpn.Select(value => (JsonNode)value).ToArray());
        if (node.Fingerprint.IsNotEmpty()) tls["utls"] = new JsonObject { ["enabled"] = true, ["fingerprint"] = node.Fingerprint };
        if (node.StreamSecurity == Constants.StreamSecurityReality)
        {
            tls["reality"] = new JsonObject { ["enabled"] = true, ["public_key"] = node.PublicKey, ["short_id"] = node.ShortId };
            tls["insecure"] = false;
        }
        else if (node.Cert.IsNotEmpty())
        {
            var certs = CertPemManager.ParsePemChain(node.Cert);
            if (certs.Count > 0)
            {
                tls["certificate"] = new JsonArray(certs.Select(value => (JsonNode)value).ToArray());
                tls["insecure"] = false;
            }
        }
        var ech = ParseEch(node.EchConfigList);
        if (ech != null) tls["ech"] = ech.Config;
        if (ech?.Resolver != null) AddEchResolver(root, ech.Resolver);
        outbound["tls"] = tls;
    }

    private static EchSettings? ParseEch(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!value.Contains("://", StringComparison.Ordinal))
            return new EchSettings(new JsonObject
            {
                ["enabled"] = true,
                ["config"] = new JsonArray($"-----BEGIN ECH CONFIGS-----\n{value}\n-----END ECH CONFIGS-----")
            }, null);
        var separator = value.IndexOf('+');
        var queryName = separator > 0 ? value[..separator] : string.Empty;
        var resolverAddress = separator > 0 ? value[(separator + 1)..] : value;
        var ech = new JsonObject { ["enabled"] = true };
        if (queryName.IsNotEmpty()) ech["query_server_name"] = queryName;
        var resolver = ParseDnsAddress(resolverAddress);
        if (resolver != null) resolver["tag"] = "EchResolver";
        return new EchSettings(ech, resolver);
    }

    private static void AddEchResolver(JsonObject root, JsonObject resolver)
    {
        var dns = root["dns"] as JsonObject ?? new JsonObject();
        root["dns"] = dns;
        var servers = dns["servers"] as JsonArray ?? new JsonArray();
        dns["servers"] = servers;
        if (!servers.OfType<JsonObject>().Any(server => Text(server, "tag") == "EchResolver"))
        {
            if (!string.IsNullOrWhiteSpace(Text(resolver, "server")) && !Utils.Utils.IsIp(Text(resolver, "server")) &&
                !dnsServersContainBootstrap(servers))
            {
                resolver["domain_resolver"] = "EchBootstrap";
                servers.Add(new JsonObject { ["type"] = "local", ["tag"] = "EchBootstrap" });
            }
            servers.Add((JsonObject)resolver.DeepClone());
        }
        if (dns["final"] == null || Text(dns, "final") == "ImportedServer")
            dns["final"] = "EchResolver";
    }

    private static bool dnsServersContainBootstrap(JsonArray servers) =>
        servers.OfType<JsonObject>().Any(server => Text(server, "tag") == "EchBootstrap");

    private sealed record EchSettings(JsonObject Config, JsonObject? Resolver);

    private static void ApplyTransport(Server node, JsonObject outbound)
    {
        var transport = new JsonObject();
        switch (CoreCapabilities.NormalizeTransport(node.Network, ECoreType.Singbox))
        {
            case nameof(ETransport.h2):
            case nameof(ETransport.tcp) when node.HeaderType == Constants.TcpHeaderHttp:
                transport["type"] = "http";
                if (node.RequestHost.IsNotEmpty()) transport["host"] = new JsonArray(SplitList(node.RequestHost).Select(value => (JsonNode)value).ToArray());
                if (node.Path.IsNotEmpty()) transport["path"] = node.Path;
                break;
            case nameof(ETransport.ws):
                transport["type"] = "ws";
                var path = node.Path;
                var ed = Regex.Match(path ?? string.Empty, @"[?&]ed=(\d+)");
                if (ed.Success && int.TryParse(ed.Groups[1].Value, out var earlyData))
                {
                    transport["max_early_data"] = earlyData;
                    transport["early_data_header_name"] = "Sec-WebSocket-Protocol";
                    path = Regex.Replace(path, @"[?&]ed=\d+", string.Empty).TrimEnd('?');
                }
                var eh = Regex.Match(path ?? string.Empty, @"[?&]eh=([^&]+)");
                if (eh.Success)
                {
                    transport["early_data_header_name"] = Uri.UnescapeDataString(eh.Groups[1].Value);
                    path = Regex.Replace(path, @"[?&]eh=[^&]+", string.Empty).TrimEnd('?');
                }
                if (path.IsNotEmpty()) transport["path"] = path;
                if (node.RequestHost.IsNotEmpty()) transport["headers"] = new JsonObject { ["Host"] = node.RequestHost };
                break;
            case nameof(ETransport.httpupgrade):
                transport["type"] = "httpupgrade";
                if (node.Path.IsNotEmpty()) transport["path"] = node.Path;
                if (node.RequestHost.IsNotEmpty()) transport["host"] = node.RequestHost;
                break;
            case nameof(ETransport.quic):
                transport["type"] = "quic";
                break;
            case nameof(ETransport.grpc):
                transport["type"] = "grpc";
                if (node.Path.IsNotEmpty()) transport["service_name"] = node.Path;
                break;
        }
        if (transport.Count > 0) outbound["transport"] = transport;
    }

    private static void ApplyMux(Server node, JsonObject outbound)
    {
        var enabled = node.MuxEnabled ?? Global.Settings.V2RayConfig.CoreBasicItem.MuxEnabled;
        if (!enabled || Global.Settings.SingboxConfig.Mux4SboxItem.Protocol.IsNullOrEmpty())
            return;
        outbound["multiplex"] = new JsonObject
        {
            ["enabled"] = true,
            ["protocol"] = Global.Settings.SingboxConfig.Mux4SboxItem.Protocol,
            ["max_connections"] = Global.Settings.SingboxConfig.Mux4SboxItem.MaxConnections,
            ["padding"] = Global.Settings.SingboxConfig.Mux4SboxItem.Padding
        };
    }

    private static void ApplyShadowsocksPlugin(Server node, JsonObject outbound)
    {
        if (node.Network == nameof(ETransport.tcp) && node.HeaderType == Constants.TcpHeaderHttp)
        {
            outbound["plugin"] = "obfs-local";
            outbound["plugin_opts"] = $"obfs=http;obfs-host={node.RequestHost};";
        }
    }

    private static void ApplyProtocolExtra(Server node, JsonObject outbound)
    {
        if (node.ConfigType is EConfigType.Naive or EConfigType.Hysteria2 or EConfigType.Snell)
            return;
        var extra = ParseOptionalObject(node.Extra, $"{node.ConfigType} Extra");
        if (extra is { Count: > 0 }) CoreProfileOptions.MergeObject(outbound, extra);
    }

    private static void MergeEndpointOptions(JsonObject target, JsonObject? source)
    {
        SelectOpenVpnRemote(target, source);
        CoreProfileOptions.MergeObject(target, source);
    }

    private static void SelectOpenVpnRemote(JsonObject target, JsonObject? source)
    {
        if (source == null)
            return;
        if (source["servers"] is JsonArray { Count: > 0 } && string.IsNullOrWhiteSpace(Text(source, "server")))
        {
            target.Remove("server");
            target.Remove("server_port");
        }
        else if (Text(source, "server").IsNotEmpty() && source["servers"] == null)
            target.Remove("servers");
    }

    private static JsonObject? ParseOptionalObject(string? text, string field)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return CoreProfileOptions.ParseObject(text, field);
    }

    private static void AddCredentials(JsonObject target, Server node)
    {
        if (node.Username.IsNotEmpty()) target["username"] = node.Username;
        if (node.Password.IsNotEmpty()) target["password"] = node.Password;
    }

    private static void ApplyHeaders(JsonObject target, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var headers = new JsonObject();
        foreach (var line in text.GetLines())
        {
            var index = line.IndexOf(':');
            if (index <= 0) throw Error("HTTP headers must use one Name: Value entry per line.");
            headers[line[..index].Trim()] = line[(index + 1)..].Trim();
        }
        target["extra_headers"] = headers;
    }

    private static string TlsServerName(Server node, bool useAddress = true)
    {
        if (node.Sni.IsNotEmpty()) return node.Sni;
        if (node.RequestHost.IsNotEmpty()) return SplitList(node.RequestHost).FirstOrDefault() ?? string.Empty;
        return useAddress ? node.Address : string.Empty;
    }

    private static string ProtocolType(EConfigType type) => type switch
    {
        EConfigType.VMess => "vmess",
        EConfigType.Shadowsocks => "shadowsocks",
        EConfigType.SOCKS => "socks",
        EConfigType.HTTP => "http",
        EConfigType.VLESS => "vless",
        EConfigType.Trojan => "trojan",
        EConfigType.Hysteria2 => "hysteria2",
        EConfigType.TUIC => "tuic",
        EConfigType.Anytls => "anytls",
        EConfigType.Naive => "naive",
        EConfigType.MASQUE => "masque",
        EConfigType.Snell => "snell",
        _ => throw Error($"No sing-box outbound mapping exists for {type}.")
    };

    private static JsonObject? ParseDnsAddress(string? address)
    {
        var first = address?.Split(address.Contains(',') ? ',' : ';').FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(first)) return null;
        if (first is "local" or "localhost") return new JsonObject { ["type"] = "local" };
        var (domain, scheme, port, path) = Utils.Utils.ParseUrl(first);
        var type = scheme.IsNullOrEmpty() ? "udp" : scheme.Replace("+local", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();
        var dns = new JsonObject { ["type"] = type, ["server"] = domain };
        if (port != 0) dns["server_port"] = port;
        if (type is "https" or "h3" && path.IsNotEmpty() && path != "/") dns["path"] = path;
        return dns;
    }

    private static List<string> SplitList(string? text) => string.IsNullOrWhiteSpace(text)
        ? []
        : text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static int ParseByte(string text) => byte.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
        ? value
        : throw Error("WireGuard reserved must contain three bytes.");

    private static string Text(JsonObject obj, string key) => obj[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : string.Empty;

    private static MessageException Error(string message) => new("Sing-box: " + message);
}
