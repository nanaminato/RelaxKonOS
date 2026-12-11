using System.Windows.Input;
using Avalonia.Controls;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.AppSDK;

/// <summary>Desktop workspace supplied to the official Explorer package.</summary>
public interface IExplorerPackageWorkspace
{
    ManagedWindow? Open(string? initialPath, ExplorerPackageViews views,
        Func<string, IExplorerWindowPresentation, ManagedWindow> showWindow);
    bool TryNavigate(ManagedWindow window, string path);
    string Localize(string key);
}

public sealed record ExplorerPackageViews(
    Func<IExplorerBrowserModel, IExplorerBrowserView> CreateBrowser,
    Func<IExplorerArchiveSource, string, IExplorerArchiveView> CreateArchiveBrowser,
    Func<Func<string, bool>, IExplorerTabs> CreateTabs,
    Func<Func<string?, string>, Func<double, string>, IExplorerCloudBrowser> CreateCloudBrowser);

public interface IExplorerPackageContext
{
    IExplorerPackageWorkspace? ExplorerWorkspace { get; }
}

/// <summary>Shared browser surface and actions supplied by the authenticated desktop workspace.</summary>
public interface IExplorerWindowPresentation
{
    Control Browser { get; }
    void AttachHeader(ManagedWindow window);
    bool IsCloudStorageOpen { get; }
    bool IsTextEditing { get; }
    bool IsBusy { get; }
    void FocusAddress();
    void FocusSearch();
    Task CycleTabAsync(int direction);
    ICommand NewTab { get; }
    ICommand CloseTab { get; }
    ICommand GoBack { get; }
    ICommand GoForward { get; }
    ICommand GoUp { get; }
    ICommand Refresh { get; }
    ICommand NewFolder { get; }
    ICommand Rename { get; }
    ICommand Delete { get; }
    ICommand Copy { get; }
    ICommand Cut { get; }
    ICommand Paste { get; }
}
