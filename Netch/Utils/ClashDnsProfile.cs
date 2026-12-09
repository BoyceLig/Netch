using System.Text.Json.Nodes;

namespace Netch.Utils;

/// <summary>
///     从 Clash 订阅根级 dns + hosts 保存的全量 DNS 快照，供注入单节点核心配置使用。
///     结构：{ "dns": {…原始 dns 对象…}, "hosts": {…根级 hosts 映射…} }
///     enable 为 false 或没有可用 dns 时不保存。分流规则、策略组、TUN 监听不进入运行配置。
/// </summary>
public static class ClashDnsProfile
{
    /// <summary>白名单：只保留对单节点上网解析有意义、且三个核心都认识的 dns 字段。</summary>
    private static readonly HashSet<string> DnsKeys = new(StringComparer.Ordinal)
    {
        "enable", "ipv6", "enhanced-mode", "fake-ip-range", "fake-ip-filter", "fake-ip-filter-mode",
        "use-hosts", "use-system-hosts", "respect-rules", "prefer-h3", "cache-algorithm",
        "default-nameserver", "nameserver", "fallback", "nameserver-policy", "fallback-filter",
        "fallback-lazy-query", "direct-nameserver", "direct-nameserver-follow-policy"
    };

    public static JsonObject? FromRoot(JsonNode? dns, JsonNode? hosts)
    {
        if (dns is not JsonObject mapping || ClashDns.IsDisabled(mapping["enable"]))
            return null;

        // 只搬对单节点有用的 dns 字段；listen / tun / proxy-server-nameserver* 等不进入。
        var serverKey = new HashSet<string>(StringComparer.Ordinal)
        {
            "nameserver", "fallback", "default-nameserver", "direct-nameserver"
        };
        var cleanDns = new JsonObject();
        foreach (var (key, value) in mapping)
        {
            if (!DnsKeys.Contains(key) || value is null)
                continue;
            if (serverKey.Contains(key))
                cleanDns[key] = CleanServerList(value);
            else if (key == "nameserver-policy")
                cleanDns[key] = CleanPolicy(value);
            else
                cleanDns[key] = value.DeepClone();
        }
        // 原文 dns.enable 可能为字符串或缺失，统一成布尔 true 便于注入端判断。
        cleanDns["enable"] = true;

        var profile = new JsonObject { ["dns"] = cleanDns };
        if (hosts is JsonObject hostMap && hostMap.Count > 0)
            profile["hosts"] = hostMap.DeepClone();

        // 没有实际解析服务器、也没有 hosts 时视为空快照。
        var hasServers = cleanDns.Any(pair => pair.Key is "nameserver" or "fallback" or "nameserver-policy" or "default-nameserver" or "direct-nameserver");
        return hasServers || profile.ContainsKey("hosts") ? profile : null;
    }

    /// <summary>去掉 DNS 服务器字符串里的 #h3 / #proxy / #ecs 参数；保留其余形式。</summary>
    private static JsonNode? CleanServerList(JsonNode value)
    {
        if (value is JsonValue scalar)
        {
            var normalized = ClashDnsAddress.Normalize(scalar.TryGetValue<string>(out var text) ? text : null);
            return normalized == null ? null : JsonValue.Create(normalized);
        }
        if (value is JsonArray array)
        {
            var result = new JsonArray();
            foreach (var entry in array)
            {
                var normalized = entry is JsonValue item && item.TryGetValue<string>(out var text)
                    ? ClashDnsAddress.Normalize(text) : null;
                if (normalized != null)
                    result.Add(normalized);
            }
            return result.Count > 0 ? result : null;
        }
        return value.DeepClone();
    }

    /// <summary>nameserver-policy 的键是域名模式，值是服务器列表；净化其中的服务器字符串。</summary>
    private static JsonNode? CleanPolicy(JsonNode value)
    {
        if (value is not JsonObject map)
            return value.DeepClone();
        var result = new JsonObject();
        foreach (var (pattern, servers) in map)
        {
            if (pattern.Contains(':'))
                continue; // geosite:/rule-set: 依赖外部数据，单节点无法判定
            var cleaned = CleanServerList(servers);
            if (cleaned != null)
                result[pattern] = cleaned;
        }
        return result.Count > 0 ? result : null;
    }
}
