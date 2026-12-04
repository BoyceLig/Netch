namespace Netch.Properties;

// Test-only stand-in for the generated Netch.Properties.Resources class.
// i18N.cs reads the zh-CN language JSON from Resources.zh_CN; here it is loaded
// from the zh-CN file that the project copies next to the test assembly.
internal static class Resources
{
    public static byte[] zh_CN => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "zh-CN"));
}
