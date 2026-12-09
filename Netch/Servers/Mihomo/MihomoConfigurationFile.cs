using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Netch.Servers;

internal sealed class MihomoConfigurationFile : IAsyncDisposable
{
    // Mihomo reads this JSON as YAML. The YAML parser rejects UTF-16 surrogate
    // escapes, but accepts the equivalent UTF-8 code point. Consume escaped
    // backslashes as pairs so literal \u sequences in credentials stay literal.
    private static readonly Regex UnicodeEscapes = new(
        @"\\\\|\\u([dD][89aAbB][0-9a-fA-F]{2})\\u([dD][c-fC-F][0-9a-fA-F]{2})",
        RegexOptions.CultureInvariant);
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
            if (root["dns"]?["fallback"] is JsonArray { Count: > 0 } &&
                root["dns"]?["fallback-filter"]?["geoip"]?.ToString() != "false")
            {
                var countryDatabase = Path.Combine(Global.NetchDir, "bin", "GeoLite2-Country.mmdb");
                if (File.Exists(countryDatabase))
                    File.Copy(countryDatabase, Path.Combine(configuration.DirectoryPath, "Country.mmdb"));
            }
            var text = UnicodeEscapes.Replace(root.ToJsonString(), match => match.Groups[1].Success
                ? new string([(char)Convert.ToInt32(match.Groups[1].Value, 16), (char)Convert.ToInt32(match.Groups[2].Value, 16)])
                : match.Value);
            await File.WriteAllTextAsync(configuration.FilePath, text, new UTF8Encoding(false), cancellationToken);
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
