using Avalonia.Controls;

namespace RelaxKonOS.App.Registry;

public partial class RegistryKeyDialogView : UserControl
{
    public RegistryKeyDialogView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            NameInput.Focus();
            NameInput.SelectAll();
        };
    }
}
