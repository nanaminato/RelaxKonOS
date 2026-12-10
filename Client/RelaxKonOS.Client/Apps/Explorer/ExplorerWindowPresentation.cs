using System.Windows.Input;
using Avalonia.Controls;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.Client.Apps.Explorer;

internal sealed class ExplorerWindowPresentation(IExplorerBrowserView browser, ExplorerViewModel model)
    : IExplorerWindowPresentation
{
    public Control Browser => browser.ContentControl;
    public void AttachHeader(ManagedWindow window) => browser.AttachWindowHeader(window);
    public bool IsCloudStorageOpen => browser.IsCloudStorageOpen;
    public bool IsTextEditing => browser.IsTextEditing;
    public bool IsBusy => model.IsBusy;
    public void FocusAddress() => browser.FocusAddressBox();
    public void FocusSearch() => browser.FocusSearchBox();
    public Task CycleTabAsync(int direction) => model.CycleTabAsync(direction);
    public ICommand NewTab => model.NewTabCommand;
    public ICommand CloseTab => model.CloseTabCommand;
    public ICommand GoBack => model.GoBackCommand;
    public ICommand GoForward => model.GoForwardCommand;
    public ICommand GoUp => model.GoUpCommand;
    public ICommand Refresh => model.RefreshCommand;
    public ICommand NewFolder => model.NewFolderCommand;
    public ICommand Rename => model.RenameCommand;
    public ICommand Delete => model.DeleteCommand;
    public ICommand Copy => model.CopyCommand;
    public ICommand Cut => model.CutCommand;
    public ICommand Paste => model.PasteCommand;
}
