using System.ComponentModel;
using System.Drawing.Drawing2D;
using Netch.Utils;

namespace Netch.Forms;

/// <summary>
///     可删除标签输入框：一个输入区内以 chip 形式展示多个值，支持回车 / 逗号添加、× 或退格删除。
///     外观跟随 <see cref="UiTheme"/>，在浅色 / 高对比度主题下均可读；所有尺寸按 DPI 缩放。
///     对外暴露 <see cref="Values"/> 与 <see cref="Text"/>（逗号分隔），便于接入现有绑定与保存机制。
/// </summary>
[ToolboxItem(false)]
public sealed class ValueChipInput : UserControl
{
    private readonly TextBox _editor = new()
    {
        BorderStyle = BorderStyle.None,
        Margin = Padding.Empty,
        AutoSize = false
    };
    private readonly List<string> _values = new();
    private readonly List<Rectangle> _chipBounds = new();
    private readonly List<Rectangle> _closeBounds = new();
    private int _hoverIndex = -1;
    private bool _layingOut;

    public ValueChipInput()
    {
        // BackColor 依赖 Color.Transparent；UserControl 默认不支持透明背景，需显式开启。
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                 ControlStyles.AllPaintingInWmPaint | ControlStyles.SupportsTransparentBackColor, true);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = new Size(120, Scale(34));
        Padding = new Padding(Scale(6));
        BackColor = UiTheme.InputBackground;
        AccessibleName = "Value list";
        _editor.Font = UiTheme.DefaultFont;
        _editor.BackColor = UiTheme.InputBackground;
        _editor.KeyDown += Editor_KeyDown;
        _editor.LostFocus += (_, _) => CommitEditor();
        _editor.TextChanged += (_, _) => Invalidate();
        Controls.Add(_editor);
        Click += ValueChipInput_Click;
        MouseMove += ValueChipInput_MouseMove;
        MouseLeave += ValueChipInput_MouseLeave;
        MouseDown += ValueChipInput_MouseDown;
        FontChanged += (_, _) => { _editor.Font = Font; Relayout(); };
    }

    /// <summary>当前标签值（只读快照）。</summary>
    public IReadOnlyList<string> Values => _values;

    /// <summary>校验单个待添加的值；返回 false 的输入被忽略。</summary>
    public Func<string, bool>? Validator { get; set; }

    /// <summary>无标签且未聚焦时的占位提示。</summary>
    public string PlaceholderText { get; set; } = string.Empty;

    /// <summary>用一串值替换当前标签。</summary>
    public void SetValues(IEnumerable<string> values)
    {
        _values.Clear();
        foreach (var value in values)
        {
            var text = value?.Trim() ?? string.Empty;
            if (text.Length > 0 && (Validator?.Invoke(text) ?? true) && !_values.Contains(text, StringComparer.OrdinalIgnoreCase))
                _values.Add(text);
        }
        Relayout();
        Invalidate();
    }

    /// <summary>与现有绑定机制兼容的文本表示：逗号分隔的标签值。</summary>
    public override string Text
    {
        get => string.Join(", ", _values);
        set => SetValues((value ?? string.Empty).Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries));
    }

    protected override void OnCreateControl()
    {
        base.OnCreateControl();
        _editor.Font = Font;
        Relayout();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        Relayout();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        _editor.Focus();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (ClientSize.Width < 2 || ClientSize.Height < 2)
            return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        var borderColor = !Enabled ? UiTheme.Border : ContainsFocus ? UiTheme.InputFocusBorder : UiTheme.InputBorder;
        using (var border = new Pen(borderColor))
        {
            var rect = new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            if (SystemInformation.HighContrast)
                e.Graphics.DrawRectangle(border, rect);
            else
                using (var path = RoundedRectangle(rect, Scale(6)))
                    e.Graphics.DrawPath(border, path);
        }

        for (var i = 0; i < _values.Count && i < _chipBounds.Count; i++)
        {
            var bounds = _chipBounds[i];
            var hover = i == _hoverIndex && Enabled;
            using (var fill = new SolidBrush(hover ? UiTheme.Selection : UiTheme.Selection))
                FillRounded(e.Graphics, fill, bounds, Scale(4));
            using (var edge = new Pen(hover ? UiTheme.Accent : UiTheme.Border))
            {
                if (SystemInformation.HighContrast)
                    e.Graphics.DrawRectangle(edge, bounds);
                else
                    using (var path = RoundedRectangle(bounds, Scale(4)))
                        e.Graphics.DrawPath(edge, path);
            }
            var textColor = !Enabled ? SystemColors.GrayText : UiTheme.SelectionText;
            TextRenderer.DrawText(e.Graphics, _values[i], Font,
                Rectangle.Inflate(bounds, -Scale(12), 0), textColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            var close = _closeBounds[i];
            TextRenderer.DrawText(e.Graphics, "×", Font, close,
                hover ? UiTheme.ErrorText : UiTheme.SecondaryText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        if (_values.Count == 0 && _editor.Text.Length == 0 && !ContainsFocus && PlaceholderText.Length > 0)
            TextRenderer.DrawText(e.Graphics, PlaceholderText, Font,
                new Rectangle(_editor.Left, _editor.Top, Math.Max(1, _editor.Width), _editor.Height),
                UiTheme.SecondaryText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private void Relayout()
    {
        if (_layingOut || IsDisposed)
            return;
        _layingOut = true;
        try
        {
            var scale = DeviceDpi / 96f;
            var pad = Scale(6);
            var gap = Scale(4);
            var chipHeight = Math.Max(Scale(22), Font.Height + Scale(6));
            var closeWidth = Scale(14);
            var textPad = Scale(6);
            var x = pad;
            var y = pad;
            var right = Math.Max(pad + Scale(40), ClientSize.Width - pad);
            _chipBounds.Clear();
            _closeBounds.Clear();

            foreach (var value in _values)
            {
                var textWidth = TextRenderer.MeasureText(value, Font).Width;
                var chipWidth = textWidth + textPad * 2 + closeWidth;
                if (x + chipWidth > right && x > pad)
                {
                    x = pad;
                    y += chipHeight + gap;
                }
                chipWidth = Math.Min(chipWidth, Math.Max(Scale(30), right - x));
                var bounds = new Rectangle(x, y, chipWidth, chipHeight);
                _chipBounds.Add(bounds);
                _closeBounds.Add(new Rectangle(bounds.Right - closeWidth, bounds.Top, closeWidth, chipHeight));
                x += chipWidth + gap;
            }

            var editorWidth = Math.Max(Scale(60), right - x);
            if (x + editorWidth > right)
            {
                x = pad;
                y += chipHeight + gap;
            }
            _editor.SetBounds(x, y, editorWidth, chipHeight);

            var needed = Math.Max(MinimumSize.Height, y + chipHeight + pad);
            if (Dock == DockStyle.None && Height != needed)
            {
                Height = needed;
                Parent?.PerformLayout();
            }
        }
        finally
        {
            _layingOut = false;
        }
    }

    private void Editor_KeyDown(object? sender, KeyEventArgs e)
    {
        var typed = e.KeyValue is >= 32 and <= 126 ? (char)e.KeyValue : '\0';
        if (e.KeyCode == Keys.Enter || typed is ',' or ';')
        {
            CommitEditor();
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.Back && _editor.Text.Length == 0 && _values.Count > 0)
        {
            RemoveAt(_values.Count - 1);
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.Escape)
        {
            _editor.Clear();
        }
    }

    private void CommitEditor()
    {
        var raw = _editor.Text;
        _editor.Clear();
        if (string.IsNullOrWhiteSpace(raw))
            return;
        var added = false;
        foreach (var part in raw.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var value = part.Trim();
            if (value.Length == 0 || (Validator?.Invoke(value) ?? false) == false)
                continue;
            if (_values.Contains(value, StringComparer.OrdinalIgnoreCase))
                continue;
            _values.Add(value);
            added = true;
        }
        if (added)
        {
            Relayout();
            Invalidate();
            OnValuesChanged();
        }
    }

    private void RemoveAt(int index)
    {
        if (index < 0 || index >= _values.Count)
            return;
        _values.RemoveAt(index);
        _hoverIndex = -1;
        Relayout();
        Invalidate();
        OnValuesChanged();
    }

    private void ValueChipInput_Click(object? sender, EventArgs e)
    {
        if (!Enabled)
            return;
        for (var i = 0; i < _closeBounds.Count; i++)
            if (_closeBounds[i].Contains(PointToClient(MousePosition)))
                return; // MouseDown handles deletion
        _editor.Focus();
    }

    private void ValueChipInput_MouseMove(object? sender, MouseEventArgs e)
    {
        var hover = -1;
        for (var i = 0; i < _closeBounds.Count; i++)
            if (_closeBounds[i].Contains(e.Location))
            {
                hover = i;
                break;
            }
        if (hover != _hoverIndex)
        {
            _hoverIndex = hover;
            Cursor = hover >= 0 ? Cursors.Hand : Cursors.IBeam;
            Invalidate();
        }
    }

    private void ValueChipInput_MouseLeave(object? sender, EventArgs e)
    {
        if (_hoverIndex != -1)
        {
            _hoverIndex = -1;
            Cursor = Cursors.IBeam;
            Invalidate();
        }
    }

    private void ValueChipInput_MouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !Enabled)
            return;
        for (var i = 0; i < _closeBounds.Count; i++)
            if (_closeBounds[i].Contains(e.Location))
            {
                RemoveAt(i);
                return;
            }
    }

    private void OnValuesChanged() => ValuesChanged?.Invoke(this, EventArgs.Empty);

    public event EventHandler? ValuesChanged;

    private int Scale(int value) => Math.Max(1, (int)Math.Round(value * DeviceDpi / 96f));

    private static GraphicsPath RoundedRectangle(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }
        var r = diameter / 2f;
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static void FillRounded(Graphics graphics, Brush brush, Rectangle bounds, int radius)
    {
        if (SystemInformation.HighContrast)
        {
            graphics.FillRectangle(brush, bounds);
            return;
        }
        using var path = RoundedRectangle(bounds, radius);
        graphics.FillPath(brush, path);
    }
}
