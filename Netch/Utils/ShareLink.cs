using System.Text;
using System.Text.Json;
using Netch.JsonConverter;
using Netch.Models;

namespace Netch.Utils;

public static class ShareLink
{
    public static string GetShareLink(Server server)
    {
        return ServerHelper.GetUtilByTypeName(server.ConfigType.ToString()).GetShareLink(server);
    }

    public static List<Server> ParseText(string text)
    {
        var servers = ParseText(text, out var summary);
        Log.Information("Parsed {ServerCount} server(s) from share links. Input: {InputKind}, Base64: {Base64Decoded}, non-link lines: {NonLinkCount}, rejected links: {RejectedLinkCount}",
            servers.Count, summary.InputKind, summary.Base64Decoded, summary.NonLinkCount, summary.RejectedLinkCount);
        return servers;
    }

    internal readonly record struct ParseSummary(string InputKind, bool Base64Decoded, int NonLinkCount, int RejectedLinkCount);

    internal static List<Server> ParseText(string text, out ParseSummary summary)
    {
        var base64Decoded = false;
        if (text.Length != 0 && !text.Contains("://", StringComparison.Ordinal))
        {
            try
            {
                text = URLSafeBase64Decode(text);
                base64Decoded = text.Length != 0;
            }
            catch (FormatException)
            {
                // Try the original text as a list of links.
            }
        }

        var list = new List<Server>();
        var nonLinkCount = 0;
        var rejectedLinkCount = 0;
        var inputKind = "Empty";

        foreach (var rawLine in text.GetLines())
        {
            var line = rawLine.Trim().TrimStart('\uFEFF').TrimStart();
            if (line.Length == 0)
                continue;

            if (inputKind == "Empty")
                inputKind = line[0] switch
                {
                    '<' => "Markup-like",
                    '{' or '[' => "JSON-like",
                    _ => "Text"
                };

            if (inputKind == "Text" && (line.StartsWith("proxies:", StringComparison.Ordinal) ||
                                        line.StartsWith("proxy-providers:", StringComparison.Ordinal)))
                inputKind = "Clash YAML-like";

            var separator = line.IndexOf("://", StringComparison.Ordinal);
            var scheme = separator > 0 ? line[..separator] : string.Empty;
            if (!Uri.CheckSchemeName(scheme))
            {
                nonLinkCount++;
                continue;
            }

            try
            {
                var parsed = ParseUri(line, scheme);
                if (parsed.Count == 0)
                    rejectedLinkCount++;
                else
                    list.AddRange(parsed);
            }
            catch (Exception)
            {
                // Parser exception messages can contain parts of the link.
                rejectedLinkCount++;
            }
        }

        summary = new ParseSummary(inputKind, base64Decoded, nonLinkCount, rejectedLinkCount);
        return list;
    }

    private static List<Server> ParseUri(string text, string scheme)
    {
        List<Server> list;
        if (text.StartsWith("Netch://"))
        {
            var server = ParseNetchUri(text);
            list = server is null ? [] : [server];
        }
        else
        {
            var util = text.StartsWith("tg://socks?") || text.StartsWith("https://t.me/socks?")
                ? ServerHelper.GetUtilByTypeName("SOCKS")
                : ServerHelper.GetUtilByUriScheme(scheme);
            list = util?.ParseUri(text)?.Where(node => node is not null).ToList() ?? [];
        }

        foreach (var node in list.Where(node => !node.Remarks.IsNullOrWhiteSpace()))
            node.Remarks = RemoveEmoji(node.Remarks);

        return list;
    }

    public static string GetUriScheme(string text)
    {
        var endIndex = text.IndexOf("://", StringComparison.Ordinal);
        if (endIndex == -1)
            throw new UriFormatException("Text is not a URI");

        return text.Substring(0, endIndex);
    }

    private static Server ParseNetchUri(string text)
    {
        text = URLSafeBase64Decode(text.Substring(8));

        var NetchLink = JsonSerializer.Deserialize<JsonElement>(text);

        if (string.IsNullOrEmpty(NetchLink.GetProperty("Hostname").GetString()))
            throw new FormatException();

        if (!ushort.TryParse(NetchLink.GetProperty("Port").GetString(), out _))
            throw new FormatException();

        return JsonSerializer.Deserialize<Server>(text,
            new JsonSerializerOptions
            {
                Converters = { new ServerConverterWithTypeDiscriminator() }
            })!;
    }

    public static string GetNetchLink(Server s)
    {
        var jsonSerializerOptions = Global.NewCustomJsonSerializerOptions();
        jsonSerializerOptions.WriteIndented = false;
        return "Netch://" + URLSafeBase64Encode(JsonSerializer.Serialize(s, jsonSerializerOptions));
    }

    #region Utils

    /// <summary>
    ///     URL 传输安全的 Base64 解码
    /// </summary>
    /// <param name="text">需要解码的字符串</param>
    /// <returns>解码后的字符串</returns>
    public static string URLSafeBase64Decode(string text)
    {
        text = string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c != '\uFEFF'))
            .Replace("-", "+").Replace("_", "/");
        text = text.PadRight(text.Length + (4 - text.Length % 4) % 4, '=');
        return Encoding.UTF8.GetString(Convert.FromBase64String(text));
    }

    /// <summary>
    ///     URL 传输安全的 Base64 加密
    /// </summary>
    /// <param name="text">需要加密的字符串</param>
    /// <returns>加密后的字符串</returns>
    public static string URLSafeBase64Encode(string text)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).Replace("+", "-").Replace("/", "_").Replace("=", "");
    }

    private static string RemoveEmoji(string text)
    {
        byte[] emojiBytes = { 240, 159 };
        var remark = Encoding.UTF8.GetBytes(text);
        var startIndex = 0;
        while (remark.Length > startIndex + 1 && remark[startIndex] == emojiBytes[0] && remark[startIndex + 1] == emojiBytes[1])
            startIndex += 4;

        return Encoding.UTF8.GetString(remark.Skip(startIndex).ToArray()).Trim();
    }

    public static string UnBase64String(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        var bytes = Convert.FromBase64String(value);
        return Encoding.UTF8.GetString(bytes);
    }

    public static string ToBase64String(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        var bytes = Encoding.UTF8.GetBytes(value);
        return Convert.ToBase64String(bytes);
    }

    public static Dictionary<string, string> ParseParam(string paramStr)
    {
        var paramsDict = new Dictionary<string, string>();
        var obfsParams = paramStr.Split('&');
        foreach (var p in obfsParams)
            if (p.IndexOf('=') > 0)
            {
                var index = p.IndexOf('=');
                var key = p.Substring(0, index);
                var val = p.Substring(index + 1);
                paramsDict[key] = val;
            }

        return paramsDict;
    }

    public static IEnumerable<string> GetLines(this string str, bool removeEmptyLines = true)
    {
        using var sr = new StringReader(str);
        string? line;
        while ((line = sr.ReadLine()) != null)
        {
            if (removeEmptyLines && string.IsNullOrWhiteSpace(line))
                continue;

            yield return line;
        }
    }

    #endregion
}
