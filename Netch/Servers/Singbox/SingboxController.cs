using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Netch.Controllers;
using Netch.Enums;
using Netch.Forms;
using Netch.Interfaces;
using Netch.Models;
using Netch.Services;
using Netch.Utils;

namespace Netch.Servers;

public class SingboxController : Guard, IServerController
{
    private readonly SemaphoreSlim _stopLock = new(1, 1);
    private EndpointAuthenticationService? _authentication;
    // MainController can request Stop after assigning this controller but before
    // StartAsync enters. Keep that cancellation instead of replacing its source.
    private CancellationTokenSource? _endpointLifetime = new();
    private bool _suppressEndpointOutput;

    public SingboxController() : base("sing-box.exe")
    {
    }

    protected override IEnumerable<string> StartedKeywords => _suppressEndpointOutput ? Array.Empty<string>() : new[] { "started" };

    protected override IEnumerable<string> FailedKeywords => new[] { "config file not readable", "failed to", "FATAL", "decode config" };

    protected override string? FilterLogLine(string line)
    {
        if (_suppressEndpointOutput)
            return null;
        if (line.Contains("INFO[", StringComparison.Ordinal))
            return line.Contains("sing-box started", StringComparison.Ordinal) ? "sing-box started." : null;
        return base.FilterLogLine(line);
    }

    public override string Name => "Sing-Box";

    public ushort? Socks5LocalPort { get; set; }

    public string? LocalAddress { get; set; }

    // Call before waiting for MainController's startup lock, so Stop can dismiss
    // a pending authentication dialog instead of waiting for startup to finish.
    public void CancelAuthentication()
    {
        try { _endpointLifetime?.Cancel(); }
        catch (ObjectDisposedException) { }
        try { _authentication?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public static void MergeManagedApi(JsonObject root, int port, string secret) =>
        EndpointAuthenticationService.MergeManagedApi(root, port, secret);

    public virtual async Task<SocksServer> StartAsync(Server s)
    {
        _suppressEndpointOutput = s.ConfigType is EConfigType.OpenVPN or EConfigType.OpenConnect;
        JsonObject? root = null;
        try
        {
            if (_suppressEndpointOutput && _endpointLifetime?.IsCancellationRequested != false)
                throw new MessageException("VPN authentication was canceled.");
            // Serialize the generated object itself: JsonObject results must not
            // become a quoted JSON string when the generator changes representation.
            root = JsonSerializer.SerializeToNode(await SingboxConfigUtils.GenerateClientConfigAsync(s), Global.NewCustomJsonSerializerOptions()) as JsonObject
                ?? throw new MessageException("The sing-box configuration root must be an object.");
            if (!_suppressEndpointOutput)
            {
                await CoreRuntime.ValidateConfigurationAsync(ECoreType.Singbox, root);
                await using (var fileStream = new FileStream(Constants.TempConfig, FileMode.Create, FileAccess.Write, FileShare.Read))
                    await JsonSerializer.SerializeAsync(fileStream, root, Global.NewCustomJsonSerializerOptions());
                await StartGuardAsync("run -c ..\\data\\last.json");
            }
            else
            {
                var lifetime = _endpointLifetime ?? throw new MessageException("The VPN connection was stopped.");
                lifetime.Token.ThrowIfCancellationRequested();
                var title = s.ConfigType == EConfigType.OpenVPN ? "OpenVPN authentication" : "OpenConnect authentication";
                var authentication = new EndpointAuthenticationService(root, s.ConfigType == EConfigType.OpenVPN,
                    (challenge, cancellationToken) => EndpointAuthenticationForm.PromptAsync(challenge, title, cancellationToken),
                    EndpointAuthenticationForm.ShowErrorAsync);
                _authentication = authentication;
                await CoreRuntime.ValidateConfigurationAsync(ECoreType.Singbox, root, lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
                Instance.StartInfo.RedirectStandardInput = true;
                Instance.StartInfo.StandardInputEncoding = new UTF8Encoding(false);
                Instance.EnableRaisingEvents = true;
                Instance.Exited += CoreExited;
                authentication.ReleasePortReservation();
                // Guard starts the process only. Endpoint readiness comes from the
                // authenticated API subscription, after all form/SSO steps finish.
                await StartGuardAsync("run -c stdin");
                await JsonSerializer.SerializeAsync(Instance.StandardInput.BaseStream, root, Global.NewCustomJsonSerializerOptions(), lifetime.Token);
                await Instance.StandardInput.BaseStream.FlushAsync(lifetime.Token);
                Instance.StandardInput.Close();
                root.Clear();
                authentication.Start();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromMinutes(5));
                try
                {
                    await authentication.WaitForConnectedAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    if (Instance.HasExited)
                        throw new MessageException("sing-box stopped before the VPN endpoint connected. Check the VPN configuration and core version (1.14.7 required).");
                    throw new MessageException(lifetime.IsCancellationRequested ? "VPN authentication was canceled." : "VPN connection and authentication timed out.");
                }
                lifetime.Token.ThrowIfCancellationRequested();
                if (Instance.HasExited || authentication.Completion.IsCompleted)
                    throw new MessageException("The VPN endpoint stopped while the connection was being established.");
                _ = MonitorAuthenticationAsync(authentication, lifetime.Token);
            }
            return new SocksServer(IPAddress.Loopback.ToString(), this.Socks5LocalPort(), s.Address);
        }
        catch (Exception exception) when (_suppressEndpointOutput)
        {
            await StopAsync();
            // Unexpected process/transport/serialization failures may contain
            // sensitive config data. Do not attach them as an inner exception.
            if (exception is MessageException)
                throw;
            if (exception is OperationCanceledException)
                throw new MessageException("VPN authentication was canceled.");
            throw new MessageException("The VPN endpoint could not be started. Check its configuration and sing-box version.");
        }
        finally
        {
            root?.Clear();
        }
    }

    private void CoreExited(object? sender, EventArgs e)
    {
        try { _authentication?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task MonitorAuthenticationAsync(EndpointAuthenticationService authentication, CancellationToken cancellationToken)
    {
        try
        {
            try { await authentication.Completion.WaitAsync(cancellationToken).ConfigureAwait(false); }
            catch (Exception) { /* Never log raw endpoint/transport exceptions. */ }
            if (cancellationToken.IsCancellationRequested)
                return;
            await StopAsync().ConfigureAwait(false);
            if (ReferenceEquals(MainController.ServerController, this))
                await EndpointAuthenticationForm.ReportConnectionFailureAsync(this, "The VPN connection stopped. Authentication was canceled or the endpoint management channel failed.").ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Shutdown may dispose the owner window before a notification is queued.
            // The core and management session have already been stopped.
        }
    }

    public override async Task StopAsync()
    {
        CancelAuthentication();
        await _stopLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var authentication = Interlocked.Exchange(ref _authentication, null);
            try
            {
                if (authentication != null)
                    await authentication.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                await StopGuardAsync().ConfigureAwait(false);
                _endpointLifetime?.Dispose();
                _endpointLifetime = null;
            }
        }
        finally
        {
            _stopLock.Release();
        }
    }
}
