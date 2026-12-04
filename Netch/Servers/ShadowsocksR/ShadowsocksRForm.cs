using Netch.Enums;
using Netch.Forms;
using Netch.Utils;

namespace Netch.Servers;

[Fody.ConfigureAwait(true)]
public sealed class ShadowsocksRForm : ServerForm
{
    public ShadowsocksRForm(ShadowsocksRServer? server = default)
    {
        server = EditServer(server ?? new ShadowsocksRServer());
        CreateTextBox("Password", "Password", value => !string.IsNullOrEmpty(value), value => server.Password = value, server.Password);
        CreateComboBox("EncryptMethod", "Encrypt Method", ShadowsocksRUtil.EncryptMethods.ToList(), value => server.EncryptMethod = value, server.EncryptMethod);
        CreateComboBox("Protocol", "Protocol", ShadowsocksRUtil.Protocols.ToList(), value => server.Protocol = value, server.Protocol);
        CreateTextBox("ProtocolParam", "Protocol Param", _ => true, value => server.ProtocolParam = value, server.ProtocolParam);
        CreateComboBox("OBFS", "OBFS", ShadowsocksRUtil.ObfsTypes.ToList(), value => server.OBFS = value, server.OBFS);
        CreateTextBox("OBFSParam", "OBFS Param", _ => true, value => server.OBFSParam = value, server.OBFSParam);
        CreateCheckBox("UdpEnabled", "Enable UDP", value => server.UdpEnabled = value, server.UdpEnabled);
    }

    protected override EConfigType TypeName => EConfigType.ShadowsocksR;
}
