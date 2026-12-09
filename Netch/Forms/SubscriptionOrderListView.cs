using Netch.Utils;

namespace Netch.Forms;

internal sealed class SubscriptionOrderListView : ListView
{
    private readonly System.Windows.Forms.Timer _scrollTimer = new() { Interval = 110 };
    private ListViewItem? _draggedRow;
    private int _pressY;
    private int _dragY;
    private bool _dragging;
    private DragPreview? _card;
    private DragPreview? _line;

    internal event Action<int, int>? RowMoved;

    public SubscriptionOrderListView()
    {
        DoubleBuffered = true;
        _scrollTimer.Tick += (_, _) => ScrollDuringDrag();
    }

    private bool BeginRowPress(Point point)
    {
        var hit = HitTest(point);
        var row = hit.Item ?? GetItemAt(point.X, point.Y);
        if (row == null || Items.Count < 2 || (hit.Location & ListViewHitTestLocations.StateImage) != 0)
            return false;

        Focus();
        row.Selected = true;
        row.Focused = true;
        _draggedRow = row;
        _pressY = _dragY = point.Y;
        Capture = true;
        return true;
    }

    private void TrackRowPress(int y)
    {
        if (!_dragging)
        {
            if (Math.Abs(y - _pressY) < Math.Max(1, SystemInformation.DragSize.Height / 2))
                return;
            _dragging = true;
            _scrollTimer.Start();
        }

        if (_dragY != y || _card == null)
        {
            _dragY = y;
            UpdateDragPreview();
        }
    }

    private void EndRowPress(int y)
    {
        var source = _draggedRow?.Index ?? -1;
        var insertion = _dragging ? GetInsertion(y).Index : -1;
        CancelDrag();
        if (source >= 0 && insertion >= 0)
            RowMoved?.Invoke(source, insertion > source ? insertion - 1 : insertion);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture)
            CancelDrag();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_draggedRow == null || keyData != Keys.Escape)
            return base.ProcessCmdKey(ref msg, keyData);

        CancelDrag();
        return true;
    }

    private void CancelDrag()
    {
        if (_draggedRow == null)
            return;

        _draggedRow = null;
        _dragging = false;
        _scrollTimer.Stop();
        Capture = false;
        _card?.Dispose();
        _line?.Dispose();
        _card = null;
        _line = null;
    }

    private (int Index, int Y) GetInsertion(int y)
    {
        if (TopItem is not { } first || y < 0 || y >= ClientSize.Height)
            return (-1, 0);

        var top = first.Bounds.Top;
        for (var index = first.Index; index < Items.Count; index++)
        {
            var bounds = Items[index].Bounds;
            if (bounds.Top >= ClientSize.Height)
                return (index, ClientSize.Height - 2);
            if (y < bounds.Top + bounds.Height / 2)
                return (index, Math.Max(top, bounds.Top));
            if (index == Items.Count - 1)
                return (Items.Count, Math.Min(ClientSize.Height - 2, bounds.Bottom));
        }
        return (-1, 0);
    }

    private void ScrollDuringDrag()
    {
        if (!_dragging || TopItem is not { } first)
            return;

        var height = first.Bounds.Height;
        if (height <= 0)
            return;
        if (_dragY < first.Bounds.Top + height / 2 && first.Index > 0)
            EnsureVisible(first.Index - 1);
        else if (_dragY >= ClientSize.Height - height / 2)
        {
            var visibleRows = Math.Max(1, (ClientSize.Height - first.Bounds.Top) / height);
            EnsureVisible(Math.Min(Items.Count - 1, first.Index + visibleRows));
        }
        if (TopItem?.Index != first.Index)
            UpdateDragPreview();
    }

    protected override void WndProc(ref Message m)
    {
        // Capture row presses before the native ListView starts its own drag tracking.
        const int leftDown = 0x0201;
        const int leftUp = 0x0202;
        const int mouseMove = 0x0200;
        if (m.Msg is leftDown or leftUp or mouseMove)
        {
            var coordinates = m.LParam.ToInt32();
            var point = new Point(unchecked((short)coordinates), unchecked((short)(coordinates >> 16)));
            if (m.Msg == leftDown && BeginRowPress(point))
                return;
            if (_draggedRow != null && m.Msg == mouseMove)
            {
                TrackRowPress(point.Y);
                return;
            }
            if (_draggedRow != null && m.Msg == leftUp)
            {
                EndRowPress(point.Y);
                return;
            }
        }

        base.WndProc(ref m);
    }

    private void UpdateDragPreview()
    {
        if (_draggedRow is not { } row || TopItem is not { } first || FindForm() is not { } owner)
            return;

        var top = first.Bounds.Top;
        var height = Math.Max(row.Bounds.Height, Font.Height + 8);
        var width = Math.Min(ClientSize.Width - 16, 260 * DeviceDpi / 96);
        if (width < 1 || ClientSize.Height - top < height)
            return;

        _card ??= new DragPreview(row.SubItems[1].Text, Font, ForeColor);
        _card.Place(owner, RectangleToScreen(new Rectangle(8,
            Math.Clamp(_dragY - height / 2, top, ClientSize.Height - height), width, height)));

        var insertion = GetInsertion(_dragY);
        if (insertion.Index < 0)
        {
            _line?.Hide();
            return;
        }

        _line ??= new DragPreview();
        var thickness = Math.Max(2, 2 * DeviceDpi / 96);
        var lineY = Math.Clamp(insertion.Y, top, ClientSize.Height - thickness);
        _line.Place(owner, RectangleToScreen(new Rectangle(2, lineY, ClientSize.Width - 4, thickness)));
    }

    private sealed class DragPreview : Form
    {
        internal DragPreview()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            BackColor = UiTheme.Accent;
        }

        internal DragPreview(string caption, Font font, Color foreground) : this()
        {
            Opacity = 0.72;
            Padding = new Padding(1);
            Controls.Add(new Label
            {
                AutoEllipsis = true,
                BackColor = UiTheme.Surface,
                Dock = DockStyle.Fill,
                Font = font,
                ForeColor = foreground,
                Padding = new Padding(8, 0, 8, 0),
                Text = caption,
                TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false
            });
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                const int noActivate = 0x08000000;
                const int transparent = 0x00000020;
                var parameters = base.CreateParams;
                parameters.ExStyle |= noActivate | transparent;
                return parameters;
            }
        }

        internal void Place(Form owner, Rectangle bounds)
        {
            if (Bounds != bounds)
                Bounds = bounds;
            if (!Visible)
                Show(owner);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelDrag();
            _scrollTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
