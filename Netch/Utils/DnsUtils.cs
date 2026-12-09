using DnsClientX;
using Microsoft.VisualStudio.Threading;
using Netch.Models;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Netch.Utils;

public static class DnsUtils
{
    private const int SystemResolverTimeout = 10000;

    /// <summary>
    ///     按解析服务器和地址族缓存，切换代理 DNS 后不复用旧结果。
    /// </summary>
    private sealed class LookupState
    {
        public readonly ConcurrentDictionary<(string Hostname, AddressFamily Inet, string? Dns), (IPAddress Address, long Expires)> Cache = new();
        public readonly ConcurrentDictionary<(string Hostname, AddressFamily Inet, string? Dns, int Timeout), AsyncLazy<IPAddress?>> InFlight = new();
    }

    private static LookupState _state = new();

    public static Task<IPAddress?> LookupAsync(string hostname, AddressFamily inet = AddressFamily.Unspecified, int timeout = 3000, string? dns = null)
    {
        // An explicit address only applies while the global outbound DNS is enabled.
        return LookupCoreAsync(hostname, inet, timeout, Global.Settings.OutboundDNS_Enabled ? dns ?? Global.Settings.OutboundDNS : null);
    }

    /// <summary>
    ///     解析节点服务器地址。<paramref name="dns"/> 是节点自带的 DNS（例如 Clash 订阅中的配置）时始终使用，
    ///     不受全局出站 DNS 开关影响；留空时与 <see cref="LookupAsync"/> 一致。
    /// </summary>
    public static async Task<IPAddress?> LookupServerAsync(string hostname, string? dns, AddressFamily inet = AddressFamily.Unspecified, int timeout = 3000)
    {
        if (string.IsNullOrWhiteSpace(dns))
            return await LookupAsync(hostname, inet, timeout);
        foreach (var resolver in dns.Split(", ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            if (await LookupCoreAsync(hostname, inet, timeout, resolver) is { } address)
                return address;
        return null;
    }

    internal static async Task<IPAddress?[]> LookupServerFamiliesAsync(string hostname, string? dns,
        bool includeIpv6 = true, CancellationToken cancellationToken = default)
    {
        string?[] resolvers = string.IsNullOrWhiteSpace(dns) ? [null]
            : dns.Split(", ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var resolver in resolvers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var addresses = await Task.WhenAll(
                LookupServerAsync(hostname, resolver, AddressFamily.InterNetwork),
                includeIpv6 ? LookupServerAsync(hostname, resolver, AddressFamily.InterNetworkV6)
                    : Task.FromResult<IPAddress?>(null)).WaitAsync(cancellationToken);
            if (addresses[0] != null || addresses[1] != null)
                return addresses;
        }
        return [null, null];
    }

    /// <summary>
    ///     用节点自带的 DNS 解析节点地址，并把结果交给核心连接；解析失败时报告错误，不回退到系统 DNS。
    /// </summary>
    public static async Task<string> ResolveNodeAddressAsync(string address, string dns)
    {
        if (IPAddress.TryParse(address, out _))
            return address;
        if (await LookupServerAsync(address, dns) is { } resolved)
            return resolved.ToString();
        throw new MessageException(i18N.Translate("The node address could not be resolved by the DNS provided with the node."));
    }

    /// <summary>
    ///     节点自带 DNS 可用的形式：IP 或域名（UDP），以及 udp://、tcp://、tls://、https:// 地址。
    /// </summary>
    public static bool IsSupportedNodeDns(string? dns)
    {
        if (string.IsNullOrWhiteSpace(dns))
            return false;
        try
        {
            return NormalizeDnsUri(dns) is { } uri && uri.UserInfo.IsNullOrEmpty() &&
                   uri.Scheme.ToLowerInvariant() is "udp" or "tcp" or "tls" or "https";
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            return false;
        }
    }

    private static async Task<IPAddress?> LookupCoreAsync(string hostname, AddressFamily inet, int timeout, string? dnsAddress)
    {
        if (IPAddress.TryParse(hostname, out var ip))
            return inet == AddressFamily.Unspecified || ip.AddressFamily == inet ? ip : null;

        try
        {
            if (inet is not (AddressFamily.Unspecified or AddressFamily.InterNetwork or AddressFamily.InterNetworkV6))
                throw new ArgumentOutOfRangeException(nameof(inet));

            var dnsUri = NormalizeDnsUri(dnsAddress);
            var name = hostname.Trim().ToLowerInvariant();
            var resolver = dnsUri?.ToString();
            var state = Volatile.Read(ref _state);
            var cacheKey = (name, inet, resolver);
            if (state.Cache.TryGetValue(cacheKey, out var cached))
            {
                if (cached.Expires > Environment.TickCount64)
                    return cached.Address;
                state.Cache.TryRemove(new(cacheKey, cached));
            }

            var key = (Hostname: name, Inet: inet, Dns: resolver, Timeout: timeout);
            var lookup = state.InFlight.GetOrAdd(key,
                k => new AsyncLazy<IPAddress?>(() => LookupNoCacheAsync(state, k.Hostname, k.Inet, k.Timeout, dnsUri), null));
            try
            {
                return await lookup.GetValueAsync();
            }
            finally
            {
                state.InFlight.TryRemove(new(key, lookup));
            }
        }
        catch (Exception e)
        {
            Log.Verbose(e, "Lookup hostname {Hostname} failed", hostname);
            return null;
        }
    }

    private static async Task<IPAddress?> LookupNoCacheAsync(LookupState state, string hostname, AddressFamily inet, int timeout, Uri? dnsUri)
    {
        (IPAddress Address, long Ttl)[] addresses;
        if (dnsUri == null)
        {
            var resolverTimeout = Math.Max(timeout, SystemResolverTimeout);
            using var cts = new CancellationTokenSource(resolverTimeout);
            try
            {
                var resolved = inet == AddressFamily.Unspecified
                    ? await Dns.GetHostAddressesAsync(hostname, cts.Token)
                    : await Dns.GetHostAddressesAsync(hostname, inet, cts.Token);
                addresses = resolved.Select(address => (address, 30L)).ToArray();
            }
            catch (Exception e) when (e is SocketException || (e is OperationCanceledException && cts.IsCancellationRequested))
            {
                // Missing records, offline networks and timeouts are ordinary lookup
                // failures: log once per query, not a stack trace for every caller.
                var reason = e is SocketException socket
                    ? $"{socket.SocketErrorCode} ({socket.NativeErrorCode}): {socket.Message}"
                    : $"timed out after {resolverTimeout} ms";
                Log.Verbose("Lookup hostname {Hostname} failed: {Reason}", hostname, reason);
                addresses = [];
            }
        }
        else
        {
            async Task<(IPAddress Address, long Ttl)[]> QueryAsync(DnsRecordType type)
            {
                try
                {
                    using var client = dnsUri.Scheme.ToLowerInvariant() switch
                    {
                        "tls" => new ClientXBuilder().WithBaseUri(dnsUri, DnsRequestFormat.DnsOverTLS).WithTimeout(timeout).Build(),
                        "https" => new ClientXBuilder().WithBaseUri(dnsUri, DnsRequestFormat.DnsOverHttps).WithTimeout(timeout).Build(),
                        "tcp" => new ClientXBuilder().WithBaseUri(dnsUri, DnsRequestFormat.DnsOverTCP).WithTimeout(timeout).Build(),
                        _ => new ClientXBuilder().WithBaseUri(dnsUri, DnsRequestFormat.DnsOverUDP).WithTimeout(timeout).Build()
                    };
                    client.EndpointConfiguration.Port = dnsUri.Port;
                    var response = await client.Resolve(hostname, type);
                    var answers = response?.Answers;
                    var ttl = answers?.Select(answer => (long)answer.TTL).DefaultIfEmpty(0).Min() ?? 0;
                    return answers?
                        .Where(a => IPAddress.TryParse(a.Data?.ToString(), out _))
                        .Select(a => (IPAddress.Parse(a.Data.ToString()), ttl))
                        .ToArray() ?? [];
                }
                catch (Exception e)
                {
                    Log.Verbose(e, "Lookup hostname {Hostname} type {Type} failed", hostname, type);
                    return [];
                }
            }

            if (inet == AddressFamily.Unspecified)
            {
                var results = await Task.WhenAll(QueryAsync(DnsRecordType.A), QueryAsync(DnsRecordType.AAAA));
                addresses = results.SelectMany(result => result).ToArray();
            }
            else
            {
                addresses = await QueryAsync(inet == AddressFamily.InterNetworkV6 ? DnsRecordType.AAAA : DnsRecordType.A);
            }
        }

        var resolver = dnsUri?.ToString();
        var now = Environment.TickCount64;
        foreach (var family in addresses.Where(item => item.Ttl > 0).GroupBy(item => item.Address.AddressFamily))
        {
            var first = family.First();
            state.Cache[(hostname, family.Key, resolver)] = (first.Address, now + first.Ttl * 1000);
        }

        var result = addresses.FirstOrDefault(item => inet == AddressFamily.Unspecified || item.Address.AddressFamily == inet);
        if (result.Address != null && result.Ttl > 0)
            state.Cache[(hostname, inet, resolver)] = (result.Address, now + result.Ttl * 1000);
        return result.Address;
    }

    public static void ClearCache()
    {
        Interlocked.Exchange(ref _state, new LookupState());
    }

    internal static bool InvalidateAddress(string hostname, IPAddress address, string? dns)
    {
        var configured = dns ?? (Global.Settings.OutboundDNS_Enabled ? Global.Settings.OutboundDNS : null);
        var resolvers = configured?.Split(", ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(IsSupportedNodeDns).Select(value => NormalizeDnsUri(value)?.ToString()).ToArray() ?? [null];
        var name = hostname.Trim().ToLowerInvariant();
        var cache = Volatile.Read(ref _state).Cache;
        var removed = false;
        foreach (var resolver in resolvers)
        foreach (var family in new[] { AddressFamily.Unspecified, address.AddressFamily })
        {
            var key = (name, family, resolver);
            if (cache.TryGetValue(key, out var cached) && cached.Address.Equals(address))
                removed |= cache.TryRemove(new(key, cached));
        }
        return removed;
    }

    public static string AppendPort(string host, ushort port = 53)
    {
        host = host.Trim();
        var hasScheme = host.Contains("://");
        var endpoint = hasScheme ? host[(host.IndexOf("://", StringComparison.Ordinal) + 3)..] : host;
        if (IPAddress.TryParse(endpoint.Trim('[', ']'), out var address))
        {
            var scheme = hasScheme ? host[..host.IndexOf("://", StringComparison.Ordinal)] + "://" : string.Empty;
            var defaultPort = scheme == "tls://" ? 853 : scheme == "https://" ? 443 : port;
            return $"{scheme}{ProxyUri.Host(address.ToString())}:{defaultPort}";
        }

        if (Uri.TryCreate(hasScheme ? host : "udp://" + host, UriKind.Absolute, out var uri) && uri.Port <= 0)
        {
            var defaultPort = uri.Scheme == "tls" ? 853 : uri.Scheme == "https" ? 443 : port;
            var builder = new UriBuilder(uri) { Port = defaultPort };
            return hasScheme ? builder.Uri.GetComponents(UriComponents.AbsoluteUri, UriFormat.Unescaped).TrimEnd('/') : $"{ProxyUri.Host(uri.Host)}:{defaultPort}";
        }
        return host;
    }

    /// <summary>
    ///     拆分代理 DNS 的协议、IP 和端口，兼容带端口的 IPv6 地址。
    /// </summary>
    public static (IPAddress ip, int port, string scheme) SplitIpPort(string address)
    {
        var uri = NormalizeDnsUri(address);
        if (uri == null || !IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip))
            return (null, 0, null);

        return (ip, uri.Port, uri.Scheme);
    }

    private static Uri? NormalizeDnsUri(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return null;

        address = address.Trim();
        if (!address.Contains("://"))
        {
            if (IPAddress.TryParse(address.Trim('[', ']'), out var ip))
                address = ProxyUri.Host(ip.ToString());
            address = "udp://" + address;
        }

        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
            throw new ArgumentException($"Invalid DNS address: {address}");

        var builder = new UriBuilder(uri);
        if (builder.Scheme == "https" && (string.IsNullOrEmpty(builder.Path) || builder.Path == "/"))
            builder.Path = "/dns-query";

        if (uri.Port <= 0)
            builder.Port = builder.Scheme.ToLowerInvariant() switch
            {
                "tls" => 853,
                "https" => 443,
                _ => 53
            };

        return builder.Uri;
    }
}
