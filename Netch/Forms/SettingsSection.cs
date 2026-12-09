using Netch.Utils;

namespace Netch.Forms;

/// <summary>A keyboard-accessible, auto-sized collapsible settings card.</summary>
internal sealed class SettingsSection : UserControl
{
    private readonly SectionHeader _header;
    private bool _expanded;
    private bool _hasConfiguredValues;
    private bool _fittingHeader;
    private int _fittedTitleWidth = -1;
    private int _fittedDpi;
    private Font? _fittedFont;
    private bool _compact;

    public SettingsSection(string title, bool expanded = true)
    {
        Title = title ?? throw new ArgumentNullException(nameof(title));
        using var layout = UiTheme.BatchLayout(this);
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoSize = false;
        Height = 46;
        BackColor = UiTheme.Surface;
        Margin = new Padding(0, 0, 0, 12);
        Padding = new Padding(1);

        Content = new Panel
        {
            Name = "Content", Dock = DockStyle.Top, AutoSize = true, TabIndex = 1,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(16, 8, 16, 16),
            Margin = Padding.Empty, BackColor = UiTheme.Surface
        };
        _header = new SectionHeader(this)
        {
            Name = "HeaderButton", Dock = DockStyle.Top, Height = 44, TabIndex = 0,
            AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft,
            Font = UiTheme.HeadingFont, Margin = Padding.Empty,
            AccessibleRole = AccessibleRole.PushButton
        };
        _header.Click += (_, _) => Expanded = !Expanded;
        _header.SizeChanged += (_, _) =>
        {
            FitHeaderHeight();
            FitSectionHeight();
        };
        _header.FontChanged += (_, _) => FitHeaderHeight();
        Content.SizeChanged += (_, _) => FitSectionHeight();
        Controls.Add(Content);
        Controls.Add(_header);
        _expanded = !expanded;
        Expanded = expanded;
    }

    public Panel Content { get; }

    public bool Compact
    {
        get => _compact;
        set
        {
            if (_compact == value)
                return;
            _compact = value;
            _fittedTitleWidth = -1;
            _header.Font = value ? UiTheme.DefaultFont : UiTheme.HeadingFont;
            Content.Padding = value ? new Padding(12) : new Padding(16, 8, 16, 16);
            FitHeaderHeight();
            _header.Invalidate();
            Invalidate();
        }
    }

