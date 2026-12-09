using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Netch.Models;

namespace Netch.Servers;

public static class MihomoProxySupport
{
    public static IReadOnlyList<string> SupportedTypes { get; } = Array.AsReadOnly(new[]
    {
        "ss", "ssr", "socks5", "http", "vmess", "vless", "snell", "trojan",
        "hysteria", "hysteria2", "wireguard", "tuic", "shadowquic", "gost-relay",
        "ssh", "mieru", "anytls", "sudoku", "masque", "trusttunnel", "openvpn",
        "tailscale", "zerotier", "easytier"
    });

    private static readonly HashSet<string> Types = new(SupportedTypes, StringComparer.Ordinal);
    private static readonly string[] RootOnlyKeys =
    [
        "proxies", "proxy-groups", "proxy-providers", "rules", "rule-providers",
        "tun", "external-controller", "external-controller-tls", "mixed-port", "socks-port"
    ];

    public static bool IsSupported(string? type) => type != null && Types.Contains(type);

    public static bool HasOptionalEndpoint(string? type) => type is "wireguard" or "tailscale" or "zerotier" or "easytier";

    public static string? GetString(JsonObject proxy, string key) =>
        proxy[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public static int? GetPort(JsonObject proxy)
    {
        if (proxy["port"] is not JsonValue value)
            return null;
        if (value.TryGetValue<int>(out var port))
            return port;
        if (value.GetValueKind() == JsonValueKind.Number &&
            int.TryParse(value.ToJsonString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out port))
            return port;
        if (value.TryGetValue<string>(out var text) &&
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port))
            return port;
        return null;
    }

    public static void Validate(JsonObject proxy)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        var type = GetString(proxy, "type");
        if (!IsSupported(type))
            throw new MessageException("Mihomo：请选择受支持的代理 type。");
        if (RootOnlyKeys.Any(proxy.ContainsKey))
            throw new MessageException("Mihomo：这里只能保存一个 proxy 对象，请移除整份配置中的规则、分组和监听设置。");
        foreach (var key in new[] { "dialer-proxy", "underlying-proxy" })
            if (proxy.TryGetPropertyValue(key, out var dependency) && dependency != null &&
                (dependency is not JsonValue value || !value.TryGetValue<string>(out var name) ||
                 !string.IsNullOrWhiteSpace(name) && name != "DIRECT"))
                throw new MessageException("Mihomo：独立节点不能依赖其他代理节点。");

        var count = 0;
        ValidateDepth(proxy, 0, ref count);
        if (proxy.ContainsKey("server") && string.IsNullOrWhiteSpace(GetString(proxy, "server")))
            throw new MessageException("Mihomo：server 必须为非空字符串。");
        if (proxy.ContainsKey("port") && GetPort(proxy) is not (>= 1 and <= 65535))
            throw new MessageException("Mihomo：port 应为 1–65535。");

        if (type is "tailscale" or "zerotier" or "easytier")
            return;
        if (type == "wireguard" && proxy["peers"] is JsonArray { Count: > 0 } peers)
        {
            foreach (var node in peers)
            {
                if (node is not JsonObject peer || string.IsNullOrWhiteSpace(GetString(peer, "server")) ||
                    GetPort(peer) is not (>= 1 and <= 65535))
                    throw new MessageException("Mihomo：WireGuard peers 需要有效的 server 和 port。");
            }
            return;
        }
        if (string.IsNullOrWhiteSpace(GetString(proxy, "server")))
            throw new MessageException("Mihomo：节点缺少 server。");
        if (GetPort(proxy) is >= 1 and <= 65535 || type == "openvpn" && !proxy.ContainsKey("port"))
            return;
        if (type == "mieru" && !string.IsNullOrWhiteSpace(GetString(proxy, "port-range")))
            return;
        throw new MessageException("Mihomo：节点缺少有效的 port。");
    }

    private static void ValidateDepth(JsonNode? node, int depth, ref int count)
    {
        if (++count > 20000 || depth > 32)
            throw new MessageException("Mihomo：节点配置过大或嵌套过深。");
        if (node is JsonObject obj)
        {
            foreach (var pair in obj)
                ValidateDepth(pair.Value, depth + 1, ref count);
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array)
                ValidateDepth(child, depth + 1, ref count);
        }
    }
}
