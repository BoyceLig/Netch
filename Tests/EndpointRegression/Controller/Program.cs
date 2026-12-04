using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Netch;
using Netch.Controllers;
using Netch.Enums;
using Netch.Forms;
using Netch.Interfaces;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;

internal static class Program
{
    private static int _checks;
    private static void Assert(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
        _checks++;
    }
    private static JsonObject Root(EConfigType type) => type == EConfigType.Http
        ? new JsonObject { ["outbounds"] = new JsonArray(new JsonObject { ["type"] = "direct" }) }
        : new JsonObject { ["endpoints"] = new JsonArray(new JsonObject { ["type"] = type == EConfigType.OpenVPN ? "openvpn-client" : "openconnect", ["tag"] = "isolated-vpn" }) };
    private static void Reset(EConfigType type)
    {
        Guard.Starts = Guard.Stops = SingboxConfigUtils.Calls = 0;
        SingboxConfigUtils.Generate = _ => Task.FromResult<object>(Root(type));
        CoreRuntime.Validate = (_, _, _) => throw new Exception("Unexpected validation call.");
    }
    [STAThread]
    private static void Main()
    {
        WindowsFormsSynchronizationContext.AutoInstall = false;
        _ = Global.MainForm;
        try { VerifyStaticUiTranslation(); RunAsync().GetAwaiter().GetResult(); }
        catch (Exception exception) { Console.WriteLine("Controller/UI checks failed: " + exception); Environment.ExitCode = 1; }
        finally { Global.MainForm.Dispose(); }
    }
    private static void VerifyStaticUiTranslation()
    {
        i18N.Load("zh-CN");
        try
        {
            Form Create(Netch.Services.EndpointAuthenticationChallenge challenge) => (Form)typeof(EndpointAuthenticationForm)
                .GetConstructor(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                    null, new[] { typeof(Netch.Services.EndpointAuthenticationChallenge), typeof(string) }, null)
                .Invoke(new object[] { challenge, "OpenVPN authentication" });
            List<Control> All(Control root) => root.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(All(child))).ToList();
            using var credentials = Create(new Netch.Services.EndpointAuthenticationChallenge
            {
                Kind = "credentials", Banner = "Cancel", Error = "Password", Message = "Continue",
                Username = "Continue", SecretMessage = "Username"
            });
            var controls = All(credentials);
            Assert(credentials.Text == "OpenVPN 身份验证" && controls.OfType<Button>().Any(button => button.Text == "继续") &&
                controls.OfType<Button>().Any(button => button.Text == "取消"), "Static auth title/buttons are not translated.");
            Assert(controls.OfType<Label>().Any(label => label.Text == "用户名") && controls.OfType<Label>().Any(label => label.Text == "密码"), "Static credential labels are not translated.");
            Assert(controls.OfType<TextBox>().Any(text => text.Text == "Cancel\r\n\r\nPassword\r\n\r\nContinue"), "Server banner/error/message was translated.");
            Assert(controls.OfType<Label>().Any(label => label.Text == "Username") && controls.OfType<TextBox>().Any(text => text.Text == "Continue"), "Server secret prompt or username was translated.");

            using var serverForm = Create(new Netch.Services.EndpointAuthenticationChallenge
            {
                Kind = "form", Fields = new()
                {
                    new() { Key = "server-select", Label = "Username", Kind = "select", Value = "Password", Options = new() { new("first", "Continue"), new("Password", "Cancel") } }
                }
            });
            controls = All(serverForm);
            Assert(controls.OfType<Label>().Any(label => label.Text == "Username") &&
                controls.OfType<ComboBox>().Single().SelectedItem is KeyValuePair<string, string> { Key: "Password", Value: "Cancel" }, "Server form labels, choices, or values were translated.");

            using var fallback = Create(new Netch.Services.EndpointAuthenticationChallenge
            {
                Kind = "form", Fields = new()
                {
                    new() { Key = "default", Kind = "select", Value = "missing", Options = new() { new("first", "First"), new("second", "Second") } },
                    new() { Key = "empty", Kind = "select", Value = "missing" }
                }
            });
            var selections = All(fallback).OfType<ComboBox>().ToList();
            Assert(selections[0].SelectedItem is KeyValuePair<string, string> { Key: "first" }, "Unknown server choice must select the first offered option before the window is shown.");
            Assert(selections[1].Items.Count == 0 && selections[1].SelectedIndex == -1, "Empty server choices must not throw or invent a response.");

            using var browser = Create(new Netch.Services.EndpointAuthenticationChallenge
            {
                Kind = "browser", Browser = new()
                {
                    Url = "https://synthetic.invalid/signin?token=synthetic-token", CookieNames = new() { "Cancel" }, EarlyCookieNames = new() { "Password" }
                }
            });
            controls = All(browser);
            Assert(controls.OfType<Label>().Any(label => label.Text == "Cookie：Cancel") &&
                controls.OfType<Label>().Any(label => label.Text == "提前返回的 Cookie：Password"), "Server cookie names were translated with their label prefix.");
            Assert(controls.OfType<Button>().Any(button => button.Text == "打开登录页面（synthetic.invalid）") &&
                controls.All(control => !control.Text.Contains("synthetic-token", StringComparison.Ordinal)), "Browser button no longer shows only the server host.");
        }
        finally { i18N.Load("en-US"); }
    }
    private static async Task RunAsync()
    {
        foreach (var type in new[] { EConfigType.OpenVPN, EConfigType.OpenConnect })
        {
            Reset(type);
            var controller = new SingboxController();
            controller.CancelAuthentication();
            try { await controller.StartAsync(new Server { ConfigType = type }); throw new Exception("Pre-start cancellation lost."); }
            catch (MessageException exception) { Assert(exception.Message.Contains("canceled"), "Pre-start cancel must remain latched."); }
            Assert(SingboxConfigUtils.Calls == 0 && Guard.Starts == 0, "Canceled controller generated config or started a process.");
            controller.Instance.Dispose();

            Reset(type);
            var safe = new MessageException("Sanitized shared validation failure.");
            var port = 0;
            CoreRuntime.Validate = (core, root, token) =>
            {
                Assert(core == ECoreType.Singbox && token.CanBeCanceled, "Endpoint validation must use sing-box and its lifetime token.");
                Assert(root["log"]["disabled"].GetValue<bool>(), "Endpoint validation must inspect final suppressed-log config.");
                Assert(root["services"].AsArray().Single()["type"].GetValue<string>() == "api", "Managed API missing during shared validation.");
                Assert(root["endpoints"].AsArray().Count == 1, "Object generator became a quoted JSON string.");
                port = root["services"][0]["listen_port"].GetValue<int>();
                using var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
                try { listener.Start(); throw new Exception("API reservation released before config validation."); }
                catch (SocketException) { Assert(true, "API port stays reserved during validation."); }
                throw safe;
            };
            controller = new SingboxController();
            try { await controller.StartAsync(new Server { ConfigType = type }); throw new Exception("Invalid config started."); }
            catch (MessageException exception) { Assert(ReferenceEquals(exception, safe), "Shared sanitized exception was replaced."); }
            Assert(Guard.Starts == 0 && Guard.Stops == 1, "Validation failure must stop before process startup.");
            using (var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true }) { listener.Start(); Assert(true, "Validation failure releases API port."); }
            controller.Instance.Dispose();

            Reset(type);
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            CoreRuntime.Validate = async (_, _, token) => { entered.TrySetResult(true); await Task.Delay(Timeout.InfiniteTimeSpan, token); };
            controller = new SingboxController();
            var startup = controller.StartAsync(new Server { ConfigType = type });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            controller.CancelAuthentication();
            try { await startup.WaitAsync(TimeSpan.FromSeconds(2)); throw new Exception("Validation cancellation lost."); }
            catch (MessageException exception) { Assert(exception.Message == "VPN authentication was canceled.", "Validation cancellation must stay sanitized and explicit."); }
            Assert(Guard.Starts == 0, "Canceled validation started a process.");
            controller.Instance.Dispose();

            Reset(type);
            var generated = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            SingboxConfigUtils.Generate = _ => generated.Task;
            controller = new SingboxController();
            startup = controller.StartAsync(new Server { ConfigType = type });
            controller.CancelAuthentication();
            generated.TrySetResult(Root(type));
            try { await startup.WaitAsync(TimeSpan.FromSeconds(2)); throw new Exception("Generation cancellation lost."); }
            catch (MessageException exception) { Assert(exception.Message.Contains("canceled"), "Cancel during generation was not retained."); }
            Assert(Guard.Starts == 0, "Stop during generation started a process.");
            controller.Instance.Dispose();
        }
        Reset(EConfigType.Http);
        var ordinarySafe = new MessageException("Ordinary config rejected safely.");
        CoreRuntime.Validate = (core, root, token) => { Assert(core == ECoreType.Singbox && root["outbounds"] is JsonArray, "Ordinary config must be validated as an object."); throw ordinarySafe; };
        var ordinary = new SingboxController();
        try { await ordinary.StartAsync(new Server { ConfigType = EConfigType.Http }); throw new Exception("Invalid ordinary config started."); }
        catch (MessageException exception) { Assert(ReferenceEquals(exception, ordinarySafe), "Ordinary sanitized validation exception was replaced."); }
        Assert(!File.Exists(Constants.TempConfig) && Guard.Starts == 0, "Ordinary invalid config was persisted or started.");
        await ordinary.StopAsync();
        ordinary.Instance.Dispose();
        await FailureUiAsync();
        Assert(!File.Exists(Constants.TempConfig), "Controller checks wrote a configuration file.");
        Console.WriteLine($"PASS: {_checks} controller/UI validation-order, cancellation, and stale-callback assertions; no process/network startup.");
    }
    private static async Task FailureUiAsync()
    {
        var owner = Global.MainForm;
        var expected = new DummyController();
        var replacement = new DummyController();
        MainController.ServerController = expected;
        var report = EndpointAuthenticationForm.ReportConnectionFailureAsync(expected, "Safe failure");
        Assert(owner.Queued == 1 && owner.Stops == 0, "Failure handling must be posted to UI.");
        MainController.ServerController = replacement;
        owner.RunNext();
        await report.WaitAsync(TimeSpan.FromSeconds(2));
        Assert(owner.Stops == 0 && ReferenceEquals(MainController.ServerController, replacement), "Old queued failure stopped replacement connection.");
        Assert(owner.Notifications == 0, "Old queued failure notified replacement connection.");

        MainController.ServerController = expected;
        report = EndpointAuthenticationForm.ReportConnectionFailureAsync(expected, "Safe failure");
        owner.RunNext();
        await report.WaitAsync(TimeSpan.FromSeconds(2));
        Assert(owner.Stops == 1 && MainController.ServerController == null, "Current failure did not stop the main connection.");
        Assert(owner.Queued == 1, "Failure notification must be posted to UI after cleanup.");
        MainController.ServerController = replacement;
        owner.RunNext();
        Assert(owner.Notifications == 0 && owner.StatusUpdates == 0, "Delayed notification overwrote replacement connection state.");

        MainController.ServerController = expected;
        report = EndpointAuthenticationForm.ReportConnectionFailureAsync(expected, "Safe failure");
        owner.RunNext();
        await report.WaitAsync(TimeSpan.FromSeconds(2));
        owner.RunNext();
        Assert(owner.Notifications == 1 && owner.StatusUpdates == 1, "Current failure did not report final stopped state.");

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var prompt = EndpointAuthenticationForm.PromptAsync(new Netch.Services.EndpointAuthenticationChallenge { Kind = "secret" }, "Canceled", canceled.Token);
        try { await prompt.WaitAsync(TimeSpan.FromSeconds(2)); throw new Exception("Pre-canceled prompt returned successfully."); }
        catch (OperationCanceledException) { Assert(true, "Canceled prompt closes independently of UI queue."); }
        owner.RunNext();
        Assert(owner.Queued == 0, "Canceled queued prompt remained pending.");

        var stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.StopOperation = controller =>
        {
            Assert(ReferenceEquals(controller, expected), "Expected controller was not forwarded to guarded owner stop.");
            return stopped.Task;
        };
        MainController.ServerController = expected;
        report = EndpointAuthenticationForm.ReportConnectionFailureAsync(expected, "Stale failure");
        owner.RunNext();
        Assert(!report.IsCompleted, "Guarded stop was not awaited.");
        MainController.ServerController = replacement;
        MainController.ConnectionGeneration++;
        stopped.TrySetResult(false);
        await report.WaitAsync(TimeSpan.FromSeconds(2));
        Assert(owner.Queued == 0 && owner.Notifications == 1, "False guarded stop result queued a stale notification.");
        Assert(ReferenceEquals(MainController.ServerController, replacement), "Reporter modified replacement after guarded stop lost ownership.");
        owner.StopOperation = null;

        MainController.ServerController = expected;
        report = EndpointAuthenticationForm.ReportConnectionFailureAsync(expected, "Old generation failure");
        owner.RunNext();
        await report.WaitAsync(TimeSpan.FromSeconds(2));
        Assert(owner.Queued == 1 && MainController.ServerController == null, "Successful guarded stop did not queue notification.");
        // A newer connection can start and stop before the notification runs.
        MainController.ConnectionGeneration++;
        owner.RunNext();
        Assert(owner.Notifications == 1 && owner.StatusUpdates == 1, "Old generation notification overwrote a later stopped connection.");
    }
}
namespace Netch
{
    internal static class Global
    {
        public static TestMainForm MainForm { get; } = new();
        public static JsonSerializerOptions NewCustomJsonSerializerOptions() => new();
    }
    internal static class Constants
    {
        public static string TempConfig { get; } = Path.Combine(Path.GetTempPath(), "netch-controller-must-not-exist-" + Guid.NewGuid().ToString("N") + ".json");
    }
    internal sealed class TestMainForm : Form
    {
        private readonly ConcurrentQueue<Action> _queue = new();
        public int Queued => _queue.Count;
        public int Stops { get; private set; }
        public int Notifications { get; private set; }
        public int StatusUpdates { get; private set; }
        public Func<IServerController, Task<bool>> StopOperation { get; set; }
        public new IAsyncResult BeginInvoke(Delegate action) { _queue.Enqueue((Action)action); return Task.CompletedTask; }
        public void RunNext() { if (!_queue.TryDequeue(out var action)) throw new Exception("No queued UI callback."); action(); }
        public Task StopAsync() => throw new Exception("Unguarded UI stop must not be called.");
        public Task<bool> StopAsync(IServerController expectedController)
        {
            if (!ReferenceEquals(MainController.ServerController, expectedController)) return Task.FromResult(false);
            Stops++;
            if (StopOperation != null) return StopOperation(expectedController);
            MainController.ServerController = null;
            return Task.FromResult(true);
        }
        public void StatusText(string message) { StatusUpdates++; }
        public void NotifyTip(string message, bool info) { Notifications++; }
    }
}
namespace Netch.Enums { public enum EConfigType { Http, OpenVPN, OpenConnect } public enum ECoreType { Singbox } }
namespace Netch.Models
{
    public sealed class MessageException : Exception { public MessageException(string message) : base(message) { } }
    public sealed class Server { public EConfigType ConfigType { get; set; } public string Address { get; set; } = "isolated.invalid"; }
}
namespace Netch.Interfaces
{
    public interface IServerController { Task<Netch.Servers.SocksServer> StartAsync(Server server); Task StopAsync(); }
}
namespace Netch.Controllers
{
    public static class MainController { public static IServerController ServerController { get; set; } public static long ConnectionGeneration { get; set; } }
    public abstract class Guard
    {
        public static int Starts, Stops;
        protected Guard(string executable) { }
        public Process Instance { get; } = new();
        protected virtual IEnumerable<string> StartedKeywords => Array.Empty<string>();
        protected virtual IEnumerable<string> FailedKeywords => Array.Empty<string>();
        protected virtual string FilterLogLine(string line) => line;
        public abstract string Name { get; }
        protected Task StartGuardAsync(string argument) { Starts++; throw new Exception("SYNTHETIC-SENSITIVE process start must not run."); }
        protected Task StopGuardAsync() { Stops++; return Task.CompletedTask; }
        public virtual Task StopAsync() => StopGuardAsync();
    }
}
namespace Netch.Servers
{
    public sealed class SocksServer { public SocksServer(string host, ushort port, string remote) { } }
    public static class SingboxConfigUtils
    {
        public static int Calls;
        public static Func<Server, Task<object>> Generate;
        public static Task<object> GenerateClientConfigAsync(Server server) { Calls++; return Generate(server); }
    }
    public sealed class DummyController : IServerController
    {
        public Task<SocksServer> StartAsync(Server server) => throw new NotSupportedException();
        public Task StopAsync() => Task.CompletedTask;
    }
}
namespace Netch.Utils
{
    public static class CoreRuntime
    {
        public static Func<ECoreType, JsonObject, CancellationToken, Task> Validate;
        public static Task ValidateConfigurationAsync(ECoreType core, JsonObject root, CancellationToken cancellationToken = default) => Validate(core, root, cancellationToken);
    }
    public static class ControllerExtensions { public static ushort Socks5LocalPort(this IServerController controller) => 12345; }
}
