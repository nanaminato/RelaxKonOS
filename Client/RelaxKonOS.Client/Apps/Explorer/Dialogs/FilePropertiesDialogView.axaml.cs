using Avalonia.Controls;
using RelaxKonOS.Client.Services.Dialogs;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.Client.Apps.Explorer.Dialogs;

public partial class FilePropertiesDialogView : UserControl
{
    public static FilePropertiesDialogView Create(ModalDialog<bool> dialog, FilePropertiesDialogViewModel model)
    {
        DraftDialogGuard.Attach(dialog, () => model.IsBusy, () => model.HasChanges);
        return new FilePropertiesDialogView { DataContext = model };
    }

    public FilePropertiesDialogView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width >= 530;
            Metadata.Columns = Identity.Columns = wide ? 2 : 1;
            Rights.Columns = wide ? 3 : 1;
        };
    }
}
