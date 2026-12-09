using System.Text.Json.Nodes;
using Netch.Models;

namespace Netch.Utils;

/// <summary>DNS 来源，仅用于 UI 展示与诊断。</summary>
public enum DnsProfileSource
{
    None,
    Global,
    Subscription
}

/// <summary>
///     核心无关的 DNS / hosts 有效配置。
///     <para>解析优先级：节点级 DNS &gt; DNS 覆写开关决定的主 DNS &gt; 空。
///     覆写开启时使用设置里的 DNS 覆盖订阅自带 DNS；关闭时优先订阅自带 DNS，
///     订阅没有 DNS 的节点回退到设置里的 DNS。hosts 只在节点订阅提供时注入核心，
///     节点没有时留空，让核心走系统 hosts。</para>
///     <para>本模型只保存规范化后的通用字段，三核（Xray / sing-box / Mihomo）及未来新增核心
///     各自把字段转成自己的配置格式，不再各自解析订阅原文。</para>
/// </summary>
public sealed record EffectiveDnsProfile
{
    /// <summary>主 DNS 服务器地址（已去掉 #h3 / #proxy 等参数）。</summary>
    public IReadOnlyList<string> Nameservers { get; init; } = Array.Empty<string>();

    /// <summary>备用 DNS 服务器地址。Mihomo 原生使用；其余核心由适配层决定是否合并。</summary>
    public IReadOnlyList<string> Fallback { get; init; } = Array.Empty<string>();

    public JsonObject? FallbackFilter { get; init; }

    public bool? FallbackLazyQuery { get; init; }

    public IReadOnlyList<string> DirectNameservers { get; init; } = Array.Empty<string>();

    public bool? DirectNameserversFollowPolicy { get; init; }

    /// <summary>bootstrap DNS，用于解析 DoH / DoT 服务器自身的域名。</summary>
    public IReadOnlyList<string> DefaultNameservers { get; init; } = Array.Empty<string>();

    /// <summary>按域名模式指定的 DNS（nameserver-policy），键为已净化的域名模式。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Policy { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>静态 hosts 映射：域名 -> IP 字符串列表。仅来自节点订阅快照。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Hosts { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>主 DNS 的来源。</summary>
    public DnsProfileSource Source { get; init; }

    public bool HasDns => Nameservers.Count > 0;
    public bool HasHosts => Hosts.Count > 0;
    public bool IsEmpty => !HasDns && !HasHosts && Fallback.Count == 0 && Policy.Count == 0;

    /// <summary>空配置，表示不向核心注入任何 DNS / hosts。</summary>
    public static EffectiveDnsProfile Empty { get; } = new();

    /// <summary>
    ///     解析某节点最终生效的 DNS / hosts。
    ///     <para>优先级：节点级 DNS &gt; 覆写开启时的设置 DNS / 覆写关闭时的订阅 DNS &gt; 设置 DNS 兜底。
    ///     hosts 始终来自节点订阅快照，设置里不配置 hosts。</para>
    /// </summary>
    public static EffectiveDnsProfile Resolve(Server server)
    {
        var subscription = FromSubscription(server.ClashDnsProfile);

        // 节点级显式 DNS 最高优先级；fallback / bootstrap / policy 仍取订阅快照（若有）。
        if (server.DnsServers is { Count: > 0 } nodeServers)
        {
            var normalizedNode = NormalizeStrings(nodeServers).Where(DnsUtils.IsSupportedNodeDns)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (normalizedNode.Length > 0)
                return subscription with
                {
                    Nameservers = normalizedNode,
                    Source = DnsProfileSource.Subscription
                };
        }

        // 覆写开启：设置里的 DNS 覆盖订阅自带 DNS；关闭：订阅自带 DNS 优先。
        // 设置 DNS 列表为空时无论如何都回退到订阅 DNS（若有），避免误清空。
        var useSettings = Global.Settings.DnsOverride || !subscription.HasDns;
        var settingsServers = NormalizeStrings(Global.Settings.OutboundDNSs)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (useSettings && settingsServers.Length > 0)
            return new EffectiveDnsProfile
            {
                Nameservers = settingsServers,
                DefaultNameservers = NormalizeStrings(Global.Settings.DnsBootstrapServers)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                Hosts = subscription.Hosts,
                Source = DnsProfileSource.Global
            };

        if (subscription.HasDns)
            return subscription with { Source = DnsProfileSource.Subscription };

        // 设置与订阅都没有 DNS：只注入订阅 hosts（若有），否则为空。
        return subscription.HasHosts
            ? new EffectiveDnsProfile { Hosts = subscription.Hosts, Source = DnsProfileSource.None }
            : Empty;
    }

    /// <summary>只从节点订阅快照提取 DNS / hosts，不读取全局设置。</summary>
    public static EffectiveDnsProfile FromSubscription(JsonObject? profile)
    {
        if (profile is null)
            return Empty;

        var result = new EffectiveDnsProfile();
        if (profile["dns"] is not JsonObject dns)
            return result with { Hosts = ReadHosts(profile["hosts"]) };

        return new EffectiveDnsProfile
        {
            Nameservers = ReadServerList(dns["nameserver"]),
            Fallback = ReadServerList(dns["fallback"]),
            DefaultNameservers = ReadServerList(dns["default-nameserver"]),
            DirectNameservers = ReadServerList(dns["direct-nameserver"]),
            DirectNameserversFollowPolicy = ReadFlag(dns["direct-nameserver-follow-policy"]),
            FallbackFilter = dns["fallback-filter"] as JsonObject,
            FallbackLazyQuery = ReadFlag(dns["fallback-lazy-query"]),
            Policy = ReadPolicy(dns["nameserver-policy"]),
            Hosts = ReadHosts(profile["hosts"]),
            Source = DnsProfileSource.Subscription
        };
    }

    private static bool? ReadFlag(JsonNode? node) =>
        node is JsonValue value && bool.TryParse(value.ToString(), out var result) ? result : null;

    private static IEnumerable<string> NormalizeStrings(IEnumerable<string> values) =>
        values.Select(ClashDnsAddress.Normalize).Where(value => value != null).Select(value => value!);

    private static IReadOnlyList<string> ReadServerList(JsonNode? node)
    {
        if (node is JsonValue scalar)
        {
            var normalized = ClashDnsAddress.Normalize(scalar.TryGetValue<string>(out var text) ? text : null);
            return normalized is null ? Array.Empty<string>() : [normalized];
        }
        if (node is JsonArray array)
            return array.OfType<JsonValue>()
                .Select(item => ClashDnsAddress.Normalize(item.TryGetValue<string>(out var text) ? text : null))
                .Where(value => value != null)
                .Select(value => value!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        return Array.Empty<string>();
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadPolicy(JsonNode? node)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (node is not JsonObject map)
            return result;
        foreach (var (pattern, servers) in map)
        {
            if (pattern.Contains(':'))
                continue; // geosite:/rule-set: 依赖外部数据，单节点无法判定
            var list = ReadServerList(servers);
            if (list.Count > 0)
                result[pattern] = list;
        }
        return result;
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadHosts(JsonNode? node)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (node is not JsonObject map)
            return result;
        foreach (var (domain, address) in map)
        {
            var list = ReadServerList(address);
            if (list.Count > 0)
                result[domain] = list;
        }
        return result;
    }
}
