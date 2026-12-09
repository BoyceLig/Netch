using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Netch;
using Netch.Controllers;
using Netch.Enums;
using Netch.Forms;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;

// Extracted/adapted from the historical temporary Regression harness. Deliberately
// only subscription and issue4 checks: no Guard children, core startup or live app.
internal static class Program
{
    private static int _checks;
    private static readonly List<object> Results = new();
    private static JsonSerializerOptions Options => Global.NewCustomJsonSerializerOptions();
    private static Server Parse(string text) => ShareLink.ParseText(text).Single();
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Options);
    private static void Check(bool condition, string message)
    {
        _checks++;
        if (!condition) throw new InvalidOperationException(message);
    }

    [STAThread]
    private static async Task<int> Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            var directory = Path.GetFullPath(AppContext.BaseDirectory);
            var temporary = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!directory.StartsWith(temporary, StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(Path.Combine(directory, ".historical-app-regression-sandbox")) || Directory.Exists(Path.Combine(directory, "data")))
                throw new InvalidOperationException("Use Run.ps1 to create a fresh temporary sandbox.");
            Directory.SetCurrentDirectory(directory);
            Check(Path.GetFullPath(typeof(Server).Assembly.Location).StartsWith(directory, StringComparison.OrdinalIgnoreCase), "Netch assembly was not copied into sandbox");
            Check(Path.GetFullPath(Global.NetchDir).TrimEnd('\\') == directory.TrimEnd('\\'), "Netch paths escaped process sandbox");
            var artifacts = Path.Combine(directory, "artifacts");
            Directory.CreateDirectory(artifacts);
            var failures = 0;
            foreach (var (name, run) in new (string, Func<string, Task>)[]
            {
                ("historical subscriptions", CheckSubscriptionsAsync),
                ("subscription editor and User-Agent presets", CheckSubscriptionEditorAsync),
                ("issue4 Xray TLS migration and AnyTLS", CheckXrayTlsMigrationAsync)
            })
            {
                var before = _checks;
                try
                {
                    await run(artifacts).WaitAsync(TimeSpan.FromSeconds(45));
                    Results.Add(new { Name = name, Passed = true, Assertions = _checks - before });
                    Console.WriteLine($"PASS {name} ({_checks - before} assertions)");
                }
                catch (Exception error)
                {
                    failures++;
                    Results.Add(new { Name = name, Passed = false, Assertions = _checks - before, Error = error.ToString() });
                    Console.Error.WriteLine($"FAIL {name}: {error.GetType().Name}: {error.Message}");
                }
            }
            await File.WriteAllTextAsync(Path.Combine(directory, "results.json"), JsonSerializer.Serialize(new
            {
                Assembly = typeof(Server).Assembly.Location,
                Sha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(typeof(Server).Assembly.Location))),
                Assertions = _checks, Cases = Results
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"HistoricalAppRegression: {3 - failures} passed, {failures} failed, {_checks} assertions (including 2 sandbox checks).");
            Console.WriteLine("Subscription HTTP is loopback-only; config generation is offline; no live app/core/native routing is exercised.");
            return failures == 0 ? 0 : 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Historical harness failed: {error.GetType().Name}: {error.Message}");
            return 1;
        }
    }

    private static async Task CheckSubscriptionsAsync(string outputDirectory)
    {
        const string token = "synthetic-subscription-token";
        const string password = "synthetic-node-password";
        const string userAgent = "TestAgent/1.0 (synthetic-ua-marker)";
        const string first = $"socks5://test:{password}@127.0.0.1:1080#test";
        const string second = "http://127.0.0.1:8080#valid";
        const string plain = $"{first}\r\n{second}\r\n ";
        var standard = Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
        var urlSafe = ShareLink.URLSafeBase64Encode(plain);
        Check(ShareLink.ParseText($"\uFEFF   {first}  \r\n\t{second}").Count == 2, "BOM/whitespace broke plain links");
        Check(ShareLink.ParseText(standard).Count == 2, "Padded standard Base64 failed");
        Check(ShareLink.ParseText(standard.TrimEnd('=')).Count == 2, "Unpadded standard Base64 failed");
        Check(ShareLink.ParseText(ShareLink.URLSafeBase64Encode(plain.Insert(0, "\uFEFF"))).Count == 2, "Decoded BOM prevented import");
        Check(ShareLink.ParseText($"\uFEFF\t{standard.Insert(17, "\r\n")}").Count == 2, "Wrapped standard Base64 failed");
        var wrapped = "\uFEFF\t" + string.Join("\r\n ", urlSafe.Chunk(35).Select(chunk => new string(chunk)));
        Check(ShareLink.ParseText(wrapped).Count == 2, "Wrapped/unpadded URL-safe Base64 failed");
        Check(ShareLink.URLSafeBase64Decode(" \uFEFF 8J\r\n-Yvw\t") == "\U0001F63F", "URL-safe alphabet/padding not normalized");
        Check(ShareLink.ParseText($"# note\r\nunrecognized note https://example.invalid\r\nunknown://{token}\r\nNetch://?{token}\r\n{first}").Count == 1,
            "Notes/unknown schemes/malformed links prevented valid import");

        var settings = Global.Settings;
        var previousLogger = Serilog.Log.Logger;
        var notification = typeof(SubscriptionUtil).GetProperty("NotifyUpdate", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("Subscription notification hook no longer exists");
        var previousNotification = notification.GetValue(null);
        var notifications = new ConcurrentQueue<(string Message, bool Info)>();
        notification.SetValue(null, (Action<string, bool>)((message, info) => notifications.Enqueue((message, info))));
        var mainForm = (Lazy<MainForm>)typeof(Global).GetField("LazyMainForm", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        Check(!mainForm.IsValueCreated, "Subscription fixtures started MainForm before testing");
        var outputLog = Path.Combine(outputDirectory, "subscriptions.log");
        using (var logger = Serilog.FileLoggerConfigurationExtensions.File(new Serilog.LoggerConfiguration().WriteTo, outputLog).CreateLogger())
        {
            Serilog.Log.Logger = logger;
            try
            {
                Global.Settings = new Setting();
                var old = new SocksServer { Address = "127.0.0.1", Port = 1081, Group = "fixture" };
                var other = new SocksServer { Address = "127.0.0.1", Port = 1082, Group = "other" };
                Global.Settings.Server.AddRange([old, other]);
                await using var targetHttp = new SubscriptionHttpFixture { Body = first };
                await using var otherHttp = new SubscriptionHttpFixture { Body = second };
                var disabled = new Subscription { Enable = false, Remark = "disabled", Link = otherHttp.Url + "/disabled" };
                var otherSubscription = new Subscription { Remark = other.Group, Link = otherHttp.Url + "/other" };
                var item = new Subscription { Remark = old.Group, Link = targetHttp.Url + $"/test?token={token}", UserAgent = userAgent };
                Global.Settings.Subscription.AddRange([disabled, otherSubscription, item]);
                async Task<bool> UpdateFromLoopbackAsync(string status, string mediaType, string body, string ua = userAgent)
                {
                    targetHttp.Status = status;
                    targetHttp.MediaType = mediaType;
                    targetHttp.Body = body;
                    item.UserAgent = ua;
                    var requestsBefore = targetHttp.Requests.Count;
                    var result = await SubscriptionUtil.UpdateSubscriptionAsync(item).WaitAsync(TimeSpan.FromSeconds(8));
                    Check(targetHttp.Requests.Count == requestsBefore + 1 && otherHttp.Requests.IsEmpty,
                        "Single subscription update requested another subscription or sent extra requests");
                    var request = targetHttp.Requests.Last();
                    Check(request.Target == $"/test?token={token}" &&
                          request.UserAgent == (string.IsNullOrWhiteSpace(ua) ? WebUtil.DefaultUserAgent : ua),
                        "Subscription request changed its URL or User-Agent");
                    return result;
                }
                foreach (var (status, type, body, expected) in new[]
                {
                    ("200 OK", "text/html", $"<!DOCTYPE html>\n<p>{token}</p>", "no recognizable"),
                    ("200 OK", "application/x-yaml", $"mixed-port: 7890\nproxies:\n- name: {token}", "no recognizable"),
                    ("200 OK", "text/plain", $"proxies: []\nrules: |\n  http://127.0.0.1:8080#{token}", "no recognizable"),
                    ("200 OK", "application/json", $"{{\"listeners\":[{{\"name\":\"{token}\",\"type\":\"socks5\",\"server\":\"127.0.0.1\",\"port\":1080}}],\"proxy-groups\":[]}}", "no recognizable"),
                    ("200 OK", "text/plain", Convert.ToBase64String(Encoding.UTF8.GetBytes($"proxies: []\nrules: |\n  http://127.0.0.1:8080#{token}")), "no recognizable"),
                    ("200 OK", "text/plain", ShareLink.URLSafeBase64Encode($"proxies: []\nrules: |\n  http://127.0.0.1:8080#{token}"), "no recognizable"),
                    ("200 OK", "application/x-yaml", "proxies: [{name: missing-ca, type: openvpn, server: 127.0.0.1}]", "no recognizable"),
                    ("200 OK", "application/x-yaml", "proxies: [{name: invalid-host, type: socks5, server: 'http://', port: 1080}]", "no recognizable"),
                    ("200 OK", "application/json", "{\"proxies\":{\"name\":\"wrong-shape\"}}", "no recognizable"),
                    ("200 OK", "application/x-yaml", $"proxies: []\nproxies: []\npassword: {password}", "no recognizable"),
                    ("200 OK", "application/x-yaml", $"proxies:\n- name: unsupported\n  type: {token}\n  server: 127.0.0.1\n  port: 1080", "no recognizable"),
                    ("200 OK", "application/json", $"{{\"outbounds\": [], \"token\": \"{token}\"}}", "no recognizable"),
                    ("200 OK", "text/plain", " \r\n\uFEFF\t", "no recognizable"),
                    ("200 OK", "text/plain", $"invalid scheme {token}://data\n{token}://data\nNetch://?{token}", "no recognizable"),
                    ("403 Forbidden", "text/plain", first, "HTTP 403")
                })
                {
                    Check(!await UpdateFromLoopbackAsync(status, type, body), $"Expected failed update for {status}, {type}");
                    var failure = notifications.Last();
                    Check(!failure.Info && failure.Message.Contains(expected), $"Expected safe failure notification for {status}, {type}");
                    Check(Global.Settings.Server.SequenceEqual([old, other]), "Failed subscription changed existing nodes");
                }
                Check(await UpdateFromLoopbackAsync("200 OK", "text/plain", wrapped), "Valid subscription did not update");
                Check(notifications.Last().Info, "Successful subscription did not send its normal notification");
                Check(Global.Settings.Server.Count == 3 && Global.Settings.Server.Contains(other) && !Global.Settings.Server.Contains(old) &&
                    Global.Settings.Server.Count(server => server.Group == old.Group) == 2, "Successful update replaced wrong nodes");

                var clashYaml = $$"""
                    mode: global
                    listeners: [{name: ignored, type: mixed, port: 7890}]
                    proxy-groups: [{name: ignored-group, type: select, proxies: [clash-one, clash-two]}]
                    proxy-providers:
                      ignored: {type: http, url: 'http://127.0.0.1:1/never-fetch?token={{token}}'}
                    rules: [MATCH,REJECT]
                    proxies:
                      - name: clash-one
                        type: socks5
                        server: 127.0.0.1
                        port: 1084
                        username: {{token}}
                        password: '{{password}}'
                        fixture-options: {preserve: true}
                      - name: clash-two
                        type: ss
                        server: 127.0.0.1
                        port: 1085
                        cipher: aes-128-gcm
                        password: '{{password}}'
                    """;
                foreach (var body in new[] { clashYaml, Convert.ToBase64String(Encoding.UTF8.GetBytes(clashYaml)), ShareLink.URLSafeBase64Encode(clashYaml) })
                    Check(await UpdateFromLoopbackAsync("200 OK", "text/plain", body) &&
                          Global.Settings.Server.Count(server => server.Group == old.Group) == 2,
                        "Plain-text media type or Base64 wrapping prevented Clash YAML import");
                var yamlNodes = Global.Settings.Server.Where(server => server.Group == old.Group).ToArray();
                Check(Global.Settings.Server.Count == 3 && Global.Settings.Server.Contains(other) && yamlNodes.Length == 2 &&
                      yamlNodes[0].Address == "127.0.0.1" && yamlNodes[0].Port == 1084 && yamlNodes[0].Remarks == "clash-one" &&
                      yamlNodes[0] is SocksServer && yamlNodes[1] is ShadowsocksServer && yamlNodes[0].Password == password &&
                      yamlNodes[0].ClashProxy!["fixture-options"]!["preserve"]!.GetValue<bool>() &&
                      yamlNodes.All(server => !server.ClashProxy!.ContainsKey("rules") && !server.ClashProxy.ContainsKey("proxy-groups")),
                    "Clash import lost proxy fields, imported root configuration, or replaced another group");
                yamlNodes[0].Core = ECoreType.Singbox;
                Check(await UpdateFromLoopbackAsync("200 OK", "text/plain", clashYaml) &&
                      Global.Settings.Server.Single(server => server.Group == old.Group && server.Port == 1084).Core == ECoreType.Singbox,
                    "Refreshing the same node preserves its selected core.");
                var beforeInvalidClash = Global.Settings.Server.ToArray();
                Check(!await UpdateFromLoopbackAsync("200 OK", "application/x-yaml", "proxies: [") &&
                      Global.Settings.Server.SequenceEqual(beforeInvalidClash),
                    "A malformed Clash response replaced the most recent successful subscription");

                var clashJson = JsonSerializer.Serialize(new
                {
                    mode = "global",
                    rules = new[] { "MATCH,REJECT" },
                    proxies = new[]
                    {
                        new { name = "clash-json", type = "socks5", server = "127.0.0.1", port = 1086, password, username = token }
                    }
                });
                foreach (var body in new[] { clashJson, Convert.ToBase64String(Encoding.UTF8.GetBytes(clashJson)), ShareLink.URLSafeBase64Encode(clashJson) })
                    Check(await UpdateFromLoopbackAsync("200 OK", "application/x-yaml", body) &&
                          Global.Settings.Server.Count(server => server.Group == old.Group) == 1,
                        "The content-type header or Base64 wrapping prevented Clash JSON import");
                Check(Global.Settings.Server.Count == 2 && Global.Settings.Server.Contains(other) &&
                      Global.Settings.Server.Single(server => server.Group == old.Group) is SocksServer jsonNode &&
                      jsonNode.Remarks == "clash-json" && jsonNode.Port == 1086 && jsonNode.Password == password,
                    "Clash JSON did not replace only its subscription group");

                Check(ReferenceEquals(SubscriptionUtil.FindSubscription(old), item) &&
                      ReferenceEquals(SubscriptionUtil.FindSubscription(other), otherSubscription),
                    "Resolver did not return the actual live subscription objects");
                foreach (var group in new[] { "", " \t", Constants.DefaultGroup, "missing", "Fixture" })
                    Check(SubscriptionUtil.FindSubscription(new SocksServer { Group = group }) == null,
                        "Resolver accepted a manual, blank, missing, or non-exact group");
                Check(SubscriptionUtil.FindSubscription(null) == null, "Resolver accepted no selected node");

                var manual = new SocksServer { Address = "127.0.0.1", Port = 1087 };
                var disabledNode = new SocksServer { Address = "127.0.0.1", Port = 1088, Group = disabled.Remark };
                Global.Settings.Server.AddRange([manual, disabledNode]);
                Check(ReferenceEquals(SubscriptionUtil.FindSubscription(disabledNode), disabled),
                    "Resolver lost the ownership of a disabled subscription");
                Check(SubscriptionUserAgents.Clash == "clash.meta" && SubscriptionUserAgents.V2rayN == "v2rayN/7.25.6" &&
                      SubscriptionUserAgents.Browser == WebUtil.DefaultUserAgent &&
                      SubscriptionUserAgents.Netch == $"{UpdateChecker.Name}/{UpdateChecker.Version}",
                    "User-Agent presets do not match their documented application formats");
                foreach (var ua in new[]
                {
                    SubscriptionUserAgents.Clash, SubscriptionUserAgents.Browser, SubscriptionUserAgents.V2rayN,
                    SubscriptionUserAgents.Netch, "", " \t", userAgent
                })
                {
                    Check(await UpdateFromLoopbackAsync("200 OK", "text/plain", first, ua), "Preset/custom/default User-Agent update failed");
                    Check(item.UserAgent == ua && Global.Settings.Server.Count == 4 &&
                          Global.Settings.Server.Contains(other) && Global.Settings.Server.Contains(manual) &&
                          Global.Settings.Server.Contains(disabledNode),
                        "User-Agent update changed saved UA or another subscription/manual group");
                }

                async Task CheckSkippedAsync(Subscription subscription)
                {
                    var serversBefore = Global.Settings.Server.ToArray();
                    var requestsBefore = targetHttp.Requests.Count;
                    var noticesBefore = notifications.Count;
                    Check(!await SubscriptionUtil.UpdateSubscriptionAsync(subscription).WaitAsync(TimeSpan.FromSeconds(8)),
                        "Invalid/disabled subscription was reported as updated");
                    Check(targetHttp.Requests.Count == requestsBefore && otherHttp.Requests.IsEmpty &&
                          notifications.Count == noticesBefore && Global.Settings.Server.SequenceEqual(serversBefore),
                        "Skipped subscription made a request, notified, or changed servers");
                }
                await CheckSkippedAsync(disabled);
                item.Enable = false;
                await CheckSkippedAsync(item);
                item.Enable = true;
                await CheckSkippedAsync(new Subscription { Remark = item.Remark, Link = item.Link });
                Global.Settings.Subscription.Remove(item);
                Check(SubscriptionUtil.FindSubscription(old) == null, "Removed subscription still resolved");
                await CheckSkippedAsync(item);
                Global.Settings.Subscription.Add(item);

                var duplicate = new Subscription { Remark = item.Remark, Link = item.Link, Enable = false };
                Global.Settings.Subscription.Add(duplicate);
                Check(SubscriptionUtil.FindSubscription(old) == null, "Duplicate remarks were silently assigned an owner");
                await CheckSkippedAsync(item);
                await CheckSkippedAsync(duplicate);
                Global.Settings.Subscription.Remove(duplicate);
                foreach (var remark in new[] { "", " \t", Constants.DefaultGroup })
                {
                    var invalid = new Subscription { Remark = remark, Link = item.Link };
                    Global.Settings.Subscription.Add(invalid);
                    Check(SubscriptionUtil.FindSubscription(new SocksServer { Group = remark }) == null,
                        "Legacy invalid remark took ownership of a manual/blank group");
                    await CheckSkippedAsync(invalid);
                    Global.Settings.Subscription.Remove(invalid);
                }

                var liveSettings = Global.Settings;
                var originalLink = item.Link;
                foreach (var invalidate in new Action[]
                {
                    () => item.Enable = false,
                    () => liveSettings.Subscription.Remove(item),
                    () => liveSettings.Subscription.Add(duplicate),
                    () => item.Remark = "renamed-during-download",
                    () => item.Link = originalLink + "&changed=true",
                    () => item.UserAgent = "ChangedAgent/1.0",
                    () => Global.Settings = new Setting()
                })
                {
                    var serversBefore = liveSettings.Server.ToArray();
                    var noticesBefore = notifications.Count;
                    targetHttp.BeforeReply = invalidate;
                    Check(!await UpdateFromLoopbackAsync("200 OK", "text/plain", wrapped),
                        "Stale download was committed after its subscription changed");
                    Check(liveSettings.Server.SequenceEqual(serversBefore) && notifications.Count == noticesBefore,
                        "Stale download altered existing nodes or reported success");
                    targetHttp.BeforeReply = null;
                    Global.Settings = liveSettings;
                    item.Enable = true;
                    item.Remark = old.Group;
                    item.Link = originalLink;
                    item.UserAgent = userAgent;
                    liveSettings.Subscription.Clear();
                    liveSettings.Subscription.AddRange([disabled, otherSubscription, item]);
                }

                var targetRequestsBeforeAll = targetHttp.Requests.Count;
                var noticesBeforeAll = notifications.Count;
                targetHttp.Body = first;
                await SubscriptionUtil.UpdateServersAsync().WaitAsync(TimeSpan.FromSeconds(8));
                Check(targetHttp.Requests.Count == targetRequestsBeforeAll + 1 && otherHttp.Requests.Count == 1 &&
                      otherHttp.Requests.Single().Target == "/other" && otherHttp.Requests.Single().UserAgent == WebUtil.DefaultUserAgent,
                    "Update all stopped refreshing every enabled subscription or requested a disabled subscription");
                Check(Global.Settings.Server.Count == 4 && !Global.Settings.Server.Contains(other) &&
                      Global.Settings.Server.Contains(manual) && Global.Settings.Server.Contains(disabledNode) &&
                      Global.Settings.Server.Count(server => server.Group == item.Remark) == 1 &&
                      Global.Settings.Server.Count(server => server.Group == otherSubscription.Remark) == 1 &&
                      notifications.Count == noticesBeforeAll + 2,
                    "Update all changed manual/disabled nodes or lost its normal success notifications");
                Check(!mainForm.IsValueCreated, "Subscription APIs constructed MainForm during HTTP regression checks");
            }
            finally
            {
                Global.Settings = settings;
                Serilog.Log.Logger = previousLogger;
                notification.SetValue(null, previousNotification);
            }
        }
        var log = await File.ReadAllTextAsync(outputLog);
        Check(log.Contains("Index: 3, HTTP: 200, Content-Type: text/html") && log.Contains("input: Markup-like") &&
            log.Contains("input: Clash YAML-like") && log.Contains("input: JSON-like") && log.Contains("input: Empty") && log.Contains("Base64: true"),
            "Subscription log did not distinguish response types/Base64");
        Check(log.Contains("Index: 2, HTTP: 200") && !log.Contains("Index: 1,") &&
              log.Contains("Subscription update failed. Index: 3,"),
            "Updates lost their original one-based subscription indexes or downloaded a disabled entry");
        Check(log.Contains("input: Clash JSON") && log.Contains("rejected proxies:") && log.Contains("invalid document:"),
            "Clash subscription diagnostics did not report the structured input or safe rejection counters");
        Check(log.Contains("non-link lines: 1, rejected links: 2") && !log.Contains("UriFormatException"), "Invalid URI input lacks numerical summary");
        Check(!log.Contains(token) && !log.Contains(password) && !log.Contains("synthetic-ua-marker") && !log.Contains("127.0.0.1"),
            "Subscription logs exposed credentials/addresses/user-agent");
    }

    private static Task CheckSubscriptionEditorAsync(string outputDirectory)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var previousSettings = Global.Settings;
            var previousLanguage = i18N.LangCode;
            Exception? failure = null;
            try
            {
                var validate = typeof(SubscriptionForm).GetMethod("ValidateRemark", BindingFlags.NonPublic | BindingFlags.Static)!;
                foreach (var language in new[] { "en-US", "zh-CN" })
                foreach (var scale in new[] { 1F, 1.5F, 2F })
                {
                    i18N.Load(language);
                    Global.Settings = new Setting();
                    var item = new Subscription { Remark = "existing", Link = "https://example.invalid/existing", UserAgent = "Custom/1.0" };
                    var other = new Subscription { Remark = "other", Link = "https://example.invalid/other" };
                    var legacy = new Subscription { Remark = Constants.DefaultGroup, Link = "https://example.invalid/legacy" };
                    var duplicate = new Subscription { Remark = item.Remark, Link = "https://example.invalid/duplicate" };
                    Global.Settings.Subscription.AddRange([item, other, legacy]);
                    var manual = new SocksServer { Address = "127.0.0.1", Port = 1080 };
                    Global.Settings.Server.Add(manual);
                    var beforeOpen = JsonSerializer.Serialize(Global.Settings.Subscription);
                    using var form = new SubscriptionForm();
                    form.AutoScaleMode = AutoScaleMode.None;
                    form.Scale(new System.Drawing.SizeF(scale, scale));
                    using var font = new System.Drawing.Font(UiTheme.DefaultFont.FontFamily, UiTheme.DefaultFont.Size * scale);
                    using var heading = new System.Drawing.Font(UiTheme.HeadingFont.FontFamily, UiTheme.HeadingFont.Size * scale, UiTheme.HeadingFont.Style);
                    form.Font = font;
                    T Find<T>(string name) where T : Control => (T)form.Controls.Find(name, true).Single();
                    var add = Find<Button>("AddButton");
                    var unselect = Find<Button>("UnselectButton");
                    foreach (var button in new[] { add, unselect })
                        button.Font = heading;
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new System.Drawing.Point(-20000, -20000);
                    form.ShowInTaskbar = false;
                    form.Show();
                    form.PerformLayout();
                    Check(JsonSerializer.Serialize(Global.Settings.Subscription) == beforeOpen && manual.Group == Constants.DefaultGroup,
                        "Opening the subscription editor renamed legacy settings or manual nodes");
                    var ua = Find<ComboBox>("UserAgentComboBox");
                    var row = Find<TableLayoutPanel>("UserAgentTableLayoutPanel");
                    Check(ua.DropDownStyle == ComboBoxStyle.DropDown && ua.Width >= row.ClientSize.Width - 4 * scale &&
                          row.ClientRectangle.Contains(ua.Bounds), $"Editable UA dropdown clipped at {language}, scale {scale}");
                    var members = BindingFlags.Instance | BindingFlags.NonPublic;
                    bool CanDeleteUa(int index) => (bool)ua.GetType().GetMethod("CanDelete", members)!.Invoke(ua, [index])!;
                    Check(Enumerable.Range(0, 4).All(index => !CanDeleteUa(index)), "Built-in User-Agents cannot be deleted");
                    var group = Find<GroupBox>("AddSubscriptionBox");
                    var editor = Find<TableLayoutPanel>("EditorTableLayoutPanel");
                    Check(group.ClientRectangle.Contains(editor.Bounds) && editor.ClientRectangle.Contains(row.Bounds) &&
                          form.ClientRectangle.Contains(form.RectangleToClient(row.RectangleToScreen(row.ClientRectangle))),
                        $"Subscription editor escaped the dialog at {language}, scale {scale}");
                    using (var image = new System.Drawing.Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(image, new System.Drawing.Rectangle(System.Drawing.Point.Empty, image.Size));
                        image.Save(Path.Combine(outputDirectory, $"subscription-{language}-{scale * 100:0}.png"));
                    }
                    if (scale != 1F)
                        continue;

                    string? Validate(string remark, Subscription? editing) => (string?)validate.Invoke(null, [remark, editing]);
                    Check(Validate(item.Remark, item) == null && Validate("Existing", null) == null,
                        "Self-edit or exact-case ownership semantics rejected a valid remark");
                    foreach (var editing in new Subscription?[] { null, item })
                    {
                        Check(Validate("", editing) != null && Validate(" \t", editing) != null &&
                              Validate(Constants.DefaultGroup, editing) != null && Validate(other.Remark, editing) != null,
                            "Add/Modify validation accepted a blank, reserved, or duplicate remark");
                    }
                    Global.Settings.Subscription.Add(duplicate);
                    Check(Validate(item.Remark, item) != null, "Legacy duplicate was exempted from Modify validation");
                    Global.Settings.Subscription.Remove(duplicate);

                    var list = Find<ListView>("SubscriptionLinkListView");
                    list.Items[0].Selected = true;
                    var remark = Find<TextBox>("RemarkTextBox");
                    var link = Find<TextBox>("LinkTextBox");
                    Check(ua.Text == item.UserAgent && add.Text == i18N.Translate("Modify"), "Selecting a subscription lost its custom UA");
                    var menu = (ContextMenuStrip)typeof(SubscriptionForm)
                        .GetField("pContextMenuStrip", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
                    var up = menu.Items["MoveUpSubscriptionMenuItem"]!;
                    var down = menu.Items["MoveDownSubscriptionMenuItem"]!;
                    void OpenMenu() => typeof(ToolStripDropDown).GetMethod("OnOpening", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(menu, [new System.ComponentModel.CancelEventArgs()]);
                    OpenMenu();
                    Check(!up.Enabled && down.Enabled, "The first subscription cannot move up");
                    down.PerformClick();
                    Check(Global.Settings.Subscription.SequenceEqual([other, item, legacy]) &&
                          list.SelectedIndices.Count == 1 && list.SelectedIndices[0] == 1 && ua.Text == item.UserAgent,
                        "Moving a subscription reorders the saved list and keeps the edit selection");
                    OpenMenu();
                    down.PerformClick();
                    OpenMenu();
                    Check(up.Enabled && !down.Enabled, "The last subscription cannot move down");
                    up.PerformClick();
                    OpenMenu();
                    up.PerformClick();
                    Check(Global.Settings.Subscription.SequenceEqual([item, other, legacy]),
                        "Moving up restores subscription order");
                    void DragTo(int source, int y)
                    {
                        var methods = BindingFlags.Instance | BindingFlags.NonPublic;
                        var windowProc = list.GetType().GetMethod("WndProc", methods)!;
                        void MouseMessage(int id, int x, int vertical, int buttons)
                        {
                            var point = (IntPtr)((vertical << 16) | (ushort)x);
                            windowProc.Invoke(list, [Message.Create(list.Handle, id, (IntPtr)buttons, point)]);
                        }
                        var bounds = list.Items[source].Bounds;
                        var startY = bounds.Top + bounds.Height / 2;
                        MouseMessage(0x0201, 100, startY, 1);
                        MouseMessage(0x0200, -100, startY, 1);
                        Check(!(bool)list.GetType().GetField("_dragging", methods)!.GetValue(list)!,
                            "Horizontal motion does not start a reorder.");
                        var middle = list.Items[1].Bounds;
                        var midpoint = middle.Top + middle.Height / 2;
                        MouseMessage(0x0200, -100, midpoint - 1, 1);
                        var card = (Form)list.GetType().GetField("_card", methods)!.GetValue(list)!;
                        var line = (Form)list.GetType().GetField("_line", methods)!.GetValue(list)!;
                        var beforeMidpoint = line.Bounds;
                        var cardX = card.Left;
                        MouseMessage(0x0200, 200, midpoint, 1);
                        var afterMidpoint = line.Bounds;
                        MouseMessage(0x0200, -100, midpoint + 1, 1);
                        Check(card.Opacity is > 0 and < 1 && card.Left == cardX && line.Visible &&
                              afterMidpoint.Top > beforeMidpoint.Top && line.Bounds == afterMidpoint,
                            "The translucent card stays on the vertical axis and the line moves only when crossing the row midpoint.");
                        MouseMessage(0x0200, -100, y, 1);
                        MouseMessage(0x0202, -100, y, 0);
                    }
                    DragTo(0, list.Items[2].Bounds.Bottom + 2);
                    Check(Global.Settings.Subscription.SequenceEqual([other, legacy, item]) &&
                          list.Items[2].Selected && ua.Text == item.UserAgent,
                        "Dragging past the last row inserts the subscription there without swapping the intervening rows");
                    DragTo(2, list.Items[0].Bounds.Top + 1);
                    Check(Global.Settings.Subscription.SequenceEqual([item, other, legacy]),
                        "Dragging above the first row restores the original order regardless of horizontal position");
                    var beforePresets = JsonSerializer.Serialize(Global.Settings.Subscription);
                    var expected = new[] { "clash.meta", WebUtil.DefaultUserAgent, "v2rayN/7.25.6", $"{UpdateChecker.Name}/{UpdateChecker.Version}" };
                    for (var index = 0; index < expected.Length; index++)
                    {
                        ua.SelectedIndex = index;
                        Check(ua.Text == expected[index] && remark.Text == item.Remark && link.Text == item.Link &&
                              list.SelectedIndices.Count == 1 && list.SelectedIndices[0] == 0 &&
                              JsonSerializer.Serialize(Global.Settings.Subscription) == beforePresets && Global.Settings.Server.SequenceEqual([manual]),
                            "Preset changed selection, saved data, or nodes instead of only filling User-Agent");
                    }
                    add.PerformClick();
                    Check(item.UserAgent == expected[3], "Modify did not apply the selected Netch preset");
                    list.Items[0].Selected = true;
                    unselect.PerformClick();
                    Check(list.SelectedIndices.Count == 0 && add.Text == i18N.Translate("Add") && ua.Text == SubscriptionUserAgents.Netch,
                        "Unselect did not restore Add mode and the Netch User-Agent");
                    remark.Text = "new-subscription";
                    link.Text = "https://example.invalid/new";
                    ua.SelectedIndex = 0;
                    add.PerformClick();
                    var added = Global.Settings.Subscription.Last();
                    Check(Global.Settings.Subscription.Count == 4 && added.Remark == "new-subscription" && added.UserAgent == "clash.meta",
                        "Add did not apply the chosen User-Agent preset");
                    list.Items[^1].Selected = true;
                    ua.Text = "UserEdited/2.0";
                    typeof(ComboBox).GetMethod("OnTextUpdate", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(ua, [EventArgs.Empty]);
                    typeof(Control).GetMethod("OnLeave", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(ua, [EventArgs.Empty]);
                    Check(Global.Settings.SubscriptionUserAgentHistory.SequenceEqual(["UserEdited/2.0"]) &&
                          CanDeleteUa(ua.Items.IndexOf("UserEdited/2.0")),
                        "Completing a manual edit remembers it and enables deletion");
                    add.PerformClick();
                    Check(added.UserAgent == "UserEdited/2.0", "User-Agent textbox is no longer freely editable");
                    list.Items[^1].Selected = true;
                    ua.DroppedDown = true;
                    var comboType = ua.GetType();
                    var listWindow = (NativeWindow)comboType.GetField("_listWindow", members)!.GetValue(ua)!;
                    Check(listWindow.Handle != IntPtr.Zero, "The native dropdown receives per-item mouse handling.");
                    var rectType = comboType.GetNestedType("NativeRect", BindingFlags.NonPublic)!;
                    var native = BindingFlags.Static | BindingFlags.NonPublic;
                    var rectMethod = comboType.GetMethod("SendMessage", native, null,
                        [typeof(IntPtr), typeof(int), typeof(IntPtr), rectType.MakeByRefType()], null)!;
                    object?[] rectArgs = [listWindow.Handle, 0x0198, (IntPtr)ua.Items.IndexOf("UserEdited/2.0"), null];
                    Check((IntPtr)rectMethod.Invoke(null, rectArgs)! != (IntPtr)(-1), "The custom UA has a native list rectangle.");
                    var nativeRect = rectArgs[3]!;
                    int Side(string name) => (int)rectType.GetField(name)!.GetValue(nativeRect)!;
                    var xy = (IntPtr)(((Side("Top") + Side("Bottom")) / 2 << 16) | (Side("Right") - 5));
                    var send = comboType.GetMethod("SendMessage", native, null,
                        [typeof(IntPtr), typeof(int), typeof(IntPtr), typeof(IntPtr)], null)!;
                    send.Invoke(null, [listWindow.Handle, 0x0201, (IntPtr)1, xy]);
                    send.Invoke(null, [listWindow.Handle, 0x0202, IntPtr.Zero, xy]);
                    Application.DoEvents();
                    Check(!ua.Items.Contains("UserEdited/2.0") && Global.Settings.SubscriptionUserAgentHistory.Count == 0 &&
                          added.UserAgent == "UserEdited/2.0",
                        "Deleting UA history leaves the subscription's assigned UA intact");
                    var imported = new SocksServer { Address = "127.0.0.1", Port = 1081, Group = added.Remark };
                    Global.Settings.Server.Add(imported);
                    list.Items[^1].Selected = true;
                    remark.Text = "renamed-subscription";
                    add.PerformClick();
                    Check(added.Remark == "renamed-subscription" && imported.Group == added.Remark && manual.Group == Constants.DefaultGroup,
                        "Renaming a uniquely owned subscription changed the wrong server group");
                    list.Items[2].Selected = true;
                    remark.Text = "repaired-legacy-subscription";
                    add.PerformClick();
                    Check(legacy.Remark == "repaired-legacy-subscription" && manual.Group == Constants.DefaultGroup,
                        "Repairing a legacy reserved remark reassigned manual servers");
                }
                CheckSubscriptionDeletion();
                var mainForm = (Lazy<MainForm>)typeof(Global).GetField("LazyMainForm", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
                Check(!mainForm.IsValueCreated, "Subscription editor checks constructed MainForm");
            }
            catch (Exception error) { failure = error; }
            finally
            {
                Global.Settings = previousSettings;
                i18N.Load(previousLanguage);
            }
            if (failure == null)
                completion.SetResult();
            else
                completion.SetException(failure);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return completion.Task;
    }

    private static void CheckSubscriptionDeletion()
    {
        // Exercise the common post-confirmation cleanup used by both menu actions.
        var cleanup = typeof(SubscriptionForm).GetMethod("DeleteServers", BindingFlags.NonPublic | BindingFlags.Static)!;
        var previousSettings = Global.Settings;
        try
        {
            foreach (var deleteEntry in new[] { false, true })
            {
                foreach (var group in new[] { "", " \t", Constants.DefaultGroup, "shared" })
                {
                    var target = new Subscription { Remark = group };
                    var remaining = new Subscription { Remark = group == "shared" ? group : "other", Enable = false };
                    var manual = new SocksServer { Group = Constants.DefaultGroup };
                    var grouped = new SocksServer { Group = group };
                    var other = new SocksServer { Group = "other" };
                    Global.Settings = new Setting { Subscription = [target, remaining], Server = [manual, grouped, other] };
                    var before = Global.Settings.Server.ToArray();
                    cleanup.Invoke(null, [target]);
                    if (deleteEntry)
                        Global.Settings.Subscription.Remove(target);
                    Check(Global.Settings.Server.SequenceEqual(before),
                        "Deleting an invalid/ambiguous subscription or its servers removed manual/shared nodes");
                    Check(Global.Settings.Subscription.Contains(remaining) &&
                          Global.Settings.Subscription.Contains(target) == !deleteEntry,
                        "Safe cleanup prevented removal of an invalid subscription entry or changed another entry");
                }

                foreach (var enabled in new[] { false, true })
                {
                    var target = new Subscription { Remark = "owned", Enable = enabled };
                    var remaining = new Subscription { Remark = "Owned" };
                    var manual = new SocksServer();
                    var ownedFirst = new SocksServer { Group = target.Remark };
                    var ownedSecond = new SocksServer { Group = target.Remark };
                    var other = new SocksServer { Group = remaining.Remark };
                    Global.Settings = new Setting { Subscription = [target, remaining], Server = [manual, ownedFirst, other, ownedSecond] };
                    cleanup.Invoke(null, [target]);
                    if (deleteEntry)
                        Global.Settings.Subscription.Remove(target);
                    Check(Global.Settings.Server.SequenceEqual([manual, other]),
                        "Intentional cleanup did not remove exactly the uniquely owned group, including when disabled");
                    Check(Global.Settings.Subscription.Contains(remaining) &&
                          Global.Settings.Subscription.Contains(target) == !deleteEntry,
                        "Intentional cleanup changed the wrong subscription entries");
                }
            }

            var live = new Subscription { Remark = "live" };
            var stale = new Subscription { Remark = live.Remark };
            var node = new SocksServer { Group = live.Remark };
            Global.Settings = new Setting { Subscription = [live], Server = [node] };
            cleanup.Invoke(null, [stale]);
            Check(Global.Settings.Server.SequenceEqual([node]) && Global.Settings.Subscription.SequenceEqual([live]),
                "Detached subscription with a live remark took ownership during cleanup");
            Global.Settings.Subscription.Remove(live);
            cleanup.Invoke(null, [live]);
            Check(Global.Settings.Server.SequenceEqual([node]), "Removed subscription deleted orphaned nodes during cleanup");
            Global.Settings.Subscription.AddRange([live, live]);
            cleanup.Invoke(null, [live]);
            Check(Global.Settings.Server.SequenceEqual([node]), "Repeated live reference bypassed unique-remark deletion checks");
        }
        finally { Global.Settings = previousSettings; }
    }

    private sealed class SubscriptionHttpFixture : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serve;
        public string Url { get; }
        public string Status { get; set; } = "200 OK";
        public string MediaType { get; set; } = "text/plain";
        public string Body { get; set; } = "";
        public Action? BeforeReply { get; set; }
        public ConcurrentQueue<(string Target, string UserAgent)> Requests { get; } = new();

        public SubscriptionHttpFixture()
        {
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
            _serve = ServeAsync();
        }

        private async Task ServeAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, leaveOpen: true);
                    var requestLine = await reader.ReadLineAsync(_stop.Token) ?? "";
                    var userAgent = "";
                    while (await reader.ReadLineAsync(_stop.Token) is { Length: > 0 } line)
                        if (line.StartsWith("User-Agent:", StringComparison.OrdinalIgnoreCase))
                            userAgent = line["User-Agent:".Length..].Trim();
                    Requests.Enqueue((requestLine.Split(' ').ElementAtOrDefault(1) ?? "", userAgent));
                    BeforeReply?.Invoke();
                    var bytes = Encoding.UTF8.GetBytes(Body);
                    var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {Status}\r\nContent-Type: {MediaType}; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header, _stop.Token);
                    await stream.WriteAsync(bytes, _stop.Token);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (SocketException) when (_stop.IsCancellationRequested) { }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            await _serve;
            _stop.Dispose();
        }
    }

    private static async Task CheckXrayTlsMigrationAsync(string outputDirectory)
    {
        var previousSettings = Global.Settings;
        var previousLogger = Serilog.Log.Logger;
        var warningLog = Path.Combine(outputDirectory, "issue4-tls-warnings.log");
        using var key = RSA.Create(2048);
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=example.invalid", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var certificatePin = Convert.ToHexString(SHA256.HashData(certificate.RawData));
        using (var logger = Serilog.FileLoggerConfigurationExtensions.File(new Serilog.LoggerConfiguration().WriteTo, warningLog).CreateLogger())
        {
            Serilog.Log.Logger = logger;
            try
            {
                Global.Settings = new Setting { OutboundDNS_Enabled = false };
                var server = new TrojanServer
                {
                    Address = "127.0.0.1", Port = 443, Password = "synthetic-test-only", StreamSecurity = "tls", Sni = "example.invalid"
                };
                async Task<JsonElement> GenerateAsync(string name)
                {
                    var config = Json(await V2rayConfigUtils.GenerateClientConfigAsync(server));
                    Check(!config.GetRawText().Contains("allowInsecure"), "Removed allowInsecure serialized into Xray config");
                    await File.WriteAllTextAsync(Path.Combine(outputDirectory, $"issue4-xray-{name}.json"), config.GetRawText());
                    return config.GetProperty("outbounds")[0].GetProperty("streamSettings").GetProperty("tlsSettings");
                }
                var tls = await GenerateAsync("default");
                Check(!tls.TryGetProperty("pinnedPeerCertSha256", out _) && tls.GetProperty("serverName").GetString() == server.Sni, "Normal TLS verification replaced by fake pin or lost SNI");
                server.AllowInsecure = true;
                tls = await GenerateAsync("node-insecure");
                Check(!tls.TryGetProperty("pinnedPeerCertSha256", out _) && server.AllowInsecure == true, "Legacy insecure setting generated fake pin or changed saved node");
                Global.Settings.V2RayConfig.CoreBasicItem.DefAllowInsecure = true;
                server.AllowInsecure = null;
                await GenerateAsync("global-insecure");
                server.AllowInsecure = false;
                await GenerateAsync("node-verified");
                server.AllowInsecure = true;
                server.CertSha = certificatePin;
                tls = await GenerateAsync("pinned");
                Check(tls.GetProperty("pinnedPeerCertSha256").GetString() == certificatePin, "Configured certificate pin dropped");
                server.Cert = certificate.ExportCertificatePem();
                tls = await GenerateAsync("pem");
                Check(tls.GetProperty("disableSystemRoot").GetBoolean() && tls.GetProperty("certificates").GetArrayLength() == 1 &&
                    !tls.TryGetProperty("pinnedPeerCertSha256", out _), "PEM trust or pin precedence changed");
                var anytls = Parse("anytls://synthetic-test-only@127.0.0.1:443?sni=example.invalid");
                foreach (var allowInsecure in new[] { false, true })
                {
                    anytls.AllowInsecure = allowInsecure;
                    var config = Json(await SingboxConfigUtils.GenerateClientConfigAsync(anytls));
                    var outbound = config.GetProperty("outbounds")[0];
                    // Current sing-box output omits false, which preserves verified TLS.
                    var insecure = outbound.GetProperty("tls").TryGetProperty("insecure", out var flag) && flag.GetBoolean();
                    Check(outbound.GetProperty("type").GetString() == "anytls" && insecure == allowInsecure,
                        "AnyTLS sing-box TLS behavior changed");
                    Check(!config.GetRawText().Contains("allowInsecure"), "Xray-only option leaked into sing-box");
                    await File.WriteAllTextAsync(Path.Combine(outputDirectory, $"issue4-anytls-{allowInsecure}.json"), config.GetRawText());
                }
            }
            finally { Global.Settings = previousSettings; Serilog.Log.Logger = previousLogger; }
        }
        var warnings = await File.ReadAllTextAsync(warningLog);
        Check(warnings.Split("Xray no longer supports skipping TLS certificate verification.").Length - 1 == 2,
            "Missing migration warning or warning emitted despite explicit verification/pin/PEM");
        Check(!warnings.Contains("synthetic-test-only") && !warnings.Contains("example.invalid"), "TLS warning exposed node data");
    }
}
