using Netch.Enums;
using Netch.Forms;

namespace Netch.Servers;

[Fody.ConfigureAwait(true)]
internal class VLESSForm : ServerForm
{
    public VLESSForm(VLESSServer? server = default)
    {
        server ??= new VLESSServer();
        server = EditServer(server);

        CreateTextBox("UUID", "UUID", s => true, s => server.Password = s, server.Password);
        CreateComboBox("Flow", "Flow", Constants.Flow, s => server.ProtoExtra.Flow = s, server.ProtoExtra.Flow);
        CreateTextBox("EncryptMethod", "Encrypt Method", s => true, s => server.ProtoExtra.VlessEncryption = s, server.ProtoExtra.VlessEncryption);
        CreateCheckBox("UseMux", "Use Mux", s => server.MuxEnabled = s, server.MuxEnabled ?? false);

        //�ײ㴫�䷽ʽ
        CreateTransportComboBox(s => server.Network = s, server.Network);
        CreateComboBox("FakeType", "Fake Type", Constants.AllHeaderTypes, s => server.HeaderType = s, server.HeaderType);
        CreateTextBox("Host", "Host", s => true, s => server.RequestHost = s, server.RequestHost);
        CreateTextBox("Path", "Path", s => true, s => server.Path = s, server.Path);        
    }

    protected override EConfigType TypeName { get; } = EConfigType.VLESS;
}