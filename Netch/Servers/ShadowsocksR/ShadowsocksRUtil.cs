using System.Globalization;
using Netch.Enums;
using Netch.Interfaces;
using Netch.Models;
using Netch.Services;
using Netch.Utils;

namespace Netch.Servers;

public sealed class ShadowsocksRUtil : ServerUtilBase, IServerUtil
{
    public static IReadOnlyList<string> EncryptMethods => Constants.SsrSecuritiesInMihomo;
    public static IReadOnlyList<string> Protocols => Constants.SsrProtocols;
    public static IReadOnlyList<string> ObfsTypes => Constants.SsrObfs;

    public ushort Priority => 6;
    public string TypeName => nameof(EConfigType.ShadowsocksR);
    public string FullName => "ShadowsocksR";
    public string ShortName => "SSR";
    public string[] UriScheme { get; } = ["ssr"];
    public Type ServerType => typeof(ShadowsocksRServer);

    public void Edit(Server server)
    {
        using var form = new ShadowsocksRForm((ShadowsocksRServer)server);
        form.ShowDialog();
    }

    public void Create()
    {
        using var form = new ShadowsocksRForm();
        form.ShowDialog();
    }
    public IServerController GetController() => CoreCapabilities.CreateController(new ShadowsocksRServer());

    public string GetShareLink(Server server)
    {
        var item = (ShadowsocksRServer)server;
        // The SSR URI format has no switch to disable UDP. Preserve it in the native envelope.
        if (!item.UdpEnabled)
            return ShareLink.GetNetchLink(item);

        var query = $"obfsparam={Encode(item.OBFSParam)}&protoparam={Encode(item.ProtocolParam)}" +
                    $"&remarks={Encode(item.Remarks)}&group={Encode(item.Group)}";
        var payload = $"{GetIpv6(item.Address)}:{item.Port.ToString(CultureInfo.InvariantCulture)}:{item.Protocol}:" +
                      $"{item.EncryptMethod}:{item.OBFS}:{Encode(item.Password)}/?{query}";
        return Constants.ProtocolShares[EConfigType.ShadowsocksR] + Encode(payload);
    }

    public IEnumerable<Server> ParseUri(string text)
    {
        const string scheme = "ssr://";
        text = text.Trim();
        if (!text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Invalid ShadowsocksR link.");

        var payload = ShareLink.URLSafeBase64Decode(text[scheme.Length..]);
        var queryStart = payload.IndexOf('?');
        var query = queryStart >= 0 ? ShareLink.ParseParam(payload[(queryStart + 1)..]) : new Dictionary<string, string>();
        var endpoint = queryStart >= 0 ? payload[..queryStart] : payload;
        if (endpoint.EndsWith('/'))
            endpoint = endpoint[..^1];

        // Split the fixed fields from the right, leaving both IPv6 spellings intact.
        var fields = new string[6];
        for (var index = fields.Length - 1; index > 0; index--)
        {
            var separator = endpoint.LastIndexOf(':');
            if (separator < 0)
                throw new FormatException("Invalid ShadowsocksR fields.");
            fields[index] = endpoint[(separator + 1)..];
            endpoint = endpoint[..separator];
        }
        fields[0] = endpoint;
        var address = fields[0];
        if (address.StartsWith('[') && address.EndsWith(']'))
            address = address[1..^1];
        if (string.IsNullOrWhiteSpace(address) || address.Contains('[') || address.Contains(']') ||
            !ushort.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port == 0 ||
            string.IsNullOrEmpty(fields[3]))
            throw new FormatException("Invalid ShadowsocksR address, port or cipher.");

        return [new ShadowsocksRServer
        {
            Address = address,
            Port = port,
            Protocol = NormalizeComponent(fields[2], "origin"),
            EncryptMethod = fields[3],
            OBFS = NormalizeComponent(fields[4], "plain"),
            Password = ShareLink.URLSafeBase64Decode(fields[5]),
            ProtocolParam = DecodeParameter(query, "protoparam"),
            OBFSParam = DecodeParameter(query, "obfsparam"),
            Remarks = DecodeParameter(query, "remarks"),
            Group = query.ContainsKey("group") ? DecodeParameter(query, "group") : Constants.DefaultGroup
        }];
    }

    public bool CheckServer(Server server)
    {
        if (server is not ShadowsocksRServer item)
            return false;
        try
        {
            Validate(item);
            return true;
        }
        catch (MessageException)
        {
            return false;
        }
    }

    public static void Validate(ShadowsocksRServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (string.IsNullOrWhiteSpace(server.Address) || Uri.CheckHostName(server.Address) == UriHostNameType.Unknown ||
            server.Port is < 1 or > 65535)
            throw new MessageException("ShadowsocksR: a valid address and port are required.");
        if (string.IsNullOrEmpty(server.Password))
            throw new MessageException("ShadowsocksR.Password: a password is required.");
        if (!EncryptMethods.Contains(server.EncryptMethod, StringComparer.Ordinal))
            throw new MessageException($"ShadowsocksR.EncryptMethod: select a cipher supported by Mihomo {CoreCapabilities.MihomoVersion}.");
        if (!Protocols.Contains(server.Protocol, StringComparer.Ordinal))
            throw new MessageException($"ShadowsocksR.Protocol: select a protocol supported by Mihomo {CoreCapabilities.MihomoVersion}.");
        if (!ObfsTypes.Contains(server.OBFS, StringComparer.Ordinal))
            throw new MessageException($"ShadowsocksR.OBFS: select an obfuscation supported by Mihomo {CoreCapabilities.MihomoVersion}.");
    }

    private static string Encode(string? value) => ShareLink.URLSafeBase64Encode(value ?? string.Empty);

    private static string DecodeParameter(Dictionary<string, string> query, string key) =>
        query.TryGetValue(key, out var value) ? ShareLink.URLSafeBase64Decode(value) : string.Empty;

    private static string NormalizeComponent(string value, string fallback)
    {
        if (string.IsNullOrEmpty(value))
            return fallback;
        const string compatible = "_compatible";
        return value.EndsWith(compatible, StringComparison.Ordinal) ? value[..^compatible.Length] : value;
    }
}
