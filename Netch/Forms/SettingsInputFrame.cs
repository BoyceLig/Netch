using Netch.Utils;

namespace Netch.Forms;

internal sealed class SettingsInputFrame : Panel
{
    private readonly Control _input;

    private SettingsInputFrame(Control input)
    {
        _input = input;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Name = input.Name + "Frame";
        TabStop = false;
        TabIndex = input.TabIndex;
        Dock = input.Dock;
        Anchor = input.Anchor;
        Margin = input.Margin;
        Padding = new Padding(8, 6, 8, 6);
        MinimumSize = new Size(Math.Max(100, input.MinimumSize.Width), 34);
        Height = 34;
        input.Dock = DockStyle.None;
        input.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        input.Margin = Padding.Empty;
        input.MinimumSize = Size.Empty;
        input.TabIndex = 0;
        if (input is TextBox textBox)
        {
            textBox.BorderStyle = BorderStyle.None;
            textBox.AutoSize = false;
            textBox.ReadOnlyChanged += (_, _) => ApplyTheme();
        }
        input.Enter += (_, _) => Invalidate();
        input.Leave += (_, _) => Invalidate();
        input.EnabledChanged += (_, _) => ApplyTheme();
        input.FontChanged += (_, _) =>
        {
            MinimumSize = new Size(MinimumSize.Width, Math.Max(34, input.Font.Height + 16));
            Height = MinimumSize.Height;
            PerformLayout();
        };
        Controls.Add(input);
        ApplyTheme();
    }

    internal static Control Wrap(Control control) => control is TextBox { Multiline: false } or ComboBox
        ? new SettingsInputFrame(control) : control;

    internal void ApplyTheme()
    {
        BackColor = !_input.Enabled || _input is TextBoxBase { ReadOnly: true }
            ? UiTheme.WindowBackground : UiTheme.InputBackground;
        Invalidate();
    }

    public override Size GetPreferredSize(Size proposedSize) => new(
        Math.Max(MinimumSize.Width, _input.GetPreferredSize(proposedSize).Width + Padding.Horizontal),
        Math.Max(MinimumSize.Height, _input.Font.Height + Padding.Vertical));

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        var height = _input is ComboBox combo ? combo.PreferredHeight : Math.Max(20, _input.Font.Height + 2);
        _input.SetBounds(Padding.Left, Math.Max(Padding.Top, (ClientSize.Height - height) / 2),
            Math.Max(1, ClientSize.Width - Padding.Horizontal), height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (ClientSize.Width < 2 || ClientSize.Height < 2)
            return;
        var focused = _input.ContainsFocus || _input is ComboBox { DroppedDown: true };
        using var border = new Pen(!_input.Enabled ? UiTheme.Border : focused ? UiTheme.InputFocusBorder : UiTheme.InputBorder);
        e.Graphics.DrawRectangle(border, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }
}
