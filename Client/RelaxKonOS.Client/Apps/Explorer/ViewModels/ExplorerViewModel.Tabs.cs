// 数据流移植自 Jaya ExplorerViewModel / NavigationViewModel / AddressbarViewModel / ToolbarViewModel /
// StatusbarViewModel（BSD-3），合并为单一 VM 适配 RelaxKonOS DI 约定（去 ServiceLocator/EventAggregator）。
// Copyright (c) 2020, Rubal Walia. 原始许可见 LICENSE-jaya.txt 与 THIRD_PARTY_NOTICES.md。
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer.ViewModels;

public sealed partial class ExplorerViewModel
{
    private readonly IExplorerTabs? _windowTabs;
    public ObservableCollection<IExplorerBrowserTab> Tabs { get; }
    public IExplorerBrowserTab? ActiveTab
    {
        get => _windowTabs?.Active;
        private set
        {
            if (_windowTabs is null || ReferenceEquals(_windowTabs.Active, value)) return;
            _windowTabs.Active = value;
            OnPropertyChanged();
        }
    }
    private bool _isSwitchingTabs;
    public bool CanChangeTabs => _windowTabs is not null && !IsBusy && !_isSwitchingTabs && !IsRenaming;

    private void SaveTab(IExplorerBrowserTab tab)
    {
        tab.Path = AddressbarPath;
        tab.Navigation = new ExplorerTabNavigation(_history.ToArray(), _historyIndex, SearchText, ViewPreferences);
    }

    /// <summary>Commit selection only after the requested directory was successfully read.
    /// Overlapping requests and file operations cannot replace the tab beneath one another.</summary>
    public async Task<bool> SwitchTabAsync(IExplorerBrowserTab tab)
    {
        if (!CanChangeTabs || !Tabs.Contains(tab)) return false;
        if (ReferenceEquals(tab, ActiveTab)) return true;
        if (ActiveTab is { } previous) SaveTab(previous);
        _isSwitchingTabs = true;
        IsBusy = true;
        try
        {
            bool navigated;
            try { navigated = await NavigateToAsyncCore(tab.Path, tabSwitch: true); }
            catch (RelaxKonOsAuthException ex) when (tab.Path is not null && ex.Type.EndsWith("/elevation-required", StringComparison.Ordinal))
            {
                if (RequestFileElevationAsync is null || !await RequestFileElevationAsync(tab.Path, FileElevationCapability.Read)) return false;
                navigated = await NavigateToAsyncCore(tab.Path, tabSwitch: true);
            }
            if (!navigated) return false;
            ActiveTab = tab;
            tab.Path = AddressbarPath;
            _history.Clear();
            _history.AddRange(tab.Navigation.History);
            if (_history.Count == 0) _history.Add(AddressbarPath);
            _historyIndex = Math.Clamp(tab.Navigation.HistoryIndex, 0, _history.Count - 1);
            if (tab.Navigation.Preferences is { } preferences) ApplyViewPreferences(preferences, applyCachePolicy: false);
            SearchText = tab.Navigation.SearchText;
            RefreshHistoryCommands();
            return true;
        }
        finally
        {
            _isSwitchingTabs = false;
            IsBusy = false;
            OnPropertyChanged(nameof(CanChangeTabs));
            NewTabCommand.NotifyCanExecuteChanged();
            CloseTabCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanChangeTabs))]
    private async Task NewTabAsync()
        => await OpenTabAsync(AddressbarPath);

    public async Task OpenTabAsync(string? path)
    {
        if (!CanChangeTabs || _windowTabs is null) return;
        var tab = _windowTabs.Open(path, ViewPreferences);
        if (!await SwitchTabAsync(tab)) Tabs.Remove(tab);
    }

    public bool CanOpenFolderInTab => CanChangeTabs
        && SelectedEntry is { Type: FileSystemEntryType.Directory or FileSystemEntryType.Drive };

    [RelayCommand(CanExecute = nameof(CanOpenFolderInTab))]
    private async Task OpenFolderInTabAsync()
    {
        if (SelectedEntry is { } entry) await OpenTabAsync(entry.Path);
    }

    [RelayCommand(CanExecute = nameof(CanChangeTabs))]
    private async Task CloseTabAsync(IExplorerBrowserTab? tab)
    {
        tab ??= ActiveTab;
        if (tab is null || !Tabs.Contains(tab)) return;
        if (Tabs.Count == 1) { CloseAction?.Invoke(); return; }
        if (ReferenceEquals(tab, ActiveTab))
        {
            var index = Tabs.IndexOf(tab);
            if (!await SwitchTabAsync(Tabs[index == Tabs.Count - 1 ? index - 1 : index + 1])) return;
        }
        Tabs.Remove(tab);
    }

    public Task<bool> CycleTabAsync(int direction)
    {
        if (ActiveTab is null || Tabs.Count == 0) return Task.FromResult(false);
        return SwitchTabAsync(Tabs[(Tabs.IndexOf(ActiveTab) + direction + Tabs.Count) % Tabs.Count]);
    }
}
