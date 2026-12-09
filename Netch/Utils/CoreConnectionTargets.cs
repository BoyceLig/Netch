using System.Net;
using System.Text.Json.Nodes;
using Netch.Enums;
using Netch.Models;
using Netch.Servers;

namespace Netch.Utils;

public sealed record CoreConnectionTarget(string Host, int? Port);

public static class CoreConnectionTargets
{
    public static IReadOnlyList<CoreConnectionTarget> GetTargets(Server server)
    {
        var core = CoreCapabilities.Resolve(server);
        var options = CoreCapabilities.EffectiveOptions(server, core);
        var targets = new List<CoreConnectionTarget>();
        var seenHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? value, int? port = null)
        {
            var host = GetHost(value);
            if (host != null && seenHosts.Add(host))
                targets.Add(new CoreConnectionTarget(host, port ?? GetUriPort(value)));
        }

        void AddEndpointServers(JsonNode? values, string serverField, string portField, int? defaultPort)
        {
            if (values is not JsonArray array)
                return;

            foreach (var value in array)
            {
                if (value is JsonObject serverEntry)
                {
                    var address = Text(serverEntry[serverField]);
                    Add(address, Number(serverEntry[portField]) ?? Number(serverEntry["port"]) ?? GetUriPort(address) ?? defaultPort);
                }
                else
                {
                    var address = Text(value);
                    Add(address, GetUriPort(address) ?? defaultPort);
                }
            }
        }

        if (CoreCapabilities.IsEndpoint(server))
        {
            var endpoint = SingboxConfigUtils.BuildEndpoint(server, options);
            var defaultPort = EndpointDefaultPort(server);
            var endpointServer = Text(endpoint["server"]);
            Add(endpointServer, Number(endpoint["server_port"]) ?? GetUriPort(endpointServer) ?? defaultPort);
            AddEndpointServers(endpoint["servers"], "server", "server_port", defaultPort);
            AddEndpointServers(endpoint["peers"], "address", "port", defaultPort);
            return targets;
        }

        if (core == ECoreType.Mihomo)
        {
            if (server is MihomoServer mihomo)
            {
                var proxy = MihomoConfigUtils.BuildProxy(mihomo);
                var type = MihomoProxySupport.GetString(proxy, "type");
                int? proxyDefaultPort = type == "openvpn" ? 1194 : null;
                var proxyPort = MihomoProxySupport.GetPort(proxy) ??
                    GetFirstRangePort(MihomoProxySupport.GetString(proxy, "port-range")) ??
                    GetFirstRangePort(MihomoProxySupport.GetString(proxy, "ports")) ?? proxyDefaultPort;
                Add(MihomoProxySupport.GetString(proxy, "server"), proxyPort);
                AddEndpointServers(proxy["peers"], "server", "port", null);
                AddEndpointServers(proxy["servers"], "server", "port", proxyDefaultPort);
                AddEndpointServers(proxy["endpoints"], "server", "port", proxyDefaultPort);
                AddList(proxy["endpoint"]);
                AddList(proxy["remote"]);
                return targets;
            }
            int? defaultPort = server.ConfigType == EConfigType.OpenVPN ? 1194 : null;
            if (server.ConfigType == EConfigType.Hysteria2 && !string.IsNullOrWhiteSpace(server.ProtoExtra?.Ports))
                defaultPort = GetFirstRangePort(server.ProtoExtra.Ports) ?? defaultPort;
            Add(server.Address, ValidPort(server.Port) ?? defaultPort);
            return targets;
        }

        if (core == ECoreType.Singbox && server.ConfigType == EConfigType.Hysteria2)
        {
            var overrides = SingboxConfigUtils.GetHysteria2Overrides(server, options);
            var realm = SingboxConfigUtils.GetHysteria2Realm(overrides);
            if (realm != null)
            {
                Add(Text(realm["server_url"]));
                AddList(realm["stun_servers"]);
                return targets;
            }
            Add(overrides.ContainsKey("server") ? Text(overrides["server"]) : server.Address,
                SingboxConfigUtils.GetHysteria2Port(server, overrides));
        }
        else
        {
            Add(server.Address, ValidPort(server.Port));
        }

        if (core == ECoreType.Xray && server.ConfigType == EConfigType.Hysteria2 &&
            !string.IsNullOrWhiteSpace(server.ProtoExtra?.Hy2RealmUrl))
            Add(server.ProtoExtra.Hy2RealmUrl);

        if (options.FinalMask?["udp"] is JsonArray masks)
            foreach (var mask in masks.OfType<JsonObject>().Where(mask =>
                         string.Equals(Text(mask["type"]), "realm", StringComparison.OrdinalIgnoreCase)))
            {
                var settings = mask["settings"];
                Add(Text(settings?["url"]));
                AddList(settings?["stunServers"]);
            }

        return targets;

        void AddList(JsonNode? values)
        {
            if (values is JsonArray array)
                foreach (var value in array)
                    Add(Text(value));
            else
                Add(Text(values));
        }
    }

    public static IReadOnlyList<string> GetHosts(Server server)
    {
        return GetTargets(server).Select(target => target.Host).ToArray();
    }

    public static CoreConnectionTarget? GetPingTarget(Server server)
    {
        return GetTargets(server).FirstOrDefault();
    }

    public static string? GetHost(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        value = value.Trim();
        if (IPAddress.TryParse(value.Trim('[', ']'), out var address))
            return address.ToString();
        if (Uri.TryCreate(value.Contains("://", StringComparison.Ordinal) ? value : $"tcp://{value}", UriKind.Absolute, out var uri) &&
            !string.IsNullOrEmpty(uri.Host))
            return ProxyUri.HostName(uri);
        return null;
    }

    private static int? GetUriPort(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (Uri.TryCreate(value.Contains("://", StringComparison.Ordinal) ? value : $"tcp://{value}", UriKind.Absolute, out var uri) &&
            uri.Port is > 0 and <= 65535)
            return uri.Port;
        return null;
    }

    private static int? Number(JsonNode? value)
    {
        if (value is not JsonValue scalar)
            return null;
        if (scalar.TryGetValue<int>(out var number))
            return ValidPort(number);
        return scalar.TryGetValue<string>(out var text) && int.TryParse(text, out number) ? ValidPort(number) : null;
    }

    private static int? ValidPort(int port) => port is >= 1 and <= 65535 ? port : null;

    private static int? GetFirstRangePort(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var first = value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(first))
            return null;
        var separator = first.IndexOfAny(['-', ':']);
        if (separator >= 0)
            first = first[..separator].Trim();
        return int.TryParse(first, out var port) ? ValidPort(port) : null;
    }

    private static int? EndpointDefaultPort(Server server)
    {
        return server.ConfigType switch
        {
            EConfigType.OpenVPN => 1194,
            EConfigType.OpenConnect => 443,
            EConfigType.WireGuard => 51820,
            _ => null
        };
    }

    private static string? Text(JsonNode? value)
    {
        return value is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;
    }
}
