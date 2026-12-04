using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Netch.Services;

// Wire contract: SagerNet/sing-box v1.14.7 daemon/started_service.proto,
// service/api/web_bridge.go. Only the endpoint-auth messages are implemented.
// These classes intentionally do not generate ToString() methods containing secrets.
internal sealed class EndpointAuthenticationChallenge
{
    public string Id { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Username { get; init; } = "";
    public string Banner { get; init; } = "";
    public string Message { get; init; } = "";
    public string Error { get; init; } = "";
    public string Url { get; init; } = "";
    public string SecretMessage { get; init; } = "";
    public bool Echo { get; init; }
    public long Deadline { get; init; }
    public List<EndpointAuthenticationField> Fields { get; init; } = new();
    public EndpointAuthenticationBrowser? Browser { get; init; }
}

internal sealed class EndpointAuthenticationField
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Label { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Value { get; init; } = "";
    public List<KeyValuePair<string, string>> Options { get; init; } = new();
}

internal sealed class EndpointAuthenticationBrowser
{
    public string Url { get; init; } = "";
    public string FinalUrl { get; init; } = "";
    public List<string> CookieNames { get; init; } = new();
    public List<string> EarlyCookieNames { get; init; } = new();
    public List<string> HeaderNames { get; init; } = new();
    public List<string> CallbackUrlPrefixes { get; init; } = new();
}

internal sealed class EndpointAuthenticationResponse : IDisposable
{
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string Secret { get; set; } = "";
    public string FinalUrl { get; set; } = "";
    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Cookies { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void Dispose()
    {
        Username = Password = Secret = FinalUrl = "";
        Values.Clear();
        Cookies.Clear();
        Headers.Clear();
    }
}

internal sealed class EndpointAuthenticationStatus
{
    public string Tag { get; init; } = "";
    public string State { get; init; } = "";
    public string Error { get; init; } = "";
    public EndpointAuthenticationChallenge? Challenge { get; init; }
}

internal static class EndpointAuthenticationProtocol
{
    internal const int MaximumMessageSize = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static List<EndpointAuthenticationStatus> DecodeStatus(byte[] payload, bool openVpn)
    {
        return new Message(payload).Messages(1).Select(endpoint => new EndpointAuthenticationStatus
        {
            Tag = endpoint.Text(1),
            State = endpoint.Text(2),
            Error = endpoint.Text(5),
            Challenge = endpoint.FirstMessage(4) is { } challenge
                ? openVpn ? DecodeOpenVpn(challenge) : DecodeOpenConnect(challenge)
                : null
        }).ToList();
    }

    private static EndpointAuthenticationChallenge DecodeOpenVpn(Message message)
    {
        return new EndpointAuthenticationChallenge
        {
            Id = message.Text(1), Kind = message.Text(2), Username = message.Text(3),
            Message = message.Text(4), Url = message.Text(5), SecretMessage = message.Text(6),
            Echo = message.Number(7) != 0, Error = message.Text(8), Deadline = checked((long)message.Number(9))
        };
    }

    private static EndpointAuthenticationChallenge DecodeOpenConnect(Message message)
    {
        var form = message.FirstMessage(5);
        var browser = message.FirstMessage(6);
        if (form != null && browser != null)
            throw new InvalidDataException("Invalid endpoint authentication challenge.");
        return new EndpointAuthenticationChallenge
        {
            Id = message.Text(1), Banner = message.Text(2), Message = message.Text(3), Error = message.Text(4),
            Kind = form != null ? "form" : browser != null ? "browser" : "unsupported",
            Fields = form?.Messages(1).Select(field => new EndpointAuthenticationField
            {
                Key = field.Text(1), Name = field.Text(2), Label = field.Text(3),
                Kind = field.Text(4), Value = field.Text(5),
                Options = field.Messages(6).Select(choice => new KeyValuePair<string, string>(choice.Text(1), choice.Text(2))).ToList()
            }).ToList() ?? new(),
            Browser = browser == null ? null : new EndpointAuthenticationBrowser
            {
                Url = browser.Text(1), FinalUrl = browser.Text(2), CookieNames = browser.Texts(3),
                HeaderNames = browser.Texts(4), CallbackUrlPrefixes = browser.Texts(5), EarlyCookieNames = browser.Texts(6)
            }
        };
    }

    public static byte[] EncodeSubmission(string tag, EndpointAuthenticationChallenge challenge, EndpointAuthenticationResponse response, bool openVpn)
    {
        using var message = new Writer();
        message.Text(1, tag);
        message.Text(2, challenge.Id);
        if (openVpn)
        {
            message.Text(3, response.Username);
            message.Text(4, response.Password);
            message.Text(5, response.Secret);
        }
        else if (challenge.Kind == "form")
        {
            using var form = new Writer();
            foreach (var (key, value) in response.Values)
            {
                using var entry = new Writer();
                entry.Text(1, key);
                entry.Text(2, value);
                form.Message(1, entry);
            }
            message.Message(3, form);
        }
        else if (challenge.Kind == "browser")
        {
            using var browser = new Writer();
            browser.Text(1, response.FinalUrl);
            foreach (var (name, value) in response.Cookies)
            {
                using var cookie = new Writer();
                cookie.Text(1, name);
                cookie.Text(2, value);
                browser.Message(2, cookie);
            }
            foreach (var (name, value) in response.Headers)
            {
                using var header = new Writer();
                header.Text(1, name);
                header.Text(2, value);
                browser.Message(3, header);
            }
            message.Message(4, browser);
        }
        else
            throw new InvalidDataException("Unsupported endpoint authentication response.");
        return message.ToArray();
    }

