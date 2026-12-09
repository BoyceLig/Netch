using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.VisualStudio.Threading;
using Netch.JsonConverter;
using Netch.Models;

namespace Netch.Utils;

public static class Configuration
{
    /// <summary>
    ///     数据目录
    /// </summary>
    public static string DataDirectoryFullName => Path.Combine(Global.NetchDir, "data");

    public static string FileFullName => Path.Combine(DataDirectoryFullName, FileName);

    private static string BackupFileFullName => Path.Combine(DataDirectoryFullName, BackupFileName);

    private const string FileName = "settings.json";

    private const string BackupFileName = "settings.json.bak";

    private static readonly AsyncReaderWriterLock _lock = new(null);

    private static readonly JsonSerializerOptions JsonSerializerOptions = Global.NewCustomJsonSerializerOptions();

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileReplacing(string source, string destination, uint flags);

    private static void MoveFileReplacingWithRetry(string source, string destination)
    {
        const uint replaceExisting = 0x1;
        const int accessDenied = 5;
        const int sharingViolation = 32;
        const int attempts = 100;

        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (MoveFileReplacing(source, destination, replaceExisting))
                return;

            var error = Marshal.GetLastWin32Error();
            if (error is not accessDenied and not sharingViolation)
                throw new Win32Exception(error);

            Thread.Sleep(10);
        }

        throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    static Configuration()
    {
        JsonSerializerOptions.Converters.Add(new ServerConverterWithTypeDiscriminator());
        JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    }

    public static async Task LoadAsync()
    {
        try
        {
            if (!File.Exists(FileFullName))
            {
                await SaveAsync();
                return;
            }

            await using var _ = await _lock.ReadLockAsync();

            if (await LoadCoreAsync(FileFullName))
                return;

            Log.Information("Load backup configuration \"{FileName}\"", BackupFileFullName);
            if (await LoadCoreAsync(BackupFileFullName))
                return;

            var preservedFiles = new[] { FileFullName, BackupFileFullName }
                .Select(PreserveCorruptFile)
                .Where(path => path != null)
                .ToArray();
            var preservedMessage = preservedFiles.Length == 0
                ? string.Empty
                : $"\nPreserved files:\n{string.Join("\n", preservedFiles)}";
            throw new InvalidDataException($"Both configuration files are invalid.{preservedMessage}");
        }
        catch (Exception e)
        {
            Log.Error(e, "Load configuration failed");
            MessageBox.Show(
                $"Netch could not load its configuration. The original files were preserved when possible.\n\n{e.Message}",
                "Netch configuration error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Environment.Exit(-1);
        }
    }

    private static string? PreserveCorruptFile(string filename)
    {
        if (!File.Exists(filename))
            return null;

        var preservedName = $"{filename}.corrupt.{DateTime.UtcNow:yyyyMMddHHmmssfff}";
        try
        {
            File.Move(filename, preservedName);
            return preservedName;
        }
        catch (Exception e)
        {
            Log.Error(e, "Preserve corrupt configuration file \"{FileName}\" failed", filename);
            return null;
        }
    }

    private static async ValueTask<bool> LoadCoreAsync(string filename)
    {
        try
        {
            Setting settings;

            await using (var fs = new FileStream(filename, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true))
            {
                settings = (await JsonSerializer.DeserializeAsync<Setting>(fs, JsonSerializerOptions))!;
            }

            CheckSetting(settings);
            Global.Settings = settings;
            return true;
        }
        catch (Exception e)
        {
            Log.Error(e, "Load configuration file \"{FileName}\" error ", filename);
            return false;
        }
    }

    private static void CheckSetting(Setting settings)
    {
        ClashNodeConverter.MigrateSubscriptionNodes(settings.Server);
        settings.Profiles.RemoveAll(p => p.ServerRemark == string.Empty || p.ModeRemark == string.Empty);

        if (settings.Profiles.Any(p => settings.Profiles.Any(p1 => p1 != p && p1.Index == p.Index)))
            for (var i = 0; i < settings.Profiles.Count; i++)
                settings.Profiles[i].Index = i;

        // The original defaults used TCP DNS for both split-DNS upstreams.
        // Migrate only those untouched defaults; explicitly customized DNS
        // transports remain unchanged.
        var legacyChinaDns = $"tcp://{Constants.DefaultCNPrimaryDNS}:53";
        var legacyOtherDns = $"tcp://{Constants.DefaultPrimaryDNS}:53";
        if (string.Equals(settings.AioDNS.ChinaDNS, legacyChinaDns, StringComparison.OrdinalIgnoreCase))
            settings.AioDNS.ChinaDNS = $"udp://{Constants.DefaultCNPrimaryDNS}:53";
        if (string.Equals(settings.AioDNS.OtherDNS, legacyOtherDns, StringComparison.OrdinalIgnoreCase))
            settings.AioDNS.OtherDNS = $"udp://{Constants.DefaultPrimaryDNS}:53";

        settings.AioDNS.ChinaDNS = DnsUtils.AppendPort(settings.AioDNS.ChinaDNS);
        settings.AioDNS.OtherDNS = DnsUtils.AppendPort(settings.AioDNS.OtherDNS);
    }

    /// <summary>
    ///     保存配置
    /// </summary>
    public static async Task SaveAsync()
    {
        if (_lock.IsWriteLockHeld)
            return;

        try
        {
            await using var _ = await _lock.WriteLockAsync();
            await SaveCoreAsync(Global.Settings);
        }
        catch (Exception e)
        {
            Log.Error(e, "Save Configuration error");
        }
    }

    public static async Task<bool> SavePreferencesAsync(Setting preferences)
    {
        if (_lock.IsWriteLockHeld)
            return false;
        try
        {
            await using var _ = await _lock.WriteLockAsync();
            var settings = Global.Settings.WithPreferencesFrom(preferences);
            await SaveCoreAsync(settings);
            Global.Settings = settings;
            return true;
        }
        catch (Exception e)
        {
            Log.Error("Save preferences failed ({ExceptionType})", e.GetType().Name);
            return false;
        }
    }

    private static async Task SaveCoreAsync(Setting settings)
    {
        Log.Verbose("Save Configuration");
        Directory.CreateDirectory(DataDirectoryFullName);
        var tempFile = FileFullName + ".tmp";
        var backupTempFile = BackupFileFullName + ".tmp";
        var rollbackTempFile = FileFullName + ".rollback.tmp";
        try
        {
            await using (var fileStream = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None, 4096, true))
                await JsonSerializer.SerializeAsync(fileStream, settings, JsonSerializerOptions);
            if (!File.Exists(FileFullName))
            {
                File.Move(tempFile, FileFullName);
                return;
            }

            File.Copy(FileFullName, backupTempFile, true);
            File.Copy(FileFullName, rollbackTempFile, true);
            MoveFileReplacingWithRetry(tempFile, FileFullName);
            try
            {
                MoveFileReplacingWithRetry(backupTempFile, BackupFileFullName);
            }
            catch
            {
                MoveFileReplacingWithRetry(rollbackTempFile, FileFullName);
                throw;
            }
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
            if (File.Exists(backupTempFile))
                File.Delete(backupTempFile);
            if (File.Exists(rollbackTempFile))
                File.Delete(rollbackTempFile);
        }
    }
}
