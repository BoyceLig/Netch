using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Netch;
using Netch.Enums;
using Netch.JsonConverter;
using Netch.Models;
using Netch.Utils;

namespace Netch.ConnectivityHarness;

internal static class Program
{
    private static SmokeReport? _report;
    private static string _summary = "";
    private static string _phase = "sandbox";

    [STAThread]
    private static int Main(string[] args)
    {
        WindowsFormsSynchronizationContext.AutoInstall = false;
        try
        {
            var marker = RequireSandbox(args);
            _summary = Path.Combine(marker.OutputPath, "summary.json");
            _report = new SmokeReport
            {
                RunId = marker.RunId, AssemblyPath = marker.AssemblyPath,
                AssemblySha256 = marker.AssemblySha256, ManifestSha256 = marker.ManifestSha256,
                OutputPath = marker.OutputPath, StartupPath = AppContext.BaseDirectory,
                ModeTestsEnabled = marker.EnableModeTests,
                Elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator),
                ExpectedNodeTypes = Enum.GetValues<EConfigType>().Length
            };
            foreach (var type in Enum.GetValues<EConfigType>())
            foreach (var core in Enum.GetValues<ECoreType>().Where(core => core != ECoreType.Auto))
            {
                var supported = CoreCapabilities.Supports(type, core);
                if (supported) _report.ExpectedSupportedCells++;
                _report.Checks.Add(new CheckResult
                {
                    Name = "node-connectivity", NodeType = type.ToString(), Core = core.ToString(),
                    Status = supported ? "skipped" : "notApplicable",
                    Detail = supported ? "No dedicated fixture was supplied for this type and core." : "Not supported by CoreCapabilities."
                });
            }
            _report.Limitations.AddRange([
                "Node connectivity means an HTTP response through a real production core controller and its SOCKS listener, with exact status and body SHA-256 checks.",
                "One protocol fixture per supported type/core cell is required. Transport variants and every native Mihomo proxy subtype need separate coverage.",
                "Local fixtures exercise protocol handshakes and payloads on loopback; they do not prove remote Internet reachability or subscription availability.",
                "Mihomo TLS loopback fixtures use skip-cert-verify because its native single-proxy schema has no certificate pin field; all fixtures bind only to loopback.",
                "Application proxy and TUN require administrator privileges, an explicit mode switch, preinstalled matching drivers and a disposable Windows test environment.",
                "Mode DNS checks use raw UDP queries; Windows system resolver and IPv6 behavior require separate validation.",
                "ShareMode packet capture and external-device traffic remain separate acceptance tests."
            ]);
            Save();
            WaitForGate();
            _phase = "assembly-provenance";
            Evidence.Require(Hash(marker.AssemblyPath) == marker.AssemblySha256, "Common source assembly hash changed.");
            _report.LoadedAssemblySha256 = Hash(typeof(Netch.Forms.MainForm).Assembly.Location);
            Evidence.Require(_report.LoadedAssemblySha256 == marker.AssemblySha256, "Loaded assembly does not match the common build.");
            _phase = "isolated-settings";
            Global.Settings = new Setting
            {
                Language = "en-US", DetectionTick = 0, StartedPingInterval = -1,
                StartWhenOpened = false, RunAtStartup = false, CheckUpdateWhenOpened = false,
                UpdateServersWhenOpened = false, NoSupportDialog = true, GameProcessBoost = false,
                LocalAddress = IPAddress.Loopback.ToString(), OutboundDNS_Enabled = false
            };
            DelayTestHelper.Enabled = false;
            Directory.CreateDirectory(Path.Combine(Global.NetchDir, "data"));
            Directory.CreateDirectory(Path.Combine(Global.NetchDir, "logging"));
            // Controllers can publish status text, but normal form startup is never invoked.
            _phase = "status-context";
            i18N.Load("en-US");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            _phase = "network-checks";
            RunAsync(marker).GetAwaiter().GetResult();
            Evidence.Require(Hash(marker.AssemblyPath) == marker.AssemblySha256, "Common source assembly changed during the run.");
            if (!string.IsNullOrWhiteSpace(marker.ManifestPath))
                Evidence.Require(Hash(marker.ManifestPath) == marker.ManifestSha256, "Dedicated fixture manifest changed during the run.");
        }
        catch (Exception exception)
        {
            if (_report != null)
            {
                var sites = new StackTrace(exception, false).GetFrames().Take(6)
                    .Select(frame => frame.GetMethod()).OfType<System.Reflection.MethodBase>()
                    .Select(method => method.DeclaringType?.Name + "." + method.Name);
                _report.Error = "Network worker " + _phase + " failed (" + exception.GetType().Name + "; HRESULT=0x" + exception.HResult.ToString("X8") + "; " + string.Join(" / ", sites) + "). Private configuration and raw diagnostics are withheld.";
                Console.Error.WriteLine(_report.Error);
            }
            else Console.Error.WriteLine("Network worker sandbox preflight failed (" + exception.GetType().Name + ").");
        }
        finally
        {
            if (_report != null)
            {
                _report.CompletedUtc = DateTime.UtcNow;
                _report.Status = _report.Error != null || _report.Checks.Any(check => check.Status == "fail") ? "fail"
                    : _report.Checks.Any(check => check.Status == "skipped") ? "partial" : "pass";
                Save();
                Console.WriteLine($"{_report.Status.ToUpperInvariant()}: {_report.ExpectedNodeTypes} types, {_report.ExpectedSupportedCells} supported cells; " +
                    $"{_report.Checks.Count(check => check.Name == "node-connectivity" && check.Status == "pass")} node cells passed. Evidence: {_report.OutputPath}");
            }
        }
        return _report?.Status switch { "pass" => 0, "partial" => 2, _ => 1 };
    }

    private static async Task RunAsync(SandboxMarker marker)
    {
        var external = ReadManifest(marker);
        var infrastructure = new CheckResult { Name = "local-fixtures", Status = "fail", Detail = "Local fixture startup did not complete." };
        _report!.Checks.Add(infrastructure);
        LocalFixtures? local = null;
        try
        {
            local = await LocalFixtures.StartAsync(AppContext.BaseDirectory);
            infrastructure.Status = "pass";
            infrastructure.Detail = "Real protocol servers and restricted HTTP/UDP/DNS responders started on loopback.";
        }
        catch (Exception exception)
        {
            infrastructure.FailureCategory = "fixture-start";
            infrastructure.Detail = "Local fixture startup failed (" + exception.GetType().Name + ").";
        }
        Save();
        try
        {
            foreach (var result in _report.Checks.Where(check => check.Name == "node-connectivity" && check.Status != "notApplicable").ToArray())
            {
                var type = Enum.Parse<EConfigType>(result.NodeType!);
                var core = Enum.Parse<ECoreType>(result.Core!);
                // An explicitly supplied fixture overrides the built-in sample for that cell.
                var fixture = external?.Nodes.FirstOrDefault(node => Matches(node, type, core));
                var probe = external?.Probe;
                if (fixture == null)
                {
                    fixture = local?.Nodes.FirstOrDefault(node => Matches(node, type, core));
                    probe = local?.NewProbe();
                }
                if (fixture != null && probe != null) await CheckNodeAsync(result, fixture, core, probe, local?.Network);
                Save();
            }
            if (local != null)
                await ModeChecks.RunAsync(_report, local.Network, marker.ProbeExecutable, marker.EnableModeTests, Save);
            else
                foreach (var core in Enum.GetValues<ECoreType>().Where(core => core != ECoreType.Auto))
                foreach (var mode in new[] { "application-proxy", "tun" })
                    _report.Checks.Add(new CheckResult { Name = mode, Core = core.ToString(), Detail = "Controlled network fixture did not start." });
        }
        finally
        {
            if (local != null)
            {
                var cleanup = new CheckResult { Name = "fixture-cleanup", Status = "pass", Detail = "Local server processes, listeners and secret fixture files were closed." };
                _report.Checks.Add(cleanup);
                try { await local.DisposeAsync(); }
                catch (Exception exception)
                {
                    cleanup.Status = "fail";
                    cleanup.FailureCategory = "cleanup";
                    cleanup.Detail = "Local fixture cleanup failed (" + exception.GetType().Name + ").";
                }
            }
            Save();
        }
    }

    private static bool Matches(FixtureNode fixture, EConfigType type, ECoreType core) =>
        fixture.Server.ConfigType == type && (fixture.Cores == null || fixture.Cores.Contains(core));

    private static async Task CheckNodeAsync(CheckResult result, FixtureNode fixture, ECoreType core, ProbeSpec probe, ControlledNetwork? network)
    {
        var clock = Stopwatch.StartNew();
        var phase = "configuration";
        CoreSession? session = null;
        result.FixtureId = fixture.Id;
        result.Status = "fail";
        Console.WriteLine($"RUN node {result.NodeType} / {core} / {fixture.Id}");
        try
        {
            await CoreSession.ValidateAsync(fixture.Server, core);
            Evidence.Pass(result, "configuration", "Production generator output was accepted by the pinned core.");
            phase = "controller-start";
            session = await CoreSession.StartAsync(fixture.Server, core);
            Evidence.Pass(result, "controller-start", "Production controller started and its returned SOCKS listener accepted a connection.");
            phase = "http-traffic";
            byte[] responseBody;
            int responseStatus;
            if (probe.Nonce != null)
            {
                var (status, body) = await ReadControlledProbeAsync(result, session.Socks.Port, core, probe, network!);
                responseStatus = status;
                responseBody = body;
            }
            else
            {
                result.HttpProbeAttempts = 1;
                using var handler = new SocketsHttpHandler
                {
                    UseProxy = false, AllowAutoRedirect = false,
                    ConnectTimeout = TimeSpan.FromSeconds(8), MaxResponseHeadersLength = 16,
                    ConnectCallback = (context, token) => ConnectThroughSocksAsync(
                        session.Socks.Port, context.DnsEndPoint.Host, context.DnsEndPoint.Port, token)
                };
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var response = await client.GetAsync(probe.Url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                responseStatus = (int)response.StatusCode;
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var body = new MemoryStream();
                var buffer = new byte[4096];
                int count;
                while ((count = await stream.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    Evidence.Require(body.Length + count <= 65536, "Probe response exceeded 64 KiB.");
                    body.Write(buffer, 0, count);
                }
                responseBody = body.ToArray();
            }
            Evidence.Require(responseStatus == probe.ExpectedStatus, "Unexpected HTTP status from dedicated probe.");
            Evidence.Require(Convert.ToHexString(SHA256.HashData(responseBody)).Equals(probe.ExpectedBodySha256, StringComparison.OrdinalIgnoreCase),
                "Probe response body hash did not match.");
            Evidence.Pass(result, "http-traffic", "HTTP status and body SHA-256 match through the controller SOCKS endpoint.");
            result.Status = "pass";
            result.Detail = "Real protocol handshake and HTTP payload verified.";
        }
        catch (Exception exception)
        {
            var location = new StackTrace(exception, false).GetFrames()?
                .Select(frame => frame.GetMethod()).OfType<System.Reflection.MethodBase>()
                .FirstOrDefault(method => method.DeclaringType?.Namespace is { } value &&
                    (value.StartsWith("Netch.Servers.", StringComparison.Ordinal) || value.StartsWith("Netch.Utils.", StringComparison.Ordinal)));
            var safeLocation = location == null ? exception.GetType().Name
                : (location.DeclaringType?.Name ?? "Netch") + "." + location.Name;
            var safeMessage = exception switch
            {
                MessageException message => SafeCoreField(message.Message),
                EvidenceException assertion => assertion.Message,
                ProbeReadException read => read.Category,
                _ when exception.GetBaseException() is SocketException socket => exception.GetType().Name + "/" + socket.SocketErrorCode,
                _ => exception.GetBaseException().GetType().Name
            };
            var receipt = phase == "http-traffic" && probe.Nonce != null
                ? ";backendReceipt=" + (network?.Saw("http", probe.Nonce) == true)
                : "";
            result.FailureCategory = phase + "/" + safeLocation + receipt;
            result.Detail = phase + " failed (" + safeMessage + receipt + "). Raw configuration and credentials are withheld.";
            result.Steps.Add(new(phase, "fail", result.Detail));
        }
        finally
        {
            if (session != null)
            {
                try
                {
                    await session.DisposeAsync();
                    Evidence.Pass(result, "cleanup", "Core exited and its TCP/UDP listener ports can be rebound.");
                }
                catch (Exception exception)
                {
                    result.Status = "fail";
                    result.FailureCategory = "cleanup";
                    result.Detail = "Core cleanup failed (" + exception.GetType().Name + ").";
                    result.Steps.Add(new("cleanup", "fail", result.Detail));
                }
            }
            result.DurationSeconds = Math.Round(clock.Elapsed.TotalSeconds, 3);
        }
        Console.WriteLine($"{result.Status.ToUpperInvariant()} node {result.NodeType} / {core}: {result.Detail}");
    }

    private static string SafeCoreField(string message)
    {
        var match = Regex.Match(message ?? "", "（字段 ([A-Za-z_][A-Za-z0-9_.\\[\\]-]{0,119})）", RegexOptions.CultureInvariant);
        return match.Success ? "MessageException/field:" + match.Groups[1].Value : "MessageException";
    }

    private static async Task<(int Status, byte[] Body)> ReadControlledProbeAsync(
        CheckResult result, int proxyPort, ECoreType core, ProbeSpec probe, ControlledNetwork network)
    {
        var uri = new Uri(probe.Url);
        var request = Encoding.ASCII.GetBytes($"GET {uri.PathAndQuery} HTTP/1.1\r\nHost: {uri.Host}:{uri.Port}\r\nConnection: close\r\n\r\n");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        result.HttpProbeAttempts = 0;
        while (true)
        {
            if (result.HttpProbeAttempts > 0)
                Evidence.Require(!network.Saw("http", probe.Nonce!), "The controlled backend received the request but its response did not complete.");
            result.HttpProbeAttempts++;
            try
            {
                using var stream = await ConnectThroughSocksAsync(proxyPort, uri.Host, uri.Port, deadline.Token);
                if (result.HttpProbeAttempts > 1)
                    Evidence.Require(!network.Saw("http", probe.Nonce!), "The controlled backend received the request but its response did not complete.");
                await stream.WriteAsync(request, deadline.Token);
                var response = await ReadHttpResponseAsync(stream, deadline.Token);
                Evidence.Require(network.Saw("http", probe.Nonce!), "The controlled backend did not observe the real node HTTP request.");
                return response;
            }
            catch (Exception exception) when (core == ECoreType.Mihomo &&
                !deadline.IsCancellationRequested && !network.Saw("http", probe.Nonce!) &&
                IsStartupConnectionFailure(exception))
            {
                // Pinned Mihomo opens SOCKS before enabling its tunnel. Retry the
                // same nonce only until the real backend sees it, within one deadline.
                await Task.Delay(50, deadline.Token);
            }
        }
    }

    private static bool IsStartupConnectionFailure(Exception exception) => exception.GetBaseException() switch
    {
        EndOfStreamException => true,
        SocketException socket => socket.SocketErrorCode is SocketError.ConnectionAborted or
            SocketError.ConnectionReset or SocketError.ConnectionRefused or SocketError.Shutdown,
        _ => false
    };

    private static async ValueTask<Stream> ConnectThroughSocksAsync(int proxyPort, string host, int port, CancellationToken cancellationToken)
    {
        var client = new TcpClient(AddressFamily.InterNetwork);
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, proxyPort, cancellationToken);
            var stream = client.GetStream();
            await stream.WriteAsync(new byte[] { 5, 1, 0 }, cancellationToken);
            var method = new byte[2];
            await stream.ReadExactlyAsync(method, cancellationToken);
            Evidence.Require(method[0] == 5 && method[1] == 0, "Local core SOCKS authentication method is unsupported.");

            byte[] address;
            byte atyp;
            if (IPAddress.TryParse(host, out var ip))
            {
                address = ip.GetAddressBytes();
                atyp = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? (byte)1 : (byte)4;
            }
            else
            {
                address = System.Text.Encoding.ASCII.GetBytes(new System.Globalization.IdnMapping().GetAscii(host));
                Evidence.Require(address.Length is > 0 and <= 255, "Probe hostname is invalid.");
                atyp = 3;
            }
            var request = new byte[(atyp == 3 ? 7 : 6) + address.Length];
            request[0] = 5; request[1] = 1; request[2] = 0; request[3] = atyp;
            var offset = 4;
            if (atyp == 3) request[offset++] = checked((byte)address.Length);
            address.CopyTo(request, offset);
            offset += address.Length;
            request[offset++] = (byte)(port >> 8);
            request[offset] = (byte)port;
            await stream.WriteAsync(request, cancellationToken);
            var reply = new byte[4];
            await stream.ReadExactlyAsync(reply, cancellationToken);
            Evidence.Require(reply[0] == 5 && reply[1] == 0, "Node did not establish the controlled probe SOCKS tunnel.");
            var remaining = reply[3] switch
            {
                1 => 4,
                4 => 16,
                3 => await ReadDomainLengthAsync(stream, cancellationToken),
                _ => throw new InvalidDataException("Core returned an invalid SOCKS reply address.")
            };
            var bound = new byte[remaining + 2];
            await stream.ReadExactlyAsync(bound, cancellationToken);
            return new SocketOwnedStream(stream, client);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<(int Status, byte[] Body)> ReadHttpResponseAsync(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            using var headerBytes = new MemoryStream();
            var single = new byte[1];
            while (headerBytes.Length < 8192)
            {
                var count = await stream.ReadAsync(single.AsMemory(), cancellationToken);
                if (count == 0) throw new EndOfStreamException("Controlled HTTP response header ended early.");
                headerBytes.WriteByte(single[0]);
                var data = headerBytes.GetBuffer();
                var length = checked((int)headerBytes.Length);
                if (length >= 4 && data[length - 4] == 13 && data[length - 3] == 10 && data[length - 2] == 13 && data[length - 1] == 10)
                    break;
            }
            Evidence.Require(headerBytes.Length < 8192, "Controlled HTTP response header exceeded its limit.");
            var lines = Encoding.ASCII.GetString(headerBytes.GetBuffer(), 0, checked((int)headerBytes.Length))
                .Split("\r\n", StringSplitOptions.None);
            var statusLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var status = 0;
            Evidence.Require(statusLine.Length >= 2 && int.TryParse(statusLine[1], out status), "Controlled HTTP status was invalid.");
            var contentLengths = lines.Skip(1).Where(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                .Select(line => int.TryParse(line[15..].Trim(), out var length) ? length : -1).ToArray();
            Evidence.Require(contentLengths.Length == 1 && contentLengths[0] is >= 0 and <= 65536 &&
                !lines.Any(line => line.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase)),
                "Controlled HTTP response framing was invalid.");
            var body = new byte[contentLengths[0]];
            await stream.ReadExactlyAsync(body, cancellationToken);
            return (status, body);
        }
        catch (Exception exception)
        {
            var baseException = exception.GetBaseException();
            throw new ProbeReadException(baseException switch
            {
                SocketException socket => "socket/" + socket.SocketErrorCode,
                IOException => "io/connection-aborted-or-reset",
                OperationCanceledException => "read/timeout",
                EvidenceException assertion => "assertion/" + assertion.Message,
                _ => "http/response-read-failed/" + baseException.GetType().Name
            }, exception);
        }
    }

    private static async Task<int> ReadDomainLengthAsync(Stream stream, CancellationToken cancellationToken)
    {
        var length = new byte[1];
        await stream.ReadExactlyAsync(length, cancellationToken);
        return length[0];
    }

    private sealed class SocketOwnedStream(Stream inner, TcpClient client) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => inner.WriteAsync(buffer, cancellationToken);
        protected override void Dispose(bool disposing) { if (disposing) { inner.Dispose(); client.Dispose(); } base.Dispose(disposing); }
        public override async ValueTask DisposeAsync() { await inner.DisposeAsync(); client.Dispose(); GC.SuppressFinalize(this); }
    }

    private sealed class FixtureManifest
    {
        public int SchemaVersion { get; set; }
        public ProbeSpec Probe { get; set; } = null!;
        public List<FixtureNode> Nodes { get; set; } = [];
    }

    private static FixtureManifest? ReadManifest(SandboxMarker marker)
    {
        if (string.IsNullOrWhiteSpace(marker.ManifestPath)) return null;
        Evidence.Require(Hash(marker.ManifestPath) == marker.ManifestSha256, "Fixture manifest hash mismatch.");
        Evidence.Require(new FileInfo(marker.ManifestPath).Length <= 4 * 1024 * 1024, "Fixture manifest is too large.");
        var options = new JsonSerializerOptions(Evidence.Json);
        options.Converters.Add(new ServerConverterWithTypeDiscriminator());
        var manifest = JsonSerializer.Deserialize<FixtureManifest>(File.ReadAllText(marker.ManifestPath), options)
            ?? throw new InvalidDataException("Missing fixture manifest.");
        Evidence.Require(manifest.SchemaVersion == 1 && manifest.Probe != null && manifest.Nodes.Count > 0, "Invalid fixture manifest schema.");
        var probe = manifest.Probe;
        Evidence.Require(probe.Nonce == null, "External probes may not claim a local controlled-backend nonce.");
        Evidence.Require(Uri.TryCreate(probe.Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
            uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && probe.ExpectedStatus is >= 200 and <= 299 &&
            Regex.IsMatch(probe.ExpectedBodySha256 ?? "", "^[a-fA-F0-9]{64}$"), "Probe requires an HTTP(S) URL, 2xx status and exact SHA-256.");
        Evidence.Require(manifest.Nodes.Select(node => node.Id).Distinct(StringComparer.Ordinal).Count() == manifest.Nodes.Count, "Fixture IDs must be unique.");
        foreach (var fixture in manifest.Nodes)
        {
            Evidence.Require(Regex.IsMatch(fixture.Id ?? "", "^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$") && fixture.Server != null,
                "Fixture IDs must be safe opaque identifiers and include a server object.");
            if (fixture.Cores != null)
                Evidence.Require(fixture.Cores.Length > 0 && fixture.Cores.All(core => CoreCapabilities.Supports(fixture.Server.ConfigType, core)), "Invalid fixture core selection.");
        }
        return manifest;
    }

    private static SandboxMarker RequireSandbox(string[] args)
    {
        Evidence.Require(args.Length == 2 && args[0] == "--output" && Path.IsPathFullyQualified(args[1]), "Use Run.ps1 to launch the worker.");
        var root = Path.GetFullPath(AppContext.BaseDirectory);
        var temp = Path.GetFullPath(Path.GetTempPath());
        // Run.ps1 gives the worker a nested temporary directory, so require the
        // sandbox marker and immutable assembly hashes as well as containment.
        var marker = JsonSerializer.Deserialize<SandboxMarker>(File.ReadAllText(Path.Combine(root, ".network-smoke-sandbox.json")), Evidence.Json)!;
        Evidence.Require(marker != null && Path.GetFullPath(marker.OutputPath) == Path.GetFullPath(args[1]) &&
            root.StartsWith(Path.GetDirectoryName(temp.TrimEnd(Path.DirectorySeparatorChar))! + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "Invalid worker sandbox marker or startup path.");
        using (new FileStream(Path.Combine(root, ".network-smoke-claimed"), FileMode.CreateNew)) { }
        Evidence.Require(!File.Exists(Path.Combine(root, "data", "settings.json")), "User settings must never enter the worker.");
        return marker;
    }

    private static void WaitForGate()
    {
        var clock = Stopwatch.StartNew();
        var gate = Path.Combine(AppContext.BaseDirectory, ".network-smoke-parent-ready");
        while (!File.Exists(gate))
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException("Parent job assignment gate was not released.");
            Thread.Sleep(25);
        }
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static void Save()
    {
        if (_report == null || _summary.Length == 0) return;
        var next = _summary + ".next";
        File.WriteAllText(next, JsonSerializer.Serialize(_report, Evidence.Json));
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(next, _summary, true);
                return;
            }
            catch (Exception exception) when (attempt < 5 &&
                exception is IOException or UnauthorizedAccessException &&
                (exception.HResult & 0xffff) is 5 or 32 or 33)
            {
                Thread.Sleep(50 << attempt);
            }
        }
    }
}
