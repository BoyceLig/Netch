using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Netch.Controllers;
using Netch.Enums;
using Netch.Interfaces;
using Netch.Models;
using Netch.Models.Modes.ProcessMode;
using Netch.Models.Modes.TunMode;
using Netch.Servers;

namespace Netch.ConnectivityHarness;

internal static class ModeChecks
{
    // This subnet is intentionally separate from the three controlled targets.
    // ModeEnvironment refuses overlapping local addresses or non-default routes.
    private const string TunAddress = "198.19.254.10";
    private const string TunGateway = "198.19.254.1";
    private const string Netmask = "255.255.255.0";
    private static readonly ECoreType[] Cores = [ECoreType.Xray, ECoreType.Singbox, ECoreType.Mihomo];
    private static readonly string[] Protocols = ["http", "udp", "dns"];

    public static async Task RunAsync(SmokeReport report, ControlledNetwork network,
        string probeExecutable, bool enableModes, Action save)
    {
        var cells = (from core in Cores from tun in new[] { false, true }
            select (Core: core, Tun: tun, Result: new CheckResult
            {
                Name = tun ? "tun" : "application-proxy",
                NodeType = "SOCKS",
                Core = core.ToString(),
                FixtureId = "controlled-mode-backend"
            })).ToArray();
        report.Checks.AddRange(cells.Select(cell => cell.Result));
        var elevated = IsElevated();
        report.Elevated = elevated;
        if (!enableModes || !elevated || !OperatingSystem.IsWindows())
        {
            var category = !enableModes ? "mode_tests_disabled" : !elevated ? "administrator_required" : "windows_required";
            var detail = !enableModes
                ? "Explicit mode-test switch is disabled; no NF/TUN controller or system preflight was invoked."
                : !elevated
                    ? "Administrator privileges are absent; no NF/TUN controller or system preflight was invoked."
                    : "NF/TUN integration requires Windows.";
            foreach (var cell in cells) Skip(cell.Result, category, detail);
            save();
            return;
        }

        var script = Path.Combine(AppContext.BaseDirectory, "ModeEnvironment.ps1");
        var state = Path.Combine(report.OutputPath, "mode-state.json");
        var child = Path.GetFullPath(probeExecutable);
        var unmatched = Path.Combine(Path.GetDirectoryName(child)!, "unmatched", Path.GetFileName(child));
        var prerequisite = CheckHelperPaths(child, unmatched);
        if (prerequisite != null || !File.Exists(script) || !File.Exists(state))
        {
            foreach (var cell in cells)
                Skip(cell.Result, prerequisite ?? "parent_snapshot_required",
                    prerequisite != null
                        ? "Both identical standalone probe helpers must exist outside the Netch bypass directory at distinct paths."
                        : "The parent must copy ModeEnvironment.ps1 and create its independent mode-state.json before releasing the worker.");
            save();
            return;
        }
        report.Limitations.Add("Mode cleanup compares route, DNS, IP, interface-metric, driver and profile snapshots. A residual owned adapter or metric change fails the check; only exact newly owned test routes are eligible for parent compensation.");
        _ = Global.MainForm;
        save();
        var environmentSafe = true;
        foreach (var cell in cells)
        {
            if (!environmentSafe)
            {
                Skip(cell.Result, "previous_mode_cleanup_failed",
                    "A previous mode did not restore its snapshot; further mode activation is blocked pending parent recovery.");
                save();
                continue;
            }
            environmentSafe = await RunCellAsync(report, network, child, unmatched, script, state,
                cell.Core, cell.Tun, cell.Result, save);
            save();
        }
    }

