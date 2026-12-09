using System.Diagnostics;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Netch;
using Netch.Enums;
using Netch.Forms;
using Netch.Models;
using Netch.Models.Modes.ProcessMode;
using Netch.Models.Modes.TunMode;
using Netch.Servers;
using Netch.Utils;

namespace UiSmoke;

internal static class Program
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly object ReportLock = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    private static readonly Report Result = new();
    private static string _output = "";
    private static MainForm? _main;
    private static int _capture;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            RequireSandbox(args); // Must precede any Global access or form construction.
            using var watchdog = new System.Threading.Timer(_ =>
            {
                RecordException("watchdog", new TimeoutException("UI thread did not finish within 180 seconds."));
                SaveReport();
                Environment.Exit(1);
            }, null, TimeSpan.FromSeconds(180), Timeout.InfiniteTimeSpan);
            Check(Environment.UserInteractive && Screen.AllScreens.Length > 0, "interactive Windows desktop");
            var desktop = OpenInputDesktop(0, false, 0x0101);
            Check(desktop != IntPtr.Zero, "input desktop is accessible (unlocked interactive session required)");
            CloseDesktop(desktop);
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Control.CheckForIllegalCrossThreadCalls = true;
            Application.ThreadException += (_, e) => RecordException("UI thread", e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                RecordException("unhandled", e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject.ToString()));
                SaveReport();
            };
            Seed();
            Case("main selectors and profiles", MainScenario);
            Case("all settings navigation and draft isolation", SettingsScenario);
            Case("About identity and author credits", AboutScenario);
            Case("subscription selection and in-memory edits", SubscriptionScenario);
            Case("SOCKS node editor", () => NodeScenario(new SocksServer { Address = "192.0.2.10", Port = 1080,
                Remarks = "Smoke SOCKS / 测试", Username = "synthetic-user", Core = ECoreType.Singbox }, server => new SocksForm((SocksServer)server), "UsernameTextBox"));
            Case("VMess node editor", () => NodeScenario(new VMessServer { Address = "192.0.2.20", Port = 443,
                Remarks = "Smoke VMess / 测试", Password = "11111111-2222-3333-4444-555555555555", Core = ECoreType.Xray }, server => new VMessForm((VMessServer)server), "UserIdTextBox"));
            Case("no configuration persistence and unchanged common assembly", () =>
            {
                Check(!Directory.Exists(Path.Combine(Application.StartupPath, "data")), "no data directory was created");
                Check(!File.Exists(Configuration.FileFullName), "no configuration file was written");
                VerifyAssembly();
            });
        }
        catch (Exception ex) { RecordException("harness", ex); }
        finally
        {
            // Dispose bypasses normal MainForm exit/stop/save and Subscription FormClosing saves.
            try { _main?.Dispose(); }
            catch (Exception ex) { RecordException("main disposal", ex); }
            Result.CompletedUtc = DateTime.UtcNow;
            SaveReport();
        }
        Console.WriteLine($"{Result.Status.ToUpperInvariant()}: {Result.Checks.Count} checks; {Result.Captures.Count} captures. Evidence: {_output}");
        return Result.Status == "pass" ? 0 : 1;
    }

    private static void RequireSandbox(string[] args)
    {
        if (args.Length != 2 || args[0] != "--output" || !Path.IsPathFullyQualified(args[1]))
            throw new ArgumentException("Use Run.ps1; host arguments: --output <absolute evidence directory>.");
        var startup = Path.GetFullPath(AppContext.BaseDirectory);
        var temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!startup.StartsWith(temp, StringComparison.OrdinalIgnoreCase) || Directory.Exists(Path.Combine(startup, "data")))
            throw new InvalidOperationException("A fresh temporary startup sandbox is required.");
        var marker = JsonSerializer.Deserialize<Marker>(File.ReadAllText(Path.Combine(startup, ".ui-smoke-sandbox.json")), Json)
            ?? throw new InvalidOperationException("Missing sandbox provenance.");
        var output = Path.GetFullPath(args[1]);
        if (!string.Equals(output, Path.GetFullPath(marker.OutputPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Output path does not match sandbox marker.");
        var initial = JsonSerializer.Deserialize<Report>(File.ReadAllText(Path.Combine(output, "summary.json")), Json)!;
        if (initial.RunId != marker.RunId || initial.Captures.Count != 0 || initial.Status != "fail")
            throw new InvalidOperationException("Evidence directory was already used or belongs to a different run.");
        using (new FileStream(Path.Combine(output, ".ui-smoke-claimed"), FileMode.CreateNew)) { }
        _output = output;
        Result.RunId = marker.RunId;
        Result.AssemblyPath = marker.AssemblyPath;
        Result.AssemblySha256 = marker.AssemblySha256;
        Result.StartupPath = startup;
        Result.OutputPath = output;
        Directory.CreateDirectory(Path.Combine(output, "captures"));
        Result.ManualLimitations.AddRange([
            "MainForm_Load and MainForm_FormClosing are detached. Program.Main, elevation, singleton listener, normal startup/exit and startup registration are NOT tested.",
            "SubscriptionForm_FormClosing is detached. No settings Save, node Save, configuration persistence, subscription update, URL or export actions are invoked.",
            "No proxy start/stop, latency tests, cores, drivers, firewall, DNS, routing or other network operations are exercised.",
            "Only SOCKS and VMess protocol editors are covered here; the separate integrated node/settings regression suites cover deeper behavior.",
            "Captures use real WinForms DrawToBitmap at the current desktop DPI. Other actual Windows DPI settings, tray/taskbar behavior, native popup rendering and visual review remain manual."
        ]);
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static void VerifyAssembly()
    {
        Result.SourceAssemblySha256 = Hash(Result.AssemblyPath);
        var loaded = typeof(MainForm).Assembly.Location;
        Result.LoadedAssemblyPath = loaded;
        Result.LoadedAssemblySha256 = Hash(loaded);
        Check(Result.SourceAssemblySha256 == Result.AssemblySha256 && Result.LoadedAssemblySha256 == Result.AssemblySha256,
            "source and loaded Netch SHA256 match the common assembly");
        Check(Path.GetFullPath(loaded).StartsWith(Result.StartupPath, StringComparison.OrdinalIgnoreCase), "Netch is loaded from the startup sandbox");
    }

    private static void Seed()
    {
        VerifyAssembly();
        Check(Path.GetFullPath(Global.NetchDir).TrimEnd('\\') == Result.StartupPath.TrimEnd('\\'), "Global.NetchDir equals the startup sandbox");
        Check(Path.GetFullPath(Configuration.FileFullName).StartsWith(Result.StartupPath, StringComparison.OrdinalIgnoreCase), "configuration path is confined to the sandbox");
        Global.Settings = new Setting { Language = "en-US", DetectionTick = 0, StartedPingInterval = -1,
            StartWhenOpened = false, RunAtStartup = false, StopWhenExited = false, ExitWhenClosed = false,
            CheckUpdateWhenOpened = false, UpdateServersWhenOpened = false, NoSupportDialog = true,
            ServerComboBoxSelectedIndex = 0, ModeComboBoxSelectedIndex = 0, ProfileCount = 4 };
        Global.Settings.Server.Add(new SocksServer { Address = "192.0.2.1", Port = 1080, Remarks = "Tokyo synthetic / 东京 测试", Group = "Smoke A" });
        Global.Settings.Server.Add(new VMessServer { Address = "192.0.2.2", Port = 443, Remarks = "London synthetic long node label with TLS transport", Group = "Smoke B" });
        Global.Settings.Subscription.Add(new Subscription { Remark = "Smoke A", Link = "https://example.invalid/a", UserAgent = "SyntheticAgent/1.0", Enable = true });
        Global.Settings.Subscription.Add(new Subscription { Remark = "Smoke B", Link = "https://example.invalid/b", Enable = false });
        Global.Modes.Clear();
        Global.Modes.Add(new Redirector { Remark = new() { ["en"] = "Synthetic process mode", ["zh-CN"] = "测试进程模式" } });
        Global.Modes.Add(new TunMode { Remark = new() { ["en"] = "Synthetic TUN mode" } });
        i18N.Load("en-US");
        DelayTestHelper.Enabled = false;
    }

    private static void MainScenario()
    {
        _main = Global.MainForm;
        var load = typeof(MainForm).GetMethod("MainForm_Load", Members) ?? throw new MissingMethodException("MainForm_Load");
        _main.Load -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), _main, load);
        var closing = typeof(MainForm).GetMethod("MainForm_FormClosing", Members)!;
        _main.FormClosing -= (FormClosingEventHandler)Delegate.CreateDelegate(typeof(FormClosingEventHandler), _main, closing);
        Field<NotifyIcon>(_main, "NotifyIcon").Visible = false;
        Call(_main, "LoadServers");
        _main.LoadModes();
        Call(_main, "TranslateControls");
        Call(_main, "LoadProfiles");
        DelayTestHelper.Enabled = false;
        Show(_main);
        var server = Find<SearchableSelector>(_main, "ServerComboBox");
        var mode = Find<SearchableSelector>(_main, "ModeComboBox");
        Check(server.Items.Count == 2 && server.SelectedIndex == 0 && mode.Items.Count == 2 && mode.SelectedIndex == 0, "main synthetic selectors are populated and selected");
        foreach (var name in new[] { "ServerComboBox", "ModeComboBox", "SettingsButton", "ControlButton" }) Reachable(Find<Control>(_main, name));
        Sizes(_main, size => Capture(_main, "main-" + size));
        var selected = server.SelectedItem;
        server.Focus();
        server.DroppedDown = true;
        Pump();
        Check(server.DroppedDown && server.SearchTextBox.Focused, "server dropdown opens with keyboard search focus");
        server.SearchTextBox.Text = "Tokyo";
        Pump();
        Check(server.FilteredItems.Count == 1 && ReferenceEquals(server.SelectedItem, selected), "filter narrows results without committing selection");
        Capture(server.SearchTextBox.Parent!, "main-server-filter-popup");
        server.DroppedDown = false;
        Global.Settings.ProfileCount = 12;
        Call(_main, "LoadProfiles");
        Check(Find<TableLayoutPanel>(_main, "ProfileTable").Controls.Count == 12, "main creates all twelve profile buttons");
        var content = Find<FlowLayoutPanel>(_main, "flowLayoutPanel1");
        Check(content.Bottom <= Find<StatusStrip>(_main, "StatusStrip").Top, "main profiles stay above the status strip");
        Capture(_main, "main-profiles-12");
        Global.Settings.ProfileCount = 4;
        Call(_main, "LoadProfiles");
        i18N.Load("zh-CN");
        Call(_main, "TranslateControls");
        Capture(_main, "main-zh-CN");
        i18N.Load("en-US");
        Call(_main, "TranslateControls");
        DelayTestHelper.Enabled = false;
    }

    private static void SettingsScenario()
    {
        var live = Global.Settings;
        var original = live.CheckUpdateWhenOpened;
        using (var form = new SettingForm(_main!))
        {
            Show(form);
            var root = Find<TabControl>(form, "TabControl");
            Check(root.TabPages.Cast<TabPage>().Select(p => p.Name).SequenceEqual(new[] { "GeneralTabPage", "NetworkTabPage", "ModesTabPage", "CoreTabPage" }), "settings expose all four primary navigation pages");
            var update = Find<CheckBox>(form, "CheckUpdateWhenOpenedCheckBox");
            Reveal(update);
            update.Checked = !original;
            Check(ReferenceEquals(Global.Settings, live) && live.CheckUpdateWhenOpened == original, "settings edits affect only the private draft");
            Sizes(form, size =>
            {
                foreach (TabPage page in root.TabPages)
                {
                    root.SelectedTab = page;
                    Pump();
                    if (page.Name == "CoreTabPage")
                    {
                        var cores = Find<TabControl>(form, "CoreTabControl");
                        Check(cores.TabPages.Count == 3, "settings expose Xray, sing-box and Mihomo pages");
                        foreach (TabPage core in cores.TabPages)
                        {
                            cores.SelectedTab = core;
                            SettingsPage(form, "settings-" + size + "-" + core.Name);
                        }
                    }
                    else SettingsPage(form, "settings-" + size + "-" + page.Name);
                }
                Reachable(Find<Button>(form, "ControlButton"));
                Reachable(Find<Button>(form, "CancelSettingsButton"));
            });
        }
        Check(ReferenceEquals(Global.Settings, live) && live.CheckUpdateWhenOpened == original, "disposing settings discards draft changes");
    }

    private static void SettingsPage(Form form, string name)
    {
        Pump();
        var sections = Descendants(form).Where(c => c.GetType().Name == "SettingsSection" && c.Visible).ToArray();
        foreach (var section in sections)
        {
            var expanded = section.GetType().GetProperty("Expanded")!;
            if (!(bool)expanded.GetValue(section)!)
                section.Controls.Find("HeaderButton", false).OfType<Button>().Single().PerformClick();
            Check((bool)expanded.GetValue(section)!, "settings section expands: " + section.Name);
        }
        var scrolls = Descendants(form).OfType<ScrollableControl>().Where(c => c.Visible && c.AutoScroll).ToArray();
        foreach (var scroll in scrolls) scroll.AutoScrollPosition = Point.Empty;
        Capture(form, name + "-top");
        foreach (var section in sections)
        {
            var field = Descendants(section).LastOrDefault(c => c.Visible && c.Enabled && c.TabStop && c is TextBoxBase or ComboBox or CheckBox or RadioButton);
            if (field != null) { Reveal(field); Reachable(field); }
        }
        Capture(form, name + "-end");
    }

    private static void AboutScenario()
    {
        using var form = new AboutForm();
        var author = Find<Label>(form, "AuthorLabel");
        var original = author.Text;
        Show(form);
        Check(original.Contains("Boyce Lig", StringComparison.Ordinal) && author.Text == original, "About preserves the existing Boyce Lig author credit");
        Check(Find<Label>(form, "TitleLabel").Text == "Netch", "About identifies Netch");
        Check(Find<Label>(form, "VersionLabel").Text.Contains(Netch.Controllers.UpdateChecker.Version, StringComparison.Ordinal), "About displays the application version");
        foreach (var name in new[] { "AuthorLabel", "VersionLabel", "DotNetLabel", "GitHubLabel", "ChannelLabel", "CloseButton" }) Reachable(Find<Control>(form, name));
        Sizes(form, size => Capture(form, "about-" + size));
    }

    private static void SubscriptionScenario()
    {
        using var form = new SubscriptionForm();
        var closing = typeof(SubscriptionForm).GetMethod("SubscriptionForm_FormClosing", Members)!;
        form.FormClosing -= (FormClosingEventHandler)Delegate.CreateDelegate(typeof(FormClosingEventHandler), form, closing);
        Show(form);
        var list = Find<ListView>(form, "SubscriptionLinkListView");
        Check(list.Items.Count == 2, "subscription list contains both synthetic rows");
        list.Items[0].Selected = true;
        list.Items[0].Focused = true;
        Pump();
        Check(Find<TextBox>(form, "RemarkTextBox").Text == "Smoke A" && Find<TextBox>(form, "LinkTextBox").Text == "https://example.invalid/a", "selecting a subscription fills the editor");
        foreach (var name in new[] { "RemarkTextBox", "LinkTextBox", "UserAgentComboBox", "AddButton", "UnselectButton", "SubscriptionLinkListView" }) Reachable(Find<Control>(form, name));
        Sizes(form, size => Capture(form, "subscriptions-" + size));
        list.Items[0].Checked = false;
        Pump();
        Check(!Global.Settings.Subscription[0].Enable, "subscription check state updates synthetic in-memory settings");
        list.Items[0].Checked = true;
        Find<Button>(form, "UnselectButton").PerformClick();
        Pump();
        Check(list.SelectedIndices.Count == 0 && Find<TextBox>(form, "RemarkTextBox").Text.Length == 0, "Unselect clears selection and the editor");
        Capture(form, "subscriptions-unselected");
    }

    private static void NodeScenario(Server source, Func<Server, ServerForm> create, string protocolField)
    {
        var original = source.Remarks;
        using (var form = create(source))
        {
            Show(form);
            Check(Find<TextBox>(form, "AddressTextBox").Text == source.Address, "node editor loads source address");
            Check(!ReferenceEquals(form.Server, source), "node editor owns a separate draft");
            Reveal(Find<Control>(form, protocolField));
            Reachable(Find<Control>(form, protocolField));
            Find<TextBox>(form, "RemarkTextBox").Text = "Changed synthetic draft";
            Check(source.Remarks == original, "editing node text leaves the source untouched");
            var tabs = Field<TabControl>(form, "_tabs");
            Check(tabs.TabPages.Count >= 2, "node editor exposes basic and advanced pages");
            Sizes(form, size =>
            {
                foreach (TabPage page in tabs.TabPages)
                {
                    tabs.SelectedTab = page;
                    Pump();
                    Check(page.Visible && page.Controls.Count > 0, "node page materializes: " + page.Text);
                    Capture(form, source.ConfigType + "-" + size + "-tab" + tabs.SelectedIndex);
                    var field = Descendants(page).LastOrDefault(c => c.Visible && c.Enabled && c.TabStop && c is TextBoxBase or ComboBox);
                    if (field != null) { Reveal(field); Reachable(field); }
                }
                Reachable(Find<Button>(form, "ControlButton"));
                Reachable(Find<Button>(form, "CancelButton"));
            });
        }
        Check(source.Remarks == original, "disposing node editor leaves source unchanged");
    }

    private static void Show(Form form)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(Screen.PrimaryScreen!.WorkingArea.Left + 12, Screen.PrimaryScreen.WorkingArea.Top + 12);
        form.Show();
        Pump();
        Check(form.IsHandleCreated && form.Visible, "form is shown: " + form.GetType().Name);
    }

    private static void Sizes(Form form, Action<string> capture)
    {
        var original = form.Size;
        form.WindowState = FormWindowState.Normal;
        capture("default");
        if (form.FormBorderStyle is not (FormBorderStyle.Sizable or FormBorderStyle.SizableToolWindow))
        {
            Result.ManualLimitations.Add(form.GetType().Name + ": minimum/large/maximized captures skipped because the real form is fixed-size.");
            return;
        }
        Check(!form.MinimumSize.IsEmpty, form.GetType().Name + " declares a usable minimum size");
        form.Size = form.MinimumSize;
        Pump();
        Check(form.Size == form.MinimumSize, form.GetType().Name + " reaches its minimum size");
        capture("minimum");
        var work = Screen.FromControl(form).WorkingArea.Size;
        var large = new Size(Math.Max(original.Width, Math.Min(1280, work.Width - 24)), Math.Max(original.Height, Math.Min(900, work.Height - 24)));
        form.Size = large;
        Pump();
        if (form.Size != original) capture("large");
        else Result.ManualLimitations.Add(form.GetType().Name + ": desktop has no distinct large restored size.");
        if (form.MaximizeBox)
        {
            var restored = form.Bounds;
            form.WindowState = FormWindowState.Maximized;
            Pump();
            Check(form.WindowState == FormWindowState.Maximized, form.GetType().Name + " actually enters the maximized state");
            Check(form.Bounds != restored, form.GetType().Name + " maximized bounds differ from restored bounds");
            capture("maximized");
        }
        else Result.ManualLimitations.Add(form.GetType().Name + ": maximize is disabled.");
        form.WindowState = FormWindowState.Normal;
        form.Size = original;
        Pump();
    }

    private static void Reveal(Control control)
    {
        var ancestors = new List<Control>();
        for (Control? current = control; current != null; current = current.Parent) ancestors.Add(current);
        foreach (var ancestor in ancestors.AsEnumerable().Reverse())
        {
            if (ancestor is TabPage page && page.Parent is TabControl tabs) tabs.SelectedTab = page;
            if (ancestor.GetType().Name == "SettingsSection") ancestor.GetType().GetProperty("Expanded")!.SetValue(ancestor, true);
        }
        Pump();
        foreach (var ancestor in ancestors.OfType<ScrollableControl>().Where(c => c.AutoScroll)) ancestor.ScrollControlIntoView(control);
        Pump();
    }

    private static void Reachable(Control control)
    {
        Check(control.Visible && control.Width > 0 && control.Height > 0, "required control visible with geometry: " + control.Name);
        var visible = control.RectangleToScreen(control.ClientRectangle);
        var full = visible;
        for (var parent = control.Parent; parent != null; parent = parent.Parent)
            visible = Rectangle.Intersect(visible, parent.RectangleToScreen(parent.ClientRectangle));
        Check(visible.Width >= Math.Min(full.Width, 80) - 2 && visible.Height >= Math.Min(full.Height, 24) - 2,
            "required control is in the viewport or scroll-reachable: " + control.Name);
        // Only ordinary single-line buttons/labels: custom painted headers, icons,
        // ellipsized lists, text inputs and wrapped labels have different contracts.
        if ((control.GetType() == typeof(Button) || control.GetType() == typeof(Label) || control.GetType() == typeof(LinkLabel))
            && !control.Text.Contains('\n') && !control.Text.Contains('\r')
            && (control is not Label label || label.MaximumSize.Width == 0 && !label.AutoEllipsis)
            && (control is not Button button || !button.AutoEllipsis && button.Image == null))
        {
            var text = TextRenderer.MeasureText(control.Text, control.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            Check(text.Width <= control.ClientSize.Width - control.Padding.Horizontal + 6 && text.Height <= control.ClientSize.Height - control.Padding.Vertical + 4,
                "required control text fits: " + control.Name);
        }
    }

    private static void Capture(Control control, string scenario)
    {
        Pump();
        Check(control.Visible && control.Width > 0 && control.Height > 0, "capture target is rendered: " + scenario);
        var stem = $"{++_capture:D3}-" + string.Concat(scenario.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-'));
        var imagePath = Path.Combine("captures", stem + ".png");
        var layoutPath = Path.Combine("captures", stem + ".txt");
        using (var bitmap = new Bitmap(control.Width, control.Height))
        {
            control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
            bitmap.Save(Path.Combine(_output, imagePath), ImageFormat.Png);
        }
        var dump = new StringBuilder($"{scenario}\nDPI={control.DeviceDpi}; Startup={Application.StartupPath}\n");
        void Dump(Control current, int depth)
        {
            var text = current.Text.Replace("\r", "\\r").Replace("\n", "\\n");
            dump.AppendLine($"{new string(' ', depth * 2)}{current.GetType().Name} [{current.Name}] bounds={current.Bounds} visible={current.Visible} enabled={current.Enabled} tabStop={current.TabStop} font={current.Font.Name}/{current.Font.Size} text={text}");
            if (current is ScrollableControl scroll) dump.AppendLine($"  scroll={scroll.AutoScrollPosition} display={scroll.DisplayRectangle} H={scroll.HorizontalScroll.Visible} V={scroll.VerticalScroll.Visible}");
            if (current is TabControl tabs) dump.AppendLine($"  selectedTab={tabs.SelectedTab?.Name} index={tabs.SelectedIndex}");
            if (current is ListView list) foreach (ListViewItem item in list.Items) dump.AppendLine("  row: " + string.Join(" | ", item.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => s.Text)));
            foreach (Control child in current.Controls) Dump(child, depth + 1);
        }
        Dump(control, 0);
        File.WriteAllText(Path.Combine(_output, layoutPath), dump.ToString(), new UTF8Encoding(false));
        lock (ReportLock) Result.Captures.Add(new(control.GetType().Name, scenario, control.Width, control.Height,
            (control as Form)?.WindowState.ToString() ?? "PopupContent", control.DeviceDpi, imagePath, layoutPath));
        SaveReport();
    }

    private static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));
    private static T Find<T>(Control parent, string name) where T : Control => parent.Controls.Find(name, true).OfType<T>().Single();
    private static T Field<T>(object target, string name) => (T)(target.GetType().GetField(name, Members)?.GetValue(target)
        ?? typeof(ServerForm).GetField(name, Members)?.GetValue(target) ?? throw new MissingFieldException(name));
    private static void Call(object target, string name) => (target.GetType().GetMethod(name, Members) ?? throw new MissingMethodException(name)).Invoke(target, null);
    private static void Pump()
    {
        var watch = Stopwatch.StartNew();
        do { Application.DoEvents(); Thread.Sleep(10); } while (watch.ElapsedMilliseconds < 60);
    }
    private static void Check(bool condition, string detail)
    {
        lock (ReportLock) Result.Checks.Add(new(detail, condition ? "pass" : "fail", detail));
        if (!condition) throw new InvalidOperationException(detail);
    }
    private static void Case(string name, Action action)
    {
        Console.WriteLine("RUN " + name);
        var clock = Stopwatch.StartNew();
        try { action(); lock (ReportLock) Result.Checks.Add(new(name, "pass", $"Completed in {clock.ElapsedMilliseconds} ms")); }
        catch (Exception ex) { RecordException(name, ex); }
    }
    private static void RecordException(string name, Exception ex)
    {
        while (ex is TargetInvocationException { InnerException: not null }) ex = ex.InnerException;
        lock (ReportLock)
        {
            Result.Checks.Add(new(name, "fail", ex.Message));
            Result.Exceptions.Add(name + ": " + ex);
        }
        Console.Error.WriteLine(name + ": " + ex);
    }
    private static void SaveReport()
    {
        if (_output.Length == 0) return;
        lock (ReportLock)
        {
            Result.Status = Result.CompletedUtc != null && Result.Captures.Count > 0 && Result.Exceptions.Count == 0
                && Result.Checks.All(c => c.Status == "pass") && Result.SourceAssemblySha256 == Result.AssemblySha256
                && Result.LoadedAssemblySha256 == Result.AssemblySha256 ? "pass" : "fail";
            File.WriteAllText(Path.Combine(_output, "summary.json"), JsonSerializer.Serialize(Result, Json), new UTF8Encoding(false));
        }
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseDesktop(IntPtr desktop);
    private sealed record Marker(string RunId, string OutputPath, string AssemblyPath, string AssemblySha256);
    private sealed record CheckResult(string Name, string Status, string Detail);
    private sealed record CaptureResult(string Form, string Scenario, int Width, int Height, string WindowState, int Dpi, string Screenshot, string Layout);
    private sealed class Report
    {
        public int SchemaVersion { get; set; } = 1;
        public string Status { get; set; } = "fail";
        public string RunId { get; set; } = "";
        public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
        public DateTime? CompletedUtc { get; set; }
        public string AssemblyPath { get; set; } = "";
        public string AssemblySha256 { get; set; } = "";
        public string SourceAssemblySha256 { get; set; } = "";
        public string LoadedAssemblySha256 { get; set; } = "";
        public string LoadedAssemblyPath { get; set; } = "";
        public string StartupPath { get; set; } = "";
        public string OutputPath { get; set; } = "";
        public List<CheckResult> Checks { get; set; } = [];
        public List<CaptureResult> Captures { get; set; } = [];
        public List<string> Warnings { get; set; } = [];
        public List<string> ManualLimitations { get; set; } = [];
        public List<string> Exceptions { get; set; } = [];
        public string? Error { get; set; }
    }
}
