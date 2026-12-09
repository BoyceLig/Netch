using System.Collections;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Netch;
using Netch.Enums;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;

internal static class Program
{
    private const string TestId = "11111111-1111-4111-8111-111111111111";
    // Deliberately public synthetic bytes, never production key material.
    private const string Key = "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQE=";
    private const string RealityKey = "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQE";
    private static string _sandbox = "";
    private static string _xray = "";
    private static string _singbox = "";
    private static int _checks;
    private static int _coreChecks;
    private static int _failures;
    private static int _cases;

    private static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length != 2 || !File.Exists(Path.Combine(AppContext.BaseDirectory, ".dns-regression-sandbox")))
                throw new InvalidOperationException("Run Tests/DnsRegression/Run.ps1 to prepare an isolated sandbox.");
            _sandbox = AppContext.BaseDirectory;
            _xray = CorePath(args[0], "xray.exe");
            _singbox = CorePath(args[1], "sing-box.exe");
            Directory.SetCurrentDirectory(_sandbox);
            Directory.CreateDirectory(Path.Combine(_sandbox, "cases"));

            Reset();
            await Case("node DNS is used while the global outbound DNS is disabled", async () =>
            {
                using var first = new LocalDns(false, ("node.invalid", "192.0.2.1"));
                using var second = new LocalDns(false, ("node.invalid", "192.0.2.2"));
                Check(!Global.Settings.OutboundDNS_Enabled, "fixture: the global outbound DNS must be off");
                Equal((await DnsUtils.LookupServerAsync("node.invalid", first.Address))?.ToString(), "192.0.2.1", "first resolver answer");
                Equal((await DnsUtils.LookupServerAsync("node.invalid", second.Address))?.ToString(), "192.0.2.2", "second resolver answer for the same name");
                Equal((await DnsUtils.LookupServerAsync("node.invalid", first.Address))?.ToString(), "192.0.2.1", "first resolver answer stays cached per resolver");
                Equal(first.Queries.Count(query => query == "node.invalid"), 2, "A and AAAA are asked once each");
                Equal(second.Queries.Count(query => query == "node.invalid"), 2, "the second resolver is queried separately");
            });
            await Case("legacy lookups keep the global outbound DNS rules", async () =>
            {
                using var resolver = new LocalDns(false, ("legacy.invalid", "192.0.2.7"));
                Global.Settings.OutboundDNS = resolver.Address;
                Global.Settings.OutboundDNS_Enabled = true;
                Equal((await DnsUtils.LookupAsync("legacy.invalid"))?.ToString(), "192.0.2.7", "the global resolver applies while enabled");
                Global.Settings.OutboundDNS_Enabled = false;
                var asked = resolver.Queries.Count;
                var ignored = await DnsUtils.LookupAsync("legacy.invalid", dns: resolver.Address);
                Check(ignored == null || !ignored.Equals(IPAddress.Parse("192.0.2.7")),
                    "an explicit address stays ignored while the global DNS is disabled");
                Equal(resolver.Queries.Count, asked, "a disabled global DNS must not query the resolver");
                Global.Settings.OutboundDNS_Enabled = true;
                Equal((await DnsUtils.LookupAsync("legacy.invalid"))?.ToString(), "192.0.2.7", "re-enabling restores the global resolver");
            });
            await Case("a failing node DNS never falls back to the system resolver", async () =>
            {
                using var silent = new LocalDns(true);
                Equal(await DnsUtils.LookupServerAsync("localhost", silent.Address, timeout: 800), (IPAddress?)null, "an unanswered node DNS reports failure");
                Check(silent.Queries.Contains("localhost"), "the node DNS was queried");
                Check(await DnsUtils.LookupAsync("localhost") != null, "the system resolver answers this name, so the null result proves no fallback");
                try
                {
                    await DnsUtils.ResolveNodeAddressAsync("localhost", silent.Address);
                    Check(false, "an unresolved node address must be reported");
                }
                catch (MessageException)
                {
                    Check(true, "an unresolved node address is reported as a controlled error");
                }
            });
            await Case("address families and IP literals", async () =>
            {
                using var resolver = new LocalDns(false, ("v6.invalid", "2001:db8::1"), ("both.invalid", "192.0.2.20"), ("both.invalid", "2001:db8::20"));
                Equal((await DnsUtils.LookupServerAsync("v6.invalid", resolver.Address, AddressFamily.InterNetworkV6))?.ToString(), "2001:db8::1", "AAAA answer");
                Equal(await DnsUtils.LookupServerAsync("v6.invalid", resolver.Address, AddressFamily.InterNetwork), (IPAddress?)null, "no A record");
                Equal((await DnsUtils.LookupServerAsync("both.invalid", resolver.Address, AddressFamily.InterNetwork))?.ToString(), "192.0.2.20", "A answer");
                Equal((await DnsUtils.LookupServerAsync("both.invalid", resolver.Address, AddressFamily.InterNetworkV6))?.ToString(), "2001:db8::20", "AAAA answer");
                var before = resolver.Queries.Count;
                Equal((await DnsUtils.LookupServerAsync("203.0.113.9", resolver.Address))?.ToString(), "203.0.113.9", "IP literal");
                Equal(resolver.Queries.Count, before, "IP literals must not be queried");
            });
            await Case("subscription DNS applies unless the DNS override is enabled", () =>
            {
                var node = new MihomoServer { SubscriptionDns = " 223.5.5.5 " };
                Equal(node.EffectiveDns, "223.5.5.5", "the subscription DNS is used by default");
                Global.Settings.DnsOverride = true;
                Equal(node.EffectiveDns, (string?)null, "the override ignores the subscription DNS");
                Global.Settings.DnsOverride = false;
                node.SubscriptionDns = " ";
                Equal(node.EffectiveDns, (string?)null, "a blank subscription DNS inherits the global settings");
                node.SubscriptionDns = null;
                Equal(node.EffectiveDns, (string?)null, "a missing subscription DNS inherits the global settings");
                node.DnsServers = ["tls://dns.node.invalid"];
                Equal(node.EffectiveDns, "tls://dns.node.invalid", "a node's own DNS wins over the subscription DNS");
                Check(!new Setting().DnsOverride, "the override is off by default");
                return Task.CompletedTask;
            });
            await Case("Clash root dns preserves supported node resolvers in order", () =>
            {
                const string yaml = """
                    dns:
                      enable: true
                      listen: 0.0.0.0:1053
                      default-nameserver: [223.5.5.5]
                      nameserver: [https://dns.alidns.com/dns-query]
                      proxy-server-nameserver: [system, 'dhcp://en0', quic://dns.example.invalid, 'https://doh.pub/dns-query#h3=true', tls://1.1.1.1]
                    tun: {enable: true}
                    proxies:
                      - {name: a, type: ss, server: a.example.invalid, port: 443, cipher: aes-128-gcm, password: fixture}
                      - {name: b, type: socks5, server: 192.0.2.5, port: 1080}
                    """;
                Check(ClashSubscriptionParser.TryParse(yaml, out var nodes, out var summary) && nodes.Count == 2 && !summary.InvalidDocument, "the subscription did not import");
                Equal(nodes[0].SubscriptionDns, "https://doh.pub/dns-query, tls://1.1.1.1", "supported resolvers retain order without # parameters");
                Equal(nodes[1].SubscriptionDns, (string?)null, "IP literal nodes need no resolver");
                Check(nodes[0] is ShadowsocksServer && JsonNode.DeepEquals(nodes[0].ClashProxy,
                        JsonNode.Parse("""{"name":"a","type":"ss","server":"a.example.invalid","port":443,"cipher":"aes-128-gcm","password":"fixture"}""")),
                    "the proxy object itself is not rewritten");

                var disabled = """{"dns":{"enable":false,"proxy-server-nameserver":["223.5.5.5"]},"proxies":[{"name":"a","type":"ss","server":"a.example.invalid","port":443,"cipher":"aes-128-gcm","password":"fixture"}]}""";
                Check(ClashSubscriptionParser.TryParse(disabled, out var off, out _) && off.Count == 1 && off[0].SubscriptionDns == null,
                    "JSON dns.enable=false means no subscription DNS");
                var enabled = """{"dns":{"enable":true,"nameserver":["system","119.29.29.29"]},"proxies":[{"name":"a","type":"ss","server":"a.example.invalid","port":443,"cipher":"aes-128-gcm","password":"fixture"}]}""";
                Check(ClashSubscriptionParser.TryParse(enabled, out var on, out _) && on.Count == 1 && on[0].SubscriptionDns == "119.29.29.29",
                    "JSON nameserver fallback");
                return Task.CompletedTask;
            });
            await Case("proxy-server-nameserver-policy routes matching node domains", () =>
            {
                const string yaml = """
                    dns:
                      nameserver: [114.114.114.114]
                      proxy-server-nameserver: [223.5.5.5]
                      proxy-server-nameserver-policy:
                        www.yournode.com: 1.0.0.1
                        '+.crop.com': ['tls://10.0.0.1']
                        '*.wide.com': 'tcp://10.0.0.4'
                        '.dot.com': '10.0.0.5'
                        'geosite:cn': 119.29.29.29
                    proxies:
                      - {name: exact, type: socks5, server: www.yournode.com, port: 1080}
                      - {name: child, type: socks5, server: node.crop.com, port: 1080}
                      - {name: apex, type: socks5, server: crop.com, port: 1080}
                      - {name: deep, type: socks5, server: deep.node.crop.com, port: 1080}
                      - {name: wide, type: socks5, server: a.wide.com, port: 1080}
                      - {name: too-deep, type: socks5, server: a.b.wide.com, port: 1080}
                      - {name: under, type: socks5, server: sub.www.yournode.com, port: 1080}
                      - {name: other, type: socks5, server: other.example, port: 1080}
                      - {name: dot, type: socks5, server: a.dot.com, port: 1080}
                      - {name: dot-deep, type: socks5, server: b.a.dot.com, port: 1080}
                      - {name: dot-apex, type: socks5, server: dot.com, port: 1080}
                    """;
                Check(ClashSubscriptionParser.TryParse(yaml, out var nodes, out var summary) && nodes.Count == 11 && !summary.InvalidDocument, "the subscription did not import");
                string?[] expected =
                [
                    "1.0.0.1", "tls://10.0.0.1", "tls://10.0.0.1", "tls://10.0.0.1", "tcp://10.0.0.4", "223.5.5.5", "223.5.5.5", "223.5.5.5",
                    "10.0.0.5", "10.0.0.5", "223.5.5.5"
                ];
                for (var index = 0; index < expected.Length; index++)
                    Equal(nodes[index].SubscriptionDns, expected[index], nodes[index].Remarks + " resolver");
                return Task.CompletedTask;
            });
            await Case("without proxy-server-nameserver the node follows nameserver-policy, nameserver, then fallback", () =>
            {
                string DnsOf(string dns, string server)
                {
                    var text = "dns:\n" + dns + "\nproxies:\n  - {name: a, type: socks5, server: " + server + ", port: 1080}\n";
                    return ClashSubscriptionParser.TryParse(text, out var nodes, out _) && nodes.Count == 1 ? nodes[0].SubscriptionDns ?? "<none>" : "<import failed>";
                }
                const string policy = "  nameserver-policy: {'+.internal.crop.com': '10.0.0.2', www.yournode.com: '1.0.0.1'}\n  nameserver: [system, 8.8.8.8]\n  fallback: [1.1.1.1]";
                Equal(DnsOf(policy, "a.internal.crop.com"), "10.0.0.2", "nameserver-policy wildcard");
                Equal(DnsOf(policy, "www.yournode.com"), "1.0.0.1", "nameserver-policy exact");
                Equal(DnsOf(policy, "plain.example"), "8.8.8.8", "nameserver after unsupported entries");
                Equal(DnsOf("  nameserver: [system]\n  fallback: ['tls://1.0.0.3']", "plain.example"), "tls://1.0.0.3", "fallback");
                Equal(DnsOf("  proxy-server-nameserver-policy: {www.yournode.com: '1.0.0.1'}\n  nameserver: [8.8.8.8]", "www.yournode.com"), "8.8.8.8",
                    "the proxy policy needs a non-empty proxy-server-nameserver");
                Equal(DnsOf("  nameserver: [system, 'dhcp://en0']", "plain.example"), "<none>", "no supported server means no subscription DNS");
                Equal(DnsOf("  enable: 'false'\n  nameserver: [8.8.8.8]", "plain.example"), "<none>", "YAML string enable=false");
                Equal(DnsOf("  nameserver: [8.8.8.8]", "192.0.2.5"), "<none>", "IP literal");
                return Task.CompletedTask;
            });
            await Case("a proxy keeps its own protocol DNS fields separate from the subscription DNS", () =>
            {
                const string json = """
                    {"dns":{"proxy-server-nameserver":["223.5.5.5"]},
                     "proxies":[{"name":"wg","type":"wireguard","server":"wg.example.invalid","port":51820,"private-key":"fixture-private","ip":"192.0.2.1",
                                 "dns":["1.1.1.1"],"remote-dns-resolve":true,
                                 "peers":[{"server":"wg.example.invalid","port":51820,"public-key":"fixture-one","allowed-ips":["192.0.2.0/24"]}]}]}
                    """;
                Check(ClashSubscriptionParser.TryParse(json, out var nodes, out var summary) && nodes.Count == 1 && !summary.InvalidDocument, "the subscription did not import");
                var native = (MihomoServer)nodes[0];
                Equal(native.SubscriptionDns, "223.5.5.5", "the root proxy-server-nameserver is recorded");
                Equal(native.Proxy["dns"]!.ToJsonString(), """["1.1.1.1"]""", "the WireGuard target-domain DNS is untouched");
                Equal(native.Proxy["remote-dns-resolve"]!.GetValue<bool>(), true, "the WireGuard remote-dns-resolve flag is untouched");
                return Task.CompletedTask;
            });
            await Case("subscription DNS survives share links, clones and settings serialization", () =>
            {
                var node = new MihomoServer
                {
                    Proxy = JsonNode.Parse("""{"name":"a","type":"ss","server":"a.example.invalid","port":443,"cipher":"aes-128-gcm","password":"fixture"}""")!.AsObject(),
                    SubscriptionDns = "223.5.5.5"
                };
                var imported = ShareLink.ParseText(ShareLink.GetShareLink(node)).Single();
                Check(imported is MihomoServer { SubscriptionDns: "223.5.5.5" }, "the share link lost the subscription DNS");
                Equal(((Server)node.Clone()).SubscriptionDns, "223.5.5.5", "the clone lost the subscription DNS");
                node.SubscriptionDns = null;
                var link = ShareLink.GetShareLink(node);
                Check(!ShareLink.URLSafeBase64Decode(link["Netch://".Length..]).Contains("SubscriptionDns", StringComparison.Ordinal),
                    "a node without subscription DNS must not add a field to its share link");

                var options = Global.NewCustomJsonSerializerOptions();
                Setting RoundTrip(Setting value) => JsonSerializer.Deserialize<Setting>(JsonSerializer.Serialize(value, options), options)!;
                Check(RoundTrip(new Setting { DnsOverride = true }).DnsOverride, "the override setting did not persist");
                Check(!RoundTrip(new Setting()).DnsOverride, "the override must default to off");
                return Task.CompletedTask;
            });
            await Case("Node resolvers fall back in order and stop on the first usable answer", async () =>
            {
                using var primary = new LocalDns(false, ("primary.invalid", "192.0.2.1"));
                using var secondary = new LocalDns(false, ("primary.invalid", "2001:db8::1"), ("fallback.invalid", "192.0.2.2"));
                var chain = $"{primary.Address}, {secondary.Address}";
                Equal(await DnsUtils.ResolveNodeAddressAsync("primary.invalid", chain), "192.0.2.1", "the first resolver wins");
                Check(!secondary.Queries.Contains("primary.invalid"), "the backup is skipped once the first resolver answers");
                Equal(await DnsUtils.ResolveNodeAddressAsync("fallback.invalid", chain), "192.0.2.2", "a missing answer falls back");
                Check(primary.Queries.Contains("fallback.invalid") && secondary.Queries.Contains("fallback.invalid"),
                    "both resolvers were queried for the fallback case");

                var node = new SocksServer { Address = "primary.invalid", Port = 1080, Core = ECoreType.Mihomo, SubscriptionDns = chain };
                var root = await MihomoConfigUtils.GenerateClientConfigAsync(node);
                Equal(root["hosts"]!["primary.invalid"]!.ToJsonString(), """["192.0.2.1"]""", "Mihomo uses the first successful resolver for both families");
                Check(!secondary.Queries.Contains("primary.invalid"), "an IPv4 answer does not trigger a backup IPv6 query");
            });
            await Case("Mihomo receives the node DNS answers as static hosts", async () =>
            {
                using var resolver = new LocalDns(false, ("node.invalid", "192.0.2.1"), ("v6.invalid", "2001:db8::1"));
                var node = new MihomoServer
                {
                    Proxy = JsonNode.Parse("""{"name":"a","type":"ss","server":"node.invalid","port":443,"cipher":"aes-128-gcm","password":"fixture"}""")!.AsObject(),
                    SubscriptionDns = resolver.Address
                };
                var root = await MihomoConfigUtils.GenerateClientConfigAsync(node);
                Equal(root["hosts"]!["node.invalid"]!.ToJsonString(), """["192.0.2.1"]""", "hosts entry from the node DNS");
                Equal(root["dns"]!["enable"]!.GetValue<bool>(), true, "the settings DNS applies to websites without a subscription profile");
                Equal(root["dns"]!["nameserver"]!.ToJsonString(), """["223.5.5.5","119.29.29.29"]""", "the settings DNS list is the fallback");
                Check(resolver.Queries.Count(query => query == "node.invalid") >= 2, "A and AAAA were asked through the node DNS");
                // Mihomo generation re-applies the node's own address field to the proxy object.
                node.Address = "v6.invalid";
                node.Proxy["server"] = "v6.invalid";
                Equal((await MihomoConfigUtils.GenerateClientConfigAsync(node))["hosts"]!["v6.invalid"]!.ToJsonString(), """["2001:db8::1"]""", "AAAA-only host");

                Global.Settings.DnsOverride = true;
                var asked = resolver.Queries.Count;
                try { await MihomoConfigUtils.GenerateClientConfigAsync(node); }
                catch (MessageException) { /* The system resolver's answer depends on the environment. */ }
                Equal(resolver.Queries.Count, asked, "the override must not query the subscription DNS");
            });
            await Case("Clash nodes keep their protocol and DNS across core switches", async () =>
            {
                using var resolver = new LocalDns(false, ("typed.invalid", "192.0.2.18"));
                var yaml = $$"""
                    dns: {proxy-server-nameserver: ['{{resolver.Address}}']}
                    proxies:
                      - {name: vmess, type: vmess, server: typed.invalid, port: 443, uuid: 11111111-1111-1111-1111-111111111111, alterId: 0, cipher: auto}
                      - {name: ssr, type: ssr, server: typed.invalid, port: 443, password: fixture, cipher: aes-128-cfb, protocol: origin, obfs: plain}
                      - {name: trojan, type: trojan, server: typed.invalid, port: 443, password: fixture}
                      - {name: anytls, type: anytls, server: typed.invalid, port: 443, password: fixture}
                      - {name: hy2, type: hysteria2, server: typed.invalid, port: 443, password: fixture}
                    """;
                Check(ClashSubscriptionParser.TryParse(yaml, out var nodes, out _) &&
                      nodes is [VMessServer, ShadowsocksRServer, TrojanServer, AnytlsServer, Hysteria2Server],
                    "Clash import must keep each protocol's typed model");
                var node = nodes[2];
                node.Core = ECoreType.Xray;
                var xray = await V2rayConfigUtils.GenerateClientConfigAsync(node);
                Equal(xray["outbounds"]![0]!["settings"]!["servers"]![0]!["address"]!.GetValue<string>(), "192.0.2.18", "Xray Trojan dial address");
                node.Core = ECoreType.Singbox;
                Equal(Outbound(await SingboxConfigUtils.GenerateClientConfigAsync(node))["server"]!.GetValue<string>(), "192.0.2.18", "sing-box Trojan dial address");
                node.Core = ECoreType.Mihomo;
                Equal((await MihomoConfigUtils.GenerateClientConfigAsync(node))["hosts"]!["typed.invalid"]!.ToJsonString(), """["192.0.2.18"]""", "Mihomo Trojan hosts entry");
                Equal(node.SubscriptionDns, resolver.Address, "core switching keeps the original resolver");
                foreach (var proxy in nodes.Skip(3))
                {
                    proxy.Core = ECoreType.Singbox;
                    Equal(Outbound(await SingboxConfigUtils.GenerateClientConfigAsync(proxy))["server"]!.GetValue<string>(),
                        "192.0.2.18", "sing-box resolves AnyTLS and Hysteria2 node addresses using subscription DNS");
                    proxy.Core = ECoreType.Mihomo;
                    Equal((await MihomoConfigUtils.GenerateClientConfigAsync(proxy))["hosts"]!["typed.invalid"]!.ToJsonString(),
                        """["192.0.2.18"]""", "Mihomo resolves AnyTLS and Hysteria2 node addresses using subscription DNS");
                    Equal(proxy.SubscriptionDns, resolver.Address, "switching core preserves the resolver");
                }
                nodes[4].Core = ECoreType.Xray;
                Equal(DialAddress(await V2rayConfigUtils.GenerateClientConfigAsync(nodes[4])).GetValue<string>(),
                    "192.0.2.18", "Xray Hysteria2 uses the same subscription DNS");
            });
            await Case("Xray dials the node DNS answer and keeps the host name for TLS", async () =>
            {
                using var resolver = new LocalDns(false, ("node.invalid", "192.0.2.1"), ("v6.invalid", "2001:db8::1"));
                var config = await V2rayConfigUtils.GenerateClientConfigAsync(Vless(resolver.Address));
                Equal(DialAddress(config)?.GetValue<string>(), "192.0.2.1", "Xray dial address");
                Equal(Tls(config)["serverName"]?.GetValue<string>(), "node.invalid", "TLS server name");
                Equal(config["dns"]!["servers"]!.ToJsonString(), """[{"address":"223.5.5.5"},{"address":"119.29.29.29"}]""",
                    "website DNS uses the settings servers while the node address stays pre-resolved");
                await XrayCheck(config);

                var explicitSni = Vless(resolver.Address);
                explicitSni.Sni = "sni.example";
                Equal(Tls(await V2rayConfigUtils.GenerateClientConfigAsync(explicitSni))["serverName"]?.GetValue<string>(), "sni.example", "an explicit SNI wins");
                var webSocket = Vless(resolver.Address);
                webSocket.Network = "ws";
                webSocket.RequestHost = "host.example";
                Equal(Tls(await V2rayConfigUtils.GenerateClientConfigAsync(webSocket))["serverName"]?.GetValue<string>(), "host.example", "the request host keeps its precedence");
                var reality = Vless(resolver.Address);
                reality.StreamSecurity = "reality";
                reality.PublicKey = RealityKey;
                reality.ShortId = "abcd";
                var realityConfig = await V2rayConfigUtils.GenerateClientConfigAsync(reality);
                Equal(DialAddress(realityConfig)?.GetValue<string>(), "192.0.2.1", "REALITY dial address");
                Check(string.IsNullOrEmpty(realityConfig["outbounds"]![0]!["streamSettings"]!["realitySettings"]!["serverName"]?.GetValue<string>()),
                    "REALITY keeps its own server name");
                var ipv6 = Vless(resolver.Address);
                ipv6.Address = "v6.invalid";
                Equal(DialAddress(await V2rayConfigUtils.GenerateClientConfigAsync(ipv6))?.GetValue<string>(), "2001:db8::1", "AAAA-only answer");

                Global.Settings.DnsOverride = true;
                var asked = resolver.Queries.Count;
                Equal(DialAddress(await V2rayConfigUtils.GenerateClientConfigAsync(Vless(resolver.Address)))?.GetValue<string>(), "node.invalid",
                    "the override keeps the legacy host name with the global DNS disabled");
                Equal(resolver.Queries.Count, asked, "the override must not query the subscription DNS");
                Global.Settings.DnsOverride = false;
                Equal(DialAddress(await V2rayConfigUtils.GenerateClientConfigAsync(Vless()))?.GetValue<string>(), "node.invalid", "a node without subscription DNS keeps the legacy behavior");

                using var silent = new LocalDns(true);
                try
                {
                    await V2rayConfigUtils.GenerateClientConfigAsync(Vless(silent.Address));
                    Check(false, "an unresolved node address must be reported");
                }
                catch (MessageException)
                {
                    Check(true, "an unresolved node address is reported as a controlled error");
                }
            });
            await Case("Xray keeps the host name for TLS when the resolved-IP option resolves the address", async () =>
            {
                using var resolver = new LocalDns(false, ("node.invalid", "192.0.2.1"));
                Global.Settings.OutboundDNS_Enabled = true;
                Global.Settings.OutboundDNS = resolver.Address;
                Global.Settings.OutboundDNS_UseDomainName = false;
                var config = await V2rayConfigUtils.GenerateClientConfigAsync(Vless());
                Equal(DialAddress(config)?.GetValue<string>(), "192.0.2.1", "resolved-IP dial address");
                // Xray sends no SNI and validates the certificate against the IP when serverName is empty
                Equal(Tls(config)["serverName"]?.GetValue<string>(), "node.invalid", "TLS server name");
                Check(config["dns"]?["servers"]?.ToJsonString() == """[{"address":"223.5.5.5"},{"address":"119.29.29.29"}]""",
                    "the resolved-IP option only injects the settings website DNS, never a node-domain entry");
                await XrayCheck(config);

                var explicitSni = Vless();
                explicitSni.Sni = "sni.example";
                Equal(Tls(await V2rayConfigUtils.GenerateClientConfigAsync(explicitSni))["serverName"]?.GetValue<string>(), "sni.example", "an explicit SNI wins");
                var webSocket = Vless();
                webSocket.Network = "ws";
                webSocket.RequestHost = "host.example";
                Equal(Tls(await V2rayConfigUtils.GenerateClientConfigAsync(webSocket))["serverName"]?.GetValue<string>(), "host.example", "the request host keeps its precedence");
                var reality = Vless();
                reality.StreamSecurity = "reality";
                reality.PublicKey = RealityKey;
                reality.ShortId = "abcd";
                var realityConfig = await V2rayConfigUtils.GenerateClientConfigAsync(reality);
                Equal(DialAddress(realityConfig)?.GetValue<string>(), "192.0.2.1", "REALITY dial address");
                Check(string.IsNullOrEmpty(realityConfig["outbounds"]![0]!["streamSettings"]!["realitySettings"]!["serverName"]?.GetValue<string>()),
                    "REALITY keeps its own server name");
            });
            await Case("sing-box uses subscription DNS only for the node address", async () =>
            {
                using var resolver = new LocalDns(false, ("node.invalid", "192.0.2.1"));
                var node = Vless(resolver.Address);
                node.Core = ECoreType.Singbox;
                var root = await SingboxConfigUtils.GenerateClientConfigAsync(node);
                var outbound = root["outbounds"]![0]!;
                Equal(outbound["server"]!.GetValue<string>(), "192.0.2.1", "sing-box dial address");
                Equal(outbound["tls"]!["server_name"]!.GetValue<string>(), "node.invalid", "TLS server name");
                Check(root["dns"] != null && root["route"]!["default_domain_resolver"] != null,
                    "the settings DNS handles website resolution through a default domain resolver");
                Check(!root["dns"]!.ToJsonString().Contains(resolver.Address),
                    "the node resolver is not merged into the website DNS");
                await SingboxCheck(root);

                var explicitSni = Vless(resolver.Address);
                explicitSni.Core = ECoreType.Singbox;
                explicitSni.Sni = "sni.example";
                Equal(Outbound(await SingboxConfigUtils.GenerateClientConfigAsync(explicitSni))["tls"]!["server_name"]!.GetValue<string>(), "sni.example", "an explicit SNI wins");

                Global.Settings.DnsOverride = true;
                var asked = resolver.Queries.Count;
                var overridden = await SingboxConfigUtils.GenerateClientConfigAsync(node);
                Equal(Outbound(overridden)["server"]!.GetValue<string>(), "node.invalid", "the override keeps the legacy host name with the global DNS disabled");
                Check(overridden["dns"] != null && overridden["dns"]!.ToJsonString().Contains("223.5.5.5"),
                    "the override injects the settings DNS for websites");
                Equal(resolver.Queries.Count, asked, "the override must not query the subscription DNS");
            });
            await Case("sing-box preserves bare IPv6 DNS servers and bracketed ports", async () =>
            {
                Global.Settings.OutboundDNSs = ["2001:db8::53", "tcp://[2001:db8::54]:5353"];
                var node = Vless();
                node.Address = "192.0.2.20";
                node.Core = ECoreType.Singbox;
                var root = await SingboxConfigUtils.GenerateClientConfigAsync(node);
                var servers = root["dns"]!["servers"]!.AsArray().OfType<JsonObject>().ToArray();
                Check(servers.Any(item => item["server"]?.GetValue<string>() == "2001:db8::53" &&
                                          item["server_port"] == null && item["tag"]?.GetValue<string>() != "DnsBootstrap"),
                    "a bare IPv6 resolver must retain its full address and default port");
                Check(servers.Any(item => item["server"]?.GetValue<string>() == "2001:db8::54" &&
                                          item["server_port"]?.GetValue<int>() == 5353),
                    "a bracketed IPv6 resolver must retain its explicit port");
                await SingboxCheck(root);
            });
            await Case("sing-box endpoints receive the node DNS answer", async () =>
            {
                using var resolver = new LocalDns(false, ("wg.invalid", "192.0.2.30"), ("oc.invalid", "192.0.2.31"));
                var wireGuard = new WireGuardServer
                {
                    Core = ECoreType.Singbox, Address = "wg.invalid", Port = 51820, Password = Key, SubscriptionDns = resolver.Address
                };
                wireGuard.ProtoExtra.WgPublicKey = Key;
                wireGuard.ProtoExtra.WgInterfaceAddress = "10.20.0.2/32";
                var root = await SingboxConfigUtils.GenerateClientConfigAsync(wireGuard);
                Equal(root["endpoints"]![0]!["peers"]![0]!["address"]!.GetValue<string>(), "192.0.2.30", "WireGuard peer address");
                await SingboxCheck(root);

                var openConnect = new OpenConnectServer
                {
                    Core = ECoreType.Singbox, Address = "oc.invalid", Port = 443, SubscriptionDns = resolver.Address
                };
                root = await SingboxConfigUtils.GenerateClientConfigAsync(openConnect);
                Equal(root["endpoints"]![0]!["server"]!.GetValue<string>(), "https://192.0.2.31:443", "OpenConnect server");
                Equal(root["endpoints"]![0]!["tls"]!["server_name"]!.GetValue<string>(), "oc.invalid", "OpenConnect TLS name");
                await SingboxCheck(root);
            });
            await Case("Mihomo keeps native fallback filters and sing-box scopes policy resolvers", async () =>
            {
                var profile = JsonNode.Parse("""
                    {"dns":{"nameserver":["192.0.2.53"],"default-nameserver":["192.0.2.54"],
                            "direct-nameserver":["192.0.2.55"],"fallback":["192.0.2.56"],
                            "fallback-filter":{"geoip":false,"ipcidr":["240.0.0.0/4"],"domain":["+.example.org"]},
                            "fallback-lazy-query":true,"nameserver-policy":{"+.example.net":["192.0.2.57"]}}}
                    """)!.AsObject();
                var mihomo = new MihomoServer
                {
                    Address = "192.0.2.20", Port = 443, ClashDnsProfile = profile,
                    Proxy = JsonNode.Parse("""{"name":"a","type":"ss","server":"192.0.2.20","port":443,"cipher":"aes-128-gcm","password":"fixture"}""")!.AsObject()
                };
                var dns = (await MihomoConfigUtils.GenerateClientConfigAsync(mihomo))["dns"]!;
                Check(JsonNode.DeepEquals(dns["fallback-filter"], profile["dns"]!["fallback-filter"]), "native fallback filter preserved");
                Check(dns["fallback-lazy-query"]!.GetValue<bool>(), "native lazy fallback preserved");
                Equal(dns["default-nameserver"]!.ToJsonString(), """["192.0.2.54"]""", "bootstrap remains separate");
                Equal(dns["direct-nameserver"]!.ToJsonString(), """["192.0.2.55"]""", "direct resolver remains separate");

                var node = Vless();
                node.Address = "192.0.2.20";
                node.Core = ECoreType.Singbox;
                node.ClashDnsProfile = profile;
                var root = await SingboxConfigUtils.GenerateClientConfigAsync(node);
                var singboxDns = root["dns"]!;
                Equal(singboxDns["final"]!.GetValue<string>(), "ImportedServer", "primary handles unmatched domains");
                Equal(singboxDns["rules"]![0]!["domain_suffix"]!.GetValue<string>(), "example.net", "policy suffix");
                Check(!singboxDns["servers"]!.ToJsonString().Contains("192.0.2.56"), "Mihomo fallback is not inserted into the general sing-box pool");
                await SingboxCheck(root);
            });
            await Case("manual DNS wins under override, and failed cached addresses are refreshed", async () =>
            {
                using var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                using var resolver = new LocalDns(false, ("node.invalid", "127.0.0.2"));
                Global.Settings.DnsOverride = true;
                var node = Vless("192.0.2.53");
                node.DnsServers = [resolver.Address];
                node.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                Equal(node.EffectiveDns, resolver.Address, "manual DNS precedes override");
                Equal((await DnsUtils.LookupServerAsync(node.Address, node.EffectiveDns))?.ToString(), "127.0.0.2", "cached IP");
                resolver.SetAnswer("node.invalid", "127.0.0.1");
                var queried = resolver.Queries.Count;
                Check(await node.PingAsync() >= 0 && resolver.Queries.Count > queried, "failed cached IP was resolved and retried");
                queried = resolver.Queries.Count;
                Check(await node.PingAsync() >= 0 && resolver.Queries.Count == queried, "working cached IP is reused");
            });
            await Case("custom DNS cache expires according to answer TTL", async () =>
            {
                using var resolver = new LocalDns(false, ("ttl.invalid", "192.0.2.11")) { Ttl = 1 };
                Equal((await DnsUtils.LookupServerAsync("ttl.invalid", resolver.Address))?.ToString(), "192.0.2.11", "initial answer");
                resolver.SetAnswer("ttl.invalid", "192.0.2.12");
                await Task.Delay(1200);
                Equal((await DnsUtils.LookupServerAsync("ttl.invalid", resolver.Address))?.ToString(), "192.0.2.12", "expired answer refreshed");
            });
            await Case("latency tests resolve the node through its DNS", async () =>
            {
                using var resolver = new LocalDns(false, ("latency.invalid", "127.0.0.1"));
                using var closedPort = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                closedPort.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                var node = Vless(resolver.Address);
                node.Address = "latency.invalid";
                node.Port = ((IPEndPoint)closedPort.LocalEndPoint!).Port;
                await node.PingAsync();
                Check(resolver.Queries.Contains("latency.invalid"), "the latency test did not query the node DNS");
            });

            Console.WriteLine($"PASS: {_cases - _failures}/{_cases} DNS cases; {_checks} assertions; {_coreChecks} pinned-core configuration checks.");
            Console.WriteLine("Loopback UDP DNS answers are synthetic. Core checks validate generated configuration only; no remote node or real route was used.");
            return _failures == 0 ? 0 : 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"FAIL: {_cases} cases started. {error}");
            return 1;
        }
    }

    private static void Reset()
    {
        Global.Settings = new Setting { OutboundDNS_Enabled = false, ServerTCPing = true };
        DnsUtils.ClearCache();
    }

    private static string CorePath(string argument, string name)
    {
        var path = Path.GetFullPath(argument);
        if (!path.StartsWith(_sandbox, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new InvalidOperationException($"The {name} path must be a file inside the regression sandbox.");
        return path;
    }

    private static async Task Case(string name, Func<Task> body)
    {
        _cases++;
        Reset();
        try
        {
            await body();
            Console.WriteLine("PASS " + name);
        }
        catch (Exception error)
        {
            _failures++;
            var frames = new StackTrace(error, true).GetFrames()
                .Select(frame =>
                {
                    var method = frame.GetMethod();
                    return method == null ? null : $"{method.DeclaringType?.Name}.{method.Name}:{frame.GetFileLineNumber()}";
                })
                .Where(name => name != null).Take(14);
            Console.Error.WriteLine($"FAIL {name}: {error.GetType().Name}: {error.Message} [{string.Join(" <- ", frames)}]");
        }
    }

    private static void Check(bool condition, string message)
    {
        _checks++;
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Equal<T>(T actual, T expected, string message)
    {
        _checks++;
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
            throw new InvalidOperationException($"{message}: expected {expected?.ToString() ?? "<null>"}, got {actual?.ToString() ?? "<null>"}");
    }

    private static VLESSServer Vless(string? dns = null) => new()
    {
        Core = ECoreType.Xray, Address = "node.invalid", Port = 443, Password = TestId,
        Network = "tcp", StreamSecurity = "tls", Fingerprint = "chrome",
        ProtoExtra = new ProtocolExtraItem { VlessEncryption = "none" }, SubscriptionDns = dns
    };

    private static JsonNode DialAddress(JsonObject config)
    {
        var settings = config["outbounds"]![0]!["settings"]!;
        return settings["vnext"]?[0]?["address"] ?? settings["servers"]?[0]?["address"] ?? settings["address"]!;
    }

    private static JsonObject Tls(JsonObject config) => config["outbounds"]![0]!["streamSettings"]!["tlsSettings"]!.AsObject();

    private static JsonObject Outbound(JsonObject root) => root["outbounds"]![0]!.AsObject();

    private static Task XrayCheck(JsonObject config) => CoreCheck(_xray, config, "run", "-test", "-config");

    private static Task SingboxCheck(JsonObject config) => CoreCheck(_singbox, config, "check", "-c");

    private static async Task CoreCheck(string core, JsonObject config, params string[] prefix)
    {
        var file = Path.Combine(_sandbox, "cases", (++_coreChecks).ToString("D3") + ".json");
        File.WriteAllText(file, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var start = new ProcessStartInfo(core)
        {
            WorkingDirectory = _sandbox, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in prefix) start.ArgumentList.Add(argument);
        start.ArgumentList.Add(file);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot launch the sandboxed core check.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true); // Only the exact test child process created above.
            await process.WaitForExitAsync();
            throw new InvalidOperationException("The sandboxed core check timed out.");
        }
        Check(process.ExitCode == 0, "the pinned core rejected the generated configuration: " + (await stdout + await stderr).Trim());
    }

    /// <summary>
    ///     A loopback UDP DNS responder with fixed answers. It never forwards a query to another server.
    /// </summary>
    private sealed class LocalDns : IDisposable
    {
        private readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly CancellationTokenSource _stop = new();
        private readonly Dictionary<(string Name, int Type), byte[]> _answers;
        private readonly Task _loop;
        private readonly List<string> _queries = new();

        public LocalDns(bool silent, params (string Name, string Ip)[] answers)
        {
            Silent = silent;
            _answers = answers.ToDictionary(
                answer => (answer.Name.ToLowerInvariant(), IPAddress.Parse(answer.Ip).AddressFamily == AddressFamily.InterNetworkV6 ? 28 : 1),
                answer => IPAddress.Parse(answer.Ip).GetAddressBytes());
            _loop = Task.Run(ServeAsync);
        }

        public bool Silent { get; }
        public byte Ttl { get; init; } = 60;
        public void SetAnswer(string name, string value)
        {
            var address = IPAddress.Parse(value);
            lock (_answers)
                _answers[(name, address.AddressFamily == AddressFamily.InterNetworkV6 ? 28 : 1)] = address.GetAddressBytes();
        }
        public int Port => ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
        public string Address => $"udp://127.0.0.1:{Port}";
        public IReadOnlyList<string> Queries
        {
            get { lock (_queries) return _queries.ToArray(); }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _udp.Dispose();
            try { _loop.GetAwaiter().GetResult(); }
            catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException) { }
            _stop.Dispose();
        }

        private async Task ServeAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                UdpReceiveResult datagram;
                try { datagram = await _udp.ReceiveAsync(_stop.Token); }
                catch (Exception error) when (_stop.IsCancellationRequested &&
                                               error is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    return;
                }
                _ = ReplyAsync(datagram);
            }
        }

        private async Task ReplyAsync(UdpReceiveResult datagram)
        {
            var message = datagram.Buffer;
            if (message.Length < 12)
                return;

            // Question section: labels followed by QTYPE/QCLASS. A compression pointer ends the name.
            var labels = new List<byte[]>();
            var offset = 12;
            while (offset < message.Length && message[offset] != 0)
            {
                if ((message[offset] & 0xC0) == 0xC0)
                {
                    offset += 2;
                    break;
                }
                var length = message[offset++];
                if (length > 63 || offset + length > message.Length)
                    return;
                labels.Add(message.AsSpan(offset, length).ToArray());
                offset += length;
            }
            if (offset < message.Length && message[offset] == 0)
                offset++;
            if (offset + 4 > message.Length)
                return;
            var type = message[offset] << 8 | message[offset + 1];
            var name = string.Join('.', labels.Select(Encoding.ASCII.GetString)).ToLowerInvariant();
            lock (_queries) _queries.Add(name);
            if (Silent)
                return;

            byte[]? address;
            bool answered;
            lock (_answers)
                answered = _answers.TryGetValue((name, type), out address);
            var response = new List<byte>(message.Take(12));
            response[2] |= 0x80;                                   // QR
            response[3] = answered ? (byte)0x80 : (byte)0x83;     // RA, RCODE 0 or NXDOMAIN
            response[4] = 0; response[5] = 1;                      // QDCOUNT
            response[6] = 0; response[7] = answered ? (byte)1 : (byte)0; // ANCOUNT
            response[8] = response[9] = response[10] = response[11] = 0;
            foreach (var label in labels)
            {
                response.Add((byte)label.Length);
                response.AddRange(label);
            }
            response.Add(0);
            response.Add((byte)(type >> 8));
            response.Add((byte)type);
            response.Add(0);
            response.Add(1);
            if (answered && address != null)
            {
                response.AddRange([0xC0, 0x0C, (byte)(type >> 8), (byte)type, 0, 1, 0, 0, 0, Ttl, 0, (byte)address.Length]);
                response.AddRange(address);
            }
            try { await _udp.SendAsync(response.ToArray(), datagram.RemoteEndPoint); }
            catch (Exception error) when (error is SocketException or ObjectDisposedException) { }
        }
    }
}
