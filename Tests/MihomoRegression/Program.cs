using System.Collections;
using System.Text;
using Netch;
using Netch.Utils;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        if (!File.Exists(Path.Combine(Global.NetchDir, ".mihomo-regression-sandbox")))
        {
            Console.Error.WriteLine("Run Tests/MihomoRegression/Run.ps1 to prepare an isolated sandbox.");
            return 1;
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        i18N.Data = new Hashtable();

        using var context = new ApplicationContext();
        using var dispatcher = new Control();
        _ = dispatcher.Handle;
        var result = 1;
        dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                NodeChecks.Run();
                Console.WriteLine("PASS: Mihomo typed/raw node mapping, SSR sharing and editor checks.");
                await StatusChecks.RunAsync();
                Console.WriteLine("PASS: main-window delay and connection status checks.");
                await LoopbackSsrFixture.RunAsync();
                Console.WriteLine("PASS: Mihomo configuration, lifecycle and loopback transport checks.");
                result = 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
            }
            finally
            {
                context.ExitThread();
            }
        }));
        Application.Run(context);
        return result;
    }
}
