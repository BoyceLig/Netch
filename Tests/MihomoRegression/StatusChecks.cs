using System.Collections;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using Netch;
using Netch.Controllers;
using Netch.Enums;
using Netch.Forms;
using Netch.Interfaces;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;

internal static class StatusChecks
{
    private const BindingFlags InstancePrivate = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags StaticPrivate = BindingFlags.Static | BindingFlags.NonPublic;

    // The host must await this on its STA WinForms message loop. All sockets are
    // loopback fixtures; no configured server, external DNS or core is started.
    public static async Task RunAsync()
    {
        Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA && SynchronizationContext.Current is WindowsFormsSynchronizationContext,
            "Status checks require the STA WinForms message loop.");
        Check(MainController.ServerController == null && MainController.ModeController == null, "Status checks require an isolated controller state.");
        var previousSettings = Global.Settings;
        var previousCrossThreadChecks = Control.CheckForIllegalCrossThreadCalls;
        Control.CheckForIllegalCrossThreadCalls = true;
        var previousTranslations = i18N.Data;
        var previousGeneration = MainController.ConnectionGeneration;
        var timer = (System.Timers.Timer)typeof(DelayTestHelper).GetField("Timer", StaticPrivate)!.GetValue(null)!;
        var timerWasEnabled = timer.Enabled;
        var helperWasEnabled = DelayTestHelper.Enabled;
        Global.Settings = new() { DetectionTick = 0, StartedPingInterval = -1, ServerTCPing = true, RequestTimeout = 1000 };
        i18N.Data = new Hashtable();
        DelayTestHelper.Enabled = false;
        try
        {
            await DelayStatesAsync();
            using var form = new MainForm();
            Field<NotifyIcon>(form, "NotifyIcon").Visible = false;
            _ = form.Handle;
            await SelectorRefreshAsync(form);
            await HttpStatesAndIdentityAsync(form);
            await CoreFailureIdentityAsync(form);
        }
        finally
        {
            SetMain("ServerController", null);
            SetMain("ModeController", null);
            SetMain("Socks5Server", null);
            typeof(MainController).GetField("_connectionGeneration", StaticPrivate)!.SetValue(null, previousGeneration);
            Global.Settings = previousSettings;
            Control.CheckForIllegalCrossThreadCalls = previousCrossThreadChecks;
            i18N.Data = previousTranslations;
            DelayTestHelper.Enabled = helperWasEnabled;
            if (!timerWasEnabled)
                timer.Stop();
        }
    }

    private static async Task DelayStatesAsync()
    {
        var server = new ShadowsocksRServer { Address = "127.0.0.1", Port = 1 };
        Check(server.DelayState == DelayTestState.Untested && DelayText(server.Delay) == "Untested", "A new node must show untested.");
        var observed = new ConcurrentQueue<DelayTestState>();
        var notifications = 0;
        server.DelayChanged += (_, _) => { observed.Enqueue(server.DelayState); Interlocked.Increment(ref notifications); };
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            server.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var delay = await server.PingAsync();
            Check(delay is >= 0 and < 1000 && server.DelayState == DelayTestState.Reachable, "A listening loopback port must yield a direct delay.");
            Check(DelayText(delay).EndsWith(" ms", StringComparison.Ordinal), "Successful direct delay must include units.");
            Check(observed.Contains(DelayTestState.Testing) && observed.Contains(DelayTestState.Reachable), "Direct probes must publish testing and completion.");
        }
        await server.PingAsync();
        Check(server.DelayState == DelayTestState.Unreachable && server.Delay == -2 && DelayText(server.Delay) == "Unreachable",
            "A refused connection must show unreachable instead of a raw 1000 or negative number.");
        var clone = (Server)server.Clone();
        clone.Address = "";
        var beforeCloneTest = notifications;
        await clone.PingAsync();
        Check(notifications == beforeCloneTest, "A runtime/editor clone must not inherit selector event subscriptions.");
        server.Core = (ECoreType)int.MaxValue;
        await server.PingAsync();
        Check(server.DelayState == DelayTestState.Error && DelayText(server.Delay) == "Error", "Probe setup errors must have an explicit error state.");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try { await server.PingAsync(canceled.Token); throw new InvalidOperationException("Pre-canceled ping was not canceled."); }
        catch (OperationCanceledException) { }
        Check(server.DelayState == DelayTestState.Error, "A pre-canceled ping must retain the last completed state.");
        using var cancelWhileTesting = new CancellationTokenSource();
        var interrupted = new ShadowsocksRServer { Address = "" };
        interrupted.DelayChanged += (_, _) =>
        {
            if (interrupted.DelayState == DelayTestState.Testing)
                cancelWhileTesting.Cancel();
        };
        try { await interrupted.PingAsync(cancelWhileTesting.Token); throw new InvalidOperationException("An in-progress ping was not canceled."); }
        catch (OperationCanceledException) { }
        Check(interrupted.DelayState == DelayTestState.Untested, "Canceling an in-progress ping must restore its stable state instead of leaving testing.");

        typeof(Server).GetField("_pingGeneration", InstancePrivate)!.SetValue(server, 17);
        var update = typeof(Server).GetMethod("UpdateDelay", InstancePrivate)!;
        update.Invoke(server, [16, 12]);
        Check(server.DelayState == DelayTestState.Error, "A late result from an older probe must be ignored.");
        update.Invoke(server, [17, -3]);
        Check(server.DelayState == DelayTestState.Testing && DelayText(server.Delay) == "Testing", "The in-progress state must be explicit.");
        update.Invoke(server, [17, 23]);
        Check(server.DelayState == DelayTestState.Reachable && DelayText(server.Delay) == "23 ms", "The current probe must be allowed to complete.");
    }

    private static async Task SelectorRefreshAsync(MainForm form)
    {
        var server = new ShadowsocksRServer { Address = "", Port = 1 };
        Global.Settings.Server.Add(server);
        Invoke(form, "LoadServers");
        var selector = Field<ComboBox>(form, "ServerComboBox");
        _ = selector.Handle;
        var refreshed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        InvalidateEventHandler invalidate = (_, _) => refreshed.TrySetResult(true);
        selector.Invalidated += invalidate;
        try
        {
            await Task.Run(() => server.PingAsync());
            await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Check(selector.Items.Count == 1 && ReferenceEquals(selector.Items[0], server), "Background delay refresh must preserve selector objects and selection.");
            Check(server.DelayState == DelayTestState.Unreachable, "Background delay result must reach the normal node selector.");
        }
        finally { selector.Invalidated -= invalidate; }
        Global.Settings.Server.Clear();
        Invoke(form, "LoadServers");
        Check(typeof(Server).GetField("DelayChanged", InstancePrivate)!.GetValue(server) == null,
            "Reloading the selector must detach removed server subscriptions.");
    }

    private static async Task HttpStatesAndIdentityAsync(MainForm form)
    {
        var label = Field<ToolStripStatusLabel>(form, "HttpStatusLabel");
        using var fixture = new HangingSocks();
        var controller = SeedConnection(form, fixture.Port);
        var timeout = InvokeTask(form, "HttpConnectAsync");
        using (await fixture.AcceptAsync())
        {
            Check(label.Text == "HTTP: Testing" && !label.Enabled && label.Available, "HTTP must show testing as soon as its one-shot check starts.");
            await timeout.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Check(label.Text == "HTTP: Timeout" && label.Enabled && form.State == State.Started && controller.Stops == 0,
            "An HTTP timeout must remain separate from core startup/liveness.");

        var available = InvokeTask(form, "HttpConnectAsync");
        using (var client = await fixture.AcceptAsync())
            await Task.WhenAll(ReplyHttp204Async(client), available).WaitAsync(TimeSpan.FromSeconds(5));
        var availableText = label.Text ?? "";
        Check(availableText.StartsWith("HTTP: Available (", StringComparison.Ordinal) && availableText.EndsWith(" ms)", StringComparison.Ordinal) && label.Enabled,
            "A completed HTTP 204 through the local SOCKS fixture must show available and its HTTP delay.");

        var failed = InvokeTask(form, "HttpConnectAsync");
        (await fixture.AcceptAsync()).Dispose();
        await failed.WaitAsync(TimeSpan.FromSeconds(3));
        Check(label.Text == "HTTP: Failed" && label.Enabled, "A failed SOCKS/HTTP exchange must not be labeled timeout.");

        var old = InvokeTask(form, "HttpConnectAsync");
        using var oldClient = await fixture.AcceptAsync();
        var current = InvokeTask(form, "HttpConnectAsync");
        using var currentClient = await fixture.AcceptAsync();
        var currentSource = Field<CancellationTokenSource>(form, "_httpConnectCts");
        await old.WaitAsync(TimeSpan.FromSeconds(3));
        Check(label.Text == "HTTP: Testing" && !label.Enabled && ReferenceEquals(Field<CancellationTokenSource>(form, "_httpConnectCts"), currentSource),
            "A superseded HTTP callback must not re-enable, clear or replace the current test.");
        currentClient.Dispose();
        await current.WaitAsync(TimeSpan.FromSeconds(3));

        var pending = InvokeTask(form, "HttpConnectAsync");
        using var pendingClient = await fixture.AcceptAsync();
        Check(await form.StopAsync(controller), "The matching synthetic controller must stop.");
        await pending.WaitAsync(TimeSpan.FromSeconds(3));
        Check(form.State == State.Stopped && string.IsNullOrEmpty(label.Text) && !label.Available && label.Enabled,
            "Stopping must clear connectivity labels and suppress canceled HTTP results.");
        var afterStop = InvokeTask(form, "HttpConnectAsync");
        await afterStop;
        Check(string.IsNullOrEmpty(label.Text) && !label.Available, "A stopped connection must not start another HTTP probe.");
    }

    private static async Task CoreFailureIdentityAsync(MainForm form)
    {
        var old = new SyntheticController();
        var current = SeedConnection(form, 1);
        var label = Field<ToolStripStatusLabel>(form, "StatusLabel");
        var before = label.Text;
        await Task.Run(() => form.ReportCoreFailureAsync(old, "stale failure"));
        Check(current.Stops == 0 && form.State == State.Started && label.Text == before && ReferenceEquals(MainController.ServerController, current),
            "An old core exit must not stop/reset/report over the current connection.");

        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        current.StopGate = release.Task;
        SetState(form, State.Starting);
        var uiGeneration = Field<long>(form, "_connectionUiGeneration");
        var report = Task.Run(() => form.ReportCoreFailureAsync(current, "fixture core failed"));
        await current.StopEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(form.State == State.Stopping && Field<long>(form, "_connectionUiGeneration") != uiGeneration,
            "Core failure during startup must invalidate the pending UI start continuation before awaiting cleanup.");
        var duplicateStop = form.StopAsync(current);
        release.SetResult(true);
        await Task.WhenAll(report, duplicateStop).WaitAsync(TimeSpan.FromSeconds(3));
        Check(current.Stops == 1 && form.State == State.Stopped && MainController.ServerController == null && (label.Text ?? "").Contains("fixture core failed", StringComparison.Ordinal),
            "Current core failure must marshal to the UI, share pending cleanup and report the error after stop.");
        current = SeedConnection(form, 1);
        before = label.Text;
        await form.ReportCoreFailureAsync(old, "late old failure");
        Check(current.Stops == 0 && form.State == State.Started && label.Text == before, "A late failure must leave a restarted connection intact.");
        SetMain("ServerController", null);
        SetMain("Socks5Server", null);
        SetState(form, State.Stopped);
    }

    private static SyntheticController SeedConnection(MainForm form, int port)
    {
        var controller = new SyntheticController();
        SetMain("ServerController", controller);
        SetMain("ModeController", null);
        SetMain("Socks5Server", new SocksServer { Address = "127.0.0.1", Port = port });
        typeof(MainController).GetField("_connectionGeneration", StaticPrivate)!.SetValue(null, MainController.ConnectionGeneration + 1);
        SetState(form, State.Started);
        return controller;
    }

    private sealed class SyntheticController : IServerController
    {
        public string Name => "status fixture";
        public ushort? Socks5LocalPort { get; set; }
        public string? LocalAddress { get; set; }
        public int Stops { get; private set; }
        public Task? StopGate { get; set; }
        public TaskCompletionSource<bool> StopEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<SocksServer> StartAsync(Server server) => throw new InvalidOperationException("Status fixture cannot start a real core.");
        public async Task StopAsync()
        {
            Stops++;
            StopEntered.TrySetResult(true);
            if (StopGate != null)
                await StopGate;
        }
    }

    private static async Task ReplyHttp204Async(TcpClient client)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var token = timeout.Token;
        var stream = client.GetStream();
        var greeting = new byte[2];
        await stream.ReadExactlyAsync(greeting, token);
        Check(greeting[0] == 5, "The HTTP fixture must receive SOCKS5.");
        await stream.ReadExactlyAsync(new byte[greeting[1]], token);
        await stream.WriteAsync(new byte[] { 5, 0 }, token);
        var connect = new byte[4];
        await stream.ReadExactlyAsync(connect, token);
        Check(connect[0] == 5 && connect[1] == 1, "The fixture must receive a SOCKS CONNECT command.");
        var addressLength = connect[3] switch { 1 => 4, 4 => 16, 3 => -1, _ => throw new InvalidOperationException("Unknown SOCKS address type.") };
        if (addressLength == -1)
        {
            var length = new byte[1];
            await stream.ReadExactlyAsync(length, token);
            addressLength = length[0];
        }
        // Consume the requested address without resolving or connecting to it.
        await stream.ReadExactlyAsync(new byte[addressLength + 2], token);
        await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 80 }, token);
        var request = new StringBuilder();
        var buffer = new byte[1024];
        while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            var count = await stream.ReadAsync(buffer, token);
            Check(count > 0 && request.Length + count <= 8192, "The HTTP fixture must receive a bounded HTTP request.");
            request.Append(Encoding.ASCII.GetString(buffer, 0, count));
        }
        Check(request.ToString().StartsWith("GET ", StringComparison.Ordinal), "HTTP availability must perform an HTTP request after the SOCKS handshake.");
        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), token);
    }

    // Accepts but never forwards or resolves any requested destination. Closing
    // the accepted socket simulates failure; retaining it exercises timeout.
    private sealed class HangingSocks : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public HangingSocks() => _listener.Start();
        public async Task<TcpClient> AcceptAsync() => await _listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(3));
        public void Dispose() => _listener.Stop();
    }

    private static string DelayText(int delay) => (string)typeof(MainForm).GetMethod("GetDelayText", StaticPrivate)!.Invoke(null, [delay])!;
    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, InstancePrivate)!.GetValue(owner)!;
    private static object? Invoke(object owner, string name) => owner.GetType().GetMethod(name, InstancePrivate)!.Invoke(owner, null);
    private static Task InvokeTask(object owner, string name) => (Task)Invoke(owner, name)!;
    private static void SetState(MainForm form, State state) => typeof(MainForm).GetProperty(nameof(MainForm.State))!.SetValue(form, state);
    private static void SetMain(string name, object? value) => typeof(MainController).GetProperty(name)!.SetValue(null, value);
    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
