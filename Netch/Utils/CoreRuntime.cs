using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Netch.Enums;
using Netch.Models;
using Netch.Servers;

namespace Netch.Utils;

public static class CoreRuntime
{
    public static async Task VerifyAsync(ECoreType core, Server? server = null, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(core, core == ECoreType.Mihomo ? new[] { "-v" } : new[] { "version" }, null, cancellationToken);
        var expected = core switch
        {
            ECoreType.Xray => CoreCapabilities.XrayVersion,
            ECoreType.Singbox => CoreCapabilities.SingboxVersion,
            ECoreType.Mihomo => CoreCapabilities.MihomoVersion,
            _ => throw new MessageException("The selected core is not supported.")
        };
        var pattern = core switch
        {
            ECoreType.Xray => @"\bXray\s+(\d+\.\d+\.\d+)",
            ECoreType.Singbox => @"\bsing-box version\s+(\d+\.\d+\.\d+)",
            _ => @"\bMihomo(?:\s+Meta)?\s+v?(\d+\.\d+\.\d+)"
        };
        var match = Regex.Match(result.Output, pattern, RegexOptions.CultureInvariant);
        if (result.ExitCode != 0 || !match.Success || !Version.TryParse(match.Groups[1].Value, out var actual) || actual < Version.Parse(expected))
            throw new MessageException($"{Name(core)}：需要 {expected} 或更新版本，请重新构建或更新 bin 中的核心。");

        if (core != ECoreType.Singbox || server == null)
            return;
        var feature = server.ConfigType switch
        {
            EConfigType.Naive => "with_naive_outbound",
            EConfigType.Hysteria2 or EConfigType.TUIC => "with_quic",
            EConfigType.WireGuard => "with_wireguard",
            EConfigType.OpenVPN => "with_openvpn",
            EConfigType.OpenConnect => "with_openconnect",
            _ => null
        };
        if (feature != null && !result.Output.Contains(feature, StringComparison.Ordinal))
            throw new MessageException($"sing-box：当前构建缺少 {server.ConfigType} 功能，请使用配套核心。");
        if (server.ConfigType == EConfigType.Naive && !File.Exists(Path.Combine(Global.NetchDir, "bin", "libcronet.dll")))
            throw new MessageException("Naive：缺少配套的 bin\\libcronet.dll，请重新构建或补齐核心依赖。");
    }

    public static async Task ValidateConfigurationAsync(ECoreType core, JsonObject root, CancellationToken cancellationToken = default)
    {
        await VerifyAsync(core, cancellationToken: cancellationToken);
        (int ExitCode, string Output) result;
        if (core == ECoreType.Mihomo)
        {
            await using var configuration = await MihomoConfigurationFile.CreateAsync(root, cancellationToken);
            result = await RunAsync(core, new[] { "-t", "-d", configuration.DirectoryPath, "-f", configuration.FilePath }, null, cancellationToken);
        }
        else
        {
            var arguments = core == ECoreType.Xray
                ? new[] { "run", "-test", "-c", "stdin:" }
                : new[] { "check", "-c", "stdin" };
            result = await RunAsync(core, arguments, root.ToJsonString(), cancellationToken);
        }
        if (result.ExitCode == 0)
            return;
        if (core == ECoreType.Mihomo)
            throw new MessageException(i18N.Translate("Mihomo proxy configuration check failed. Check the node type, endpoint and protocol options."));

        // Core diagnostics can echo passwords, private keys, URLs or certificates.
        // Only a restricted field name is safe to include in a user-facing error.
        var match = Regex.Match(result.Output, "(?:unknown field|decode (?:value|field)) [\"']([A-Za-z_][A-Za-z0-9_.\\[\\]-]{0,119})[\"']", RegexOptions.CultureInvariant);
        var field = match.Success ? $"（字段 {match.Groups[1].Value}）" : string.Empty;
        throw new MessageException($"{Name(core)} 配置检查失败{field}。请检查节点的协议、TLS、传输和高级配置；核心原始错误可能含凭据，未写入日志。");
    }

    private static string Name(ECoreType core) => core switch
    {
        ECoreType.Xray => "Xray",
        ECoreType.Singbox => "sing-box",
        ECoreType.Mihomo => "Mihomo",
        _ => throw new MessageException("The selected core is not supported.")
    };

    private static async Task<(int ExitCode, string Output)> RunAsync(ECoreType core, string[] arguments, string? input, CancellationToken cancellationToken)
    {
        var executable = core switch
        {
            ECoreType.Xray => "xray.exe",
            ECoreType.Singbox => "sing-box.exe",
            ECoreType.Mihomo => "mihomo.exe",
            _ => throw new MessageException("The selected core is not supported.")
        };
        var fileName = Path.Combine(Global.NetchDir, "bin", executable);
        if (!File.Exists(fileName))
            throw new MessageException($"{Name(core)}：未找到核心文件，请检查 bin 目录。");
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                WorkingDirectory = Path.Combine(Global.NetchDir, "bin"),
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardInput = input != null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = input != null ? new UTF8Encoding(false) : null,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }
        };
        foreach (var argument in arguments)
            process.StartInfo.ArgumentList.Add(argument);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        Task<string>? output = null;
        Task<string>? error = null;
        try
        {
            process.Start();
            output = process.StandardOutput.ReadToEndAsync();
            error = process.StandardError.ReadToEndAsync();
            if (input != null)
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await output + "\n" + await error);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MessageException($"{Name(core)} 配置或版本检查超时。");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new MessageException($"{Name(core)} 检查无法完成，请检查核心及其依赖文件。");
        }
        finally
        {
            try
            {
                if (process.Id != 0 && !process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
                if (output != null && error != null)
                    await Task.WhenAll(output, error).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception)
            {
                // Never surface raw process errors from a secret-bearing check.
            }
        }
    }
}
