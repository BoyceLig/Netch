using System.Text.Json.Nodes;
using Netch.Enums;
using Netch.Interfaces;
using Netch.Models;
using Netch.Servers;

namespace Netch.Utils;

public static class CoreCapabilities
{
    public const string XrayVersion = "26.11.9";
    public const string SingboxVersion = "1.14.7";
    public const string MihomoVersion = "1.19.34";

    public static bool Supports(EConfigType protocol, ECoreType core)
    {
        return core switch
        {
            ECoreType.Xray => protocol is EConfigType.VMess or EConfigType.VLESS or EConfigType.Shadowsocks
                or EConfigType.SOCKS or EConfigType.HTTP or EConfigType.Trojan or EConfigType.Hysteria2
                or EConfigType.WireGuard or EConfigType.MASQUE,
            ECoreType.Singbox => protocol is EConfigType.VMess or EConfigType.VLESS or EConfigType.Shadowsocks
                or EConfigType.SOCKS or EConfigType.HTTP or EConfigType.Trojan or EConfigType.Hysteria2
                or EConfigType.WireGuard or EConfigType.Anytls or EConfigType.TUIC or EConfigType.Naive
                or EConfigType.Snell or EConfigType.OpenVPN or EConfigType.OpenConnect,
            ECoreType.Mihomo => protocol is EConfigType.VMess or EConfigType.Shadowsocks or EConfigType.SOCKS
                or EConfigType.VLESS or EConfigType.Trojan or EConfigType.Hysteria2 or EConfigType.WireGuard
                or EConfigType.HTTP or EConfigType.Anytls or EConfigType.TUIC
                or EConfigType.Snell or EConfigType.ShadowsocksR or EConfigType.Mihomo,
            _ => false
        };
    }

    public static ECoreType Resolve(Server server)
    {
        var core = server.Core;
        if (core == ECoreType.Auto)
        {
            core = Global.Settings.DefaultCore;
            if (!Supports(server.ConfigType, core))
                core = server.ConfigType switch
                {
                    EConfigType.ShadowsocksR or EConfigType.Mihomo => ECoreType.Mihomo,
                    EConfigType.TUIC or EConfigType.Anytls or EConfigType.Naive or EConfigType.Snell
                        or EConfigType.OpenVPN or EConfigType.OpenConnect => ECoreType.Singbox,
                    _ => ECoreType.Xray
                };
        }
        if (!Supports(server.ConfigType, core))
            throw new MessageException($"{server.ConfigType}: the selected core does not support this protocol.");
        return core;
    }

    public static IEnumerable<ECoreType> AvailableCores(EConfigType protocol)
    {
        return Enum.GetValues<ECoreType>().Where(core => core == ECoreType.Auto || Supports(protocol, core));
    }

    public static IServerController CreateController(Server server)
    {
        return Resolve(server) switch
        {
            ECoreType.Xray => new V2rayController(),
            ECoreType.Singbox => new SingboxController(),
            ECoreType.Mihomo => new MihomoController(),
            _ => throw new MessageException("The selected core is not supported.")
        };
    }

    public static bool IsEndpoint(Server server)
    {
        return IsEndpoint(server, Resolve(server));
    }

    public static bool IsEndpoint(Server server, ECoreType core)
    {
        return core == ECoreType.Singbox &&
               (server.ConfigType is EConfigType.OpenVPN or EConfigType.OpenConnect or EConfigType.WireGuard);
    }

    public static bool AllowsEmptyEndpoint(Server server, ECoreType core, CoreProfileOptions? options = null)
    {
        if (core == ECoreType.Mihomo && server is MihomoServer mihomo)
        {
            var type = MihomoProxySupport.GetString(mihomo.Proxy, "type");
            if (MihomoProxySupport.HasOptionalEndpoint(type) ||
                type == "mieru" && !string.IsNullOrWhiteSpace(MihomoProxySupport.GetString(mihomo.Proxy, "port-range")))
                return true;
        }
        if (core == ECoreType.Mihomo && server.ConfigType == EConfigType.Hysteria2 &&
            !string.IsNullOrWhiteSpace(server.ProtoExtra?.Ports))
            return true;
        if (IsEndpoint(server, core))
            return true;
        options ??= EffectiveOptions(server, core);
        if (core != ECoreType.Singbox || server.ConfigType != EConfigType.Hysteria2)
            return false;
        var overrides = SingboxConfigUtils.GetHysteria2Overrides(server, options);
        if (SingboxConfigUtils.GetHysteria2Realm(overrides) != null)
            return true;
        var host = overrides.ContainsKey("server") ? StringOption(overrides, "server", "Outbound") : server.Address;
        return !string.IsNullOrWhiteSpace(host) && SingboxConfigUtils.GetHysteria2Port(server, overrides) != null;
    }