    private static async Task<bool> RunCellAsync(SmokeReport report, ControlledNetwork network,
        string child, string unmatched, string script, string state, ECoreType core, bool useTun,
        CheckResult result, Action save)
    {
        var timer = Stopwatch.StartNew();
        var originalTun = Global.Settings.TUNTAP;
        CoreSession? session = null;
        IModeController? controller = null;
        var startAttempted = false;
        var stopCompleted = false;
        var modeStopTimedOut = false;
        var environmentSafe = true;
        var functionalPassed = false;
        var negatives = new List<(string Protocol, string Nonce)>();
        var mode = useTun ? "tun" : "application-proxy";
        result.Status = "fail";
        result.Detail = "Mode integration has not completed.";
        result.FailureCategory = "mode_incomplete";
        save();
        try
        {
            var planned = await EnvironmentAsync(script, state, report.RunId, "Plan", mode);
            if (planned.Status == "fail") throw new ModeFailure("mode_preflight_failed");
            if (planned.Status == "skipped" || !planned.CanStart)
            {
                Skip(result, SafeEnvironmentCategory(planned.FailureCategory),
                    "Read-only preflight rejected activation: installed matching driver, clean Netch state, unused synthetic ranges, and an unchanged parent snapshot are required.");
                return planned.RoutesUnchanged && planned.DnsUnchanged && planned.AddressesUnchanged &&
                    planned.InterfacesUnchanged && planned.AdaptersUnchanged && planned.DriversUnchanged && planned.ProfilesUnchanged;
            }
            Require(planned.Status == "pass" && (useTun ? planned.TunReady : planned.NfReady), "preflight_failed");
            Evidence.Pass(result, "preflight", "Explicit switch, administrator, independent baseline, matching installed driver, absent Netch interfaces/profiles and conflict-free test ranges were verified. No installation or update was requested.");
            save();

            if (useTun)
            {
                Global.Settings.TUNTAP = new TUNConfig
                {
                    Address = TunAddress,
                    Gateway = TunGateway,
                    Netmask = Netmask,
                    EnableIPv6 = false,
                    UseCustomDNS = true,
                    ProxyDNS = true,
                    DNS = ControlledNetwork.DnsAddress.ToString(),
                    BypassIPs = []
                };
            }
            // Keep the real core alive for both negative controls. Disposing it
            // before the post-stop probes could hide a stale redirector.
            session = await CoreSession.StartAsync((Server)network.Upstream.Clone(), core, useTun);
            Evidence.Pass(result, "core-start", "The production core started against the allowlisted loopback SOCKS backend.");
            await ProbeGroupAsync(result, network, child, "before-enable", false, negatives);
            save();

            if (useTun)
            {
                controller = new TUNController();
                startAttempted = true;
                // StartAsync has no CancellationToken. Never abandon it using
                // WaitAsync and then race it with StopAsync. The parent Job and
                // independent snapshot provide the overall worker watchdog.
                await controller.StartAsync(session.Socks, new TunMode
                {
                    Handle = [ControlledNetwork.HttpAddress + "/32", ControlledNetwork.UdpAddress + "/32", ControlledNetwork.DnsAddress + "/32"],
                    Bypass = []
                });
            }
            else
            {
                Require(Path.GetFullPath(Constants.NFDriver).Equals(
                    Path.Combine(Global.NetchDir, Constants.NFDriver), StringComparison.OrdinalIgnoreCase), "sandbox_working_directory_required");
                controller = new NFController();
                startAttempted = true;
                await controller.StartAsync(session.Socks, new Redirector
                {
                    Handle = ["^" + Regex.Escape(child) + "$"],
                    Bypass = [],
                    FilterParent = false,
                    FilterTCP = true,
                    FilterUDP = true,
                    FilterDNS = true,
                    HandleOnlyDNS = true,
                    DNSProxy = true,
                    DNSHost = ControlledNetwork.DnsAddress + ":53",
                    FilterICMP = false,
                    FilterIntranet = true,
                    FilterLoopback = false
                });
            }
            var active = await EnvironmentAsync(script, state, report.RunId, "Record", mode);
            Require(active.Status == "pass" && active.ActiveValid, "active_state_mismatch");
            Evidence.Pass(result, "active-system-state", useTun
                ? "Exactly three synthetic host routes, the dedicated adapter address, controlled DNS and interface metric were verified; no default route or unrelated interface state changed."
                : "NF activation left the route, DNS, IP, adapter, interface-metric, driver and profile baseline unchanged.");
            save();
            await ProbeGroupAsync(result, network, child, "enabled-matched", true, negatives);
            if (!useTun)
                await ProbeGroupAsync(result, network, unmatched, "enabled-unmatched", false, negatives);
            RequireNoNegativeReceipts(network, negatives);
            functionalPassed = true;
        }
        catch (Exception exception)
        {
            Fail(result, Category(exception), "Mode integration did not satisfy its controlled-path assertions.");
        }
        finally
        {
            // Stop even if StartAsync threw after partial initialization, but
            // only after StartAsync has actually completed or faulted.
            if (startAttempted && controller != null)
            {
                try
                {
                    var stop = controller.StopAsync();
                    try { await stop.WaitAsync(TimeSpan.FromSeconds(15)); }
                    catch (TimeoutException)
                    {
                        modeStopTimedOut = true;
                        _ = stop.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                        throw new ModeFailure("mode_stop_timeout");
                    }
                    stopCompleted = true;
                    Evidence.Pass(result, "mode-stop", "The production mode StopAsync completed within its separate cleanup deadline.");
                }
                catch (Exception exception)
                {
                    environmentSafe = false;
                    Fail(result, exception is ModeFailure ? Category(exception) : "mode_stop_failed",
                        "Mode stop did not complete cleanly; further modes are blocked and parent recovery is required.");
                }
                if (stopCompleted)
                {
                    if (session != null)
                    {
                        try
                        {
                            await ProbeGroupAsync(result, network, child, "after-disable", false, negatives);
                            RequireNoNegativeReceipts(network, negatives);
                        }
                        catch (Exception exception)
                        {
                            environmentSafe = false;
                            Fail(result, Category(exception), "Post-stop direct probes did not prove that interception was removed.");
                        }
                    }
                    try
                    {
                        var restored = await EnvironmentAsync(script, state, report.RunId, "Verify", mode);
                        AddRestorationSteps(result, restored);
                        Require(restored.Status == "pass" && restored.AllUnchanged, "environment_drift");
                    }
                    catch (Exception exception)
                    {
                        environmentSafe = false;
                        Fail(result, exception is ModeFailure ? Category(exception) : "cleanup_snapshot_failed",
                            "The before/after system snapshot differs or could not be verified; only exact owned route recovery is permitted by the parent.");
                    }
                }
            }
            // The original object belongs to this isolated harness worker. No
            // settings file is loaded, saved, or modified by this mode check.
            Global.Settings.TUNTAP = originalTun;
            if (session != null && !modeStopTimedOut)
            {
                try
                {
                    await session.DisposeAsync();
                    Evidence.Pass(result, "core-stop", "The core stopped after mode cleanup and its isolated listener was released.");
                }
                catch
                {
                    environmentSafe = false;
                    Fail(result, "core_cleanup_failed", "The isolated core cleanup did not finish cleanly.");
                }
            }
            // If mode StopAsync exceeded its deadline, do not concurrently stop the
            // core underneath it. The parent kill-on-close Job owns remaining cleanup.
            timer.Stop();
            result.DurationSeconds = timer.Elapsed.TotalSeconds;
            if (functionalPassed && stopCompleted && environmentSafe && result.Steps.All(step => step.Status == "pass"))
            {
                result.Status = "pass";
                result.FailureCategory = null;
                result.Detail = useTun
                    ? "The real TUN and core forwarded exact HTTP, UDP and DNS responses with backend receipts; direct pre/post controls failed and the system snapshot was restored."
                    : "The real NF and core forwarded only the matched helper's HTTP, UDP and DNS probes with exact payloads and backend receipts; pre/post and unmatched controls failed and the system snapshot was unchanged.";
            }
            save();
        }
        return environmentSafe;
    }

