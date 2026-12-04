using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Daemon;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Netch.Services;

if (args.Length == 2)
    await RealDaemonChecks.RunAsync(args[0], args[1]);
else
    await Checks.RunAsync();

static class Checks
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(8);
    private static int _checks;
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        _checks++;
    }
    private static JsonObject Root(bool vpn) => new()
    {
        ["endpoints"] = new JsonArray(new JsonObject { ["type"] = vpn ? "openvpn-client" : "openconnect", ["tag"] = "test-vpn" }),
        ["services"] = new JsonArray(new JsonObject { ["type"] = "ssm-api", ["tag"] = "unrelated" }),
        ["log"] = new JsonObject { ["level"] = "trace", ["output"] = "never-written.log" }
    };
    private static Task NoError(string error, CancellationToken token) => throw new Exception("Unexpected UI error.");
    private static OpenVPNStatusUpdate Vpn(string state, OpenVPNChallenge challenge = null) => new()
    {
        Endpoints = { new OpenVPNEndpointStatus { EndpointTag = "test-vpn", State = state, Challenge = challenge } }
    };
    private static OpenConnectStatusUpdate Connect(string state, OpenConnectAuthChallenge challenge = null) => new()
    {
        Endpoints = { new OpenConnectEndpointStatus { EndpointTag = "test-vpn", State = state, AuthChallenge = challenge } }
    };
    private static async Task ExpectFailure(Task task, string expected)
    {
        try { await task.WaitAsync(Limit); throw new Exception("Expected failure."); }
        catch (Netch.Models.MessageException exception)
        {
            Assert(exception.Message.Contains(expected, StringComparison.OrdinalIgnoreCase), "Wrong safe failure.");
            Assert(!exception.ToString().Contains("SYNTHETIC-SENSITIVE"), "Sensitive API error escaped into exception.");
        }
    }
    public static async Task RunAsync()
    {
        await OpenVpnAsync();
        await OpenConnectAsync();
        await CancelAsync();
        await WithdrawalAndStopAsync();
        await DeadlineAsync();
        await ApiErrorAsync();
        await CancelWhileIdleAsync();
        await CancelBeforeReadyAsync();
        await FramingAsync();
        Console.WriteLine($"PASS: {_checks} independent protobuf/loopback lifecycle assertions.");
    }
    private static async Task OpenVpnAsync()
    {
        var root = Root(true);
        var prompts = new List<EndpointAuthenticationChallenge>();
        await using var service = new EndpointAuthenticationService(root, true, (challenge, token) =>
        {
            prompts.Add(challenge);
            return Task.FromResult<EndpointAuthenticationResponse?>(challenge.Kind == "credentials"
                ? new() { Username = "synthetic-user", Password = "synthetic-password", Secret = "first-code" }
                : new() { Secret = "second-code" });
        }, NoError);
        Assert(root["services"].AsArray().Count == 2, "Unrelated service lost.");
        Assert(root["services"][1]["listen"].GetValue<string>() == "127.0.0.1", "API is not loopback-only.");
        Assert(root["services"][1]["secret"].GetValue<string>().Length == 64, "Secret has insufficient entropy.");
        Assert(root["log"]["disabled"].GetValue<bool>() && root["log"]["output"] == null, "Sensitive core logs not disabled.");
        Assert(root["api"] == null && root["experimental"] == null, "Invented API config.");
        service.ReleasePortReservation();
        await using var api = await FakeApi.StartAsync(root);
        service.Start();
        var ready = service.WaitForConnectedAsync(CancellationToken.None);
        await api.UpdateAsync(Vpn("auth-pending", new OpenVPNChallenge
        {
            Id = "credentials-1", Kind = "credentials", Username = "suggested-user", Message = "Synthetic login",
            SecretMessage = "One-time code", Echo = false, PreviousError = "Synthetic previous rejection", Deadline = DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds()
        }));
        var submission = OpenVPNChallengeSubmission.Parser.ParseFrom(await api.Submissions.Reader.ReadAsync().AsTask().WaitAsync(Limit));
        Assert(submission.EndpointTag == "test-vpn" && submission.ChallengeID == "credentials-1", "OpenVPN correlation lost.");
        Assert(submission.Username == "synthetic-user" && submission.Password == "synthetic-password" && submission.Secret == "first-code", "OpenVPN submission field numbers differ from tagged protobuf.");
        Assert(prompts[0].Username == "suggested-user" && prompts[0].SecretMessage == "One-time code" && !prompts[0].Echo && prompts[0].Deadline > 0, "OpenVPN challenge fields decoded incorrectly.");
        Assert(!ready.IsCompleted, "Accepted auth response incorrectly reported connected.");
        await api.UpdateAsync(Vpn("connected"));
        await ready.WaitAsync(Limit);
        Assert(!service.Completion.IsCompleted, "Reauthentication subscription closed after first connection.");
        await api.UpdateAsync(Vpn("auth-pending", new OpenVPNChallenge { Id = "secret-2", Kind = "secret", Echo = true }));
        submission = OpenVPNChallengeSubmission.Parser.ParseFrom(await api.Submissions.Reader.ReadAsync().AsTask().WaitAsync(Limit));
        Assert(submission.ChallengeID == "secret-2" && submission.Secret == "second-code" && submission.Username == "" && submission.Password == "", "OpenVPN reauthentication leaked stale credentials.");
        Assert(prompts[1].Echo, "Echo flag lost.");
        await api.UpdateAsync(Vpn("connected"));
        await service.DisposeAsync();
        await service.Completion.WaitAsync(Limit);
        Assert(api.Requests.All(path => path.StartsWith("/daemon.StartedService/", StringComparison.Ordinal)), "Unverified API path used.");
    }
    private static async Task OpenConnectAsync()
    {
        var root = Root(false);
        var responses = new List<EndpointAuthenticationResponse>();
        var prompts = new List<EndpointAuthenticationChallenge>();
        await using var service = new EndpointAuthenticationService(root, false, (challenge, token) =>
        {
            prompts.Add(challenge);
            var response = new EndpointAuthenticationResponse();
            responses.Add(response);
            if (challenge.Kind == "form")
            {
                response.Values.Add("user/key", "synthetic-user");
                response.Values.Add("otp/key", "123456");
                response.Values.Add("group/key", "staff");
            }
            else if (challenge.Browser.CookieNames.Count > 0)
            {
                response.FinalUrl = challenge.Browser.FinalUrl;
                response.Cookies.Add("session-cookie", "synthetic-cookie");
            }
            else if (challenge.Browser.HeaderNames.Count > 0)
                response.Headers.Add("X-Auth-Token", "synthetic-header");
            else response.FinalUrl = "http://127.0.0.1:45678/callback?token=synthetic-token";
            return Task.FromResult<EndpointAuthenticationResponse?>(response);
        }, NoError);
        service.ReleasePortReservation();
        await using var api = await FakeApi.StartAsync(root);
        service.Start();
        var ready = service.WaitForConnectedAsync(CancellationToken.None);
        await api.UpdateAsync(Connect("auth-pending", new OpenConnectAuthChallenge
        {
            Id = "form-1", Banner = "Synthetic banner", Message = "Synthetic form", Error = "Synthetic validation",
            Form = new OpenConnectAuthForm
            {
                Fields =
                {
                    new OpenConnectAuthFormField { SubmissionKey = "user/key", Name = "username", Label = "User", Kind = "text", Value = "suggested-user" },
                    new OpenConnectAuthFormField { SubmissionKey = "otp/key", Name = "otp", Label = "Code", Kind = "password" },
                    new OpenConnectAuthFormField { SubmissionKey = "group/key", Kind = "select", Value = "staff", Options = { new OpenConnectAuthFormChoice { Value = "staff", Label = "Staff group" } } }
                }
            }
        }));
        var submission = OpenConnectAuthResponseSubmission.Parser.ParseFrom(await api.Submissions.Reader.ReadAsync().AsTask().WaitAsync(Limit));
        Assert(submission.ChallengeID == "form-1" && submission.EndpointTag == "test-vpn", "OpenConnect form correlation lost.");
        Assert(submission.Form.Values.Count == 3 && submission.Form.Values["otp/key"] == "123456" && submission.Form.Values["group/key"] == "staff", "OpenConnect form map does not match official protobuf.");
        Assert(prompts[0].Fields[2].Options[0].Key == "staff" && prompts[0].Fields[2].Options[0].Value == "Staff group", "OpenConnect select choices lost.");
        Assert(prompts[0].Fields[0].Key == "user/key" && prompts[0].Banner == "Synthetic banner", "OpenConnect challenge fields lost.");
        Assert(!ready.IsCompleted, "Form submission incorrectly marked endpoint connected.");
        await api.UpdateAsync(Connect("auth-pending", new OpenConnectAuthChallenge
        {
            Id = "cookie-2", Browser = new OpenConnectBrowserRequest { Url = "https://synthetic.invalid/signin", FinalURL = "https://synthetic.invalid/end", CookieNames = { "session-cookie" }, EarlyCookieNames = { "failure-cookie" } }
        }));
        submission = OpenConnectAuthResponseSubmission.Parser.ParseFrom(await api.Submissions.Reader.ReadAsync().AsTask().WaitAsync(Limit));
        Assert(submission.Browser.Cookies.Single().Name == "session-cookie" && submission.Browser.Cookies.Single().Value == "synthetic-cookie", "Browser cookie response differs from official protobuf.");
        Assert(submission.Browser.FinalURL == "https://synthetic.invalid/end" && prompts[1].Browser.EarlyCookieNames.Single() == "failure-cookie", "Browser final URL or early cookie fields lost.");
        await api.UpdateAsync(Connect("auth-pending", new OpenConnectAuthChallenge
        {
            Id = "header-3", Browser = new OpenConnectBrowserRequest { Url = "https://synthetic.invalid/signin", HeaderNames = { "X-Auth-Token" } }
        }));
        submission = OpenConnectAuthResponseSubmission.Parser.ParseFrom(await api.Submissions.Reader.ReadAsync().AsTask().WaitAsync(Limit));
        Assert(submission.Browser.Headers.Single().Name == "X-Auth-Token" && submission.Browser.Headers.Single().Values.Single() == "synthetic-header", "Browser header response differs from official protobuf.");
        await api.UpdateAsync(Connect("auth-pending", new OpenConnectAuthChallenge
        {
            Id = "callback-4", Browser = new OpenConnectBrowserRequest { Url = "https://synthetic.invalid/signin", CallbackURLPrefixes = { "http://127.0.0.1:45678/callback" } }
        }));
        submission = OpenConnectAuthResponseSubmission.Parser.ParseFrom(await api.Submissions.Reader.ReadAsync().AsTask().WaitAsync(Limit));
        Assert(submission.Browser.FinalURL.EndsWith("token=synthetic-token") && prompts[3].Browser.CallbackUrlPrefixes.Single().Contains("45678"), "Browser callback token response differs from official protobuf.");
        await api.UpdateAsync(Connect("connected"));
        await ready.WaitAsync(Limit);
        Assert(responses.All(response => response.Values.Count == 0 && response.Cookies.Count == 0 && response.Headers.Count == 0 && response.FinalUrl.Length == 0), "Response references retained after submission.");
        await service.DisposeAsync();
    }
    private static async Task CancelAsync()
    {
        var root = Root(false);
        await using var service = new EndpointAuthenticationService(root, false,
            (challenge, token) => Task.FromResult<EndpointAuthenticationResponse?>(null), NoError);
        service.ReleasePortReservation();
        await using var api = await FakeApi.StartAsync(root);
        service.Start();
        await api.UpdateAsync(Connect("auth-pending", new OpenConnectAuthChallenge { Id = "cancel-1", Form = new() }));
        var cancel = OpenConnectAuthChallengeCancel.Parser.ParseFrom(await api.Cancellations.Reader.ReadAsync().AsTask().WaitAsync(Limit));
        Assert(cancel.EndpointTag == "test-vpn" && cancel.ChallengeID == "cancel-1", "OpenConnect cancellation correlation lost.");
        await ExpectFailure(service.WaitForConnectedAsync(CancellationToken.None), "canceled");
        await service.DisposeAsync();
    }
    private static async Task WithdrawalAndStopAsync()
    {
        var root = Root(true);
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var withdrawn = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var service = new EndpointAuthenticationService(root, true, async (challenge, token) =>
        {
            entered.TrySetResult(true);
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { withdrawn.TrySetResult(true); throw; }
            return null;
        }, NoError);
        service.ReleasePortReservation();
        await using var api = await FakeApi.StartAsync(root);
        service.Start();
        await api.UpdateAsync(Vpn("auth-pending", new OpenVPNChallenge { Id = "withdraw-1", Kind = "open-url", Url = "https://synthetic.invalid" }));
        await entered.Task.WaitAsync(Limit);
        await api.UpdateAsync(Vpn("connected"));
        await withdrawn.Task.WaitAsync(Limit);
        await service.WaitForConnectedAsync(CancellationToken.None).WaitAsync(Limit);
        Assert(!api.Submissions.Reader.TryRead(out _), "Withdrawn passive challenge submitted a response.");
        await api.UpdateAsync(Vpn("auth-pending", new OpenVPNChallenge { Id = "stop-2", Kind = "message", Message = "SYNTHETIC-SENSITIVE" }));
        await service.DisposeAsync().AsTask().WaitAsync(Limit);
        await service.Completion.WaitAsync(Limit);
        Assert(service.Completion.IsCompletedSuccessfully, "Stop did not cleanly end the status reader.");
    }
    private static async Task DeadlineAsync()
    {
        var root = Root(true);
        await using var service = new EndpointAuthenticationService(root, true, async (challenge, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return null;
        }, NoError);
        service.ReleasePortReservation();
        await using var api = await FakeApi.StartAsync(root);
        service.Start();
        await api.UpdateAsync(Vpn("auth-pending", new OpenVPNChallenge { Id = "expired-1", Kind = "secret", Deadline = DateTimeOffset.UtcNow.AddSeconds(-1).ToUnixTimeSeconds() }));
        var cancel = OpenVPNChallengeCancel.Parser.ParseFrom(await api.Cancellations.Reader.ReadAsync().AsTask().WaitAsync(Limit));
        Assert(cancel.ChallengeID == "expired-1", "Expired challenge was not canceled.");
        await ExpectFailure(service.WaitForConnectedAsync(CancellationToken.None), "expired");
        await service.DisposeAsync();
    }
    private static async Task ApiErrorAsync()
    {
        var root = Root(true);
        await using var service = new EndpointAuthenticationService(root, true,
            (challenge, token) => Task.FromResult<EndpointAuthenticationResponse?>(new() { Secret = "test" }), NoError);
        service.ReleasePortReservation();
        await using var api = await FakeApi.StartAsync(root);
        api.SubmitStatus = 16;
        api.SubmitError = "SYNTHETIC-SENSITIVE";
        service.Start();
        await api.UpdateAsync(Vpn("auth-pending", new OpenVPNChallenge { Id = "fatal-1", Kind = "secret" }));
        await ExpectFailure(service.WaitForConnectedAsync(CancellationToken.None), "management channel failed");
        await ExpectFailure(service.Completion, "management channel failed");
        await service.DisposeAsync();
    }
    private static async Task CancelWhileIdleAsync()
    {
        foreach (var openVpn in new[] { true, false })
        {
            var root = Root(openVpn);
            await using var service = new EndpointAuthenticationService(root, openVpn,
                (challenge, token) => throw new Exception("No prompt expected while idle."), NoError);
            service.ReleasePortReservation();
            await using var api = await FakeApi.StartAsync(root);
            service.Start();
            await api.UpdateAsync(openVpn ? Vpn("connected") : Connect("connected"));
            await service.WaitForConnectedAsync(CancellationToken.None).WaitAsync(Limit);
            service.Cancel();
            await service.Completion.WaitAsync(TimeSpan.FromSeconds(2));
            Assert(service.Completion.IsCompletedSuccessfully, "Cancel failed to release the idle status read.");
            await service.DisposeAsync();
        }
    }
    private static async Task CancelBeforeReadyAsync()
    {
        var root = Root(true);
        await using var service = new EndpointAuthenticationService(root, true,
            (challenge, token) => throw new Exception("No prompt expected before API startup."), NoError);
        service.ReleasePortReservation();
        service.Start();
        var ready = service.WaitForConnectedAsync(CancellationToken.None);
        service.Cancel();
        await service.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        Assert(service.Completion.IsCompletedSuccessfully, "Cancel failed to stop API startup retry.");
        try { await ready.WaitAsync(Limit); throw new Exception("Canceled readiness incorrectly succeeded."); }
        catch (OperationCanceledException) { _checks++; }
        await service.DisposeAsync();
    }
    private static async Task FramingAsync()
    {
        var payload = Vpn("connected").ToByteArray();
        var frame = new byte[5 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1, 4), (uint)payload.Length);
        payload.CopyTo(frame, 5);
        using var memory = new MemoryStream(frame);
        var parsed = await EndpointAuthenticationProtocol.ReadFrameAsync(memory, CancellationToken.None);
        Assert(parsed.HasValue && !parsed.Value.Trailer && EndpointAuthenticationProtocol.DecodeStatus(parsed.Value.Payload, true).Single().State == "connected", "Official protobuf status fixture failed.");
        foreach (var invalid in new[] { new byte[] { 1, 0, 0, 0, 0 }, new byte[] { 0, 0x7f, 0xff, 0xff, 0xff }, new byte[] { 0, 0, 0, 0, 1 } })
        {
            try
            {
                using var input = new MemoryStream(invalid);
                await EndpointAuthenticationProtocol.ReadFrameAsync(input, CancellationToken.None);
                throw new Exception("Malformed frame accepted.");
            }
            catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException) { _checks++; }
        }
        var root = Root(true);
        root["services"].AsArray().Add(new JsonObject { ["type"] = "api", ["listen"] = "0.0.0.0" });
        try { EndpointAuthenticationService.MergeManagedApi(root, 12345, "synthetic"); throw new Exception("Custom API service accepted."); }
        catch (Netch.Models.MessageException) { _checks++; }
    }
}

