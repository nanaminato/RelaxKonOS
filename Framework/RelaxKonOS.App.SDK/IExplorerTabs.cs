using System.Collections.ObjectModel;
using System.ComponentModel;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.UI.FileBrowser;
using RelaxKonOS.UI.Imaging;

namespace RelaxKonOS.AppSDK;

public enum ExplorerSortField { Name, Modified, Type, Size }

public sealed record ExplorerViewPreferences(
    ExplorerSortField SortField = ExplorerSortField.Name,
    bool SortDescending = false,
    bool ShowHiddenFiles = false,
    bool IsCompactView = false,
    ExplorerViewMode ViewMode = ExplorerViewMode.Details,
    bool FileListCacheEnabled = false);

public sealed record ExplorerHistoryEntry(
    string? Path, IReadOnlyList<(string Path, FileSystemEntryType Type)> Selection,
    (string Path, FileSystemEntryType Type)? ViewportAnchor);

public sealed record ExplorerTabNavigation(
    IReadOnlyList<ExplorerHistoryEntry> History, int HistoryIndex, string SearchText, ExplorerViewPreferences? Preferences);

public interface IExplorerBrowserTab : INotifyPropertyChanged
{
    string? Path { get; set; }
    string Title { get; }
    TreeNodeIconKind IconKind { get; }
    ExplorerTabNavigation Navigation { get; set; }
}

/// <summary>The window's tabs and their last committed directory state.</summary>
public interface IExplorerTabs
{
    ObservableCollection<IExplorerBrowserTab> Items { get; }
    IExplorerBrowserTab? Active { get; set; }
    IExplorerBrowserTab Open(string? path, ExplorerViewPreferences? preferences);
}