    private static async Task ProbeGroupAsync(CheckResult result, ControlledNetwork network, string executable,
        string stage, bool expectedSuccess, List<(string Protocol, string Nonce)> negatives)
    {
        var requests = Protocols.Select(protocol => (Protocol: protocol, Nonce: Guid.NewGuid().ToString("N"))).ToArray();
        if (!expectedSuccess) negatives.AddRange(requests);
        // Independent children keep a negative-control group bounded by one
        // probe deadline instead of three consecutive network timeouts.
        var probes = await Task.WhenAll(requests.Select(request => ProbeAsync(executable, network, request.Protocol, request.Nonce)));
        await Task.Delay(100);
        var allPassed = true;
        for (var i = 0; i < requests.Length; i++)
        {
            var request = requests[i];
            var probe = probes[i];
            var destination = request.Protocol switch
            {
                "http" => ControlledNetwork.HttpAddress.ToString(),
                "udp" => ControlledNetwork.UdpAddress.ToString(),
                _ => ControlledNetwork.DnsAddress.ToString()
            };
            var port = request.Protocol switch { "http" => network.HttpPort, "udp" => network.UdpPort, _ => network.DnsPort };
            var saw = network.Saw(request.Protocol, request.Nonce);
            var exactReceipt = network.Receipts.Any(receipt => receipt.Protocol == request.Protocol &&
                receipt.Nonce == request.Nonce && receipt.Address == destination && receipt.Port == port);
            var validInvocation = probe.SchemaVersion == 1 && probe.Protocol == request.Protocol && probe.Nonce == request.Nonce;
            var passed = expectedSuccess
                ? validInvocation && probe.Status == "pass" && probe.ExitCode == 0 && saw && exactReceipt
                : validInvocation && probe.Status == "fail" && probe.ExitCode == 1 &&
                    (probe.FailureCategory is "direct_connection_failed" or "probe_timeout") && !saw && !exactReceipt;
            allPassed &= passed;
            result.Steps.Add(new(stage + "/" + request.Protocol, passed ? "pass" : "fail", passed
                ? expectedSuccess
                    ? "Direct child verified the exact controlled response and the backend recorded the matching protocol, nonce and synthetic destination."
                    : "Direct child could not reach the synthetic service and the backend recorded no receipt for its nonce."
                : "The direct-child response and controlled-backend receipt assertions did not agree."));
        }
        Require(allPassed, "probe_evidence_mismatch");
    }

