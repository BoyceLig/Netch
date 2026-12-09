using System.Runtime.InteropServices;

namespace Netch.Forms;

internal sealed class UserAgentComboBox : ComboBox
{
    private readonly DropDownWindow _listWindow;

    public UserAgentComboBox()
    {
        _listWindow = new DropDownWindow(this);
        DrawMode = DrawMode.OwnerDrawFixed;
    }

    internal int PresetCount { get; set; }
    internal event Action<string>? DeleteRequested;

    internal bool CanDelete(int index) => index >= PresetCount && index < Items.Count;

    internal Rectangle DeleteBounds(Rectangle row)
    {
        var width = Math.Min(row.Width, Math.Max(row.Height, 24 * DeviceDpi / 96));
        return new Rectangle(row.Right - width, row.Top, width, row.Height);
    }

    protected override void OnDropDown(EventArgs e)
    {
        base.OnDropDown(e);
        var info = new ComboBoxInfo { Size = Marshal.SizeOf<ComboBoxInfo>() };
        if (_listWindow.Handle == IntPtr.Zero && GetComboBoxInfo(Handle, ref info) && info.List != IntPtr.Zero)
            _listWindow.AssignHandle(info.List);
    }

    protected override void OnDropDownClosed(EventArgs e)
    {
        _listWindow.Detach();
        base.OnDropDownClosed(e);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        _listWindow.Detach();
        base.OnHandleDestroyed(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (DroppedDown && keyData == (Keys.Shift | Keys.Delete) && RequestDelete(SelectedIndex))
            return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private bool RequestDelete(int index)
    {
        if (!CanDelete(index) || Items[index] is not string value)
            return false;
        BeginInvoke(() => DeleteRequested?.Invoke(value));
        return true;
    }

    private sealed class DropDownWindow(UserAgentComboBox owner) : NativeWindow
    {
        private int _pressedIndex = -1;

        internal void Detach()
        {
            _pressedIndex = -1;
            if (Handle != IntPtr.Zero)
                ReleaseHandle();
        }

        protected override void WndProc(ref Message m)
        {
            const int mouseDown = 0x0201;
            const int mouseUp = 0x0202;
            const int mouseDoubleClick = 0x0203;
            if (m.Msg is mouseDown or mouseDoubleClick)
            {
                _pressedIndex = GetDeleteIndex(m.LParam);
                if (_pressedIndex >= 0)
                    return;
            }
            else if (m.Msg == mouseUp && _pressedIndex >= 0)
            {
                var index = _pressedIndex;
                _pressedIndex = -1;
                if (GetDeleteIndex(m.LParam) == index)
                    owner.RequestDelete(index);
                return;
            }
            base.WndProc(ref m);
        }

        private int GetDeleteIndex(IntPtr coordinates)
        {
            const int itemFromPoint = 0x01A9;
            const int getItemRect = 0x0198;
            var hit = SendMessage(Handle, itemFromPoint, IntPtr.Zero, coordinates).ToInt32();
            var index = hit & 0xffff;
            if ((hit >> 16) != 0 || !owner.CanDelete(index) ||
                SendMessage(Handle, getItemRect, (IntPtr)index, out var bounds) == (IntPtr)(-1))
                return -1;

            var point = new Point(unchecked((short)coordinates.ToInt32()), unchecked((short)(coordinates.ToInt32() >> 16)));
            var row = Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
            return owner.DeleteBounds(row).Contains(point) ? index : -1;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ComboBoxInfo
    {
        public int Size;
        public NativeRect Item, Button;
        public int ButtonState;
        public IntPtr Combo, Edit, List;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetComboBoxInfo(IntPtr window, ref ComboBoxInfo info);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr parameter, IntPtr data);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr parameter, out NativeRect data);
}
