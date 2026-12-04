using Netch.Enums;
using Netch.Forms;
using Netch.Models;

namespace Netch.Servers;

[Fody.ConfigureAwait(true)]
public sealed class SingboxServerForm : ServerForm
{
    private readonly EConfigType _typeName;

    public SingboxServerForm(Server? server, EConfigType typeName)
    {
        server ??= typeName switch
        {
            EConfigType.Naive => new NaiveServer(),
            EConfigType.MASQUE => new MASQUEServer(),
            _ => throw new ArgumentOutOfRangeException(nameof(typeName), typeName, null)
        };
        server = EditServer(server);
        _typeName = typeName;

        CreateTextBox("Username", "Username", s => typeName == EConfigType.MASQUE || s.Length > 0,
            s => server.Username = s, server.Username);
        CreateTextBox("Password", "Password", s => s.Length > 0, s => server.Password = s, server.Password);

        if (typeName == EConfigType.Naive)
        {
            CreateCheckBox("NaiveQuic", "QUIC", s => server.ProtoExtra.NaiveQuic = s, server.ProtoExtra.NaiveQuic == true);
            CreateTextBox("InsecureConcurrency", "Concurrency", s => string.IsNullOrEmpty(s) || int.TryParse(s, out var n) && n > 0,
                s => server.ProtoExtra.InsecureConcurrency = int.TryParse(s, out var n) ? n : null,
                server.ProtoExtra.InsecureConcurrency?.ToString() ?? string.Empty);
            CreateTextBox("CongestionControl", "Congestion", s => true,
                s => server.ProtoExtra.CongestionControl = s, server.ProtoExtra.CongestionControl);
            CreateCheckBox("Uot", "UDP over TCP", s => server.ProtoExtra.Uot = s, server.ProtoExtra.Uot == true);
        }
        else
        {
            CreateTextBox("MasquePath", "Path", s => true, s => server.ProtoExtra.MasquePath = s, server.ProtoExtra.MasquePath ?? "/");
            CreateTextBox("MasqueHeaders", "Headers", s => true, s => server.ProtoExtra.MasqueHeaders = s, server.ProtoExtra.MasqueHeaders);
        }
    }

    protected override EConfigType TypeName => _typeName;
}
