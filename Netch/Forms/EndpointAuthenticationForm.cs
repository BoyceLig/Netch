using System.Diagnostics;
using Netch.Controllers;
using Netch.Interfaces;
using Netch.Models;
using Netch.Services;
using Netch.Utils;

namespace Netch.Forms;

internal sealed class EndpointAuthenticationForm : Form
{
    private readonly EndpointAuthenticationChallenge? _challenge;
    private readonly TableLayoutPanel _fields = new() { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2, Padding = new Padding(8) };
    private readonly List<(string Key, Control Input)> _inputs = new();
    private readonly Label _validation = new() { AutoSize = true, ForeColor = Color.Firebrick, MaximumSize = new Size(600, 0), UseMnemonic = false };
    private readonly Button _submit = new() { Text = i18N.Translate("Continue"), AutoSize = true };
    private EndpointAuthenticationResponse? _response;

    private EndpointAuthenticationForm(string title)
    {
        Text = i18N.Translate(title);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;
        MinimumSize = new Size(580, 300);
        ClientSize = new Size(660, 480);
        AutoScaleMode = AutoScaleMode.Dpi;
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12) };
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        scroll.Controls.Add(_fields);
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(12), WrapContents = false
        };
        var cancel = new Button { Text = i18N.Translate("Cancel"), DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(_submit);
        CancelButton = cancel;
        AcceptButton = _submit;
        Controls.Add(scroll);
        Controls.Add(buttons);
        _submit.Click += Submit_Click;
    }

    private EndpointAuthenticationForm(EndpointAuthenticationChallenge challenge, string title) : this(title)
    {
        _challenge = challenge;
        AddNotice(i18N.Translate("Enter the requested details for this connection. Responses are not saved."));
        var details = string.Join("\r\n\r\n", new[] { challenge.Banner, challenge.Error, challenge.Message }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (details.Length != 0)
            AddNotice(details);
        if (challenge.Deadline != 0)
            AddNotice(string.Format(i18N.Translate("Expires at {0}"), DateTimeOffset.FromUnixTimeSeconds(challenge.Deadline).ToLocalTime().ToString("T")));
        switch (challenge.Kind)
        {
            case "credentials":
                AddText("username", i18N.Translate("Username"), challenge.Username, false);
                AddText("password", i18N.Translate("Password"), "", true);
                AddText("secret", string.IsNullOrEmpty(challenge.SecretMessage) ? i18N.Translate("Code / secret") : challenge.SecretMessage, "", !challenge.Echo);
                break;
            case "secret":
                AddText("secret", string.IsNullOrEmpty(challenge.SecretMessage) ? i18N.Translate("Code / secret") : challenge.SecretMessage, "", !challenge.Echo);
                break;
            case "form":
                if (challenge.Fields.Count > 128)
                    throw new MessageException("The VPN authentication form contains too many fields.");
                foreach (var field in challenge.Fields)
                {
                    var label = string.IsNullOrEmpty(field.Label) ? field.Name : field.Label;
                    switch (field.Kind)
                    {
                        case "text":
                        case "password":
                            AddText(field.Key, label, field.Value, field.Kind == "password");
                            break;
                        case "select":
                            var choices = field.Options.Select(option => new KeyValuePair<string, string>(option.Key,
                                string.IsNullOrEmpty(option.Value) ? option.Key : option.Value)).ToList();
                            var select = new ComboBox
                            {
                                DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top,
                                DisplayMember = "Value", ValueMember = "Key"
                            };
                            select.Items.AddRange(choices.Cast<object>().ToArray());
                            select.SelectedIndex = choices.FindIndex(option => option.Key == field.Value);
                            if (select.SelectedIndex < 0 && choices.Count > 0)
                                select.SelectedIndex = 0;
                            AddInput(field.Key, label, select);
                            break;
                        default:
                            throw new MessageException("The VPN requested an unsupported authentication form field.");
                    }
                }
                break;
            case "browser":
                AddBrowser(challenge.Browser ?? throw new MessageException("The VPN browser challenge is incomplete."));
                break;
            case "open-url":
                AddOpenBrowser(challenge.Url);
                AddNotice(i18N.Translate("Complete sign-in in your browser. This window will close when the server updates the request."));
                _submit.Visible = false;
                break;
            case "message":
                AddNotice(i18N.Translate("Waiting for the VPN server. You can cancel this connection."));
                _submit.Visible = false;
                break;
            default:
                throw new MessageException("The VPN requested an unsupported authentication challenge.");
        }
        AddFullWidth(_validation);
    }

    protected override void OnLoad(EventArgs e)
    {
        UiTheme.Apply(this);
        UiTheme.PrimaryButton(_submit);
        base.OnLoad(e);
    }

    private void AddBrowser(EndpointAuthenticationBrowser browser)
    {
        var modes = (browser.CallbackUrlPrefixes.Count > 0 ? 1 : 0) +
            (browser.FinalUrl.Length > 0 || browser.CookieNames.Count > 0 || browser.EarlyCookieNames.Count > 0 ? 1 : 0) +
            (browser.HeaderNames.Count > 0 ? 1 : 0);
        if (modes != 1 || browser.CookieNames.Count + browser.EarlyCookieNames.Count + browser.HeaderNames.Count > 128)
            throw new MessageException("The VPN browser challenge has an unsupported completion mode.");
        var cookieNames = browser.CookieNames.Concat(browser.EarlyCookieNames).ToList();
        if (cookieNames.Distinct(StringComparer.Ordinal).Count() != cookieNames.Count ||
            browser.HeaderNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() != browser.HeaderNames.Count ||
            browser.CallbackUrlPrefixes.Distinct(StringComparer.Ordinal).Count() != browser.CallbackUrlPrefixes.Count)
            throw new MessageException("The VPN browser challenge contains duplicate result identifiers.");
        AddOpenBrowser(browser.Url);
        if (browser.CallbackUrlPrefixes.Count > 0)
        {
            AddNotice(i18N.Translate("Complete sign-in in your browser, then paste the complete callback URL, including its token."));
            AddText("callback", i18N.Translate("Callback URL"), "", true);
        }
        else if (browser.HeaderNames.Count > 0)
        {
            AddNotice(i18N.Translate("Complete browser sign-in and paste the requested authentication response headers."));
            foreach (var name in browser.HeaderNames)
                AddText(name, name, "", true);
        }
        else
        {
            AddNotice(i18N.Translate("Complete browser sign-in and paste the requested cookie values. If sign-in fails, an early cookie can be supplied instead."));
            // Format translated labels directly so server-provided names are not
            // passed through TranslateFormat, which also translates string args.
            foreach (var name in browser.CookieNames)
                AddText(name, string.Format(i18N.Translate("Cookie: {0}"), name), "", true);
            foreach (var name in browser.EarlyCookieNames)
                AddText(name, string.Format(i18N.Translate("Early cookie: {0}"), name), "", true);
            if (browser.CookieNames.Count == 0 && browser.EarlyCookieNames.Count == 0)
                AddText("final-url", i18N.Translate("Final sign-in URL"), "", true);
        }
    }

    private void AddOpenBrowser(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target) || target.Scheme is not ("https" or "http") || target.UserInfo.Length != 0)
            throw new MessageException("The VPN provided an unsupported browser sign-in URL.");
        var open = new Button { Text = string.Format(i18N.Translate("Open sign-in page ({0})"), target.Host), AutoSize = true };
        open.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(target.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception) { _validation.Text = i18N.Translate("The browser could not be opened. Check your default browser settings."); }
        };
        AddFullWidth(open);
    }

    private void AddNotice(string text)
    {
        AddFullWidth(new TextBox
        {
            Text = text.Length > 16384 ? text[..16384] : text,
            Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None,
            BackColor = SystemColors.Control, Dock = DockStyle.Top,
            Height = Math.Clamp((text.Count(character => character == '\n') + text.Length / 75 + 2) * Font.Height, 40, 180),
            ScrollBars = ScrollBars.Vertical, TabStop = false
        });
    }

    private void AddFullWidth(Control control)
    {
        var row = _fields.RowCount++;
        _fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _fields.Controls.Add(control, 0, row);
        _fields.SetColumnSpan(control, 2);
        control.Margin = new Padding(3, 5, 3, 8);
    }

    private void AddText(string key, string label, string value, bool secret)
    {
        AddInput(key, label, new TextBox { Text = value, UseSystemPasswordChar = secret, MaxLength = 65536, Dock = DockStyle.Top });
    }

    private void AddInput(string key, string label, Control input)
    {
        if (_inputs.Any(item => item.Key == key))
            throw new MessageException("The VPN authentication form contains duplicate field identifiers.");
        var row = _fields.RowCount++;
        _fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _fields.Controls.Add(new Label { Text = label, AutoSize = true, MaximumSize = new Size(160, 0), UseMnemonic = false }, 0, row);
        _fields.Controls.Add(input, 1, row);
        input.Margin = new Padding(3, 3, 3, 9);
        _inputs.Add((key, input));
    }

    private static string InputValue(Control input) => input is ComboBox select
        ? select.SelectedItem is KeyValuePair<string, string> choice ? choice.Key : ""
        : input.Text;

    private void Submit_Click(object? sender, EventArgs e)
    {
        if (_challenge == null)
        {
            DialogResult = DialogResult.OK;
            Close();
            return;
        }
        var response = new EndpointAuthenticationResponse();
        var values = _inputs.ToDictionary(item => item.Key, item => InputValue(item.Input), StringComparer.Ordinal);
        if (_challenge.Kind == "credentials" || _challenge.Kind == "secret")
        {
            response.Username = values.GetValueOrDefault("username", "");
            response.Password = values.GetValueOrDefault("password", "");
            response.Secret = values.GetValueOrDefault("secret", "");
        }
        else if (_challenge.Kind == "form")
        {
            foreach (var (key, value) in values)
                response.Values.Add(key, value);
        }
        else if (_challenge.Browser is { } browser)
        {
            response.FinalUrl = browser.FinalUrl;
            if (browser.CallbackUrlPrefixes.Count > 0)
            {
                response.FinalUrl = values.GetValueOrDefault("callback", "");
                if (!browser.CallbackUrlPrefixes.Any(prefix => response.FinalUrl.StartsWith(prefix, StringComparison.Ordinal)))
                {
                    _validation.Text = i18N.Translate("Paste a callback URL matching this sign-in request.");
                    response.Dispose();
                    return;
                }
            }
            else if (browser.HeaderNames.Count > 0)
            {
                foreach (var name in browser.HeaderNames)
                    if (!string.IsNullOrEmpty(values[name]))
                        response.Headers.Add(name, values[name]);
            }
            else
            {
                foreach (var name in browser.CookieNames.Concat(browser.EarlyCookieNames))
                    if (!string.IsNullOrEmpty(values[name]))
                        response.Cookies.Add(name, values[name]);
                if (values.TryGetValue("final-url", out var finalUrl))
                    response.FinalUrl = finalUrl;
            }
            if (response.Cookies.Count == 0 && response.Headers.Count == 0 && string.IsNullOrEmpty(response.FinalUrl))
            {
                _validation.Text = i18N.Translate("Enter the requested sign-in result before continuing.");
                response.Dispose();
                return;
            }
        }
        _response = response;
        DialogResult = DialogResult.OK;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var (_, input) in _inputs)
                if (input is TextBox text)
                    text.Clear();
            _inputs.Clear();
            _response?.Dispose();
            _response = null;
        }
        base.Dispose(disposing);
    }

    public static async Task ReportConnectionFailureAsync(IServerController expectedController, string message)
    {
        var owner = Global.MainForm;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.BeginInvoke((Action)(() => _ = StopAndNotifyAsync()));
        await completion.Task.ConfigureAwait(false);

        async Task StopAndNotifyAsync()
        {
            try
            {
                // This callback may run after another connection has started.
                if (!ReferenceEquals(MainController.ServerController, expectedController))
                {
                    completion.TrySetResult(false);
                    return;
                }
                var generation = MainController.ConnectionGeneration;
                if (!await owner.StopAsync(expectedController).ConfigureAwait(false))
                {
                    completion.TrySetResult(false);
                    return;
                }
                owner.BeginInvoke((Action)(() =>
                {
                    if (MainController.ConnectionGeneration != generation || MainController.ServerController != null)
                        return;
                    owner.StatusText(message);
                    owner.NotifyTip(message, info: false);
                }));
                completion.TrySetResult(true);
            }
            catch (Exception)
            {
                completion.TrySetResult(false);
            }
        }
    }

    public static Task<EndpointAuthenticationResponse?> PromptAsync(EndpointAuthenticationChallenge challenge, string title, CancellationToken cancellationToken)
    {
        return ShowAsync(() => new EndpointAuthenticationForm(challenge, title), cancellationToken);
    }

    public static async Task ShowErrorAsync(string message, CancellationToken cancellationToken)
    {
        using var response = await ShowAsync(() =>
        {
            var form = new EndpointAuthenticationForm("VPN connection");
            form.AddNotice(message);
            form._submit.Text = i18N.Translate("Close");
            return form;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<EndpointAuthenticationResponse?> ShowAsync(Func<EndpointAuthenticationForm> create, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<EndpointAuthenticationResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var pending = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
        var owner = Global.MainForm;
        try
        {
            owner.BeginInvoke((Action)(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                    return;
                try
                {
                    using var form = create();
                    // Create the handle before registering, so even cancellation in
                    // the small gap before ShowDialog can close the dialog.
                    _ = form.Handle;
                    using var registration = cancellationToken.Register(() =>
                    {
                        try { form.BeginInvoke((Action)(() => form.Close())); }
                        catch (InvalidOperationException) { }
                    });
                    if (cancellationToken.IsCancellationRequested)
                        return;
                    var result = form.ShowDialog(owner);
                    var answer = result == DialogResult.OK ? form._response : null;
                    form._response = null;
                    if (!completion.TrySetResult(answer))
                        answer?.Dispose();
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception is MessageException ? exception : new MessageException("The VPN authentication dialog could not be displayed."));
                }
            }));
        }
        catch (InvalidOperationException)
        {
            completion.TrySetException(new MessageException("The VPN authentication window is unavailable."));
        }
        return await completion.Task.ConfigureAwait(false);
    }
}
