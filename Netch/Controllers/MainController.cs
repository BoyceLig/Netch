using Microsoft.VisualStudio.Threading;
using Netch.Enums;
using Netch.Interfaces;
using Netch.Models;
using Netch.Models.Modes;
using Netch.Servers;
using Netch.Services;
using Netch.Utils;
using System.Diagnostics;

namespace Netch.Controllers;

public static class MainController
{
    public static SocksServer? Socks5Server { get; private set; }

    public static Server? Server { get; private set; }

    public static Mode? Mode { get; private set; }

    public static IServerController? ServerController { get; private set; }

    public static IModeController? ModeController { get; private set; }

    private static readonly AsyncSemaphore Lock = new(1);
    private static long _connectionGeneration;

    public static long ConnectionGeneration => Interlocked.Read(ref _connectionGeneration);

    public static async Task StartAsync(Server server, Mode? mode = null)
    {
        using var releaser = await Lock.EnterAsync();
        Interlocked.Increment(ref _connectionGeneration);

        Log.Information("Start MainController: {Server} {Mode}", $"{server.ConfigType}", mode == null ? "Null" : $"[{(int)mode.Type}]{mode.i18NRemark}");

        server = (Server)server.Clone();
        var core = CoreCapabilities.Resolve(server);
        // Keep preflight, bootstrap and startup on the same core if settings change while awaiting.
        server.Core = core;
        CoreCapabilities.Validate(server, core);
        await CoreRuntime.VerifyAsync(core, server);
        var remoteHosts = CoreConnectionTargets.GetHosts(server);
        var remoteDns = server.EffectiveDns;
        // Populate bootstrap caches before a TUN changes routes. An unavailable
        // backup peer must not prevent the core from trying its other remotes.
        await Task.WhenAll(remoteHosts.Select(host => DnsUtils.LookupServerAsync(host, remoteDns)));

        // TODO Disable NAT Type Test setting
        // cache STUN Server ip to prevent "Wrong STUN Server"
        DnsUtils.LookupAsync(Global.Settings.STUN_Server).Forget();

        Server = server;
        Mode = mode;

        await Task.WhenAll(Task.Run(NativeMethods.RefreshDNSCache), Task.Run(Firewall.AddNetchFwRules));

        try
        {
            if (mode != null)
            {
                ModeController = ModeService.GetModeControllerByType(mode.Type, out var modePort, out var portName);


                if (modePort != null)
                    TryReleaseTcpPort((ushort)modePort, portName);
            }

            //如果是 Socks5 服务器且没有密码
            //或者如果是 Socks5 服务器，且模式控制器支持 Socks5 则直接使用该服务器
            //if (Server is SocksServer socks5 && (ModeController == null ? socks5.Auth() : (!socks5.Auth() || ModeController.Features.HasFlag(ModeFeature.SupportSocks5Auth))))
            //{

            //    Socks5Server = socks5;
            //}
            //else
            //{
            // Start Server Controller to get a local socks5 server
            Log.Debug("Server Information: {Data}", $"{server.ConfigType} {server.MaskedData()}");

            ServerController = CoreCapabilities.CreateController(server);
            Global.MainForm.StatusText(i18N.TranslateFormat("Starting {0}", ServerController.Name));

            if (ServerController is MihomoController mihomo)
            {
                // Mihomo checks TCP and UDP on its actual loopback port. Do not
                // reclaim the global port when the node may use another one.
                mihomo.UseTunRouting = ModeController is TUNController;
            }
            else
            {
                TryReleaseTcpPort(ServerController.Socks5LocalPort(), "Socks5");
            }
            Socks5Server = await ServerController.StartAsync(server);
            Socks5Server.RemoteHosts = remoteHosts;
            Socks5Server.RemoteDns = remoteDns;

            StatusPortInfoText.Socks5Port = (ushort)Socks5Server.Port;
            StatusPortInfoText.UpdateShareLan(core == ECoreType.Mihomo);
            //}

            // Start Mode Controller
            if (mode != null)
            {
                Global.MainForm.StatusText(i18N.TranslateFormat("Starting {0}", ModeController.Name));
                await ModeController.StartAsync(Socks5Server, mode);

                // Process mode forwards game traffic on Redirector threads inside
                // this process; keep it responsive while games load the CPU.
                using var current = Process.GetCurrentProcess();
                ProcessTuning.Boost(current, "Netch");
            }
        }
        catch (Exception e)
        {
            await StopControllersAsync();

            switch (e)
            {
                case DllNotFoundException:
                case FileNotFoundException:
                    throw new Exception(e.Message + "\n\n" + i18N.Translate("Missing File or runtime components"));
                case MessageException:
                    throw;
                default:
                    Log.Error(e, "Unhandled Exception When Start MainController");
                    Utils.Utils.Open(Constants.LogFile);
                    throw new MessageException($"{i18N.Translate("Unhandled Exception")}\n{e.Message}");
            }
        }
    }