    public bool Expanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value)
                return;
            var parent = Parent;
            parent?.SuspendLayout();
            try
            {
                SuspendLayout();
                try
                {
                    _expanded = value;
                    Content.Visible = value;
                    UpdateHeader();
                }
                finally
                {
                    ResumeLayout(true);
                }
                FitSectionHeight();
            }
            finally
            {
                parent?.ResumeLayout(true);
            }
            _header.NotifyStateChanged();
            Invalidate();
        }
    }

    public bool HasConfiguredValues
    {
        get => _hasConfiguredValues;
        set
        {
            if (_hasConfiguredValues == value)
                return;
            _hasConfiguredValues = value;
            UpdateHeader();
        }
    }

    private string Title { get; }

    private void UpdateHeader()
    {
        var state = i18N.Translate(_expanded ? "expanded" : "collapsed");
        _header.Text = i18N.TranslateFormat("{0} ({1})", Title, state);
        _header.AccessibleName = i18N.TranslateFormat("{0}; {1}", Title, state);
        if (_hasConfiguredValues)
            _header.AccessibleName += "; " + i18N.Translate("configured");
        _header.AccessibleDescription = i18N.Translate(_expanded
            ? "Press to collapse this section"
            : "Press to expand this section");
        FitHeaderHeight();
        _header.Invalidate();
    }

    private void FitHeaderHeight()
    {
        if (_fittingHeader)
            return;
        var textWidth = _header.TitleWidth;
        if (textWidth <= 0 || textWidth == _fittedTitleWidth && _fittedFont == _header.Font && _fittedDpi == DeviceDpi)
            return;

        _fittedTitleWidth = textWidth;
        _fittedFont = _header.Font;
        _fittedDpi = DeviceDpi;
        _fittingHeader = true;
        try
        {
            var measured = TextRenderer.MeasureText(Title, _header.Font, new Size(textWidth, 4096),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix);
            var height = Math.Max(_header.Scale(_compact ? 36 : 44), measured.Height + _header.Scale(20));
            if (_header.Height != height)
                _header.Height = height;
        }
        finally
        {
            _fittingHeader = false;
        }
    }

    private void FitSectionHeight()
    {
        var height = _header.Height + (_expanded ? Content.Height : 0) + Padding.Vertical;
        if (Height != height)
            Height = height;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (ClientSize.Width < 2 || ClientSize.Height < 2)
            return;
        using var border = new Pen(UiTheme.Border);
        e.Graphics.DrawRectangle(border, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    internal static void Reveal(Control target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var ancestors = new List<Control>();
        for (Control? current = target; current != null; current = current.Parent)
            ancestors.Add(current);

        foreach (var ancestor in ancestors.AsEnumerable().Reverse())
        {
            if (ancestor is TabPage page && page.Parent is TabControl tabs)
                tabs.SelectedTab = page;
            if (ancestor is SettingsSection section)
                section.Expanded = true;
        }

        target.FindForm()?.PerformLayout();
        foreach (var ancestor in ancestors)
            if (ancestor is ScrollableControl scrollable)
                scrollable.ScrollControlIntoView(target);
        target.Focus();
    }

    private sealed class SectionHeader(SettingsSection section) : Button
    {
        private bool _hovered;
        private bool _pressed;

        internal int Scale(int value) => Math.Max(1, value * DeviceDpi / 96);
        private int BadgeWidth => section.HasConfiguredValues
            ? TextRenderer.MeasureText(i18N.Translate("configured"), UiTheme.DefaultFont).Width + Scale(16)
            : 0;
        internal int TitleWidth => ClientSize.Width - Scale(68) - (BadgeWidth > 0 ? BadgeWidth + Scale(12) : 0);

        internal void NotifyStateChanged() => AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);

        protected override void OnPaint(PaintEventArgs e)
        {
            var background = section.Compact ? UiTheme.WindowBackground : UiTheme.Surface;
            if (Enabled && (_hovered || _pressed))
                background = _pressed ? UiTheme.Selection : UiTheme.Hover;
            e.Graphics.Clear(background);
            var foreground = !Enabled ? SystemColors.GrayText
                : SystemInformation.HighContrast && (_hovered || _pressed) ? UiTheme.SelectionText : UiTheme.Text;
            var titleBounds = new Rectangle(Scale(16), Scale(4), Math.Max(1, TitleWidth), Height - Scale(8));
            TextRenderer.DrawText(e.Graphics, section.Title, Font, titleBounds, foreground,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);

            if (BadgeWidth > 0)
            {
                var badge = new Rectangle(Width - Scale(44) - BadgeWidth, (Height - Scale(22)) / 2, BadgeWidth, Scale(22));
                using var fill = new SolidBrush(UiTheme.Selection);
                e.Graphics.FillRectangle(fill, badge);
                TextRenderer.DrawText(e.Graphics, i18N.Translate("configured"), UiTheme.DefaultFont, badge, UiTheme.SelectionText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }

            var center = new Point(Width - Scale(23), Height / 2);
            var half = Scale(4);
            using var chevron = new Pen(foreground, Math.Max(1.5f, DeviceDpi / 64f));
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Point[] points = section.Expanded
                ? [new Point(center.X - half, center.Y + half / 2), new Point(center.X, center.Y - half / 2), new Point(center.X + half, center.Y + half / 2)]
                : [new Point(center.X - half, center.Y - half / 2), new Point(center.X, center.Y + half / 2), new Point(center.X + half, center.Y - half / 2)];
            e.Graphics.DrawLines(chevron, points);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
            if (section.Expanded)
            {
                using var divider = new Pen(UiTheme.Border);
                e.Graphics.DrawLine(divider, Scale(16), Height - 1, Width - Scale(16), Height - 1);
            }
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -Scale(4), -Scale(4)), foreground, background);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hovered = true;
            base.OnMouseEnter(e);
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hovered = false;
            _pressed = false;
            base.OnMouseLeave(e);
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            _pressed = e.Button == MouseButtons.Left;
            base.OnMouseDown(e);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _pressed = false;
            base.OnMouseUp(e);
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode is Keys.Space or Keys.Enter)
                _pressed = true;
            base.OnKeyDown(e);
            Invalidate();
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            _pressed = false;
            base.OnKeyUp(e);
            Invalidate();
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new HeaderAccessibleObject(this, section);

        private sealed class HeaderAccessibleObject(SectionHeader header, SettingsSection owner) : ControlAccessibleObject(header)
        {
            public override AccessibleStates State => base.State | (owner.Expanded ? AccessibleStates.Expanded : AccessibleStates.Collapsed);
            public override string DefaultAction => i18N.Translate(owner.Expanded ? "Press to collapse this section" : "Press to expand this section");
            public override void DoDefaultAction() => header.PerformClick();
        }
    }
}
