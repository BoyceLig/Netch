using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Daemon;
using Google.Protobuf;
using Netch.Services;

static class RealDaemonChecks
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private const string Prefix = "/daemon.StartedService/";
    private static int _checks;
    private static string _stage = "initialization";
    private static void Assert(bool value, string label)
    {
        if (!value) throw new Exception("Real-daemon assertion failed: " + label);
        _checks++;
    }
    public static async Task RunAsync(string executable, string workingDirectory)
    {
        try
        {
            var before = SHA256.HashData(await File.ReadAllBytesAsync(executable));
            Assert(!Directory.EnumerateFileSystemEntries(workingDirectory).Any(), "working directory initially empty");
            await VerifyTargetAsync(executable, workingDirectory);
            await ProtocolAsync(executable, workingDirectory);
            await MissingEndpointAsync(executable, workingDirectory, true);
            await MissingEndpointAsync(executable, workingDirectory, false);
            Assert(!Directory.EnumerateFileSystemEntries(workingDirectory).Any(), "no configuration, API secret, cache, or logs persisted");
            Assert(before.SequenceEqual(SHA256.HashData(await File.ReadAllBytesAsync(executable))), "target executable unchanged");
            Console.WriteLine($"PASS: {_checks} real sing-box 1.14.7 API/protocol/lifecycle assertions; loopback-only, no endpoints or remote traffic.");
        }
        catch (Exception exception)
        {
            // Never emit raw process output, gRPC details, configuration, or secrets.
            Console.WriteLine(exception.Message.StartsWith("Real-daemon assertion failed:")
                ? exception.Message : $"Real-daemon checks failed at {_stage} after {_checks} assertions ({exception.GetType().Name}).");
            Environment.ExitCode = 1;
        }
    }
    private static async Task VerifyTargetAsync(string executable, string workingDirectory)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                WorkingDirectory = workingDirectory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            }
        };
        process.StartInfo.ArgumentList.Add("version");
        process.Start();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(Limit);
            var version = await output;
            Assert(process.ExitCode == 0 && (await error).Length == 0, "target version command succeeds without stderr");
            Assert(version.Split('\n')[0].Trim() == "sing-box version 1.14.7", "refuse older output copies or a different core version");
            Assert(version.Contains("with_openvpn", StringComparison.Ordinal) && version.Contains("with_openconnect", StringComparison.Ordinal), "target includes both VPN feature tags");
        }
        finally
        {
            if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync().WaitAsync(Limit); }
        }
    }
    private static void RequireApiOnlyConfiguration(JsonObject root)
    {
        // Never run a real endpoint, TUN, route/DNS setup, remote service, or other
        // external configuration even if a future fixture is changed by mistake.
        if (root["endpoints"] != null || root["route"] != null || root["dns"] != null || root["experimental"] != null ||
            root["log"]?["disabled"]?.GetValue<bool>() != true ||
            root["inbounds"] is not JsonArray inbounds || inbounds.Count != 1 ||
            inbounds[0]?["type"]?.GetValue<string>() != "mixed" || inbounds[0]?["listen"]?.GetValue<string>() != "127.0.0.1" ||
            root["services"] is not JsonArray services || services.Count != 1 ||
            services[0]?["type"]?.GetValue<string>() != "api" || services[0]?["listen"]?.GetValue<string>() != "127.0.0.1" ||
            services[0]?["dashboard"]?.GetValue<bool>() != false ||
            root["outbounds"] is not JsonArray outbounds || outbounds.Count != 1 || outbounds[0]?["type"]?.GetValue<string>() != "direct")
            throw new Exception("Real-daemon assertion failed: refuse anything except the fixed API-only loopback configuration");
    }
    private static JsonObject Root() => new()
    {
        ["log"] = new JsonObject { ["disabled"] = true },
        ["inbounds"] = new JsonArray(new JsonObject { ["type"] = "mixed", ["tag"] = "isolated-loopback", ["listen"] = "127.0.0.1", ["listen_port"] = 0 }),
        ["outbounds"] = new JsonArray(new JsonObject { ["type"] = "direct", ["tag"] = "direct" })
    };
    private static async Task ProtocolAsync(string executable, string workingDirectory)
    {
        var root = Root();
        using var reserve = new TcpListener(IPAddress.Loopback, 0);
        reserve.Start();
        var port = ((IPEndPoint)reserve.LocalEndpoint).Port;
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        EndpointAuthenticationService.MergeManagedApi(root, port, secret);
        Assert(root["endpoints"] == null, "daemon configuration has no VPN endpoint");
        Assert(root["inbounds"][0]["listen"].GetValue<string>() == "127.0.0.1", "inbound restricted to loopback");
        Assert(root["services"][0]["dashboard"].GetValue<bool>() == false, "dashboard disabled");
        await CheckAsync(executable, workingDirectory, root);
        reserve.Stop();
        await using var daemon = await DaemonProcess.StartAsync(executable, workingDirectory, root);
        using var client = Client(port, secret);
        await ReadyAsync(client, daemon);
        var version = await UnaryAsync(client, "GetVersion", Array.Empty<byte>());
        Assert(version.Status == 0 && version.Data.Count == 1, "GetVersion data and successful completion");
        Assert(Daemon.Version.Parser.ParseFrom(version.Data.Single()).Version_ == "1.14.7", "API version comes from actual 1.14.7 target");
        Assert(version.Trailers == 1 && !version.HeaderStatus, "successful unary uses gRPC-Web body trailer");
        using (var response = await client.GetAsync("/"))
            Assert(response.StatusCode == HttpStatusCode.NotFound, "disabled dashboard returns HTTP 404");
        var paths = new[]
        {
            "SubscribeOpenVPNStatus", "SubmitOpenVPNChallengeResponse", "CancelOpenVPNChallenge",
            "SubscribeOpenConnectStatus", "SubmitOpenConnectAuthResponse", "CancelOpenConnectAuthChallenge"
        };
        foreach (var authorization in new string[] { null, "invalid-test-bearer" })
        {
            using var unauthorized = Client(port, authorization);
            foreach (var method in paths)
            {
                var rejected = await UnaryAsync(unauthorized, method, Array.Empty<byte>());
                Assert(rejected.Status == 16, method + " rejects absent or invalid bearer");
                Assert(rejected.HeaderStatus && rejected.Data.Count == 0, method + " returns trailers-only authentication status in HTTP headers");
            }
        }
        foreach (var openVpn in new[] { true, false })
        {
            var submission = EndpointAuthenticationProtocol.EncodeSubmission("isolated-missing", new EndpointAuthenticationChallenge { Id = "isolated-challenge", Kind = "form" }, new EndpointAuthenticationResponse(), openVpn);
            var result = await UnaryAsync(client, openVpn ? "SubmitOpenVPNChallengeResponse" : "SubmitOpenConnectAuthResponse", submission);
            Assert(result.Status == 5, "registered submit method resolves missing endpoint as NotFound");
            Assert(result.HeaderStatus && result.Data.Count == 0, "missing-endpoint error is headers-only, not a body trailer");
            var cancel = await UnaryAsync(client, openVpn ? "CancelOpenVPNChallenge" : "CancelOpenConnectAuthChallenge", EndpointAuthenticationProtocol.EncodeCancel("isolated-missing", "isolated-challenge"));
            Assert(cancel.Status == 5, "registered cancel method resolves missing endpoint as NotFound");
            await SubscribeCancelAsync(client, openVpn);
        }
        var unknown = await UnaryAsync(client, "IsolatedUnknownMethod", Array.Empty<byte>());
        Assert(unknown.Status == 12, "unknown method returns Unimplemented");
        await SubscribeCoreExitAsync(client, daemon);
        await daemon.DisposeAsync();
        Assert(daemon.OutputEmpty, "API-only daemon emitted no raw output");
        AssertPortReleased(port);
    }
    private static async Task SubscribeCancelAsync(HttpClient client, bool openVpn)
    {
        using var stop = new CancellationTokenSource(Limit);
        using var request = Request(openVpn ? "SubscribeOpenVPNStatus" : "SubscribeOpenConnectStatus", Array.Empty<byte>());
        _stage = (openVpn ? "OpenVPN" : "OpenConnect") + " status subscription headers";
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop.Token);
        Assert(response.IsSuccessStatusCode && response.Content.Headers.ContentType.MediaType == "application/grpc-web+proto", "HTTP/1.1 binary gRPC-Web status stream accepted");
        Assert(!response.Headers.Contains("grpc-status"), "live status stream is not already complete");
        await using var stream = await response.Content.ReadAsStreamAsync(stop.Token);
        _stage = (openVpn ? "OpenVPN" : "OpenConnect") + " initial status frame";
        var first = await EndpointAuthenticationProtocol.ReadFrameAsync(stream, stop.Token);
        Assert(first.HasValue && !first.Value.Trailer, "first status stream message is a data frame");
        Assert(EndpointAuthenticationProtocol.DecodeStatus(first.Value.Payload, openVpn).Count == 0, "API-only status update has no endpoints and never means connected");
        using var readStop = new CancellationTokenSource();
        var read = EndpointAuthenticationProtocol.ReadFrameAsync(stream, readStop.Token);
        Assert(!read.IsCompleted, "status subscription remains open while idle");
        await readStop.CancelAsync();
        try { await read.WaitAsync(Limit); Assert(false, "pending stream read must cancel"); }
        catch (OperationCanceledException) { Assert(true, "pending real status read canceled"); }
        response.Dispose();
        var alive = await UnaryAsync(client, "GetVersion", Array.Empty<byte>());
        Assert(alive.Status == 0, "canceling a status stream leaves API daemon responsive");
    }
    private static async Task SubscribeCoreExitAsync(HttpClient client, DaemonProcess daemon)
    {
        using var stop = new CancellationTokenSource(Limit);
        using var request = Request("SubscribeOpenVPNStatus", Array.Empty<byte>());
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(stop.Token);
        await EndpointAuthenticationProtocol.ReadFrameAsync(stream, stop.Token);
        var pending = EndpointAuthenticationProtocol.ReadFrameAsync(stream, stop.Token);
        Assert(!pending.IsCompleted, "status read outstanding before owned daemon exit");
        await daemon.StopAsync();
        try
        {
            var item = await pending.WaitAsync(Limit);
            Assert(item == null || item.Value.Trailer, "core exit terminates the status stream");
        }
        catch (Exception exception) when (exception is IOException or HttpRequestException or EndOfStreamException)
        {
            Assert(true, "owned daemon exit releases pending status read");
        }
    }
    private static async Task MissingEndpointAsync(string executable, string workingDirectory, bool openVpn)
    {
        var root = Root();
        root["endpoints"] = new JsonArray(new JsonObject { ["type"] = openVpn ? "openvpn-client" : "openconnect", ["tag"] = "isolated-missing" });
        await using var service = new EndpointAuthenticationService(root, openVpn,
            (_, _) => throw new Exception("Prompt must not run without a VPN endpoint."),
            (_, _) => throw new Exception("No raw API error UI expected."));
        var port = root["services"][0]["listen_port"].GetValue<int>();
        var secret = root["services"][0]["secret"].GetValue<string>();
        root.Remove("endpoints");
        Assert(root["endpoints"] == null, "production service probe runs no actual VPN endpoint");
        service.ReleasePortReservation();
        await using var daemon = await DaemonProcess.StartAsync(executable, workingDirectory, root);
        using var client = Client(port, secret);
        await ReadyAsync(client, daemon);
        service.Start();
        try { await service.WaitForConnectedAsync(CancellationToken.None).WaitAsync(Limit); Assert(false, "missing endpoint must fail readiness"); }
        catch (Netch.Models.MessageException exception)
        {
            Assert(exception.Message == "The configured VPN endpoint is missing from the sing-box API.", "production readiness rejects empty actual-daemon status");
            Assert(!exception.ToString().Contains(secret), "production exception excludes bearer secret");
        }
        try { await service.Completion.WaitAsync(Limit); Assert(false, "missing endpoint faults watcher"); }
        catch (Netch.Models.MessageException) { Assert(true, "production watcher releases failed real status stream"); }
        var elapsed = Stopwatch.StartNew();
        await service.DisposeAsync();
        Assert(elapsed.Elapsed < TimeSpan.FromSeconds(2), "production service stop completes promptly");
        var alive = await UnaryAsync(client, "GetVersion", Array.Empty<byte>());
        Assert(alive.Status == 0, "service cleanup leaves isolated daemon responsive");
        await daemon.DisposeAsync();
        Assert(daemon.OutputEmpty, "production managed API settings suppress daemon output");
        AssertPortReleased(port);
    }
    private static void AssertPortReleased(int port)
    {
        using var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
        listener.Start();
        Assert(true, "owned daemon API listener port fully released");
        listener.Stop();
    }
    private static HttpClient Client(int port, string secret)
    {
        var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(1) })
        { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.Add("X-Grpc-Web", "1");
        if (secret != null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return client;
    }
    private static HttpRequestMessage Request(string method, byte[] payload)
    {
        var result = new HttpRequestMessage(HttpMethod.Post, Prefix + method)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(EndpointAuthenticationProtocol.Frame(payload))
        };
        result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc-web+proto");
        return result;
    }
    private static async Task<(int Status, List<byte[]> Data, int Trailers, bool HeaderStatus)> UnaryAsync(
        HttpClient client, string method, byte[] payload, CancellationToken cancellationToken = default)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(Limit);
        using var request = Request(method, payload);
        _stage = method + " response headers";
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop.Token);
        Assert(response.IsSuccessStatusCode, method + " gRPC-Web HTTP response success");
        Assert(response.Content.Headers.ContentType?.MediaType == "application/grpc-web+proto", method + " binary protobuf response type");
        var headerStatus = response.Headers.TryGetValues("grpc-status", out var values);
        var status = headerStatus ? int.Parse(values.Single()) : -1;
        var data = new List<byte[]>();
        var trailers = 0;
        _stage = method + " response frames";
        await using var stream = await response.Content.ReadAsStreamAsync(stop.Token);
        while (await EndpointAuthenticationProtocol.ReadFrameAsync(stream, stop.Token) is { } frame)
        {
            if (frame.Trailer)
            {
                trailers++;
                var statusLine = Encoding.ASCII.GetString(frame.Payload).Split("\r\n").Single(line => line.StartsWith("grpc-status:", StringComparison.OrdinalIgnoreCase));
                status = int.Parse(statusLine.Split(':', 2)[1].Trim());
                CryptographicOperations.ZeroMemory(frame.Payload);
            }
            else data.Add(frame.Payload);
        }
        Assert(status >= 0, method + " response has completion status");
        return (status, data, trailers, headerStatus);
    }
    private static async Task ReadyAsync(HttpClient client, DaemonProcess daemon)
    {
        using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            while (true)
            {
                if (daemon.Exited)
                    throw new Exception("Real-daemon assertion failed: owned daemon exited before API readiness");
                try
                {
                    var version = await UnaryAsync(client, "GetVersion", Array.Empty<byte>(), startup.Token);
                    Assert(version.Status == 0 && version.Data.Count == 1, "owned daemon reaches API readiness");
                    return;
                }
                catch (Exception exception) when (!startup.IsCancellationRequested &&
                    (exception is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError } || exception is OperationCanceledException))
                {
                    // A connection or request may time out before the listener is ready.
                    // Protocol assertions and every request after readiness still fail immediately.
                    await Task.Delay(50, startup.Token);
                }
            }
        }
        catch (OperationCanceledException) when (startup.IsCancellationRequested)
        {
            throw new Exception("Real-daemon assertion failed: API was not ready within 20 seconds");
        }
    }
    private static async Task CheckAsync(string executable, string workingDirectory, JsonObject root)
    {
        RequireApiOnlyConfiguration(root);
        using var process = new Process { StartInfo = StartInfo(executable, workingDirectory, "check") };
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            await JsonSerializer.SerializeAsync(process.StandardInput.BaseStream, root);
            process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(Limit);
            Assert(process.ExitCode == 0, "target check accepts exact managed API configuration via stdin");
            Assert((await stdout).Length == 0 && (await stderr).Length == 0, "target config check emits no output");
        }
        finally
        {
            if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync().WaitAsync(Limit); }
        }
    }
    private static ProcessStartInfo StartInfo(string executable, string workingDirectory, string command)
    {
        var result = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        result.ArgumentList.Add(command);
        result.ArgumentList.Add("-c");
        result.ArgumentList.Add("stdin");
        return result;
    }
    private sealed class DaemonProcess : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly Task<string> _stdout;
        private readonly Task<string> _stderr;
        private bool _disposed;
        public bool OutputEmpty { get; private set; }
        public bool Exited => _process.HasExited;
        private DaemonProcess(Process process)
        {
            _process = process;
            _stdout = process.StandardOutput.ReadToEndAsync();
            _stderr = process.StandardError.ReadToEndAsync();
        }
        public static async Task<DaemonProcess> StartAsync(string executable, string workingDirectory, JsonObject root)
        {
            RequireApiOnlyConfiguration(root);
            var process = new Process { StartInfo = RealDaemonChecks.StartInfo(executable, workingDirectory, "run") };
            process.Start();
            var result = new DaemonProcess(process);
            try
            {
                await JsonSerializer.SerializeAsync(process.StandardInput.BaseStream, root);
                process.StandardInput.Close();
                return result;
            }
            catch { await result.DisposeAsync(); throw; }
        }
        public async Task StopAsync()
        {
            if (!_process.HasExited) _process.Kill(true);
            await _process.WaitForExitAsync().WaitAsync(Limit);
        }
        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                await StopAsync();
                OutputEmpty = (await _stdout.WaitAsync(Limit)).Length == 0 && (await _stderr.WaitAsync(Limit)).Length == 0;
            }
            finally { _process.Dispose(); }
        }
    }
}