    /// <summary>Normalize the core's documented transport aliases without changing the stored node.</summary>
    public static string NormalizeTransport(string? network, ECoreType core)
    {
        var value = (network ?? string.Empty).Trim().ToLowerInvariant();
        return value switch
        {
            "" or "tcp" or "raw" => "tcp",
            "ws" or "websocket" => "ws",
            "kcp" or "mkcp" => "kcp",
            "xhttp" or "splithttp" => "xhttp",
            "http" when core == ECoreType.Singbox => "h2",
            _ => value
        };
    }

    public static IReadOnlyList<string> AvailableTransports(EConfigType protocol, ECoreType core)
    {
        if (core == ECoreType.Auto)
            core = ECoreType.Xray;
        if (protocol is not (EConfigType.VMess or EConfigType.VLESS or EConfigType.Trojan) || !Supports(protocol, core))
            return Array.Empty<string>();
        if (core == ECoreType.Mihomo)
            return protocol == EConfigType.Trojan
                ? new[] { "tcp", "ws", "grpc", "httpupgrade" }
                : new[] { "tcp", "ws", "http", "h2", "grpc", "httpupgrade" };
        if (core == ECoreType.Singbox)
            return new[] { "tcp", "ws", "httpupgrade", "h2", "quic", "grpc" };
        return protocol == EConfigType.VLESS ? Constants.XrayNetworks : Constants.XrayNetworks.Where(value => value != "xdrive").ToArray();
    }

    public static void ValidateTransport(Server server, ECoreType core)
    {
        if (server.ConfigType is not (EConfigType.VMess or EConfigType.VLESS or EConfigType.Trojan))
            return;
        var network = NormalizeTransport(server.Network, core);
        if (core == ECoreType.Xray && network is "h2" or "h3" or "http")
            throw new MessageException("Xray: HTTP/H2/H3 transport was removed. Select XHTTP with mode stream-one and TLS ALPN h2 or h3.");
        if (core == ECoreType.Xray && network == "quic")
            throw new MessageException("Xray: QUIC transport was removed. Select XHTTP with mode stream-one and TLS ALPN h3; use the Quic group for connection parameters.");
        if (network == "xdrive" && (core != ECoreType.Xray || server.ConfigType != EConfigType.VLESS))
            throw new MessageException("Transport: XDRIVE requires a VLESS outbound using Xray.");
        if (!AvailableTransports(server.ConfigType, core).Contains(network))
            throw new MessageException("Transport: the selected network is not supported by this core and protocol. Select a compatible transport in the node editor.");
    }

    public static CoreProfileOptions EffectiveOptions(Server server, ECoreType core)
    {
        return core switch
        {
            ECoreType.Xray => CoreProfileOptions.Merge(Global.Settings.V2RayConfig.Advanced, server.XrayOptions),
            ECoreType.Singbox => CoreProfileOptions.Merge(Global.Settings.SingboxConfig.Advanced, server.SingboxOptions),
            ECoreType.Mihomo => new CoreProfileOptions(),
            _ => throw new MessageException("The selected core is not supported.")
        };
    }

    public static void Validate(Server server, ECoreType core)
    {
        if (!Supports(server.ConfigType, core))
            throw new MessageException($"{server.ConfigType}: the selected core does not support this protocol.");

        if (core == ECoreType.Mihomo)
        {
            if (server is ShadowsocksRServer ssr)
            {
                ShadowsocksRUtil.Validate(ssr);
                return;
            }
            var proxy = MihomoConfigUtils.BuildProxy(server);
            MihomoProxySupport.Validate(proxy);
            return;
        }

        var options = EffectiveOptions(server, core);
        ValidateOptions(options, core);
        ValidateTransport(server, core);
        if (!AllowsEmptyEndpoint(server, core, options) &&
            (string.IsNullOrWhiteSpace(server.Address) || server.Port is < 1 or > 65535))
            throw new MessageException("Server: a valid address and port are required.");
    }

