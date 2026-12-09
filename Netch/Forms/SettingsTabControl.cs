using Netch.Utils;

namespace Netch.Forms;

/// <summary>
///     A native TabControl with a fully themed client area. The native tab control
///     continues to own selection, hit testing, keyboard navigation and accessibility.
/// </summary>
internal sealed class SettingsTabControl : TabControl
{
    private bool _secondary;
    private bool _updatingItemMetrics;
    private int _hoveredTab = -1;

    public SettingsTabControl()
    {
        // User painting replaces the native bevels and labels while leaving the
        // underlying tab-control window in place for input and accessibility.
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        Alignment = TabAlignment.Top;
        Appearance = TabAppearance.Normal;
        DrawMode = TabDrawMode.Normal;
        Multiline = false;
        SizeMode = TabSizeMode.Fixed;
        Padding = Point.Empty;
        ApplyTheme();
        UpdateNavigationMetrics();
    }

    /// <summary>Uses a more compact navigation row for nested settings.</summary>
    public bool Secondary
    {
        get => _secondary;
        set
        {
            if (_secondary == value)
                return;
            _secondary = value;
            UpdateNavigationMetrics();
            Invalidate();
        }
    }

    /// <summary>Applies the current UI theme to this control and its tab pages.</summary>
    internal void ApplyTheme()
    {
        if (BackColor != UiTheme.WindowBackground)
            BackColor = UiTheme.WindowBackground;
        if (ForeColor != UiTheme.Text)
            ForeColor = UiTheme.Text;

        foreach (TabPage page in TabPages)
            ApplyPageTheme(page);

        Invalidate();
    }

    public override Rectangle DisplayRectangle
    {
        get
        {
            var top = Math.Min(NavigationHeight, ClientSize.Height);
            return new Rectangle(0, top, ClientSize.Width, Math.Max(0, ClientSize.Height - top));
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(UiTheme.WindowBackground);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        var client = ClientRectangle;
        if (client.Width <= 0 || client.Height <= 0)
            return;

        var navHeight = Math.Min(NavigationHeight, client.Height);
        var pageTop = navHeight;
        if (pageTop < client.Height)
        {
            using var pageBackground = new SolidBrush(UiTheme.WindowBackground);
            e.Graphics.FillRectangle(pageBackground,
                new Rectangle(0, pageTop, client.Width, client.Height - pageTop));
        }

        if (navHeight <= 0)
            return;

        var navBounds = new Rectangle(0, 0, client.Width, navHeight);
        using (var navBackground = new SolidBrush(UiTheme.WindowBackground))
            e.Graphics.FillRectangle(navBackground, navBounds);

        var highContrast = SystemInformation.HighContrast;
        for (var index = 0; index < TabCount; index++)
        {
            var nativeBounds = GetTabRect(index);
            var bounds = new Rectangle(nativeBounds.X, 0, nativeBounds.Width, navHeight);
            bounds.Intersect(navBounds);
            if (bounds.Width <= 0 || bounds.Height <= 0)
                continue;

            var selected = index == SelectedIndex;
            var hovered = Enabled && !selected && index == _hoveredTab;
            var background = !Enabled
                ? selected ? UiTheme.Surface : UiTheme.WindowBackground
                : selected ? UiTheme.Surface
                : hovered ? UiTheme.Hover
                : UiTheme.WindowBackground;
            using (var itemBackground = new SolidBrush(background))
                e.Graphics.FillRectangle(itemBackground, bounds);

            if (selected)
            {
                var markerHeight = Math.Min(ScaleLogical(3), bounds.Height);
                var markerColor = Enabled ? UiTheme.Accent : UiTheme.Border;
                using var marker = new SolidBrush(markerColor);
                e.Graphics.FillRectangle(marker,
                    new Rectangle(bounds.Left, bounds.Top, bounds.Width, markerHeight));
            }

            var textColor = !Enabled
                ? SystemColors.GrayText
                : hovered && highContrast ? UiTheme.SelectionText
                : selected || hovered ? UiTheme.Text
                : UiTheme.SecondaryText;
            var textBounds = Rectangle.Inflate(bounds, -ScaleLogical(10), 0);
            if (textBounds.Width <= 0)
                textBounds = bounds;
            TextRenderer.DrawText(e.Graphics, TabPages[index].Text, Font, textBounds, textColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            if (Focused && selected && Enabled)
            {
                var focusBounds = Rectangle.Inflate(bounds, -ScaleLogical(4), -ScaleLogical(4));
                if (focusBounds.Width > 0 && focusBounds.Height > 0)
                    ControlPaint.DrawFocusRectangle(e.Graphics, focusBounds, textColor, background);
            }
        }

        using var separator = new Pen(UiTheme.Border);
        e.Graphics.DrawLine(separator, 0, navHeight - 1, client.Width - 1, navHeight - 1);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hovered = -1;
        if (Enabled)
        {
            for (var index = 0; index < TabCount; index++)
            {
                if (!GetTabRect(index).Contains(e.Location))
                    continue;
                hovered = index;
                break;
            }
        }

        if (_hoveredTab == hovered)
            return;
        _hoveredTab = hovered;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoveredTab < 0)
            return;
        _hoveredTab = -1;
        Invalidate();
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        if (!Enabled)
            _hoveredTab = -1;
        Invalidate();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateNavigationMetrics();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateNavigationMetrics();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        UpdateNavigationMetrics();
        Invalidate();
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        ApplyTheme();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateNavigationMetrics();
    }

    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        if (e.Control is TabPage page)
        {
            page.TextChanged += TabPage_TextChanged;
            ApplyPageTheme(page);
        }
        UpdateNavigationMetrics();
    }