    private static async Task<ChildResult> ProbeAsync(string executable, ControlledNetwork network,
        string protocol, string nonce)
    {
        var address = protocol switch { "http" => ControlledNetwork.HttpAddress.ToString(), "udp" => ControlledNetwork.UdpAddress.ToString(), _ => ControlledNetwork.DnsAddress.ToString() };
        var port = protocol switch { "http" => network.HttpPort, "udp" => network.UdpPort, _ => network.DnsPort };
        var start = StartInfo(executable);
        AddArguments(start, "--protocol", protocol, "--address", address, "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--nonce", nonce);
        if (protocol == "http") AddArguments(start, "--url", network.HttpUrl(nonce).ToString());
        if (protocol == "dns") AddArguments(start, "--dns-answer", network.DnsAnswer.ToString());
        using var process = new Process { StartInfo = start };
        try
        {
            Require(process.Start(), "helper_start_failed");
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(timeout.Token);
            var text = await output.WaitAsync(timeout.Token);
            _ = await errors.WaitAsync(timeout.Token); // Never include child diagnostics in evidence.
            Require(text.Length is > 0 and <= 4096, "helper_output_invalid");
            var result = JsonSerializer.Deserialize<ChildResult>(text, Evidence.Json);
            Require(result != null, "helper_output_invalid");
            result!.ExitCode = process.ExitCode;
            return result;
        }
        catch
        {
            TryKill(process);
            return new ChildResult { FailureCategory = "helper_execution_failed", ExitCode = -1 };
        }
    }

