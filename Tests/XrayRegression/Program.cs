using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Netch;
using Netch.Enums;
using Netch.Forms;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;

internal static class Program
{
    private static string _xray = "";
    private static string _cases = "";
    private static int _checks;
    private static int _coreChecks;
    private static string _currentCase = "startup";
    private const string TestId = "11111111-1111-4111-8111-111111111111";
    // Deliberately public synthetic bytes, never production key material.
    private static readonly string TestKey = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static readonly string Encryption = "mlkem768x25519plus.native.0rtt." + TestKey;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length != 2) throw new InvalidOperationException("Expected Xray executable and isolated cases directory.");
            _xray = Path.GetFullPath(args[0]);
            _cases = Path.GetFullPath(args[1]);
            Directory.CreateDirectory(_cases);
            var version = InvokeCore(["version"]);
            Check(version.ExitCode == 0 && version.Output.StartsWith("Xray " + CoreCapabilities.XrayVersion + " ", StringComparison.Ordinal), "exact bundled version");
            Console.WriteLine(version.Output.Split('\n')[0].Trim());
            Reset();
            TestCapabilitiesAndAliases();
            TestXdrive();
            TestXhttp();
            TestTlsAndReality();
            TestDnsAndSocket();
            TestMasksAndLegacyProtocols();
            TestOwnershipAndTypes();
            Console.WriteLine($"PASS: {_checks} Xray/core assertions; {_coreChecks} actual Xray {CoreCapabilities.XrayVersion} configuration checks.");
            Console.WriteLine("Core -test checks schema and construction; no remote service handshake or traffic was attempted.");
            return 0;
        }
        catch (Exception ex)
        {
            // Native errors may include credentials; print only the controlled case and exception type.
            Console.Error.WriteLine($"FAIL: {_currentCase} ({ex.GetType().Name}). {ex.Data["assertion"] ?? "No configuration or native-core payload is logged."}");
            return 1;
        }
    }

    private static void Reset()
    {
        Global.Settings = new Setting();
        Global.Settings.OutboundDNS_Enabled = false;
        Global.Settings.LocalAddress = "127.0.0.1";
        Global.Settings.Socks5LocalPort = 32123;
        Global.Settings.V2RayConfig.CoreBasicItem.DefAllowInsecure = false;
    }

    private static void Check(bool value, string assertion)
    {
        _checks++;
        if (!value)
        {
            var error = new InvalidOperationException();
            error.Data["assertion"] = assertion;
            throw error;
        }
    }

    private static JsonObject Obj(string json) => JsonNode.Parse(json)!.AsObject();
    private static JsonObject Outbound(JsonObject config) => config["outbounds"]![0]!.AsObject();
    private static JsonObject Stream(JsonObject config) => Outbound(config)["streamSettings"]!.AsObject();
    private static JsonObject Generate(Server server) => V2rayConfigUtils.GenerateClientConfigAsync(server).GetAwaiter().GetResult();
    private static VLESSServer Vless(string network = "tcp") => new()
    {
        Core = ECoreType.Xray, Address = "192.0.2.10", Port = 443, Password = TestId,
        Network = network, StreamSecurity = "tls", Sni = "example.com", Fingerprint = "chrome",
        ProtoExtra = new ProtocolExtraItem { VlessEncryption = "none" }
    };

    private static VLESSServer Drive(string service = "local")
    {
        var server = Vless("xdrive");
        server.ProtoExtra.VlessEncryption = Encryption;
        server.XrayOptions.Transport = new JsonObject { ["service"] = service, ["remoteFolder"] = "synthetic-folder" };
        return server;
    }

    private static JsonObject Positive(string name, Server server, Action<JsonObject>? assertions = null)
    {
        _currentCase = name;
        var config = Generate(server);
        assertions?.Invoke(config);
        CoreCheck(name, config, true);
        return config;
    }

    private static void Negative(string name, Server server, string expected)
    {
        _currentCase = name;
        try { Generate(server); }
        catch (MessageException error)
        {
            Check(error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase), "controlled actionable rejection category");
            Check(!error.Message.Contains("synthetic-confidential-value", StringComparison.Ordinal), "validation omits confidential values");
            return;
        }
        Check(false, "invalid profile must be rejected before starting Xray");
    }

    private static void CoreCheck(string name, JsonObject config, bool accepted)
    {
        _currentCase = name;
        var path = Path.Combine(_cases, name + ".json");
        File.WriteAllText(path, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var result = InvokeCore(["run", "-test", "-config", path]);
        _coreChecks++;
        Check((result.ExitCode == 0) == accepted, accepted ? "bundled Xray must accept generated config" : "bundled Xray must reject invalid native config");
    }

    private static (int ExitCode, string Output) InvokeCore(string[] arguments)
    {
        var start = new ProcessStartInfo(_xray) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = _cases };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(15000))
        {
            process.Kill(entireProcessTree: true); // Only the exact test child process created above.
            throw new TimeoutException();
        }
        return (process.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
    }

    private static void TestCapabilitiesAndAliases()
    {
        foreach (var (alias, canonical) in new[] { (" RAW ", "tcp"), ("MKCP", "kcp"), ("WebSocket", "ws"), ("SplitHTTP", "xhttp"), ("", "tcp") })
        {
            var server = Vless(alias);
            _currentCase = "alias-capability-" + canonical;
            CoreCapabilities.Validate(server, ECoreType.Xray);
            Positive("alias-" + canonical, server, config =>
            {
                Check(Stream(config)["network"]!.GetValue<string>() == canonical, "alias normalized before capability and generation");
                Check(server.Network == alias, "alias normalization does not mutate stored profile");
            });
        }
        foreach (var removed in new[] { "h2", "H3", "HTTP", "quic" }) Negative("removed-" + removed.ToLowerInvariant(), Vless(removed), "removed");
        foreach (var type in new[] { EConfigType.VMess, EConfigType.Trojan })
        {
            Server server = type == EConfigType.VMess ? new VMessServer() : new TrojanServer();
            server.Core = ECoreType.Xray; server.Address = "192.0.2.10"; server.Port = 443; server.Network = "xdrive";
            Negative("xdrive-protocol-" + type, server, "VLESS");
            Check(!CoreCapabilities.AvailableTransports(type, ECoreType.Xray).Contains("xdrive"), "non-VLESS chooser excludes XDRIVE");
        }
        Check(CoreCapabilities.AvailableTransports(EConfigType.VLESS, ECoreType.Xray).Contains("xdrive"), "VLESS Xray chooser includes XDRIVE");
        Check(!CoreCapabilities.AvailableTransports(EConfigType.VLESS, ECoreType.Singbox).Contains("xdrive"), "sing-box chooser excludes XDRIVE");
        Check(!CoreCapabilities.AvailableTransports(EConfigType.VLESS, ECoreType.Xray).Contains("quic"), "Xray chooser excludes removed QUIC");
        Check(CoreCapabilities.AvailableTransports(EConfigType.VLESS, ECoreType.Singbox).Contains("quic"), "sing-box chooser retains native QUIC");
        Check(CoreCapabilities.NormalizeTransport("http", ECoreType.Singbox) == "h2", "sing-box HTTP alias uses native HTTP branch");
        var rejected = Vless("splithttp"); rejected.Core = ECoreType.Singbox;
        _currentCase = "singbox-xhttp-alias-reject";
        try { CoreCapabilities.Validate(rejected, ECoreType.Singbox); Check(false, "sing-box must reject XHTTP alias"); }
        catch (MessageException) { Check(true, "sing-box explicitly rejects XHTTP alias"); }
    }

    private static void TestXdrive()
    {
        var local = Drive(); local.MuxEnabled = false;
        var localConfig = Positive("xdrive-local", local, config =>
        {
            var mux = Outbound(config)["mux"]!;
            Check(mux["enabled"]!.GetValue<bool>(), "XDRIVE enables mandatory mux independently of normal node preference");
            Check(mux["concurrency"]!.GetValue<int>() >= 0 && mux["xudpConcurrency"]!.GetValue<int>() >= 0, "XDRIVE default concurrency nonnegative");
            Check(Outbound(config)["settings"]!["encryption"]!.GetValue<string>() == Encryption, "VLESS encryption generated at source-correct account scope");
        });
        var none = Drive(); none.ProtoExtra.VlessEncryption = "none"; Negative("xdrive-no-encryption", none, "encryption");
        var flow = Drive(); flow.ProtoExtra.Flow = "xtls-rprx-vision"; Negative("xdrive-flow", flow, "flow");
        var testpre = Drive(); testpre.XrayOptions.Outbound = new JsonObject { ["testpre"] = 1 }; Negative("xdrive-testpre", testpre, "numeric");
        foreach (var (name, mux) in new[]
        {
            ("disabled", "{\"enabled\":false}"), ("negative-tcp", "{\"concurrency\":-1}"),
            ("negative-xudp", "{\"xudpConcurrency\":-1}"), ("skip-udp443", "{\"xudpProxyUDP443\":\"skip\"}")
        })
        {
            var bad = Drive(); bad.XrayOptions.Multiplex = Obj(mux); Negative("xdrive-mux-" + name, bad, "requires");
            var native = (JsonObject)localConfig.DeepClone(); CoreProfileOptions.MergeObject(Outbound(native)["mux"]!.AsObject(), Obj(mux)); CoreCheck("native-xdrive-mux-" + name, native, false);
        }
        var zero = Drive(); zero.XrayOptions.Multiplex = Obj("{\"enabled\":true,\"concurrency\":0,\"xudpConcurrency\":0,\"xudpProxyUDP443\":\"allow\"}"); Positive("xdrive-zero-concurrency", zero);
        var inherited = Drive();
        Global.Settings.V2RayConfig.Advanced.Multiplex = Obj("{\"enabled\":false,\"concurrency\":-1}");
        inherited.XrayOptions.Multiplex = Obj("{\"enabled\":true,\"concurrency\":2}");
        Positive("xdrive-node-mux-overrides-global", inherited);
        Global.Settings.V2RayConfig.Advanced = new CoreProfileOptions();
        var overwritten = Drive(); overwritten.XrayOptions.Outbound = new JsonObject { ["encryption"] = "none" }; Negative("xdrive-merged-encryption", overwritten, "encryption");
        var legacy = Drive(); legacy.XrayOptions.Outbound = Obj($$"""{"vnext":[{"address":"192.0.2.12","port":443,"users":[{"id":"{{TestId}}","encryption":"{{Encryption}}"}]}]}""");
        Positive("xdrive-legacy-vnext", legacy, config => Check(!Outbound(config)["settings"]!.AsObject().ContainsKey("address"), "legacy native override cannot be ignored by simplified generated address"));
        foreach (var service in new[] { "google-drive", "Google Drive" })
        {
            var drive = Drive(service); drive.XrayOptions.Transport!["secrets"] = new JsonArray("fixture-client", "fixture-client-secret", "fixture-refresh");
            Positive("xdrive-" + service.Replace(' ', '-').ToLowerInvariant(), drive, config => Check(Stream(config)["xdriveSettings"]!["service"]!.GetValue<string>() == "google-drive", "official deprecated service alias normalized"));
        }
        var missing = Drive("google-drive"); Negative("xdrive-drive-missing-secrets", missing, "secrets");
        var template = Drive("template");
        template.XrayOptions.Transport!["template"] = Obj("{\"put\":{\"url\":\"https://example.com/{name}\",\"method\":\"PUT\"},\"get\":{\"url\":\"https://example.com/{name}\"},\"delete\":{\"url\":\"https://example.com/{name}\",\"method\":\"DELETE\"},\"list\":{\"url\":\"https://example.com/\",\"namesRegex\":\"(entry)\"},\"retry\":{\"status\":[429,503]}}");
        Positive("xdrive-template-object", template, config => Check(Stream(config)["xdriveSettings"]!["template"] is JsonObject, "template emits a native JSON object"));
        var oldTemplate = (VLESSServer)template.Clone(); oldTemplate.XrayOptions.Transport!["template"] = template.XrayOptions.Transport!["template"]!.ToJsonString();
        Positive("xdrive-template-legacy-string", oldTemplate, config => Check(Stream(config)["xdriveSettings"]!["template"] is JsonObject, "legacy template JSON text migrates to object"));
        var badTemplate = Drive("template"); badTemplate.XrayOptions.Transport!["template"] = new JsonArray(); Negative("xdrive-template-array", badTemplate, "template object");
        var s3 = Drive("s3"); s3.XrayOptions.Transport!["secrets"] = new JsonArray("fixture-access", "fixture-secret");
        s3.XrayOptions.Transport["s3"] = Obj("{\"endpoint\":\"https://s3.example.com\",\"region\":\"us-east-1\",\"bucket\":\"fixture-bucket\",\"pathStyle\":true}");
        Positive("xdrive-s3", s3);
        var badS3 = (VLESSServer)s3.Clone(); badS3.XrayOptions.Transport!["s3"]!["endpoint"] = "https://user:synthetic-confidential-value@example.com"; Negative("xdrive-s3-url-credentials", badS3, "endpoint");
        var h3 = Drive("google-drive"); h3.Alpn = "h3"; h3.XrayOptions.Transport!["secrets"] = new JsonArray("fixture-client", "fixture-client-secret", "fixture-refresh");
        h3.XrayOptions.Quic = Obj("{\"congestion\":\"bbr\",\"bbrProfile\":\"aggressive\"}"); Positive("xdrive-google-h3", h3);
        var brutal = (VLESSServer)h3.Clone(); brutal.XrayOptions.Quic!["congestion"] = "brutal"; Negative("xdrive-h3-brutal", brutal, "brutal");
        var mixed = (VLESSServer)h3.Clone(); mixed.Alpn = "h3,h2"; Negative("xdrive-mixed-h3-alpn", mixed, "ALPN");
        var masked = (VLESSServer)h3.Clone(); masked.XrayOptions.FinalMask = Obj("{\"udp\":[{\"type\":\"salamander\",\"settings\":{\"password\":\"fixture\"}}]}"); Negative("xdrive-google-h3-mask", masked, "only the noise");
    }

    private static void TestXhttp()
    {
        var server = Vless("xhttp"); server.HeaderType = "packet-up"; server.Path = "/legacy";
        server.Extra = "{\"xPaddingBytes\":\"100-200\",\"headers\":{\"X-Original\":\"keep\"},\"scMinPostsIntervalMs\":12}";
        Global.Settings.V2RayConfig.Advanced.Transport = Obj("{\"headers\":{\"X-Default\":\"default\"},\"xmux\":{\"maxConnections\":2,\"hMaxRequestTimes\":\"300-500\"}}");
        server.XrayOptions.Transport = Obj("{\"path\":\"/node\",\"extra\":{\"uplinkHTTPMethod\":\"GET\",\"uplinkDataPlacement\":\"header\",\"sessionIDPlacement\":\"query\",\"seqPlacement\":\"header\"},\"headers\":{\"X-Node\":\"node\"}}");
        var before = server.XrayOptions.Transport.ToJsonString();
        Positive("xhttp-merged-extra", server, config =>
        {
            var http = Stream(config)["xhttpSettings"]!.AsObject();
            Check(!http.ContainsKey("extra"), "XHTTP legacy Extra flattened before generation");
            Check(http["path"]!.GetValue<string>() == "/node" && http["uplinkHTTPMethod"]!.GetValue<string>() == "GET", "direct and Extra fields both reach native settings");
            Check(http["headers"]!.AsObject().Count == 3, "legacy/global/node headers deep merge");
            Check(server.XrayOptions.Transport.ToJsonString() == before, "effective merge cannot mutate node JSON");
        });
        Global.Settings.V2RayConfig.Advanced = new CoreProfileOptions();
        var download = Vless("xhttp"); download.HeaderType = "stream-up";
        download.XrayOptions.Transport = Obj("{\"downloadSettings\":{\"address\":\"192.0.2.11\",\"port\":8443,\"network\":\"splithttp\",\"security\":\"tls\",\"tlsSettings\":{\"serverName\":\"download.example.com\",\"fingerprint\":\"chrome\"},\"splithttpSettings\":{\"path\":\"/down\",\"mode\":\"packet-up\"}}}");
        Positive("xhttp-independent-download", download, config => Check(Stream(config)["xhttpSettings"]!["downloadSettings"]!["network"]!.GetValue<string>() == "xhttp", "nested stream alias normalized"));
        var streamOne = (VLESSServer)download.Clone(); streamOne.HeaderType = "stream-one"; Negative("xhttp-stream-one-download", streamOne, "downloadSettings");
        foreach (var (name, json, expected) in new[]
        {
            ("host-header", "{\"headers\":{\"Host\":\"example.com\"}}", "host"),
            ("h2-server-only", "{\"h2Params\":{\"MaxConcurrentStreams\":10}}", "server"),
            ("range-object", "{\"xPaddingBytes\":{\"from\":1,\"to\":2}}", "range"),
            ("unknown", "{\"future\":\"synthetic-confidential-value\"}", "supported"),
            ("xmux-conflict", "{\"xmux\":{\"maxConnections\":2,\"maxConcurrency\":2}}", "maxConcurrency"),
            ("nonpacket-get", "{\"mode\":\"stream-up\",\"uplinkHTTPMethod\":\"GET\"}", "packet-up")
        })
        {
            var bad = Vless("xhttp"); bad.XrayOptions.Transport = Obj(json); Negative("xhttp-" + name, bad, expected);
        }
        var invalidExtra = Vless("xhttp"); invalidExtra.Extra = "{\"token\": invalid"; Negative("xhttp-malformed-legacy-extra", invalidExtra, "invalid JSON");
    }

    private static void TestTlsAndReality()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=example.com", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var pem = certificate.ExportCertificatePem();
        var certHash = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        var publicKeyPin = Convert.ToBase64String(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));
        Check(certHash.Length == 64 && publicKeyPin.Length == 44 && certHash != publicKeyPin, "full-certificate hex and public-key Base64 hashes have distinct semantics");
        var trusted = Vless(); trusted.Cert = pem; trusted.AllowInsecure = true;
        Positive("tls-pem-trust", trusted, config =>
        {
            var tls = Stream(config)["tlsSettings"]!;
            Check(tls["certificates"]![0]!["usage"]!.GetValue<string>() == "verify", "PEM emitted as trusted verification certificate");
            Check(tls["disableSystemRoot"]!.GetValue<bool>() && tls["allowInsecure"] == null, "PEM trust does not skip verification");
        });
        var pinned = Vless(); pinned.CertSha = string.Join(":", certHash.Chunk(2).Select(c => new string(c)));
        Positive("tls-full-cert-pin", pinned, config => Check(Stream(config)["tlsSettings"]!["pinnedPeerCertSha256"]!.GetValue<string>() == pinned.CertSha, "pin string retained with colon syntax"));
        using var editor = new CoreOptionsEditor(ECoreType.Xray, new CoreProfileOptions());
        ((TextBox)editor.Controls.Find("TlspinnedPeerCertSha256Field", true).Single()).Text = certHash + "," + certHash;
        var common = Vless(); common.XrayOptions = editor.ReadOptions(); Positive("tls-common-editor-pin", common, config => Check(Stream(config)["tlsSettings"]!["pinnedPeerCertSha256"] is JsonValue, "common editor pin stays native comma-separated string"));
        var wrongPin = Vless(); wrongPin.CertSha = publicKeyPin; Negative("tls-public-key-pin-rejected", wrongPin, "certificate hashes");
        var invalidPem = Vless(); invalidPem.Cert = "synthetic-confidential-value"; Negative("tls-invalid-pem", invalidPem, "PEM");
        var options = Vless(); options.XrayOptions.Tls = Obj("{\"minVersion\":\"1.2\",\"maxVersion\":\"1.3\",\"enableSessionResumption\":true,\"useSystemCA\":true,\"curvePreferences\":[\"X25519\",\"CurveP256\"],\"verifyPeerCertByName\":\"example.com,other.example.com\",\"echSockopt\":{\"tcpFastOpen\":true,\"domainStrategy\":\"UseIPv4\"}}"); Positive("tls-client-options", options);
        foreach (var (name, json, expected) in new[]
        {
            ("allow-insecure", "{\"allowInsecure\":false}", "allowInsecure"),
            ("old-pin", "{\"pinnedPeerCertificatePublicKeySha256\":[\"fixture\"]}", "pin"),
            ("ech-force-query", "{\"echForceQuery\":\"full\"}", "removed"),
            ("invalid-version", "{\"minVersion\":\"1.9\"}", "enum"),
            ("ignored-curve", "{\"curvePreferences\":[\"not-a-curve\"]}", "ignore"),
            ("pin-array", "{\"pinnedPeerCertSha256\":[\"fixture\"]}", "type")
        }) { var bad = Vless(); bad.XrayOptions.Tls = Obj(json); Negative("tls-" + name, bad, expected); }
        var reality = Vless(); reality.StreamSecurity = "reality"; reality.PublicKey = TestKey; reality.ShortId = "0123"; reality.SpiderX = "/probe"; reality.Mldsa65Verify = Convert.ToBase64String(new byte[1952]).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Positive("reality-client", reality);
        var keyAlias = (VLESSServer)reality.Clone(); keyAlias.XrayOptions.Tls = new JsonObject { ["password"] = TestKey }; Positive("reality-password-alias", keyAlias);
        var badKey = (VLESSServer)reality.Clone(); badKey.PublicKey = new string('1', 64); Negative("reality-hex-key", badKey, "base64url");
        var badShort = (VLESSServer)reality.Clone(); badShort.ShortId = "123"; Negative("reality-odd-short-id", badShort, "shortId");
        var incompatible = (VLESSServer)reality.Clone(); incompatible.Network = "ws"; Negative("reality-unsupported-transport", incompatible, "REALITY");
    }

    private static void TestDnsAndSocket()
    {
        var dns = Vless();
        dns.XrayOptions.Dns = Obj("{\"hosts\":{\"example.com\":[\"192.0.2.1\",\"192.0.2.2\"],\"other.example.com\":\"192.0.2.3\"},\"queryStrategy\":\"UseSystem\",\"serveStale\":true,\"serveExpiredTTL\":30,\"enableParallelQuery\":true,\"servers\":[{\"id\":\"fixture\",\"address\":\"1.1.1.1\",\"queryStrategy\":\"use_ipv4\",\"timeoutMs\":1234,\"serveStale\":true,\"unexpectedIPs\":[\"*\"],\"expectedIPs\":[\"192.0.2.0/24\"]}]}");
        Positive("dns-hosts-and-policies", dns, config => Check(config["dns"]!["hosts"]!.AsObject().Count == 2, "DNS hosts object survives validation"));
        foreach (var (name, json, expected) in new[]
        {
            ("host-type", "{\"hosts\":{\"example.com\":123}}", "hosts"),
            ("silent-strategy", "{\"queryStrategy\":\"UseIPv4v6\"}", "queryStrategy"),
            ("script-conflict", "{\"script\":\"fixture\",\"enableParallelQuery\":true}", "script"),
            ("server-script-conflict", "{\"script\":\"fixture\",\"servers\":[{\"address\":\"1.1.1.1\",\"finalQuery\":true}]}", "script")
        }) { var bad = Vless(); bad.XrayOptions.Dns = Obj(json); Negative("dns-" + name, bad, expected); }
        var dial = Vless(); dial.XrayOptions.Dial = Obj("{\"tcpFastOpen\":true,\"tcpKeepAliveInterval\":15,\"tcpKeepAliveIdle\":30,\"domainStrategy\":\"UseIPv4\",\"happyEyeballs\":{\"prioritizeIPv6\":false,\"tryDelayMs\":250,\"interleave\":1,\"maxConcurrentTry\":4}}"); Positive("socket-windows-client", dial);
        var disableKeepAlive = Vless(); disableKeepAlive.XrayOptions.Dial = Obj("{\"tcpKeepAliveInterval\":-1,\"tcpKeepAliveIdle\":-1}"); Positive("socket-disable-keepalive", disableKeepAlive);
        foreach (var (name, json, expected) in new[]
        {
            ("tcp-no-delay", "{\"tcpNoDelay\":true}", "supported"),
            ("windows-congestion", "{\"tcpCongestion\":\"bbr\"}", "Windows"),
            ("windows-mark", "{\"mark\":1}", "Windows"),
            ("custom-string", "{\"customSockopt\":[{\"type\":\"str\",\"opt\":\"1\",\"value\":\"fixture\"}]}", "Windows"),
            ("keepalive-signs", "{\"tcpKeepAliveIdle\":10,\"tcpKeepAliveInterval\":-1}", "sign")
        }) { var bad = Vless(); bad.XrayOptions.Dial = Obj(json); Negative("socket-" + name, bad, expected); }
    }

    private static void TestMasksAndLegacyProtocols()
    {
        var fragment = Vless(); fragment.XrayOptions.FinalMask = Obj("{\"tcp\":[{\"type\":\"fragment\",\"settings\":{\"packets\":\"tlshello\",\"length\":\"100-200\",\"delay\":\"5-10\",\"maxSplit\":2}}]}"); Positive("mask-tls-fragment", fragment);
        var hy = new Hysteria2Server { Core = ECoreType.Xray, Address = "192.0.2.10", Port = 443, Password = "fixture-auth", StreamSecurity = "tls", Sni = "example.com", Fingerprint = "chrome" };
        hy.ProtoExtra.UpMbps = 10; hy.ProtoExtra.DownMbps = 20; hy.ProtoExtra.Ports = "443,8443-8445"; hy.ProtoExtra.HopInterval = "10"; hy.ProtoExtra.Obfs = "gecko"; hy.ProtoExtra.GeckoMinPacketSize = "100"; hy.ProtoExtra.GeckoMaxPacketSize = "1200";
        Positive("hysteria-quic-gecko-hop", hy, config =>
        {
            var stream = Stream(config);
            Check(stream["hysteriaSettings"]!["auth"]!.GetValue<string>() == "fixture-auth", "Hysteria auth stays on stream transport");
            Check(stream["finalmask"]!["quicParams"]!["brutalDown"]!.GetValue<string>() == "20mbps", "Hysteria download bandwidth maps independently");
            Check(stream["finalmask"]!["udp"]!.AsArray().Any(mask => mask!["type"]!.GetValue<string>() == "udphop"), "all hopping ports preserved");
        });
        var realm = (Hysteria2Server)hy.Clone(); realm.ProtoExtra.Ports = null; realm.XrayOptions.FinalMask = Obj("{\"udp\":[{\"type\":\"realm\",\"settings\":{\"url\":\"realm://fixture-token@realm.example.com/fixture-id\",\"stunServers\":[\"stun.example.com:3478\"]}}]}"); Positive("mask-realm", realm);
        var masks = (Hysteria2Server)hy.Clone(); masks.ProtoExtra.Ports = null; masks.ProtoExtra.Obfs = "salamander"; masks.ProtoExtra.GeckoMinPacketSize = null; masks.ProtoExtra.GeckoMaxPacketSize = null;
        masks.XrayOptions.FinalMask = Obj("{\"udp\":[{\"type\":\"noise\",\"settings\":{\"noise\":[{\"rand\":\"10-20\",\"delay\":\"1-3\"}]}},{\"type\":\"sudoku\",\"settings\":{\"password\":\"fixture\",\"padding_min\":10,\"padding_max\":20}}]}"); Positive("mask-noise-range-and-sudoku-alias", masks);
        var kcp = Vless("mkcp"); kcp.StreamSecurity = "none"; kcp.ProtoExtra.VlessEncryption = Encryption; kcp.HeaderType = "wechat-video"; kcp.Path = "fixture-mkcp-seed";
        Positive("mkcp-legacy-mask-migration", kcp, config =>
        {
            Check(Stream(config)["kcpSettings"]!["header"] == null, "removed KCP header not emitted");
            Check(Stream(config)["finalmask"]!["udp"]!.AsArray().Count == 2, "legacy KCP header and seed migrated to masks");
        });
        var wireguard = new WireGuardServer { Core = ECoreType.Xray, Address = "192.0.2.10", Port = 51820, Password = Convert.ToBase64String(new byte[32]) };
        wireguard.ProtoExtra.WgPublicKey = Convert.ToBase64String(Enumerable.Repeat((byte)1, 32).ToArray()); wireguard.ProtoExtra.WgInterfaceAddress = "10.0.0.2/32"; wireguard.ProtoExtra.WgReserved = "1,2,3";
        Positive("wireguard-source-key-and-reserved", wireguard, config => Check(Outbound(config)["settings"]!["reserved"]!.AsArray().Count == 3, "reserved uses numeric bytes"));
        var badReserved = (WireGuardServer)wireguard.Clone(); badReserved.ProtoExtra.WgReserved = "1,256,3"; Negative("wireguard-invalid-reserved", badReserved, "reserved");
        var ws = Vless("ws"); ws.XrayOptions.Transport = Obj("{\"headers\":{\"X-Test\":\"value\"},\"heartbeatPeriod\":30}"); Positive("websocket-native-headers", ws);
        var upgrade = Vless("httpupgrade"); upgrade.XrayOptions.Transport = Obj("{\"headers\":{\"X-Test\":\"value\"}}"); Positive("httpupgrade-native-headers", upgrade);
        var grpc = Vless("grpc"); grpc.XrayOptions.Transport = Obj("{\"serviceName\":\"fixture-service\",\"user_agent\":\"fixture-agent\"}"); Positive("grpc-user-agent", grpc);
    }

    private static void TestOwnershipAndTypes()
    {
        foreach (var field in new[] { "inbounds", "outbounds", "endpoints", "api", "transport" })
        {
            var bad = Vless(); bad.XrayOptions.Root = new JsonObject { [field] = new JsonObject() }; Negative("root-managed-" + field, bad, field == "transport" ? "Root" : "Root");
        }
        var unknown = Vless(); unknown.XrayOptions.Transport = Obj("{\"future\":\"synthetic-confidential-value\"}"); Negative("unknown-raw-transport", unknown, "supported");
        var badType = Vless(); badType.XrayOptions.Multiplex = Obj("{\"enabled\":\"true\"}"); Negative("mux-wrong-type", badType, "boolean");
        var removedRoot = Vless(); removedRoot.XrayOptions.Root = Obj("{\"reverse\":{}}"); Negative("root-removed-reverse", removedRoot, "removed");
        var basic = Positive("ownership-baseline", Vless());
        Check(basic["inbounds"]!.AsArray().Count == 1 && basic["outbounds"]!.AsArray().Count == 1, "Netch keeps inbound/outbound ownership");
    }
}
