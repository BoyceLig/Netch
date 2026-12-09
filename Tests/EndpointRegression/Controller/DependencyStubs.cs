using System.ComponentModel;

// Test-only stand-ins for the dependencies used by translation and UI styling.
// Match the production walker so the source-linked dialog themes its children.

internal static class Log
{
    public static void Debug(string message, params object?[] args) { }

    public static void Information(string message, params object?[] args) { }

    public static void Warning(string message, params object?[] args) { }

    public static void Warning(Exception? exception, string message, params object?[] args) { }

    public static void Error(string message, params object?[] args) { }

    public static void Error(Exception? exception, string message, params object?[] args) { }
}

namespace Netch.Utils
{
    internal static class Utils
    {
        public static void ComponentIterator(in Component component, in Action<Component> func)
        {
            func.Invoke(component);
            switch (component)
            {
                case ListView list:
                    foreach (ColumnHeader column in list.Columns)
                        ComponentIterator(column, func);
                    break;
                case ToolStripMenuItem menuItem:
                    foreach (ToolStripItem item in menuItem.DropDownItems)
                        ComponentIterator(item, func);
                    break;
                case MenuStrip menu:
                    foreach (ToolStripItem item in menu.Items)
                        ComponentIterator(item, func);
                    break;
                case ContextMenuStrip menu:
                    foreach (ToolStripItem item in menu.Items)
                        ComponentIterator(item, func);
                    break;
                case Control control:
                    foreach (Control child in control.Controls)
                        ComponentIterator(child, func);
                    if (control.ContextMenuStrip != null)
                        ComponentIterator(control.ContextMenuStrip, func);
                    break;
            }
        }
    }
}
