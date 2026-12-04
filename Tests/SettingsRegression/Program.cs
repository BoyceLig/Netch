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
            Console.Error.WriteLine("FAIL " + name + ": " + detail);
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
        Check(typeof(CoreOptionsEditor).GetMethod("ReadOptions") != null && typeof(CoreOptionsEditor).GetMethod("SetOptions") != null,
            "The integrated assembly has the shared core options API.");
        Global.Settings = new Setting();
        using var settings = new SettingForm(null!);
        ShowOffscreen(settings);
        Check(Find<TabControl>(settings, "TabControl").TabPages.Count >= 10, "The integrated settings dialog includes both advanced core pages.");
        Console.WriteLine("Loaded Netch: " + typeof(SettingForm).Assembly.Location);
        Console.WriteLine("Module: " + typeof(SettingForm).Module.ModuleVersionId);
        settings.Close();
        return Task.CompletedTask;
    }

    private static async Task RunAll(bool render)
    {
        await RunCase("nullable numbers and three-state booleans", TestBindings);
        await RunCase("settings draft and cancel isolation", TestDraftIsolation);
        await RunCase("settings validation failure and retry", TestFailedValidation);
        await RunCase("new settings groups bind to the private draft", TestSettingsBindings);
        await RunCase("last outbound DNS deletion", TestOutboundDnsDeletion);
        await RunCase("IPv6 STUN endpoint and port parsing", TestStunParser);
        await RunCase("draft bypass IP modal editor", TestBypassEditor);
        await RunCase("minimum and default settings layouts", () => TestLayouts(render));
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

    private static string Snapshot(Setting settings)
    {
        var options = Global.NewCustomJsonSerializerOptions();
        options.Converters.Add(new Netch.JsonConverter.ServerConverterWithTypeDiscriminator());
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        return JsonSerializer.Serialize(settings, options);
    }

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

    private static T RowControl<T>(Control parent, string title) where T : Control
    {
        var label = Descendants(parent).OfType<Label>().Single(control => control.Text == title);
        var table = (TableLayoutPanel)label.Parent!;
        return (T)table.GetControlFromPosition(1, table.GetRow(label))!;
    }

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

    private static Task TestDraftIsolation()
    {
        var live = SeedSettings();
        var before = Snapshot(live);
        using var form = new SettingForm(null!);
        ShowOffscreen(form);
        var draft = Field<Setting>(form, "_settings");
        Check(!ReferenceEquals(live, draft), "The settings form owns a private Setting.");
        Check(!ReferenceEquals(live.TUNTAP, draft.TUNTAP) && !ReferenceEquals(live.TUNTAP.BypassIPs, draft.TUNTAP.BypassIPs), "TUN settings and bypass lists are deep copied.");
        Check(!ReferenceEquals(live.V2RayConfig.Advanced.Dial, draft.V2RayConfig.Advanced.Dial), "Nested advanced JSON is deep copied.");
        Check(!ReferenceEquals(live.Server[0], draft.Server[0]) && !ReferenceEquals(live.Subscription[0], draft.Subscription[0])
            && !ReferenceEquals(live.Profiles[0], draft.Profiles[0]), "Server, subscription and profile draft entries do not alias live entries.");
        draft.V2RayConfig.Advanced.Dial!["tcpNoDelay"] = false;
        draft.TUNTAP.BypassIPs.Add("198.51.100.0/24");
        draft.Server[0].XrayOptions.Dial!["tcpNoDelay"] = false;
        Find<TextBox>(form, "Socks5PortTextBox").Text = "31001";
        Find<CheckBox>(form, "AllowDevicesCheckBox").Checked = true;
        Field<CoreOptionsEditor>(form, "_singboxOptions").SetOptions(new CoreProfileOptions { Dial = new JsonObject { ["tcp_fast_open"] = false } });
        form.Close();
        Check(ReferenceEquals(Global.Settings, live) && Snapshot(live) == before, "Closing after nested and UI edits leaves live settings byte-for-byte unchanged.");
        Check(!File.Exists(Configuration.FileFullName), "Cancel never writes settings.");
        return Task.CompletedTask;
    }

    private static Task TestFailedValidation()
    {
        var live = SeedSettings();
        var before = Snapshot(live);
        using var form = new SettingForm(null!);
        ShowOffscreen(form);
        var port = Find<TextBox>(form, "Socks5PortTextBox");
        port.Text = "65536";
        Invoke(form, "ControlButton_Click", form, EventArgs.Empty);
        Check(ReferenceEquals(Global.Settings, live) && Snapshot(live) == before, "Basic validation failure never publishes UI edits.");
        Check(Find<TabControl>(form, "TabControl").SelectedTab!.Name == "GeneralTabPage", "Basic validation selects the failing tab.");
        Check(!form.IsDisposed && Find<Button>(form, "ControlButton").Enabled, "Basic failure leaves the dialog editable.");
        port.Text = "31001";
        var basicFailures = (List<Control>)Invoke(form, "GetInvalidateValueControls")!;
        Check(basicFailures.Count == 0, "Corrected basic settings validate: " + string.Join(", ", basicFailures.Select(control => control.Name + "=" + control.Text)));
        var xray = Field<CoreOptionsEditor>(form, "_xrayOptions");
        Find<TextBox>(xray, "RootJsonTextBox").Text = "{\"outbounds\":[]}";
        Invoke(form, "ControlButton_Click", form, EventArgs.Empty);
        Check(Find<TabControl>(form, "TabControl").SelectedTab == Field<TabPage>(form, "_xrayAdvancedPage"), "Xray validation keeps its page selected.");
        Check(Field<Label>(xray, "_error").Text.Contains("Root.outbounds", StringComparison.Ordinal), "The rejected Xray field is identified in the editor.");
        Check(Snapshot(live) == before && ReferenceEquals(Global.Settings, live), "Advanced failure never publishes the draft.");
        Find<TextBox>(xray, "RootJsonTextBox").Text = "";
        var singbox = Field<CoreOptionsEditor>(form, "_singboxOptions");
        Find<TextBox>(singbox, "DialJsonTextBox").Text = "{\"tcp_fast_open\":\"invalid\"}";
        Invoke(form, "ControlButton_Click", form, EventArgs.Empty);
        Check(Find<TabControl>(form, "TabControl").SelectedTab == Field<TabPage>(form, "_singboxAdvancedPage"), "Sing-box validation selects its own advanced page.");
        Check(Field<Label>(singbox, "_error").Text.Contains("Dial.tcp_fast_open", StringComparison.Ordinal), "The rejected sing-box field is identified in the editor.");
        Check(Snapshot(live) == before && ReferenceEquals(Global.Settings, live), "Retry with a different invalid page still leaves live settings unchanged.");
        Check(!File.Exists(Configuration.FileFullName), "Validation failures never start persistence.");
        form.Close();
        return Task.CompletedTask;
    }

    private static Task TestSettingsBindings()
    {
        var live = SeedSettings();
        var before = Snapshot(live);
        using var form = new SettingForm(null!);
        ShowOffscreen(form);
        RowControl<TextBox>(form, "并发连接数").Text = "";
        RowControl<TextBox>(form, "XUDP 并发数").Text = "-1";
        RowControl<TextBox>(form, "空闲超时（秒）").Text = "";
        RowControl<TextBox>(form, "健康检查超时（秒）").Text = "15";
        RowControl<TextBox>(form, "初始窗口（字节，仅 Xray）").Text = "0";
        RowControl<CheckBox>(form, "无流时发送保活").CheckState = CheckState.Indeterminate;
        RowControl<TextBox>(form, "多路复用最大连接数").Text = "0";
        RowControl<CheckBox>(form, "多路复用 Padding").CheckState = CheckState.Unchecked;
        var hop = RowControl<TextBox>(form, "跳端口间隔（秒，至少 5 秒）");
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
        Check(draft.V2RayConfig.Mux4RayItem.Concurrency == null && draft.V2RayConfig.Mux4RayItem.XudpConcurrency == -1, "New Xray Mux fields save null and -1 distinctly.");
        Check(draft.V2RayConfig.GrpcItem.IdleTimeout == null && draft.V2RayConfig.GrpcItem.HealthCheckTimeout == 15
            && draft.V2RayConfig.GrpcItem.InitialWindowsSize == 0 && draft.V2RayConfig.GrpcItem.PermitWithoutStream == null, "New gRPC fields preserve nullable defaults.");
        Check(draft.SingboxConfig.Mux4SboxItem.MaxConnections == 0 && draft.SingboxConfig.Mux4SboxItem.Padding == false, "Sing-box Mux fields bind to its own draft group.");
        Check(draft.HysteriaItem.HopInterval == 5 && draft.TUNTAP.EnableIPv6 && draft.TUNTAP.IPv6PrefixLength == 64, "Hysteria and IPv6 controls bind their draft models.");
        Check(Snapshot(live) == before, "Saving form bindings alone does not mutate live settings.");
        form.Close();
        return Task.CompletedTask;
    }

    private static Task TestOutboundDnsDeletion()
    {
        var live = SeedSettings();
        using var form = new SettingForm(null!);
        ShowOffscreen(form);
        var draft = Field<Setting>(form, "_settings");
        Invoke(form, "OutboundDNSDeleteCurrentPictureBox_Click", form, EventArgs.Empty);
        var combo = Find<ComboBox>(form, "OutboundDNSComboBox");
        Check(draft.OutboundDNSs.Count == 0 && draft.OutboundDNS == "" && combo.Items.Count == 0 && combo.Text == "", "Deleting the last DNS leaves an empty, consistent draft and UI.");
        Invoke(form, "OutboundDNSDeleteCurrentPictureBox_Click", form, EventArgs.Empty);
        Check(draft.OutboundDNSs.Count == 0, "Deleting again is harmless.");
        combo.Text = "198.51.100.53";
        Invoke(form, "OutboundDNSAddCurrentPictureBox_Click", form, EventArgs.Empty);
        Check(draft.OutboundDNSs.SequenceEqual(new[] { "198.51.100.53" }), "A DNS entry can be added after the list becomes empty.");
        draft.OutboundDNSs.Add("203.0.113.53");
        combo.Text = "198.51.100.53";
        Invoke(form, "OutboundDNSDeleteCurrentPictureBox_Click", form, EventArgs.Empty);
        Check(draft.OutboundDNS == "203.0.113.53" && combo.Text == draft.OutboundDNS, "Deleting the current DNS selects the remaining entry.");
        Check(live.OutboundDNSs.SequenceEqual(new[] { "192.0.2.53" }), "DNS draft editing never changes the live list.");
        form.Close();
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
        SeedSettings();
        using var form = new SettingForm(null!);
        ShowOffscreen(form);
        var defaultSize = form.Size;
        var tabs = Find<TabControl>(form, "TabControl");
        var report = new List<object>();
        foreach (var (name, size) in new[] { ("default", defaultSize), ("minimum", form.MinimumSize) })
        {
            form.Size = size;
            form.PerformLayout();
            Application.DoEvents();
            var save = Find<Button>(form, "ControlButton");
            Check(form.RectangleToScreen(form.ClientRectangle).Contains(save.RectangleToScreen(save.ClientRectangle)), "Save stays fully visible at the " + name + " size.");
            foreach (TabPage page in tabs.TabPages)
            {
                tabs.SelectedTab = page;
                page.PerformLayout();
                form.Update();
                Application.DoEvents();
                var tabIndex = tabs.TabPages.IndexOf(page);
                Check(tabs.ClientRectangle.Contains(tabs.GetTabRect(tabIndex)), "Tab header remains accessible at " + name + ": " + page.Text);
                Check(page.Width >= 400 && page.Height >= 300, "Each settings tab has usable content space at " + name + ": " + page.Text);
                if (page == Field<TabPage>(form, "_xrayAdvancedPage") || page == Field<TabPage>(form, "_singboxAdvancedPage"))
                {
                    var editor = page.Controls.OfType<CoreOptionsEditor>().Single();
                    Check(editor.Width <= page.ClientSize.Width && editor.Height <= page.ClientSize.Height, "Advanced editor fits its page at " + name + ": " + page.Text);
                    Check(Descendants(editor).OfType<TabPage>().Count() == 11, "Advanced page exposes all eleven option groups.");
                }
                foreach (var stack in page.Controls.OfType<FlowLayoutPanel>())
                {
                    foreach (Control section in stack.Controls)
                    {
                        stack.ScrollControlIntoView(section);
                        Application.DoEvents();
                        Check(section.Width <= stack.ClientSize.Width - stack.Padding.Horizontal, "Settings section fits the horizontal viewport at " + name + ": " + section.Text);
                        foreach (var table in Descendants(section).OfType<TableLayoutPanel>())
                        foreach (Control control in table.Controls)
                        {
                            Check(control.Left >= 0 && control.Right <= table.ClientSize.Width, "Table control fits its columns at " + name + ": " + control.Text);
                            Check(control.Top >= 0 && control.Bottom <= table.ClientSize.Height, "Table control fits its row height at " + name + ": " + control.Text);
                            if (control is TextBoxBase or ComboBox)
                                Check(control.Width >= 70 && control.Height >= 20, "Editable settings retain usable bounds at " + name + ": " + control.Name);
                            if (control is CheckBox && control.AutoSize)
                                Check(control.Width >= control.GetPreferredSize(Size.Empty).Width, "Checkbox caption is not clipped at " + name + ": " + control.Text);
                        }
                    }
                    stack.AutoScrollPosition = Point.Empty;
                }
                if (page.Name == "WinTUNTabPage")
                {
                    foreach (var field in new[] { "EnableIPv6CheckBox", "TUNTAPIPv6AddressTextBox", "TUNTAPIPv6GatewayTextBox", "TUNTAPIPv6PrefixTextBox" })
                    {
                        var control = page.Controls.Find(field, true).Single();
                        Check(control.Parent!.ClientRectangle.Contains(control.Bounds), "The new IPv6 control fits its group at " + name + ": " + field);
                        Check(page.RectangleToScreen(page.ClientRectangle).Contains(control.RectangleToScreen(control.ClientRectangle)), "The IPv6 control is visible in the settings viewport at " + name + ": " + field);
                    }
                }
                if (page.Name == "OtherTabPage")
                {
                    var boost = page.Controls.OfType<CheckBox>().Single();
                    page.ScrollControlIntoView(boost);
                    Check(page.ClientRectangle.Contains(boost.Bounds), "The new process-boost setting can be scrolled fully into view at " + name + ".");
                    Check(page.Controls.Cast<Control>().Where(control => control != boost).All(control => !control.Bounds.IntersectsWith(boost.Bounds)),
                        "The new process-boost setting does not overlap another settings container at " + name + ".");
                    page.AutoScrollPosition = Point.Empty;
                }
                report.Add(new { Size = name, Page = page.Text, Width = page.Width, Height = page.Height,
                    Controls = Descendants(page).Where(control => control.Visible).Select(control => new
                    { control.Name, Type = control.GetType().Name, control.Text, control.Left, control.Top, control.Width, control.Height }).ToArray() });
                if (render)
                {
                    using var image = new Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
                    image.Save(Path.Combine(ArtifactDirectory, $"settings-{name}-{tabIndex:D2}.png"));
                }
            }
        }
        File.WriteAllText(Path.Combine(ArtifactDirectory, "layout.json"), JsonSerializer.Serialize(new { Pages = report, Failures = failures }, new JsonSerializerOptions { WriteIndented = true }));
        form.Close();
        if (failures.Count > 0) Program.Check(false, string.Join(Environment.NewLine, failures));
        return Task.CompletedTask;
    }

    private static async Task TestAtomicPreferences()
    {
        var live = SeedSettings();
        live.Socks5LocalPort = 31000;
        live.ProfileCount = 100;
        var stale = live.DeepCopy();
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
            Check(first.RootElement.GetProperty("Server").GetArrayLength() == 2, "The initial JSON is complete and contains the live server list.");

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
                    if (root.GetProperty("Socks5LocalPort").GetInt32() - 31000 != root.GetProperty("ProfileCount").GetInt32() - 100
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
                stale.Socks5LocalPort = (ushort)(31000 + generation);
                stale.ProfileCount = 100 + generation;
                stale.OutboundDNSs = Enumerable.Range(0, 1000).Select(index => $"192.0.2.53-generation-{generation}-entry-{index}").ToList();
                Check(await Configuration.SavePreferencesAsync(stale), "Atomic preferences replacement succeeds for generation " + generation);
                var published = Global.Settings;
                Check(ReferenceEquals(published.Server, servers) && ReferenceEquals(published.Subscription, subscriptions)
                    && ReferenceEquals(published.Profiles, profiles), "Preferences commits preserve the exact live list objects.");
                Check(published.ServerComboBoxSelectedIndex == 1 && published.ModeComboBoxSelectedIndex == 6,
                    "Preferences commits preserve both live selection indices.");
                Check(published.Socks5LocalPort == 31000 + generation && published.ProfileCount == 100 + generation,
                    "Successful persistence publishes the accepted preferences generation.");
            }
        }
        finally { stopReader.Cancel(); await reader; }
        Check(readerSamples > 0 && readerErrors.IsEmpty, "Concurrent readers always observe complete, consistent JSON across atomic replacements.");
        Check(!File.Exists(Configuration.FileFullName + ".tmp"), "Successful writes leave no temporary settings file.");
        using var backup = JsonDocument.Parse(await File.ReadAllTextAsync(Configuration.FileFullName + ".bak"));
        Check(backup.RootElement.GetProperty("Socks5LocalPort").GetInt32() == 31004, "The backup contains the previous complete generation.");
        using var final = JsonDocument.Parse(await File.ReadAllTextAsync(Configuration.FileFullName));
        Check(final.RootElement.GetProperty("Socks5LocalPort").GetInt32() == 31005
            && final.RootElement.GetProperty("ServerComboBoxSelectedIndex").GetInt32() == 1
            && final.RootElement.GetProperty("ModeComboBoxSelectedIndex").GetInt32() == 6, "The final persisted snapshot contains the accepted preferences and live indices.");
        Check(final.RootElement.GetProperty("Server")[1].GetProperty("Remarks").GetString() == "added while dialog open"
            && final.RootElement.GetProperty("Profiles")[1].GetProperty("Index").GetInt32() == 11, "Stale draft collections cannot overwrite newly added live entries.");
        Console.WriteLine("Atomic reader samples: " + readerSamples);
    }

    private static async Task TestFailedWrites()
    {
        var live = Global.Settings;
        var before = Snapshot(live);
        var oldFile = await File.ReadAllBytesAsync(Configuration.FileFullName);
        var oldBackup = await File.ReadAllBytesAsync(Configuration.FileFullName + ".bak");
        var candidate = live.DeepCopy();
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
                Check(Field<Setting>(form, "_settings").Socks5LocalPort == 32002, "The private draft preserves edits after failed persistence.");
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
