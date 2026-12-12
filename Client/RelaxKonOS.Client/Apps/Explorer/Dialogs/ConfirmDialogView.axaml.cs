using Avalonia.Controls;

namespace RelaxKonOS.Client.Apps.Explorer.Dialogs;

public partial class ConfirmDialogView : UserControl
{
    public ConfirmDialogView()
    {
        InitializeComponent();
        Loaded += (_, _) => (Cancel.IsVisible ? Cancel : Confirm).Focus();
        SizeChanged += (_, e) => Confirm.MaxWidth = Cancel.MaxWidth = Math.Max(0, e.NewSize.Width - 32);
    }
}
