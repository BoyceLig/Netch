using System.ComponentModel;
using Netch.Utils;

namespace Netch.Forms;

/// <summary>
///     下拉多选控件：收起时显示已选摘要，展开时用复选列表在固定选项集合中多选，点击项不关闭浮层。
///     外观跟随 <see cref="UiTheme"/>。对外暴露 <see cref="SelectedItems"/> 与逗号分隔的 <see cref="Text"/>。
/// </summary>
[ToolboxItem(false)]
public sealed class MultiSelectDropDown : Control
{
    private readonly List<string> _items = new();
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly ToolStripDropDown _popup;
    private readonly CheckedListBox _list;
    private bool _building;

    public MultiSelectDropDown()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint, true);
        Height = Scale(34);
        MinimumSize = new Size(Scale(100), Scale(34));
        BackColor = UiTheme.InputBackground;
        ForeColor = UiTheme.Text;
        AccessibleName = "Multiple choice";
        Cursor = Cursors.Hand;

        _list = new CheckedListBox
        {
            CheckOnClick = true,
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = UiTheme.Surface,
            ForeColor = UiTheme.Text,
            Font = UiTheme.DefaultFont,
            Padding = new Padding(Scale(4))
        };
        _list.ItemCheck += List_ItemCheck;
        _list.KeyDown += List_KeyDown;

        var host = new ToolStripControlHost(_list) { Padding = Padding.Empty, Margin = Padding.Empty, AutoSize = false };
        _popup = new ToolStripDropDown
        {
            AutoSize = false,
            BackColor = UiTheme.Surface,
            Padding = Padding.Empty,
            Margin = Padding.Empty,
            DropShadowEnabled = !SystemInformation.HighContrast
        };
        _popup.Items.Add(host);
        _popup.Opened += (_, _) => Invalidate();
        _popup.Closed += (_, _) => Invalidate();

        Click += (_, _) => OpenPopup();
        KeyDown += MultiSelectDropDown_KeyDown;
        EnabledChanged += (_, _) => { if (!Enabled) _popup.Close(); };
    }

    /// <summary>固定候选选项集合。</summary>
    public IReadOnlyList<string> Items => _items;

    /// <summary>当前选中的值。</summary>
    public IReadOnlyCollection<string> SelectedItems => _selected;

    /// <summary>无选中时的占位提示。</summary>
    public string PlaceholderText { get; set; } = string.Empty;

    /// <summary>用候选集合与选中值初始化。</summary>
    public void SetItems(IEnumerable<string> items, IEnumerable<string>? selected = null)
    {
        _items.Clear();
        _items.AddRange(items.Where(item => !string.IsNullOrWhiteSpace(item)));
        var chosen = new HashSet<string>(selected ?? [], StringComparer.OrdinalIgnoreCase);
        _selected.Clear();
        foreach (var item in _items.Where(chosen.Contains))
            _selected.Add(item);

        _building = true;
        _list.Items.Clear();
        foreach (var item in _items)
            _list.Items.Add(item, _selected.Contains(item));
        _building = false;

        _popup.Size = new Size(Math.Max(Width, Scale(180)), Math.Min(Scale(260), Math.Max(Scale(80), _items.Count * Scale(22) + Scale(16))));
        Invalidate();
        OnValuesChanged();
    }

    /// <summary>与现有绑定机制兼容的文本表示：逗号分隔的选中值。</summary>
    public override string Text
    {
        get => string.Join(", ", _items.Where(_selected.Contains));
        set
        {
            var chosen = new HashSet<string>((value ?? string.Empty).Split([',', ';'], StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Trim()), StringComparer.OrdinalIgnoreCase);
            _building = true;
            _selected.Clear();
            for (var i = 0; i < _list.Items.Count; i++)
            {
                var item = _list.Items[i].ToString() ?? string.Empty;
                var isChecked = chosen.Contains(item);
                if (isChecked)
                    _selected.Add(item);
                if (_list.GetItemChecked(i) != isChecked)
                    _list.SetItemChecked(i, isChecked);
            }
            _building = false;
            Invalidate();
        }
    }

    protected override void OnCreateControl()
    {
        base.OnCreateControl();
        if (_list.Items.Count == 0 && _items.Count > 0)
            SetItems(_items, _selected);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (ClientSize.Width < 2 || ClientSize.Height < 2)
            return;
        var focused = ContainsFocus || _popup.Visible;
        using (var border = new Pen(!Enabled ? UiTheme.Border : focused ? UiTheme.InputFocusBorder : UiTheme.InputBorder))
            e.Graphics.DrawRectangle(border, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);

        var text = Text;
        var display = text.Length > 0 ? text : PlaceholderText;
        var color = text.Length > 0 ? (!Enabled ? SystemColors.GrayText : ForeColor) : UiTheme.SecondaryText;
        TextRenderer.DrawText(e.Graphics, display, Font,
            Rectangle.Inflate(ClientRectangle, -Scale(8), 0), color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        var arrow = new Rectangle(ClientSize.Width - Scale(20), (ClientSize.Height - Scale(8)) / 2, Scale(10), Scale(8));
        using var glyph = new Pen(!Enabled ? SystemColors.GrayText : UiTheme.SecondaryText, Math.Max(1.5f, DeviceDpi / 64f));
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var middle = new Point(arrow.Left + arrow.Width / 2, arrow.Top + (arrow.Height - 2) / 2);
        e.Graphics.DrawLines(glyph,
            [new Point(middle.X - Scale(4), middle.Y), new Point(middle.X, middle.Y + Scale(4)), new Point(middle.X + Scale(4), middle.Y)]);
    }

    private void OpenPopup()
    {
        if (!Enabled || _popup.Visible)
            return;
        _popup.Size = new Size(Math.Max(Width, Scale(180)), Math.Min(Scale(260), Math.Max(Scale(80), _items.Count * Scale(22) + Scale(16))));
        _popup.Show(this, new Point(0, Height));
    }

    private void List_ItemCheck(object? sender, ItemCheckEventArgs e)
    {
        if (_building || e.Index < 0 || e.Index >= _items.Count)
            return;
        var item = _items[e.Index];
        if (e.NewValue == CheckState.Checked)
            _selected.Add(item);
        else
            _selected.Remove(item);
        Invalidate();
        OnValuesChanged();
    }

    private void List_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
            _popup.Close();
    }

    private void MultiSelectDropDown_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space or Keys.Down)
        {
            OpenPopup();
            e.SuppressKeyPress = true;
        }
    }

    private void OnValuesChanged() => ValuesChanged?.Invoke(this, EventArgs.Empty);

    public event EventHandler? ValuesChanged;

    private int Scale(int value) => Math.Max(1, (int)Math.Round(value * DeviceDpi / 96f));
}
