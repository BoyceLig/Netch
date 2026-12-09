using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Netch.Controllers;
using Netch.Enums;
using Netch.Interfaces;
using Netch.Models;
using Netch.Utils;

namespace Netch.Servers;

public class MihomoController : Guard, IServerController
{
    private readonly SemaphoreSlim _stopLock = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _lifetimeToken;
    private MihomoConfigurationFile? _configuration;
    private int _startRequested;
    private int _stopping;

    public MihomoController() : base("mihomo.exe", encoding: new UTF8Encoding(false))
    {
        _lifetimeToken = _lifetime.Token;
    }

    public override string Name => "Mihomo";
    public ushort? Socks5LocalPort { get; set; }
    public string? LocalAddress { get; set; }
    internal bool UseTunRouting { get; set; }

    protected override IEnumerable<string> StartedKeywords => new[] { "SOCKS proxy listening at:" };
    protected override IEnumerable<string> FailedKeywords => new[] { "Start SOCKS server error", "Parse config error", "level=fatal" };

    public void CancelStartup()
    {
        try { _lifetime.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public async Task<SocksServer> StartAsync(Server server)
    {
        if (Interlocked.Exchange(ref _startRequested, 1) != 0)
            throw new MessageException(i18N.Translate("Mihomo controller has already been started."));
        JsonObject? root = null;
        Task? starting = null;
        try
        {
            _lifetimeToken.ThrowIfCancellationRequested();
            root = await MihomoConfigUtils.GenerateClientConfigAsync(server, Socks5LocalPort, UseTunRouting, _lifetimeToken);
            await CoreRuntime.ValidateConfigurationAsync(ECoreType.Mihomo, root, _lifetimeToken);
            await _stopLock.WaitAsync(_lifetimeToken);
            try
            {
                _configuration = await MihomoConfigurationFile.CreateAsync(root, _lifetimeToken);
                Socks5LocalPort = checked((ushort)root["socks-port"]!.GetValue<int>());
                _lifetimeToken.ThrowIfCancellationRequested();
                starting = StartGuardAsync($"-d \"{_configuration.DirectoryPath}\" -f \"{_configuration.FilePath}\"");
            }
            finally
            {
                _stopLock.Release();
            }
            await starting.WaitAsync(_lifetimeToken);
            _lifetimeToken.ThrowIfCancellationRequested();
            if (Instance.HasExited)
                throw new MessageException(i18N.Translate("Mihomo stopped before the SOCKS listener was ready."));
            _ = MonitorCoreAsync();
            return new SocksServer(IPAddress.Loopback.ToString(), this.Socks5LocalPort(),
                CoreConnectionTargets.GetPingTarget(server)?.Host ?? server.Address);
        }
        catch (Exception error)
        {
            await StopAsync();
            if (starting != null)
            {
                try { await starting; }
                catch (Exception) { }
            }
            if (error is OperationCanceledException)
                throw new MessageException(i18N.Translate("Mihomo startup was canceled."));
            if (error is MessageException)
                throw;
            throw new MessageException(i18N.Translate("Mihomo could not be started. Check the proxy node configuration and core files."));
        }
        finally
        {
            root?.Clear();
        }
    }

    private async Task MonitorCoreAsync()
    {
        try
        {
            await Instance.WaitForExitAsync(_lifetimeToken).ConfigureAwait(false);
            if (_lifetimeToken.IsCancellationRequested || Volatile.Read(ref _stopping) != 0)
                return;
            await StopAsync().ConfigureAwait(false);
            if (ReferenceEquals(MainController.ServerController, this))
                await Global.MainForm.ReportCoreFailureAsync(this,
                    "Mihomo stopped unexpectedly. Check the proxy node configuration and restart the connection.").ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (Volatile.Read(ref _stopping) == 0)
            {
                await StopAsync().ConfigureAwait(false);
                Log.Warning("Mihomo process monitoring failed ({ErrorType}).", error.GetType().Name);
            }
        }
    }

    public override async Task StopAsync()
    {
        Interlocked.Exchange(ref _stopping, 1);
        CancelStartup();
        await _stopLock.WaitAsync().ConfigureAwait(false);
        try
        {
            try
            {
                await StopGuardAsync().ConfigureAwait(false);
            }
            finally
            {
                var configuration = Interlocked.Exchange(ref _configuration, null);
                if (configuration != null)
                    await configuration.DisposeAsync().ConfigureAwait(false);
                _lifetime.Dispose();
            }
        }
        finally
        {
            _stopLock.Release();
        }
    }

    protected override string? FilterLogLine(string line)
    {
        // Core diagnostics may echo proxy credentials or configuration values.
        if (StartedKeywords.Any(keyword => line.Contains(keyword, StringComparison.Ordinal)))
            return "Mihomo SOCKS listener is ready.";
        if (FailedKeywords.Any(keyword => line.Contains(keyword, StringComparison.Ordinal)))
            return "Mihomo reported a startup failure. Check the proxy node configuration and local port.";
        return null;
    }

    protected override void OnStartFailed() { }
}
