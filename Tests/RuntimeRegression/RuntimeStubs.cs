// Only boundary/dependency models live here. TUNController, MainController,
// RouteUtils and CoreConnectionTargets are source-linked, never copied.
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Netch.Controllers;
using Netch.Enums;
using Netch.Interfaces;
using Netch.Models;
using Netch.Models.Modes;
using Netch.Servers;

internal sealed class NativeInitInterceptedException : Exception;
internal sealed record RouteCall(AddressFamily Family, string Network, byte Prefix, string Gateway, ulong Index, int Metric);
internal sealed record MetricCall(int Index, int? Metric, AddressFamily Family);

internal static class RuntimeTrace
{
    public static readonly List<string> Events = new();
    public static void Reset()
    {
        Events.Clear();
        Global.Settings = new();
        Netch.Utils.DnsUtils.Reset();
        Netch.Utils.CoreCapabilities.Reset();
        Netch.Utils.CoreRuntime.Reset();
        Netch.Utils.NetworkInterfaceUtils.Reset();
        Netch.Utils.PortHelper.Failure = null;
        Netch.Utils.PortHelper.CheckedPorts.Clear();
        Netch.Utils.PortHelper.ReclaimQueries.Clear();
        Netch.Utils.ProcessTuning.Boosts = Netch.Utils.ProcessTuning.Restores = 0;
        Netch.Utils.Utils.OpenCalls = 0;
        Netch.Utils.Socks5ServerTestUtils.Http = _ => Task.FromResult<int?>(123);
        Netch.Interops.RouteHelper.Reset();
        Netch.Interops.TUN2Socks.Reset();
        DNSController.Reset();
        NetRoute.IPv6Failure = null;
        NetRoute.IPv4Calls = NetRoute.IPv6Calls = 0;
        Netch.Services.ModeService.Controller = new ScriptedModeController();
        Netch.Services.StatusPortInfoText.Resets = 0;
    }
}

internal static class Log
{
    public static void Information(params object?[] arguments) { }
    public static void Warning(params object?[] arguments) { }
    public static void Debug(params object?[] arguments) { }
    public static void Error(params object?[] arguments) { }
    public static void Verbose(params object?[] arguments) { }
}

internal static class Constants
{
    public const string DefaultPrimaryDNS = "192.0.2.53";
    public const string WintunDllFile = "never-loaded-synthetic-wintun.dll";
    public const string LogFile = "never-opened-synthetic.log";
}

internal static class Global
{
    public static TestSettings Settings = new();
    public static string NetchDir => Path.Combine(Path.GetTempPath(), "netch-runtime-no-native-files");
    public static TestMainForm MainForm { get; } = new();
}

internal sealed class TestSettings
{
    public TUNConfig TUNTAP { get; } = new() { EnableIPv6 = false };
    public TestAioDNSConfig AioDNS { get; } = new();
    public string STUN_Server => "stun.example.invalid";
    public ushort Socks5LocalPort => 1080;
    public string LocalAddress => "127.0.0.1";
}
internal sealed class TestAioDNSConfig
{
    public string ChinaDNS { get; set; } = "udp://192.0.2.53:53";
    public string OtherDNS { get; set; } = "udp://198.51.100.53:53";
    public ushort ListenPort => 53;
}
internal sealed class TestMainForm { public void StatusText(string text) { } }
internal static class i18N
{
    public const string LangCode = "en";
    public static string Translate(string text) => text;
    public static string TranslateFormat(string text, params object?[] args) => string.Format(text, args);
}

internal sealed class ScriptedServerController : IServerController
{
    public string Name => "synthetic-server";
    public ushort? Socks5LocalPort { get; set; } = 1080;
    public string? LocalAddress { get; set; }
    public int Starts;
    public int Stops;
    public Server? Received;
    public Func<Server, Task<SocksServer>> Start { get; set; } = _ => Task.FromResult(new SocksServer());
    public Func<Task> Stop { get; set; } = () => Task.CompletedTask;
    public Task<SocksServer> StartAsync(Server server)
    {
        Starts++;
        Received = server;
        RuntimeTrace.Events.Add("server:start");
        return Start(server);
    }
    // Deliberately non-async: verifies production also handles synchronous throws.
    public Task StopAsync() { Stops++; RuntimeTrace.Events.Add("server:stop"); return Stop(); }
}
internal sealed class ScriptedModeController : IModeController
{
    public string Name => "synthetic-mode";
    public ModeFeature Features => ModeFeature.SupportIPv6 | ModeFeature.SupportSocks5Auth;
    public int Starts;
    public int Stops;
    public SocksServer? Received;
    public Func<SocksServer, Mode, Task> Start { get; set; } = (_, _) => Task.CompletedTask;
    public Func<Task> Stop { get; set; } = () => Task.CompletedTask;
    public Task StartAsync(SocksServer server, Mode mode)
    {
        Starts++;
        Received = server;
        RuntimeTrace.Events.Add("mode:start");
        return Start(server, mode);
    }
    public Task StopAsync() { Stops++; RuntimeTrace.Events.Add("mode:stop"); return Stop(); }
}

