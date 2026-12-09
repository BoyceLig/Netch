using Netch.Controllers;
using Netch.Properties;
using Netch.Utils;

namespace Netch.Forms;

[Fody.ConfigureAwait(true)]
public partial class AboutForm : Form
{
    public AboutForm()
    {
        InitializeComponent();
        Icon = Resources.icon;
    }

    private void AboutForm_Load(object sender, EventArgs e)
    {
        SuspendLayout();
        i18N.TranslateForm(this);
        VersionLabel.Text = $"{i18N.Translate("Version")} {UpdateChecker.Version}";
        DotNetLabel.Text = $".NET: {Environment.Version}";
        VersionLabel.ForeColor = UiTheme.SecondaryText;
        DotNetLabel.ForeColor = UiTheme.SecondaryText;
        UiTheme.Apply(this);
        Divider.BackColor = UiTheme.Border;
        ResumeLayout(true);
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        Divider.BackColor = UiTheme.Border;
    }

    private void GitHubLabel_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
    {
        NetchPictureBox_Click(sender, e);
    }

    private void NetchPictureBox_Click(object sender, EventArgs e)
    {
        Utils.Utils.Open("https://github.com/boycelig/Netch");
    }

    private void ChannelLabel_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
    {
        Utils.Utils.Open("https://t.me/ClashR_for_Windows_Channel");
    }

    private void SponsorPictureBox_Click(object sender, EventArgs e)
    {
        Utils.Utils.Open("https://www.mansora.co");
    }
}