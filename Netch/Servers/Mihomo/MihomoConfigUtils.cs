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

    public static Task<JsonObject> GenerateClientConfigAsync(Server server, ushort? socksPort = null, CancellationToken cancellationToken = default)
    {
        return GenerateClientConfigAsync(server, socksPort, false, cancellationToken);
    }

    internal static async Task<JsonObject> GenerateClientConfigAsync(Server server, ushort? socksPort, bool useTunRouting, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (CoreCapabilities.Resolve(server) != ECoreType.Mihomo || server is not ShadowsocksRServer ssr)
            throw new MessageException(i18N.Translate("Mihomo: a ShadowsocksR node is required."));
        ShadowsocksRUtil.Validate(ssr);
        var port = socksPort is { } selectedPort ? selectedPort : server.PreSocksPort ?? Global.Settings.Socks5LocalPort;
        if (port is < 1 or > 65535)
            throw new MessageException(i18N.Translate("Mihomo: a valid local SOCKS port is required."));
        var host = CoreConnectionTargets.GetHost(server.Address)
            ?? throw new MessageException(i18N.Translate("SSR: a valid server address is required."));

        var root = new JsonObject
        {
            ["socks-port"] = port,
            ["allow-lan"] = false,
            ["bind-address"] = IPAddress.Loopback.ToString(),
            ["mode"] = "rule",
            ["log-level"] = "info",
            ["ipv6"] = true,
            ["dns"] = new JsonObject { ["enable"] = false },
            ["tun"] = new JsonObject { ["enable"] = false },
            ["geo-auto-update"] = false,
            ["proxies"] = new JsonArray(new JsonObject
            {
                ["name"] = ProxyName,
                ["type"] = "ssr",
                ["server"] = host,
                ["port"] = ssr.Port,
                ["password"] = ssr.Password,
                ["cipher"] = ssr.EncryptMethod.Trim().ToLowerInvariant(),
                ["protocol"] = ssr.Protocol,
                ["protocol-param"] = ssr.ProtocolParam ?? string.Empty,
                ["obfs"] = ssr.OBFS,
                ["obfs-param"] = ssr.OBFSParam ?? string.Empty,
                ["udp"] = ssr.UdpEnabled,
                ["ip-version"] = "ipv4-prefer"
            }),
            ["rules"] = new JsonArray($"MATCH,{ProxyName}")
        };

        if (!IPAddress.TryParse(host, out _))
        {
            // Keep the hostname for SSR obfs while fixing its outer TCP/UDP
            // destination before a TUN changes the machine's DNS and routes.
            var addresses = await Task.WhenAll(
                DnsUtils.LookupAsync(host, AddressFamily.InterNetwork),
                DnsUtils.LookupAsync(host, AddressFamily.InterNetworkV6)).WaitAsync(cancellationToken);
            if (useTunRouting && addresses[0] != null && addresses[1] is { } ipv6 && !IPAddress.IsLoopback(ipv6))
            {
                try
                {
                    NetRoute.GetBestRouteTemplate(AddressFamily.InterNetworkV6);
                }
                catch (MessageException)
                {
                    // TUN cannot install a direct AAAA exclusion in this case.
                    // Keep proxied IPv6 available, but bootstrap over IPv4 only.
                    addresses[1] = null;
                    root["proxies"]![0]!["ip-version"] = "ipv4";
                }
            }
            var resolved = addresses.OfType<IPAddress>().Select(address => address.ToString()).Distinct().ToArray();
            if (resolved.Length == 0)
                throw new MessageException(i18N.Translate("SSR: the server address could not be resolved before startup."));
            root["hosts"] = new JsonObject
            {
                [host] = new JsonArray(resolved.Select(address => (JsonNode?)JsonValue.Create(address)).ToArray())
            };
        }
        return root;
    }
}