    public static byte[] EncodeCancel(string tag, string challengeId)
    {
        using var message = new Writer();
        message.Text(1, tag);
        message.Text(2, challengeId);
        return message.ToArray();
    }

    public static byte[] Frame(byte[] payload)
    {
        if (payload.Length > MaximumMessageSize)
            throw new InvalidDataException("Endpoint authentication message is too large.");
        var frame = new byte[payload.Length + 5];
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1, 4), (uint)payload.Length);
        payload.CopyTo(frame, 5);
        return frame;
    }

    public static async Task<(bool Trailer, byte[] Payload)?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[5];
        if (await stream.ReadAsync(header.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) == 0)
            return null;
        await stream.ReadExactlyAsync(header.AsMemory(1, 4), cancellationToken).ConfigureAwait(false);
        if (header[0] is not 0 and not 0x80)
            throw new InvalidDataException("Unsupported endpoint authentication frame.");
        var length = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(1));
        if (length > MaximumMessageSize)
            throw new InvalidDataException("Endpoint authentication message is too large.");
        var payload = new byte[(int)length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return (header[0] == 0x80, payload);
    }

    private sealed class Message
    {
        private readonly List<(int Number, int Wire, ReadOnlyMemory<byte> Bytes, ulong Value)> _fields = new();

        public Message(ReadOnlyMemory<byte> bytes)
        {
            var offset = 0;
            while (offset < bytes.Length)
            {
                if (_fields.Count >= 16384)
                    throw new InvalidDataException("Too many endpoint authentication fields.");
                var key = Varint(bytes.Span, ref offset);
                var number = checked((int)(key >> 3));
                var wire = (int)(key & 7);
                if (number == 0)
                    throw new InvalidDataException("Invalid endpoint authentication field.");
                if (wire == 0)
                    _fields.Add((number, wire, default, Varint(bytes.Span, ref offset)));
                else
                {
                    var length = wire switch
                    {
                        1 => 8,
                        2 => checked((int)Varint(bytes.Span, ref offset)),
                        5 => 4,
                        _ => throw new InvalidDataException("Invalid endpoint authentication wire type.")
                    };
                    if (length < 0 || length > bytes.Length - offset)
                        throw new InvalidDataException("Truncated endpoint authentication message.");
                    _fields.Add((number, wire, bytes.Slice(offset, length), 0));
                    offset += length;
                }
            }
        }

        public string Text(int number) => Texts(number).LastOrDefault() ?? "";
        public ulong Number(int number) => _fields.LastOrDefault(field => field.Number == number && field.Wire == 0).Value;
        public List<string> Texts(int number) => _fields.Where(field => field.Number == number && field.Wire == 2)
            .Select(field => Utf8.GetString(field.Bytes.Span)).ToList();
        public IEnumerable<Message> Messages(int number) => _fields.Where(field => field.Number == number && field.Wire == 2)
            .Select(field => new Message(field.Bytes));
        public Message? FirstMessage(int number) => Messages(number).LastOrDefault();

        private static ulong Varint(ReadOnlySpan<byte> bytes, ref int offset)
        {
            ulong result = 0;
            for (var shift = 0; shift < 64; shift += 7)
            {
                if (offset >= bytes.Length)
                    break;
                var value = bytes[offset++];
                if (shift == 63 && value > 1)
                    break;
                result |= (ulong)(value & 0x7f) << shift;
                if ((value & 0x80) == 0)
                    return result;
            }
            throw new InvalidDataException("Invalid endpoint authentication integer.");
        }
    }

    private sealed class Writer : IDisposable
    {
        private readonly MemoryStream _stream = new();

        public void Text(int field, string value)
        {
            if (value.Length == 0)
                return;
            var bytes = Utf8.GetBytes(value);
            try { Bytes(field, bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }

        public void Message(int field, Writer message) => Bytes(field, message._stream.GetBuffer().AsSpan(0, (int)message._stream.Length));

        private void Bytes(int field, ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length > MaximumMessageSize || _stream.Length + bytes.Length + 10 > MaximumMessageSize)
                throw new InvalidDataException("Endpoint authentication message is too large.");
            Varint((ulong)((field << 3) | 2));
            Varint((ulong)bytes.Length);
            _stream.Write(bytes);
        }

        private void Varint(ulong value)
        {
            while (value >= 0x80)
            {
                _stream.WriteByte((byte)(value | 0x80));
                value >>= 7;
            }
            _stream.WriteByte((byte)value);
        }

        public byte[] ToArray() => _stream.ToArray();

        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(_stream.GetBuffer());
            _stream.Dispose();
        }
    }
}