    private static async Task<EnvironmentResult> EnvironmentAsync(string script, string state,
        string runId, string action, string mode)
    {
        var start = StartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));
        AddArguments(start, "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
            "-Action", action, "-StatePath", state, "-RunId", runId, "-Mode", mode,
            "-SandboxPath", Global.NetchDir, "-TunAddress", TunAddress, "-TunGateway", TunGateway,
            "-Netmask", Netmask, "-Targets", "198.18.0.11,198.18.0.12,198.18.0.13");
        using var process = new Process { StartInfo = start };
        try
        {
            Require(process.Start(), "snapshot_process_failed");
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token);
            var text = await output.WaitAsync(timeout.Token);
            _ = await errors.WaitAsync(timeout.Token);
            Require(process.ExitCode is 0 or 1 && text.Length is > 0 and <= 16384, "snapshot_process_failed");
            var result = JsonSerializer.Deserialize<EnvironmentResult>(text, Evidence.Json);
            Require(result?.SchemaVersion == 1, "snapshot_output_invalid");
            return result!;
        }
        catch
        {
            TryKill(process);
            throw new ModeFailure("mode_environment_unavailable");
        }
    }

    private static ProcessStartInfo StartInfo(string executable) => new()
    {
        FileName = executable,
        WorkingDirectory = Global.NetchDir,
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };

    private static void AddArguments(ProcessStartInfo start, params string[] arguments)
    {
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch { /* Parent kill-on-close Job is the final process-lifetime guard. */ }
    }

    private static string? CheckHelperPaths(string child, string unmatched)
    {
        try
        {
            if (!File.Exists(child) || !File.Exists(unmatched) || !child.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                child.Equals(unmatched, StringComparison.OrdinalIgnoreCase) ||
                child.StartsWith(Global.NetchDir, StringComparison.OrdinalIgnoreCase) ||
                unmatched.StartsWith(Global.NetchDir, StringComparison.OrdinalIgnoreCase)) return "isolated_helpers_required";
            using var first = File.OpenRead(child);
            using var second = File.OpenRead(unmatched);
            return SHA256.HashData(first).AsSpan().SequenceEqual(SHA256.HashData(second)) ? null : "helper_identity_mismatch";
        }
        catch { return "isolated_helpers_required"; }
    }

    private static bool IsElevated()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private static void RequireNoNegativeReceipts(ControlledNetwork network, IEnumerable<(string Protocol, string Nonce)> negatives) =>
        Require(negatives.All(probe => !network.Saw(probe.Protocol, probe.Nonce)), "negative_control_reached_backend");

    private static void AddRestorationSteps(CheckResult result, EnvironmentResult restored)
    {
        foreach (var check in new[]
        {
            ("routes", restored.RoutesUnchanged), ("dns", restored.DnsUnchanged),
            ("ip-addresses", restored.AddressesUnchanged), ("interface-metrics", restored.InterfacesUnchanged),
            ("adapters", restored.AdaptersUnchanged), ("drivers", restored.DriversUnchanged),
            ("network-profiles", restored.ProfilesUnchanged)
        })
            result.Steps.Add(new("restore/" + check.Item1, check.Item2 ? "pass" : "fail", check.Item2
                ? "The before/after snapshot matches."
                : "The before/after snapshot differs; unrelated details are withheld and residual owned state requires parent review."));
    }

    private static void Skip(CheckResult result, string category, string detail)
    {
        result.Status = "skipped";
        result.Detail = detail;
        result.FailureCategory = category;
        result.Steps.Add(new("activation-gate", "skipped", detail));
    }

    private static void Fail(CheckResult result, string category, string detail)
    {
        result.Status = "fail";
        result.Detail = detail;
        result.FailureCategory = category;
        result.Steps.Add(new("assertion", "fail", category));
    }

    private static void Require(bool condition, string category)
    {
        if (!condition) throw new ModeFailure(category);
    }

    private static string Category(Exception exception) => exception is ModeFailure failure ? failure.Category
        : exception is TimeoutException or OperationCanceledException ? "mode_operation_timeout" : "mode_operation_failed";

    private static string SafeEnvironmentCategory(string? category) => category switch
    {
        "environment_changed" or "existing_netch_state" or "synthetic_subnet_conflict" or "installed_driver_not_ready" => category,
        _ => "mode_preflight_unavailable"
    };

    private sealed class ModeFailure(string category) : Exception
    {
        public string Category { get; } = category;
    }

    private sealed class ChildResult
    {
        public int SchemaVersion { get; set; }
        public string Protocol { get; set; } = "";
        public string Nonce { get; set; } = "";
        public string Status { get; set; } = "fail";
        public string? FailureCategory { get; set; }
        public int ExitCode { get; set; }
    }

    private sealed class EnvironmentResult
    {
        public int SchemaVersion { get; set; }
        public string Status { get; set; } = "fail";
        public string? FailureCategory { get; set; }
        public bool CanStart { get; set; }
        public bool NfReady { get; set; }
        public bool TunReady { get; set; }
        public bool ActiveValid { get; set; }
        public bool RoutesUnchanged { get; set; }
        public bool DnsUnchanged { get; set; }
        public bool AddressesUnchanged { get; set; }
        public bool InterfacesUnchanged { get; set; }
        public bool AdaptersUnchanged { get; set; }
        public bool DriversUnchanged { get; set; }
        public bool ProfilesUnchanged { get; set; }
        public bool AllUnchanged => RoutesUnchanged && DnsUnchanged && AddressesUnchanged &&
            InterfacesUnchanged && AdaptersUnchanged && DriversUnchanged && ProfilesUnchanged;
    }
}
