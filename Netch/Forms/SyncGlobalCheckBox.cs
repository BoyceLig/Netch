using Netch.Utils;

namespace Netch.Forms;

public class SyncGlobalCheckBox : CheckBox
{
    public SyncGlobalCheckBox()
    {
        AutoCheck = false;
        Font = SystemFonts.MessageBoxFont;
        OnSyncGlobalChanged();
    }

    private bool _syncGlobal;

    private bool _globalValue;

    private Font? _stateFont;

    public bool SyncGlobal
    {
        get => _syncGlobal;
        set
        {
            if (value == _syncGlobal)
                return;

            _syncGlobal = value;

            OnSyncGlobalChanged();
        }
    }

    public bool GlobalValue
    {
        get => _globalValue;
        set
        {
            if (value == _globalValue)
                return;

            _globalValue = value;

            if (SyncGlobal)
                Checked = value;
        }
    }

    protected override void OnClick(EventArgs e)
    {
        if (Checked == GlobalValue)
        {
            SyncGlobal = !SyncGlobal;
            if (SyncGlobal)
                return;
        }

        Checked = !Checked;
        base.OnClick(e);
    }

    public bool? Value
    {
        get => _syncGlobal ? null : Checked;
        set
        {
            if (value == null)
            {
                SyncGlobal = true;
            }
            else
            {
                SyncGlobal = false;
                Checked = (bool)value;
            }
        }
    }

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        OnSyncGlobalChanged();
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        OnSyncGlobalChanged();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            _stateFont?.Dispose();
    }

    private void OnSyncGlobalChanged()
    {
        var style = _syncGlobal ? FontStyle.Regular : FontStyle.Bold | FontStyle.Italic;
        if (Font.Style != style)
        {
            var previous = _stateFont;
            _stateFont = new Font(Font, style);
            Font = _stateFont;
            previous?.Dispose();
        }

        UseVisualStyleBackColor = false;
        BackColor = SystemInformation.HighContrast ? SystemColors.Control
            : _syncGlobal ? Parent?.BackColor ?? UiTheme.Surface : UiTheme.WarningBackground;
        ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText
            : _syncGlobal ? UiTheme.SecondaryText : UiTheme.WarningText;
    }
}