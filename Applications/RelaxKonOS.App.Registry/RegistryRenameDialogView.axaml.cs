using Avalonia.Controls;

namespace RelaxKonOS.App.Registry;

public partial class RegistryRenameDialogView : UserControl
{
    public RegistryRenameDialogView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            NameInput.Focus();
            NameInput.SelectAll();
        };
    }
}
