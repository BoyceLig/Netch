using DnsClientX;
using Microsoft.VisualStudio.Threading;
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
    private static readonly ConcurrentDictionary<(string Hostname, AddressFamily Inet, string? Dns), IPAddress> Cache = new();

    /// <summary>
    ///     不同域名并发解析，相同请求共用一次查询。
    /// </summary>
    private static readonly ConcurrentDictionary<(string Hostname, AddressFamily Inet, string? Dns, int Timeout), AsyncLazy<IPAddress?>> InFlight = new();

    public static async Task<IPAddress?> LookupAsync(string hostname, AddressFamily inet = AddressFamily.Unspecified, int timeout = 3000, string? dns = null)
    {
        if (IPAddress.TryParse(hostname, out var ip))
            return inet == AddressFamily.Unspecified || ip.AddressFamily == inet ? ip : null;

        try
        {
            if (inet is not (AddressFamily.Unspecified or AddressFamily.InterNetwork or AddressFamily.InterNetworkV6))
                throw new ArgumentOutOfRangeException(nameof(inet));

            var dnsUri = Global.Settings.OutboundDNS_Enabled
                ? NormalizeDnsUri(dns ?? Global.Settings.OutboundDNS)
                : null;
            var name = hostname.Trim().ToLowerInvariant();
            var resolver = dnsUri?.ToString();
            if (Cache.TryGetValue((name, inet, resolver), out var cached))
                return cached;

            var key = (Hostname: name, Inet: inet, Dns: resolver, Timeout: timeout);
            var lookup = InFlight.GetOrAdd(key,
                k => new AsyncLazy<IPAddress?>(() => LookupNoCacheAsync(k.Hostname, k.Inet, k.Timeout, dnsUri), null));
            try
            {
                return await lookup.GetValueAsync();
            }
            finally
            {
                ((ICollection<KeyValuePair<(string, AddressFamily, string?, int), AsyncLazy<IPAddress?>>>)InFlight)
                    .Remove(new(key, lookup));
            }
        }
        catch (Exception e)
        {
            Log.Verbose(e, "Lookup hostname {Hostname} failed", hostname);
            return null;
        }
    }

    private static async Task<IPAddress?> LookupNoCacheAsync(string hostname, AddressFamily inet, int timeout, Uri? dnsUri)
    {
        IPAddress[] addresses;
        if (dnsUri == null)
        {
            using var cts = new CancellationTokenSource(Math.Max(timeout, SystemResolverTimeout));
            addresses = inet == AddressFamily.Unspecified
                ? await Dns.GetHostAddressesAsync(hostname, cts.Token)
                : await Dns.GetHostAddressesAsync(hostname, inet, cts.Token);
        }
        else
        {
            async Task<IPAddress[]> QueryAsync(DnsRecordType type)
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
                    return response?.Answers?
                        .Where(a => IPAddress.TryParse(a.Data?.ToString(), out _))
                        .Select(a => IPAddress.Parse(a.Data.ToString()))
                        .ToArray() ?? Array.Empty<IPAddress>();
                }
                catch (Exception e)
                {
                    Log.Verbose(e, "Lookup hostname {Hostname} type {Type} failed", hostname, type);
                    return Array.Empty<IPAddress>();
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
        foreach (var address in addresses)
            Cache.TryAdd((hostname, address.AddressFamily, resolver), address);

        var result = addresses.FirstOrDefault(address => inet == AddressFamily.Unspecified || address.AddressFamily == inet);
        if (result != null)
            Cache[(hostname, inet, resolver)] = result;
        return result;
    }

    public static void ClearCache()
    {
        Cache.Clear();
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
