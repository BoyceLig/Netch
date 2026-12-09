using System.Net;
using System.Text.Json.Nodes;

namespace Netch.Utils;

/// <summary>
///     从 Clash 订阅的根 dns 配置中取出解析节点服务器地址所用的 DNS。
///     按原顺序保留 Netch 能直接查询的解析服务器。
/// </summary>
public static class ClashDns
{
    public static string? ResolveServerDns(JsonNode? dns, string? server)
    {
        if (dns is not JsonObject mapping || IsDisabled(mapping["enable"]))
            return null;

        var host = CoreConnectionTargets.GetHost(server);
        // An IP literal never needs a lookup.
        if (host == null || IPAddress.TryParse(host, out _))
            return null;

        // proxy-server-nameserver-policy 仅在 proxy-server-nameserver 非空时生效；
        // 未配置 proxy-server-nameserver 时，节点域名依次跟随 nameserver-policy、nameserver、fallback。
        var proxyServers = mapping["proxy-server-nameserver"];
        return PolicyMatch(HasEntry(proxyServers) ? mapping["proxy-server-nameserver-policy"] : null, host)
               ?? SupportedServers(proxyServers)
               ?? PolicyMatch(mapping["nameserver-policy"], host)
               ?? SupportedServers(mapping["nameserver"])
               ?? SupportedServers(mapping["fallback"]);
    }

    internal static bool IsDisabled(JsonNode? enable)
    {
        // Mihomo 默认启用；YAML 订阅里的布尔值会按字符串读入
        if (enable is not JsonValue value)
            return false;
        if (value.TryGetValue<bool>(out var flag))
            return !flag;
        return value.TryGetValue<string>(out var text) && bool.TryParse(text, out var parsed) && !parsed;
    }

    private static bool HasEntry(JsonNode? value)
    {
        if (value is JsonValue scalar)
            return scalar.TryGetValue<string>(out var text) && text.IsNotEmpty();
        return value is JsonArray array && array.Any(entry => entry is JsonValue item && item.TryGetValue<string>(out _));
    }

    private static string? PolicyMatch(JsonNode? policy, string host)
    {
        if (policy is not JsonObject mapping)
            return null;
        // 精确域名优先于通配符；geosite:、rule-set: 依赖外部数据，Netch 无法判定
        var patterns = mapping.Where(pair => !pair.Key.Contains(':')).ToArray();
        foreach (var (pattern, value) in patterns.Where(pair => !IsWildcard(pair.Key)))
            if (host.Equals(pattern, StringComparison.OrdinalIgnoreCase) && SupportedServers(value) is { } exact)
                return exact;
        foreach (var (pattern, value) in patterns.Where(pair => IsWildcard(pair.Key)))
            if (MatchesWildcard(pattern, host) && SupportedServers(value) is { } wildcard)
                return wildcard;
        return null;
    }

    private static bool IsWildcard(string pattern) => pattern.StartsWith("+.", StringComparison.Ordinal) ||
                                                       pattern.StartsWith("*.", StringComparison.Ordinal) ||
                                                       pattern.StartsWith(".", StringComparison.Ordinal);

    private static bool MatchesWildcard(string pattern, string host)
    {
        if (pattern.StartsWith("+.", StringComparison.Ordinal))
        {
            var domain = pattern[2..];
            return host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                   host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
        }
        if (pattern.StartsWith(".", StringComparison.Ordinal))
            // .example.com 匹配多级子域名，不含 example.com 本身
            return host.EndsWith(pattern, StringComparison.OrdinalIgnoreCase);
        // *.example.com 只匹配一级子域名
        var suffix = pattern[2..];
        return host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase) &&
               host.Split('.').Length == suffix.Split('.').Length + 1;
    }

    private static string? SupportedServers(JsonNode? value)
    {
        if (value is JsonValue scalar)
            return Supported(scalar.TryGetValue<string>(out var text) ? text : null);
        if (value is not JsonArray array)
            return null;
        var servers = array.OfType<JsonValue>()
            .Select(item => item.TryGetValue<string>(out var text) ? Supported(text) : null)
            .OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        return servers.Length == 0 ? null : string.Join(", ", servers);
    }

    private static string? Supported(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        // Mihomo 用 # 携带 h3、proxy、ecs 等参数，Netch 不使用这些参数
        text = text.Trim();
        var fragment = text.IndexOf('#');
        if (fragment >= 0)
            text = text[..fragment].Trim();
        // system 由 Mihomo 使用系统 DNS，不是可记录的解析服务器
        return text.Equals("system", StringComparison.OrdinalIgnoreCase) || !DnsUtils.IsSupportedNodeDns(text) ? null : text;
    }
}