    public static void ValidateOptions(CoreProfileOptions options, ECoreType core)
    {
        if (core == ECoreType.Mihomo)
        {
            if (new[] { options.Tls, options.Dial, options.Transport, options.Multiplex, options.Dns,
                    options.Quic, options.FinalMask, options.Outbound, options.Endpoint, options.Root }
                .Any(group => group is { Count: > 0 }) || options.AdditionalOptions is { Count: > 0 })
                throw new MessageException("Mihomo: configure per-proxy fields in the node editor or native single-proxy JSON.");
            return;
        }
        if (core is not ECoreType.Xray and not ECoreType.Singbox)
            throw new MessageException("Core：高级设置需要指定 Xray 或 sing-box。");

        var managedSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "inbound", "inbounds", "outbound", "outbounds", "endpoint", "endpoints", "inboundDetour", "outboundDetour", "api"
        };
        if (options.Root != null)
            foreach (var field in options.Root.Select(pair => pair.Key))
                if (managedSections.Contains(field))
                    throw new MessageException($"Root.{field}：此配置由 Netch 管理，请使用对应的高级分组。");
        if (core == ECoreType.Singbox && options.Root?["services"] is JsonArray services)
            foreach (var service in services.OfType<JsonObject>())
                if (string.Equals(StringOption(service, "type", "Root.services"), "api", StringComparison.OrdinalIgnoreCase))
                    throw new MessageException("Root.services：认证管理服务由 Netch 管理，不能添加额外的 API 服务。");

        if (options.AdditionalOptions is { Count: > 0 })
            throw new MessageException("Advanced settings contain an unrecognized option group. Use the group editor to review imported fields.");

        if (core == ECoreType.Xray && options.Endpoint is { Count: > 0 })
            throw new MessageException("Endpoint：此分类需要 sing-box，Xray 请使用出站协议分类。");
        if (core == ECoreType.Singbox && options.FinalMask is { Count: > 0 })
            throw new MessageException("FinalMask：此分类仅适用于 Xray。");
        if (core == ECoreType.Xray && options.Tls?.ContainsKey("engine") == true)
            throw new MessageException("TLS.engine：TLS 引擎选择仅适用于 sing-box。");
        if (core == ECoreType.Xray && options.Tls?.ContainsKey("allowInsecure") == true)
            throw new MessageException("TLS.allowInsecure is no longer supported by Xray. Configure certificate verification or a trusted certificate pin.");

        var engine = StringOption(options.Tls, "engine", "TLS");
        if (core == ECoreType.Singbox && engine is not null and not "" and not "go" and not "windows")
            throw new MessageException("TLS.engine：仅支持 go 或 windows。");
        if (core == ECoreType.Singbox && engine == "windows")
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
                throw new MessageException("TLS.engine：Windows TLS 需要 Windows build 17763 或更新系统。");
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) &&
                StringOption(options.Tls, "min_version", "TLS") == "1.3")
                throw new MessageException("TLS.min_version：Windows TLS 1.3 需要 Windows 11 或 Windows Server 2022 及更新系统。");
            foreach (var field in new[] { "disable_sni", "cipher_suites", "curve_preferences", "client_certificate", "client_certificate_path",
                         "client_key", "client_key_path", "fragment", "record_fragment", "ech", "utls", "reality" })
                if (IsEnabled(options.Tls?[field]))
                    throw new MessageException($"TLS.{field}：此选项不适用于 Windows TLS 引擎。");
        }
    }

    private static string? StringOption(JsonObject? options, string field, string group)
    {
        var value = options?[field];
        if (value == null)
            return null;
        if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text))
            return text;
        throw new MessageException($"{group}.{field}：应为字符串。");
    }

    private static bool IsEnabled(JsonNode? value)
    {
        return value != null && value.ToJsonString() is not "false" and not "\"\"" and not "[]" and not "{}";
    }
}