sealed class FakeApi : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly string _secret;
    private readonly Channel<byte[]> _updates = Channel.CreateUnbounded<byte[]>();
    public Channel<byte[]> Submissions { get; } = Channel.CreateUnbounded<byte[]>();
    public Channel<byte[]> Cancellations { get; } = Channel.CreateUnbounded<byte[]>();
    public List<string> Requests { get; } = new();
    public int SubmitStatus { get; set; }
    public string SubmitError { get; set; } = "";
    private FakeApi(WebApplication app, string secret) { _app = app; _secret = secret; }
    public static async Task<FakeApi> StartAsync(JsonObject root)
    {
        var service = root["services"].AsArray().OfType<JsonObject>().Single(item => item["type"].GetValue<string>() == "api");
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel().UseUrls($"http://127.0.0.1:{service["listen_port"].GetValue<int>()}");
        var app = builder.Build();
        var result = new FakeApi(app, service["secret"].GetValue<string>());
        app.Run(result.HandleAsync);
        await app.StartAsync();
        return result;
    }
    public Task UpdateAsync(IMessage message) => _updates.Writer.WriteAsync(message.ToByteArray()).AsTask();
    private async Task HandleAsync(HttpContext context)
    {
        var path = context.Request.Path.Value;
        lock (Requests) Requests.Add(path);
        context.Response.ContentType = "application/grpc-web+proto";
        if (context.Request.Headers.Authorization != "Bearer " + _secret)
        {
            context.Response.Headers["grpc-status"] = "16";
            return;
        }
        var frameHeader = new byte[5];
        await context.Request.Body.ReadExactlyAsync(frameHeader, context.RequestAborted);
        var bytes = new byte[BinaryPrimitives.ReadUInt32BigEndian(frameHeader.AsSpan(1))];
        await context.Request.Body.ReadExactlyAsync(bytes, context.RequestAborted);
        if (path is "/daemon.StartedService/SubscribeOpenVPNStatus" or "/daemon.StartedService/SubscribeOpenConnectStatus")
        {
            if (bytes.Length != 0) throw new Exception("Subscribe request is not protobuf Empty.");
            try
            {
                await foreach (var update in _updates.Reader.ReadAllAsync(context.RequestAborted))
                    await WriteFrameAsync(context, update, false);
            }
            catch (OperationCanceledException) { }
        }
        else if (path is "/daemon.StartedService/SubmitOpenVPNChallengeResponse" or "/daemon.StartedService/SubmitOpenConnectAuthResponse")
        {
            await Submissions.Writer.WriteAsync(bytes);
            if (SubmitStatus == 0) await WriteFrameAsync(context, Array.Empty<byte>(), false);
            await WriteFrameAsync(context, Encoding.ASCII.GetBytes($"grpc-status: {SubmitStatus}\r\ngrpc-message: {SubmitError}\r\n"), true);
        }
        else if (path is "/daemon.StartedService/CancelOpenVPNChallenge" or "/daemon.StartedService/CancelOpenConnectAuthChallenge")
        {
            await Cancellations.Writer.WriteAsync(bytes);
            await WriteFrameAsync(context, Array.Empty<byte>(), false);
            await WriteFrameAsync(context, Encoding.ASCII.GetBytes("grpc-status: 0\r\n"), true);
        }
        else throw new Exception("Unverified management method.");
    }
    private static async Task WriteFrameAsync(HttpContext context, byte[] bytes, bool trailer)
    {
        var header = new byte[5];
        header[0] = trailer ? (byte)0x80 : (byte)0;
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(1), (uint)bytes.Length);
        await context.Response.Body.WriteAsync(header, context.RequestAborted);
        await context.Response.Body.WriteAsync(bytes, context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }
    public async ValueTask DisposeAsync()
    {
        _updates.Writer.TryComplete();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
namespace Netch.Models
{
    public sealed class MessageException : Exception { public MessageException(string message) : base(message) { } }
}
