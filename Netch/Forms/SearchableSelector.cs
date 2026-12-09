using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using Netch.Utils;

namespace Netch.Forms;

/// <summary>A read-only selector with an independent search field in its popup.</summary>
[DefaultEvent(nameof(SelectedIndexChanged))]
public sealed class SearchableSelector : Control
{
    private ReadOnlyCollection<object> _items = Array.AsReadOnly(Array.Empty<object>());
    private ReadOnlyCollection<object> _visibleItems = Array.AsReadOnly(Array.Empty<object>());
    private ReadOnlyCollection<int> _visibleItemIndices = Array.AsReadOnly(Array.Empty<int>());
    private readonly TextBox _searchTextBox;
    private readonly ListBox _results;
    private readonly Label _emptyMessage;
    private readonly PopupContent _content;
    private readonly ToolStripControlHost _host;
    private readonly SelectorDropDown _popup;
    private int _selectedIndex = -1;
    private int _maxDropDownItems = 8;
    private float _logicalItemHeight = 28;
    private bool _changingSearch;
    private bool _opening;
    private bool _restoreFocusOnClose;
    private bool _hovered;
    private bool _disposing;

    public SearchableSelector()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.ComboBox;

        _searchTextBox = new TextBox
        {
            Name = "SearchTextBox",
            BorderStyle = BorderStyle.None,
            TabIndex = 0
        };
        _results = new ListBox
        {
            Name = "ResultsListBox",
            BorderStyle = BorderStyle.None,
            DrawMode = DrawMode.OwnerDrawFixed,
            IntegralHeight = false,
            SelectionMode = SelectionMode.One,
            TabStop = false
        };
        _emptyMessage = new Label
        {
            Name = "NoResults",
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            TabStop = false
        };
        _content = new PopupContent(this) { Name = "SearchableSelectorPopup" };
        _content.Controls.AddRange(new Control[] { _searchTextBox, _results, _emptyMessage });
        _host = new ToolStripControlHost(_content)
        {
            AutoSize = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        _popup = new SelectorDropDown(this)
        {
            AutoSize = false,
            AutoClose = true,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        _popup.Items.Add(_host);

        _searchTextBox.TextChanged += SearchTextBox_TextChanged;
        _results.DrawItem += Results_DrawItem;
        _results.MouseUp += Results_MouseUp;
        _popup.Opened += Popup_Opened;
        _popup.Closing += Popup_Closing;
        _popup.Closed += Popup_Closed;
        ApplyPopupTheme();
        UpdateMetrics();
        RebuildResults(-1);
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<object> Items => _items;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public object? SelectedItem
    {
        get => _selectedIndex < 0 ? null : _items[_selectedIndex];
        set => SelectedIndex = FindItemIndex(value);
    }

    [DefaultValue(-1)]
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (value < -1 || value >= _items.Count)
                throw new ArgumentOutOfRangeException(nameof(value));
            if (_selectedIndex == value)
                return;

            var previousIndex = _selectedIndex;
            var previousItem = SelectedItem;
            _selectedIndex = value;
            HighlightSelection();
            NotifySelectionChanged(previousIndex, previousItem);
        }
    }

