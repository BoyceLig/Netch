using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Netch.Forms;

namespace Netch.Utils;

public static class UiTheme
{
    private static readonly ConditionalWeakTable<Component, ForegroundState> Foregrounds = new();
    private static readonly ConditionalWeakTable<Button, ButtonState> Buttons = new();
    private static readonly ConditionalWeakTable<Control, InputState> Inputs = new();
    private static readonly ToolStripRenderer Renderer = new ToolStripProfessionalRenderer(new FlatColors { UseSystemColors = false }) { RoundedEdges = false };

    public static Font DefaultFont { get; } = new("Segoe UI", 9.25f);
    public static Font HeadingFont { get; } = new("Segoe UI Semibold", 9.25f);
    public static Color WindowBackground => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(248, 250, 252);
    public static Color Surface => SystemInformation.HighContrast ? SystemColors.Window : Color.White;
    public static Color Text => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(15, 23, 42);
    public static Color SecondaryText => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(71, 85, 105);
    public static Color Accent => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(37, 99, 235);
    public static Color Border => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(226, 232, 240);
    public static Color Hover => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(241, 245, 249);
    public static Color Selection => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(219, 234, 254);
    public static Color SelectionText => SystemInformation.HighContrast ? SystemColors.HighlightText : Text;
    public static Color WarningBackground => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(254, 243, 199);
    public static Color SuccessBackground => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(220, 252, 231);
    public static Color SuccessText => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(22, 101, 52);
    public static Color WarningText => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(146, 64, 14);
    public static Color ErrorBackground => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(254, 226, 226);
    public static Color ErrorText => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(153, 27, 27);
    public static Color InputBackground => SystemInformation.HighContrast ? SystemColors.Window : Color.White;
    public static Color InputBorder => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(203, 213, 225);
    public static Color InputFocusBorder => SystemInformation.HighContrast ? SystemColors.Highlight : Accent;
    public static Color TabBackground => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(241, 245, 249);
    public static Color TabSelectedBackground => Surface;
    public static Color TabHoverBackground => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(226, 232, 240);

    /// <summary>Batch changes throughout a control tree, including descendants added during construction.</summary>
    internal static IDisposable BatchLayout(Control root) => new LayoutBatch(root);

    private sealed class LayoutBatch : IDisposable
    {
        private readonly List<Control> _controls = new();
        private readonly HashSet<Control> _seen = new();

        internal LayoutBatch(Control root) => Add(root);

        private void Add(Control control)
        {
            if (!_seen.Add(control))
                return;
            control.SuspendLayout();
            control.ControlAdded += ControlAdded;
            _controls.Add(control);
            foreach (Control child in control.Controls)
                Add(child);
        }

        private void ControlAdded(object? sender, ControlEventArgs args)
        {
            if (args.Control != null)
                Add(args.Control);
        }

        public void Dispose()
        {
            foreach (var control in _controls)
                control.ControlAdded -= ControlAdded;
            // Lay out children while ancestors remain suspended so docked controls receive their final bounds.
            for (var index = _controls.Count - 1; index > 0; index--)
                if (!_controls[index].IsDisposed)
                    _controls[index].ResumeLayout(true);
            if (_controls.Count > 0 && !_controls[0].IsDisposed)
                _controls[0].ResumeLayout(true);
            _controls.Clear();
            _seen.Clear();
        }
    }

    public static void Apply(Component root)
    {
        if (root is Form form)
        {
            form.SuspendLayout();
            try
            {
                form.Font = SystemInformation.HighContrast ? SystemFonts.MessageBoxFont : DefaultFont;
                form.SystemColorsChanged -= Form_SystemColorsChanged;
                form.SystemColorsChanged += Form_SystemColorsChanged;
                Utils.ComponentIterator(root, ApplyComponent);
            }
            finally
            {
                form.ResumeLayout(true);
            }
        }
        else
        {
            Utils.ComponentIterator(root, ApplyComponent);
        }
    }

    public static void PrimaryButton(Button button)
    {
        Buttons.GetValue(button, _ => new ButtonState()).Primary = true;
        ApplyButton(button);
    }

    private static void Form_SystemColorsChanged(object? sender, EventArgs e)
    {
        if (sender is Form form && !form.IsDisposed)
            Apply(form);
    }

