using Netch.Enums;
using Netch.Forms;
using Netch.Models;

namespace Netch.Servers;

[Fody.ConfigureAwait(true)]
internal sealed class SnellForm : ServerForm
{
    public SnellForm(SnellServer? server = null)
    {
        server ??= new SnellServer();
        server = EditServer(server);
        CreateComboBox("Version", "Version", ["4", "6"], value => server.Version = int.Parse(value), server.Version.ToString());
        CreateTextBox("Psk", "PSK", value => value.Length > 0, value => server.Password = value, server.Password);
        CreateTextBox("UserKey", "User key", value => true, value => server.UserKey = value, server.UserKey);
        CreateTextBox("ObfsMode", "Obfs mode", value => true, value => server.ObfsMode = value, server.ObfsMode);
        CreateTextBox("ObfsHost", "Obfs host", value => true, value => server.ObfsHost = value, server.ObfsHost);
        CreateCheckBox("Reuse", "Reuse", value => server.Reuse = value, server.Reuse);
        CreateTextBox("Mode", "V6 mode", value => true, value => server.Mode = value, server.Mode);
    }

    protected override EConfigType TypeName { get; } = EConfigType.Snell;
}