namespace Microsoft.VisualStudio.Threading
{
    public sealed class AsyncSemaphore(int count)
    {
        private readonly SemaphoreSlim _semaphore = new(count);
        public async Task<IDisposable> EnterAsync()
        {
            await _semaphore.WaitAsync();
            return new Releaser(_semaphore);
        }
        private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
        {
            public void Dispose() => semaphore.Release();
        }
    }
    public static class TaskExtensions
    {
        public static void Forget(this Task task)
        {
            _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
    }
}

namespace Netch.Models
{
    public class MessageException(string message) : Exception(message);
    public sealed class NatTypeTestResult;
    public class CoreProfileOptions
    {
        public JsonObject? FinalMask { get; set; }
    }
    public class Server : ICloneable
    {
        private ECoreType _coreType = ECoreType.Singbox;
        public EConfigType ConfigType { get; set; } = EConfigType.SOCKS;
        public ECoreType CoreType { get => _coreType; set => _coreType = value; }
        public ECoreType Core { get => _coreType; set => _coreType = value; }
        public string Address { get; set; } = "proxy.example.invalid";
        public int Port { get; set; } = 443;
        public ProtoExtraConfig? ProtoExtra { get; set; }
        public JsonObject? Endpoint { get; set; }
        public string? EffectiveDns { get; set; }
        public JsonObject Overrides { get; set; } = new();
        public CoreProfileOptions Options { get; set; } = new();
        public object Clone() => MemberwiseClone();
        public string MaskedData() => "synthetic";
    }
    public sealed class ProtoExtraConfig { public string? Hy2RealmUrl { get; set; } public string? Ports { get; set; } }
    public struct NetRoute
    {
        public static Exception? IPv6Failure;
        public static int IPv6Calls;
        public static int IPv4Calls;
        public int InterfaceIndex;
        public string Gateway;
        public string Network;
        public byte Cidr;
        public int Metric;
        public static NetRoute GetBestRouteTemplate(AddressFamily family = AddressFamily.InterNetwork)
        {
            if (family == AddressFamily.InterNetworkV6)
            {
                IPv6Calls++;
                if (IPv6Failure != null) throw IPv6Failure;
                return TemplateBuilder("2001:db8::1", 6);
            }
            IPv4Calls++;
            return TemplateBuilder("192.0.2.1", 4);
        }
        public static NetRoute TemplateBuilder(string gateway, int index, int metric = 0)
            => new() { Gateway = gateway, InterfaceIndex = index, Metric = metric };
        public NetRoute FillTemplate(string network, byte cidr, int? metric = null)
        {
            var route = this;
            route.Network = network;
            route.Cidr = cidr;
            route.Metric = metric ?? 1;
            return route;
        }
    }
}
namespace Netch.Servers
{
    public class SocksServer : Server
    {
        public SocksServer() { Address = "127.0.0.1"; Port = 1080; }
        public string? RemoteHostname { get; set; } = "proxy.example.invalid";
        public IReadOnlyList<string>? RemoteHosts { get; set; }
        public string? RemoteDns { get; set; }
        public string? Username { get; set; }
        public string? Password { get; set; }
        public bool Auth() => !string.IsNullOrEmpty(Username);
        public Task<string> AutoResolveHostnameAsync() => Task.FromResult(Address);
    }
    public sealed class MihomoServer : Server
    {
        public JsonObject Proxy { get; set; } = new();
        public MihomoServer() { ConfigType = EConfigType.Mihomo; Core = ECoreType.Mihomo; }
    }
    public static class MihomoConfigUtils
    {
        public static JsonObject BuildProxy(Server server) => ((MihomoServer)server).Proxy.DeepClone().AsObject();
    }
    public static class MihomoProxySupport
    {
        public static string? GetString(JsonObject proxy, string key) =>
            proxy[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        public static int? GetPort(JsonObject proxy)
        {
            if (proxy["port"] is not JsonValue value) return null;
            if (value.TryGetValue<int>(out var port)) return port;
            return value.TryGetValue<string>(out var text) && int.TryParse(text, out port) ? port : null;
        }
    }
}
namespace Netch.Controllers
{
    public class DNSController
    {
        public static int Starts;
        public static int Stops;
        public static Func<Task> Start = () => Task.CompletedTask;
        public static Func<Task> Stop = () => Task.CompletedTask;
        public static void Reset()
        {
            Starts = Stops = 0;
            Start = Stop = () => Task.CompletedTask;
        }
        public Task StartAsync() { Starts++; RuntimeTrace.Events.Add("dns:start"); return Start(); }
        public Task StopAsync() { Stops++; RuntimeTrace.Events.Add("dns:stop"); return Stop(); }
    }
    public class SingboxController : IServerController
    {
        public string Name => "synthetic-singbox";
        public ushort? Socks5LocalPort { get; set; }
        public string? LocalAddress { get; set; }
        public int Cancellations;
        public void CancelAuthentication() => Cancellations++;
        public Task<SocksServer> StartAsync(Server server) => Task.FromResult(new SocksServer());
        public Task StopAsync() => Task.CompletedTask;
    }
    public class MihomoController : IServerController
    {
        public string Name => "synthetic-mihomo";
        public bool UseTunRouting { get; set; }
        public ushort? Socks5LocalPort { get; set; }
        public string? LocalAddress { get; set; }
        public int Cancellations;
        public int Stops;
        public void CancelStartup() => Cancellations++;
        public Task<SocksServer> StartAsync(Server server) => Task.FromResult(new SocksServer());
        public Task StopAsync() { Stops++; return Task.CompletedTask; }
    }
}
namespace Netch.Interops
{
    public static class TUN2Socks
    {
        public static int Inits;
        public static int Frees;
        public static bool ReturnInitFailure;
        public static Func<Task<bool>> Free = () => Task.FromResult(true);
        public static void Reset()
        {
            Inits = Frees = 0;
            ReturnInitFailure = false;
            Free = () => Task.FromResult(true);
        }
        public static Task<bool> InitAsync(string name, string host, int port, string? username, string? password)
        {
            Inits++;
            RuntimeTrace.Events.Add("native:init-intercepted");
            // Never return true: production's real adapter discovery cannot run.
            return ReturnInitFailure ? Task.FromResult(false) : Task.FromException<bool>(new NativeInitInterceptedException());
        }
        public static Task<bool> FreeAsync() { Frees++; RuntimeTrace.Events.Add("native:free"); return Free(); }
    }
    public static class RouteHelper
    {
        internal static readonly List<RouteCall> Creates = new();
        internal static readonly List<RouteCall> Deletes = new();
        internal static Func<RouteCall, uint> Create = _ => 0;
        internal static Func<RouteCall, bool> Delete = _ => true;
        public static void Reset()
        {
            Creates.Clear(); Deletes.Clear(); Create = _ => 0; Delete = _ => true;
        }
        public static bool CreateUnicastIP(AddressFamily family, string address, byte prefix, ulong index)
            => throw new InvalidOperationException("Unicast setup must never be reached by simulated StartAsync.");
        public static uint CreateRouteStatus(AddressFamily family, string network, byte prefix, string gateway, ulong index, int metric)
        {
            var route = new RouteCall(family, network, prefix, gateway, index, metric);
            Creates.Add(route);
            RuntimeTrace.Events.Add("route:create:" + network);
            return Create(route);
        }
        public static bool DeleteRoute(AddressFamily family, string network, byte prefix, string gateway, ulong index, int metric)
        {
            var route = new RouteCall(family, network, prefix, gateway, index, metric);
            Deletes.Add(route);
            RuntimeTrace.Events.Add("route:delete:" + network);
            return Delete(route);
        }
    }
}
namespace Netch.Services
{
    public static class ModeService
    {
        public static IModeController Controller = new ScriptedModeController();
        public static IModeController GetModeControllerByType(ModeType type, out int? port, out string name)
        {
            port = null; name = "synthetic-mode"; return Controller;
        }
    }
    public static class StatusPortInfoText
    {
        public static ushort Socks5Port;
        public static int Resets;
        public static void UpdateShareLan(bool loopbackOnly = false) { }
        public static void Reset() { Resets++; Socks5Port = 0; }
    }
}
namespace Netch.Utils
{
    public static class CoreCapabilities
    {
        public static IServerController Controller = new ScriptedServerController();
        public static Exception? ValidationFailure;
        public static Server? Validated;
        public static ECoreType? ValidatedCore;
        public static ECoreType? CreatedControllerCore;
        public static ECoreType? EffectiveOptionsCore;
        public static ECoreType DefaultCore = ECoreType.Singbox;
        public static readonly List<ECoreType> ResolvedCores = new();
        public static void Reset()
        {
            Controller = new ScriptedServerController();
            ValidationFailure = null;
            Validated = null;
            ValidatedCore = CreatedControllerCore = EffectiveOptionsCore = null;
            DefaultCore = ECoreType.Singbox;
            ResolvedCores.Clear();
        }
        public static ECoreType Resolve(Server server)
        {
            var core = server.Core == ECoreType.Auto ? DefaultCore : server.Core;
            ResolvedCores.Add(core);
            return core;
        }
        public static void Validate(Server server, ECoreType core)
        {
            Validated = server;
            ValidatedCore = core;
            if (ValidationFailure != null) throw ValidationFailure;
        }
        public static IServerController CreateController(Server server)
        {
            CreatedControllerCore = Resolve(server);
            return Controller;
        }
        public static CoreProfileOptions EffectiveOptions(Server server, ECoreType core)
        {
            EffectiveOptionsCore = core;
            return server.Options;
        }
        public static bool IsEndpoint(Server server) => server.Endpoint != null;
    }
    public static class CoreRuntime
    {
        public static Exception? Failure;
        public static Func<ECoreType, Server, Task>? VerifyHook;
        public static void Reset() { Failure = null; VerifyHook = null; }
        public static Task VerifyAsync(ECoreType core, Server server)
        {
            RuntimeTrace.Events.Add("core:verify");
            if (Failure != null) return Task.FromException(Failure);
            return VerifyHook?.Invoke(core, server) ?? Task.CompletedTask;
        }
    }
    public static class SingboxConfigUtils
    {
        public static JsonObject BuildEndpoint(Server server, CoreProfileOptions options) => server.Endpoint!;
        public static JsonObject GetHysteria2Overrides(Server server, CoreProfileOptions options) => server.Overrides;
        public static JsonObject? GetHysteria2Realm(JsonObject overrides) => overrides["realm"] as JsonObject;
        public static int GetHysteria2Port(Server server, JsonObject overrides) => server.Port;
    }
    public static class DnsUtils
    {
        private static readonly Dictionary<(string, AddressFamily), IPAddress?> Answers = new();
        private static readonly Dictionary<(string, AddressFamily), Exception> Failures = new();
        public static readonly List<(string Host, AddressFamily Family)> Calls = new();
        // The resolver passed to each node-address lookup; null means the global behavior.
        public static readonly List<string?> Resolvers = new();
        public static void Reset() { Answers.Clear(); Failures.Clear(); Calls.Clear(); Resolvers.Clear(); }
        public static void Answer(string host, string? ipv4, string? ipv6 = null)
        {
            Answers[(host.ToLowerInvariant(), AddressFamily.InterNetwork)] = ipv4 == null ? null : IPAddress.Parse(ipv4);
            Answers[(host.ToLowerInvariant(), AddressFamily.InterNetworkV6)] = ipv6 == null ? null : IPAddress.Parse(ipv6);
        }
        public static void Fail(string host, AddressFamily family, Exception error) => Failures[(host.ToLowerInvariant(), family)] = error;
        public static Task<IPAddress?[]> LookupServerFamiliesAsync(string hostname, string? dns)
            => Task.WhenAll(LookupServerAsync(hostname, dns, AddressFamily.InterNetwork),
                LookupServerAsync(hostname, dns, AddressFamily.InterNetworkV6));

