using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Netch;
using Netch.Enums;
using Netch.JsonConverter;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;
using Serilog;
using Serilog.Core;
using Serilog.Events;

internal static class Program
{
    private const string SamplePassword = "fixture-only:@+#%2F=雪";
    private const string SampleRemark = "Synthetic # node / 雪";

    private static int Main()
    {
        (string Name, Action Check)[] checks =
        [
            ("Reflection-based server registration", Registration),
            ("Snell 6 native link", Snell),
            ("OpenVPN native link", OpenVpn),
            ("OpenConnect native link", OpenConnect),
            ("WireGuard multi-peer native links", WireGuardMultiPeer),
            ("WireGuard single-peer protocol URI", WireGuardSinglePeer),
            ("Old Netch links", LegacyNetch),
            ("Native-only endpoint links", NativeOnlyEndpoints),
            ("Clash proxy field preservation", ClashProxies),
            ("Clash invalid nodes and document limits", ClashValidation),
            ("Subscription parser and diagnostic redaction", SubscriptionParser)
        ];

        var failures = 0;
        foreach (var (name, check) in checks)
        {
            try
            {
                check();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"FAIL {name}: {e}");
                failures++;
            }
        }
        Console.WriteLine($"Passed {checks.Length - failures}/{checks.Length} share regression groups.");
        return failures == 0 ? 0 : 1;
    }

    private static void Registration()
    {
        foreach (var type in Enum.GetValues<EConfigType>())
        {
            var util = ServerHelper.GetUtilByTypeName(type.ToString().ToLowerInvariant());
            Check(util.GetType().Assembly == typeof(Server).Assembly && util.GetType().IsPublic,
                $"{type}: expected a public utility from the real Netch assembly.");
            Check(Activator.CreateInstance(util.ServerType) is Server server && server.ConfigType == type,
                $"{type}: the discovered utility has the wrong server model.");
            foreach (var scheme in util.UriScheme)
                Check(ReferenceEquals(util, ServerHelper.GetUtilByUriScheme(scheme.ToUpperInvariant())),
                    $"{type}: expected a single case-insensitive registration for {scheme}.");
        }

        Check(ServerHelper.GetUtilByTypeName("Snell") is SnellUtil, "Snell utility not registered.");
        Check(ServerHelper.GetUtilByTypeName("OpenVPN") is OpenVPNUtil, "OpenVPN utility not registered.");
        Check(ServerHelper.GetUtilByTypeName("OpenConnect") is OpenConnectUtil, "OpenConnect utility not registered.");
        Check(ServerHelper.GetUtilByUriScheme("wireguard") is WireGuardUtil, "WireGuard scheme not registered.");
        Check(ReferenceEquals(ServerHelper.GetUtilByTypeName("Socks5"), ServerHelper.GetUtilByTypeName("SOCKS")),
            "Legacy Socks5 alias must dispatch to SOCKS.");
    }

    private static void Snell()
    {
        var original = new SnellServer
        {
            Address = "snell.example.invalid",
            Port = 1443,
            Remarks = SampleRemark,
            Password = SamplePassword,
            Version = 6,
            UserKey = "fixture-user-key+/=",
            ObfsMode = "tls",
            ObfsHost = "obfs.example.invalid",
            Reuse = true,
            Mode = "tcp"
        };
        var imported = NativeRoundTrip(original);
        Check(imported.Core == ECoreType.Auto, "Snell Auto core selection must not change on export.");
        Check(imported.Version == 6 && imported.UserKey == original.UserKey && imported.ObfsMode == original.ObfsMode &&
              imported.ObfsHost == original.ObfsHost && imported.Reuse && imported.Mode == original.Mode,
            "Snell 6 protocol-specific properties were lost.");
    }

    private static void OpenVpn()
    {
        var original = new OpenVPNServer
        {
            Address = "openvpn.example.invalid",
            Port = 1194,
            Username = "fixture-user:@",
            Password = SamplePassword,
            Remarks = SampleRemark,
            Extra = """
                {"server":"compat.example.invalid","tls":{"certificate_authority":["fixture-CA\nsecond line"]}}
                """,
            SingboxOptions = new CoreProfileOptions
            {
                Endpoint = Object("""
                    {"servers":[{"server":"one.example.invalid","server_port":1194},
                                {"server":"two.example.invalid","server_port":443}],"system":false}
                    """),
                Tls = Object("""{"peer_fingerprint":["fixture-pin"]}""")
            }
        };
        var imported = NativeRoundTrip(original);
        Check(imported.Core == ECoreType.Auto && imported.Extra == original.Extra, "OpenVPN legacy endpoint JSON or Auto core was lost.");
        Check(JsonNode.DeepEquals(original.SingboxOptions.Endpoint, imported.SingboxOptions.Endpoint) &&
              JsonNode.DeepEquals(original.SingboxOptions.Tls, imported.SingboxOptions.Tls),
            "OpenVPN native endpoint server list or TLS options were lost.");
    }

    private static void OpenConnect()
    {
        var original = new OpenConnectServer
        {
            Address = "https://openconnect.example.invalid/group%2Ftest",
            Port = 443,
            Core = ECoreType.Singbox,
            Username = "fixture-user:@",
            Password = SamplePassword,
            Remarks = SampleRemark,
            Cert = "fixture certificate\nsecond line",
            SingboxOptions = new CoreProfileOptions
            {
                Endpoint = Object("""{"server":"https://oc.example.invalid/fixture-group","protocol":"anyconnect","user_agent":"Fixture/1.0"}""")
            }
        };
        var imported = NativeRoundTrip(original);
        Check(imported.Core == original.Core && imported.Cert == original.Cert, "OpenConnect explicit core or trust material was lost.");
        Check(JsonNode.DeepEquals(original.SingboxOptions.Endpoint, imported.SingboxOptions.Endpoint),
            "OpenConnect native options were lost.");
    }

    private static void WireGuardMultiPeer()
    {
        // Core.Auto must use the native envelope because the flat wireguard URI has no peer array.
        var xray = new WireGuardServer
        {
            Address = "first-peer.example.invalid",
            Port = 51820,
            Remarks = SampleRemark,
            Password = SamplePassword,
            XrayOptions = new CoreProfileOptions
            {
                Outbound = Object("""
                    {"peers":[{"endpoint":"first-peer.example.invalid:51820","publicKey":"fixture-first+="},
                              {"endpoint":"[2001:db8::2]:51821","publicKey":"fixture-second/=","allowedIPs":["192.0.2.0/24","2001:db8::/32"]}]}
                    """)
            }
        };
        var xrayImported = NativeRoundTrip(xray);
        Check(xrayImported.Core == ECoreType.Auto && JsonNode.DeepEquals(xray.XrayOptions.Outbound, xrayImported.XrayOptions.Outbound),
            "Xray WireGuard peer list or Auto core was lost.");

        var singbox = new WireGuardServer
        {
            Address = "first-peer.example.invalid",
            Port = 51820,
            Core = ECoreType.Singbox,
            Remarks = SampleRemark,
            Password = SamplePassword,
            ProtoExtra = new ProtocolExtraItem { WgInterfaceAddress = "192.0.2.10/32,2001:db8::10/128", WgMtu = 1400 },
            SingboxOptions = new CoreProfileOptions
            {
                Endpoint = Object("""
                    {"peers":[{"address":"first-peer.example.invalid","port":51820,"public_key":"fixture-first+=","allowed_ips":["192.0.2.0/24"]},
                              {"address":"2001:db8::2","port":51821,"public_key":"fixture-second/=","pre_shared_key":"fixture-psk+=","allowed_ips":["2001:db8::/32"]}]}
                    """)
            }
        };
        var singboxImported = NativeRoundTrip(singbox);
        Check(singboxImported.Core == ECoreType.Singbox && singboxImported.ProtoExtra == singbox.ProtoExtra &&
              JsonNode.DeepEquals(singbox.SingboxOptions.Endpoint, singboxImported.SingboxOptions.Endpoint),
            "sing-box WireGuard peer list, basic fields, or explicit core was lost.");
    }

    private static void WireGuardSinglePeer()
    {
        var original = new WireGuardServer
        {
            Address = "2001:db8::2",
            Port = 51820,
            Remarks = SampleRemark,
            Password = SamplePassword,
            ProtoExtra = new ProtocolExtraItem
            {
                WgPublicKey = "fixture+/%2F=",
                WgPresharedKey = "fixture+/&%2B=",
                WgReserved = "1,2,255",
                WgInterfaceAddress = "192.0.2.4/32,2001:db8::4/128",
                WgMtu = 1380
            }
        };
        var link = ShareLink.GetShareLink(original);
        Check(link.StartsWith("wireguard://", StringComparison.OrdinalIgnoreCase), "Basic WireGuard should still export a protocol URI.");
        var imported = Import<WireGuardServer>(link);
        CheckCommon(original, imported);
        Check(imported.ProtoExtra == original.ProtoExtra, "WireGuard URI parameters were lost or decoded more than once.");
    }

    private static void LegacyNetch()
    {
        // The old pre-ConfigType format used Type, Hostname and singular Remark.
        var socks = Import<SocksServer>(Envelope("""
            {"Type":"SOCKS","Hostname":"legacy.example.invalid","Port":1080,"Remark":"Legacy SOCKS",
             "Username":"fixture-user","Password":"fixture-pass"}
            """));
        Check(socks.Address == "legacy.example.invalid" && socks.Port == 1080 && socks.Remarks == "Legacy SOCKS" &&
              socks.Username == "fixture-user" && socks.Password == "fixture-pass",
            "Historical Type/Hostname/Remark profile lost its connection fields.");

        var wg = Import<WireGuardServer>(Envelope("""
            {"Type":"WireGuard","Hostname":"old-peer.example.invalid","Port":"51820","Remark":"Legacy WireGuard",
             "PrivateKey":"fixture-private","PeerPublicKey":"fixture-peer","PreSharedKey":"fixture-psk",
             "LocalAddresses":"192.0.2.2/32","MTU":"1420"}
            """));
        Check(wg.Port == 51820 && wg.Password == "fixture-private" && wg.ProtoExtra.WgPublicKey == "fixture-peer" &&
              wg.ProtoExtra.WgPresharedKey == "fixture-psk" && wg.ProtoExtra.WgInterfaceAddress == "192.0.2.2/32" &&
              wg.ProtoExtra.WgMtu == 1420, "Historical WireGuard key and interface fields were lost.");

        var transitional = Import<WireGuardServer>(Envelope("""
            {"ConfigType":"WireGuard","Hostname":"transitional.example.invalid","Port":"51820","Remarks":"Transitional",
             "PublicKey":"fixture-migrated-key","Password":"fixture-private","Core":"Xray","ProtoExtra":null,
             "XrayOptions":null,"SingboxOptions":null}
            """, "nEtCh://"));
        Check(transitional.Address == "transitional.example.invalid" && transitional.Port == 51820 &&
              transitional.ProtoExtra.WgPublicKey == "fixture-migrated-key" && transitional.Core == ECoreType.Xray &&
              transitional.XrayOptions != null && transitional.SingboxOptions != null,
            "Transitional Netch link not correctly normalized.");

        var numeric = Import<SocksServer>(Envelope("""
            {"ConfigType":2,"Address":"modern.example.invalid","Hostname":"stale.example.invalid","Port":3128}
            """));
        Check(numeric.Address == "modern.example.invalid" && numeric.Port == 3128,
            "Numeric ConfigType or modern Address precedence was lost.");

        var modern = Import<WireGuardServer>(Envelope("""
            {"Type":"SOCKS","ConfigType":"WireGuard","Address":"modern-peer.example.invalid","Hostname":"stale-peer.example.invalid",
             "Port":"51821","Remark":"Stale remark","Remarks":"Modern remark","PrivateKey":"stale-private","Password":"modern-private",
             "PeerPublicKey":"stale-peer-key","PublicKey":"modern-peer-key","PreSharedKey":"stale-psk","LocalAddresses":"192.0.2.1/32","MTU":"1420",
             "ProtoExtra":{"WgPublicKey":"modern-proto-peer-key","WgPresharedKey":"modern-proto-psk","WgInterfaceAddress":"192.0.2.20/32","WgMtu":1360}}
            """));
        Check(modern.Address == "modern-peer.example.invalid" && modern.Port == 51821 && modern.Remarks == "Modern remark" &&
              modern.Password == "modern-private" && modern.ProtoExtra.WgPublicKey == "modern-proto-peer-key" &&
              modern.ProtoExtra.WgPresharedKey == "modern-proto-psk" && modern.ProtoExtra.WgInterfaceAddress == "192.0.2.20/32" &&
              modern.ProtoExtra.WgMtu == 1360,
            "Modern common or nested WireGuard fields must take precedence over flat legacy aliases.");

        var converterOptions = Global.NewCustomJsonSerializerOptions();
        converterOptions.Converters.Add(new ServerConverterWithTypeDiscriminator());
        var converterLegacy = JsonSerializer.Deserialize<Server>("""
            {"type":"SOCKS","Hostname":"converter.example.invalid","Port":1081,"Remark":"Converter legacy"}
            """, converterOptions);
        Check(converterLegacy is SocksServer converterSocks && converterSocks.Port == 1081,
            "The polymorphic server converter must accept the historical Type discriminator.");
        var converterModern = JsonSerializer.Deserialize<Server>("""
            {"Type":"SOCKS","ConfigType":"HTTP","Port":1082}
            """, converterOptions);
        Check(converterModern is HttpServer && converterModern.Port == 1082,
            "The polymorphic server converter must prefer the modern ConfigType discriminator.");
    }

    private static void NativeOnlyEndpoints()
    {
        var openVpn = Import<OpenVPNServer>(Envelope("""
            {"ConfigType":"OpenVPN","Core":"Singbox","SingboxOptions":{"Endpoint":
             {"server":"vpn-native.example.invalid","server_port":1194,"tls":{"peer_fingerprint":["fixture-peer-pin"]}}}}
            """));
        Check(string.IsNullOrEmpty(openVpn.Address) && openVpn.Port == 0,
            "A native-only OpenVPN import must not require or invent legacy Address/Port.");
        Check(JsonNode.DeepEquals(openVpn.SingboxOptions.Endpoint, Object("""
                  {"server":"vpn-native.example.invalid","server_port":1194,"tls":{"peer_fingerprint":["fixture-peer-pin"]}}
                  """)),
            "A native-only OpenVPN endpoint must retain its endpoint options.");


        var openConnect = Import<OpenConnectServer>(Envelope("""
            {"ConfigType":"OpenConnect","SingboxOptions":{"Endpoint":{"server":"https://oc-native.example.invalid/group"}}}
            """));
        Check(string.IsNullOrEmpty(openConnect.Address) && openConnect.Port == 0 &&
              openConnect.SingboxOptions.Endpoint?["server"]?.GetValue<string>() == "https://oc-native.example.invalid/group",
            "A valid OpenConnect endpoint without legacy Address/Port must be importable without loss.");

        var singboxWireGuard = Import<WireGuardServer>(Envelope("""
            {"ConfigType":"WireGuard","Core":"Singbox","SingboxOptions":{"Endpoint":
             {"private_key":"fixture-wg-private","address":["192.0.2.20/32"],"peers":[
              {"address":"wg-sb-native.example.invalid","port":51821,"public_key":"fixture-wg-peer","allowed_ips":["0.0.0.0/0"]}]}}}
            """));
        Check(string.IsNullOrEmpty(singboxWireGuard.Address) && singboxWireGuard.Port == 0 &&
              singboxWireGuard.SingboxOptions.Endpoint?["peers"] is JsonArray { Count: 1 },
            "A valid sing-box WireGuard peer endpoint without legacy Address/Port must be importable.");

        var xrayWireGuard = Import<WireGuardServer>(Envelope("""
            {"ConfigType":"WireGuard","Core":"Xray","XrayOptions":{"Outbound":{"protocol":"wireguard","settings":
             {"secretKey":"fixture-xray-private","address":["192.0.2.21/32"],"peers":[
              {"publicKey":"fixture-xray-peer","endpoint":"wg-xray-native.example.invalid:51822"}]}}}}
            """));
        Check(string.IsNullOrEmpty(xrayWireGuard.Address) && xrayWireGuard.Port == 0 &&
              xrayWireGuard.XrayOptions.Outbound?["settings"]?["peers"] is JsonArray { Count: 1 },
            "A valid multi-peer Xray WireGuard profile without legacy Address/Port must be importable.");

        Check(ShareLink.ParseText(Envelope("""
            {"ConfigType":"OpenConnect","SingboxOptions":{"Endpoint":{"server":"https://"}}}
            """ )).Count == 0,
            "An invalid native endpoint must not be accepted solely because its Address/Port are absent.");
    }

    private static void ClashProxies()
    {
        const string yaml = """
            defaults: &defaults
              type: ss
              server: defaults.example.invalid
              port: 443
              cipher: aes-128-gcm
              password: 000123
              plugin: v2ray-plugin
              plugin-opts:
                mode: websocket
                path: '/fixture#path?token=%2F+雪'
                tls: true
                headers:
                  X-Fixture: true
              fixture-extension: [1, false, '001']
            mode: global
            listeners: [{name: ignored-listener, type: mixed, port: 7890}]
            rules: [MATCH,REJECT]
            proxy-groups: [{name: ignored-group, type: select, proxies: [first, second]}]
            proxy-providers:
              ignored: {type: http, url: 'http://127.0.0.1:1/never-fetch'}
            proxies:
              - <<: *defaults
                name: 'first # 雪'
                server: first.example.invalid
                udp: false
              - name: second
                server: second.example.invalid
                <<: *defaults
              - name: auth-scalars
                type: socks5
                server: socks.example.invalid
                port: 1080
                username: 0007
                password: false
            """;
        var expected = Object("""
            {"proxies":[
              {"name":"first # 雪","type":"ss","server":"first.example.invalid","port":443,"cipher":"aes-128-gcm",
               "password":"000123","plugin":"v2ray-plugin","udp":false,
               "plugin-opts":{"mode":"websocket","path":"/fixture#path?token=%2F+雪","tls":true,"headers":{"X-Fixture":"true"}},
               "fixture-extension":[1,false,"001"]},
              {"name":"second","type":"ss","server":"second.example.invalid","port":443,"cipher":"aes-128-gcm",
               "password":"000123","plugin":"v2ray-plugin",
               "plugin-opts":{"mode":"websocket","path":"/fixture#path?token=%2F+雪","tls":true,"headers":{"X-Fixture":"true"}},
               "fixture-extension":[1,false,"001"]},
              {"name":"auth-scalars","type":"socks5","server":"socks.example.invalid","port":1080,"username":"0007","password":"false"}
            ]}
            """);
        foreach (var body in new[] { "\uFEFF  \r\n# fixture\r\n" + yaml, expected.ToJsonString() })
        {
            Check(ClashSubscriptionParser.TryParse(body, out var nodes, out var summary) && nodes.Count == 3 &&
                  summary.ProxyCount == 3 && summary.RejectedProxyCount == 0 && !summary.InvalidDocument,
                "A YAML or JSON proxies sequence did not import its independent nodes.");
            var proxies = expected["proxies"]!.AsArray();
            for (var index = 0; index < nodes.Count; index++)
            {
                var node = nodes[index];
                Check((index < 2 ? node is ShadowsocksServer : node is SocksServer) && JsonNode.DeepEquals(node.ClashProxy, proxies[index]) &&
                      node.Remarks == proxies[index]!["name"]!.GetValue<string>() &&
                      node.Address == proxies[index]!["server"]!.GetValue<string>() &&
                      node.Port == proxies[index]!["port"]!.GetValue<int>() && node.Group == Netch.Constants.DefaultGroup,
                    "A proxy lost its fields, typed values, or synchronized connection details.");
            }
            var first = nodes[0];
            var roundTrip = Import<ShadowsocksServer>(ShareLink.GetShareLink(first));
            Check(JsonNode.DeepEquals(first.ClashProxy, roundTrip.ClashProxy), "A share envelope lost the imported protocol's Mihomo options.");
            first.ClashProxy!["plugin-opts"]!["headers"]!["X-Fixture"] = "changed";
            Check(nodes[1].ClashProxy!["plugin-opts"]!["headers"]!["X-Fixture"]!.GetValue<string>() == "true",
                "Aliases must produce independent per-node options.");
        }
        Check(ClashSubscriptionParser.TryParse("{proxies: [{name: flow, type: socks5, server: flow.example.invalid, port: 1080, password: 00123}]}",
                  out var flow, out var flowSummary) && flow.Count == 1 && !flowSummary.InvalidDocument &&
              flow[0] is SocksServer { Password: "00123" },
            "Flow-style YAML was confused with JSON or coerced a credential.");
        const string peerOnly = """
            {"proxies":[{"name":"peer-only","type":"wireguard","private-key":"fixture-private","ip":"192.0.2.1",
              "peers":[{"server":"one.example.invalid","port":51820,"public-key":"fixture-one","allowed-ips":["192.0.2.0/24"]},
                       {"server":"2001:db8::2","port":51821,"public-key":"fixture-two","reserved":[1,2,3]}]}]}
            """;
        Check(ClashSubscriptionParser.TryParse(peerOnly, out var peerNodes, out var peerSummary) && peerNodes.Count == 1 &&
              !peerSummary.InvalidDocument && JsonNode.DeepEquals(((MihomoServer)peerNodes[0]).Proxy, Object(peerOnly)["proxies"]![0]),
            "A native multi-peer proxy must retain all peers without requiring a flat server and port.");
        var peerOnlyServer = (MihomoServer)peerNodes[0];
        var peerOnlyRoundTrip = NativeRoundTrip(peerOnlyServer);
        Check(string.IsNullOrEmpty(peerOnlyRoundTrip.Address) && peerOnlyRoundTrip.Port == 0 &&
              JsonNode.DeepEquals(peerOnlyServer.Proxy, peerOnlyRoundTrip.Proxy),
            "A peer-only WireGuard Netch share must remain importable without inventing a flat endpoint or losing peer options.");
        const string optionalPort = """
            proxies:
              - {name: openvpn-default, type: openvpn, server: vpn.example.invalid, ca: fixture-ca}
              - {name: range-only, type: mieru, server: range.example.invalid, port-range: 443, username: fixture, password: 00123}
            """;
        Check(ClashSubscriptionParser.TryParse(optionalPort, out var optionalNodes, out _) && optionalNodes.Count == 2 &&
              optionalNodes[0].Port == 1194 && !((MihomoServer)optionalNodes[0]).Proxy.ContainsKey("port") &&
              ((MihomoServer)optionalNodes[1]).Proxy["port-range"]!.GetValue<string>() == "443",
            "Native endpoint defaults and string port ranges must follow MihomoProxySupport without inventing proxy fields.");
        Check(!ClashSubscriptionParser.TryParse("socks5://test:fixture@uri.example.invalid:1080", out _, out _) &&
              !ClashSubscriptionParser.TryParse("invalid scheme fixture://data\nunknown://data\nNetch://?fixture", out _, out _) &&
              !ClashSubscriptionParser.TryParse(ShareLink.URLSafeBase64Encode("http://uri.example.invalid:8080"), out _, out _),
            "The Clash branch must leave ordinary URI and Base64 subscriptions to ShareLink.");
    }

    private static void ClashValidation()
    {
        const string valid = """{"name":"valid","type":"socks5","server":"valid.example.invalid","port":1080}""";
        var mixed = """
            {"proxies":[null,
              {"name":"unsupported","type":"fixture-unsupported","server":"fixture.example.invalid","port":443},
              {"name":"bad-port","type":"socks5","server":"fixture.example.invalid","port":65536},
            """ + valid + "]}";
        Check(ClashSubscriptionParser.TryParse(mixed, out var accepted, out var summary) && accepted.Count == 1 &&
              summary.ProxyCount == 4 && summary.RejectedProxyCount == 3 && summary.UnsupportedProxyCount == 1 && !summary.InvalidDocument,
            "Invalid or unsupported proxy entries must not discard a later valid entry.");
        var unbuildable = """
            {"proxies":[
              {"name":"missing-ca","type":"openvpn","server":"vpn.example.invalid"},
              {"name":"invalid-host","type":"socks5","server":"http://","port":1080},
            """ + valid + "]}";
        Check(ClashSubscriptionParser.TryParse(unbuildable, out var usable, out var buildSummary) && usable.Count == 1 &&
              buildSummary.ProxyCount == 3 && buildSummary.RejectedProxyCount == 2 && !buildSummary.InvalidDocument,
            "Import must apply the runtime proxy builder's endpoint and mandatory-option checks before accepting a node.");

        foreach (var body in new[]
                 {
                     "mode: global\nrules: |\n  http://ignored.example.invalid:8080\nproxy-groups: []",
                     "{\"listeners\":[" + valid + "],\"proxy-providers\":{\"ignored\":{\"url\":\"https://ignored.example.invalid\"}}}",
                     "proxies: []\nproxy-groups: [{name: ignored, type: select, proxies: []}]"
                 })
            Check(ClashSubscriptionParser.TryParse(body, out var nodes, out var empty) && nodes.Count == 0 && !empty.InvalidDocument,
                "Only the root proxies sequence may contribute nodes.");

        var validDocument = "{\"proxies\":[" + valid + "]}";
        var excessiveAliases = "shared: &shared fixture\nignored: [" +
                               string.Join(",", Enumerable.Repeat("*shared", ClashSubscriptionParser.MaxAliases + 1)) + "]\nproxies: []";
        var expansion = new StringBuilder("n0: &n0 [fixture]\n");
        for (var index = 1; index <= 16; index++)
            expansion.Append($"n{index}: &n{index} [*n{index - 1}, *n{index - 1}]\n");
        expansion.Append("proxies: []");
        foreach (var body in new[]
                 {
                     "proxies: [",
                     "proxies: []\nproxies: []",
                     "{\"proxies\":[" + valid + "],\"proxies\":[]}",
                     "{\"proxies\":[" + valid + "],\"ignored\":{\"duplicate\":1,\"duplicate\":2}}",
                     "proxies: {name: invalid-shape}",
                     "[" + valid + "]",
                     validDocument + "\n---\nproxies: []",
                     "proxies: []\nignored: !fixture-custom-tag secret",
                     "ignored: &cycle [*cycle]\nproxies: []",
                     excessiveAliases,
                     expansion.ToString(),
                     "{\"proxies\":[" + valid + "],\"ignored\":" + new string('[', ClashSubscriptionParser.MaxDepth) +
                         "0" + new string(']', ClashSubscriptionParser.MaxDepth) + "}",
                     validDocument + new string(' ', ClashSubscriptionParser.MaxDocumentCharacters),
                     "{\"proxies\":[" + string.Join(",", Enumerable.Repeat("{}", ClashSubscriptionParser.MaxProxies + 1)) + "]}"
                 })
            Check(ClashSubscriptionParser.TryParse(body, out var nodes, out var invalid) && nodes.Count == 0 && invalid.InvalidDocument,
                "An invalid or excessive structured document must be rejected without falling back to URI lines.");
    }

    private static void SubscriptionParser()
    {
        const string sentinel = "fixture-not-for-logs";
        var capture = new CaptureSink();
        var previous = Log.Logger;
        using var logger = new LoggerConfiguration().WriteTo.Sink(capture).CreateLogger();
        Log.Logger = logger;
        try
        {
            var invalid = new[]
            {
                "Netch://%%%" + sentinel,
                Envelope("[\"" + sentinel + "\"]"),
                Envelope("""{"ConfigType":"Unknown","Address":"unknown.example.invalid","Port":443}"""),
                Envelope("""{"ConfigType":2,"Address":"invalid.example.invalid","Port":65536}"""),
                $"wireguard://{sentinel}@missing-port.example.invalid",
                $"unregistered://{sentinel}@unsupported.example.invalid:443",
                "vmess://e30=" // Empty JSON object is not a VMess profile.
            };
            var valid = $"https://test:{sentinel}@proxy.example.invalid:8443#valid%20fixture";
            var mixed = string.Join("\r\n", new[] { "\uFEFF  proxies:", "# comment" }.Concat(invalid).Append(valid));
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(mixed)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var wrapped = "\uFEFF " + string.Join("\r\n\t", encoded.Chunk(41).Select(chunk => new string(chunk)));
            foreach (var (body, base64) in new[] { (mixed, false), (wrapped, true) })
            {
                var servers = ShareLink.ParseText(body);
                Check(servers.Count == 1 && servers[0] is HttpServer proxy && proxy.Address == "proxy.example.invalid" &&
                      proxy.Port == 8443 && proxy.Password == sentinel && proxy.Remarks == "valid fixture",
                    "Malformed lines must not become nodes or drop a later valid node.");
                AssertSummary(capture.Events.Last(), "Clash YAML-like", base64, 2, invalid.Length);
            }

            foreach (var (body, kind) in new[]
                     {
                         ($"<!doctype html><p>{sentinel}</p>", "Markup-like"),
                         ($"{{\"message\":\"{sentinel}\"}}", "JSON-like")
                     })
            {
                Check(ShareLink.ParseText(body).Count == 0, "An error document must produce no replacement subscription nodes.");
                AssertSummary(capture.Events.Last(), kind, false, 1, 0);
            }

            Check(capture.Events.All(e => e.Exception == null && !e.RenderMessage().Contains(sentinel, StringComparison.Ordinal) &&
                e.Properties.Values.All(value => !value.ToString().Contains(sentinel, StringComparison.Ordinal))),
                "Parser diagnostics contained input or an exception.");
        }
        finally
        {
            Log.Logger = previous;
        }
    }

    private static void AssertSummary(LogEvent log, string kind, bool base64, int nonLinks, int rejected)
    {
        object? Value(string key) => log.Properties.TryGetValue(key, out var value) && value is ScalarValue scalar ? scalar.Value : null;
        Check(Equals(Value("InputKind"), kind) && Equals(Value("Base64Decoded"), base64) &&
              Equals(Value("NonLinkCount"), nonLinks) && Equals(Value("RejectedLinkCount"), rejected),
            "Parser diagnostic counts or input classification were incorrect.");
    }

    private sealed class CaptureSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    private static T NativeRoundTrip<T>(T original) where T : Server
    {
        var link = ShareLink.GetShareLink(original);
        Check(link.StartsWith("Netch://", StringComparison.Ordinal), "Expected a Netch envelope instead of a lossy protocol URI.");
        var imported = Import<T>(link);
        CheckCommon(original, imported);
        return imported;
    }

    private static void CheckCommon(Server original, Server imported)
    {
        Check(imported.ConfigType == original.ConfigType && imported.Address == original.Address && imported.Port == original.Port &&
              imported.Username == original.Username && imported.Password == original.Password && imported.Remarks == original.Remarks,
            "Common server fields did not survive import.");
    }

    private static T Import<T>(string link) where T : Server
    {
        var nodes = ShareLink.ParseText(link);
        if (nodes.Count == 1 && nodes[0] is T server)
            return server;
        throw new InvalidOperationException($"Expected one {typeof(T).Name}; got {nodes.Count} node(s).");
    }

    private static JsonObject Object(string json) => JsonNode.Parse(json)!.AsObject();
    private static string Envelope(string json, string scheme = "Netch://") => scheme + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
