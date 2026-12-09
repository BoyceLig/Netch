using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json.Nodes;
using Netch.Controllers;
using Netch.Enums;
using Netch.Interfaces;
using Netch.Interops;
using Netch.Models;
using Netch.Models.Modes.TunMode;
using Netch.Servers;
using Netch.Services;
using Netch.Utils;

internal static class Program
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int _passed;
    private static int _failed;
    private static int _assertions;

    private static async Task<int> Main()
    {
        await LegacyFallbackChecks();
        await MultipleRemoteChecks();
        await MihomoTargetChecks();
        await RouteOwnershipChecks();
        await SetupAndCleanupChecks();
        await MainLifecycleChecks();
        Console.WriteLine($"RuntimeRegression: {_passed} passed, {_failed} failed, {_assertions} assertions.");
        Console.WriteLine("SIMULATED current production sources; all DNS, native, route, firewall, port and priority boundaries stubbed.");
        Console.WriteLine("Private setup is seeded after adapter initialization. No real Windows adapter/routes/native-core behavior is proven.");
        return _failed == 0 ? 0 : 1;
    }

    private static async Task Test(string name, Func<Task> check)
    {
        RuntimeTrace.Reset();
        ResetMain();
        try
        {
            await check();
            _passed++;
            Console.WriteLine($"PASS {_passed}: {name}");
        }
        catch (Exception error)
        {
            _failed++;
            Console.Error.WriteLine($"FAIL: {name}: {error}");
        }
    }
    private static void Require(bool condition, string message)
    {
        _assertions++;
        if (!condition) throw new InvalidOperationException(message);
    }
    private static async Task<Exception?> Failure(Func<Task> action)
    {
        try { await action(); return null; }
        catch (Exception error) { return error; }
    }
    private static T State<T>(TUNController controller, string field)
        => (T)typeof(TUNController).GetField(field, PrivateInstance)!.GetValue(controller)!;
    private static void Set(TUNController controller, string field, object? value)
        => typeof(TUNController).GetField(field, PrivateInstance)!.SetValue(controller, value);
    private static object? Invoke(TUNController controller, string method, params object?[] args)
    {
        try { return typeof(TUNController).GetMethod(method, PrivateInstance)!.Invoke(controller, args); }
        catch (TargetInvocationException error) when (error.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }
    private static Task Setup(TUNController controller) => (Task)Invoke(controller, "SetupRouteTableAsync")!;
    private static void Track(TUNController controller, string address, byte prefix = 32, bool ipv6 = false)
        => Invoke(controller, "EnsureTrackedRoute", NetRoute.TemplateBuilder(ipv6 ? "2001:db8::1" : "192.0.2.1", ipv6 ? 6 : 4).FillTemplate(address, prefix));
    private static string[] Exclusions(TUNController controller)
        => State<List<IPAddress>>(controller, "_serverRemoteAddresses").Select(ip => ip.ToString()).ToArray();
    private static TUNController Prime(bool ipv6 = false, bool nativeInitialized = true)
    {
        var controller = new TUNController();
        Global.Settings.TUNTAP.EnableIPv6 = ipv6;
        Global.Settings.TUNTAP.UseCustomDNS = true;
        Set(controller, "_tunConfig", Global.Settings.TUNTAP);
        Set(controller, "_mode", new TunMode());
        Set(controller, "_tun", NetRoute.TemplateBuilder("10.0.236.1", 40));
        Set(controller, "_tun6", NetRoute.TemplateBuilder("fd00:236::1", 60));
        Set(controller, "_outbound", NetRoute.TemplateBuilder("192.0.2.1", 4));
        Set(controller, "_outbound6", NetRoute.TemplateBuilder("2001:db8::1", 6));
        Set(controller, "_ipv6Configured", ipv6);
        Set(controller, "_tun2SocksInitialized", nativeInitialized);
        return controller;
    }
    private static void ResetMain()
    {
        foreach (var name in new[] { "ServerController", "ModeController", "Socks5Server", "Server", "Mode" })
            typeof(MainController).GetProperty(name)!.SetValue(null, null);
    }
    private static void RequireMainReleased()
    {
        Require(MainController.ServerController == null && MainController.ModeController == null && MainController.Socks5Server == null,
            "Main retained active controller/SOCKS identity after cleanup");
    }

    private static async Task LegacyFallbackChecks()
    {
        await PreInit("optional AAAA falls back with TUN IPv6 disabled");
        await PreInit("optional AAAA falls back with TUN IPv6 enabled", configure: (tun, _) => tun.EnableIPv6 = true);
        await PreInit("IPv6-only proxy requires IPv6 uplink", ipv4: false, expectedInit: false);
        await PreInit("global IPv6 bypass remains mandatory", configure: (tun, _) => tun.BypassIPs.Add("2001:db8:1::/64"), expectedInit: false);
        await PreInit("mode IPv6 bypass remains mandatory", configure: (_, mode) => mode.Bypass.Add("2001:db8:2::/64"), expectedInit: false);
        await PreInit("direct IPv6 AioDNS remains mandatory", chinaDns: "udp://[2001:db8::53]:53", expectedInit: false);
        await PreInit("direct custom IPv6 DNS remains mandatory", configure: (tun, _) =>
        {
            tun.UseCustomDNS = true; tun.ProxyDNS = false; tun.DNS = "2001:db8::54";
        }, expectedInit: false);
        await PreInit("unused IPv6 AioDNS does not block custom IPv4 DNS", chinaDns: "udp://[2001:db8::53]:53", configure: (tun, _) =>
        {
            tun.UseCustomDNS = true; tun.DNS = "192.0.2.53";
        });
        await PreInit("proxied IPv6 DNS can use IPv4 uplink", configure: (tun, _) =>
        {
            tun.EnableIPv6 = true; tun.UseCustomDNS = true; tun.ProxyDNS = true; tun.DNS = "2001:db8::54";
        });
        await PreInit("IPv4-only proxy skips optional IPv6 route lookup", ipv6: false, expectedIPv6Calls: 0);
        await PreInit("IPv4-only proxy cannot hide mandatory IPv6 bypass", ipv6: false,
            configure: (tun, _) => tun.BypassIPs.Add("2001:db8:1::/64"), expectedInit: false);
        await PreInit("native IPv6 keeps both proxy exclusions", routeAvailable: true, expectedIPv6Exclusion: true);
        await PreInit("IPv6-only proxy works with required uplink", ipv4: false, routeAvailable: true, expectedIPv6Exclusion: true);
        await PreInit("unexpected interop exception is not suppressed", expectedInit: false,
            routeError: new EntryPointNotFoundException("synthetic missing native export"));
        await PreInit("handled IPv6 tunnels over IPv4 proxy", configure: (tun, mode) =>
        {
            tun.EnableIPv6 = true; mode.Handle.Add("2001:db8:3::/64");
        });
        await PreInit("loopback proxy has no bypass exclusion", loopback: true, expectedIPv6Calls: 0);
        await PreInit("unused IPv6 AioDNS cannot force IPv6 route lookup", ipv6: false, expectedIPv6Calls: 0,
            chinaDns: "udp://[2001:db8::53]:53", configure: (tun, _) =>
            {
                tun.UseCustomDNS = true; tun.DNS = "192.0.2.53";
            });
    }
    private static Task PreInit(string name, bool ipv4 = true, bool ipv6 = true,
        Action<TUNConfig, TunMode>? configure = null, bool routeAvailable = false, bool expectedInit = true,
        int expectedIPv6Calls = 1, bool expectedIPv6Exclusion = false, Exception? routeError = null,
        string chinaDns = "udp://192.0.2.53:53", bool loopback = false)
        => Test(name, async () =>
        {
            Global.Settings.AioDNS.ChinaDNS = chinaDns;
            var mode = new TunMode();
            configure?.Invoke(Global.Settings.TUNTAP, mode);
            DnsUtils.Answer("proxy.example.invalid", ipv4 ? (loopback ? "127.0.0.1" : "192.0.2.10") : null,
                ipv6 ? (loopback ? "::1" : "2001:db8::10") : null);
            var failure = routeError ?? new MessageException("synthetic unavailable IPv6 uplink");
            NetRoute.IPv6Failure = routeAvailable ? null : failure;
            var controller = new TUNController();
            Set(controller, "_outbound6", NetRoute.TemplateBuilder("2001:db8:ffff::1", 999));
            var outcome = await Failure(() => controller.StartAsync(new SocksServer(), mode));
            Require(expectedInit ? outcome is NativeInitInterceptedException : ReferenceEquals(outcome, failure), $"Unexpected result: {outcome}");
            Require(NetRoute.IPv4Calls == 1 && NetRoute.IPv6Calls == expectedIPv6Calls, "Wrong outbound lookup families/counts");
            Require(TUN2Socks.Inits == (expectedInit ? 1 : 0), "Unexpected native-init attempts");
            Require(RouteHelper.Creates.Count == 0 && NetworkInterfaceUtils.Metrics.Count == 0, "Pre-init mutated synthetic routes/metrics");
            if (expectedInit)
            {
                var exclusions = State<List<IPAddress>>(controller, "_serverRemoteAddresses");
                Require(exclusions.Any(ip => ip.AddressFamily == AddressFamily.InterNetworkV6) == expectedIPv6Exclusion, "Wrong IPv6 exclusions");
                Require(exclusions.Any(ip => ip.AddressFamily == AddressFamily.InterNetwork) == (ipv4 && !loopback), "Wrong IPv4 exclusions");
                Require((typeof(TUNController).GetField("_outbound6", PrivateInstance)!.GetValue(controller) != null) ==
                    (routeAvailable && expectedIPv6Calls != 0), "Stale/missing IPv6 template");
            }
            await controller.StopAsync();
            Require(TUN2Socks.Frees == 0 && RouteHelper.Deletes.Count == 0, "Uninitialized resources were stopped/deleted");
        });

    private static async Task MultipleRemoteChecks()
    {
        await Test("multiple remotes retain all distinct A and AAAA exclusions", async () =>
        {
            DnsUtils.Answer("a.example.invalid", "192.0.2.10", "2001:db8::10");
            DnsUtils.Answer("b.example.invalid", "192.0.2.20", "2001:db8::20");
            var controller = new TUNController();
            var error = await Failure(() => controller.StartAsync(new SocksServer { RemoteHosts = ["a.example.invalid", "b.example.invalid"] }, new TunMode()));
            Require(error is NativeInitInterceptedException, $"Unexpected result: {error}");
            Require(Exclusions(controller).SequenceEqual(["192.0.2.10", "2001:db8::10", "192.0.2.20", "2001:db8::20"]), "Lost/reordered remote addresses");
            Require(DnsUtils.Calls.Count == 4, "Each remote must query A and AAAA");
        });
        await Test("node DNS reaches every TUN bypass lookup", async () =>
        {
            DnsUtils.Answer("a.example.invalid", "192.0.2.10", "2001:db8::10");
            var dns = "udp://192.0.2.53:53";
            var controller = new TUNController();
            var error = await Failure(() => controller.StartAsync(new SocksServer { RemoteHosts = ["a.example.invalid"], RemoteDns = dns }, new TunMode()));
            Require(error is NativeInitInterceptedException && Exclusions(controller).SequenceEqual(["192.0.2.10", "2001:db8::10"]),
                "Node DNS lookup did not reach the native boundary");
            Require(DnsUtils.Resolvers.SequenceEqual([dns, dns]), "TUN bypass did not resolve A and AAAA through the node DNS");
        });
        await Test("remote host and resolved-address deduplication", async () =>
        {
            DnsUtils.Answer("a.example.invalid", "192.0.2.10", "2001:db8::10");
            DnsUtils.Answer("b.example.invalid", "192.0.2.10", "2001:db8::10");
            var controller = new TUNController();
            var error = await Failure(() => controller.StartAsync(new SocksServer
            {
                RemoteHosts = ["https://A.example.invalid:443/path", "a.example.invalid", "b.example.invalid", " "]
            }, new TunMode()));
            Require(error is NativeInitInterceptedException, "Normalized remotes did not reach native boundary");
            Require(DnsUtils.Calls.Count == 4 && Exclusions(controller).Length == 2, "Duplicate hosts or IPs survived");
        });
        await Test("partially unresolved required remotes fail before native/routes", async () =>
        {
            DnsUtils.Answer("good.example.invalid", "192.0.2.10");
            var error = await Failure(() => new TUNController().StartAsync(new SocksServer
            {
                RemoteHosts = ["good.example.invalid", "missing.example.invalid", "also-missing.example.invalid"]
            }, new TunMode()));
            Require(error is MessageException && error.Message.Contains("missing.example.invalid") && error.Message.Contains("also-missing.example.invalid"), "Missing targets absent from failure");
            Require(!error!.Message.Contains("good.example.invalid"), "Resolved target incorrectly reported missing");
            Require(TUN2Socks.Inits == 0 && NetRoute.IPv4Calls == 0 && RouteHelper.Creates.Count == 0, "Partial lookup performed runtime setup");
        });
        await Test("all remotes need A answers before optional AAAA fallback", async () =>
        {
            DnsUtils.Answer("a.example.invalid", "192.0.2.10", "2001:db8::10");
            DnsUtils.Answer("b.example.invalid", "192.0.2.20");
            NetRoute.IPv6Failure = new MessageException("synthetic no IPv6");
            var controller = new TUNController();
            var error = await Failure(() => controller.StartAsync(new SocksServer { RemoteHosts = ["a.example.invalid", "b.example.invalid"] }, new TunMode()));
            Require(error is NativeInitInterceptedException, "Safe fallback rejected");
            Require(Exclusions(controller).SequenceEqual(["192.0.2.10", "192.0.2.20"]), "Fallback lost an A address or retained AAAA");
        });
        await Test("one IPv6-only remote makes IPv6 uplink mandatory", async () =>
        {
            DnsUtils.Answer("a.example.invalid", "192.0.2.10", "2001:db8::10");
            DnsUtils.Answer("b.example.invalid", null, "2001:db8::20");
            var failure = new MessageException("synthetic no IPv6");
            NetRoute.IPv6Failure = failure;
            var error = await Failure(() => new TUNController().StartAsync(new SocksServer { RemoteHosts = ["a.example.invalid", "b.example.invalid"] }, new TunMode()));
            Require(ReferenceEquals(error, failure) && TUN2Socks.Inits == 0, "IPv6-only remote was silently dropped");
        });
        await Test("multiple IPv6-only remotes work with IPv6 uplink", async () =>
        {
            DnsUtils.Answer("a.example.invalid", null, "2001:db8::10");
            DnsUtils.Answer("b.example.invalid", null, "2001:db8::20");
            var controller = new TUNController();
            var error = await Failure(() => controller.StartAsync(new SocksServer { RemoteHosts = ["a.example.invalid", "b.example.invalid"] }, new TunMode()));
            Require(error is NativeInitInterceptedException && Exclusions(controller).Length == 2, "IPv6-only remotes were not retained");
        });
        await Test("invalid configured remote fails before DNS or native", async () =>
        {
            var error = await Failure(() => new TUNController().StartAsync(new SocksServer { RemoteHosts = ["https://"] }, new TunMode()));
            Require(error is MessageException && DnsUtils.Calls.Count == 0 && TUN2Socks.Inits == 0, "Invalid remote reached external boundary");
        });
        await Test("empty remote list uses legacy hostname then SOCKS address", async () =>
        {
            foreach (var hostname in new string?[] { "legacy.example.invalid", null })
            {
                DnsUtils.Answer(hostname ?? "127.0.0.1", "192.0.2.30");
                var controller = new TUNController();
                var error = await Failure(() => controller.StartAsync(new SocksServer { RemoteHosts = [" "], RemoteHostname = hostname }, new TunMode()));
                Require(error is NativeInitInterceptedException && Exclusions(controller).SequenceEqual(["192.0.2.30"]), "Legacy fallback failed");
            }
        });
        await Test("unexpected resolver failure propagates before native mutation", async () =>
        {
            var failure = new InvalidOperationException("synthetic DNS implementation failure");
            DnsUtils.Fail("proxy.example.invalid", AddressFamily.InterNetworkV6, failure);
            var error = await Failure(() => new TUNController().StartAsync(new SocksServer(), new TunMode()));
            Require(ReferenceEquals(error, failure) && TUN2Socks.Inits == 0, "Unexpected DNS failure swallowed");
        });
        await Test("invalid TUN CIDR fails before any lookup", async () =>
        {
            Global.Settings.TUNTAP.BypassIPs.Add("2001:db8::/129");
            var error = await Failure(() => new TUNController().StartAsync(new SocksServer(), new TunMode()));
            Require(error is MessageException && DnsUtils.Calls.Count == 0, "Invalid route escaped configuration validation");
        });
    }

    private static async Task MihomoTargetChecks()
    {
        await Test("Mihomo raw proxy bootstrap extracts default, peer and port-range targets", () =>
        {
            var openVpn = new MihomoServer
            {
                Proxy = JsonNode.Parse("{\"type\":\"openvpn\",\"server\":\"vpn.example.invalid\"}")!.AsObject()
            };
            var openVpnTarget = CoreConnectionTargets.GetPingTarget(openVpn);
            Require(openVpnTarget is { Host: "vpn.example.invalid", Port: 1194 },
                "Mihomo OpenVPN did not use its native default port");

            var wireGuard = new MihomoServer
            {
                Proxy = JsonNode.Parse("{\"type\":\"wireguard\",\"peers\":[{\"server\":\"wg.example.invalid\",\"port\":51820}]}")!.AsObject()
            };
            var wireGuardTarget = CoreConnectionTargets.GetPingTarget(wireGuard);
            Require(wireGuardTarget is { Host: "wg.example.invalid", Port: 51820 },
                "Mihomo WireGuard peer endpoint was not extracted");

            var mieru = new MihomoServer
            {
                Proxy = JsonNode.Parse("{\"type\":\"mieru\",\"server\":\"mieru.example.invalid\",\"port-range\":\"2000-2010\"}")!.AsObject()
            };
            var mieruTarget = CoreConnectionTargets.GetPingTarget(mieru);
            Require(mieruTarget is { Host: "mieru.example.invalid", Port: 2000 },
                "Mihomo Mieru port-range did not provide a bootstrap port");

            var mesh = new MihomoServer { Proxy = JsonNode.Parse("{\"type\":\"tailscale\"}")!.AsObject() };
            Require(CoreConnectionTargets.GetTargets(mesh).Count == 0,
                "Endpoint-free Mihomo mesh node should not invent a bootstrap target");
            return Task.CompletedTask;
        });
    }

    private static async Task RouteOwnershipChecks()
    {
        await Test("5010 reused route never becomes controller-owned", async () =>
        {
            RouteHelper.Create = _ => 5010;
            var controller = Prime();
            Track(controller, "192.0.2.11");
            Require(State<List<NetRoute>>(controller, "_createdRoutes").Count == 0, "Reused route became owned");
            await controller.StopAsync();
            Require(RouteHelper.Deletes.Count == 0 && NetworkInterfaceUtils.Metrics.Count == 0, "Reused route or untouched metric was removed/reset");
        });
        await Test("created routes roll back in reverse order and exclude reused routes", async () =>
        {
            RouteHelper.Create = route => route.Network == "192.0.2.12" ? 5010u : 0u;
            var controller = Prime();
            Track(controller, "192.0.2.11"); Track(controller, "192.0.2.12"); Track(controller, "2001:db8::13", 128, true);
            Require(State<List<NetRoute>>(controller, "_createdRoutes").Count == 2, "Wrong ownership count");
            await controller.StopAsync();
            Require(RouteHelper.Deletes.SequenceEqual(new[] { RouteHelper.Creates[2], RouteHelper.Creates[0] }), "Rollback lost family/template/metric or reverse order");
            await controller.StopAsync();
            Require(RouteHelper.Deletes.Count == 2 && TUN2Socks.Frees == 1, "Repeated cleanup re-deleted/free'd released resources");
        });
        await Test("route creation error rolls back only earlier successful creations", async () =>
        {
            RouteHelper.Create = route => route.Network == "192.0.2.13" ? 5u : route.Network == "192.0.2.12" ? 5010u : 0u;
            var controller = Prime();
            Track(controller, "192.0.2.11"); Track(controller, "192.0.2.12");
            var error = await Failure(() => { Track(controller, "192.0.2.13"); return Task.CompletedTask; });
            Require(error is MessageException && error.Message.Contains("192.0.2.13/32") && error.Message.Contains("Windows error 5"), "Failure lacks exact route/status");
            await controller.StopAsync();
            Require(RouteHelper.Deletes.SequenceEqual([RouteHelper.Creates[0]]), "Failed/reused routes were deleted");
        });
        await Test("delete false/throw does not interrupt reverse rollback or replay on second stop", async () =>
        {
            var controller = Prime();
            Track(controller, "192.0.2.11"); Track(controller, "192.0.2.12"); Track(controller, "192.0.2.13");
            RouteHelper.Delete = route => route.Network switch
            {
                "192.0.2.13" => throw new InvalidOperationException("synthetic delete failed"),
                "192.0.2.12" => false,
                _ => true
            };
            await controller.StopAsync();
            Require(RouteHelper.Deletes.Select(route => route.Network).SequenceEqual(["192.0.2.13", "192.0.2.12", "192.0.2.11"]), "Deletion failure interrupted rollback");
            Require(State<List<NetRoute>>(controller, "_createdRoutes").Count == 0, "Attempted route ledger not cleared");
            await controller.StopAsync();
            Require(RouteHelper.Deletes.Count == 3, "Failed delete was unexpectedly retried after ownership ledger cleared");
        });
        await Test("invalid tracked address fails without interop", async () =>
        {
            var error = await Failure(() => { Track(Prime(), "invalid-address"); return Task.CompletedTask; });
            Require(error is MessageException && RouteHelper.Creates.Count == 0, "Invalid address reached route interop");
        });
        await Test("production CIDR parser accepts IPv4/IPv6 bounds and rejects malformed routes", () =>
        {
            foreach (var route in new[] { "0.0.0.0/0", "192.0.2.1/32", "::/0", "2001:db8::1/128" })
                Require(RouteUtils.TryParseIPNetwork(route, out _, out _), "Rejected valid CIDR " + route);
            foreach (var route in new[] { "192.0.2.1/33", "2001:db8::/129", "192.0.2.1/-1", "192.0.2.1", "not-ip/24", "::/64/1" })
                Require(!RouteUtils.TryParseIPNetwork(route, out _, out _), "Accepted malformed CIDR " + route);
            return Task.CompletedTask;
        });
    }

    private static async Task SetupAndCleanupChecks()
    {
        await Test("private setup routes every remote through correct outbound family", async () =>
        {
            var controller = Prime(ipv6: true);
            State<List<IPAddress>>(controller, "_serverRemoteAddresses").AddRange(new[] { "192.0.2.10", "2001:db8::10", "192.0.2.20", "2001:db8::20" }.Select(IPAddress.Parse));
            await Setup(controller);
            Require(RouteHelper.Creates.Select(route => (route.Network, route.Prefix, route.Index)).SequenceEqual(new[]
            {
                ("192.0.2.10", (byte)32, 4ul), ("2001:db8::10", (byte)128, 6ul),
                ("192.0.2.20", (byte)32, 4ul), ("2001:db8::20", (byte)128, 6ul)
            }), "Remote host routes used wrong family/prefix/template");
            await controller.StopAsync();
            Require(RouteHelper.Deletes.SequenceEqual(RouteHelper.Creates.AsEnumerable().Reverse()), "Remote exclusions not reversed at cleanup");
        });
        await Test("bypass and handled route templates stay separate; disabled IPv6 handle skipped", async () =>
        {
            var controller = Prime();
            Global.Settings.TUNTAP.BypassIPs.Add("192.0.2.0/24");
            var mode = State<TunMode>(controller, "_mode");
            mode.Handle.AddRange(["0.0.0.0/0", "2001:db8::/32"]);
            mode.Bypass.Add("198.51.100.0/24");
            await Setup(controller);
            Require(RouteHelper.Creates.Select(route => (route.Network, route.Index)).SequenceEqual(new[]
            {
                ("192.0.2.0", 4ul), ("0.0.0.0", 40ul), ("198.51.100.0", 4ul)
            }), "Bypass/handle routing incorrect or disabled IPv6 installed");
            await controller.StopAsync();
        });
        await Test("proxied IPv6 DNS uses tunnel host route and both metric flags", async () =>
        {
            var controller = Prime(ipv6: true);
            Global.Settings.TUNTAP.ProxyDNS = true;
            Global.Settings.TUNTAP.DNS = "2001:db8::53";
            await Setup(controller);
            Require(RouteHelper.Creates.Single() is { Prefix: 128, Index: 60 }, "IPv6 DNS host route not tunneled");
            Require(NetworkInterfaceUtils.Dns.SequenceEqual(["2001:db8::53"]) && DNSController.Starts == 0, "Custom DNS unexpectedly started AioDNS");
            Require(State<bool>(controller, "_ipv4MetricChanged") && State<bool>(controller, "_ipv6MetricChanged"), "Metric ownership flags missing");
            await controller.StopAsync();
            Require(NetworkInterfaceUtils.Metrics.SequenceEqual(new[]
            {
                new MetricCall(40, 0, AddressFamily.InterNetwork), new MetricCall(60, 0, AddressFamily.InterNetworkV6),
                new MetricCall(40, null, AddressFamily.InterNetwork), new MetricCall(60, null, AddressFamily.InterNetworkV6)
            }), "Metrics not restored for correct interfaces/families");
        });
        await Test("AioDNS gets direct/tunnel exclusions before local DNS and cleanup", async () =>
        {
            var controller = Prime(ipv6: true);
            Global.Settings.TUNTAP.UseCustomDNS = false;
            Global.Settings.AioDNS.ChinaDNS = "udp://[2001:db8::53]:53";
            await Setup(controller);
            Require(RouteHelper.Creates.Select(route => (route.Network, route.Index)).SequenceEqual(new[]
            {
                ("2001:db8::53", 6ul), ("198.51.100.53", 40ul)
            }), "AioDNS routing templates incorrect");
            Require(DNSController.Starts == 1 && State<bool>(controller, "_dnsInitialized") && NetworkInterfaceUtils.Dns.SequenceEqual(["127.0.0.1"]), "AioDNS startup state incorrect");
            await controller.StopAsync();
            Require(DNSController.Stops == 1 && !State<bool>(controller, "_dnsInitialized"), "AioDNS not stopped");
            Require(RuntimeTrace.Events.IndexOf("dns:stop") < RuntimeTrace.Events.IndexOf("native:free"), "Native free ran before DNS stop");
        });
        await Test("route setup partial failure rolls back earlier routes without metrics or DNS", async () =>
        {
            var controller = Prime();
            State<TunMode>(controller, "_mode").Handle.AddRange(["0.0.0.0/1", "128.0.0.0/1"]);
            RouteHelper.Create = route => route.Network == "128.0.0.0" ? 87u : 0u;
            var error = await Failure(() => Setup(controller));
            Require(error is MessageException, "Route failure did not stop setup");
            await controller.StopAsync();
            Require(RouteHelper.Deletes.SequenceEqual([RouteHelper.Creates[0]]), "Partial setup rollback deleted wrong routes");
            Require(NetworkInterfaceUtils.Metrics.Count == 0 && NetworkInterfaceUtils.Dns.Count == 0 && DNSController.Stops == 0, "Unreached resources cleaned up");
        });
        await Test("DNS adapter setter failure leaves route rollback available", async () =>
        {
            var controller = Prime();
            State<TunMode>(controller, "_mode").Handle.Add("0.0.0.0/0");
            NetworkInterfaceUtils.SetDnsAction = _ => throw new InvalidOperationException("synthetic adapter DNS failure");
            Require(await Failure(() => Setup(controller)) is InvalidOperationException, "DNS setter failure swallowed");
            await controller.StopAsync();
            Require(RouteHelper.Deletes.Count == 1 && TUN2Socks.Frees == 1 && NetworkInterfaceUtils.Metrics.Count == 0, "DNS setter failure blocked route/native cleanup");
        });
        await Test("AioDNS start failure is flagged for stop and rolls back all routes", async () =>
        {
            var controller = Prime();
            Global.Settings.TUNTAP.UseCustomDNS = false;
            DNSController.Start = () => Task.FromException(new MessageException("synthetic DNS start failure"));
            Require(await Failure(() => Setup(controller)) is MessageException, "DNS start failure swallowed");
            Require(State<bool>(controller, "_dnsInitialized"), "Partial DNS startup not marked for cleanup");
            Require(NetworkInterfaceUtils.Dns.Count == 0, "The adapter DNS was changed before AioDNS started");
            await controller.StopAsync();
            Require(DNSController.Stops == 1 && RouteHelper.Deletes.Count == 2 && NetworkInterfaceUtils.Metrics.Count == 0, "Partial DNS startup not rolled back");
        });
        await Test("IPv4 metric setter failure still restores its attempted change", async () =>
        {
            var controller = Prime(ipv6: true);
            NetworkInterfaceUtils.Metric = call => { if (call.Metric == 0) throw new InvalidOperationException("synthetic metric failure"); };
            Require(await Failure(() => Setup(controller)) is InvalidOperationException, "Metric failure swallowed");
            Require(State<bool>(controller, "_ipv4MetricChanged") && !State<bool>(controller, "_ipv6MetricChanged"), "Metric attempt flags incorrect");
            await controller.StopAsync();
            Require(NetworkInterfaceUtils.Metrics.SequenceEqual(new[]
            {
                new MetricCall(40, 0, AddressFamily.InterNetwork), new MetricCall(40, null, AddressFamily.InterNetwork)
            }), "Untouched IPv6 metric restored or attempted IPv4 not restored");
        });
        await Test("IPv6 metric setter failure restores both attempted changes", async () =>
        {
            var controller = Prime(ipv6: true);
            NetworkInterfaceUtils.Metric = call => { if (call.Metric == 0 && call.Family == AddressFamily.InterNetworkV6) throw new InvalidOperationException("synthetic IPv6 metric failure"); };
            Require(await Failure(() => Setup(controller)) is InvalidOperationException, "IPv6 metric failure swallowed");
            await controller.StopAsync();
            Require(NetworkInterfaceUtils.Metrics.Count == 4 && NetworkInterfaceUtils.Metrics.Skip(2).All(call => call.Metric == null), "Both attempted metrics not restored");
        });
        await Test("metric restore failures do not block other family and consume flags", async () =>
        {
            var controller = Prime(ipv6: true);
            await Setup(controller);
            NetworkInterfaceUtils.Metric = call => { if (call.Metric == null) throw new InvalidOperationException("synthetic restore failure"); };
            await controller.StopAsync();
            Require(NetworkInterfaceUtils.Metrics.Count == 4 && !State<bool>(controller, "_ipv4MetricChanged") && !State<bool>(controller, "_ipv6MetricChanged"), "Restore failures blocked flags/families");
            await controller.StopAsync();
            Require(NetworkInterfaceUtils.Metrics.Count == 4, "Consumed metric flags replayed");
        });
        await Test("DNS stop failure still frees native/routes/metrics; later stop retries DNS only", async () =>
        {
            var controller = Prime();
            Global.Settings.TUNTAP.UseCustomDNS = false;
            await Setup(controller);
            var failure = new MessageException("synthetic DNS stop failure");
            DNSController.Stop = () => Task.FromException(failure);
            var error = await Failure(controller.StopAsync);
            Require(ReferenceEquals(error, failure) && TUN2Socks.Frees == 1 && RouteHelper.Deletes.Count == 2, "DNS stop failure blocked native/route cleanup");
            Require(NetworkInterfaceUtils.Metrics.Count == 2 && State<bool>(controller, "_dnsInitialized"), "DNS failure state or metric cleanup wrong");
            DNSController.Stop = () => Task.CompletedTask;
            await controller.StopAsync();
            Require(DNSController.Stops == 2 && TUN2Socks.Frees == 1 && RouteHelper.Deletes.Count == 2 && !State<bool>(controller, "_dnsInitialized"), "Retry re-freed native/routes or failed DNS retry");
        });
        foreach (var throwing in new[] { false, true })
        {
            await Test($"native free {(throwing ? "throw" : "false")} still clears routes/metrics and retries native only", async () =>
            {
                var controller = Prime(ipv6: true);
                State<TunMode>(controller, "_mode").Handle.Add("0.0.0.0/0");
                await Setup(controller);
                TUN2Socks.Free = throwing ? () => Task.FromException<bool>(new InvalidOperationException("synthetic native stop failure")) : () => Task.FromResult(false);
                Require(await Failure(controller.StopAsync) != null, "Native free failure swallowed");
                Require(RouteHelper.Deletes.Count == 1 && NetworkInterfaceUtils.Metrics.Count == 4 && State<bool>(controller, "_tun2SocksInitialized"), "Native failure blocked rollback or lost retry flag");
                TUN2Socks.Free = () => Task.FromResult(true);
                await controller.StopAsync();
                await controller.StopAsync();
                Require(TUN2Socks.Frees == 2 && RouteHelper.Deletes.Count == 1 && NetworkInterfaceUtils.Metrics.Count == 4, "Repeated cleanup replayed released resources");
                Require(!State<bool>(controller, "_tun2SocksInitialized") && !State<bool>(controller, "_ipv6Configured"), "Native/IPv6 flags retained after cleanup");
            });
        }
        await Test("simultaneous DNS/native stop failures still attempt both and route rollback", async () =>
        {
            var controller = Prime();
            Global.Settings.TUNTAP.UseCustomDNS = false;
            await Setup(controller);
            DNSController.Stop = () => throw new MessageException("synthetic synchronous DNS stop failure");
            TUN2Socks.Free = () => Task.FromResult(false);
            Require(await Failure(controller.StopAsync) is MessageException, "Combined stop failures not surfaced");
            Require(DNSController.Stops == 1 && TUN2Socks.Frees == 1 && RouteHelper.Deletes.Count == 2, "Combined failures skipped cleanup stage");
            DNSController.Stop = () => Task.CompletedTask;
            TUN2Socks.Free = () => Task.FromResult(true);
            await controller.StopAsync();
            Require(DNSController.Stops == 2 && TUN2Socks.Frees == 2 && RouteHelper.Deletes.Count == 2, "Combined failure retry state incorrect");
        });
        await Test("never-started cleanup performs no native/route/DNS/metric calls", async () =>
        {
            var controller = new TUNController();
            await controller.StopAsync(); await controller.StopAsync();
            Require(TUN2Socks.Frees == 0 && DNSController.Stops == 0 && RouteHelper.Deletes.Count == 0 && NetworkInterfaceUtils.Metrics.Count == 0,
                "Cleanup touched uninitialized resources");
        });
    }

    private static async Task MainLifecycleChecks()
    {
        await Test("Main pins resolved Auto core across async verification and target extraction", async () =>
        {
            var initialCore = ECoreType.Singbox;
            var changedCore = ECoreType.Xray;
            var input = new Server { Core = ECoreType.Auto };
            ECoreType? verifiedCore = null;
            Server? verifiedServer = null;
            CoreCapabilities.DefaultCore = initialCore;
            CoreRuntime.VerifyHook = async (core, server) =>
            {
                verifiedCore = core;
                verifiedServer = server;
                await Task.Yield();
                CoreCapabilities.DefaultCore = changedCore;
            };

            await MainController.StartAsync(input);

            Require(input.Core == ECoreType.Auto, "Starting an Auto node mutated the original node");
            Require(ReferenceEquals(CoreCapabilities.Validated, MainController.Server) && CoreCapabilities.ValidatedCore == initialCore,
                "Validation did not use the initially resolved core and clone");
            Require(ReferenceEquals(verifiedServer, MainController.Server) && verifiedCore == initialCore,
                "Runtime verification did not use the initially resolved core and clone");
            Require(CoreCapabilities.DefaultCore == changedCore, "Verify hook did not change the global default across its async boundary");
            Require(MainController.Server!.Core == initialCore && CoreCapabilities.CreatedControllerCore == initialCore,
                "Controller creation re-resolved the Auto node using the changed default");
            Require(CoreCapabilities.EffectiveOptionsCore == initialCore && CoreCapabilities.ResolvedCores.Count >= 3 &&
                    CoreCapabilities.ResolvedCores.All(core => core == initialCore),
                "Connection target extraction or another startup resolution observed the changed default");
            Require(MainController.Socks5Server!.RemoteHosts!.SequenceEqual(["proxy.example.invalid"]) &&
                    DnsUtils.Calls.Any(call => call.Host == "proxy.example.invalid" && call.Family == AddressFamily.Unspecified),
                "Bootstrap did not use the target extracted for the pinned core");
            await MainController.StopAsync();
        });
        await Test("Main propagates current cloned endpoint remotes to SOCKS and mode", async () =>
        {
            var input = new Server
            {
                Address = "ignored-ui.example.invalid", ConfigType = EConfigType.OpenVPN,
                Endpoint = JsonNode.Parse("""{"servers":[{"server":"https://first.example.invalid:443/path"},"second.example.invalid:1194"]}""")!.AsObject()
            };
            var server = (ScriptedServerController)CoreCapabilities.Controller;
            var mode = (ScriptedModeController)ModeService.Controller;
            await MainController.StartAsync(input, new TunMode());
            Require(!ReferenceEquals(MainController.Server, input) && ReferenceEquals(server.Received, MainController.Server), "Main did not use current cloned server");
            Require(ReferenceEquals(mode.Received, MainController.Socks5Server) && mode.Received!.RemoteHosts!.SequenceEqual(["first.example.invalid", "second.example.invalid"]), "Current targets not propagated to mode");
            Require(DnsUtils.Calls.Where(call => call.Family == AddressFamily.Unspecified).Select(call => call.Host).SequenceEqual(["first.example.invalid", "second.example.invalid", "stun.example.invalid"]), "Bootstrap used UI/stale targets");
            Require(RuntimeTrace.Events.IndexOf("lookup:first.example.invalid:Unspecified") < RuntimeTrace.Events.IndexOf("server:start"), "Bootstrap ran after core startup");
            Require(ProcessTuning.Boosts == 1, "Successful mode start did not reach priority boundary");
            await MainController.StopAsync();
            RequireMainReleased();
            Require(server.Stops == 1 && mode.Stops == 1, "Main did not stop both controllers");
        });
        await Test("Main hands the node's effective DNS to bootstrap and the mode", async () =>
        {
            var dns = "tls://192.0.2.53";
            var mode = (ScriptedModeController)ModeService.Controller;
            await MainController.StartAsync(new Server { EffectiveDns = dns }, new TunMode());
            Require(DnsUtils.Resolvers.SequenceEqual([dns]), "Bootstrap did not resolve the node address through the node DNS");
            Require(MainController.Socks5Server!.RemoteDns == dns, "The local SOCKS endpoint lost the node DNS");
            Require(ReferenceEquals(mode.Received, MainController.Socks5Server) && mode.Received!.RemoteDns == dns, "The mode did not receive the node DNS");
            await MainController.StopAsync();

            mode = (ScriptedModeController)ModeService.Controller;
            await MainController.StartAsync(new Server(), new TunMode());
            Require(DnsUtils.Resolvers.SequenceEqual([dns, null]) && MainController.Socks5Server!.RemoteDns == null,
                "A node without subscription DNS must keep the global DNS behavior");
            await MainController.StopAsync();
            RequireMainReleased();
        });
        await Test("Main tolerates unresolved optional bootstrap backup", async () =>
        {
            var input = new Server { Endpoint = JsonNode.Parse("""{"servers":["first.example.invalid","backup.example.invalid"]}""")!.AsObject() };
            DnsUtils.Answer("first.example.invalid", "192.0.2.10");
            await MainController.StartAsync(input);
            Require(MainController.Socks5Server!.RemoteHosts!.Count == 2, "Unresolved backup discarded before core can select it");
            await MainController.StopAsync();
        });
        await Test("Main core-start failure stops allocated mode and partial core", async () =>
        {
            var server = (ScriptedServerController)CoreCapabilities.Controller;
            var mode = (ScriptedModeController)ModeService.Controller;
            var failure = new MessageException("synthetic core start failure");
            server.Start = _ => Task.FromException<SocksServer>(failure);
            Require(ReferenceEquals(await Failure(() => MainController.StartAsync(new Server(), new TunMode())), failure), "Core start error identity changed");
            Require(server.Stops == 1 && mode.Stops == 1 && mode.Starts == 0, "Partial core startup not rolled back");
            RequireMainReleased();
        });
        await Test("Main mode-start failure rolls back both controllers and preserves error", async () =>
        {
            var server = (ScriptedServerController)CoreCapabilities.Controller;
            var mode = (ScriptedModeController)ModeService.Controller;
            var failure = new MessageException("synthetic mode start failure");
            mode.Start = (_, _) => Task.FromException(failure);
            Require(ReferenceEquals(await Failure(() => MainController.StartAsync(new Server(), new TunMode())), failure), "Mode start error identity changed");
            Require(server.Stops == 1 && mode.Stops == 1, "Mode failure skipped controller cleanup");
            RequireMainReleased();
        });
        await Test("Main mode failure rolls back production TUN private setup", async () =>
        {
            var tun = Prime(ipv6: true);
            State<TunMode>(tun, "_mode").Handle.Add("0.0.0.0/0");
            var mode = (ScriptedModeController)ModeService.Controller;
            var failure = new MessageException("synthetic after routes installed");
            mode.Start = async (_, _) => { await Setup(tun); throw failure; };
            mode.Stop = tun.StopAsync;
            var error = await Failure(() => MainController.StartAsync(new Server(), new TunMode()));
            Require(ReferenceEquals(error, failure), "TUN setup failure changed error");
            Require(RouteHelper.Deletes.Count == 1 && TUN2Socks.Frees == 1 && NetworkInterfaceUtils.Metrics.Count == 4, "Main rollback did not reach real TUN route/metric cleanup");
            RequireMainReleased();
        });
        await Test("Main drives actual TUN pre-init failure and clears current identity", async () =>
        {
            ModeService.Controller = new TUNController();
            TUN2Socks.ReturnInitFailure = true;
            DnsUtils.Answer("proxy.example.invalid", "192.0.2.10");
            var error = await Failure(() => MainController.StartAsync(new Server(), new TunMode()));
            Require(error is MessageException && error.Message == "tun2socks start failed.", "Actual TUN native-init rejection not surfaced");
            Require(((ScriptedServerController)CoreCapabilities.Controller).Stops == 1 && TUN2Socks.Frees == 0, "Pre-init rollback stopped wrong native/core state");
            RequireMainReleased();
        });
        await Test("async stop failure still clears both current controllers", async () =>
        {
            var server = (ScriptedServerController)CoreCapabilities.Controller;
            var mode = (ScriptedModeController)ModeService.Controller;
            await MainController.StartAsync(new Server(), new TunMode());
            server.Stop = () => Task.FromException(new MessageException("synthetic asynchronous stop failure"));
            await MainController.StopAsync();
            Require(server.Stops == 1 && mode.Stops == 1, "Faulted task skipped other stop");
            RequireMainReleased();
        });
        await Test("synchronous server stop failure still stops mode and clears identities", async () =>
        {
            var server = (ScriptedServerController)CoreCapabilities.Controller;
            var mode = (ScriptedModeController)ModeService.Controller;
            await MainController.StartAsync(new Server(), new TunMode());
            server.Stop = () => throw new MessageException("synthetic synchronous server stop failure");
            await MainController.StopAsync();
            Require(server.Stops == 1 && mode.Stops == 1, "Synchronous failure skipped mode stop");
            RequireMainReleased();
        });
        await Test("synchronous mode stop failure does not mask original start error", async () =>
        {
            var mode = (ScriptedModeController)ModeService.Controller;
            var failure = new MessageException("original synthetic start error");
            mode.Start = (_, _) => Task.FromException(failure);
            mode.Stop = () => throw new MessageException("secondary synthetic stop error");
            var error = await Failure(() => MainController.StartAsync(new Server(), new TunMode()));
            Require(ReferenceEquals(error, failure), "Cleanup exception masked original start error");
            RequireMainReleased();
        });
        await Test("stale expected-controller stop cannot stop current generation", async () =>
        {
            var current = (ScriptedServerController)CoreCapabilities.Controller;
            await MainController.StartAsync(new Server());
            Require(!await MainController.StopAsync(new ScriptedServerController()), "Stale controller accepted");
            Require(ReferenceEquals(MainController.ServerController, current) && current.Stops == 0, "Stale stop tore down current controller");
            Require(await MainController.StopAsync(current), "Current controller rejected");
            RequireMainReleased();
        });
        await Test("expected-controller identity is rechecked after waiting for lifecycle lock", async () =>
        {
            var old = (ScriptedServerController)CoreCapabilities.Controller;
            await MainController.StartAsync(new Server());
            var semaphore = (Microsoft.VisualStudio.Threading.AsyncSemaphore)typeof(MainController).GetField("Lock", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            var held = await semaphore.EnterAsync();
            var waiting = MainController.StopAsync(old);
            Require(!waiting.IsCompleted, "Stop did not wait on lifecycle lock");
            var replacement = new ScriptedServerController();
            typeof(MainController).GetProperty("ServerController")!.SetValue(null, replacement);
            held.Dispose();
            Require(!await waiting && replacement.Stops == 0 && old.Stops == 0, "Waiter stopped a replaced current controller");
            await MainController.StopAsync();
        });
        await Test("repeated Main stop is idempotent and generation increases on new start", async () =>
        {
            var before = MainController.ConnectionGeneration;
            var first = (ScriptedServerController)CoreCapabilities.Controller;
            await MainController.StartAsync(new Server());
            var generation = MainController.ConnectionGeneration;
            await MainController.StopAsync(); await MainController.StopAsync();
            Require(first.Stops == 1 && ProcessTuning.Restores == 1, "Repeated stop replayed cleanup");
            CoreCapabilities.Controller = new ScriptedServerController();
            await MainController.StartAsync(new Server());
            Require(generation == before + 1 && MainController.ConnectionGeneration == generation + 1, "Connection generations not monotonic");
            Require(!await MainController.StopAsync(first), "Earlier generation identity accepted");
            await MainController.StopAsync();
        });
        await Test("validation and core verification failures start no controller", async () =>
        {
            var validation = new MessageException("synthetic invalid core capabilities");
            CoreCapabilities.ValidationFailure = validation;
            Require(ReferenceEquals(await Failure(() => MainController.StartAsync(new Server())), validation), "Validation error changed");
            Require(((ScriptedServerController)CoreCapabilities.Controller).Starts == 0 && DnsUtils.Calls.Count == 0, "Validation failure started bootstrap/core");
            CoreCapabilities.ValidationFailure = null;
            CoreRuntime.Failure = new MessageException("synthetic missing runtime");
            Require(await Failure(() => MainController.StartAsync(new Server())) is MessageException && DnsUtils.Calls.Count == 0, "Runtime preflight failure started bootstrap");
        });
        await Test("port conflict rolls back allocated controller without enumerating user processes", async () =>
        {
            PortHelper.Failure = new PortInUseException();
            var error = await Failure(() => MainController.StartAsync(new Server(), new TunMode()));
            Require(error is MessageException && error.Message.Contains("port is in use"), "Port failure not translated");
            Require(((ScriptedServerController)CoreCapabilities.Controller).Starts == 0 && ((ScriptedServerController)CoreCapabilities.Controller).Stops == 1,
                "Port conflict did not roll back allocated controller");
            RequireMainReleased();
        });
        await Test("Mihomo startup leaves the global SOCKS port alone and requests TUN bootstrap policy", async () =>
        {
            var controller = new MihomoController();
            CoreCapabilities.Controller = controller;
            ModeService.Controller = new TUNController();
            TUN2Socks.ReturnInitFailure = true;
            DnsUtils.Answer("proxy.example.invalid", "192.0.2.10");
            var error = await Failure(() => MainController.StartAsync(new Server { CoreType = ECoreType.Mihomo }, new TunMode()));
            Require(error is MessageException { Message: "tun2socks start failed." } && TUN2Socks.Inits == 1, "Mihomo startup did not reach the isolated TUN boundary");
            Require(controller.UseTunRouting && PortHelper.ReclaimQueries.Count == 0, "Mihomo missed TUN bootstrap policy or tried to reclaim the global SOCKS port");
            RequireMainReleased();
        });
        await Test("Mihomo stop cancels pending startup and releases current identity", async () =>
        {
            var controller = new MihomoController();
            typeof(MainController).GetProperty("ServerController")!.SetValue(null, controller);
            Require(await MainController.StopAsync(controller), "Current Mihomo controller was not stopped");
            Require(controller.Cancellations == 1 && controller.Stops == 1, "Mihomo startup was not canceled before cleanup");
            RequireMainReleased();
        });
        await Test("HTTP connectivity preserves failure, timeout and caller cancellation distinctions", async () =>
        {
            Require(await MainController.HttpConnectAsync() == null, "Missing local SOCKS should report unavailable");
            typeof(MainController).GetProperty("Socks5Server")!.SetValue(null, new SocksServer());
            Socks5ServerTestUtils.Http = async _ => { await Task.Yield(); throw new InvalidOperationException("synthetic async HTTP failure"); };
            Require(await Failure(async () => await MainController.HttpConnectAsync()) is InvalidOperationException,
                "Asynchronous HTTP failure was hidden from the status UI");
            Socks5ServerTestUtils.Http = _ => Task.FromCanceled<int?>(new CancellationToken(true));
            Require(await Failure(async () => await MainController.HttpConnectAsync()) is OperationCanceledException,
                "HTTP timeout cancellation was hidden from the status UI");
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            Socks5ServerTestUtils.Http = token => Task.FromCanceled<int?>(token);
            Require(await Failure(async () => await MainController.HttpConnectAsync(canceled.Token)) is OperationCanceledException,
                "Caller cancellation did not propagate");
            Socks5ServerTestUtils.Http = _ => Task.FromResult<int?>(null);
            Require(await MainController.HttpConnectAsync() == null, "Failed HTTP response should remain unavailable");
            Socks5ServerTestUtils.Http = _ => Task.FromResult<int?>(42);
            Require(await MainController.HttpConnectAsync() == 42, "Successful HTTP result lost");
        });
    }
}
