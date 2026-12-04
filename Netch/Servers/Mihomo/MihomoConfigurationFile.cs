using System.Text;
using System.Text.Json.Nodes;

namespace Netch.Servers;

internal sealed class MihomoConfigurationFile : IAsyncDisposable
{
    private int _disposed;

    private MihomoConfigurationFile(string directoryPath)
    {
        DirectoryPath = directoryPath;
        FilePath = Path.Combine(directoryPath, "config.json");
    }

    public string DirectoryPath { get; }
    public string FilePath { get; }

    public static async Task<MihomoConfigurationFile> CreateAsync(JsonObject root, CancellationToken cancellationToken)
    {
        var configuration = new MihomoConfigurationFile(Directory.CreateTempSubdirectory("netch-mihomo-").FullName);
        try
        {
            await File.WriteAllTextAsync(configuration.FilePath, root.ToJsonString(), new UTF8Encoding(false), cancellationToken);
            return configuration;
        }
        catch
        {
            await configuration.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(DirectoryPath, true);
                return;
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt < 4)
                {
                    await Task.Delay(50);
                    continue;
                }
                Log.Warning("Could not remove temporary Mihomo configuration ({ErrorType}).", error.GetType().Name);
                return;
            }
        }
    }
}