        public static Task<IPAddress?> LookupServerAsync(string hostname, string? dns, AddressFamily family = AddressFamily.Unspecified, int timeout = 3000)
        {
            Resolvers.Add(dns);
            return LookupAsync(hostname, family);
        }
        public static Task<IPAddress?> LookupAsync(string hostname, AddressFamily family = AddressFamily.Unspecified)
        {
            Calls.Add((hostname, family));
            RuntimeTrace.Events.Add("lookup:" + hostname + ":" + family);
            var key = (hostname.ToLowerInvariant(), family);
            if (Failures.TryGetValue(key, out var error)) return Task.FromException<IPAddress?>(error);
            if (family == AddressFamily.Unspecified)
            {
                Answers.TryGetValue((key.Item1, AddressFamily.InterNetwork), out var bootstrap);
                return Task.FromResult(bootstrap);
            }
            return Task.FromResult(Answers.GetValueOrDefault(key));
        }
    }
    public static class Utils
    {
        public static int OpenCalls;
        // Both hashes always match, so CheckDriverAsync can never copy a file.
        public static Task<string> Sha256CheckSumAsync(string path) => Task.FromResult("same-synthetic-checksum");
        public static int SubnetToCidr(string mask) => 24;
        public static string GetHostFromUri(string endpoint)
            => Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host)
                ? uri.Host.Trim('[', ']') : endpoint.Trim('[', ']');
        public static void Open(string path) => OpenCalls++;
    }
    public static class NetworkInterfaceUtils
    {
        internal static readonly List<MetricCall> Metrics = new();
        internal static readonly List<string> Dns = new();
        internal static Action<MetricCall> Metric = _ => { };
        internal static Action<string> SetDnsAction = _ => { };
        public static void Reset() { Metrics.Clear(); Dns.Clear(); Metric = _ => { }; SetDnsAction = _ => { }; }
        public static NetworkInterface Get(int index, AddressFamily family = AddressFamily.InterNetwork) => new SyntheticInterface();
        public static void SetInterfaceMetric(int index, int? metric = null, AddressFamily family = AddressFamily.InterNetwork)
        {
            var call = new MetricCall(index, metric, family);
            Metrics.Add(call);
            RuntimeTrace.Events.Add($"metric:{family}:{metric?.ToString() ?? "automatic"}");
            Metric(call);
        }
        private sealed class SyntheticInterface : NetworkInterface
        {
            public override string Name => "Synthetic Netch";
            public override string Id => "synthetic";
            public override string Description => "No OS adapter";
            public override OperationalStatus OperationalStatus => OperationalStatus.Up;
            public override NetworkInterfaceType NetworkInterfaceType => NetworkInterfaceType.Tunnel;
            public override long Speed => 0;
            public override bool IsReceiveOnly => false;
            public override bool SupportsMulticast => false;
            public override IPInterfaceProperties GetIPProperties() => throw new InvalidOperationException("No OS interface properties allowed.");
            public override IPv4InterfaceStatistics GetIPv4Statistics() => throw new InvalidOperationException("No OS interface statistics allowed.");
            public override PhysicalAddress GetPhysicalAddress() => PhysicalAddress.None;
            public override bool Supports(NetworkInterfaceComponent component) => false;
        }
    }
    public static class TestExtensions
    {
        public static bool IsNullOrEmpty(this string? text) => string.IsNullOrEmpty(text);
        public static int GetIndex(this NetworkInterface network, AddressFamily family = AddressFamily.Unspecified)
            => throw new InvalidOperationException("Real adapter discovery is forbidden.");
        public static void SetDns(this NetworkInterface network, string dns)
        {
            NetworkInterfaceUtils.Dns.Add(dns);
            RuntimeTrace.Events.Add("adapter:dns:" + dns);
            NetworkInterfaceUtils.SetDnsAction(dns);
        }
    }
    public static class NativeMethods { public static void RefreshDNSCache() { } }
    public static class Firewall { public static void AddNetchFwRules() { } }
    public static class ProcessTuning
    {
        public static int Boosts;
        public static int Restores;
        public static void Boost(Process process, string name) => Boosts++;
        public static void Restore(Process process) => Restores++;
    }
    public enum PortType { TCP, Both }
    public class PortInUseException : Exception;
    public class PortReservedException : Exception;
    public static class PortHelper
    {
        public static Exception? Failure;
        public static readonly List<ushort> CheckedPorts = new();
        // Empty by construction: production cannot enumerate, kill, or wait on a live process.
        public static readonly List<ushort> ReclaimQueries = new();
        public static IEnumerable<Process> GetProcessByUsedTcpPort(ushort port)
        {
            ReclaimQueries.Add(port);
            return Array.Empty<Process>();
        }
        public static void CheckPort(ushort port, PortType type)
        {
            CheckedPorts.Add(port);
            if (Failure != null) throw Failure;
        }
    }
    public static class Socks5ServerTestUtils
    {
        public static Func<CancellationToken, Task<int?>> Http = _ => Task.FromResult<int?>(123);
        public static Task<int?> HttpConnectAsync(SocksServer server, CancellationToken token) => Http(token);
        public static Task<NatTypeTestResult> DiscoveryNatTypeAsync(SocksServer server, CancellationToken token)
            => Task.FromResult(new NatTypeTestResult());
    }
}
