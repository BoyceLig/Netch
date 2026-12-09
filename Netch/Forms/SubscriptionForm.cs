using Netch.Models;
using Netch.Properties;
using Netch.Utils;

namespace Netch.Forms;

[Fody.ConfigureAwait(true)]
public partial class SubscriptionForm : Form
{
    private readonly ToolStripMenuItem _moveUp = new("Move up") { Name = "MoveUpSubscriptionMenuItem" };
    private readonly ToolStripMenuItem _moveDown = new("Move down") { Name = "MoveDownSubscriptionMenuItem" };
    private bool _movingSubscription;
    private bool _userAgentEdited;
    private readonly string[] _presetUserAgents =
        [SubscriptionUserAgents.Clash, SubscriptionUserAgents.Browser, SubscriptionUserAgents.V2rayN, SubscriptionUserAgents.Netch];

    public SubscriptionForm()
    {
        InitializeComponent();
        Icon = Resources.icon;
        pContextMenuStrip.Items.Insert(0, _moveUp);
        pContextMenuStrip.Items.Insert(1, _moveDown);
        _moveUp.Click += (_, _) => MoveSubscription(-1);
        _moveDown.Click += (_, _) => MoveSubscription(1);
        SubscriptionLinkListView.RowMoved += MoveSubscription;
        pContextMenuStrip.Opening += (_, args) =>
        {
            var index = SelectedIndex;
            args.Cancel = index < 0;
            _moveUp.Enabled = index > 0;
            _moveDown.Enabled = index >= 0 && index < SubscriptionLinkListView.Items.Count - 1;
        };

        i18N.TranslateForm(this);
        i18N.TranslateForm(pContextMenuStrip);
        UserAgentComboBox.PresetCount = _presetUserAgents.Length;
        UserAgentComboBox.DeleteRequested += DeleteSavedUserAgent;
        UserAgentComboBox.DrawItem += (_, args) =>
        {
            var deleteBounds = UserAgentComboBox.CanDelete(args.Index) && (args.State & DrawItemState.ComboBoxEdit) == 0
                ? UserAgentComboBox.DeleteBounds(args.Bounds) : Rectangle.Empty;
            UiTheme.DrawComboBoxItem(UserAgentComboBox, args, deleteBounds);
        };
        UiTheme.Apply(this);
        UiTheme.Apply(pContextMenuStrip);
        UiTheme.PrimaryButton(AddButton);

        UserAgentComboBox.Items.AddRange(_presetUserAgents);
        UserAgentComboBox.Items.AddRange((Global.Settings.SubscriptionUserAgentHistory ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value) && !_presetUserAgents.Contains(value))
            .Distinct(StringComparer.Ordinal).ToArray());
        UserAgentComboBox.TextUpdate += (_, _) => _userAgentEdited = true;
        UserAgentComboBox.SelectionChangeCommitted += (_, _) => _userAgentEdited = false;
        UserAgentComboBox.Leave += (_, _) => RememberUserAgent();
        UserAgentComboBox.DropDown += (_, _) => RememberUserAgent();
        UserAgentComboBox.KeyDown += (_, args) =>
        {
            if (args.KeyCode == Keys.Enter && !UserAgentComboBox.DroppedDown)
            {
                RememberUserAgent();
                args.SuppressKeyPress = true;
            }
        };
        LoadSubscriptionLinks();
    }

    private int SelectedIndex
    {
        get
        {
            if (SubscriptionLinkListView.MultiSelect)
                throw new Exception();

            return SubscriptionLinkListView.SelectedIndices.Count == 0 ? -1 : SubscriptionLinkListView.SelectedIndices[0];
        }
    }

    #region EventHandler

    private void SubscriptionLinkListView_MouseUp(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right || SubscriptionLinkListView.GetItemAt(e.X, e.Y) is not { } item)
            return;

        item.Selected = true;
        item.Focused = true;
        pContextMenuStrip.Show(SubscriptionLinkListView, e.Location);
    }

    /// <summary>
    ///     选中/取消选中
    /// </summary>
    private void SubscriptionLinkListView_SelectedIndexChanged(object sender, EventArgs e)
    {
        if (!_movingSubscription)
        {
            RememberUserAgent();
            SetEditingGroup(SelectedIndex);
        }
    }

    /// <summary>
    ///     订阅启/禁用
    /// </summary>
    private void SubscriptionLinkListView_ItemChecked(object sender, ItemCheckedEventArgs e)
    {
        var index = e.Item.Index;
        if (!_movingSubscription && index >= 0 && index < Global.Settings.Subscription.Count)
            Global.Settings.Subscription[index].Enable = e.Item.Checked;
    }

    private async void SubscriptionForm_FormClosing(object sender, FormClosingEventArgs e)
    {
        RememberUserAgent();
        await Configuration.SaveAsync();
    }

    #endregion

    #region EditBox

    private void UnselectButton_Click(object sender, EventArgs e)
    {
        SubscriptionLinkListView.SelectedIndices.Clear();
        SetEditingGroup(-1);
    }

    private void AddButton_Click(object sender, EventArgs e)
    {
        var editingSubscription = SelectedIndex == -1 ? null : Global.Settings.Subscription[SelectedIndex];
        var remarkError = ValidateRemark(RemarkTextBox.Text, editingSubscription);
        if (remarkError != null)
        {
            MessageBoxX.Show(i18N.Translate(remarkError));
            return;
        }

        if (string.IsNullOrWhiteSpace(LinkTextBox.Text))
        {
            MessageBoxX.Show(i18N.Translate("Link can not be empty"));
            return;
        }

        if (!LinkTextBox.Text.StartsWith("HTTP://", StringComparison.OrdinalIgnoreCase) &&
            !LinkTextBox.Text.StartsWith("HTTPS://", StringComparison.OrdinalIgnoreCase))
        {
            MessageBoxX.Show(i18N.Translate("Link must start with http:// or https://"));
            return;
        }

        if (editingSubscription == null)
        {
            Global.Settings.Subscription.Add(new Subscription
            {
                Enable = true,
                Remark = RemarkTextBox.Text,
                Link = LinkTextBox.Text,
                UserAgent = UserAgentComboBox.Text
            });
        }
        else
        {
            // Legacy ambiguous/manual groups have no safe node ownership to rename.
            if (ValidateRemark(editingSubscription.Remark, editingSubscription) == null)
                RenameServers(editingSubscription.Remark, RemarkTextBox.Text);
            editingSubscription.Link = LinkTextBox.Text;
            editingSubscription.Remark = RemarkTextBox.Text;
            editingSubscription.UserAgent = UserAgentComboBox.Text;
        }

        RememberUserAgent();
        LoadSubscriptionLinks();
    }

    private async void RememberUserAgent()
    {
        if (!_userAgentEdited)
            return;

        _userAgentEdited = false;
        var value = UserAgentComboBox.Text.Trim();
        if (value.Length == 0 || UserAgentComboBox.Items.Contains(value))
            return;

        Global.Settings.SubscriptionUserAgentHistory = [.. Global.Settings.SubscriptionUserAgentHistory ?? [], value];
        UserAgentComboBox.Items.Add(value);
        await Configuration.SaveAsync();
    }

    private async void DeleteSavedUserAgent(string value)
    {
        if (_presetUserAgents.Contains(value) || Global.Settings.SubscriptionUserAgentHistory?.Contains(value) != true)
            return;

        var text = UserAgentComboBox.Text;
        _userAgentEdited = false;
        UserAgentComboBox.DroppedDown = false;
        Global.Settings.SubscriptionUserAgentHistory = Global.Settings.SubscriptionUserAgentHistory
            .Where(saved => saved != value).ToList();
        if (Equals(UserAgentComboBox.SelectedItem, value))
            UserAgentComboBox.SelectedIndex = -1;
        UserAgentComboBox.Items.Remove(value);
        UserAgentComboBox.Text = text;
        await Configuration.SaveAsync();
    }

    #endregion

    #region ContextMenu

    private void MoveSubscription(int offset)
    {
        var index = SelectedIndex;
        MoveSubscription(index, index + offset);
    }

    private void MoveSubscription(int index, int destination)
    {
        var subscriptions = Global.Settings.Subscription;
        if (index < 0 || index >= subscriptions.Count || destination < 0 || destination >= subscriptions.Count ||
            index == destination)
            return;

        var row = SubscriptionLinkListView.Items[index];
        _movingSubscription = true;
        SubscriptionLinkListView.BeginUpdate();
        try
        {
            var subscription = subscriptions[index];
            subscriptions.RemoveAt(index);
            subscriptions.Insert(destination, subscription);
            SubscriptionLinkListView.Items.RemoveAt(index);
            SubscriptionLinkListView.Items.Insert(destination, row);
            row.Selected = true;
            row.Focused = true;
            row.EnsureVisible();
        }
        finally
        {
            SubscriptionLinkListView.EndUpdate();
            _movingSubscription = false;
        }
    }

    private void DeleteToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (MessageBoxX.Show(i18N.Translate("Delete or not ? Will clean up the corresponding group of items in the server list"),
                confirm: true) != DialogResult.OK)
            return;

        var subscribeLink = Global.Settings.Subscription[SelectedIndex];
        DeleteServers(subscribeLink);
        Global.Settings.Subscription.Remove(subscribeLink);

        LoadSubscriptionLinks();
    }

    private void DeleteServersToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (MessageBoxX.Show(i18N.Translate("Confirm deletion?"), confirm: true) != DialogResult.OK)
            return;

        DeleteServers(Global.Settings.Subscription[SelectedIndex]);
    }

    private void CopyLinkToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Clipboard.SetText(Global.Settings.Subscription[SelectedIndex].Link);
    }

    #endregion

    #region Helper

    private static string? ValidateRemark(string remark, Subscription? editingSubscription)
    {
        if (string.IsNullOrWhiteSpace(remark))
            return "Remark can not be empty";
        if (remark == Constants.DefaultGroup)
            return "Subscription remark can not be NONE";
        if (Global.Settings.Subscription.Any(item => !ReferenceEquals(item, editingSubscription) && item.Remark == remark))
            return "Subscription with the specified remark already exists";

        return null;
    }

    private static void DeleteServers(Subscription subscription)
    {
        var group = subscription.Remark;
        if (string.IsNullOrWhiteSpace(group) || group == Constants.DefaultGroup ||
            !Global.Settings.Subscription.Any(item => ReferenceEquals(item, subscription)) ||
            Global.Settings.Subscription.Count(item => item.Remark == group) != 1)
            return;

        Global.Settings.Server.RemoveAll(server => server.Group == group);
    }

    private static void RenameServers(string oldGroup, string newGroup)
    {
        foreach (var server in Global.Settings.Server.Where(server => server.Group == oldGroup))
            server.Group = newGroup;
    }

    private void LoadSubscriptionLinks()
    {
        SubscriptionLinkListView.Items.Clear();

        foreach (var item in Global.Settings.Subscription)
            SubscriptionLinkListView.Items.Add(new ListViewItem(new[]
            {
                "",
                item.Remark,
                item.Link,
                !string.IsNullOrEmpty(item.UserAgent) ? item.UserAgent : WebUtil.DefaultUserAgent
            })
            {
                Checked = item.Enable
            });

        ResetEditingGroup();
    }

    private void ResetEditingGroup()
    {
        _userAgentEdited = false;
        AddSubscriptionBox.Text = string.Empty;
        RemarkTextBox.Text = string.Empty;
        LinkTextBox.Text = string.Empty;
        UserAgentComboBox.Text = SubscriptionUserAgents.Netch;
    }

    private void SetEditingGroup(int index)
    {
        if (index == -1)
        {
            ResetEditingGroup();
            AddButton.Text = i18N.Translate("Add");
            return;
        }

        var item = Global.Settings.Subscription[index];
        _userAgentEdited = false;
        AddSubscriptionBox.Text = item.Remark;
        RemarkTextBox.Text = item.Remark;
        LinkTextBox.Text = item.Link;
        UserAgentComboBox.Text = item.UserAgent;

        AddButton.Text = i18N.Translate("Modify");
    }

    #endregion
}
