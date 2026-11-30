using Microsoft.VisualStudio.Extensibility.UI;

namespace WebCondenser.Vsix.Settings;

// The settings window; its layout is SettingsDialog.xaml.
internal sealed class SettingsDialog : RemoteUserControl
{
    public SettingsDialog(SettingsData data)
        : base(data)
    {
    }
}
