using System.Globalization;
using System.Text.Json.Nodes;
using Netch.Enums;
using Netch.Models;
using Netch.Servers;

namespace Netch.Utils;

internal static class ClashNodeConverter
{
    internal static Server? ToTypedNode(JsonObject proxy)
    {
        string? Text(string key) => Scalar(proxy[key]);
        var address = Text("server");
        var port = MihomoProxySupport.GetPort(proxy);
        if (string.IsNullOrWhiteSpace(address) || port is not (>= 1 and <= 65535))
            return null;

        var type = Text("type");
        var obfsOptions = proxy["obfs-opts"] as JsonObject;
        Server? server = type switch
        {
            "ss" => new ShadowsocksServer(),
            "ssr" => new ShadowsocksRServer
            {
                EncryptMethod = Text("cipher") ?? "aes-128-cfb",
                Protocol = Text("protocol") ?? "origin",
                ProtocolParam = Text("protocol-param") ?? "",
                OBFS = Text("obfs") ?? "plain",
                OBFSParam = Text("obfs-param") ?? "",
                UdpEnabled = Flag(proxy["udp"]) ?? false
            },
            "socks5" => new SocksServer(),
            "http" => new HttpServer(),
            "vmess" => new VMessServer(),
            "vless" => new VLESSServer(),
            "trojan" => new TrojanServer(),
            "anytls" => new AnytlsServer(),
            "hysteria2" => new Hysteria2Server(),
            "tuic" => new TUICServer(),
            "wireguard" when proxy["peers"] == null => new WireGuardServer(),
            "snell" => new SnellServer
            {
                Version = Integer(proxy["version"]) ?? 4,
                UserKey = Text("userkey") ?? "",
                Reuse = Flag(proxy["reuse"]) ?? false,
                ObfsMode = Scalar(obfsOptions?["mode"]) ?? "",
                ObfsHost = Scalar(obfsOptions?["host"]) ?? ""
            },
            _ => null
        };
        if (server == null)
            return null;

        server.Remarks = Text("name") ?? "";
        server.Address = address;
        server.Port = port.Value;
        server.Username = (type == "tuic" ? Text("uuid") : Text("username")) ?? "";
        server.Password = type switch
        {
            "vmess" or "vless" => Text("uuid") ?? "",
            "wireguard" => Text("private-key") ?? "",
            "snell" => Text("psk") ?? "",
            _ => Text("password") ?? ""
        };

        var extra = server.ProtoExtra;
        extra.SsMethod = type == "ss" ? Text("cipher") : null;
        extra.AlterId = Integer(proxy["alterId"] ?? proxy["alter-id"]);
        extra.VmessSecurity = type == "vmess" ? Text("cipher") : null;
        extra.Flow = Text("flow");
        extra.VlessEncryption = Text("encryption");
        if (type == "wireguard")
        {
            extra.WgPublicKey = Text("public-key");
            extra.WgPresharedKey = Text("pre-shared-key") ?? Text("preshared-key");
            extra.WgInterfaceAddress = string.Join(",", new[] { Text("ip"), Text("ipv6") }.Where(value => !string.IsNullOrWhiteSpace(value)));
            extra.WgReserved = Values(proxy["reserved"]);
            extra.WgMtu = Integer(proxy["mtu"]);
        }
        if (type == "hysteria2")
        {
            extra.Ports = Text("ports");
            extra.HopInterval = Text("hop-interval");
            extra.UpMbps = Speed(Text("up"));
            extra.DownMbps = Speed(Text("down"));
            extra.SalamanderPass = Text("obfs-password");
        }
        if (type == "tuic")
            server.HeaderType = Text("congestion-controller") ?? "";

        var reality = proxy["reality-opts"] as JsonObject;
        server.StreamSecurity = reality != null ? Constants.StreamSecurityReality
            : Flag(proxy["tls"]) == true || type is "trojan" or "anytls" or "hysteria2" or "tuic"
                ? Constants.StreamSecurity : "";
        server.Sni = Text("servername") ?? Text("sni") ?? "";
        server.AllowInsecure = Flag(proxy["skip-cert-verify"]);
        server.Alpn = Values(proxy["alpn"]);
        server.Fingerprint = Text("client-fingerprint") ?? "";
        server.CertSha = Text("fingerprint") ?? "";
        server.PublicKey = Scalar(reality?["public-key"]) ?? "";
        server.ShortId = Scalar(reality?["short-id"]) ?? "";

        if (type is "vmess" or "vless" or "trojan")
        {
            var network = Text("network") ?? "tcp";
            var options = proxy[$"{network}-opts"] as JsonObject;
            var headers = options?["headers"] as JsonObject;
            if (network == "ws" && Flag(options?["v2ray-http-upgrade"]) == true)
                network = "httpupgrade";
            server.Network = network;
            server.Path = Values(network == "grpc" ? options?["grpc-service-name"] : options?["path"]);
            server.RequestHost = Values(options?["host"] ?? headers?.FirstOrDefault(
                pair => pair.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)).Value);
            server.HeaderType = network == "http" ? Constants.TcpHeaderHttp : Scalar(options?["grpc-mode"]) ?? "";
        }
        if (type == "ss" && proxy["plugin-opts"] is JsonObject plugin)
        {
            var pluginName = Text("plugin");
            var host = Scalar(plugin["host"]) ?? "";
            var mode = Scalar(plugin["mode"]);
            if (pluginName is "obfs" or "obfs-local" or "simple-obfs" && mode == "http")
            {
                server.Network = "tcp";
                server.HeaderType = Constants.TcpHeaderHttp;
                server.RequestHost = host;
            }
            else if (pluginName == "v2ray-plugin" && mode is null or "websocket")
            {
                server.Network = "ws";
                server.RequestHost = host;
                server.Path = Scalar(plugin["path"]) ?? "";
                if (Flag(plugin["tls"]) == true)
                {
                    server.StreamSecurity = Constants.StreamSecurity;
                    server.Sni = host;
                }
            }
        }

