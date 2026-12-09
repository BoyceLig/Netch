using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Netch;
using Netch.Enums;
using Netch.Forms;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;
using Serilog;
using Serilog.Core;
using Serilog.Events;

internal static class Program
{
    private static readonly List<CaseResult> Results = new();
    private static readonly MemoryLog CapturedLog = new();
    private static int _checks;
    private static string? _filter;
    private static string ArtifactDirectory => Path.Combine(AppContext.BaseDirectory, "artifacts");

    [STAThread]
    private static int Main(string[] args)
    {
        var exitCode = 1;
        try
        {
            RequireSandbox();
            Console.OutputEncoding = new UTF8Encoding(false);
            _filter = args.FirstOrDefault(argument => argument.StartsWith("--filter=", StringComparison.Ordinal))?[9..];
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
            Directory.CreateDirectory(ArtifactDirectory);
            Log.Logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(CapturedLog).CreateLogger();
            Application.EnableVisualStyles();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            using var runner = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                Location = new Point(-24000, -24000), Size = new Size(10, 10), Opacity = 0 };
            runner.Shown += async (_, _) =>
            {
                try
                {
                    await RunCase("integrated assembly and sandbox", TestAssembly);
                    if (!args.Contains("--probe-only", StringComparer.Ordinal))
                        await RunAll(!args.Contains("--skip-render", StringComparer.Ordinal));
                    exitCode = Results.All(result => result.Passed) ? 0 : 1;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Harness failure: " + ex.GetType().Name + ": " + ex.Message);
                }
                finally { runner.Close(); }
            };
            Application.Run(runner);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "results.json"), JsonSerializer.Serialize(new
            {
                Assembly = typeof(SettingForm).Assembly.Location,
                Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(SettingForm).Assembly.Location))),
                Assertions = _checks, Cases = Results,
                Artifacts = ArtifactDirectory
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"{(exitCode == 0 ? "PASS" : "FAIL")}: {_checks} assertions; {Results.Count(result => result.Passed)}/{Results.Count} cases passed.");
            Console.WriteLine("Artifacts: " + ArtifactDirectory);
            return exitCode;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Harness failure: " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
        finally { Log.CloseAndFlush(); }
    }

    private static void RequireSandbox()
    {
        var directory = Path.GetFullPath(AppContext.BaseDirectory);
        var temporary = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!directory.StartsWith(temporary, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(Path.Combine(directory, ".settings-regression-sandbox")))
            throw new InvalidOperationException("Run.ps1 must create a unique temporary process-output sandbox before these tests run.");
        if (Directory.Exists(Path.Combine(directory, "data")))
            throw new InvalidOperationException("Use a fresh sandbox; existing data must not be modified.");
    }

    private static async Task RunCase(string name, Func<Task> test)
    {
        if (_filter != null && name != "integrated assembly and sandbox" && !name.Contains(_filter, StringComparison.OrdinalIgnoreCase)) return;
        Console.WriteLine("RUN " + name);
        using var deadline = new System.Threading.Timer(_ =>
        {
            Console.Error.WriteLine("TIMEOUT " + name + " exceeded 120 seconds.");
            Environment.Exit(2);
        }, null, TimeSpan.FromSeconds(120), Timeout.InfiniteTimeSpan);
        var before = _checks;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await test();
            Results.Add(new(name, true, _checks - before, stopwatch.ElapsedMilliseconds, null));
            Console.WriteLine($"PASS {name} ({_checks - before} assertions)");
        }
        catch (Exception ex)
        {
            while (ex is TargetInvocationException { InnerException: not null }) ex = ex.InnerException;
            var detail = ex.GetType().Name + ": " + ex.Message;
            Results.Add(new(name, false, _checks - before, stopwatch.ElapsedMilliseconds, detail));
            Console.Error.WriteLine("FAIL " + name + ": " + ex);
        }
    }

    private static void Check(bool condition, string message)
    {
        _checks++;
        if (!condition) throw new InvalidOperationException(message);
    }

    private static Task TestAssembly()
    {
        Check(Path.GetFullPath(Global.NetchDir).TrimEnd('\\') == Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\'),
            "Global.NetchDir must be the process-output sandbox.");
        Check(Path.GetFullPath(Configuration.FileFullName).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase),
            "Configuration writes must remain inside the sandbox.");
        Check(typeof(SettingForm).Assembly.Location.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase),
            "The actual application assembly must be copied to the sandbox.");
        Check(CoreCapabilities.XrayVersion == "26.11.9" && CoreCapabilities.SingboxVersion == "1.14.7", "Expected current core versions.");
        Check(typeof(CoreOptionsEditor).GetMethod("ReadOptions", Type.EmptyTypes) != null && typeof(CoreOptionsEditor).GetMethod("SetOptions") != null,
            "The integrated assembly has the shared core options API.");
        Global.Settings = new Setting();
        using var settings = new SettingForm(null!);
        ShowOffscreen(settings);
        CheckRootSettingsTabs(settings);
        Console.WriteLine("Loaded Netch: " + typeof(SettingForm).Assembly.Location);
        Console.WriteLine("Module: " + typeof(SettingForm).Module.ModuleVersionId);
        settings.Close();
        return Task.CompletedTask;
    }

    private static async Task RunAll(bool render)
    {
        await RunCase("nullable numbers and three-state booleans", TestBindings);
        await RunCase("default core legacy settings and serialization", TestDefaultCoreSettings);
        await RunCase("default core protocol selection and explicit overrides", TestDefaultCoreSelection);
        await RunCase("settings draft and cancel isolation", TestDraftIsolation);
        await RunCase("unopened settings core options preserve and validate imports", TestLazySettingsOptions);
        await RunCase("settings validation failure and retry", TestFailedValidation);
        await RunCase("new settings groups bind to the private draft", TestSettingsBindings);
        await RunCase("core editors preserve tabbed node layout and imported content", TestCoreEditorContracts);
        await RunCase("core sections retain keyboard field traversal", TestSectionKeyboardTraversal);
        await RunCase("custom TUN DNS edits survive toggles", TestCustomDnsDraft);
        await RunCase("outbound DNS chip editing", TestOutboundDnsChips);
        await RunCase("DNS override binding", TestDnsOverride);
        await RunCase("IPv6 STUN endpoint and port parsing", TestStunParser);
        await RunCase("draft bypass IP modal editor", TestBypassEditor);
        await RunCase("minimum and default settings layouts", () => TestLayouts(render));
        await RunCase("main selectors filter and sort", TestMainSelectorFiltering);
        await RunCase("main window dynamic profile layouts", () => TestMainLayouts(render));
        await RunCase("atomic preferences writes and live collections", TestAtomicPreferences);
        await RunCase("failed disk writes do not publish preferences", TestFailedWrites);
        await RunCase("settings Save UI recovers from disk failure", TestFailedSaveUi);
        await RunCase("nested JSON duplicates and safe parse errors", TestDuplicateJson);
        await RunCase("real core versions and optional features", TestCoreVersions);
        await RunCase("real core valid and secret-bearing invalid configurations", TestCoreConfigurations);
        await RunCase("canceled core checks leave no sandbox processes", TestCoreCancellation);
        await RunCase("production MainController guarded-stop race", TestGuardedStop);
    }

    private static Setting SeedSettings()
    {
        var settings = new Setting { Language = "en-US", DetectionTick = 0, RunAtStartup = false,
            OutboundDNS = "192.0.2.53", OutboundDNSs = ["192.0.2.53"],
            ServerComboBoxSelectedIndex = 0, ModeComboBoxSelectedIndex = 3 };
        settings.Server.Add(new HttpServer { Address = "192.0.2.1", Port = 443, Remarks = "live server", Username = "test-user" });
        settings.Server[0].XrayOptions.Dial = new JsonObject { ["tcpNoDelay"] = true };
        settings.Subscription.Add(new Subscription { Link = "https://example.invalid/subscription", Remark = "live subscription" });
        settings.Profiles.Add(new Profile { Index = 7, ServerRemark = "live server", ModeRemark = "test mode", ProfileName = "live profile" });
        settings.TUNTAP.BypassIPs = ["192.0.2.0/24"];
        settings.V2RayConfig.Advanced.Dial = new JsonObject { ["tcpNoDelay"] = true };
        settings.SingboxConfig.Advanced.Dial = new JsonObject { ["tcp_fast_open"] = true };
        Global.Settings = settings;
        return settings;
    }

    private static JsonSerializerOptions SettingsJsonOptions()
    {
        var options = Global.NewCustomJsonSerializerOptions();
        options.Converters.Add(new Netch.JsonConverter.ServerConverterWithTypeDiscriminator());
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        return options;
    }

    private static string Snapshot(Setting settings) => JsonSerializer.Serialize(settings, SettingsJsonOptions());

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;

    private static object? Invoke(object target, string name, params object?[] arguments)
    {
        for (var type = target.GetType(); type != null; type = type.BaseType)
        {
            var method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (method != null) return method.Invoke(target, arguments);
        }
        throw new MissingMethodException(name);
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void CheckRootSettingsTabs(Control form)
    {
        var tabs = Find<TabControl>(form, "TabControl");
        var expected = new[] { "GeneralTabPage", "NetworkTabPage", "ModesTabPage", "CoreTabPage" };
        Check(tabs.TabPages.Cast<TabPage>().Select(page => page.Name).SequenceEqual(expected),
            "Settings exposes the four named root categories in order.");
        var corePage = Find<TabPage>(form, "CoreTabPage");
        var coreTabs = Find<TabControl>(corePage, "CoreTabControl");
        Check(coreTabs.TabPages.Cast<TabPage>().Select(page => page.Name)
                .SequenceEqual(new[] { "XrayTabPage", "SingboxTabPage", "MihomoTabPage" }),
            "The core category contains the named Xray, sing-box and Mihomo child tabs.");
        Check(coreTabs.TabPages[0].Text == "Xray" && coreTabs.TabPages[1].Text == "sing-box" && coreTabs.TabPages[2].Text == "Mihomo",
            "Core tab labels identify all three cores.");
        Check(typeof(SettingForm).GetField("_xrayOptions", BindingFlags.Instance | BindingFlags.NonPublic) != null
            && typeof(SettingForm).GetField("_singboxOptions", BindingFlags.Instance | BindingFlags.NonPublic) != null
            && typeof(SettingForm).GetField("_xrayAdvancedPage", BindingFlags.Instance | BindingFlags.NonPublic) == null
            && typeof(SettingForm).GetField("_singboxAdvancedPage", BindingFlags.Instance | BindingFlags.NonPublic) == null,
            "The core option editors remain private fields without separate advanced-page fields.");
    }

    private static TabPage? NearestTabPage(Control control)
    {
        for (Control? current = control; current != null; current = current.Parent)
            if (current is TabPage page)
                return page;
        return null;
    }

    private static Button SectionHeader(Control section) =>
        section.Controls.OfType<Button>().Single(button => button.Name == "HeaderButton");

    private static bool SectionExpanded(Control section) =>
        (bool)section.GetType().GetProperty("Expanded", BindingFlags.Instance | BindingFlags.Public)!.GetValue(section)!;

    private static void SetSectionExpanded(Control section, bool expanded) =>
        section.GetType().GetProperty("Expanded", BindingFlags.Instance | BindingFlags.Public)!.SetValue(section, expanded);

    private static void CollapseSection(Control section)
    {
        SetSectionExpanded(section, false);
        var header = SectionHeader(section);
        header.PerformClick();
        Check(SectionExpanded(section), "The section header button expands its content.");
        header.PerformClick();
        Check(!SectionExpanded(section), "The section header button collapses its content.");
    }

    private static Control SectionForGroup(Control editor, string group) =>
        Find<Control>(editor, group + "NativeOptionsSection");

    private static IEnumerable<Control> Sections(Control parent) =>
        Descendants(parent).Where(control => control.GetType().Name == "SettingsSection");

    private static Task TestBindings()
    {
        using var form = new BindingProbe();
        int? number = 99;
        var numberSaves = 0;
        var input = new TextBox();
        form.Number<int?>(input, value => value == null || value >= -1, value => { number = value; numberSaves++; }, null!);
        Check(input.Text == "", "Nullable numbers initialize to blank.");
        foreach (var (text, expected) in new (string, int?)[] { ("", null), (" \t ", null), ("-1", -1), ("0", 0), (" 2147483647 ", int.MaxValue) })
        {
            input.Text = text;
            Check(form.IsValid(input), "Nullable integer accepts blank, whitespace and valid boundary values.");
            form.Save();
            Check(number == expected, "Nullable integer conversion preserves the expected value.");
        }
        var savesBeforeInvalid = numberSaves;
        foreach (var text in new[] { "-2", "2147483648", "1.5", "1e3", "1,234", "not-a-number" })
        {
            input.Text = text;
            Check(!form.IsValid(input), "Invalid nullable integer syntax and bounds are rejected.");
        }
        Check(numberSaves == savesBeforeInvalid, "Validation never invokes number save actions.");
        input.Text = "";
        byte? prefix = null;
        var prefixInput = new TextBox();
        form.Number<byte?>(prefixInput, value => value == null || value is > 0 and <= 128, value => prefix = value, null!);
        foreach (var text in new[] { "0", "129", "256", "-1" })
        {
            prefixInput.Text = text;
            Check(!form.IsValid(prefixInput), "Nullable byte respects parser and predicate bounds.");
        }
        prefixInput.Text = "128";
        form.Save();
        Check(prefix == 128, "Nullable byte saves its upper valid bound.");
        bool? flag = false;
        var checkbox = new CheckBox();
        form.NullableBoolean(checkbox, value => flag = value, null);
        Check(checkbox.ThreeState && checkbox.CheckState == CheckState.Indeterminate, "Null boolean initializes to the third state.");
        foreach (var (state, expected) in new (CheckState, bool?)[] { (CheckState.Checked, true), (CheckState.Unchecked, false), (CheckState.Indeterminate, null) })
        {
            checkbox.CheckState = state;
            form.Save();
            Check(flag == expected, "Three-state boolean saves true, false and null distinctly.");
        }
        return Task.CompletedTask;
    }

    private static Task TestDefaultCoreSettings()
    {
        Check(new Setting().DefaultCore == ECoreType.Auto, "New settings retain automatic core selection by default.");
        var source = SeedSettings();
        var legacy = JsonNode.Parse(Snapshot(source))!.AsObject();
        legacy.Remove(nameof(Setting.DefaultCore));
        var options = SettingsJsonOptions();
        var restored = JsonSerializer.Deserialize<Setting>(legacy.ToJsonString(), options)!;
        Check(restored.DefaultCore == ECoreType.Auto && restored.Server[0] is HttpServer
            && restored.OutboundDNS == source.OutboundDNS, "Settings without DefaultCore load as Auto and preserve existing preferences and nodes.");
        foreach (var core in Enum.GetValues<ECoreType>())
        {
            restored.DefaultCore = core;
            var serialized = Snapshot(restored);
            using var document = JsonDocument.Parse(serialized);
            Check(document.RootElement.GetProperty(nameof(Setting.DefaultCore)).GetString() == core.ToString(),
                "DefaultCore serializes as its enum name: " + core);
            var roundTrip = JsonSerializer.Deserialize<Setting>(serialized, options)!;
            Check(roundTrip.DefaultCore == core && roundTrip.Server[0].Core == ECoreType.Auto,
                "The global preference round-trips independently of each node's Core: " + core);
            var copy = restored.DeepCopy();
            Check(!ReferenceEquals(copy, restored) && copy.DefaultCore == core, "DeepCopy preserves DefaultCore: " + core);
            copy.DefaultCore = core == ECoreType.Auto ? ECoreType.Singbox : ECoreType.Auto;
            Check(restored.DefaultCore == core, "Editing a copied DefaultCore leaves its source unchanged: " + core);
        }
        return Task.CompletedTask;
    }

    private static async Task TestDefaultCoreSelection()
    {
        var previous = Global.Settings;
        var settings = new Setting();
        Global.Settings = settings;
        try
        {
            var defaults = new[] { ECoreType.Auto, ECoreType.Xray, ECoreType.Singbox, ECoreType.Mihomo, (ECoreType)987 };
            var groups = new (Server[] Servers, ECoreType[] Expected)[]
            {
                ([new VMessServer(), new VLESSServer(), new ShadowsocksServer(), new SocksServer(), new HttpServer(),
                    new TrojanServer(), new Hysteria2Server(), new WireGuardServer()],
                    [ECoreType.Xray, ECoreType.Xray, ECoreType.Singbox, ECoreType.Mihomo, ECoreType.Xray]),
                ([new MASQUEServer()],
                    [ECoreType.Xray, ECoreType.Xray, ECoreType.Xray, ECoreType.Xray, ECoreType.Xray]),
                ([new TUICServer(), new AnytlsServer(), new SnellServer()],
                    [ECoreType.Singbox, ECoreType.Singbox, ECoreType.Singbox, ECoreType.Mihomo, ECoreType.Singbox]),
                ([new NaiveServer(), new OpenVPNServer(), new OpenConnectServer()],
                    [ECoreType.Singbox, ECoreType.Singbox, ECoreType.Singbox, ECoreType.Singbox, ECoreType.Singbox]),
                ([new ShadowsocksRServer(), new MihomoServer()],
                    [ECoreType.Mihomo, ECoreType.Mihomo, ECoreType.Mihomo, ECoreType.Mihomo, ECoreType.Mihomo])
            };
            foreach (var (servers, expected) in groups)
            foreach (var server in servers)
            for (var index = 0; index < defaults.Length; index++)
            {
                settings.DefaultCore = defaults[index];
                Check(CoreCapabilities.Resolve(server) == expected[index],
                    $"Auto {server.ConfigType} resolves to {expected[index]} with global default {defaults[index]}.");
                Check(server.Core == ECoreType.Auto && settings.DefaultCore == defaults[index],
                    "Resolving a core never rewrites the stored node or global preference.");
            }

            Check(!CoreCapabilities.Supports(EConfigType.OpenVPN, ECoreType.Mihomo) &&
                  CoreCapabilities.AvailableCores(EConfigType.OpenVPN).SequenceEqual(new[] { ECoreType.Auto, ECoreType.Singbox }),
                "OpenVPN stays sing-box-only because its editor cannot provide Mihomo's required CA certificate.");

            foreach (var (preferred, server, core) in new (ECoreType, Server, ECoreType)[]
            {
                (ECoreType.Singbox, new HttpServer(), ECoreType.Xray),
                (ECoreType.Xray, new HttpServer(), ECoreType.Singbox),
                (ECoreType.Mihomo, new WireGuardServer(), ECoreType.Singbox),
                (ECoreType.Singbox, new MASQUEServer(), ECoreType.Xray),
                (ECoreType.Xray, new TUICServer(), ECoreType.Singbox),
                (ECoreType.Xray, new ShadowsocksRServer(), ECoreType.Mihomo)
            })
            {
                settings.DefaultCore = preferred;
                server.Core = core;
                Check(CoreCapabilities.Resolve(server) == core && server.Core == core,
                    $"Explicit {core} overrides global {preferred} for {server.ConfigType}.");
            }
            foreach (var (preferred, server, core) in new (ECoreType, Server, ECoreType)[]
            {
                (ECoreType.Singbox, new NaiveServer(), ECoreType.Xray),
                (ECoreType.Xray, new MASQUEServer(), ECoreType.Singbox),
                (ECoreType.Xray, new MASQUEServer(), ECoreType.Mihomo),
                (ECoreType.Singbox, new OpenVPNServer(), ECoreType.Mihomo),
                (ECoreType.Mihomo, new ShadowsocksRServer(), ECoreType.Xray),
                (ECoreType.Singbox, new HttpServer(), (ECoreType)987)
            })
            {
                settings.DefaultCore = preferred;
                server.Core = core;
                var error = await ExpectMessage(() => Task.FromResult(CoreCapabilities.Resolve(server)));
                Check(error.Message.Contains(server.ConfigType.ToString(), StringComparison.Ordinal) && server.Core == core,
                    $"Unsupported explicit {core} is rejected for {server.ConfigType} despite compatible global {preferred}.");
            }
        }
        finally { Global.Settings = previous; }
    }

    private static Task TestDraftIsolation()
    {
        var live = SeedSettings();
        live.DefaultCore = ECoreType.Xray;
        var before = Snapshot(live);
        using var form = new SettingForm(null!);
        ShowOffscreen(form);
        var draft = Field<Setting>(form, "_settings");
        Check(!ReferenceEquals(live, draft), "The settings form owns a private Setting.");
        var coreCombo = Find<ComboBox>(form, "DefaultCoreComboBox");
        Check(coreCombo.DropDownStyle == ComboBoxStyle.DropDownList
            && coreCombo.Items.Cast<object>().Select(CoreChoice).OrderBy(core => core).SequenceEqual(Enum.GetValues<ECoreType>()),
            "Default core offers each ECoreType exactly once in a non-editable combo.");
        Check(CoreChoice(coreCombo.SelectedItem) == ECoreType.Xray && draft.DefaultCore == live.DefaultCore,
            "Default core initializes from the current preference in the private draft.");
        Check(!ReferenceEquals(live.TUNTAP, draft.TUNTAP) && !ReferenceEquals(live.TUNTAP.BypassIPs, draft.TUNTAP.BypassIPs), "TUN settings and bypass lists are deep copied.");
        Check(!ReferenceEquals(live.V2RayConfig.Advanced.Dial, draft.V2RayConfig.Advanced.Dial), "Nested advanced JSON is deep copied.");
        Check(draft.Server.Count == 0 && draft.Subscription.Count == 0 && draft.Profiles.Count == 0
            && !ReferenceEquals(live.Server, draft.Server) && !ReferenceEquals(live.Subscription, draft.Subscription)
            && !ReferenceEquals(live.Profiles, draft.Profiles), "The preferences draft excludes live collections and owns independent empty lists.");
        Check(typeof(SettingForm).GetField("_xrayOptions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form) == null
            && typeof(SettingForm).GetField("_singboxOptions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form) == null,
            "Opening general settings does not construct either advanced core editor.");
        draft.V2RayConfig.Advanced.Dial!["tcpNoDelay"] = false;
        draft.TUNTAP.BypassIPs.Add("198.51.100.0/24");
        draft.Server.Add(new HttpServer { Address = "198.51.100.2", Port = 443 });
        Find<TextBox>(form, "Socks5PortTextBox").Text = "31001";
        Find<CheckBox>(form, "AllowDevicesCheckBox").Checked = true;
        ((CoreOptionsEditor)Invoke(form, "EnsureCoreOptions", ECoreType.Singbox)!).SetOptions(new CoreProfileOptions { Dial = new JsonObject { ["tcp_fast_open"] = false } });
        SelectDefaultCore(form, ECoreType.Singbox);
        Invoke(form, "SaveBinds");
        Check(draft.DefaultCore == ECoreType.Singbox && live.DefaultCore == ECoreType.Xray
            && CoreCapabilities.Resolve(live.Server[0]) == ECoreType.Xray,
            "Changing and binding the default core affects only the draft until a successful save.");
        form.Close();
        Check(ReferenceEquals(Global.Settings, live) && Snapshot(live) == before, "Closing after nested and UI edits leaves live settings byte-for-byte unchanged.");
        Check(!File.Exists(Configuration.FileFullName), "Cancel never writes settings.");

        live.DefaultCore = (ECoreType)987;
        var unknownBefore = Snapshot(live);
        using var unknownForm = new SettingForm(null!);
        ShowOffscreen(unknownForm);
        var unknownDraft = Field<Setting>(unknownForm, "_settings");
        Check(CoreChoice(Find<ComboBox>(unknownForm, "DefaultCoreComboBox").SelectedItem) == ECoreType.Auto
            && unknownDraft.DefaultCore == (ECoreType)987,
            "An unknown preference displays Auto without normalizing the draft just by opening Settings.");
        Invoke(unknownForm, "SaveBinds");
        Check(unknownDraft.DefaultCore == ECoreType.Auto && live.DefaultCore == (ECoreType)987,
            "Saving bindings normalizes an unknown default only in the private draft.");
        unknownForm.Close();
        Check(ReferenceEquals(Global.Settings, live) && Snapshot(live) == unknownBefore && !File.Exists(Configuration.FileFullName),
            "Canceling after unknown-default normalization preserves the original settings and writes nothing.");
        return Task.CompletedTask;
    }

    private static Task TestLazySettingsOptions()
    {
        var live = SeedSettings();
        var before = Snapshot(live);
        using (var form = new SettingForm(null!))
        {
            ShowOffscreen(form);
            var draft = Field<Setting>(form, "_settings");
            var xray = (CoreProfileOptions)Invoke(form, "ReadCoreOptions", ECoreType.Xray)!;
            var singbox = (CoreProfileOptions)Invoke(form, "ReadCoreOptions", ECoreType.Singbox)!;
            Check(xray.Dial!["tcpNoDelay"]!.GetValue<bool>() && singbox.Dial!["tcp_fast_open"]!.GetValue<bool>(),
                "Unopened core pages preserve valid imported options during validation.");
            Check(!ReferenceEquals(xray.Dial, draft.V2RayConfig.Advanced.Dial)
                && !ReferenceEquals(singbox.Dial, draft.SingboxConfig.Advanced.Dial),
                "Reading unopened options returns independent JSON trees.");
            Check(typeof(SettingForm).GetField("_xrayOptions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form) == null
                && typeof(SettingForm).GetField("_singboxOptions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form) == null,
                "Successful unopened validation does not construct core editor controls.");
            draft.V2RayConfig.Advanced.Root = new JsonObject { ["outbounds"] = new JsonArray() };
            CoreOptionsValidationException? error = null;
            try { Invoke(form, "ReadCoreOptions", ECoreType.Xray); }
            catch (TargetInvocationException exception) when (exception.InnerException is CoreOptionsValidationException caught)
            {
                error = caught;
            }
            Check(error != null, "Invalid imported options fail validation even when their page was never visited.");
            var editor = Field<CoreOptionsEditor>(form, "_xrayOptions");
            Check(Find<TabControl>(form, "TabControl").SelectedTab!.Name == "CoreTabPage"
                && Find<TabControl>(form, "CoreTabControl").SelectedTab!.Name == "XrayTabPage"
                && Find<TextBox>(editor, "RootJsonTextBox").Text.Contains("outbounds", StringComparison.Ordinal),
                "An invalid unopened core page is constructed and revealed with its imported content intact.");
            Check(typeof(SettingForm).GetField("_singboxOptions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form) == null,
                "Revealing one invalid core does not construct the other core editor.");
            Check(Snapshot(live) == before && !File.Exists(Configuration.FileFullName),
                "Unopened validation and error navigation never publish or persist preferences.");
            form.Close();
        }

        live = SeedSettings();
        live.V2RayConfig.GrpcItem.HealthCheckTimeout = -1;
        before = Snapshot(live);
        using (var form = new SettingForm(null!))
        {
            ShowOffscreen(form);
            Invoke(form, "ControlButton_Click", form, EventArgs.Empty);
            Check(Find<TabControl>(form, "TabControl").SelectedTab!.Name == "CoreTabPage"
                && Find<TabControl>(form, "CoreTabControl").SelectedTab!.Name == "XrayTabPage",
                "Invalid unopened core defaults also navigate to their lazy editor before saving.");
            Check(Find<TextBox>(form, "XrayGrpcHealthCheckTimeoutTextBox").Text == "-1"
                && Snapshot(live) == before && !File.Exists(Configuration.FileFullName),
                "Invalid legacy defaults remain editable and cannot be silently saved from an unopened page.");
            form.Close();
        }
        return Task.CompletedTask;
    }

    private static Task TestFailedValidation()
    {
        var live = SeedSettings();
        var before = Snapshot(live);
        using var form = new SettingForm(null!);
        ShowOffscreen(form);
        CheckRootSettingsTabs(form);
        var draft = Field<Setting>(form, "_settings");
        var draftBefore = Snapshot(draft);
        var rootTabs = Find<TabControl>(form, "TabControl");
        var coreTabs = Find<TabControl>(form, "CoreTabControl");
        var port = Find<TextBox>(form, "Socks5PortTextBox");
        SelectDefaultCore(form, ECoreType.Singbox);
        port.Text = "65536";
        Invoke(form, "ControlButton_Click", form, EventArgs.Empty);
        Check(ReferenceEquals(Global.Settings, live) && Snapshot(live) == before, "Basic validation failure never publishes UI edits.");
        Check(rootTabs.SelectedTab!.Name == "NetworkTabPage", "Basic validation selects the failing network category.");
        Check(!form.IsDisposed && Find<Button>(form, "ControlButton").Enabled, "Basic failure leaves the dialog editable.");
        port.Text = "31001";
        var basicFailures = (List<Control>)Invoke(form, "GetInvalidateValueControls")!;
        Check(basicFailures.Count == 0, "Corrected basic settings validate: " + string.Join(", ", basicFailures.Select(control => control.Name + "=" + control.Text)));

        // The second core is deliberately not selected when its collapsed JSON field fails.
        var xray = (CoreOptionsEditor)Invoke(form, "EnsureCoreOptions", ECoreType.Xray)!;
        var xrayRoot = Find<TextBox>(xray, "RootJsonTextBox");
        xrayRoot.Text = "{\"outbounds\":[]}";
        Invoke(form, "ControlButton_Click", form, EventArgs.Empty);
        Check(rootTabs.SelectedTab!.Name == "CoreTabPage" && coreTabs.SelectedTab!.Name == "XrayTabPage",
            "Xray validation navigates through the core category to the failing core.");
        Check(Field<Label>(xray, "_error").Text.Contains("Root.outbounds", StringComparison.Ordinal), "The rejected Xray field is identified in the editor.");
        Check(xrayRoot.Text == "{\"outbounds\":[]}", "Switching categories preserves the invalid Xray JSON draft.");
        Check(Snapshot(live) == before && ReferenceEquals(Global.Settings, live), "Advanced failure never publishes the draft.");

        var xrayDial = Find<TextBox>(xray, "DialJsonTextBox");
        xrayDial.Text = "{\"tcpNoDelay\":true}";
        rootTabs.SelectedTab = Find<TabPage>(form, "GeneralTabPage");
        rootTabs.SelectedTab = Find<TabPage>(form, "CoreTabPage");
        coreTabs.SelectedTab = Find<TabPage>(form, "SingboxTabPage");
        coreTabs.SelectedTab = Find<TabPage>(form, "XrayTabPage");
        Check(xrayDial.Text == "{\"tcpNoDelay\":true}", "Switching root and core tabs preserves Xray JSON edits.");
        Check(Snapshot(draft) == draftBefore, "Page switching and validation do not bind into the private settings draft.");

        xrayRoot.Text = "";
        rootTabs.SelectedTab = Find<TabPage>(form, "CoreTabPage");
        coreTabs.SelectedTab = Find<TabPage>(form, "SingboxTabPage");
        var singbox = Field<CoreOptionsEditor>(form, "_singboxOptions");
        var singboxDns = Find<TextBox>(singbox, "DnsJsonTextBox");
        var singboxDnsSection = SectionForGroup(singbox, "Dns");
        SetSectionExpanded(Find<Control>(singbox, "DnsSettingsSection"), true);
        CollapseSection(singboxDnsSection);
        singboxDns.Text = "{";
        rootTabs.SelectedTab = Find<TabPage>(form, "GeneralTabPage");
        Invoke(form, "ControlButton_Click", form, EventArgs.Empty);
        Check(rootTabs.SelectedTab!.Name == "CoreTabPage" && coreTabs.SelectedTab!.Name == "SingboxTabPage",
            "Validation in the unselected sing-box core opens both containing tab levels.");
        Check(Field<Label>(singbox, "_error").Text.Contains("Dns", StringComparison.Ordinal),
            "The rejected sing-box native group is identified in the editor.");
        Check(singboxDns.Text == "{", "Navigation to a collapsed sing-box group preserves its JSON text.");
        Check(SectionExpanded(singboxDnsSection) && singboxDns.Visible,
            "Validation expands the collapsed section and makes the invalid sing-box JSON visible.");
        Check(Snapshot(live) == before && ReferenceEquals(Global.Settings, live) && Snapshot(draft) == draftBefore,
            "Retry with a different invalid core leaves both live settings and the private draft unchanged.");
        Check(!File.Exists(Configuration.FileFullName), "Validation failures never start persistence.");
        form.Close();
        return Task.CompletedTask;
    }

    private static Task TestSettingsBindings()
    {
        var live = SeedSettings();
        live.DefaultCore = ECoreType.Mihomo;
        var before = Snapshot(live);
        using var form = new SettingForm(null!);
        ShowOffscreen(form);
        CheckRootSettingsTabs(form);
        var xrayEditor = (CoreOptionsEditor)Invoke(form, "EnsureCoreOptions", ECoreType.Xray)!;
        var singboxEditor = (CoreOptionsEditor)Invoke(form, "EnsureCoreOptions", ECoreType.Singbox)!;
        Check(NearestTabPage(Find<ComboBox>(form, "DefaultCoreComboBox"))?.Name == "CoreTabPage",
            "Default core selection is part of the shared core settings category.");
        Check(NearestTabPage(Find<CheckBox>(form, "UseMuxCheckBox"))?.Name == "CoreTabPage"
            && NearestTabPage(Find<TextBox>(form, "HysteriaHopIntervalTextBox"))?.Name == "CoreTabPage",
            "Shared Mux and Hysteria defaults live outside both core-specific children.");
        Check(NearestTabPage(Find<TextBox>(xrayEditor, "XrayMuxConcurrencyTextBox"))?.Name == "XrayTabPage"
            && NearestTabPage(Find<TextBox>(xrayEditor, "XrayGrpcHealthCheckTimeoutTextBox"))?.Name == "XrayTabPage"
            && NearestTabPage(Find<ComboBox>(xrayEditor, "XrayMuxUdp443ComboBox"))?.Name == "XrayTabPage",
            "Xray Mux/XUDP and gRPC defaults are placed in the Xray child.");
        Check(NearestTabPage(Find<TextBox>(singboxEditor, "SingboxMuxMaxConnectionsTextBox"))?.Name == "SingboxTabPage",
            "Sing-box Mux defaults are placed in the sing-box child.");
        Check(NearestTabPage(Find<CheckBox>(form, "GameProcessBoostCheckBox"))?.Name == "GeneralTabPage",
            "The process-boost setting remains in the general performance category.");
        Check(NearestTabPage(Find<CheckBox>(form, "TLSAllowInsecureCheckBox"))?.Name == "SingboxTabPage"
            && NearestTabPage(Find<CheckBox>(form, "EnableFragmentBox"))?.Name == "SingboxTabPage",
            "TLS fragment and allow-insecure defaults are located under sing-box.");
        Check(NearestTabPage(Find<ComboBox>(xrayEditor, "TlsfingerprintField"))?.Name == "XrayTabPage",
            "The Xray fingerprint default remains in its native TLS group.");
        Check(Descendants(form).OfType<TabControl>().Count() == 2
            && Descendants(xrayEditor).OfType<TabControl>().Count() == 0
            && Descendants(singboxEditor).OfType<TabControl>().Count() == 0,
            "Settings has only the root/core tab levels; section-based editors add no third level.");
        Check(new[] { "congestionCheckBox", "readBufferSizeTextBox", "writeBufferSizeTextBox" }
            .All(name => !Descendants(form).Any(control => control.Name == name)),
            "Removed KCP congestion and buffer controls are absent.");
        SelectDefaultCore(form, ECoreType.Auto);
        Find<TextBox>(form, "XrayMuxConcurrencyTextBox").Text = "";
        Find<TextBox>(form, "XrayMuxXudpConcurrencyTextBox").Text = "-1";
        Find<ComboBox>(form, "XrayMuxUdp443ComboBox").SelectedItem = "reject";
        Find<TextBox>(form, "XrayGrpcIdleTimeoutTextBox").Text = "";
        Find<TextBox>(form, "XrayGrpcHealthCheckTimeoutTextBox").Text = "15";
        Find<TextBox>(form, "XrayGrpcInitialWindowTextBox").Text = "0";
        Find<CheckBox>(form, "XrayGrpcPermitCheckBox").CheckState = CheckState.Indeterminate;
        Find<TextBox>(form, "SingboxMuxMaxConnectionsTextBox").Text = "0";
        Find<CheckBox>(form, "SingboxMuxPaddingCheckBox").CheckState = CheckState.Unchecked;
        var mihomoLog = Find<ComboBox>(form, "MihomoLogLevelComboBox");
        mihomoLog.SelectedItem = mihomoLog.Items.Cast<object>().Single(item => mihomoLog.GetItemText(item) == "debug");
        Find<CheckBox>(form, "MihomoIpv6CheckBox").Checked = false;
        Find<CheckBox>(form, "GameProcessBoostCheckBox").Checked = true;
        var hop = Find<TextBox>(form, "HysteriaHopIntervalTextBox");
        hop.Text = "4";
        Check(((List<Control>)Invoke(form, "GetInvalidateValueControls")!).Contains(hop), "Hysteria hop interval rejects values below five seconds.");
        hop.Text = "5";
        Find<CheckBox>(form, "EnableIPv6CheckBox").Checked = true;
        Find<TextBox>(form, "TUNTAPIPv6AddressTextBox").Text = "2001:db8::2";
        Find<TextBox>(form, "TUNTAPIPv6GatewayTextBox").Text = "2001:db8::1";
        var prefix = Find<TextBox>(form, "TUNTAPIPv6PrefixTextBox");
        foreach (var invalid in new[] { "0", "129" })
        {
            prefix.Text = invalid;
            Check(((List<Control>)Invoke(form, "GetInvalidateValueControls")!).Contains(prefix), "Enabled IPv6 prefix accepts only 1..128.");
        }
        prefix.Text = "64";
        Check(((List<Control>)Invoke(form, "GetInvalidateValueControls")!).Count == 0, "All edited settings validate before binding save.");
        Invoke(form, "SaveBinds");
        var draft = Field<Setting>(form, "_settings");
        Check(draft.V2RayConfig.Mux4RayItem.Concurrency == null
            && draft.V2RayConfig.Mux4RayItem.XudpConcurrency == -1
            && draft.V2RayConfig.Mux4RayItem.XudpProxyUDP443 == "reject",
            "Xray Mux and UDP 443 defaults save null, -1 and the selected action distinctly.");
        Check(draft.V2RayConfig.GrpcItem.IdleTimeout == null && draft.V2RayConfig.GrpcItem.HealthCheckTimeout == 15
            && draft.V2RayConfig.GrpcItem.InitialWindowsSize == 0 && draft.V2RayConfig.GrpcItem.PermitWithoutStream == null, "New gRPC fields preserve nullable defaults.");
        Check(draft.SingboxConfig.Mux4SboxItem.MaxConnections == 0 && draft.SingboxConfig.Mux4SboxItem.Padding == false, "Sing-box Mux fields bind to its own draft group.");
        Check(draft.MihomoLogLevel == "debug" && !draft.MihomoIpv6 && live.MihomoLogLevel == "info" && live.MihomoIpv6,
            "Mihomo fields bind to the private preferences draft.");
        Check(draft.HysteriaItem.HopInterval == 5 && draft.TUNTAP.EnableIPv6 && draft.TUNTAP.IPv6PrefixLength == 64
            && draft.GameProcessBoost, "Hysteria, IPv6 and process-boost controls bind their draft models.");
        Check(draft.DefaultCore == ECoreType.Auto && live.DefaultCore == ECoreType.Mihomo,
            "Selecting Auto clears a concrete default in the draft without changing the live preference.");
        Check(Snapshot(live) == before, "Saving form bindings alone does not mutate live settings.");
        form.Close();
        return Task.CompletedTask;
    }

    private static Task TestCoreEditorContracts()
    {
        string[] groups = { "Tls", "Dial", "Transport", "Multiplex", "Dns", "Quic", "FinalMask", "Outbound", "Endpoint", "Root", "AdditionalOptions" };
        foreach (var core in new[] { ECoreType.Xray, ECoreType.Singbox })
        {
            using var nodeEditor = new CoreOptionsEditor(core, new CoreProfileOptions());
            Check(Descendants(nodeEditor).OfType<TabControl>().Single().TabPages.Count == 11,
                "The original node editor retains all eleven native option tabs for " + core + ".");
            foreach (var group in groups)
            {
                var json = Find<TextBox>(nodeEditor, group + "JsonTextBox");
                Check(json.Multiline && json.AcceptsReturn,
                    "The node editor retains usable native JSON field " + group + "JsonTextBox.");
            }

            using var settingsEditor = new CoreOptionsEditor(core, new CoreProfileOptions(), true);
            Check(Descendants(settingsEditor).OfType<TabControl>().Count() == 0,
                "The settings editor uses sections rather than adding a third tab layer for " + core + ".");
            var tlsSection = SectionForGroup(settingsEditor, "Tls");
            var sectionContent = Find<Panel>(tlsSection, "Content");
            var tlsHeader = Find<Button>(tlsSection, "HeaderButton");
            Check(tlsHeader.CanSelect && tlsHeader.TabStop && tlsHeader.AccessibleRole == AccessibleRole.PushButton
                && sectionContent.AutoSize && sectionContent.AutoSizeMode == AutoSizeMode.GrowAndShrink,
                "Native core groups use a button header and auto-sized content for " + core + ".");
            foreach (var group in groups)
            {
                var json = Find<TextBox>(settingsEditor, group + "JsonTextBox");
                Check(json.Multiline && json.AcceptsReturn,
                    "The section editor preserves a usable native JSON field named " + group + "JsonTextBox.");
            }
            Check(!Find<Control>(settingsEditor, "AdditionalOptionsSectionGroup").Visible,
                "Empty imported compatibility options stay hidden for " + core + ".");
        }

        using (var xray = new CoreOptionsEditor(ECoreType.Xray, new CoreProfileOptions(), true))
        {
            var emptyEndpoint = Find<Control>(xray, "EndpointSectionGroup");
            Check(!emptyEndpoint.Visible, "An empty unsupported Xray Endpoint group stays hidden.");
            using var importedDocument = JsonDocument.Parse("{\"preserved\":true}");
            var imported = new CoreProfileOptions
            {
                AdditionalOptions = new Dictionary<string, JsonElement>
                {
                    ["UnrecognizedGroup"] = importedDocument.RootElement.Clone()
                }
            };
            xray.SetOptions(imported);
            SetSectionExpanded(Find<Control>(xray, "ExpertCompatibilitySettingsSection"), true);
            var importedText = Find<TextBox>(xray, "AdditionalOptionsJsonTextBox");
            var importedGroup = Find<Control>(xray, "AdditionalOptionsSectionGroup");
            Check(importedGroup.Visible && importedText.Text.Contains("UnrecognizedGroup", StringComparison.Ordinal),
                "Nonempty imported compatibility content remains visible and accessible.");
            CoreOptionsValidationException? error = null;
            try { xray.ReadOptions(); }
            catch (CoreOptionsValidationException caught) { error = caught; }
            Check(error?.Errors.Any(field => field.Group == "AdditionalOptions") == true,
                "Unrecognized imported content remains subject to validation.");
            Check(importedText.Text.Contains("UnrecognizedGroup", StringComparison.Ordinal),
                "Validation preserves imported content for review and recovery.");
            Check(SectionExpanded(SectionForGroup(xray, "AdditionalOptions")) && importedText.Visible,
                "Validation reveals the imported-content JSON section and its editor.");
        }

        using (var xrayUnsupported = new CoreOptionsEditor(ECoreType.Xray, new CoreProfileOptions(), true))
        {
            var options = new CoreProfileOptions { Endpoint = new JsonObject { ["type"] = "wireguard" } };
            xrayUnsupported.SetOptions(options);
            var group = Find<Control>(xrayUnsupported, "EndpointSectionGroup");
            var json = Find<TextBox>(xrayUnsupported, "EndpointJsonTextBox");
            Check(group.Visible && json.Text.Contains("wireguard", StringComparison.Ordinal),
                "A nonempty imported unsupported Xray Endpoint remains accessible.");
            CoreOptionsValidationException? error = null;
            try { xrayUnsupported.ReadOptions(); }
            catch (CoreOptionsValidationException caught) { error = caught; }
            Check(error != null && json.Text.Contains("wireguard", StringComparison.Ordinal),
                "Unsupported Xray Endpoint validation does not discard imported JSON.");
        }

        using (var singbox = new CoreOptionsEditor(ECoreType.Singbox, new CoreProfileOptions(), true))
        {
            Check(!Find<Control>(singbox, "FinalMaskSectionGroup").Visible,
                "An empty unsupported sing-box FinalMask group stays hidden.");
            singbox.SetOptions(new CoreProfileOptions { FinalMask = new JsonObject { ["tcp"] = new JsonArray() } });
            var json = Find<TextBox>(singbox, "FinalMaskJsonTextBox");
            Check(Find<Control>(singbox, "FinalMaskSectionGroup").Visible && json.Text.Contains("tcp", StringComparison.Ordinal),
                "A nonempty imported unsupported sing-box FinalMask remains accessible.");
            CoreOptionsValidationException? error = null;
            try { singbox.ReadOptions(); }
            catch (CoreOptionsValidationException caught) { error = caught; }
            Check(error != null && json.Text.Contains("tcp", StringComparison.Ordinal),
                "Unsupported sing-box FinalMask validation does not discard imported JSON.");
        }
        return Task.CompletedTask;
    }

    private static Task TestSectionKeyboardTraversal()
    {
        SeedSettings();
        using var form = new SettingForm(null!);
        ShowOffscreen(form);
        var xray = (CoreOptionsEditor)Invoke(form, "EnsureCoreOptions", ECoreType.Xray)!;
        Find<TabControl>(form, "TabControl").SelectedTab = Find<TabPage>(form, "CoreTabPage");
        Find<TabControl>(form, "CoreTabControl").SelectedTab = Find<TabPage>(form, "XrayTabPage");
        var section = SectionForGroup(xray, "Tls");
        var header = SectionHeader(section);
        SetSectionExpanded(section, true);
        ScrollIntoView(header);
        Check(header.Focus(), "The native section header can receive keyboard focus.");
        Check(form.SelectNextControl(header, true, true, true, false)
            && Find<TextBox>(xray, "TlsserverNameField").Focused,
            "Moving forward from an expanded section header reaches its first editable field.");
        header.Focus();
        header.PerformClick();
        Check(!SectionExpanded(section), "Keyboard-activatable section buttons collapse their content.");
        Check(form.SelectNextControl(header, true, true, true, false)
            && !Find<Panel>(section, "Content").ContainsFocus,
            "Moving forward from a collapsed section skips its hidden fields.");
        form.Close();
        return Task.CompletedTask;
    }

    private static Task TestCustomDnsDraft()
    {
        foreach (var initiallyCustom in new[] { false, true })
        {
            var live = SeedSettings();
            live.TUNTAP.UseCustomDNS = initiallyCustom;
            live.TUNTAP.DNS = "192.0.2.90";
            var before = Snapshot(live);
            using var form = new SettingForm(null!);
            ShowOffscreen(form);
            var draft = Field<Setting>(form, "_settings");
            var custom = Find<CheckBox>(form, "UseCustomDNSCheckBox");
            var dns = Find<TextBox>(form, "TUNTAPDNSTextBox");
            Check(draft.TUNTAP.DNS == "192.0.2.90", "Opening Settings preserves the stored custom DNS address.");
            custom.Checked = true;
            Check(!dns.ReadOnly && dns.Text == "192.0.2.90", "Enabling custom DNS restores the stored address.");
            foreach (var text in new[] { "198.51.100.53", "pending DNS edit", "" })
            {
                dns.Text = text;
                custom.Checked = false;
                Check(dns.ReadOnly && dns.Text == "AioDNS", "Automatic DNS displays its read-only placeholder.");
                Invoke(form, "TUNTAPUseCustomDNSCheckBox_CheckedChanged", null!, null!);
                custom.Checked = true;
                Check(!dns.ReadOnly && dns.Text == text, "Toggling DNS preserves valid, incomplete, and empty drafts exactly.");
            }
            dns.Text = "203.0.113.53";
            custom.Checked = false;
            Invoke(form, "SaveBinds");
            Check(!draft.TUNTAP.UseCustomDNS && draft.TUNTAP.DNS == "203.0.113.53",
                "Binding automatic DNS keeps the last custom draft and never saves the placeholder.");
            form.Close();
            Check(Snapshot(live) == before && !File.Exists(Configuration.FileFullName),
                "DNS toggle and binding edits remain private when Settings is canceled.");
        }
        return Task.CompletedTask;
    }

    private static Task TestOutboundDnsChips()
    {
        var live = SeedSettings();
        using var form = new SettingForm(null!);
        ShowOffscreen(form);
        Find<TabControl>(form, "TabControl").SelectedTab = Find<TabPage>(form, "NetworkTabPage");
        Application.DoEvents();
        var draft = Field<Setting>(form, "_settings");
        var chips = Find<ValueChipInput>(form, "OutboundDNSChipInput");
        var bootstrap = Find<ValueChipInput>(form, "DnsBootstrapChipInput");
        Check(chips.Values.SequenceEqual(live.OutboundDNSs) && draft.OutboundDNS == live.OutboundDNSs[0],
            "The DNS chip editor shows the stored server list.");
        Check(bootstrap.Values.SequenceEqual(live.DnsBootstrapServers),
            "The bootstrap chip editor shows the stored bootstrap list.");
        chips.Text = "198.51.100.53, 203.0.113.53";
        bootstrap.SetValues(new[] { "119.29.29.29" });
        Invoke(form, "SaveBinds");
        Check(draft.OutboundDNSs.SequenceEqual(new[] { "198.51.100.53", "203.0.113.53" }) && draft.OutboundDNS == "198.51.100.53",
            "Editing chips updates the draft DNS list and its first-entry compatibility field.");
        Check(draft.DnsBootstrapServers.SequenceEqual(new[] { "119.29.29.29" }),
            "Bootstrap chips save to the draft list.");
        form.Close();
        Check(live.OutboundDNSs.SequenceEqual(new[] { "192.0.2.53" }) && live.OutboundDNS == "192.0.2.53",
            "DNS draft editing never changes the live list.");
        return Task.CompletedTask;
    }

    private static Task TestDnsOverride()
    {
        var live = SeedSettings();
        Check(!new Setting().DnsOverride && !live.DnsOverride, "The DNS override is off by default.");
        var legacy = JsonNode.Parse(Snapshot(live))!.AsObject();
        legacy.Remove(nameof(Setting.DnsOverride));
        var options = SettingsJsonOptions();
        Check(!JsonSerializer.Deserialize<Setting>(legacy.ToJsonString(), options)!.DnsOverride,
            "Settings saved before the override existed load as off.");
        live.DnsOverride = true;
        var roundTrip = JsonSerializer.Deserialize<Setting>(Snapshot(live), options)!;
        Check(roundTrip.DnsOverride && roundTrip.DeepCopy().DnsOverride, "The override survives saving and copying.");
        live.DnsOverride = false;

        var node = new MihomoServer
        {
            Proxy = JsonNode.Parse("""{"name":"imported","type":"ss","server":"imported.invalid","port":443,"cipher":"aes-128-gcm","password":"fixture"}""")!.AsObject(),
            SubscriptionDns = "223.5.5.5"
        };
        live.Server.Add(node);
        Check(node.EffectiveDns == "223.5.5.5", "The subscription DNS applies while the override is off.");

        using var form = new SettingForm(null!);
        ShowOffscreen(form);
        Find<TabControl>(form, "TabControl").SelectedTab = Find<TabPage>(form, "NetworkTabPage");
        Application.DoEvents();
        var checkbox = Find<CheckBox>(form, "DnsOverrideCheckBox");
        Check(!checkbox.Checked, "The override checkbox reflects the live preference.");
        Check(NearestTabPage(checkbox)?.Name == "NetworkTabPage" && ReferenceEquals(checkbox.Parent, Find<CheckBox>(form, "UseOutboundDNSCheckBox").Parent),
            "The override sits in the DNS section of the network page.");
        checkbox.Checked = true;
        Invoke(form, "SaveBinds");
        Check(Field<Setting>(form, "_settings").DnsOverride && !live.DnsOverride && node.EffectiveDns == "223.5.5.5",
            "The override binds to the private draft without changing live settings or the node's effective DNS.");
        form.Close();
        live.DnsOverride = true;
        Check(node.EffectiveDns == null, "Enabling the override ignores the subscription DNS.");
        return Task.CompletedTask;
    }

    private static Task TestStunParser()
    {
        var parser = typeof(SettingForm).GetMethod("TryParseStunEndpoint", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var (text, host, port) in new[]
        {
            ("[2001:db8::1]:5349", "2001:db8::1", 5349), ("[::1]:65535", "::1", 65535),
            ("[2001:db8::1]", "2001:db8::1", 3478), ("2001:db8::1", "2001:db8::1", 3478),
            ("192.0.2.1:1234", "192.0.2.1", 1234), ("stun.example.invalid", "stun.example.invalid", 3478),
            ("  stun.example.invalid:5349  ", "stun.example.invalid", 5349)
        })
        {
            object?[] values = [text, null, 0];
            Check((bool)parser.Invoke(null, values)! && (string)values[1]! == host && (int)values[2]! == port,
                "STUN parser preserves valid host and explicit/default port: " + text);
        }
        foreach (var text in new[] { "", " ", "[2001:db8::1]:0", "[2001:db8::1]:65536", "host:-1", "user@host:3478", "host:3478/path", "host?query", "host#fragment", "[2001:db8::1" })
        {
            object?[] values = [text, null, 0];
            Check(!(bool)parser.Invoke(null, values)!, "STUN parser rejects invalid endpoint syntax: " + text);
        }
        var live = SeedSettings();
        using var form = new SettingForm(null!);
        ShowOffscreen(form);
        Find<ComboBox>(form, "STUN_ServerComboBox").Text = "[2001:db8::5]:5349";
        Check(((List<Control>)Invoke(form, "GetInvalidateValueControls")!).Count == 0, "IPv6 STUN endpoint validates through the actual combo binding.");
        Invoke(form, "SaveBinds");
        var draft = Field<Setting>(form, "_settings");
        Check(draft.STUN_Server == "2001:db8::5" && draft.STUN_Server_Port == 5349, "IPv6 host and port save separately to the draft.");
        Check(live.STUN_Server != draft.STUN_Server, "STUN binding leaves live settings unchanged.");
        form.Close();
        return Task.CompletedTask;
    }


    private static Task TestBypassEditor()
    {
        var live = SeedSettings();
        var before = Snapshot(live);
        using var settings = new SettingForm(null!);
        ShowOffscreen(settings);
        var draft = Field<Setting>(settings, "_settings");
        using (var canceled = new GlobalBypassIPForm(draft.TUNTAP.BypassIPs))
        {
            ShowOffscreen(canceled);
            Find<TextBox>(canceled, "IPTextBox").Text = "198.51.100.7";
            Invoke(canceled, "AddButton_Click", canceled, EventArgs.Empty);
            canceled.Close();
            Check(draft.TUNTAP.BypassIPs.SequenceEqual(new[] { "192.0.2.0/24" }), "Canceling the child editor leaves even the parent draft unchanged.");
        }
        Exception? editorFailure = null;
        var seen = false;
        using var timer = new System.Windows.Forms.Timer { Interval = 25 };
        timer.Tick += (_, _) =>
        {
            var child = Application.OpenForms.OfType<GlobalBypassIPForm>().FirstOrDefault();
            if (child == null || seen) return;
            seen = true;
            child.StartPosition = FormStartPosition.Manual;
            child.Location = new Point(-24000, -24000);
            try
            {
                Check(ReferenceEquals(Field<List<string>>(child, "_bypassIPs"), draft.TUNTAP.BypassIPs), "The actual settings button supplies its draft bypass list to the modal editor.");
                Check(!Field<bool>(child, "_saveImmediately"), "The draft editor does not use immediate global persistence.");
                var list = Find<ListBox>(child, "IPListBox");
                list.SelectedIndex = 0;
                Invoke(child, "DeleteButton_Click", child, EventArgs.Empty);
                Find<TextBox>(child, "IPTextBox").Text = "198.51.100.7";
                Find<ComboBox>(child, "PrefixComboBox").SelectedItem = 24;
                Invoke(child, "AddButton_Click", child, EventArgs.Empty);
                Invoke(child, "ControlButton_Click", child, EventArgs.Empty);
            }
            catch (Exception ex) { editorFailure = ex; child.Close(); }
        };
        timer.Start();
        Invoke(settings, "GlobalBypassIPsButton_Click", settings, EventArgs.Empty);
        timer.Stop();
        if (editorFailure != null) throw editorFailure;
        Check(seen && draft.TUNTAP.BypassIPs.SequenceEqual(new[] { "198.51.100.7/24" }), "Saving the modal bypass editor changes only the supplied draft.");
        Check(Snapshot(live) == before && !File.Exists(Configuration.FileFullName), "The child save never changes global settings or writes a file.");
        settings.Close();
        Check(Snapshot(live) == before, "Canceling the parent discards the accepted child edits.");
        return Task.CompletedTask;
    }

    private static Task TestLayouts(bool render)
    {
        var failures = new List<string>();
        void Check(bool condition, string message)
        {
            _checks++;
            if (!condition) failures.Add(message);
        }

        var report = new List<object>();
        try
        {
            foreach (var language in new[] { "en-US", "zh-CN" })
            {
                i18N.Load(language);
                SeedSettings();
                using var form = new SettingForm(null!);
                ShowOffscreen(form);
                CheckRootSettingsTabs(form);
                var defaultSize = form.Size;
                var rootTabs = Find<TabControl>(form, "TabControl");
                var corePage = Find<TabPage>(form, "CoreTabPage");
                var coreTabs = Find<TabControl>(corePage, "CoreTabControl");
                var save = Find<Button>(form, "ControlButton");
                var cancel = Find<Button>(form, "CancelSettingsButton");

                var rootSectionNames = new[]
                {
                    "DisplaySettingsSection", "StartupSettingsSection", "DetectionSettingsSection",
                    "UpdateSettingsSection", "PerformanceSettingsSection", "LocalProxySettingsSection",
                    "DnsOverrideSettingsSection", "SmartDnsSettingsSection", "ProcessTrafficSettingsSection",
                    "ProcessDnsSettingsSection", "TunIpv4SettingsSection", "TunIpv6SettingsSection",
                    "TunDnsSettingsSection", "SharedCoreSettingsSection"
                };
                var expectedExpanded = new HashSet<string>(StringComparer.Ordinal)
                {
                    "DisplaySettingsSection", "StartupSettingsSection", "LocalProxySettingsSection",
                    "DnsOverrideSettingsSection", "ProcessTrafficSettingsSection"
                };
                var rootSections = Sections(form).Where(section => rootSectionNames.Contains(section.Name, StringComparer.Ordinal)).ToArray();
                Check(rootSections.Length == rootSectionNames.Length
                    && rootSections.Select(section => section.Name).ToHashSet(StringComparer.Ordinal).SetEquals(rootSectionNames),
                    $"Root settings groups retain their named categories in {language}.");
                foreach (var section in rootSections)
                {
                    var expected = expectedExpanded.Contains(section.Name);
                    Check(SectionExpanded(section) == expected,
                        $"Root section default expansion matches the settings UX in {language}: {section.Name}.");
                }
                var defaultSectionStates = Sections(form).ToDictionary(section => section, SectionExpanded);

                foreach (var (sizeName, size) in new[] { ("default", defaultSize), ("minimum", form.MinimumSize) })
                {
                    form.Size = size;
                    form.PerformLayout();
                    Application.DoEvents();
                    var formClient = form.RectangleToScreen(form.ClientRectangle);
                    Check(formClient.Contains(save.RectangleToScreen(save.ClientRectangle)),
                        $"Save remains fully visible at {language}/{sizeName} size.");
                    Check(formClient.Contains(cancel.RectangleToScreen(cancel.ClientRectangle)),
                        $"Cancel remains fully visible at {language}/{sizeName} size.");

                    foreach (TabPage page in rootTabs.TabPages)
                    {
                        rootTabs.SelectedTab = page;
                        IEnumerable<TabPage?> childPages = page == corePage
                            ? coreTabs.TabPages.Cast<TabPage?>() : new TabPage?[] { null };
                        foreach (var coreChild in childPages)
                        {
                            if (coreChild != null)
                                coreTabs.SelectedTab = coreChild;
                            var activePages = new List<Control> { page };
                            if (coreChild != null)
                                activePages.Add(coreChild);
                            page.PerformLayout();
                            form.PerformLayout();
                            form.Update();
                            Application.DoEvents();

                            var rootIndex = rootTabs.TabPages.IndexOf(page);
                            Check(rootTabs.ClientRectangle.Contains(rootTabs.GetTabRect(rootIndex)),
                                $"Root tab header is reachable at {language}/{sizeName}: {page.Name}.");
                            Check(page.Width > 0 && page.Height > 0,
                                $"Root category has usable content bounds at {language}/{sizeName}: {page.Name}.");
                            if (coreChild != null)
                            {
                                var coreIndex = coreTabs.TabPages.IndexOf(coreChild);
                                Check(coreTabs.ClientRectangle.Contains(coreTabs.GetTabRect(coreIndex)),
                                    $"Core child tab header is reachable at {language}/{sizeName}: {coreChild.Name}.");
                                Check(coreChild.Width > 0 && coreChild.Height > 0,
                                    $"Core child has usable content bounds at {language}/{sizeName}: {coreChild.Name}.");
                            }

                            // Restore only the page being captured; hidden cores retain their own drafts and UI state.
                            var activeSections = Sections(page).Where(section =>
                                NearestTabPage(section) == page || NearestTabPage(section) == coreChild).ToArray();
                            foreach (var section in activeSections)
                            {
                                defaultSectionStates.TryAdd(section, SectionExpanded(section));
                                SetSectionExpanded(section, defaultSectionStates[section]);
                            }
                            ResetScrollableRegions(new Control[] { form });
                            form.PerformLayout();
                            form.Update();
                            Application.DoEvents();
                            if (render)
                                SaveSettingsScreenshot(form, language, sizeName, page.Name, coreChild?.Name, "overview");

                            // Expand through the public state property to include auto-sized section content.
                            foreach (var section in activeSections)
                                SetSectionExpanded(section, true);
                            form.PerformLayout();
                            Application.DoEvents();

                            foreach (var section in activeSections.Where(section => section.Visible))
                            {
                                Check(section.Width <= section.Parent!.ClientSize.Width,
                                    $"Section fits its parent width at {language}/{sizeName}: {section.Name}.");
                                var header = SectionHeader(section);
                                ScrollIntoView(header);
                                Application.DoEvents();
                                Check(IsFullyInsideScrollViewport(header),
                                    $"Section header can be scrolled into view at {language}/{sizeName}: {section.Name}.");
                            }

                            var visibleControls = activePages.SelectMany(Descendants).Distinct()
                                .Where(control => control.Visible && control is Label or TextBoxBase or ComboBox or SearchableSelector or CheckBox)
                                .ToArray();
                            foreach (var control in visibleControls)
                            {
                                Check(control.Width > 0 && control.Height > 0,
                                    $"Setting label/input has nonempty bounds at {language}/{sizeName}: {control.Name}.");
                                if (control is TextBoxBase or ComboBox or SearchableSelector)
                                    Check(control.Width >= 70 && control.Height >= 20,
                                        $"Editable setting remains usable at {language}/{sizeName}: {control.Name}.");
                                if (control is CheckBox checkBox && checkBox.AutoSize)
                                    Check(checkBox.Width >= checkBox.GetPreferredSize(Size.Empty).Width,
                                        $"Checkbox caption fits at {language}/{sizeName}: {control.Name}.");
                                if (control.Parent != null && control.Parent is TableLayoutPanel table)
                                    Check(control.Left >= 0 && control.Right <= table.ClientSize.Width,
                                        $"Setting label/input fits its table width at {language}/{sizeName}: {control.Name}.");
                                ScrollIntoView(control);
                                Application.DoEvents();
                                Check(IsFullyInsideScrollViewport(control),
                                    $"Setting label/input is reachable by scrolling at {language}/{sizeName}: {control.Name}.");
                            }

                            var editor = coreChild?.Name is "XrayTabPage" or "SingboxTabPage"
                                ? coreChild.Controls.OfType<CoreOptionsEditor>().Single()
                                : null;
                            if (editor != null)
                                Check(Descendants(editor).OfType<TabControl>().Count() == 0,
                                    $"Settings core editor has no nested native tabs at {language}/{sizeName}/{coreChild!.Name}.");

                            ResetScrollableRegions(new Control[] { form });
                            form.PerformLayout();
                            form.Update();
                            Application.DoEvents();
                            report.Add(new
                            {
                                Language = language,
                                Size = sizeName,
                                State = "expanded",
                                RootPage = page.Name,
                                CorePage = coreChild?.Name,
                                Width = form.Width,
                                Height = form.Height,
                                Controls = activePages.SelectMany(Descendants).Distinct().Where(control => control.Visible).Select(control => new
                                {
                                    control.Name, Type = control.GetType().Name, control.Text,
                                    control.Left, control.Top, control.Width, control.Height
                                }).ToArray()
                            });
                            if (render)
                                SaveSettingsScreenshot(form, language, sizeName, page.Name, coreChild?.Name, "expanded");
                        }
                    }
                }
                form.Close();
            }
        }
        finally { i18N.Load("en-US"); }

        File.WriteAllText(Path.Combine(ArtifactDirectory, "layout.json"), JsonSerializer.Serialize(
            new { Pages = report, Failures = failures }, new JsonSerializerOptions { WriteIndented = true }));
        if (failures.Count > 0) Program.Check(false, string.Join(Environment.NewLine, failures));
        return Task.CompletedTask;
    }

    private static void ScrollIntoView(Control control)
    {
        for (Control? parent = control.Parent; parent != null; parent = parent.Parent)
            if (parent is ScrollableControl scrollable && scrollable.AutoScroll)
            {
                scrollable.ScrollControlIntoView(control);
                return;
            }
    }

    private static bool IsFullyInsideScrollViewport(Control control)
    {
        var visibleRect = control.RectangleToScreen(control.ClientRectangle);
        for (Control? parent = control.Parent; parent != null; parent = parent.Parent)
            if (!parent.RectangleToScreen(parent.ClientRectangle).Contains(visibleRect))
            {
                return false;
            }
        return true;
    }
    private static void ResetScrollableRegions(IEnumerable<Control> roots)
    {
        foreach (var scroll in roots.OfType<ScrollableControl>()
                     .Concat(roots.SelectMany(Descendants).OfType<ScrollableControl>())
                     .Where(control => control.AutoScroll && control.Visible).Distinct())
            scroll.AutoScrollPosition = Point.Empty;
    }

    private static void SaveSettingsScreenshot(Form form, string language, string size, string rootPage, string? corePage, string state)
    {
        var coreName = corePage == null ? "shared" : corePage;
        var artifactName = $"settings-{language}-{size}-{rootPage}-{coreName}-{state}.png";
        using var image = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
        image.Save(Path.Combine(ArtifactDirectory, artifactName));
    }

    private static bool PreprocessKeyDown(Control control, Keys key)
    {
        var message = Message.Create(control.Handle, 0x0100, (IntPtr)(int)key, IntPtr.Zero);
        return control.PreProcessMessage(ref message);
    }

    private static Task TestMainSelectorFiltering()
    {
        var oldSettings = Global.Settings;
        var oldModes = Global.Modes.ToArray();
        try
        {
            var settings = new Setting { Language = "en-US", ServerComboBoxSelectedIndex = 0, ModeComboBoxSelectedIndex = 0 };
            var subscriptionA = new Subscription { Remark = "sub-A", Link = "https://example.invalid/a" };
            var subscriptionB = new Subscription { Remark = "sub-B", Link = "https://example.invalid/b" };
            settings.Subscription.AddRange([subscriptionA, subscriptionB]);
            var serverB = new HttpServer { Address = "192.0.2.2", Port = 443, Remarks = "B blue node", Group = "sub-B" };
            var manual = new HttpServer { Address = "192.0.2.3", Port = 443, Remarks = "manual node", Group = "NONE" };
            var serverASecond = new HttpServer { Address = "192.0.2.4", Port = 443, Remarks = "A second B node", Group = "sub-A" };
            var serverAFirst = new HttpServer { Address = "192.0.2.5", Port = 443, Remarks = "A red node", Group = "sub-A" };
            settings.Server.AddRange([serverB, manual, serverASecond, serverAFirst]);
            Global.Settings = settings;

            var modeZulu = new Netch.Models.Modes.ProcessMode.Redirector { Remark = new Dictionary<string, string> { ["en"] = "Zulu" } };
            var modeAlphaZulu = new Netch.Models.Modes.ProcessMode.Redirector { Remark = new Dictionary<string, string> { ["en"] = "Alpha Zulu" } };
            var modeAlphaBeta = new Netch.Models.Modes.ProcessMode.Redirector { Remark = new Dictionary<string, string> { ["en"] = "Alpha Beta" } };
            Global.Modes.Clear();
            Global.Modes.AddRange([modeZulu, modeAlphaZulu, modeAlphaBeta]);
            typeof(Netch.Services.ModeService).GetMethod("SortCollection", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null);

            using var form = new MainLayoutProbe();
            ShowOffscreen(form);
            Invoke(form, "LoadServers");
            Invoke(form, "RecordSize");
            var servers = Find<SearchableSelector>(form, "ServerComboBox");
            void OpenSelector(SearchableSelector selector)
            {
                form.Activate();
                selector.Focus();
                Application.DoEvents();
                Check(form.Visible && form.ContainsFocus && selector.Focused,
                    $"Keyboard interaction starts with the visible selector focused within its owner " +
                    $"(activeForm={Form.ActiveForm?.Name ?? Form.ActiveForm?.GetType().Name ?? "<none>"}, " +
                    $"ownerFocused={form.ContainsFocus}, selectorFocused={selector.Focused}).");
                selector.DroppedDown = true;
                Application.DoEvents();
                Check(selector.DroppedDown && selector.SearchTextBox.Focused,
                    $"The popup remains open with its search field focused before keyboard interaction " +
                    $"(droppedDown={selector.DroppedDown}, searchFocused={selector.SearchTextBox.Focused}, " +
                    $"activeForm={Form.ActiveForm?.Name ?? Form.ActiveForm?.GetType().Name ?? "<none>"}).");
            }
            Check(servers.Items.SequenceEqual([serverASecond, serverAFirst, serverB, manual]),
                "Servers follow subscription order, preserve order within each subscription, and leave manual servers last.");
            Check(servers.SelectedIndex == 2 && ReferenceEquals(servers.SelectedItem, serverB)
                && settings.ServerComboBoxSelectedIndex == 0,
                "Legacy selection indexes the stored server list even when subscription sorting changes display order.");

            void CheckRestartSelection(Server expected)
            {
                try
                {
                    Global.Settings = JsonSerializer.Deserialize<Setting>(Snapshot(settings), SettingsJsonOptions())!;
                    using var restarted = new MainLayoutProbe();
                    ShowOffscreen(restarted);
                    Invoke(restarted, "LoadServers");
                    var restored = Find<SearchableSelector>(restarted, "ServerComboBox");
                    Check(restored.SelectedItem is Server selectedServer && selectedServer.Remarks == expected.Remarks
                        && restored.SelectedIndex == servers.Items.ToList().IndexOf(expected)
                        && Global.Settings.ServerComboBoxSelectedIndex == settings.Server.IndexOf(expected),
                        "Saving and reopening preserves the selected node across different stored and displayed orders.");
                }
                finally { Global.Settings = settings; }
            }

            CheckRestartSelection(serverB);
            Invoke(form, "SelectServer", serverASecond);
            Check(servers.SelectedIndex == 0 && ReferenceEquals(servers.SelectedItem, serverASecond)
                && settings.ServerComboBoxSelectedIndex == 2,
                "Programmatic selection persists the server's stored-list index.");
            CheckRestartSelection(serverASecond);
            servers.Focus();

            Bitmap CaptureClosedSelector()
            {
                var image = new Bitmap(servers.Width, servers.Height);
                servers.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                return image;
            }
            static int CountForegroundPixels(Bitmap image, Rectangle bounds)
            {
                bounds = Rectangle.Intersect(bounds, new Rectangle(Point.Empty, image.Size));
                var count = 0;
                for (var y = bounds.Top; y < bounds.Bottom; y++)
                    for (var x = bounds.Left; x < bounds.Right; x++)
                    {
                        var pixel = image.GetPixel(x, y);
                        if (pixel.R < 100 && pixel.G < 120 && pixel.B < 160)
                            count++;
                    }
                return count;
            }
            static uint HashPixels(Bitmap image, Rectangle bounds)
            {
                bounds = Rectangle.Intersect(bounds, new Rectangle(Point.Empty, image.Size));
                var hash = 2166136261u;
                for (var y = bounds.Top; y < bounds.Bottom; y++)
                    for (var x = bounds.Left; x < bounds.Right; x++)
                        hash = unchecked((hash ^ (uint)image.GetPixel(x, y).ToArgb()) * 16777619u);
                return hash;
            }

            var dpi = form.DeviceDpi;
            int ScalePixel(int value) => Math.Max(1, (int)Math.Round(value * dpi / 96f));
            var borderWidth = ScalePixel(1);
            var arrowWidth = Math.Min(ScalePixel(28), Math.Max(0, servers.Width - borderWidth * 2));
            var rowWidth = Math.Max(0, servers.Width - arrowWidth - borderWidth * 2);
            var numberBoxWidth = (int)typeof(MainForm).GetField("_numberBoxWidth", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
            var badgeWidth = Math.Min(numberBoxWidth, rowWidth / 3);
            var badgeX = servers.Width - arrowWidth - borderWidth - badgeWidth - ScalePixel(4);
            var badgeRegion = new Rectangle(badgeX, ScalePixel(3), Math.Max(1, badgeWidth),
                Math.Max(1, servers.Height - ScalePixel(6)));
            var textStart = borderWidth + ScalePixel(6);
            var textRegion = new Rectangle(textStart, borderWidth,
                Math.Max(1, badgeX - ScalePixel(6) - textStart), Math.Max(1, servers.Height - borderWidth * 2));
            using var initialRender = CaptureClosedSelector();
            var initialForegroundPixels = CountForegroundPixels(initialRender, textRegion);
            var initialBadgeHash = HashPixels(initialRender, badgeRegion);
            Check(initialForegroundPixels > 0,
                $"The closed selector's real MainForm renderer paints foreground text without hover (found {initialForegroundPixels} pixels).");

            var delayField = typeof(Server).GetField("_delay", BindingFlags.Instance | BindingFlags.NonPublic)!;
            delayField.SetValue(serverASecond, 42);
            var delayChanged = (EventHandler?)typeof(Server).GetField("DelayChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(serverASecond);
            Check(delayChanged != null, "LoadServers subscribes the displayed server to delay changes.");
            var invalidations = 0;
            InvalidateEventHandler invalidated = (_, _) => invalidations++;
            servers.Invalidated += invalidated;
            try
            {
                delayChanged?.Invoke(serverASecond, EventArgs.Empty);
                Application.DoEvents();
            }
            finally { servers.Invalidated -= invalidated; }
            using var refreshedRender = CaptureClosedSelector();
            var refreshedForegroundPixels = CountForegroundPixels(refreshedRender, textRegion);
            var refreshedBadgeHash = HashPixels(refreshedRender, badgeRegion);
            Check(invalidations > 0 && refreshedForegroundPixels > 0 && refreshedBadgeHash != initialBadgeHash
                && servers.SelectedIndex == 0 && ReferenceEquals(servers.SelectedItem, serverASecond)
                && Global.Settings.ServerComboBoxSelectedIndex == 2 && servers.SearchTextBox.Text.Length == 0,
                "A server delay change refreshes the real closed-renderer text and badge pixels without hover while preserving query and committed selection.");

            var closedDrawIndices = new List<int>();
            var filteredDrawIndices = new List<int>();
            servers.DrawItem += (_, e) =>
            {
                if ((e.State & DrawItemState.ComboBoxEdit) != 0)
                    closedDrawIndices.Add(e.Index);
                else
                    filteredDrawIndices.Add(e.Index);
            };
            using var closedIndexRender = CaptureClosedSelector();
            var selectionChanges = 0;
            var committedChanges = 0;
            servers.SelectedIndexChanged += (_, _) => selectionChanges++;
            servers.SelectionChangeCommitted += (_, _) => committedChanges++;
            Check(closedDrawIndices.Contains(0) && CountForegroundPixels(closedIndexRender, textRegion) > 0,
                "Closed DrawItem and MainForm renderer retain the selected full-list index and visible text.");
            var delayInvalidations = 0;
            void CountInvalidation(object? sender, InvalidateEventArgs e) => delayInvalidations++;
            servers.Invalidated += CountInvalidation;
            Invoke(form, "Server_DelayChanged", serverAFirst, EventArgs.Empty);
            Application.DoEvents();
            Check(delayInvalidations == 0, "An unselected server's delay update leaves the closed display alone.");
            Invoke(form, "Server_DelayChanged", serverASecond, EventArgs.Empty);
            Application.DoEvents();
            servers.Invalidated -= CountInvalidation;
            Check(delayInvalidations > 0, "The selected server's delay update repaints the closed display without hover.");
            OpenSelector(servers);
            Check(servers.SearchTextBox.Text.Length == 0,
                "Opening starts an empty independent search and focuses its textbox.");

            servers.SearchTextBox.Text = " a   SECOND ";
            Check(servers.Items.Count == 4 && servers.FilteredItems.Count == 1 && ReferenceEquals(servers.FilteredItems[0], serverASecond),
                "Server search AND-matches whitespace-separated terms case-insensitively without replacing the complete item list.");
            Check(ReferenceEquals(servers.SelectedItem, serverASecond) && servers.Text == serverASecond.ToString()
                && selectionChanges == 0 && committedChanges == 0,
                "Typing does not rewrite the closed selected value or fire selection events.");
            servers.SearchTextBox.Text = "red";
            Check(servers.FilteredItems.Count == 1 && ReferenceEquals(servers.FilteredItems[0], serverAFirst)
                && servers.VisibleItemIndices.SequenceEqual([1]) && servers.SelectedIndex == 0
                && Global.Settings.ServerComboBoxSelectedIndex == 2,
                "Filtering preserves the original selected object and each result's full-list index.");
            using (var rowImage = new Bitmap(servers.ResultsListBox.Width, servers.ResultsListBox.Height))
                servers.ResultsListBox.DrawToBitmap(rowImage, new Rectangle(Point.Empty, rowImage.Size));
            Check(filteredDrawIndices.Contains(1) && closedDrawIndices.Contains(0),
                "Popup and closed DrawItem callbacks both receive full-data indices for filtered rows.");

            var popupInvalidations = new List<Rectangle>();
            void RecordPopupInvalidation(object? sender, InvalidateEventArgs e) => popupInvalidations.Add(e.InvalidRect);
            var results = servers.ResultsListBox;
            var row = results.GetItemRectangle(0);
            var badge = (Rectangle)Invoke(form, "GetDelayBadgeBounds", row)!;
            results.Invalidated += RecordPopupInvalidation;
            Invoke(form, "Server_DelayChanged", serverASecond, EventArgs.Empty);
            Application.DoEvents();
            Check(popupInvalidations.Count == 0, "A filtered-out server does not repaint the popup.");
            Invoke(form, "Server_DelayChanged", serverAFirst, EventArgs.Empty);
            Application.DoEvents();
            results.Invalidated -= RecordPopupInvalidation;
            Check(popupInvalidations.SequenceEqual([Rectangle.Intersect(badge, results.ClientRectangle)]),
                "An updated visible server invalidates only its delay badge.");

            servers.RefreshItems();
            using var refreshedQueryRender = CaptureClosedSelector();
            Check(CountForegroundPixels(refreshedQueryRender, textRegion) > 0 && servers.SearchTextBox.Text == "red"
                && servers.FilteredItems.Count == 1 && ReferenceEquals(servers.SelectedItem, serverASecond),
                "RefreshItems redraws the real closed renderer without hover and preserves the query and committed selection.");
            servers.SearchTextBox.Clear();
            Check(servers.FilteredItems.Count == 4 && servers.Items.Count == 4
                && ReferenceEquals(servers.SelectedItem, serverASecond) && selectionChanges == 0 && committedChanges == 0,
                "Clearing search restores all candidates without changing the committed selection.");
            servers.SearchTextBox.Text = "not-a-server";
            Check(servers.FilteredItems.Count == 0 && servers.Items.Count == 4
                && ReferenceEquals(servers.SelectedItem, serverASecond),
                "An empty result set leaves the complete item list and committed selection untouched.");
            Check(PreprocessKeyDown(servers.SearchTextBox, Keys.Escape) && !servers.DroppedDown
                && ReferenceEquals(servers.SelectedItem, serverASecond) && committedChanges == 0,
                "Escape cancels search without committing a candidate.");
            OpenSelector(servers);
            Check(servers.SearchTextBox.Text.Length == 0 && servers.FilteredItems.Count == 4,
                "Reopening resets the canceled query and restores the candidates.");
            servers.SearchTextBox.Text = "blue";
            Check(servers.VisibleItemIndices.SequenceEqual([2]) && ReferenceEquals(servers.SelectedItem, serverASecond),
                "A new query points to the correct full-list server while selection remains independent.");
            Check(PreprocessKeyDown(servers.SearchTextBox, Keys.Enter) && !servers.DroppedDown
                && ReferenceEquals(servers.SelectedItem, serverB)
                && Global.Settings.ServerComboBoxSelectedIndex == 0 && selectionChanges == 1 && committedChanges == 1,
                "Enter commits the highlighted server and persists its stored-list index.");
            CheckRestartSelection(serverB);

            var modes = Find<SearchableSelector>(form, "ModeComboBox");
            form.LoadModes();
            Check(modes.Items.Cast<Netch.Models.Modes.Mode>().SequenceEqual([modeAlphaBeta, modeAlphaZulu, modeZulu]),
                "Modes use case-insensitive alphabetical order by localized name.");
            var modeSelectionChanges = 0;
            var modeCommittedChanges = 0;
            modes.SelectedIndexChanged += (_, _) => modeSelectionChanges++;
            modes.SelectionChangeCommitted += (_, _) => modeCommittedChanges++;
            OpenSelector(modes);
            modes.SearchTextBox.Text = "ALPHA Z";
            Check(modes.FilteredItems.Count == 1 && ReferenceEquals(modes.FilteredItems[0], modeAlphaZulu)
                && modes.VisibleItemIndices.SequenceEqual([1]) && ReferenceEquals(modes.SelectedItem, modeAlphaBeta)
                && modeSelectionChanges == 0 && modeCommittedChanges == 0,
                "Mode search uses case-insensitive AND matching without changing the committed mode.");
            Check(PreprocessKeyDown(modes.SearchTextBox, Keys.Enter) && !modes.DroppedDown
                && ReferenceEquals(modes.SelectedItem, modeAlphaZulu)
                && Global.Settings.ModeComboBoxSelectedIndex == Global.Modes.IndexOf(modeAlphaZulu)
                && modeSelectionChanges == 1 && modeCommittedChanges == 1,
                "Keyboard commit selects the full-list mode index and fires commit events once.");

            OpenSelector(modes);
            modes.SearchTextBox.Text = "Beta";
            ToolStripDropDownCloseReason? closeReason = null;
            Field<ToolStripDropDown>(modes, "_popup").Closed += (_, args) => closeReason = args.CloseReason;
            using (var otherForm = new Form())
            {
                ShowOffscreen(otherForm);
                otherForm.Activate();
                Application.DoEvents();
                Check(ReferenceEquals(Form.ActiveForm, otherForm) && !modes.DroppedDown
                    && closeReason == ToolStripDropDownCloseReason.AppFocusChange
                    && ReferenceEquals(modes.SelectedItem, modeAlphaZulu)
                    && modeSelectionChanges == 1 && modeCommittedChanges == 1,
                    "Activating another form cancels the popup without committing its highlighted candidate.");
            }
            OpenSelector(modes);
            Check(PreprocessKeyDown(modes.SearchTextBox, Keys.Escape) && !modes.DroppedDown
                && ReferenceEquals(modes.SelectedItem, modeAlphaZulu) && modeCommittedChanges == 1,
                "Keyboard cancellation still works after restoring the original owner from another form.");

            var menuStrip = form.Controls.OfType<MenuStrip>().Single();
            var topMenuNames = menuStrip.Items.OfType<ToolStripMenuItem>().Select(item => item.Name).Take(5).ToArray();
            Check(topMenuNames.SequenceEqual(["ServerToolStripMenuItem", "ModeToolStripMenuItem", "SubscriptionToolStripMenuItem", "OptionsToolStripMenuItem", "HelpToolStripMenuItem"]),
                "The Add Server, Mode, Subscription, Options and Help menus retain their order.");
            var serverMenu = menuStrip.Items.OfType<ToolStripMenuItem>().Single(item => item.Name == "ServerToolStripMenuItem");
            var serverNames = serverMenu.DropDownItems.OfType<ToolStripMenuItem>().Where(item => item.Tag != null)
                .Select(item => (string)item.Tag!.GetType().GetProperty("FullName")!.GetValue(item.Tag)!).ToArray();
            Check(serverNames.SequenceEqual(serverNames.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)),
                "Add server configuration menu entries are ordered alphabetically by full name.");
            var helpMenu = menuStrip.Items.OfType<ToolStripMenuItem>().Single(item => item.Name == "HelpToolStripMenuItem");
            var helpNames = helpMenu.DropDownItems.OfType<ToolStripMenuItem>().Select(item => item.Name).ToArray();
            Check(helpNames.SequenceEqual(["CheckForUpdateToolStripMenuItem", "FAQToolStripMenuItem", "MihomoWebsiteToolStripMenuItem",
                    "pcap2socksWebsiteToolStripMenuItem", "SingboxWebsiteToolStripMenuItem", "TUN2SocksWebsiteToolStripMenuItem",
                    "V2RayCoreToolStripMenuItem", "WinTUNWebSiteToolStripMenuItem", "XRayCireWebsiteToolStripMenuItem"]),
                "Help links retain their intended alphabetic ordering.");

            var subscriptionMenu = menuStrip.Items.OfType<ToolStripMenuItem>().Single(item => item.Name == "SubscriptionToolStripMenuItem");
            var updateCurrent = subscriptionMenu.DropDownItems.OfType<ToolStripMenuItem>()
                .Single(item => item.Name == "UpdateCurrentSubscriptionToolStripMenuItem");
            var updateCurrentThroughProxy = subscriptionMenu.DropDownItems.OfType<ToolStripMenuItem>()
                .Single(item => item.Name == "UpdateCurrentSubscriptionUseProxyToolStripMenuItem");
            Invoke(form, "SubscriptionToolStripMenuItem_DropDownOpening", subscriptionMenu, EventArgs.Empty);
            Check(updateCurrent.Enabled && updateCurrentThroughProxy.Enabled, "Both current-subscription update routes are available for an enabled selected server group.");
            subscriptionB.Enable = false;
            Invoke(form, "SubscriptionToolStripMenuItem_DropDownOpening", subscriptionMenu, EventArgs.Empty);
            Check(!updateCurrent.Enabled && !updateCurrentThroughProxy.Enabled, "Both update routes are disabled when the selected server's subscription is disabled.");
            subscriptionB.Enable = true;
            Invoke(form, "SubscriptionToolStripMenuItem_DropDownOpening", subscriptionMenu, EventArgs.Empty);
            Check(updateCurrent.Enabled, "The current-subscription update becomes eligible again when its subscription is enabled.");

            settings.Server.Clear();
            settings.Server.AddRange([serverASecond, serverB]);
            Invoke(form, "LoadServers");
            Invoke(form, "SelectServer", serverASecond);
            var replacement = new HttpServer { Address = serverASecond.Address, Port = serverASecond.Port,
                Remarks = serverASecond.Remarks, Group = serverASecond.Group };
            settings.Server.RemoveAll(server => server.Group == subscriptionA.Remark);
            settings.Server.Add(replacement);
            Check(settings.Server.SequenceEqual([serverB, replacement]) && settings.ServerComboBoxSelectedIndex == 0,
                "The subscription replacement fixture leaves the old selection index pointing at another subscription.");
            Invoke(form, "LoadServersAfterSubscriptionUpdate");
            Check(ReferenceEquals(servers.SelectedItem, replacement) && settings.ServerComboBoxSelectedIndex == 1,
                "Replacing the selected subscription's nodes restores its node instead of selecting another subscription at the stale index.");
            CheckRestartSelection(replacement);
            Invoke(form, "SubscriptionToolStripMenuItem_DropDownOpening", subscriptionMenu, EventArgs.Empty);
            Check(updateCurrent.Enabled && ReferenceEquals(SubscriptionUtil.FindSubscription(servers.SelectedItem as Server), subscriptionA),
                "The next current-subscription update still targets the subscription that was just refreshed.");

            var reordered = new HttpServer { Address = replacement.Address, Port = replacement.Port,
                Remarks = replacement.Remarks, Group = replacement.Group };
            settings.Server.RemoveAll(server => server.Group == subscriptionA.Remark);
            settings.Server.AddRange([serverAFirst, reordered]);
            Invoke(form, "LoadServersAfterSubscriptionUpdate");
            Check(ReferenceEquals(servers.SelectedItem, reordered) && settings.ServerComboBoxSelectedIndex == 2,
                "Selection follows the matching refreshed node when the subscription also changes node order.");
            CheckRestartSelection(reordered);
            settings.Server.Remove(reordered);
            Invoke(form, "LoadServersAfterSubscriptionUpdate");
            Check(ReferenceEquals(servers.SelectedItem, serverAFirst) && settings.ServerComboBoxSelectedIndex == 1,
                "When the selected node disappears, another node in the same refreshed subscription is selected.");
            CheckRestartSelection(serverAFirst);

            var manualSecond = new HttpServer { Address = "192.0.2.10", Port = 8080, Remarks = "second manual node" };
            settings.Server.Clear();
            settings.Server.AddRange([manual, manualSecond]);
            Invoke(form, "LoadServers");
            Invoke(form, "SelectServer", manualSecond);
            var editedManual = new HttpServer { Address = "192.0.2.11", Port = 8443, Remarks = "edited manual node" };
            settings.Server[1] = editedManual;
            Invoke(form, "LoadServers");
            Check(ReferenceEquals(servers.SelectedItem, editedManual) && settings.ServerComboBoxSelectedIndex == 1,
                "Editing a non-first manual node keeps the saved replacement at its original index instead of choosing the first manual node.");
            CheckRestartSelection(editedManual);

            settings.Server.Clear();
            settings.Server.AddRange([serverAFirst, replacement]);
            Invoke(form, "LoadServers");
            Invoke(form, "SelectServer", replacement);
            var editedSubscriptionNode = new HttpServer { Address = "192.0.2.12", Port = 8443,
                Remarks = "edited subscription node", Group = subscriptionA.Remark };
            settings.Server[1] = editedSubscriptionNode;
            Invoke(form, "LoadServers");
            Check(ReferenceEquals(servers.SelectedItem, editedSubscriptionNode) && settings.ServerComboBoxSelectedIndex == 1,
                "Ordinary editing of a subscribed node preserves its index without applying subscription-refresh fallback.");
            CheckRestartSelection(editedSubscriptionNode);
            return Task.CompletedTask;
        }
        finally
        {
            Global.Settings = oldSettings;
            Global.Modes.Clear();
            Global.Modes.AddRange(oldModes);
        }
    }

    private static Task TestMainLayouts(bool render)
    {
        var settings = SeedSettings();
        settings.ProfileTableColumnCount = 5;
        using var form = new MainLayoutProbe();
        var icon = (NotifyIcon)typeof(MainForm).GetField("NotifyIcon", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        icon.Visible = false;
        ShowOffscreen(form);
        var servers = Find<SearchableSelector>(form, "ServerComboBox");
        var layoutServer = new HttpServer { Address = "192.0.2.1", Port = 443,
            Remarks = "香港 / Hong Kong · long node name with TLS and transport details" };
        servers.SetItems([layoutServer], layoutServer);
        var modes = Find<SearchableSelector>(form, "ModeComboBox");
        modes.SetItems(["进程模式 / Process mode"], "进程模式 / Process mode");
        Invoke(form, "RecordSize");
        var selected = servers.SelectedItem;
        var profiles = Find<TableLayoutPanel>(form, "ProfileTable");
        var report = new List<object>();
        var heights = new Dictionary<int, int>();
        foreach (var count in new[] { 0, 5, 12, 0, 5 })
        {
            var oldButtons = profiles.Controls.Cast<Control>().ToArray();
            settings.ProfileCount = count;
            Invoke(form, "LoadProfiles");
            form.PerformLayout();
            Application.DoEvents();
            Check(oldButtons.All(button => button.IsDisposed), "Every previous profile button is disposed on reload.");
            Check(profiles.Controls.Count == count, "Reload creates the requested number of profile buttons.");
            Check(ReferenceEquals(servers.SelectedItem, selected) && modes.SelectedIndex == 0, "Layout refresh preserves node and mode selection.");
            Check(Find<GroupBox>(form, "ProfileGroupBox").Visible == (count > 0), "Profile visibility matches the configured count.");
            Check(Find<TextBox>(form, "ProfileNameText").Visible == (count > 0), "The profile name row collapses and restores with the profiles.");
            var content = Find<FlowLayoutPanel>(form, "flowLayoutPanel1");
            var status = Find<StatusStrip>(form, "StatusStrip");
            Check(content.Bottom <= status.Top, "Main content never overlaps the status strip.");
            foreach (var control in new Control[] { servers, modes, Find<Button>(form, "SettingsButton"), Find<Button>(form, "ControlButton") }
                .Concat(profiles.Controls.Cast<Control>()))
                Check(form.RectangleToScreen(form.ClientRectangle).Contains(control.RectangleToScreen(control.ClientRectangle)),
                    "Main controls remain inside the client area: " + control.Name);
            foreach (var name in new[] { "EditServerPictureBox", "DeleteServerPictureBox", "SpeedPictureBox", "CopyLinkPictureBox", "EditModePictureBox", "DeleteModePictureBox" })
            {
                var action = Find<Button>(form, name);
                Check(action.CanSelect && action.TabStop && !string.IsNullOrWhiteSpace(action.AccessibleName), "Icon actions are named and keyboard focusable: " + name);
                Check(action.Parent!.ClientRectangle.Contains(action.Bounds), "Icon actions fit their row: " + name);
            }
            if (heights.TryGetValue(count, out var previousHeight))
                Check(form.Height == previousHeight, "Returning to a profile count restores the same window height.");
            heights[count] = form.Height;
            report.Add(new { Profiles = count, form.Width, form.Height, Dpi = form.DeviceDpi,
                Content = content.Bounds, Status = status.Bounds });
            if (render)
            {
                using var image = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
                image.Save(Path.Combine(ArtifactDirectory, $"main-profiles-{count:D2}.png"));
            }
        }
        Check(heights[0] < heights[5] && heights[5] < heights[12], "The main window grows only as profile rows are added.");
        var originalLanguage = i18N.LangCode;
        var originalServerFont = servers.Font;
        var originalModeFont = modes.Font;
        try
        {
            foreach (var (language, scaleName, scale) in new[]
            {
                ("en-US", "100", 1.00f), ("zh-CN", "100", 1.00f),
                ("en-US", "125", 1.25f), ("zh-CN", "125", 1.25f)
            })
            {
                i18N.Load(language);
                Invoke(form, "TranslateControls");
                Check(form.Controls.OfType<MenuStrip>().Single().Items.OfType<ToolStripMenuItem>()
                        .Single(item => item.Name == "ServerToolStripMenuItem").Text == i18N.Translate("Add Server")
                    && Find<Label>(form, "ServerLabel").Text == i18N.Translate("Server"),
                    "The add-server menu and configuration label retain their separate translations.");
                var scaledFont = scale == 1f ? null
                    : new Font(originalServerFont.FontFamily, originalServerFont.Size * scale, originalServerFont.Style);
                var appliedFont = scaledFont ?? originalServerFont;
                try
                {
                    servers.Font = appliedFont;
                    modes.Font = appliedFont;
                    form.PerformLayout();
                    Application.DoEvents();
                    Invoke(form, "RecordSize");
                    servers.DroppedDown = true;
                    Application.DoEvents();
                    var popup = servers.SearchTextBox.Parent!;
                    Check(servers.DroppedDown && servers.SearchTextBox.Focused
                        && servers.SearchTextBox.PlaceholderText == i18N.Translate("Search..."),
                        $"The server popup opens with localized search at {language}/{scaleName}%/{form.DeviceDpi} DPI.");
                    Check(popup.Width > 0 && popup.Height >= servers.ItemHeight
                        && servers.ResultsListBox.Visible && servers.FilteredItems.Count == 1,
                        $"The server result popup remains usable at {language}/{scaleName}%/{form.DeviceDpi} DPI.");
                    if (render)
                    {
                        var popupOrigin = servers.PointToScreen(new Point(0, servers.Height));
                        popupOrigin.Offset(-form.Left, -form.Top);
                        using var image = new Bitmap(Math.Max(form.Width, popupOrigin.X + popup.Width),
                            Math.Max(form.Height, popupOrigin.Y + popup.Height));
                        form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
                        popup.DrawToBitmap(image, new Rectangle(popupOrigin, popup.Size));
                        image.Save(Path.Combine(ArtifactDirectory,
                            $"main-selector-{language}-{scaleName}-dpi{form.DeviceDpi}-results.png"));
                    }

                    servers.SearchTextBox.Text = "selector-popup-no-match";
                    var noResults = popup.Controls.Find("NoResults", true).OfType<Label>().Single();
                    Check(servers.FilteredItems.Count == 0 && noResults.Visible
                        && noResults.Text == i18N.Translate("No results"),
                        $"The empty-result popup is localized at {language}/{scaleName}%/{form.DeviceDpi} DPI.");
                    if (render)
                    {
                        var popupOrigin = servers.PointToScreen(new Point(0, servers.Height));
                        popupOrigin.Offset(-form.Left, -form.Top);
                        using var image = new Bitmap(Math.Max(form.Width, popupOrigin.X + popup.Width),
                            Math.Max(form.Height, popupOrigin.Y + popup.Height));
                        form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
                        popup.DrawToBitmap(image, new Rectangle(popupOrigin, popup.Size));
                        image.Save(Path.Combine(ArtifactDirectory,
                            $"main-selector-{language}-{scaleName}-dpi{form.DeviceDpi}-empty.png"));
                    }
                    report.Add(new { SelectorPopup = true, Language = language, FontScale = scaleName,
                        Dpi = form.DeviceDpi, PopupWidth = popup.Width, PopupHeight = popup.Height,
                        Search = servers.SearchTextBox.PlaceholderText, NoResults = noResults.Text });
                }
                finally
                {
                    servers.DroppedDown = false;
                    servers.Font = originalServerFont;
                    modes.Font = originalModeFont;
                    scaledFont?.Dispose();
                }
            }
        }
        finally
        {
            if (servers.DroppedDown)
                servers.DroppedDown = false;
            servers.Font = originalServerFont;
            modes.Font = originalModeFont;
            if (!string.Equals(i18N.LangCode, originalLanguage, StringComparison.OrdinalIgnoreCase))
                i18N.Load(originalLanguage);
        }
        File.WriteAllText(Path.Combine(ArtifactDirectory, "main-layout.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        form.Hide();
        return Task.CompletedTask;
    }

    private static async Task TestAtomicPreferences()
    {
        var live = SeedSettings();
        live.Socks5LocalPort = 31000;
        live.ProfileCount = 100;
        using var form = new SettingForm(null!);
        ShowOffscreen(form);
        var stale = Field<Setting>(form, "_settings");
        var coreGenerations = new[] { ECoreType.Auto, ECoreType.Xray, ECoreType.Singbox, ECoreType.Mihomo, ECoreType.Auto, ECoreType.Xray };
        live.Server.Add(new SocksServer { Address = "198.51.100.2", Port = 1080, Remarks = "added while dialog open" });
        live.Subscription.Add(new Subscription { Remark = "added live subscription", Link = "https://example.invalid/new" });
        live.Profiles.Add(new Profile { Index = 11, ServerRemark = "added while dialog open", ModeRemark = "other mode", ProfileName = "added live profile" });
        live.ServerComboBoxSelectedIndex = 1;
        live.ModeComboBoxSelectedIndex = 6;
        var servers = live.Server;
        var subscriptions = live.Subscription;
        var profiles = live.Profiles;
        Directory.CreateDirectory(Configuration.DataDirectoryFullName);
        var firstPublication = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var watcher = new FileSystemWatcher(Configuration.DataDirectoryFullName, "settings.json")
        { NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime })
        {
            void RecordFirstPublication()
            {
                try { firstPublication.TrySetResult(new FileInfo(Configuration.FileFullName).Length); }
                catch (Exception ex) { firstPublication.TrySetException(ex); }
            }
            watcher.Created += (_, _) => RecordFirstPublication();
            watcher.Renamed += (_, _) => RecordFirstPublication();
            watcher.EnableRaisingEvents = true;
            Check(await Configuration.SavePreferencesAsync(live.DeepCopy()), "The first preferences save creates the sandbox configuration successfully.");
            Check(await firstPublication.Task.WaitAsync(TimeSpan.FromSeconds(5)) > 0, "The first visible settings artifact is already nonempty.");
        }
        using (var first = JsonDocument.Parse(await File.ReadAllTextAsync(Configuration.FileFullName)))
            Check(first.RootElement.GetProperty("Server").GetArrayLength() == 2
                && first.RootElement.GetProperty(nameof(Setting.DefaultCore)).GetString() == nameof(ECoreType.Auto),
                "The initial JSON is complete and contains the live server list and automatic default core.");

        using var stopReader = new CancellationTokenSource();
        var readerErrors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var readerSamples = 0;
        var reader = Task.Run(() =>
        {
            while (!stopReader.IsCancellationRequested)
            {
                try
                {
                    using var stream = new FileStream(Configuration.FileFullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var document = JsonDocument.Parse(stream);
                    var root = document.RootElement;
                    var generation = root.GetProperty("Socks5LocalPort").GetInt32() - 31000;
                    if (generation != root.GetProperty("ProfileCount").GetInt32() - 100
                        || root.GetProperty(nameof(Setting.DefaultCore)).GetString() != coreGenerations[generation].ToString()
                        || root.GetProperty("Server").GetArrayLength() != 2
                        || root.GetProperty("Subscription").GetArrayLength() != 2
                        || root.GetProperty("Profiles").GetArrayLength() != 2)
                        readerErrors.Enqueue("A reader observed a partial or mixed settings generation.");
                    Interlocked.Increment(ref readerSamples);
                }
                catch (Exception ex) { readerErrors.Enqueue(ex.GetType().Name); }
                Thread.Yield();
            }
        });
        try
        {
            for (var generation = 1; generation <= 5; generation++)
            {
                Find<TextBox>(form, "Socks5PortTextBox").Text = (31000 + generation).ToString();
                Find<TextBox>(form, "ProfileCountTextBox").Text = (100 + generation).ToString();
                SelectDefaultCore(form, coreGenerations[generation]);
                Invoke(form, "SaveBinds");
                Check(stale.DefaultCore == coreGenerations[generation]
                    && Global.Settings.DefaultCore == coreGenerations[generation - 1],
                    "Bound default core stays private until persistence succeeds for generation " + generation);
                stale.OutboundDNSs = Enumerable.Range(0, 1000).Select(index => $"192.0.2.53-generation-{generation}-entry-{index}").ToList();
                Check(await Configuration.SavePreferencesAsync(stale), "Atomic preferences replacement succeeds for generation " + generation);
                var published = Global.Settings;
                Check(ReferenceEquals(published.Server, servers) && ReferenceEquals(published.Subscription, subscriptions)
                    && ReferenceEquals(published.Profiles, profiles), "Preferences commits preserve the exact live list objects.");
                Check(published.ServerComboBoxSelectedIndex == 1 && published.ModeComboBoxSelectedIndex == 6,
                    "Preferences commits preserve both live selection indices.");
                Check(published.Socks5LocalPort == 31000 + generation && published.ProfileCount == 100 + generation
                    && published.DefaultCore == coreGenerations[generation],
                    "Successful persistence publishes the accepted preferences generation including its default core.");
            }
        }
        finally { stopReader.Cancel(); await reader; }
        Check(readerSamples > 0 && readerErrors.IsEmpty, "Concurrent readers always observe complete, consistent JSON across atomic replacements.");
        Check(!File.Exists(Configuration.FileFullName + ".tmp"), "Successful writes leave no temporary settings file.");
        using var backup = JsonDocument.Parse(await File.ReadAllTextAsync(Configuration.FileFullName + ".bak"));
        Check(backup.RootElement.GetProperty("Socks5LocalPort").GetInt32() == 31004
            && backup.RootElement.GetProperty(nameof(Setting.DefaultCore)).GetString() == nameof(ECoreType.Auto),
            "The backup contains the previous complete generation including its default core.");
        using var final = JsonDocument.Parse(await File.ReadAllTextAsync(Configuration.FileFullName));
        Check(final.RootElement.GetProperty("Socks5LocalPort").GetInt32() == 31005
            && final.RootElement.GetProperty(nameof(Setting.DefaultCore)).GetString() == nameof(ECoreType.Xray)
            && final.RootElement.GetProperty("ServerComboBoxSelectedIndex").GetInt32() == 1
            && final.RootElement.GetProperty("ModeComboBoxSelectedIndex").GetInt32() == 6, "The final persisted snapshot contains the accepted preferences and live indices.");
        Check(final.RootElement.GetProperty("Server")[1].GetProperty("Remarks").GetString() == "added while dialog open"
            && final.RootElement.GetProperty("Profiles")[1].GetProperty("Index").GetInt32() == 11, "Stale draft collections cannot overwrite newly added live entries.");
        form.Close();
        Console.WriteLine("Atomic reader samples: " + readerSamples);
    }

    private static async Task TestFailedWrites()
    {
        var live = Global.Settings;
        var before = Snapshot(live);
        var oldFile = await File.ReadAllBytesAsync(Configuration.FileFullName);
        var oldBackup = await File.ReadAllBytesAsync(Configuration.FileFullName + ".bak");
        var candidate = live.DeepCopy();
        candidate.DefaultCore = live.DefaultCore == ECoreType.Singbox ? ECoreType.Mihomo : ECoreType.Singbox;
        candidate.Socks5LocalPort = 32001;
        candidate.TUNTAP.BypassIPs.Add("203.0.113.0/24");
        using (var lockedFile = new FileStream(Configuration.FileFullName, FileMode.Open, FileAccess.Read, FileShare.Read))
            Check(!await Configuration.SavePreferencesAsync(candidate), "A denied atomic replacement reports failure.");
        Check(ReferenceEquals(Global.Settings, live) && Snapshot(live) == before, "Replacement failure never publishes the candidate or mutates the previous settings.");
        Check(oldFile.SequenceEqual(await File.ReadAllBytesAsync(Configuration.FileFullName))
            && oldBackup.SequenceEqual(await File.ReadAllBytesAsync(Configuration.FileFullName + ".bak")), "Failed replacement preserves the current file and backup exactly.");
        Check(!File.Exists(Configuration.FileFullName + ".tmp"), "Failed replacement removes its temporary file.");
        using (var lockedBackup = new FileStream(Configuration.FileFullName + ".bak", FileMode.Open, FileAccess.Read, FileShare.Read))
            Check(!await Configuration.SavePreferencesAsync(candidate), "A denied backup replacement reports failure.");
        Check(ReferenceEquals(Global.Settings, live) && Snapshot(live) == before, "A denied backup replacement does not publish the candidate in memory.");
        Check(oldFile.SequenceEqual(await File.ReadAllBytesAsync(Configuration.FileFullName))
            && oldBackup.SequenceEqual(await File.ReadAllBytesAsync(Configuration.FileFullName + ".bak")), "A denied backup replacement restores the current file and keeps the previous backup.");
        Check(!Directory.EnumerateFiles(Configuration.DataDirectoryFullName, "*.tmp").Any(), "A denied backup replacement removes its staged files.");
        var preservedDirectory = Configuration.DataDirectoryFullName + "-preserved";
        Directory.Move(Configuration.DataDirectoryFullName, preservedDirectory);
        File.WriteAllText(Configuration.DataDirectoryFullName, "test directory creation failure");
        try
        {
            Check(!await Configuration.SavePreferencesAsync(candidate), "An unwritable configuration directory reports failure.");
            Check(ReferenceEquals(Global.Settings, live) && Snapshot(live) == before, "Directory creation failure never publishes preferences.");
        }
        finally
        {
            File.Delete(Configuration.DataDirectoryFullName);
            Directory.Move(preservedDirectory, Configuration.DataDirectoryFullName);
        }
    }

    private static async Task TestFailedSaveUi()
    {
        const string failureMessage = "Could not save settings. Your previous settings were kept.";
        var live = Global.Settings;
        var before = Snapshot(live);
        var oldFile = await File.ReadAllBytesAsync(Configuration.FileFullName);
        var candidateCore = live.DefaultCore == ECoreType.Singbox ? ECoreType.Mihomo : ECoreType.Singbox;
        try
        {
            foreach (var language in new[] { "en-US", "zh-CN" })
            {
                i18N.Load(language);
                var expected = i18N.Translate(failureMessage);
                Check((expected == failureMessage) == (language == "en-US"), "The save failure text has the expected language.");
                using var form = new SettingForm(null!);
                ShowOffscreen(form);
                var tabs = Find<TabControl>(form, "TabControl");
                var selectedPage = tabs.SelectedTab;
                var save = Find<Button>(form, "ControlButton");
                var status = Find<Label>(form, "SaveStatusLabel");
                Find<TextBox>(form, "Socks5PortTextBox").Text = "32002";
                SelectDefaultCore(form, candidateCore);
                var invalidControls = (List<Control>)Invoke(form, "GetInvalidateValueControls")!;
                Check(invalidControls.Count == 0, "Failed-disk UI candidate passes basic validation.");
                using (var lockedFile = new FileStream(Configuration.FileFullName, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Invoke(form, "ControlButton_Click", form, EventArgs.Empty);
                    await WaitUntil(() => status.Text.Length > 0 && save.Enabled, "Failed settings Save did not show its error and re-enable the button.");
                }
                Check(status.Visible && status.Text == expected, "Failed Save tells the user that previous settings were kept.");
                Check(!form.IsDisposed && form.DialogResult != DialogResult.OK && save.Enabled && tabs.SelectedTab == selectedPage,
                    "Disk failure keeps Settings open on the same page and re-enables Save for retry.");
                Check(ReferenceEquals(Global.Settings, live) && Snapshot(live) == before, "The actual Save handler does not publish failed settings.");
                var draft = Field<Setting>(form, "_settings");
                Check(draft.Socks5LocalPort == 32002 && draft.DefaultCore == candidateCore,
                    "The private draft preserves port and default core edits after failed persistence.");
                Check(oldFile.SequenceEqual(await File.ReadAllBytesAsync(Configuration.FileFullName)),
                    "The actual Save handler leaves the persisted default core and other settings untouched on failure.");
                form.Close();
            }
        }
        finally { i18N.Load("en-US"); }
    }

    private static async Task WaitUntil(Func<bool> condition, string message)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            if (stopwatch.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException(message);
            await Task.Delay(15);
        }
    }

    private static ECoreType CoreChoice(object? item) => item is ECoreType core ? core
        : item?.GetType().GetProperty("Value")?.GetValue(item) is ECoreType value ? value
        : throw new InvalidOperationException("Default core combo items must expose ECoreType values.");

    private static void SelectDefaultCore(Control parent, ECoreType core)
    {
        var combo = Find<ComboBox>(parent, "DefaultCoreComboBox");
        combo.SelectedItem = combo.Items.Cast<object>().Single(item => CoreChoice(item) == core);
    }

    private static T Find<T>(Control parent, string name) where T : Control =>
        parent.Controls.Find(name, true).OfType<T>().Single();

    private static void ShowOffscreen(Form form)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-24000, -24000);
        form.ShowInTaskbar = false;
        form.Show();
        form.PerformLayout();
        form.Update();
        Application.DoEvents();
    }

    private static Task TestDuplicateJson()
    {
        foreach (var text in new[] { "{\"nested\":{\"key\":1,\"key\":2}}", "{\"array\":[{\"key\":1,\"key\":2}]}" })
        {
            MessageException? error = null;
            try { CoreProfileOptions.ParseObject(text, "Dial"); }
            catch (MessageException caught) { error = caught; }
            Check(error?.Message.Contains("duplicate", StringComparison.OrdinalIgnoreCase) == true, "Nested object and array duplicate keys are rejected by the production parser.");
        }
        var marker = "parse-payload-" + Guid.NewGuid().ToString("N");
        MessageException? syntax = null;
        try { CoreProfileOptions.ParseObject("{\n\"" + marker + "\": ]", "Tls"); }
        catch (MessageException caught) { syntax = caught; }
        Check(syntax?.Message.Contains("line 2", StringComparison.OrdinalIgnoreCase) == true
            && syntax.Message.Contains("column", StringComparison.OrdinalIgnoreCase) && !syntax.Message.Contains(marker, StringComparison.Ordinal),
            "Production JSON syntax errors include line/column and omit the payload.");
        foreach (var (core, options) in new[]
        {
            (ECoreType.Xray, new CoreProfileOptions { Endpoint = new JsonObject { ["type"] = "wireguard" } }),
            (ECoreType.Xray, new CoreProfileOptions { Tls = new JsonObject { ["engine"] = "go" } }),
            (ECoreType.Singbox, new CoreProfileOptions { FinalMask = new JsonObject { ["tcp"] = new JsonArray() } }),
            (ECoreType.Xray, new CoreProfileOptions { Root = new JsonObject { ["OutBoundDetour"] = new JsonArray() } }),
            (ECoreType.Singbox, new CoreProfileOptions { Root = new JsonObject { ["api"] = new JsonObject() } }),
            (ECoreType.Singbox, new CoreProfileOptions { Root = new JsonObject { ["services"] = new JsonArray(new JsonObject { ["type"] = "api" }) } })
        })
        {
            var rejected = false;
            try { CoreCapabilities.ValidateOptions(options, core); }
            catch (MessageException) { rejected = true; }
            Check(rejected, "The capability validator rejects incompatible and managed core option groups.");
        }
        return Task.CompletedTask;
    }

    private static async Task TestCoreVersions()
    {
        foreach (var core in new[] { ECoreType.Xray, ECoreType.Singbox })
        {
            var version = await RawCore(core, ["version"], null);
            var expected = core == ECoreType.Xray ? CoreCapabilities.XrayVersion : CoreCapabilities.SingboxVersion;
            Check(version.ExitCode == 0 && version.Output.Contains(expected, StringComparison.Ordinal), "The sandbox contains the approved actual " + core + " release " + expected + ".");
            await CoreRuntime.VerifyAsync(core);
            Check(true, "The production version verifier accepts " + core + ".");
        }
        foreach (var server in new Server[] { new NaiveServer(), new Hysteria2Server(), new TUICServer(), new WireGuardServer(), new OpenVPNServer(), new OpenConnectServer() })
        {
            await CoreRuntime.VerifyAsync(ECoreType.Singbox, server);
            Check(true, "The actual sing-box build advertises the required " + server.ConfigType + " feature.");
        }
        var cronet = Path.Combine(Global.NetchDir, "bin", "libcronet.dll");
        File.Move(cronet, cronet + ".held");
        try
        {
            var missing = await ExpectMessage(() => CoreRuntime.VerifyAsync(ECoreType.Singbox, new NaiveServer()));
            Check(missing.Message.Contains("libcronet.dll", StringComparison.Ordinal), "Naive verification identifies its missing companion without starting a connection.");
        }
        finally { File.Move(cronet + ".held", cronet); }
        Check(SandboxCoreProcesses() == 0, "Version checks leave no sandbox core process running.");
    }

    private static JsonObject ValidCoreConfiguration(ECoreType core) => core == ECoreType.Xray
        ? new JsonObject { ["log"] = new JsonObject { ["loglevel"] = "none" }, ["inbounds"] = new JsonArray(),
            ["outbounds"] = new JsonArray(new JsonObject { ["tag"] = "direct", ["protocol"] = "freedom", ["settings"] = new JsonObject() }) }
        : new JsonObject { ["log"] = new JsonObject { ["disabled"] = true }, ["inbounds"] = new JsonArray(),
            ["outbounds"] = new JsonArray(new JsonObject { ["type"] = "direct", ["tag"] = "direct" }) };

    private static async Task TestCoreConfigurations()
    {
        var secret = "private-regression-" + Guid.NewGuid().ToString("N");
        foreach (var core in new[] { ECoreType.Xray, ECoreType.Singbox })
        {
            await CoreRuntime.ValidateConfigurationAsync(core, ValidCoreConfiguration(core));
            Check(true, "The production configuration validator accepts a local-only direct " + core + " configuration.");
            var invalid = ValidCoreConfiguration(core);
            var outbound = invalid["outbounds"]![0]!.AsObject();
            outbound[core == ECoreType.Xray ? "protocol" : "type"] = secret;
            var arguments = core == ECoreType.Xray ? new[] { "run", "-test", "-c", "stdin:" } : new[] { "check", "-c", "stdin" };
            var raw = await RawCore(core, arguments, invalid.ToJsonString());
            Check(raw.ExitCode != 0 && raw.Output.Contains(secret, StringComparison.Ordinal), "The actual invalid-core diagnostic contains the synthetic credential marker in memory.");
            var error = await ExpectMessage(() => CoreRuntime.ValidateConfigurationAsync(core, invalid));
            Check(!error.ToString().Contains(secret, StringComparison.Ordinal), "The production " + core + " exception removes secret-bearing diagnostics.");
            Check(error.Message.Contains("配置检查失败", StringComparison.Ordinal), "The failed " + core + " check returns a useful sanitized validation error.");
        }
        var unknownField = ValidCoreConfiguration(ECoreType.Singbox);
        unknownField["settings_regression_unknown"] = secret;
        var fieldError = await ExpectMessage(() => CoreRuntime.ValidateConfigurationAsync(ECoreType.Singbox, unknownField));
        Check(fieldError.Message.Contains("settings_regression_unknown", StringComparison.Ordinal) && !fieldError.Message.Contains(secret, StringComparison.Ordinal),
            "Restricted unknown-field diagnostics expose the safe field name, never its value.");
        lock (CapturedLog.Events)
            Check(CapturedLog.Events.All(entry => !entry.Contains(secret, StringComparison.Ordinal)), "No core validation log entry contains the synthetic credential marker.");
        Check(SandboxCoreProcesses() == 0, "Successful and failed configuration checks leave no sandbox core process running.");
    }

    private static async Task TestCoreCancellation()
    {
        foreach (var core in new[] { ECoreType.Xray, ECoreType.Singbox })
        {
            using (var canceled = new CancellationTokenSource())
            {
                canceled.Cancel();
                await ExpectCanceled(() => CoreRuntime.VerifyAsync(core, cancellationToken: canceled.Token));
                await ExpectCanceled(() => CoreRuntime.ValidateConfigurationAsync(core, ValidCoreConfiguration(core), canceled.Token));
            }
            var observedPendingCheck = false;
            for (var attempt = 0; attempt < 5 && !observedPendingCheck; attempt++)
            {
                using var cancellation = new CancellationTokenSource();
                var operation = CoreRuntime.ValidateConfigurationAsync(core, ValidCoreConfiguration(core), cancellation.Token);
                if (operation.IsCompleted) { await operation; continue; }
                observedPendingCheck = true;
                cancellation.Cancel();
                await ExpectCanceled(() => operation);
            }
            Check(observedPendingCheck, "Cancellation exercised an in-flight production " + core + " validation task.");
            Check(SandboxCoreProcesses() == 0, "Canceled " + core + " checks reap every sandbox child process.");
        }
    }

    private static async Task<MessageException> ExpectMessage(Func<Task> action)
    {
        try { await action(); }
        catch (MessageException error) { return error; }
        throw new InvalidOperationException("The invalid operation unexpectedly succeeded.");
    }

    private static async Task ExpectCanceled(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { Check(true, "Canceled core operations propagate OperationCanceledException."); return; }
        throw new InvalidOperationException("The canceled operation did not preserve cancellation.");
    }

    private static Task<(int ExitCode, string Output)> RawCore(ECoreType core, string[] arguments, string? input)
    {
        var allowed = arguments.SequenceEqual(new[] { "version" })
            || core == ECoreType.Xray && arguments.SequenceEqual(new[] { "run", "-test", "-c", "stdin:" })
            || core == ECoreType.Singbox && arguments.SequenceEqual(new[] { "check", "-c", "stdin" });
        if (!allowed) throw new InvalidOperationException("Only version and configuration checks are permitted in this harness.");
        return (Task<(int ExitCode, string Output)>)typeof(CoreRuntime).GetMethod("RunAsync", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [core, arguments, input, CancellationToken.None])!;
    }

    private static int SandboxCoreProcesses()
    {
        var count = 0;
        foreach (var name in new[] { "xray", "sing-box" })
        foreach (var process in Process.GetProcessesByName(name))
        using (process)
        {
            try
            {
                if (!process.HasExited && process.MainModule?.FileName?.StartsWith(Path.Combine(Global.NetchDir, "bin") + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase) == true) count++;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        }
        return count;
    }

    private static async Task TestGuardedStop()
    {
        var type = typeof(Netch.Controllers.MainController);
        var controllerField = type.GetField("<ServerController>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic)!;
        var modeField = type.GetField("<ModeController>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic)!;
        Check(controllerField.GetValue(null) == null && modeField.GetValue(null) == null, "The test starts without an actual connection or mode controller.");
        var expected = new FakeController();
        var replacement = new FakeController();
        dynamic semaphore = type.GetField("Lock", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        controllerField.SetValue(null, replacement);
        try
        {
            IDisposable staleLock = await semaphore.EnterAsync();
            try
            {
                var staleStop = Netch.Controllers.MainController.StopAsync(expected);
                Check(staleStop.IsCompletedSuccessfully && !await staleStop, "A stale expected controller is rejected immediately even while the main lock is held.");
            }
            finally { staleLock.Dispose(); }
            Check(replacement.Stops == 0, "A pre-lock mismatch never stops the current controller.");
            controllerField.SetValue(null, expected);
            IDisposable held = await semaphore.EnterAsync();
            Task<bool>? pending = null;
            try
            {
                pending = Netch.Controllers.MainController.StopAsync(expected);
                Check(!pending.IsCompleted, "The guarded stop waits while the production main lock is held.");
                controllerField.SetValue(null, replacement);
            }
            finally { held.Dispose(); }
            Check(!await pending!.WaitAsync(TimeSpan.FromSeconds(5)), "The guarded stop rechecks controller identity after acquiring the lock.");
            Check(expected.Stops == 0 && replacement.Stops == 0
                && ReferenceEquals(Netch.Controllers.MainController.ServerController, replacement), "A lock-wait race cannot stop or clear the replacement controller.");
            Check(await Netch.Controllers.MainController.StopAsync(replacement), "A matching guarded stop succeeds.");
            Check(replacement.Stops == 1 && Netch.Controllers.MainController.ServerController == null
                && Netch.Controllers.MainController.ModeController == null && Netch.Controllers.MainController.Socks5Server == null,
                "A matching guarded stop invokes the fake once and clears its controller state.");
        }
        finally { controllerField.SetValue(null, null); }
    }

    private sealed class FakeController : Netch.Interfaces.IServerController
    {
        public string Name => "Settings regression fake";
        public ushort? Socks5LocalPort { get; set; }
        public string? LocalAddress { get; set; }
        public int Stops { get; private set; }
        public Task<SocksServer> StartAsync(Server server) => throw new InvalidOperationException("Real startup is prohibited in this harness.");
        public Task StopAsync() { Stops++; return Task.CompletedTask; }
    }

    private sealed class MainLayoutProbe : MainForm
    {
        // Exercise real controls without startup updates, services or connections.
        protected override void OnLoad(EventArgs e) { }
    }

    private sealed class BindingProbe : BindingForm
    {
        public void Number<T>(TextBoxBase control, Func<T, bool> check, Action<T> save, object value) => BindTextBox(control, check, save, value);
        public void NullableBoolean(CheckBox control, Action<bool?> save, bool? value) => BindNullableCheckBox(control, save, value);
        public bool IsValid(Control control) => Validate(control);
        public void Save() => SaveBinds();
    }

    private sealed record CaseResult(string Name, bool Passed, int Assertions, long Milliseconds, string? Failure);

    private sealed class MemoryLog : ILogEventSink
    {
        public List<string> Events { get; } = new();
        public void Emit(LogEvent logEvent)
        {
            lock (Events) Events.Add(logEvent.RenderMessage() + " " + logEvent.Exception);
        }
    }
}