    public static async Task StopAsync()
    {
        await StopCoreAsync(null);
    }

    public static Task<bool> StopAsync(IServerController expectedController)
    {
        return StopCoreAsync(expectedController);
    }

    private static async Task<bool> StopCoreAsync(IServerController? expectedController)
    {
        var controller = ServerController;
        if (expectedController != null && !ReferenceEquals(controller, expectedController))
            return false;
        (controller as SingboxController)?.CancelAuthentication();
        (controller as MihomoController)?.CancelStartup();

        using var _ = await Lock.EnterAsync();
        if (expectedController != null && !ReferenceEquals(ServerController, expectedController))
            return false;
        await StopControllersAsync();
        return true;
    }

    private static async Task StopControllersAsync()
    {
        if (ServerController == null && ModeController == null)
            return;

        Log.Information("Stop Main Controller");
        StatusPortInfoText.Reset();

        // Capture synchronous StopAsync failures as faulted tasks too, so one
        // controller cannot prevent the other from stopping or skip state cleanup.
        static async Task StopControllerAsync(IController? controller)
        {
            if (controller != null)
                await controller.StopAsync();
        }

        var tasks = new[]
        {
            StopControllerAsync(ServerController),
            StopControllerAsync(ModeController)
        };

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (Exception e)
        {
            Log.Error(e, "MainController Stop Error");
        }

        ServerController = null;
        ModeController = null;
        Socks5Server = null;

        using var current = Process.GetCurrentProcess();
        ProcessTuning.Restore(current);
    }

    public static void PortCheck(ushort port, string portName, PortType portType = PortType.Both)
    {
        try
        {
            PortHelper.CheckPort(port, portType);
        }
        catch (PortInUseException)
        {
            throw new MessageException(i18N.TranslateFormat("The {0} port is in use.", $"{portName} ({port})"));
        }
        catch (PortReservedException)
        {
            throw new MessageException(i18N.TranslateFormat("The {0} port is reserved by system.", $"{portName} ({port})"));
        }
    }

    public static void TryReleaseTcpPort(ushort port, string portName)
    {
        foreach (var p in PortHelper.GetProcessByUsedTcpPort(port))
        {
            var fileName = p.MainModule?.FileName;
            if (fileName == null)
                continue;

            if (fileName.StartsWith(Global.NetchDir))
            {
                p.Kill();
                p.WaitForExit();
            }
            else
            {
                throw new MessageException(i18N.TranslateFormat("The {0} port is used by {1}.", $"{portName} ({port})", $"({p.Id}){fileName}"));
            }

            //var pids = GetPidByUdpPort(port);
            //foreach (var pid in pids)
            //{
            //    try
            //    {
            //        var process = Process.GetProcessById(pid);

            //        Log.Verbose($"Killing PID {pid} ({process.ProcessName})");

            //        process.Kill();
            //        process.WaitForExit();
            //    }
            //    catch (Exception ex)
            //    {
            //        Log.Verbose($"Failed to kill PID {pid}: {ex.Message}");
            //    }
            //}

        }

        PortCheck(port, portName, PortType.TCP);
    }

    public static List<int> GetPidByUdpPort(int port)
    {
        var pids = new List<int>();

        var startInfo = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c netstat -ano -p udp | findstr :{port}",
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(startInfo);
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        if (string.IsNullOrWhiteSpace(output))
            return pids;

        var lines = output.Split('\n');

        foreach (var line in lines)
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length < 4)
                continue;

            if (int.TryParse(parts[^1], out int pid))
            {
                pids.Add(pid);
            }
        }

        return pids;
    }

    public static Task<NatTypeTestResult> DiscoveryNatTypeAsync(CancellationToken ctx = default)
    {
        Debug.Assert(Socks5Server != null, nameof(Socks5Server) + " != null");
        return Socks5ServerTestUtils.DiscoveryNatTypeAsync(Socks5Server, ctx);
    }

    public static Task<int?> HttpConnectAsync(CancellationToken ctx = default)
    {
        var proxy = Socks5Server;
        return proxy == null ? Task.FromResult<int?>(null) : Socks5ServerTestUtils.HttpConnectAsync(proxy, ctx);
    }
}