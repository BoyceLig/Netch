using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Netch;
using Netch.Enums;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;

internal static class Program
{
    private static readonly List<object> Results = [];
    private static readonly string Sandbox = AppContext.BaseDirectory;
    private static readonly string Core = Path.Combine(Sandbox, "bin", "sing-box.exe");
    private static string Certificate = "";
    private static int failures;
    private static int checks;
    private const string Key = "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQE=";
    private const string Pin = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static async Task<int> Main(string[] args)
    {
        if (!File.Exists(Path.Combine(Sandbox, ".singbox-regression-sandbox")))
            throw new InvalidOperationException("Run the harness through its isolated Run.ps1.");
        Directory.SetCurrentDirectory(Sandbox);
        Directory.CreateDirectory("cases");
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=singbox-regression.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        Certificate = certificate.ExportCertificatePem();
        File.WriteAllText("trust.pem", Certificate);
        var version = await RunCore("version");
        if (version.ExitCode != 0 || !version.Output.Contains("sing-box version 1.14.7\n".Replace("\n", Environment.NewLine)) &&
            !version.Output.StartsWith("sing-box version 1.14.7\n", StringComparison.Ordinal))
            throw new InvalidOperationException("The harness requires the approved sing-box 1.14.7 binary.");
        Console.WriteLine(version.Output.Trim());

        await Case("Hysteria2 direct", async () =>
        {
            var node = Node(new Hysteria2Server());
            var root = await Generate(node);
            Equal(Out(root)["server_port"]!.GetValue<int>(), 443, "direct port");
            Targets(node, ("192.0.2.10", 443));
            await Check(root);
        });
        await Case("Hysteria2 legacy ports and hop interval range", async () =>
        {
            var node = Node(new Hysteria2Server());
            node.ProtoExtra.Ports = "443, 5000-5002; 6000:6001";
            node.ProtoExtra.HopInterval = "10-20";
            var root = await Generate(node);
            Equal(Out(root)["server_ports"]!.ToJsonString(), "[\"443:443\",\"5000:5002\",\"6000:6001\"]", "normalized ranges");
            Assert(Out(root)["server_port"] == null, "hopping removes server_port");
            Equal(Out(root)["hop_interval"]!.GetValue<string>(), "10s", "minimum hop");
            Equal(Out(root)["hop_interval_max"]!.GetValue<string>(), "20s", "maximum hop");
            Targets(node, ("192.0.2.10", 443));
            await Check(root);
        });
        await Case("Hysteria2 native server_ports-only", async () =>
        {
            var node = Node(new Hysteria2Server());
            node.Address = "";
            node.Port = 0;
            node.SingboxOptions.Outbound = Obj("""{"server":"192.0.2.11","server_ports":["7443","8000-8002"],"hop_interval":"5s","hop_interval_max":"8s"}""");
            var root = await Generate(node);
            Assert(Out(root)["server_port"] == null, "native ports remove convenience port");
            Targets(node, ("192.0.2.11", 7443));
            await Check(root);
        });
        await Case("Hysteria2 native direct overrides legacy hopping", async () =>
        {
            var node = Node(new Hysteria2Server());
            node.ProtoExtra.Ports = "5000-5002";
            node.Extra = """{"server":"192.0.2.12","server_port":8443}""";
            var root = await Generate(node);
            Assert(Out(root)["server_ports"] == null && Out(root)["hop_interval"] == null, "direct override clears hopping");
            Targets(node, ("192.0.2.12", 8443));
            await Check(root);
        });
        foreach (var ports in new[] { "0", "65536", "12-10", "abc", "443-", "443 444" })
            await Case("Hysteria2 rejects ports " + ports, async () =>
            {
                var node = Node(new Hysteria2Server());
                node.ProtoExtra.Ports = ports;
                await Reject(node, "port");
            });
        await Case("Hysteria2 realm merge, SNI and targets", async () =>
        {
            var node = RealmNode();
            node.Address = "stale.invalid";
            node.Port = 9999;
            node.ProtoExtra.Ports = "1000-1001";
            Global.Settings.SingboxConfig.Advanced.Outbound = Obj("""{"realm":{"token":"regression-fixture","ip_version":4}}""");
            var before = node.SingboxOptions.Outbound!.ToJsonString();
            var root = await Generate(node);
            var outbound = Out(root);
            Assert(new[] { "server", "server_port", "server_ports" }.All(key => outbound[key] == null), "realm removes legacy direct fields");
            Assert(outbound["tls"]?["server_name"] == null, "realm SNI defaults in core, never stale Address");
            Equal(outbound["realm"]!["token"]!.GetValue<string>(), "regression-fixture", "deep realm merge");
            Equal(node.SingboxOptions.Outbound!.ToJsonString(), before, "generation preserves profile");
            Targets(node, ("realm.invalid", 443), ("192.0.2.20", 3478), ("2001:db8::20", 3479));
            await Check(root);
        });
        foreach (var missing in new[] { "realm_id", "stun_servers", "server_url" })
            await Case("Hysteria2 realm requires " + missing, async () =>
            {
                var node = RealmNode();
                node.SingboxOptions.Outbound!["realm"]!.AsObject().Remove(missing);
                await Reject(node, missing);
            });
        foreach (var direct in new[] { "server", "server_port", "server_ports" })
            await Case("Hysteria2 realm conflicts with " + direct, async () =>
            {
                var node = RealmNode();
                node.SingboxOptions.Outbound![direct] = direct == "server" ? JsonValue.Create("192.0.2.1") : direct == "server_port" ? JsonValue.Create(443) : new JsonArray("443:443");
                await Reject(node, "cannot be combined");
            });
        await Case("Hysteria2 null realm selects direct", async () =>
        {
            var node = Node(new Hysteria2Server());
            node.ProtoExtra.Hy2RealmUrl = "https://stale.invalid";
            node.SingboxOptions.Outbound = Obj("""{"realm":null}""");
            await Check(await Generate(node));
            Targets(node, ("192.0.2.10", 443));
        });
        await Case("Naive defaults ignore inherited generic insecure and fragmentation", async () =>
        {
            Global.Settings.V2RayConfig.CoreBasicItem.DefAllowInsecure = true;
            Global.Settings.V2RayConfig.CoreBasicItem.EnableFragment = true;
            var node = Node(new NaiveServer());
            node.AllowInsecure = false;
            var root = await Generate(node);
            var tls = Out(root)["tls"]!.AsObject();
            Assert(tls["enabled"]!.GetValue<bool>() && tls["insecure"] == null && tls["record_fragment"] == null, "Naive verification stays enabled");
            await Check(root);
        });
        await Case("Naive disabled shared TLS flags", async () =>
        {
            var node = Node(new NaiveServer());
            node.SingboxOptions.Tls = Obj("""{"insecure":false,"disable_sni":false,"alpn":[],"utls":{"enabled":false},"reality":{"enabled":false},"engine":"","certificate_public_key_sha256":[]}""");
            var root = await Generate(node);
            Assert(Out(root)["tls"]!["utls"] == null && Out(root)["tls"]!["insecure"] == null, "disabled flags removed");
            await Check(root);
        });
        await Case("Naive PEM trust and ECH DNS query", async () =>
        {
            var node = Node(new NaiveServer());
            node.Cert = Certificate;
            node.EchConfigList = "query.invalid+https://192.0.2.53/dns-query";
            var root = await Generate(node);
            Assert(Out(root)["tls"]!["certificate"] is JsonArray { Count: 1 }, "PEM trust forwarded");
            Equal(Out(root)["tls"]!["ech"]!["query_server_name"]!.GetValue<string>(), "query.invalid", "ECH query name");
            Equal(root["dns"]!["final"]!.GetValue<string>(), "EchResolver", "ECH DNS resolver");
            await Check(root);
        });
        await Case("Naive trust path and static ECH", async () =>
        {
            var node = Node(new NaiveServer());
            node.SingboxOptions.Tls = new JsonObject
            {
                ["certificate_path"] = Path.Combine(Sandbox, "trust.pem"),
                ["ech"] = new JsonObject { ["enabled"] = true, ["config"] = new JsonArray("-----BEGIN ECH CONFIGS-----\nAAA=\n-----END ECH CONFIGS-----") }
            };
            node.ProtoExtra.NaiveQuic = true;
            node.ProtoExtra.CongestionControl = "bbr2";
            node.ProtoExtra.Uot = true;
            await Check(await Generate(node));
        });
        foreach (var option in new[] { "engine", "insecure", "alpn", "certificate_public_key_sha256", "handshake_timeout", "utls", "enabled" })
            await Case("Naive rejects TLS " + option, async () =>
            {
                var node = Node(new NaiveServer());
                node.SingboxOptions.Tls = new JsonObject
                {
                    [option] = option switch
                    {
                        "engine" => JsonValue.Create("go"),
                        "insecure" => JsonValue.Create(true),
                        "enabled" => JsonValue.Create(false),
                        "alpn" => new JsonArray("h2"),
                        "certificate_public_key_sha256" => new JsonArray(Key),
                        "utls" => Obj("""{"enabled":true,"fingerprint":"chrome"}"""),
                        _ => JsonValue.Create("1s")
                    }
                };
                await Reject(node, option);
            });
        await Case("Naive core accepts ignored engine and pin fields", async () =>
        {
            var root = await Generate(Node(new NaiveServer()));
            Out(root)["tls"]!["engine"] = "go";
            Out(root)["tls"]!["certificate_public_key_sha256"] = new JsonArray(Key);
            await Check(root); // Source shows Cronet never consumes either field.
        });
        await Case("WireGuard native-only endpoint and final route", async () =>
        {
            var node = new WireGuardServer { Core = ECoreType.Singbox, Address = "", Port = 0 };
            node.SingboxOptions.Endpoint = new JsonObject
            {
                ["address"] = "10.20.0.2/32", ["private_key"] = Key,
                ["peers"] = new JsonArray(new JsonObject { ["address"] = "192.0.2.30", ["port"] = 51821, ["public_key"] = Key, ["allowed_ips"] = new JsonArray("0.0.0.0/0") }),
                ["type"] = "ignored", ["tag"] = "ignored", ["system"] = true
            };
            node.SingboxOptions.Root = Obj("""{"route":{"final":"ignored"}}""");
            var root = await Generate(node);
            Endpoint(root, "wireguard-endpoint", "wireguard");
            Targets(node, ("192.0.2.30", 51821));
            await Check(root);
        });
        await Case("WireGuard peers override legacy hosts", async () =>
        {
            var node = Node(new WireGuardServer());
            node.ProtoExtra.WgPublicKey = Key;
            node.ProtoExtra.WgInterfaceAddress = "10.20.0.2/32";
            node.Password = Key;
            node.SingboxOptions.Endpoint = new JsonObject
            {
                ["peers"] = new JsonArray(new JsonObject { ["address"] = "native.invalid", ["port"] = 51822, ["public_key"] = Key, ["allowed_ips"] = new JsonArray("0.0.0.0/0") })
            };
            Targets(node, ("native.invalid", 51822));
            await Check(await Generate(node));
        });
        await Case("OpenVPN convenience PEM trust schema", async () =>
        {
            var node = Node(new OpenVPNServer());
            node.Cert = Certificate;
            var root = await Generate(node);
            Assert(End(root)["tls"]!["certificate"] != null && End(root)["tls"]!["certificate_authority"] == null, "OpenVPN trust field");
            await Check(root);
        });
        await Case("OpenVPN native-only multisource TLS and remotes", async () =>
        {
            var node = new OpenVPNServer { Core = ECoreType.Singbox, Address = "", Port = 0 };
            Global.Settings.SingboxConfig.Advanced.Endpoint = Obj("""{"server":"stale.invalid","server_port":9999,"tls":{"server_name":"vpn.invalid"},"remote_random":true}""");
            node.Extra = new JsonObject { ["tls"] = new JsonObject { ["peer_fingerprint"] = new JsonArray(Pin) }, ["auth_retry"] = "interact" }.ToJsonString();
            node.SingboxOptions.Endpoint = Obj("""{"servers":[{"server":"192.0.2.40","server_port":1195},{"server":"2001:db8::40","server_port":1196}],"tls":{"remote_certificate_tls":"server"},"tag":"ignored","system":true}""");
            node.SingboxOptions.Tls = Obj("""{"version_min":"1.2"}""");
            var root = await Generate(node);
            Endpoint(root, "vpn-endpoint", "openvpn-client");
            Assert(End(root)["server"] == null && End(root)["server_port"] == null, "native servers replace inherited server");
            Assert(End(root)["tls"]!["peer_fingerprint"] != null && End(root)["tls"]!["server_name"] != null && End(root)["tls"]!["version_min"] != null, "multisource TLS retained");
            Targets(node, ("192.0.2.40", 1195), ("2001:db8::40", 1196));
            await Check(root);
        });
        await Case("OpenVPN native Extra servers replace convenience server", async () =>
        {
            var node = Node(new OpenVPNServer());
            node.Extra = new JsonObject { ["servers"] = new JsonArray(new JsonObject { ["server"] = "192.0.2.41", ["server_port"] = 1197 }), ["tls"] = new JsonObject { ["peer_fingerprint"] = new JsonArray(Pin) } }.ToJsonString();
            Targets(node, ("192.0.2.41", 1197));
            await Check(await Generate(node));
        });
        await Case("OpenVPN node server replaces inherited servers", async () =>
        {
            var node = Node(new OpenVPNServer());
            Global.Settings.SingboxConfig.Advanced.Endpoint = Obj("""{"servers":[{"server":"stale.invalid"}]}""");
            node.SingboxOptions.Endpoint = new JsonObject { ["server"] = "192.0.2.42", ["server_port"] = 1198, ["tls"] = new JsonObject { ["certificate_path"] = Path.Combine(Sandbox, "trust.pem") } };
            var root = await Generate(node);
            Assert(End(root)["servers"] == null, "node direct clears inherited remotes");
            Targets(node, ("192.0.2.42", 1198));
            await Check(root);
        });
        await Case("OpenConnect native-only multisource overrides", async () =>
        {
            var node = new OpenConnectServer { Core = ECoreType.Singbox, Address = "", Port = 0 };
            Global.Settings.SingboxConfig.Advanced.Endpoint = new JsonObject { ["server"] = "https://stale.invalid", ["tls"] = new JsonObject { ["certificate_authority"] = new JsonArray(Certificate) }, ["flavor"] = "anyconnect" };
            node.Extra = """{"server":"https://extra.invalid","tls":{"server_name":"vpn.invalid"}}""";
            node.SingboxOptions.Endpoint = Obj("""{"server":"https://[2001:db8::50]:8443/group","tls":{"system_trust_disabled":true},"tag":"ignored","type":"ignored","system":true}""");
            node.SingboxOptions.Tls = Obj("""{"insecure":false}""");
            var root = await Generate(node);
            Endpoint(root, "vpn-endpoint", "openconnect");
            Assert(End(root)["tls"]!["certificate_authority"] != null && End(root)["tls"]!["server_name"] != null, "OpenConnect TLS deep merge");
            Targets(node, ("2001:db8::50", 8443));
            await Check(root);
        });
        await Case("OpenConnect legacy host without port defaults to HTTPS 443", async () =>
        {
            var node = Node(new OpenConnectServer());
            node.Port = 0;
            Targets(node, ("192.0.2.10", 443));
            await Check(await Generate(node));
        });
        await Case("OpenConnect Extra server overrides legacy host", async () =>
        {
            var node = Node(new OpenConnectServer());
            node.Extra = """{"server":"https://native.invalid:9443/path"}""";
            Targets(node, ("native.invalid", 9443));
            await Check(await Generate(node));
        });
        foreach (var versionNumber in new[] { 4, 6 })
            await Case("Snell " + versionNumber, async () =>
            {
                var node = Node(new SnellServer { Version = versionNumber, Reuse = true });
                if (versionNumber == 4) { node.ObfsMode = "http"; node.ObfsHost = "snell.invalid"; }
                var root = await Generate(node);
                Equal(Out(root)["version"]!.GetValue<int>(), versionNumber, "Snell numeric version");
                Equal(Out(root)["psk"]!.GetValue<string>(), node.Password, "Snell psk");
                await Check(root);
            });
        await Case("AnyTLS sessions and metadata", async () =>
        {
            var node = Node(new AnytlsServer());
            node.Extra = """{"idle_session_check_interval":"15s","idle_session_timeout":"30s","min_idle_session":2,"client_metadata":"regression"}""";
            node.SingboxOptions.Outbound = Obj("""{"min_idle_session":3}""");
            var root = await Generate(node);
            Equal(Out(root)["min_idle_session"]!.GetValue<int>(), 3, "native session override");
            Equal(Out(root)["client_metadata"]!.GetValue<string>(), "regression", "metadata retained");
            await Check(root);
        });
        await Case("TUIC QUIC, congestion and UDP stream", async () =>
        {
            var node = Node(new TUICServer());
            node.Username = "11111111-1111-4111-8111-111111111111";
            node.ProtoExtra.Uot = true;
            node.SingboxOptions.Quic = Obj("""{"heartbeat":"10s","zero_rtt_handshake":false}""");
            var root = await Generate(node);
            Assert(Out(root)["udp_over_stream"]!.GetValue<bool>(), "TUIC UDP stream");
            Equal(Out(root)["congestion_control"]!.GetValue<string>(), "bbr", "TUIC default congestion");
            await Check(root);
        });
        foreach (var protocol in new[] { EConfigType.VMess, EConfigType.VLESS, EConfigType.Trojan })
            foreach (var (alias, canonical, transportType) in new (string, string, string?)[]
                     { ("raw", "tcp", null), ("websocket", "ws", "ws"), ("http", "h2", "http") })
                await Case($"{protocol} transport alias {alias}", async () =>
                {
                    Server node = protocol switch
                    {
                        EConfigType.VMess => new VMessServer(),
                        EConfigType.VLESS => new VLESSServer(),
                        _ => new TrojanServer()
                    };
                    Node(node);
                    node.Password = "11111111-1111-4111-8111-111111111111";
                    node.Network = alias;
                    node.RequestHost = "transport.invalid";
                    node.Path = "/alias";
                    var root = await Generate(node);
                    Equal(node.Network, alias, "generation preserves stored transport alias");
                    if (transportType == null)
                        Assert(Out(root)["transport"] == null, "raw alias uses plain TCP");
                    else
                    {
                        Equal(Out(root)["transport"]!["type"]!.GetValue<string>(), transportType, "alias transport type");
                        Equal(Out(root)["transport"]!["path"]!.GetValue<string>(), "/alias", "alias transport path");
                        var host = transportType == "ws" ? Out(root)["transport"]!["headers"]!["Host"] : Out(root)["transport"]!["host"]![0];
                        Equal(host!.GetValue<string>(), "transport.invalid", "alias transport host");
                    }
                    var canonicalNode = (Server)node.Clone();
                    canonicalNode.Network = canonical;
                    var canonicalRoot = await Generate(canonicalNode);
                    Assert(JsonNode.DeepEquals(Out(root), Out(canonicalRoot)), "alias matches canonical outbound");
                    await Check(root);
                });
        await Case("route.final and protocol identity stay authoritative", async () =>
        {
            var node = Node(new AnytlsServer());
            node.SingboxOptions.Root = Obj("""{"route":{"final":"invalid","rules":[{"ip_is_private":true,"action":"reject"}]}}""");
            node.SingboxOptions.Outbound = Obj("""{"tag":"invalid","type":"invalid"}""");
            var root = await Generate(node);
            Equal(root["route"]!["final"]!.GetValue<string>(), "proxy", "managed route.final");
            Equal(Out(root)["type"]!.GetValue<string>(), "anytls", "managed protocol");
            Equal(root["route"]!["rules"]!.AsArray().Count, 1, "native route rules preserved");
            await Check(root);
        });
        await Case("managed root sections cannot replace generated structures", async () =>
        {
            var node = Node(new NaiveServer());
            node.SingboxOptions.Root = Obj("""{"outbounds":[]}""");
            await Reject(node, "Root.outbounds");
        });
        var sourceIndex = Array.IndexOf(args, "--source");
        if (sourceIndex >= 0 && sourceIndex + 1 < args.Length)
            await Case("matching source constructor constraints", () => SourceChecks(args[sourceIndex + 1]));
        else
            Console.WriteLine("SKIP optional source assertions (pass -SingboxSourcePath).");

        File.WriteAllText("results.json", JsonSerializer.Serialize(new
        {
            Assembly = typeof(SingboxConfigUtils).Assembly.Location,
            AssemblySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(SingboxConfigUtils).Assembly.Location))),
            CoreSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Core))),
            Version = version.Output.Trim(), Cases = Results.Count, CoreChecks = checks, Failures = failures, Results
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"{Results.Count - failures}/{Results.Count} cases passed; {checks} fixed-core checks; {failures} failures.");
        return failures == 0 ? 0 : 1;
    }

    private static async Task Case(string name, Func<Task> action)
    {
        Global.Settings = new Setting();
        Global.Settings.OutboundDNS_Enabled = false;
        Global.Settings.V2RayConfig.CoreBasicItem.DefAllowInsecure = false;
        Global.Settings.V2RayConfig.CoreBasicItem.EnableFragment = false;
        Global.Settings.V2RayConfig.CoreBasicItem.MuxEnabled = false;
        try { await action(); Results.Add(new { Name = name, Passed = true }); Console.WriteLine("PASS " + name); }
        catch (Exception exception) { failures++; Results.Add(new { Name = name, Passed = false, Error = exception.Message }); Console.WriteLine("FAIL " + name + ": " + exception.Message); }
    }
    private static T Node<T>(T node) where T : Server
    {
        node.Core = ECoreType.Singbox;
        node.Address = "192.0.2.10";
        node.Port = 443;
        node.Password = "regression-fixture";
        node.Username = "regression";
        node.AllowInsecure = false;
        return node;
    }
    private static Hysteria2Server RealmNode()
    {
        var node = Node(new Hysteria2Server());
        node.Address = "";
        node.Port = 0;
        node.SingboxOptions.Outbound = Obj("""{"realm":{"server_url":"https://realm.invalid","realm_id":"regression","stun_servers":["192.0.2.20:3478","[2001:db8::20]:3479"]}}""");
        return node;
    }
    private static Task<JsonObject> Generate(Server node) => SingboxConfigUtils.GenerateClientConfigAsync(node);
    private static JsonObject Obj(string text) => JsonNode.Parse(text)!.AsObject();
    private static JsonObject Out(JsonObject root) => root["outbounds"]![0]!.AsObject();
    private static JsonObject End(JsonObject root) => root["endpoints"]![0]!.AsObject();
    private static void Endpoint(JsonObject root, string tag, string type)
    {
        Equal(root["outbounds"]!.AsArray().Count, 0, "endpoint is not obsolete outbound");
        Equal(root["route"]!["final"]!.GetValue<string>(), tag, "endpoint route.final");
        Equal(End(root)["tag"]!.GetValue<string>(), tag, "managed endpoint tag");
        Equal(End(root)["type"]!.GetValue<string>(), type, "managed endpoint type");
        Assert(!End(root)["system"]!.GetValue<bool>(), "endpoint cannot create system adapter");
    }
    private static void Targets(Server node, params (string Host, int? Port)[] expected)
    {
        var actual = CoreConnectionTargets.GetTargets(node).Select(target => (target.Host, target.Port)).ToArray();
        Assert(actual.SequenceEqual(expected), "targets differ: " + string.Join(", ", actual));
    }
    private static async Task Reject(Server node, string field)
    {
        try { await Generate(node); }
        catch (MessageException exception) { Assert(exception.Message.Contains(field, StringComparison.OrdinalIgnoreCase), "wrong validation field: " + exception.Message); return; }
        throw new InvalidOperationException("Expected validation rejection for " + field);
    }
    private static async Task Check(JsonObject root)
    {
        var file = Path.Combine(Sandbox, "cases", (++checks).ToString("D3") + ".json");
        File.WriteAllText(file, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var result = await RunCore("check", "-c", file);
        File.WriteAllText(Path.ChangeExtension(file, ".log"), result.Output);
        Assert(result.ExitCode == 0, "sing-box check failed: " + result.Output.Trim());
    }
    private static async Task<(int ExitCode, string Output)> RunCore(params string[] arguments)
    {
        var start = new ProcessStartInfo(Core) { WorkingDirectory = Sandbox, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot launch sandboxed core check.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); throw new InvalidOperationException("Sandboxed sing-box check timed out."); }
        return (process.ExitCode, await stdout + await stderr);
    }
    private static Task SourceChecks(string source)
    {
        string Read(string file) => File.ReadAllText(Path.Combine(source, file.Replace('/', Path.DirectorySeparatorChar)));
        var naive = Read("protocol/naive/outbound.go");
        Assert(naive.Contains("TrustedRootCertificates:  trustedRootCertificates") && naive.Contains("ECHConfigList:            echConfigList"), "Naive trusts roots and passes ECH to Cronet");
        Assert(!naive.Contains("options.TLS.Engine") && !naive.Contains("options.TLS.CertificatePublicKeySHA256"), "Cronet does not consume engine/pins");
        var hysteria = Read("option/hysteria2.go");
        Assert(hysteria.Contains("json:\"stun_servers\"") && hysteria.Contains("json:\"realm_id\"") && hysteria.Contains("json:\"hop_interval_max,omitempty\""), "Hysteria2 realm and max-hop option schema");
        var hysteriaDocs = Read("docs/configuration/outbound/hysteria2.md");
        Assert(hysteriaDocs.Contains("#### realm.stun_servers\n\n==Required==") && hysteriaDocs.Contains("#### realm.realm_id\n\n==Required=="), "source requires realm ID and STUN servers");
        var vpn = Read("option/openvpn.go");
        var vpnTls = vpn[vpn.IndexOf("type OpenVPNOutboundTLSOptions", StringComparison.Ordinal)..];
        Assert(vpnTls.Contains("json:\"certificate,omitempty\"") && !vpn.Contains("certificate_authority"), "OpenVPN native trust schema");
        Assert(Read("option/openconnect.go").Contains("json:\"certificate_authority,omitempty\""), "OpenConnect native trust schema");
        Assert(Read("protocol/hysteria2/outbound.go").Contains("realm conflicts with server, server_port, and server_ports"), "realm/direct mutual exclusion in constructor");
        return Task.CompletedTask;
    }
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Equal<T>(T actual, T expected, string message) => Assert(EqualityComparer<T>.Default.Equals(actual, expected), $"{message}: expected {expected}, got {actual}");
}