    protected override void OnControlRemoved(ControlEventArgs e)
    {
        if (e.Control is TabPage page)
            page.TextChanged -= TabPage_TextChanged;
        base.OnControlRemoved(e);
        UpdateNavigationMetrics();
    }

    private int NavigationHeight => ScaleLogical(_secondary ? 38 : 44);

    private void TabPage_TextChanged(object? sender, EventArgs e) => UpdateNavigationMetrics();

    private static void ApplyPageTheme(TabPage page)
    {
        page.UseVisualStyleBackColor = false;
        page.BackColor = UiTheme.WindowBackground;
    }

    private int ScaleLogical(int value) => Math.Max(1, (int)Math.Round(value * DeviceDpi / 96d));

    private void UpdateNavigationMetrics()
    {
        if (_updatingItemMetrics)
            return;

        _updatingItemMetrics = true;
        try
        {
            var itemWidth = CalculateItemWidth();
            var itemHeight = Math.Max(1, NavigationHeight - ScaleLogical(4));
            var itemSize = new Size(itemWidth, itemHeight);
            if (ItemSize != itemSize)
                ItemSize = itemSize;
        }
        finally
        {
            _updatingItemMetrics = false;
        }

        Invalidate();
    }

    private int CalculateItemWidth()
    {
        var horizontalPadding = ScaleLogical(32);
        var minimumWidth = ScaleLogical(72);
        var widestLabel = 0;
        foreach (TabPage page in TabPages)
        {
            var labelSize = TextRenderer.MeasureText(page.Text, Font, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            widestLabel = Math.Max(widestLabel, labelSize.Width);
        }

        var desiredWidth = Math.Max(minimumWidth, widestLabel + horizontalPadding);
        if (TabCount == 0)
            return desiredWidth;

        // Keep every page visible on one row; narrow layouts ellipsize the label.
        var availableWidth = Math.Max(1, ClientSize.Width - ScaleLogical(4));
        var widthPerTab = Math.Max(1, availableWidth / TabCount);
        return Math.Min(desiredWidth, widthPerTab);
    }
}
