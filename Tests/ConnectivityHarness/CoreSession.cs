using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Netch;
using Netch.Controllers;
using Netch.Enums;
using Netch.Interfaces;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;

namespace Netch.ConnectivityHarness;

internal sealed class CoreSession : IAsyncDisposable
{
    private readonly IServerController _controller;
    private readonly ushort _port;
    private Process? _lease;
    private bool _disposed;
    public SocksServer Socks { get; private set; } = null!;

    private CoreSession(IServerController controller, ushort port)
    {
        _controller = controller;
        _port = port;
    }

    public static async Task<CoreSession> StartAsync(Server source, ECoreType core, bool useTun = false)
    {
        var node = (Server)source.Clone();
        node.Core = core;
        var port = FreePort();
        // Xray and sing-box generate their listener from Global.Settings. Keep
        // both settings and controller properties in agreement in this worker.
        Global.Settings.Socks5LocalPort = port;
        Global.Settings.LocalAddress = IPAddress.Loopback.ToString();
        Directory.CreateDirectory(Path.Combine(Global.NetchDir, "data"));
        CoreCapabilities.Validate(node, core);
        await CoreRuntime.VerifyAsync(core, node);
        IServerController controller = core switch
        {
            ECoreType.Xray => new QuietXrayController(),
            ECoreType.Singbox => new QuietSingboxController(),
            ECoreType.Mihomo => CreateMihomoController(useTun),
            _ => throw new ArgumentOutOfRangeException(nameof(core))
        };
        controller.Socks5LocalPort = port;
        controller.LocalAddress = IPAddress.Loopback.ToString();
        var session = new CoreSession(controller, port);
        try
        {
            session.Socks = await controller.StartAsync(node);
            session.Socks.RemoteHosts = CoreConnectionTargets.GetHosts(node);
            session.Socks.RemoteDns = node.EffectiveDns;
            var process = ((Guard)controller).Instance;
            session._lease = Process.GetProcessById(process.Id);
            _ = session._lease.Handle;
            Evidence.Require(session.Socks.Port == port, "Controller returned an unexpected SOCKS listener.");
            using var ready = new TcpClient();
            await ready.ConnectAsync(IPAddress.Loopback, port, CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    private static MihomoController CreateMihomoController(bool useTun)
    {
        var controller = new MihomoController();
        var property = typeof(MihomoController).GetProperty("UseTunRouting",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Mihomo routing control is unavailable.");
        property.SetValue(controller, useTun);
        return controller;
    }

    public static async Task ValidateAsync(Server source, ECoreType core)
    {
        var node = (Server)source.Clone();
        node.Core = core;
        Global.Settings.Socks5LocalPort = FreePort();
        CoreCapabilities.Validate(node, core);
        await CoreRuntime.VerifyAsync(core, node);
        JsonObject root = core switch
        {
            ECoreType.Xray => await V2rayConfigUtils.GenerateClientConfigAsync(node),
            ECoreType.Singbox => await SingboxConfigUtils.GenerateClientConfigAsync(node),
            ECoreType.Mihomo => await MihomoConfigUtils.GenerateClientConfigAsync(node, Global.Settings.Socks5LocalPort),
            _ => throw new ArgumentOutOfRangeException(nameof(core))
        };
        try { await CoreRuntime.ValidateConfigurationAsync(core, root); }
        finally { root.Clear(); }
    }

    internal static ushort FreePort()
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            using var tcp = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
            tcp.Start();
            var port = (ushort)((IPEndPoint)tcp.LocalEndpoint).Port;
            try
            {
                using var udp = new UdpClient(AddressFamily.InterNetwork);
                udp.ExclusiveAddressUse = true;
                udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, port));
                return port;
            }
            catch (SocketException) { }
        }
        throw new IOException("Could not reserve an isolated TCP/UDP port.");
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            await _controller.StopAsync().WaitAsync(TimeSpan.FromSeconds(20));
            if (_lease != null)
                Evidence.Require(_lease.HasExited, "Core process remained alive after StopAsync.");
            using var tcp = new TcpListener(IPAddress.Loopback, _port) { ExclusiveAddressUse = true };
            tcp.Start();
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.ExclusiveAddressUse = true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, _port));
        }
        finally
        {
            _lease?.Dispose();
            // These paths exist only below the marker-verified worker directory.
            // Guard output and generated configs can contain test credentials.
            var config = Path.Combine(Global.NetchDir, Constants.TempConfig);
            if (File.Exists(config)) File.Delete(config);
            var logs = Path.Combine(Global.NetchDir, "logging");
            if (Directory.Exists(logs))
                foreach (var file in Directory.GetFiles(logs)) File.Delete(file);
        }
    }

    // Keep the production startup/stop implementations, suppressing only the
    // failure handler that would open a private diagnostic file in a desktop app.
    private sealed class QuietXrayController : V2rayController
    {
        protected override void OnStartFailed() { }
    }
    private sealed class QuietSingboxController : SingboxController
    {
        protected override void OnStartFailed() { }
    }
}