    // The closed display always comes from the committed item. In particular, form
    // translation and assignments to Text must not turn it into an editable query.
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [AllowNull]
    public override string Text
    {
        get => GetItemText(SelectedItem);
        set { }
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public TextBox SearchTextBox => _searchTextBox;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ListBox ResultsListBox => _results;

    [Browsable(false)]
    public IReadOnlyList<object> FilteredItems => _visibleItems;

    [Browsable(false)]
    public IReadOnlyList<object> VisibleItems => _visibleItems;

    /// <summary>Full Items indices, in the same order as VisibleItems.</summary>
    [Browsable(false)]
    public IReadOnlyList<int> VisibleItemIndices => _visibleItemIndices;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool DroppedDown
    {
        get => !_disposing && !_popup.IsDisposed && _popup.Visible;
        set
        {
            if (value)
                OpenPopup();
            else
                ClosePopup(false);
        }
    }

    /// <summary>Row height in device pixels; its logical size is preserved across DPI changes.</summary>
    [DefaultValue(28)]
    public int ItemHeight
    {
        get => Math.Min(255, Math.Max(ScaleSize(_logicalItemHeight), Font.Height + ScaleSize(6)));
        set
        {
            if (value < 1 || value > 255)
                throw new ArgumentOutOfRangeException(nameof(value));
            _logicalItemHeight = value * 96f / DeviceDpi;
            UpdateMetrics();
            UpdatePopupBounds();
        }
    }

    [DefaultValue(8)]
    public int MaxDropDownItems
    {
        get => _maxDropDownItems;
        set
        {
            if (value < 1 || value > 100)
                throw new ArgumentOutOfRangeException(nameof(value));
            _maxDropDownItems = value;
            UpdatePopupBounds();
        }
    }

    /// <summary>Indices always refer to Items, including when drawing filtered popup rows.</summary>
    public event DrawItemEventHandler? DrawItem;
    public event EventHandler? SelectedIndexChanged;
    public event EventHandler? SelectionChangeCommitted;
    public event EventHandler? DropDown;
    public event EventHandler? DropDownClosed;

    public string GetItemText(object? item) => item?.ToString() ?? string.Empty;

    /// <summary>Replaces the complete data set, preserving the current search text.</summary>
    public void SetItems(IEnumerable<object> items, object? selectedItem)
    {
        ArgumentNullException.ThrowIfNull(items);
        var replacement = items.ToArray();
        if (replacement.Any(item => item is null))
            throw new ArgumentException("Items cannot contain null.", nameof(items));

        var previousIndex = _selectedIndex;
        var previousItem = SelectedItem;
        _items = Array.AsReadOnly(replacement);
        _selectedIndex = FindItemIndex(selectedItem);
        RebuildResults(_selectedIndex);
        NotifySelectionChanged(previousIndex, previousItem);
    }

    /// <summary>Repaints item content without changing the query, candidates or selection.</summary>
    public void RefreshItems()
    {
        if (_disposing || IsDisposed)
            return;
        base.Text = Text;
        InvalidateItemDisplay();
    }

    private void InvalidateItemDisplay()
    {
        Invalidate();
        if (DroppedDown)
            _results.Invalidate();
    }

    internal void InvalidateItemRegions(Predicate<object> changed, Func<Rectangle, Rectangle> getRegion)
    {
        if (SelectedItem is { } selected && changed(selected))
        {
            var region = Rectangle.Intersect(getRegion(GetSelectionBounds()), ClientRectangle);
            if (region.Width > 0 && region.Height > 0)
                Invalidate(region);
        }

        if (!DroppedDown || _visibleItems.Count == 0)
            return;

        var viewport = _results.ClientRectangle;
        for (var index = _results.TopIndex; index < _visibleItems.Count; index++)
        {
            var row = _results.GetItemRectangle(index);
            if (row.Top >= viewport.Bottom)
                break;
            if (!changed(_visibleItems[index]))
                continue;
            var region = Rectangle.Intersect(getRegion(row), viewport);
            if (region.Width > 0 && region.Height > 0)
                _results.Invalidate(region);
        }
    }

    protected override Size DefaultSize => new(240, 30);

    public override Size GetPreferredSize(Size proposedSize) =>
        new(Math.Max(ScaleSize(48), Width), Math.Max(ScaleSize(30), Font.Height + ScaleSize(12)));

    private int ScaleSize(float value) => Math.Max(1, (int)Math.Round(value * DeviceDpi / 96f));
    private int SearchAreaHeight => Math.Max(ScaleSize(40), _searchTextBox.PreferredHeight + ScaleSize(16));

    private int FindItemIndex(object? item)
    {
        if (item is null)
            return -1;
        // Prefer identity when two distinct entries compare equal.
        for (var index = 0; index < _items.Count; index++)
            if (ReferenceEquals(_items[index], item))
                return index;
        return _items.IndexOf(item);
    }

    private void NotifySelectionChanged(int previousIndex, object? previousItem)
    {
        base.Text = Text;
        Invalidate();
        _results.Invalidate();
        if (previousIndex == _selectedIndex && ReferenceEquals(previousItem, SelectedItem))
            return;
        if (IsHandleCreated)
            AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
        SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
    }

    private void HighlightSelection()
    {
        var visibleIndex = _visibleItemIndices.IndexOf(_selectedIndex);
        _results.SelectedIndex = visibleIndex >= 0 ? visibleIndex : _visibleItems.Count > 0 ? 0 : -1;
    }

    private void SearchTextBox_TextChanged(object? sender, EventArgs e)
    {
        if (_changingSearch || _disposing)
            return;
        var candidate = _results.SelectedIndex >= 0
            ? _visibleItemIndices[_results.SelectedIndex] : _selectedIndex;
        RebuildResults(candidate);
    }

    private void RebuildResults(int preferredIndex)
    {
        var terms = _searchTextBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var indices = new List<int>();
        var matches = new List<object>();
        for (var index = 0; index < _items.Count; index++)
        {
            var text = GetItemText(_items[index]);
            if (!terms.All(term => text.Contains(term, StringComparison.OrdinalIgnoreCase)))
                continue;
            indices.Add(index);
            matches.Add(_items[index]);
        }

        _results.BeginUpdate();
        try
        {
            _visibleItemIndices = indices.AsReadOnly();
            _visibleItems = matches.AsReadOnly();
            _results.Items.Clear();
            _results.Items.AddRange(matches.ToArray());
            var candidate = indices.IndexOf(preferredIndex);
            if (candidate < 0)
                candidate = indices.IndexOf(_selectedIndex);
            _results.SelectedIndex = candidate >= 0 ? candidate : matches.Count > 0 ? 0 : -1;
            if (matches.Count == 0 && _results.Focused && DroppedDown)
                _searchTextBox.Focus();
            _results.Visible = matches.Count > 0;
            _emptyMessage.Visible = matches.Count == 0;
        }
        finally
        {
            _results.EndUpdate();
        }
        UpdatePopupBounds();
    }

    private void OpenPopup()
    {
        if (_disposing || IsDisposed || !Enabled || !Visible || _opening || DroppedDown)
            return;
        _opening = true;
        try
        {
            _changingSearch = true;
            try
            {
                _searchTextBox.Clear();
            }
            finally
            {
                _changingSearch = false;
            }
            ApplyPopupTheme();
            UpdateMetrics();
            RebuildResults(_selectedIndex);
            var bounds = CalculatePopupBounds();
            SizePopup(bounds.Size);
            _popup.Show(this, PointToClient(bounds.Location));
        }
        finally
        {
            _opening = false;
        }
    }

    private void ClosePopup(bool restoreFocus)
    {
        if (!DroppedDown)
            return;
        _restoreFocusOnClose = restoreFocus;
        _popup.Close();
    }

    private void Popup_Opened(object? sender, EventArgs e)
    {
        // ToolStrip can rescale its host when moving between monitors.
        UpdatePopupBounds();
        Invalidate();
        if (IsHandleCreated)
            AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
        DropDown?.Invoke(this, EventArgs.Empty);
        if (DroppedDown)
            _searchTextBox.Focus();
    }

    private void Popup_Closing(object? sender, ToolStripDropDownClosingEventArgs e)
    {
        // Let the selector's mouse handler toggle it, instead of closing and
        // immediately reopening it in response to the same mouse press.
        if (e.CloseReason == ToolStripDropDownCloseReason.AppClicked && Enabled &&
            RectangleToScreen(ClientRectangle).Contains(Cursor.Position))
            e.Cancel = true;
    }

    private void Popup_Closed(object? sender, ToolStripDropDownClosedEventArgs e)
    {
        var restoreFocus = _restoreFocusOnClose || e.CloseReason == ToolStripDropDownCloseReason.Keyboard;
        _restoreFocusOnClose = false;
        if (_disposing)
            return;
        Invalidate();
        if (restoreFocus && Enabled && CanFocus)
            Focus();
        if (IsHandleCreated)
            AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
        DropDownClosed?.Invoke(this, EventArgs.Empty);
    }

    private Rectangle CalculatePopupBounds()
    {
        var anchor = RectangleToScreen(ClientRectangle);
        var area = Screen.FromRectangle(anchor).WorkingArea;
        var border = ScaleSize(1);
        var header = SearchAreaHeight + border * 2;
        var rows = Math.Min(MaxDropDownItems, Math.Max(1, _visibleItems.Count));
        var desiredHeight = header + rows * ItemHeight;
        var below = Math.Max(0, area.Bottom - anchor.Bottom);
        var above = Math.Max(0, anchor.Top - area.Top);
        var useBelow = desiredHeight <= below || below >= above;
        var available = useBelow ? below : above;
        rows = Math.Min(rows, Math.Max(1, (available - header) / ItemHeight));
        var size = new Size(Math.Min(area.Width, Math.Max(Width, ScaleSize(180))),
            Math.Min(area.Height, header + rows * ItemHeight));
        var x = RightToLeft == RightToLeft.Yes ? anchor.Right - size.Width : anchor.Left;
        var y = useBelow ? anchor.Bottom : anchor.Top - size.Height;
        return new Rectangle(Math.Clamp(x, area.Left, area.Right - size.Width),
            Math.Clamp(y, area.Top, area.Bottom - size.Height), size.Width, size.Height);
    }

    private void SizePopup(Size size)
    {
        _popup.Size = size;
        _host.Size = size;
        _content.Size = size;
        _content.PerformLayout();
    }

    private void UpdatePopupBounds()
    {
        if (_popup is null || !DroppedDown)
            return;
        var bounds = CalculatePopupBounds();
        SizePopup(bounds.Size);
        _popup.Location = bounds.Location;
        _content.Invalidate();
    }

    private void ApplyPopupTheme()
    {
        if (_popup is null)
            return;
        _popup.BackColor = UiTheme.Surface;
        _popup.ForeColor = UiTheme.Text;
        _popup.DropShadowEnabled = !SystemInformation.HighContrast;
        _content.BackColor = UiTheme.InputBackground;
        _searchTextBox.BackColor = UiTheme.InputBackground;
        _searchTextBox.ForeColor = UiTheme.Text;
        _searchTextBox.PlaceholderText = i18N.Translate("Search...");
        _searchTextBox.AccessibleName = _searchTextBox.PlaceholderText;
        _results.BackColor = UiTheme.Surface;
        _results.ForeColor = UiTheme.Text;
        _results.AccessibleName = AccessibleName ?? Name;
        _emptyMessage.BackColor = UiTheme.Surface;
        _emptyMessage.ForeColor = UiTheme.SecondaryText;
        _emptyMessage.Text = i18N.Translate("No results");
        _emptyMessage.AccessibleName = _emptyMessage.Text;
    }

    private void UpdateMetrics()
    {
        if (_popup is null)
            return;
        _popup.Font = Font;
        _content.Font = Font;
        _results.ItemHeight = ItemHeight;
        _content.RightToLeft = RightToLeft;
        MinimumSize = new Size(ScaleSize(48), Font.Height + ScaleSize(12));
        _content.PerformLayout();
        Invalidate();
    }

    private void Results_DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _visibleItemIndices.Count)
            return;
        PaintItem(e.Graphics, e.Bounds, _visibleItemIndices[e.Index], e.State);
    }

    private void PaintItem(Graphics graphics, Rectangle bounds, int index, DrawItemState state)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        if (!Enabled)
            state |= DrawItemState.Disabled;
        var disabled = (state & DrawItemState.Disabled) != 0;
        var selected = !disabled && (state & DrawItemState.Selected) != 0;
        var background = disabled ? UiTheme.WindowBackground : selected ? UiTheme.Selection : UiTheme.Surface;
        var foreground = disabled ? SystemColors.GrayText : selected ? UiTheme.SelectionText : UiTheme.Text;
        var saved = graphics.Save();
        try
        {
            graphics.SetClip(bounds, CombineMode.Intersect);
            using var brush = new SolidBrush(background);
            graphics.FillRectangle(brush, bounds);
            var args = new DrawItemEventArgs(graphics, Font, bounds, index, state, foreground, background);
            var handler = DrawItem;
            if (handler is not null)
            {
                handler(this, args);
            }
            else
            {
                var textBounds = Rectangle.Inflate(bounds, -ScaleSize(6), 0);
                if (textBounds.Width > 0)
                    TextRenderer.DrawText(graphics, GetItemText(_items[index]), Font, textBounds, foreground,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                        TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping | (RightToLeft == RightToLeft.Yes
                            ? TextFormatFlags.RightToLeft | TextFormatFlags.Right : TextFormatFlags.Left));
                args.DrawFocusRectangle();
            }
        }
        finally
        {
            graphics.Restore(saved);
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using var background = new SolidBrush(Enabled ? UiTheme.InputBackground : UiTheme.WindowBackground);
        e.Graphics.FillRectangle(background, ClientRectangle);
    }

    private Rectangle GetSelectionBounds()
    {
        var borderWidth = ScaleSize(1);
        var arrowWidth = Math.Min(ScaleSize(28), Math.Max(0, Width - borderWidth * 2));
        return new Rectangle(RightToLeft == RightToLeft.Yes ? borderWidth + arrowWidth : borderWidth, borderWidth,
            Math.Max(0, Width - arrowWidth - borderWidth * 2), Math.Max(0, Height - borderWidth * 2));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (ClientSize.Width > 1 && ClientSize.Height > 1)
        {
            var borderWidth = ScaleSize(1);
            var arrowWidth = Math.Min(ScaleSize(28), Math.Max(0, Width - borderWidth * 2));
            if (_selectedIndex >= 0)
                PaintItem(e.Graphics, GetSelectionBounds(), _selectedIndex, DrawItemState.ComboBoxEdit |
                    (Focused && ShowFocusCues ? DrawItemState.Focus : DrawItemState.None));

            var saved = e.Graphics.Save();
            try
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var centerX = RightToLeft == RightToLeft.Yes
                    ? borderWidth + arrowWidth / 2f : Width - borderWidth - arrowWidth / 2f;
                var centerY = Height / 2f;
                using var arrow = new Pen(Enabled ? UiTheme.SecondaryText : SystemColors.GrayText, ScaleSize(1));
                e.Graphics.DrawLines(arrow, new[]
                {
                    new PointF(centerX - ScaleSize(4), centerY - ScaleSize(2)),
                    new PointF(centerX, centerY + ScaleSize(2)),
                    new PointF(centerX + ScaleSize(4), centerY - ScaleSize(2))
                });
            }
            finally
            {
                e.Graphics.Restore(saved);
            }
            using var border = new Pen(!Enabled ? UiTheme.Border : Focused || DroppedDown || _hovered
                ? UiTheme.InputFocusBorder : UiTheme.InputBorder, borderWidth);
            var inset = borderWidth / 2f;
            e.Graphics.DrawRectangle(border, inset, inset, Width - borderWidth, Height - borderWidth);
        }
        base.OnPaint(e);
    }

    private void Results_MouseUp(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !Enabled || !DroppedDown)
            return;
        var index = _results.IndexFromPoint(e.Location);
        if (index < 0 || !_results.GetItemRectangle(index).Contains(e.Location))
            return;
        _results.SelectedIndex = index;
        CommitCandidate();
    }

    private void CommitCandidate()
    {
        if (!Enabled || !DroppedDown || _results.SelectedIndex < 0)
            return;
        SelectedIndex = _visibleItemIndices[_results.SelectedIndex];
        ClosePopup(true);
        if (!_disposing && !IsDisposed)
            SelectionChangeCommitted?.Invoke(this, EventArgs.Empty);
    }

    private void MoveCandidate(int distance)
    {
        if (_visibleItems.Count == 0)
            return;
        var index = _results.SelectedIndex;
        _results.SelectedIndex = index < 0 ? distance < 0 ? _visibleItems.Count - 1 : 0
            : Math.Clamp(index + distance, 0, _visibleItems.Count - 1);
    }

    private bool ProcessPopupKey(Keys keyData)
    {
        if (!Enabled || !DroppedDown)
            return false;
        switch (keyData)
        {
            case Keys.Escape:
            case Keys.F4:
            case Keys.Alt | Keys.Down:
            case Keys.Alt | Keys.Up:
                ClosePopup(true);
                return true;
            case Keys.Enter:
                CommitCandidate();
                return true;
            case Keys.Up:
                MoveCandidate(-1);
                return true;
            case Keys.Down:
                MoveCandidate(1);
                return true;
            case Keys.PageUp:
                MoveCandidate(-Math.Max(1, _results.ClientSize.Height / ItemHeight));
                return true;
            case Keys.PageDown:
                MoveCandidate(Math.Max(1, _results.ClientSize.Height / ItemHeight));
                return true;
            case Keys.Tab:
            case Keys.Shift | Keys.Tab:
                ClosePopup(true);
                var container = (Control?)FindForm() ?? GetContainerControl() as Control ?? Parent;
                container?.SelectNextControl(this, keyData == Keys.Tab, true, true, true);
                return true;
            default:
                return false;
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (ProcessPopupKey(keyData))
            return true;
        if (Enabled && (keyData == Keys.F4 || keyData == (Keys.Alt | Keys.Down) ||
            keyData is Keys.Enter or Keys.Space or Keys.Up or Keys.Down))
        {
            OpenPopup();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (!e.Handled && Enabled && !char.IsControl(e.KeyChar) && (ModifierKeys & (Keys.Alt | Keys.Control)) == 0)
        {
            OpenPopup();
            if (DroppedDown)
            {
                _searchTextBox.SelectedText = e.KeyChar.ToString();
                e.Handled = true;
            }
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (Enabled && e.Button == MouseButtons.Left)
        {
            if (DroppedDown)
                ClosePopup(true);
            else
            {
                Focus();
                OpenPopup();
            }
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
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
        if (!Enabled && _popup is not null)
            ClosePopup(false);
        Invalidate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible && _popup is not null)
            ClosePopup(false);
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateMetrics();
        UpdatePopupBounds();
    }

    protected override void OnRightToLeftChanged(EventArgs e)
    {
        base.OnRightToLeftChanged(e);
        UpdateMetrics();
        UpdatePopupBounds();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        UpdateMetrics();
        UpdatePopupBounds();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        UpdatePopupBounds();
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        if (_popup is not null)
        {
            ApplyPopupTheme();
            InvalidateItemDisplay();
            if (DroppedDown)
                _content.Invalidate();
        }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (_popup is not null)
            ClosePopup(false);
        base.OnHandleDestroyed(e);
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new SelectorAccessibleObject(this);

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposing)
        {
            _disposing = true;
            _searchTextBox.TextChanged -= SearchTextBox_TextChanged;
            _results.DrawItem -= Results_DrawItem;
            _results.MouseUp -= Results_MouseUp;
            _popup.Opened -= Popup_Opened;
            _popup.Closing -= Popup_Closing;
            _popup.Closed -= Popup_Closed;
            // The dropdown owns its host, which owns the content and all child controls.
            // Font is borrowed from this control; no additional fonts are allocated.
            _popup.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class PopupContent : UserControl
    {
        private readonly SearchableSelector _owner;

        public PopupContent(SearchableSelector owner)
        {
            _owner = owner;
            AutoScaleMode = AutoScaleMode.None;
            TabStop = false;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.ResizeRedraw, true);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
            _owner.ProcessPopupKey(keyData) || base.ProcessCmdKey(ref msg, keyData);

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (_owner is null)
                return;
            var border = _owner.ScaleSize(1);
            var header = _owner.SearchAreaHeight;
            var iconSpace = _owner.ScaleSize(34);
            var padding = _owner.ScaleSize(10);
            var textHeight = _owner._searchTextBox.PreferredHeight;
            _owner._searchTextBox.SetBounds(border + (RightToLeft == RightToLeft.Yes ? padding : iconSpace),
                border + (header - textHeight) / 2, Math.Max(1, Width - border * 2 - iconSpace - padding), textHeight);
            var listBounds = new Rectangle(border, border + header, Math.Max(1, Width - border * 2),
                Math.Max(1, Height - header - border * 2));
            _owner._results.Bounds = listBounds;
            _owner._emptyMessage.Bounds = listBounds;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var borderWidth = _owner.ScaleSize(1);
            var header = _owner.SearchAreaHeight;
            var saved = e.Graphics.Save();
            try
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var icon = new Pen(UiTheme.SecondaryText, _owner.ScaleSize(1));
                var x = RightToLeft == RightToLeft.Yes ? Width - _owner.ScaleSize(19) : _owner.ScaleSize(16);
                var y = borderWidth + header / 2f - _owner.ScaleSize(2);
                var radius = _owner.ScaleSize(5);
                e.Graphics.DrawEllipse(icon, x - radius, y - radius, radius * 2, radius * 2);
                e.Graphics.DrawLine(icon, x + radius * .7f, y + radius * .7f,
                    x + _owner.ScaleSize(9), y + _owner.ScaleSize(9));
            }
            finally
            {
                e.Graphics.Restore(saved);
            }
            using var border = new Pen(UiTheme.InputBorder, borderWidth);
            var inset = borderWidth / 2f;
            if (Width > borderWidth && Height > borderWidth)
                e.Graphics.DrawRectangle(border, inset, inset, Width - borderWidth, Height - borderWidth);
            e.Graphics.DrawLine(border, borderWidth, header, Width - borderWidth, header);
        }
    }

    private sealed class SelectorDropDown : ToolStripDropDown
    {
        private readonly SearchableSelector _owner;

        public SelectorDropDown(SearchableSelector owner)
        {
            _owner = owner;
            DoubleBuffered = true;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
            _owner.ProcessPopupKey(keyData) || base.ProcessCmdKey(ref msg, keyData);
    }

    private sealed class SelectorAccessibleObject : ControlAccessibleObject
    {
        private readonly SearchableSelector _owner;

        public SelectorAccessibleObject(SearchableSelector owner) : base(owner) => _owner = owner;
        public override AccessibleRole Role => AccessibleRole.ComboBox;
        public override string? Value { get => _owner.Text; set { } }
        public override string DefaultAction => i18N.Translate(_owner.DroppedDown ? "Close" : "Search...");
        public override AccessibleStates State => base.State | AccessibleStates.ReadOnly |
            (_owner.DroppedDown ? AccessibleStates.Expanded : AccessibleStates.Collapsed);
        public override void DoDefaultAction()
        {
            if (_owner.Enabled)
                _owner.DroppedDown = !_owner.DroppedDown;
        }
    }
}