    private static void ApplyComponent(Component component)
    {
        if (component is ToolStripItem item)
        {
            item.ForeColor = Foreground(item, item.ForeColor);
            item.BackColor = Surface;
            if (item is ToolStripStatusLabel { IsLink: true } link)
            {
                link.LinkColor = Accent;
                link.ActiveLinkColor = Accent;
            }
            if (item is ToolStripDropDownItem { HasDropDownItems: true } dropDown)
            {
                dropDown.DropDown.BackColor = Surface;
                dropDown.DropDown.Renderer = SystemInformation.HighContrast ? new ToolStripSystemRenderer() : Renderer;
            }
            return;
        }

        if (component is not Control control)
            return;

        control.ForeColor = Foreground(control, control.ForeColor);
        switch (control)
        {
            case Form:
                control.BackColor = WindowBackground;
                break;
            case Button button:
                ApplyButton(button);
                break;
            case LinkLabel link:
                link.LinkColor = Accent;
                link.ActiveLinkColor = Accent;
                link.VisitedLinkColor = Accent;
                link.LinkBehavior = LinkBehavior.HoverUnderline;
                break;
            case SettingsInputFrame inputFrame:
                inputFrame.ApplyTheme();
                break;
            case TextBoxBase textBox:
                textBox.BackColor = textBox.ReadOnly ? WindowBackground : InputBackground;
                if (textBox.BorderStyle != BorderStyle.None)
                    textBox.BorderStyle = BorderStyle.FixedSingle;
                ApplyInput(textBox);
                break;
            case ComboBox comboBox:
                ApplyComboBox(comboBox);
                break;
            case NumericUpDown numeric:
                numeric.BackColor = InputBackground;
                numeric.BorderStyle = BorderStyle.FixedSingle;
                ApplyInput(numeric);
                break;
            case ListView list:
                list.BackColor = Surface;
                list.BorderStyle = BorderStyle.FixedSingle;
                break;
            case ListBox list:
                list.BackColor = Surface;
                list.BorderStyle = BorderStyle.FixedSingle;
                break;
            case TabPage page:
                page.UseVisualStyleBackColor = false;
                page.BackColor = page.Parent is SettingsTabControl ? WindowBackground : Surface;
                break;
            case SettingsTabControl navigation:
                navigation.ApplyTheme();
                break;
            case TabControl tabs:
                tabs.Appearance = TabAppearance.Normal;
                tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
                tabs.Padding = new Point(16, 6);
                tabs.ItemSize = new Size(tabs.ItemSize.Width, Math.Max(tabs.Font.Height + 14, 32 * tabs.DeviceDpi / 96));
                tabs.DrawItem -= Tabs_DrawItem;
                tabs.DrawItem += Tabs_DrawItem;
                break;
            case GroupBox group:
                group.BackColor = Surface;
                group.FlatStyle = FlatStyle.Flat;
                group.Paint -= Group_Paint;
                group.Paint += Group_Paint;
                break;
            case ToolStrip strip:
                strip.BackColor = Surface;
                strip.Renderer = SystemInformation.HighContrast ? new ToolStripSystemRenderer() : Renderer;
                if (strip is not MenuStrip && strip is not ContextMenuStrip)
                    foreach (ToolStripItem stripItem in strip.Items)
                        Utils.ComponentIterator(stripItem, ApplyComponent);
                break;
            case CheckBox:
            case RadioButton:
                // Non-default backgrounds distinguish inherited and overridden values.
                if (control.BackColor == SystemColors.Control || control.BackColor == WindowBackground)
                    control.BackColor = control.Parent?.BackColor ?? WindowBackground;
                break;
            default:
                if (control.BackColor == SystemColors.Control || control.BackColor == WindowBackground)
                    control.BackColor = control.Parent?.BackColor ?? WindowBackground;
                break;
        }
    }

    private static Color Foreground(Component component, Color current)
    {
        var state = Foregrounds.GetValue(component, _ => new ForegroundState(current));
        if (current != state.Applied)
            state.Original = current;
        var ordinary = state.Original == SystemColors.ControlText || state.Original == SystemColors.WindowText ||
            state.Original == Color.Black || state.Original == Text;
        state.Applied = SystemInformation.HighContrast ? SystemColors.ControlText : ordinary ? Text : state.Original;
        return state.Applied;
    }

