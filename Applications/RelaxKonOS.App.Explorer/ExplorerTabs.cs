using System.Collections.ObjectModel;
using System.ComponentModel;
using RelaxKonOS.AppSDK;
using RelaxKonOS.UI.Imaging;

namespace RelaxKonOS.App.Explorer;

public sealed class ExplorerTabs(Func<string, string> localize, Func<string, bool> isRoot) : IExplorerTabs
{
    public ObservableCollection<IExplorerBrowserTab> Items { get; } = [];
    public IExplorerBrowserTab? Active { get; set; }

    public IExplorerBrowserTab Open(string? path, ExplorerViewPreferences? preferences)
    {
        var tab = new ExplorerTab(path, localize, isRoot, preferences);
        Items.Add(tab);
        return tab;
    }

    private sealed class ExplorerTab(
        string? path, Func<string, string> localize, Func<string, bool> isRoot, ExplorerViewPreferences? preferences)
        : IExplorerBrowserTab
    {
        private string? _path = path;
        public string? Path
        {
            get => _path;
            set
            {
                if (_path == value) return;
                _path = value;
                PropertyChanged?.Invoke(this, new(nameof(Path)));
                PropertyChanged?.Invoke(this, new(nameof(Title)));
                PropertyChanged?.Invoke(this, new(nameof(IconKind)));
                PropertyChanged?.Invoke(this, new(nameof(IsComputer)));
            }
        }

        public string Title => Path is null ? localize("explorer.computer")
            : Path.TrimEnd('/', '\\').Split('/', '\\').LastOrDefault() is { Length: > 0 } name ? name : Path;
        public bool IsComputer => Path is null;
        public TreeNodeIconKind IconKind => Path is null ? TreeNodeIconKind.Computer
            : Path.Length > 0 && isRoot(Path) ? TreeNodeIconKind.Drive : TreeNodeIconKind.Folder;
        public ExplorerTabNavigation Navigation { get; set; } = new([], -1, "", preferences);
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