        server.ClashProxy = proxy.DeepClone().AsObject();
        return server;
    }

    internal static void MigrateSubscriptionNodes(IList<Server> nodes)
    {
        for (var index = 0; index < nodes.Count; index++)
        {
            if (nodes[index] is not MihomoServer old || !old.IsInGroup() || ToTypedNode(old.Proxy) is not { } node)
                continue;
            node.Remarks = old.Remarks;
            node.Group = old.Group;
            node.Core = old.Core;
            node.SubscriptionDns = old.SubscriptionDns;
            node.ClashDnsProfile = old.ClashDnsProfile?.DeepClone().AsObject();
            node.DnsServers = old.DnsServers != null ? new List<string>(old.DnsServers) : null;
            node.TcpKeepAlive = old.TcpKeepAlive;
            node.TcpKeepAliveIdle = old.TcpKeepAliveIdle;
            node.TcpKeepAliveInterval = old.TcpKeepAliveInterval;
            node.Subid = old.Subid;
            node.IsSub = old.IsSub;
            node.ConfigVersion = old.ConfigVersion;
            node.PreSocksPort = old.PreSocksPort;
            node.DisplayLog = old.DisplayLog;
            node.XrayOptions = old.XrayOptions;
            node.SingboxOptions = old.SingboxOptions;
            nodes[index] = node;
        }
    }

    private static string? Scalar(JsonNode? node) => node is JsonValue value
        ? value.TryGetValue<string>(out var text) ? text : value.ToJsonString()
        : null;

    private static string Values(JsonNode? node) => node is JsonArray values
        ? string.Join(",", values.Select(Scalar).Where(value => !string.IsNullOrWhiteSpace(value)))
        : Scalar(node) ?? "";

    private static bool? Flag(JsonNode? node) => bool.TryParse(Scalar(node), out var value) ? value : null;
    private static int? Integer(JsonNode? node) => int.TryParse(Scalar(node), NumberStyles.Integer,
        CultureInfo.InvariantCulture, out var value) ? value : null;
    private static int? Speed(string? text) => int.TryParse(text?.Split(' ', 2)[0], NumberStyles.None,
        CultureInfo.InvariantCulture, out var value) ? value : null;
}
