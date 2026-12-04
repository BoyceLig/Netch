using Netch.Enums;
using Netch.Forms;
using Netch.Models;

namespace Netch.Servers;

[Fody.ConfigureAwait(true)]
internal sealed class EndpointServerForm : ServerForm
{
    private readonly EConfigType _type;

    public EndpointServerForm(Server? server, EConfigType type)
    {
        _type = type;
        server ??= type switch
        {
            EConfigType.OpenVPN => new OpenVPNServer { Address = "endpoint.invalid", Port = 1194 },
            EConfigType.OpenConnect => new OpenConnectServer { Address = "endpoint.invalid", Port = 443 },
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
        };
        server = EditServer(server);
        CreateTextBox("Username", "Username", value => true, value => server.Username = value, server.Username);
        CreateTextBox("Password", "Password", value => true, value => server.Password = value, server.Password);
        CreateTextBox("EndpointJson", "Endpoint JSON", value => IsObject(value), value => server.Extra = value,
            server.Extra, 294);
    }

    protected override EConfigType TypeName => _type;

    private static bool IsObject(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return true;
        try
        {
            CoreProfileOptions.ParseObject(value, "Endpoint JSON");
            return true;
        }
        catch (MessageException)
        {
            return false;
        }
    }
}
