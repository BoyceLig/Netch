using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Netch.Models;

namespace Netch.Services;

internal sealed class EndpointAuthenticationService : IAsyncDisposable
{
    private const string ServiceTag = "netch-endpoint-auth";
    private const string ServicePath = "/daemon.StartedService/";
    private readonly HttpClient _client;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<bool> _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly bool _openVpn;
    private readonly string _endpointTag;
    private readonly Func<EndpointAuthenticationChallenge, CancellationToken, Task<EndpointAuthenticationResponse?>> _prompt;
    private readonly Func<string, CancellationToken, Task> _showError;
    private TcpListener? _reservation;
    private Task? _watchTask;
    private EndpointAuthenticationChallenge? _pendingChallenge;
    private int _disposed;

    public EndpointAuthenticationService(JsonObject root, bool openVpn,
        Func<EndpointAuthenticationChallenge, CancellationToken, Task<EndpointAuthenticationResponse?>> prompt,
        Func<string, CancellationToken, Task> showError)
    {
        _openVpn = openVpn;
        _prompt = prompt;
        _showError = showError;
        var endpointType = openVpn ? "openvpn-client" : "openconnect";
        var endpoints = (root["endpoints"] as JsonArray)?.OfType<JsonObject>()
            .Where(endpoint => endpoint["type"]?.GetValue<string>() == endpointType).ToList();
        if (endpoints is not { Count: 1 })
            throw new MessageException("Interactive authentication requires exactly one matching VPN endpoint.");
        _endpointTag = endpoints[0]["tag"]?.GetValue<string>() ?? "";
        if (string.IsNullOrWhiteSpace(_endpointTag))
            throw new MessageException("Interactive authentication requires a tagged VPN endpoint.");

        _reservation = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        _reservation.Start();
        var port = ((IPEndPoint)_reservation.LocalEndpoint).Port;
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(2)
        })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}"),
            Timeout = Timeout.InfiniteTimeSpan
        };
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        _client.DefaultRequestHeaders.Add("X-Grpc-Web", "1");
        try
        {
            MergeManagedApi(root, port, secret);
        }
        catch
        {
            _reservation.Stop();
            _client.Dispose();
            _stop.Dispose();
            throw;
        }
    }

    // v1.14.7 option/options.go + option/api.go: the API is a service, not root.api
    // or experimental.clash_api. The caller must pass the result via stdin.
    public static void MergeManagedApi(JsonObject root, int port, string secret)
    {
        if (port is < 1 or > 65535 || string.IsNullOrEmpty(secret))
            throw new ArgumentException("A local API port and secret are required.");
        if (root["services"] != null && root["services"] is not JsonArray)
            throw new MessageException("Root.services must be an array.");
        var services = root["services"] as JsonArray;
        if (services?.OfType<JsonObject>().Any(service => service["type"]?.GetValue<string>() == "api" ||
                service["tag"]?.GetValue<string>() == ServiceTag) == true)
            throw new MessageException("The VPN authentication API service is managed by Netch. Remove custom API services from Root.services.");
        services ??= new JsonArray();
        if (services.Parent == null)
            root["services"] = services;
        services.Add(new JsonObject
        {
            ["type"] = "api", ["tag"] = ServiceTag, ["listen"] = "127.0.0.1", ["listen_port"] = port,
            ["secret"] = secret, ["dashboard"] = false,
            ["access_control_allow_origin"] = new JsonArray("http://127.0.0.1"),
            ["access_control_allow_private_network"] = false
        });
        // The core logs some challenge messages/URLs. Suppress them at the source
        // as well as in the controller's pre-persistence log filter.
        root["log"] = new JsonObject { ["disabled"] = true };
    }

    public Task Completion => _watchTask ?? Task.CompletedTask;

    public void ReleasePortReservation()
    {
        _reservation?.Stop();
        _reservation = null;
    }

    public void Start()
    {
        if (_watchTask != null)
            throw new InvalidOperationException("Endpoint authentication is already running.");
        _watchTask = WatchAsync(_stop.Token);
    }

    public Task WaitForConnectedAsync(CancellationToken cancellationToken) => _connected.Task.WaitAsync(cancellationToken);

    public void Cancel() => _stop.Cancel();

    private string SubscribeMethod => _openVpn ? "SubscribeOpenVPNStatus" : "SubscribeOpenConnectStatus";
    private string SubmitMethod => _openVpn ? "SubmitOpenVPNChallengeResponse" : "SubmitOpenConnectAuthResponse";
    private string CancelMethod => _openVpn ? "CancelOpenVPNChallenge" : "CancelOpenConnectAuthChallenge";

    private async Task WatchAsync(CancellationToken cancellationToken)
    {
        CancellationTokenSource? challengeStop = null;
        Task? promptTask = null;
        string? displayedId = null;
        Task<(bool Trailer, byte[] Payload)?>? frameTask = null;
        try
        {
            using var response = await ConnectAsync(cancellationToken).ConfigureAwait(false);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            while (true)
            {
                frameTask ??= EndpointAuthenticationProtocol.ReadFrameAsync(stream, cancellationToken);
                if (promptTask != null && !frameTask.IsCompleted &&
                    await Task.WhenAny(frameTask, promptTask).ConfigureAwait(false) == promptTask)
                {
                    await promptTask.ConfigureAwait(false);
                    promptTask = null;
                    continue;
                }
                var frame = await frameTask.ConfigureAwait(false);
                frameTask = null;
                if (frame == null)
                    throw new MessageException("The sing-box endpoint status subscription closed.");
                EndpointAuthenticationStatus? status;
                try
                {
                    if (frame.Value.Trailer)
                    {
                        CheckTrailer(frame.Value.Payload);
                        throw new MessageException("The sing-box endpoint status subscription ended.");
                    }
                    status = EndpointAuthenticationProtocol.DecodeStatus(frame.Value.Payload, _openVpn)
                        .SingleOrDefault(endpoint => endpoint.Tag == _endpointTag);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(frame.Value.Payload);
                }
                if (status == null)
                    throw new MessageException("The configured VPN endpoint is missing from the sing-box API.");

                var challenge = status.Challenge;
                Volatile.Write(ref _pendingChallenge, challenge);
                if (challenge?.Id != displayedId)
                {
                    if (challengeStop != null)
                        await challengeStop.CancelAsync().ConfigureAwait(false);
                    if (promptTask != null)
                    {
                        try { await promptTask.ConfigureAwait(false); }
                        catch (OperationCanceledException) when (challengeStop?.IsCancellationRequested == true) { }
                    }
                    challengeStop?.Dispose();
                    challengeStop = null;
                    promptTask = null;
                    displayedId = challenge?.Id;
                    if (challenge != null)
                    {
                        if (string.IsNullOrEmpty(challenge.Id))
                            throw new MessageException("The VPN authentication challenge has no identifier.");
                        challengeStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        promptTask = PromptAndSubmitAsync(challenge, challengeStop.Token);
                    }
                }
                if (challenge == null && status.State == "connected")
                    _connected.TrySetResult(true);
                else if (challenge == null && status.State == "error")
                {
                    await _showError("The VPN endpoint reported an error.\r\n\r\n" + status.Error, cancellationToken).ConfigureAwait(false);
                    throw new MessageException("The VPN endpoint failed. Review its authentication and connection settings.");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _connected.TrySetCanceled(cancellationToken);
        }
        catch (Exception exception)
        {
            // Neither raw challenge text nor remote error messages enter an exception
            // that MainController might log. Details are displayed only in the UI.
            var safeException = exception as MessageException ?? new MessageException("The sing-box endpoint management channel failed.");
            _connected.TrySetException(safeException);
            throw safeException;
        }
        finally
        {
            if (challengeStop != null)
                await challengeStop.CancelAsync().ConfigureAwait(false);
            if (promptTask != null)
            {
                try { await promptTask.ConfigureAwait(false); }
                catch (Exception) { /* The subscription failure/cancellation owns cleanup. */ }
            }
            challengeStop?.Dispose();
            if (frameTask != null)
            {
                try { await frameTask.ConfigureAwait(false); }
                catch (Exception) { /* Observe the read canceled by response disposal. */ }
            }
        }
    }

    private async Task PromptAndSubmitAsync(EndpointAuthenticationChallenge challenge, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (challenge.Deadline != 0)
        {
            var remaining = DateTimeOffset.FromUnixTimeSeconds(challenge.Deadline) - DateTimeOffset.UtcNow;
            deadline.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
        }
        try
        {
            while (true)
            {
                using var answer = await _prompt(challenge, deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                if (answer == null)
                {
                    await CancelChallengeAsync(challenge.Id).ConfigureAwait(false);
                    throw new MessageException("VPN authentication was canceled.");
                }
                var payload = EndpointAuthenticationProtocol.EncodeSubmission(_endpointTag, challenge, answer, _openVpn);
                try
                {
                    await UnaryAsync(SubmitMethod, payload, deadline.Token).ConfigureAwait(false);
                    return;
                }
                catch (EndpointAuthenticationApiException exception) when (exception.Status is not (1 or 4 or 7 or 12 or 14 or 16))
                {
                    if (exception.Detail.Contains("no pending", StringComparison.OrdinalIgnoreCase))
                        return; // The status subscription will deliver the replacement.
                    await _showError("The authentication response was rejected.\r\n\r\n" + exception.Detail, deadline.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            await CancelChallengeAsync(challenge.Id).ConfigureAwait(false);
            throw new MessageException("The VPN authentication challenge expired.");
        }
    }

    private async Task<HttpResponseMessage> ConnectAsync(CancellationToken cancellationToken)
    {
        using var ready = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ready.CancelAfter(TimeSpan.FromSeconds(20));
        var retryDelay = 50;
        try
        {
            while (true)
            {
                try
                {
                    using var request = Request(SubscribeMethod, EndpointAuthenticationProtocol.Frame(Array.Empty<byte>()));
                    var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ready.Token).ConfigureAwait(false);
                    try { CheckResponse(response); }
                    catch { response.Dispose(); throw; }
                    return response;
                }
                catch (HttpRequestException) when (!ready.IsCancellationRequested)
                {
                    // Retry connection refusal only while the API listener is starting.
                    await Task.Delay(retryDelay, ready.Token).ConfigureAwait(false);
                    retryDelay = Math.Min(retryDelay * 2, 1000);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MessageException("The sing-box endpoint API did not become ready. sing-box 1.14.7 with the API service is required.");
        }
    }

    private HttpRequestMessage Request(string method, byte[] frame)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, ServicePath + method)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(frame)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc-web+proto");
        return request;
    }

    private async Task UnaryAsync(string method, byte[] payload, CancellationToken cancellationToken)
    {
        byte[]? frame = null;
        try
        {
            frame = EndpointAuthenticationProtocol.Frame(payload);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var request = Request(method, frame);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            CheckResponse(response);
            var complete = response.Headers.Contains("grpc-status");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var frames = 0;
            while (await EndpointAuthenticationProtocol.ReadFrameAsync(stream, timeout.Token).ConfigureAwait(false) is { } item)
            {
                try
                {
                    if (++frames > 2)
                        throw new InvalidDataException("Unexpected endpoint API response.");
                    if (item.Trailer)
                    {
                        CheckTrailer(item.Payload);
                        complete = true;
                    }
                }
                finally { CryptographicOperations.ZeroMemory(item.Payload); }
            }
            if (!complete)
                throw new InvalidDataException("The endpoint API response has no completion status.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
            if (frame != null)
                CryptographicOperations.ZeroMemory(frame);
        }
    }

    private static void CheckResponse(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType?.StartsWith("application/grpc-web", StringComparison.Ordinal) != true)
            throw new MessageException("The sing-box endpoint API returned an unexpected HTTP response.");
        if (response.Headers.TryGetValues("grpc-status", out var values))
        {
            response.Headers.TryGetValues("grpc-message", out var messages);
            CheckStatus(values.FirstOrDefault(), messages?.FirstOrDefault() ?? "");
        }
    }

    private static void CheckTrailer(byte[] payload)
    {
        var headers = Encoding.ASCII.GetString(payload).Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(':', 2)).Where(parts => parts.Length == 2).ToList();
        var status = headers.FirstOrDefault(parts => parts[0].Equals("grpc-status", StringComparison.OrdinalIgnoreCase));
        var message = headers.FirstOrDefault(parts => parts[0].Equals("grpc-message", StringComparison.OrdinalIgnoreCase));
        CheckStatus(status?[1].Trim(), message?[1].Trim() ?? "");
    }

    private static void CheckStatus(string? status, string message)
    {
        if (!int.TryParse(status, out var number))
            throw new InvalidDataException("The endpoint API response has an invalid completion status.");
        if (number != 0)
            throw new EndpointAuthenticationApiException(number, Uri.UnescapeDataString(message));
    }

    private async Task CancelChallengeAsync(string challengeId)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await UnaryAsync(CancelMethod, EndpointAuthenticationProtocol.EncodeCancel(_endpointTag, challengeId), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception) { /* Stopping the core also destroys its outstanding challenge. */ }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        var pending = Volatile.Read(ref _pendingChallenge);
        await _stop.CancelAsync().ConfigureAwait(false);
        ReleasePortReservation();
        try
        {
            if (_watchTask != null)
            {
                try { await _watchTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
                catch (Exception) { /* Completion is observed separately by the controller. */ }
            }
            if (pending != null)
                await CancelChallengeAsync(pending.Id).ConfigureAwait(false);
        }
        finally
        {
            _pendingChallenge = null;
            _client.DefaultRequestHeaders.Authorization = null;
            _client.Dispose();
            _stop.Dispose();
        }
    }
}

internal sealed class EndpointAuthenticationApiException : Exception
{
    public EndpointAuthenticationApiException(int status, string detail)
        : base($"The sing-box endpoint API rejected a request (status {status}).")
    {
        Status = status;
        Detail = detail;
    }

    public int Status { get; }
    public string Detail { get; }
}