    private static void ApplyButton(Button button)
    {
        var primary = Buttons.GetValue(button, _ => new ButtonState()).Primary;
        button.FlatStyle = SystemInformation.HighContrast ? FlatStyle.Standard : FlatStyle.Flat;
        button.UseVisualStyleBackColor = false;
        button.Cursor = Cursors.Hand;
        if (button.Parent is not SettingsSection)
            button.Font = HeadingFont;
        button.BackColor = !button.Enabled ? WindowBackground : primary ? Accent : Surface;
        button.ForeColor = !button.Enabled ? SystemColors.GrayText : primary
            ? SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White
            : Text;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = primary ? Accent : Border;
        button.FlatAppearance.MouseOverBackColor = primary
            ? SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(29, 78, 216)
            : Hover;
        button.FlatAppearance.MouseDownBackColor = primary
            ? SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(30, 64, 175)
            : Selection;
        if (button.AutoSize)
            button.Padding = new Padding(12, 4, 12, 4);
        button.EnabledChanged -= Button_EnabledChanged;
        button.EnabledChanged += Button_EnabledChanged;
    }

    private static void Button_EnabledChanged(object? sender, EventArgs e)
    {
        if (sender is Button button)
            ApplyButton(button);
    }

    private static void Tabs_DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (sender is not TabControl tabs || e.Index < 0 || e.Index >= tabs.TabCount)
            return;
        var selected = tabs.SelectedIndex == e.Index;
        var hover = !selected && e.State.HasFlag(DrawItemState.HotLight);
        var background = !tabs.Enabled ? WindowBackground : selected ? TabSelectedBackground : hover ? TabHoverBackground : TabBackground;
        var bounds = e.Bounds;
        using var brush = new SolidBrush(background);
        e.Graphics.FillRectangle(brush, bounds);
        using var pen = new Pen(Border);
        e.Graphics.DrawLine(pen, bounds.Left, bounds.Bottom - 1, bounds.Right - 1, bounds.Bottom - 1);
        if (selected)
        {
            e.Graphics.DrawLine(pen, bounds.Left, bounds.Top, bounds.Left, bounds.Bottom - 1);
            e.Graphics.DrawLine(pen, bounds.Right - 1, bounds.Top, bounds.Right - 1, bounds.Bottom - 1);
            using var accentPen = new Pen(Accent, Math.Max(2, 2 * tabs.DeviceDpi / 96));
            e.Graphics.DrawLine(accentPen, bounds.Left + 1, bounds.Top + 1, bounds.Right - 2, bounds.Top + 1);
            // Blend the selected tab into the page surface below.
            using var surfaceBrush = new SolidBrush(TabSelectedBackground);
            e.Graphics.FillRectangle(surfaceBrush, bounds.Left + 1, bounds.Bottom - 1, bounds.Width - 2, 1);
        }
        else
        {
            e.Graphics.DrawLine(pen, bounds.Left, bounds.Top, bounds.Right - 1, bounds.Top);
            e.Graphics.DrawLine(pen, bounds.Left, bounds.Top, bounds.Left, bounds.Bottom - 1);
            e.Graphics.DrawLine(pen, bounds.Right - 1, bounds.Top, bounds.Right - 1, bounds.Bottom - 1);
        }
        var textColor = !tabs.Enabled ? SystemColors.GrayText : selected ? Accent : SecondaryText;
        TextRenderer.DrawText(e.Graphics, tabs.TabPages[e.Index].Text, tabs.Font, bounds, textColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        if ((e.State & DrawItemState.Focus) != 0)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -4, -4), textColor, background);
    }

    private static void ApplyComboBox(ComboBox comboBox)
    {
        comboBox.FlatStyle = SystemInformation.HighContrast ? FlatStyle.Standard : FlatStyle.Flat;
        comboBox.BackColor = InputBackground;
        if (comboBox.DrawMode == DrawMode.Normal)
        {
            comboBox.DrawMode = DrawMode.OwnerDrawFixed;
            comboBox.DrawItem += ComboBox_DrawItem;
        }
        ApplyInput(comboBox);
        comboBox.DropDown -= Input_StateChanged;
        comboBox.DropDownClosed -= Input_StateChanged;
        comboBox.DropDown += Input_StateChanged;
        comboBox.DropDownClosed += Input_StateChanged;
    }

    private static void ComboBox_DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (sender is ComboBox comboBox)
            DrawComboBoxItem(comboBox, e);
    }

    internal static void DrawComboBoxItem(ComboBox comboBox, DrawItemEventArgs e, Rectangle deleteBounds = default)
    {
        if (e.Bounds.Width <= 0 || e.Bounds.Height <= 0)
            return;
        var selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
        var background = selected ? Selection : InputBackground;
        var foreground = !comboBox.Enabled ? SystemColors.GrayText : selected ? SelectionText : comboBox.ForeColor;
        using var fill = new SolidBrush(background);
        e.Graphics.FillRectangle(fill, e.Bounds);
        var text = e.Index >= 0 && e.Index < comboBox.Items.Count
            ? comboBox.GetItemText(comboBox.Items[e.Index]) : comboBox.Text;
        var bounds = Rectangle.Inflate(e.Bounds, -4, 0);
        if (!deleteBounds.IsEmpty)
        {
            bounds.Width = Math.Max(0, deleteBounds.Left - bounds.Left - 4);
            TextRenderer.DrawText(e.Graphics, "×", comboBox.Font, deleteBounds, foreground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        TextRenderer.DrawText(e.Graphics, text, comboBox.Font, bounds, foreground,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if ((e.State & DrawItemState.Focus) != 0)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(e.Bounds, -1, -1), foreground, background);
    }

    private static void ApplyInput(Control control)
    {
        var state = Inputs.GetValue(control, _ => new InputState());
        if (state.Hooked)
        {
            control.Invalidate();
            return;
        }
        state.Hooked = true;
        control.HandleCreated += Input_HandleCreated;
        control.HandleDestroyed += Input_HandleDestroyed;
        control.GotFocus += Input_StateChanged;
        control.LostFocus += Input_StateChanged;
        control.EnabledChanged += Input_StateChanged;
        if (control is TextBoxBase textBox)
            textBox.ReadOnlyChanged += Input_ReadOnlyChanged;
        if (control.IsHandleCreated)
            AttachInputBorder(control);
    }

    private static void Input_ReadOnlyChanged(object? sender, EventArgs e)
    {
        if (sender is TextBoxBase textBox)
            textBox.BackColor = textBox.ReadOnly ? WindowBackground : InputBackground;
        Input_StateChanged(sender, e);
    }

    private static void Input_HandleCreated(object? sender, EventArgs e)
    {
        if (sender is Control control)
            AttachInputBorder(control);
    }

    private static void Input_HandleDestroyed(object? sender, EventArgs e)
    {
        if (sender is Control control && Inputs.TryGetValue(control, out var state))
        {
            state.Border?.ReleaseHandle();
            state.Border = null;
        }
    }

    private static void AttachInputBorder(Control control)
    {
        var state = Inputs.GetValue(control, _ => new InputState());
        if (state.Border != null || control is TextBoxBase { BorderStyle: BorderStyle.None })
            return;
        state.Border = new InputBorderWindow(control);
        state.Border.AssignHandle(control.Handle);
    }

    private static void Input_StateChanged(object? sender, EventArgs e)
    {
        if (sender is not Control control)
            return;
        control.Invalidate();
        if (Inputs.TryGetValue(control, out var state))
            state.Border?.PaintBorder();
        if (control.Parent is NumericUpDown numeric && Inputs.TryGetValue(numeric, out var parentState))
        {
            numeric.Invalidate();
            parentState.Border?.PaintBorder();
        }
    }

    private sealed class InputState
    {
        public bool Hooked;
        public InputBorderWindow? Border;
    }

    /// <summary>Paints the same outline for native inputs, including their non-client borders.</summary>
    private sealed class InputBorderWindow(Control owner) : NativeWindow
    {
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            switch (m.Msg)
            {
                case 0x000F: // WM_PAINT
                case 0x0085: // WM_NCPAINT
                case 0x0007: // WM_SETFOCUS
                case 0x0008: // WM_KILLFOCUS
                case 0x000A: // WM_ENABLE
                    PaintBorder();
                    break;
                case 0x0317: // WM_PRINT
                case 0x0318: // WM_PRINTCLIENT
                    if (m.WParam != IntPtr.Zero)
                        PaintBorder(m.WParam);
                    break;
            }
        }

        internal void PaintBorder(IntPtr target = default)
        {
            if (owner.IsDisposed || !owner.IsHandleCreated || owner.Width < 2 || owner.Height < 2 ||
                owner is TextBoxBase { BorderStyle: BorderStyle.None })
                return;
            var dc = target == IntPtr.Zero ? GetWindowDC(owner.Handle) : target;
            if (dc == IntPtr.Zero)
                return;
            try
            {
                using var graphics = Graphics.FromHdc(dc);
                var focused = owner.ContainsFocus || owner is ComboBox { DroppedDown: true };
                var color = owner.Parent is SettingsInputFrame ? owner.BackColor
                    : !owner.Enabled ? Border : focused ? InputFocusBorder : InputBorder;
                if (owner is ComboBox comboBox && !SystemInformation.HighContrast)
                {
                    var width = SystemInformation.VerticalScrollBarWidth;
                    var arrow = new Rectangle(owner.Width - width - 1, 1, width, owner.Height - 2);
                    using var background = new SolidBrush(comboBox.DroppedDown ? Hover : InputBackground);
                    graphics.FillRectangle(background, arrow);
                    var center = new Point(arrow.Left + arrow.Width / 2, arrow.Top + arrow.Height / 2);
                    var half = Math.Max(3, 3 * owner.DeviceDpi / 96);
                    using var glyph = new Pen(owner.Enabled ? SecondaryText : SystemColors.GrayText, Math.Max(1.5f, owner.DeviceDpi / 64f));
                    graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    graphics.DrawLines(glyph,
                        [new Point(center.X - half, center.Y - 1), new Point(center.X, center.Y + half - 1), new Point(center.X + half, center.Y - 1)]);
                    graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
                }
                using var pen = new Pen(color);
                graphics.DrawRectangle(pen, 0, 0, owner.Width - 1, owner.Height - 1);
            }
            finally
            {
                if (target == IntPtr.Zero)
                    ReleaseDC(owner.Handle, dc);
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    }

    private static void Group_Paint(object? sender, PaintEventArgs e)
    {
        if (sender is not GroupBox group || group.ClientSize.Width < 2 || group.ClientSize.Height < 2)
            return;
        using var background = new SolidBrush(group.BackColor);
        e.Graphics.FillRectangle(background, e.ClipRectangle);
        var caption = TextRenderer.MeasureText(group.Text, group.Font);
        using var border = new Pen(Border);
        e.Graphics.DrawRectangle(border, 0, caption.Height / 2, group.ClientSize.Width - 1,
            Math.Max(0, group.ClientSize.Height - caption.Height / 2 - 1));
        if (string.IsNullOrEmpty(group.Text))
            return;
        var bounds = new Rectangle(10, 0, Math.Min(caption.Width + 8, group.ClientSize.Width - 12), caption.Height);
        e.Graphics.FillRectangle(background, bounds);
        TextRenderer.DrawText(e.Graphics, group.Text, group.Font, bounds, group.Enabled ? group.ForeColor : SystemColors.GrayText,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    private sealed class ForegroundState(Color original)
    {
        public Color Original = original;
        public Color Applied = original;
    }

    private sealed class ButtonState
    {
        public bool Primary;
    }

    private sealed class FlatColors : ProfessionalColorTable
    {
        public override Color ToolStripGradientBegin => Surface;
        public override Color ToolStripGradientMiddle => Surface;
        public override Color ToolStripGradientEnd => Surface;
        public override Color MenuStripGradientBegin => Surface;
        public override Color MenuStripGradientEnd => Surface;
        public override Color StatusStripGradientBegin => Surface;
        public override Color StatusStripGradientEnd => Surface;
        public override Color ToolStripDropDownBackground => Surface;
        public override Color ImageMarginGradientBegin => Surface;
        public override Color ImageMarginGradientMiddle => Surface;
        public override Color ImageMarginGradientEnd => Surface;
        public override Color MenuBorder => Border;
        public override Color ToolStripBorder => Border;
        public override Color MenuItemBorder => Selection;
        public override Color MenuItemSelected => Selection;
        public override Color MenuItemSelectedGradientBegin => Selection;
        public override Color MenuItemSelectedGradientEnd => Selection;
        public override Color MenuItemPressedGradientBegin => Selection;
        public override Color MenuItemPressedGradientMiddle => Selection;
        public override Color MenuItemPressedGradientEnd => Selection;
        public override Color ButtonSelectedBorder => Selection;
        public override Color ButtonSelectedGradientBegin => Selection;
        public override Color ButtonSelectedGradientMiddle => Selection;
        public override Color ButtonSelectedGradientEnd => Selection;
        public override Color ButtonPressedBorder => Selection;
        public override Color ButtonPressedGradientBegin => Selection;
        public override Color ButtonPressedGradientMiddle => Selection;
        public override Color ButtonPressedGradientEnd => Selection;
        public override Color CheckBackground => Selection;
        public override Color CheckSelectedBackground => Selection;
        public override Color CheckPressedBackground => Selection;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Surface;
    }
}
