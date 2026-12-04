using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Netch;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;

// Extracted/adapted from the historical temporary Regression harness. Deliberately
// only subscription and issue4 checks: no Guard children, core startup or live app.
internal static class Program
{
    private static int _checks;
    private static readonly List<object> Results = new();
    private static JsonSerializerOptions Options => Global.NewCustomJsonSerializerOptions();
    private static Server Parse(string text) => ShareLink.ParseText(text).Single();
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Options);
    private static void Check(bool condition, string message)
    {
        _checks++;
        if (!condition) throw new InvalidOperationException(message);
    }

    [STAThread]
    private static async Task<int> Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            var directory = Path.GetFullPath(AppContext.BaseDirectory);
            var temporary = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!directory.StartsWith(temporary, StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(Path.Combine(directory, ".historical-app-regression-sandbox")) || Directory.Exists(Path.Combine(directory, "data")))
                throw new InvalidOperationException("Use Run.ps1 to create a fresh temporary sandbox.");
            Directory.SetCurrentDirectory(directory);
            Check(Path.GetFullPath(typeof(Server).Assembly.Location).StartsWith(directory, StringComparison.OrdinalIgnoreCase), "Netch assembly was not copied into sandbox");
            Check(Path.GetFullPath(Global.NetchDir).TrimEnd('\\') == directory.TrimEnd('\\'), "Netch paths escaped process sandbox");
            var artifacts = Path.Combine(directory, "artifacts");
            Directory.CreateDirectory(artifacts);
            var failures = 0;
            foreach (var (name, run) in new (string, Func<string, Task>)[]
            {
                ("historical subscriptions", CheckSubscriptionsAsync),
                ("issue4 Xray TLS migration and AnyTLS", CheckXrayTlsMigrationAsync)
            })
            {
                var before = _checks;
                try
                {
                    await run(artifacts).WaitAsync(TimeSpan.FromSeconds(45));
                    Results.Add(new { Name = name, Passed = true, Assertions = _checks - before });
                    Console.WriteLine($"PASS {name} ({_checks - before} assertions)");
                }
                catch (Exception error)
                {
                    failures++;
                    Results.Add(new { Name = name, Passed = false, Assertions = _checks - before, Error = error.ToString() });
                    Console.Error.WriteLine($"FAIL {name}: {error.GetType().Name}: {error.Message}");
                }
            }
            await File.WriteAllTextAsync(Path.Combine(directory, "results.json"), JsonSerializer.Serialize(new
            {
                Assembly = typeof(Server).Assembly.Location,
                Sha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(typeof(Server).Assembly.Location))),
                Assertions = _checks, Cases = Results
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"HistoricalAppRegression: {2 - failures} passed, {failures} failed, {_checks} assertions (including 2 sandbox checks).");
            Console.WriteLine("Subscription HTTP is loopback-only; config generation is offline; no live app/core/native routing is exercised.");
            return failures == 0 ? 0 : 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Historical harness failed: {error.GetType().Name}: {error.Message}");
            return 1;
        }
    }

    private static async Task CheckSubscriptionsAsync(string outputDirectory)
    {
        const string token = "synthetic-subscription-token";
        const string password = "synthetic-node-password";
        const string userAgent = "TestAgent/1.0 (synthetic-ua-marker)";
        const string first = $"socks5://test:{password}@127.0.0.1:1080#test";
        const string second = "http://127.0.0.1:8080#valid";
        const string plain = $"{first}\r\n{second}\r\n ";
        var standard = Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
        var urlSafe = ShareLink.URLSafeBase64Encode(plain);
        Check(ShareLink.ParseText($"\uFEFF   {first}  \r\n\t{second}").Count == 2, "BOM/whitespace broke plain links");
        Check(ShareLink.ParseText(standard).Count == 2, "Padded standard Base64 failed");
        Check(ShareLink.ParseText(standard.TrimEnd('=')).Count == 2, "Unpadded standard Base64 failed");
        Check(ShareLink.ParseText(ShareLink.URLSafeBase64Encode(plain.Insert(0, "\uFEFF"))).Count == 2, "Decoded BOM prevented import");
        Check(ShareLink.ParseText($"\uFEFF\t{standard.Insert(17, "\r\n")}").Count == 2, "Wrapped standard Base64 failed");
        var wrapped = "\uFEFF\t" + string.Join("\r\n ", urlSafe.Chunk(35).Select(chunk => new string(chunk)));
        Check(ShareLink.ParseText(wrapped).Count == 2, "Wrapped/unpadded URL-safe Base64 failed");
        Check(ShareLink.URLSafeBase64Decode(" \uFEFF 8J\r\n-Yvw\t") == "\U0001F63F", "URL-safe alphabet/padding not normalized");
        Check(ShareLink.ParseText($"# note\r\nunrecognized note https://example.invalid\r\nunknown://{token}\r\nNetch://?{token}\r\n{first}").Count == 1,
            "Notes/unknown schemes/malformed links prevented valid import");

        var settings = Global.Settings;
        var previousLogger = Serilog.Log.Logger;
        var update = typeof(SubscriptionUtil).GetMethod("UpdateServerCoreAsync", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("Subscription regression hook no longer exists");
        var outputLog = Path.Combine(outputDirectory, "subscriptions.log");
        using (var logger = Serilog.FileLoggerConfigurationExtensions.File(new Serilog.LoggerConfiguration().WriteTo, outputLog).CreateLogger())
        {
            Serilog.Log.Logger = logger;
            try
            {
                Global.Settings = new Setting();
                var old = new SocksServer { Address = "127.0.0.1", Port = 1081, Group = "fixture" };
                var other = new SocksServer { Address = "127.0.0.1", Port = 1082, Group = "other" };
                Global.Settings.Server.AddRange([old, other]);
                async Task<int> UpdateFromLoopbackAsync(string status, string mediaType, string body)
                {
                    using var listener = new TcpListener(IPAddress.Loopback, 0);
                    listener.Start();
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    var endpoint = (IPEndPoint)listener.LocalEndpoint;
                    var item = new Subscription { Link = $"http://127.0.0.1:{endpoint.Port}/test?token={token}", Remark = old.Group, UserAgent = userAgent };
                    async Task ReplyAsync()
                    {
                        using var client = await listener.AcceptTcpClientAsync(cts.Token);
                        await using var stream = client.GetStream();
                        using var reader = new StreamReader(stream, leaveOpen: true);
                        while (await reader.ReadLineAsync(cts.Token) is { Length: > 0 }) { }
                        var bytes = Encoding.UTF8.GetBytes(body);
                        var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {mediaType}; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(header, cts.Token);
                        await stream.WriteAsync(bytes, cts.Token);
                    }
                    var reply = ReplyAsync();
                    try { return await ((Task<int>)update.Invoke(null, [item, 3, null])!).WaitAsync(cts.Token); }
                    finally { await reply; }
                }
                foreach (var (status, type, body, expected) in new[]
                {
                    ("200 OK", "text/html", $"<!DOCTYPE html>\n<p>{token}</p>", "no recognizable"),
                    ("200 OK", "application/x-yaml", $"mixed-port: 7890\nproxies:\n- name: {token}", "no recognizable"),
                    ("200 OK", "application/json", $"{{\"outbounds\": [], \"token\": \"{token}\"}}", "no recognizable"),
                    ("200 OK", "text/plain", " \r\n\uFEFF\t", "no recognizable"),
                    ("200 OK", "text/plain", $"invalid scheme {token}://data\n{token}://data\nNetch://?{token}", "no recognizable"),
                    ("403 Forbidden", "text/plain", first, "HTTP 403")
                })
                {
                    var message = string.Empty;
                    try { await UpdateFromLoopbackAsync(status, type, body); }
                    catch (MessageException error) { message = error.Message; }
                    Check(message.Contains(expected), $"Expected safe failure for {status}, {type}");
                    Check(Global.Settings.Server.SequenceEqual([old, other]), "Failed subscription changed existing nodes");
                }
                Check(await UpdateFromLoopbackAsync("200 OK", "text/plain", wrapped) == 2, "Valid subscription did not update");
                Check(Global.Settings.Server.Count == 3 && Global.Settings.Server.Contains(other) && !Global.Settings.Server.Contains(old) &&
                    Global.Settings.Server.Count(server => server.Group == old.Group) == 2, "Successful update replaced wrong nodes");
            }
            finally { Global.Settings = settings; Serilog.Log.Logger = previousLogger; }
        }
        var log = await File.ReadAllTextAsync(outputLog);
        Check(log.Contains("Index: 3, HTTP: 200, Content-Type: text/html") && log.Contains("input: Markup-like") &&
            log.Contains("input: Clash YAML-like") && log.Contains("input: JSON-like") && log.Contains("input: Empty") && log.Contains("Base64: true"),
            "Subscription log did not distinguish response types/Base64");
        Check(log.Contains("non-link lines: 1, rejected links: 2") && !log.Contains("UriFormatException"), "Invalid URI input lacks numerical summary");
        Check(!log.Contains(token) && !log.Contains(password) && !log.Contains("synthetic-ua-marker") && !log.Contains("127.0.0.1"),
            "Subscription logs exposed credentials/addresses/user-agent");
    }

    private static async Task CheckXrayTlsMigrationAsync(string outputDirectory)
    {
        var previousSettings = Global.Settings;
        var previousLogger = Serilog.Log.Logger;
        var warningLog = Path.Combine(outputDirectory, "issue4-tls-warnings.log");
        using var key = RSA.Create(2048);
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=example.invalid", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var certificatePin = Convert.ToHexString(SHA256.HashData(certificate.RawData));
        using (var logger = Serilog.FileLoggerConfigurationExtensions.File(new Serilog.LoggerConfiguration().WriteTo, warningLog).CreateLogger())
        {
            Serilog.Log.Logger = logger;
            try
            {
                Global.Settings = new Setting { OutboundDNS_Enabled = false };
                var server = new TrojanServer
                {
                    Address = "127.0.0.1", Port = 443, Password = "synthetic-test-only", StreamSecurity = "tls", Sni = "example.invalid"
                };
                async Task<JsonElement> GenerateAsync(string name)
                {
                    var config = Json(await V2rayConfigUtils.GenerateClientConfigAsync(server));
                    Check(!config.GetRawText().Contains("allowInsecure"), "Removed allowInsecure serialized into Xray config");
                    await File.WriteAllTextAsync(Path.Combine(outputDirectory, $"issue4-xray-{name}.json"), config.GetRawText());
                    return config.GetProperty("outbounds")[0].GetProperty("streamSettings").GetProperty("tlsSettings");
                }
                var tls = await GenerateAsync("default");
                Check(!tls.TryGetProperty("pinnedPeerCertSha256", out _) && tls.GetProperty("serverName").GetString() == server.Sni, "Normal TLS verification replaced by fake pin or lost SNI");
                server.AllowInsecure = true;
                tls = await GenerateAsync("node-insecure");
                Check(!tls.TryGetProperty("pinnedPeerCertSha256", out _) && server.AllowInsecure == true, "Legacy insecure setting generated fake pin or changed saved node");
                Global.Settings.V2RayConfig.CoreBasicItem.DefAllowInsecure = true;
                server.AllowInsecure = null;
                await GenerateAsync("global-insecure");
                server.AllowInsecure = false;
                await GenerateAsync("node-verified");
                server.AllowInsecure = true;
                server.CertSha = certificatePin;
                tls = await GenerateAsync("pinned");
                Check(tls.GetProperty("pinnedPeerCertSha256").GetString() == certificatePin, "Configured certificate pin dropped");
                server.Cert = certificate.ExportCertificatePem();
                tls = await GenerateAsync("pem");
                Check(tls.GetProperty("disableSystemRoot").GetBoolean() && tls.GetProperty("certificates").GetArrayLength() == 1 &&
                    !tls.TryGetProperty("pinnedPeerCertSha256", out _), "PEM trust or pin precedence changed");
                var anytls = Parse("anytls://synthetic-test-only@127.0.0.1:443?sni=example.invalid");
                foreach (var allowInsecure in new[] { false, true })
                {
                    anytls.AllowInsecure = allowInsecure;
                    var config = Json(await SingboxConfigUtils.GenerateClientConfigAsync(anytls));
                    var outbound = config.GetProperty("outbounds")[0];
                    // Current sing-box output omits false, which preserves verified TLS.
                    var insecure = outbound.GetProperty("tls").TryGetProperty("insecure", out var flag) && flag.GetBoolean();
                    Check(outbound.GetProperty("type").GetString() == "anytls" && insecure == allowInsecure,
                        "AnyTLS sing-box TLS behavior changed");
                    Check(!config.GetRawText().Contains("allowInsecure"), "Xray-only option leaked into sing-box");
                    await File.WriteAllTextAsync(Path.Combine(outputDirectory, $"issue4-anytls-{allowInsecure}.json"), config.GetRawText());
                }
            }
            finally { Global.Settings = previousSettings; Serilog.Log.Logger = previousLogger; }
        }
        var warnings = await File.ReadAllTextAsync(warningLog);
        Check(warnings.Split("Xray no longer supports skipping TLS certificate verification.").Length - 1 == 2,
            "Missing migration warning or warning emitted despite explicit verification/pin/PEM");
        Check(!warnings.Contains("synthetic-test-only") && !warnings.Contains("example.invalid"), "TLS warning exposed node data");
    }
}
