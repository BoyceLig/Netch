using System.ComponentModel;

// Test-only stand-ins for the dependencies that i18N.cs pulls in from the main app
// (Serilog's Log via a global using, and Netch.Utils.Utils.ComponentIterator).
// Challenge controls translate static strings directly; generic form traversal is not used.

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
        }
    }
}
