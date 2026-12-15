using RelaxKonOS.UI.FileBrowser;
using RelaxKonOS.UI.Imaging;
// 数据流移植自 Jaya ExplorerViewModel / NavigationViewModel / AddressbarViewModel / ToolbarViewModel /
// StatusbarViewModel（BSD-3），合并为单一 VM 适配 RelaxKonOS DI 约定（去 ServiceLocator/EventAggregator）。
// Copyright (c) 2020, Rubal Walia. 原始许可见 LICENSE-jaya.txt 与 THIRD_PARTY_NOTICES.md。
using RelaxKonOS.Client.Services;
using RelaxKonOS.AppSDK;
using System.Collections.ObjectModel;
using System.IO.Enumeration;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Apps.Explorer.Uploads;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer.ViewModels;

/// <summary>RemoteExplorer 主视图模型。移植自 Jaya <c>ExplorerViewModel</c> + <c>NavigationViewModel</c> +
/// <c>AddressbarViewModel</c> + <c>ToolbarViewModel</c> + <c>StatusbarViewModel</c>（合并以适配 RelaxKonOS DI 约定，
/// 避免引入 Jaya 的 ServiceLocator/EventAggregator 反射基础设施）。
///
/// 数据流：导航树选中目录 → <see cref="NavigateToAsync"/> → <see cref="IExplorerClient.GetDirectoryAsync"/>
/// → 填充 <see cref="Entries"/> 网格 + <see cref="AddressbarPath"/>。双击目录进入；双击文件下载。
/// 历史栈支持前进/后退/向上。文件操作（删除/重命名/复制/移动/新建/上传/下载）通过对话框回调与宿主交互。
///
/// 导航树结构（参考 Windows File Explorer Navigation Pane）：主目录组节点（家目录 + 静态快捷入口：桌面/文档/下载/图片/音乐/视频）
/// + 此电脑节点（盘符懒加载）+ 网络占位节点。路径变化时由 <see cref="SyncTreeSelectionAsync"/> 反向同步树选中（防循环）。</summary>
public sealed partial class ExplorerViewModel : ObservableObject, IDisposable
{
    private readonly IExplorerClient _client;
    private readonly IRemoteFileClipboard _fileClipboard;
    private readonly ExplorerPickerOptions? _pickerOptions;
    private readonly Action<IReadOnlyList<string>>? _selectPaths;
    private bool _isUpdatingPickerText;
    private bool _typedOpenName;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _pickerInitialized;
    private readonly IUsageMemoryScope? _usageMemory;
    private readonly string _memoryPurpose;
    private readonly string? _initialDirectory;
    private readonly List<ExplorerHistoryEntry> _history = new();
    private int _historyIndex = -1;
    private bool _isNavigating;
    private readonly List<FileSystemEntryDto> _directoryEntries = [];

    /// <summary>路径变化时同步树选中的抑制标志：避免 SyncTreeSelectionAsync 设 SelectedNode 触发 OnSelectedNodeChanged
    /// 再调 NavigateToAsync 形成循环（重复 API 调用 + 重复历史入栈）。</summary>
    private bool _isSyncingTreeSelection;

    /// <summary>
    /// Creates the Explorer view model. Supplying picker options enables selection mode:
    /// folders remain navigable while confirmation returns the selected remote paths to the host.
    /// </summary>
    public ExplorerViewModel(
        IExplorerClient client,
        ExplorerPickerOptions? pickerOptions = null,
        Action<IReadOnlyList<string>>? selectPaths = null,
        IRemoteFileClipboard? fileClipboard = null,
        IUsageMemoryScope? usageMemory = null, string memoryPurpose = "", string? initialDirectory = null,
        IExplorerTabs? windowTabs = null)
    {
        _client = client;
        _fileClipboard = fileClipboard ?? new RemoteFileClipboard();
        _fileClipboard.Changed += FileClipboard_Changed;
        _pickerOptions = pickerOptions;
        _windowTabs = pickerOptions is null ? windowTabs : null;
        Tabs = _windowTabs?.Items ?? [];
        _selectPaths = selectPaths is null ? null : paths =>
        {
            if (usageMemory is not null && !usageMemory.IsCurrent) return;
            if (paths.Count > 0 && pickerOptions is not null)
                usageMemory?.RememberDirectory(memoryPurpose + ":" + pickerOptions.Mode, true,
                    pickerOptions.Mode == ExplorerPickerMode.SelectFolder ? paths[0] : ExplorerPath.Parent(paths[0]));
            selectPaths(paths);
        };
        _usageMemory = usageMemory;
        _memoryPurpose = memoryPurpose;
        _initialDirectory = initialDirectory;
        Nodes = new ObservableCollection<TreeNodeModel>();
        Entries = new ObservableCollection<FileSystemEntryDto>();
        SelectedEntries = new ObservableCollection<FileSystemEntryDto>();
        Filters = new ObservableCollection<ExplorerFileFilter>(pickerOptions?.Filters?.Count > 0
            ? pickerOptions.Filters
            : [ExplorerFileFilter.AllFiles]);
        SelectedFilter = Filters[0];
        PickerEntryName = pickerOptions?.DefaultFileName ?? string.Empty;
        UpdateCutEntryPaths();
        _pickerInitialized = true;
        if (_windowTabs is not null)
        {
            ActiveTab = _windowTabs.Open(null, null);
            ObserveBrowserLanguage(true);
        }
    }

    /// <summary>导航树根节点集合（主目录组 / 此电脑 / 网络占位）。</summary>
    public ObservableCollection<TreeNodeModel> Nodes { get; }

    /// <summary>Explorer 网格条目（当前目录的子目录 + 文件）。</summary>
    public ObservableCollection<FileSystemEntryDto> Entries { get; }
    /// <summary>Entries currently selected in the picker; supports multi-file selection.</summary>
    public ObservableCollection<FileSystemEntryDto> SelectedEntries { get; }
    public ObservableCollection<ExplorerFileFilter> Filters { get; }
    public IReadOnlyList<string> CutEntryPaths { get; private set; } = Array.Empty<string>();
    [ObservableProperty] private FileSystemEntryDto? _editingEntry;
    [ObservableProperty] private string _renameDraft = string.Empty;
    public Action<FileSystemEntryDto>? RequestRenameFocus { get; set; }
    public Func<FileSystemEntryDto?>? CaptureViewportAnchor { get; set; }
    public Action<FileSystemEntryDto>? RevealViewportAnchor { get; set; }
    private bool _isRenameBusy;
    public bool IsRenameBusy => _isRenameBusy;
    [ObservableProperty] private string? _addressbarPath;
    [ObservableProperty] private string? _addressInput;
    [ObservableProperty] private bool _isEditingAddress;
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private bool _showHiddenFiles;
    [ObservableProperty] private bool _isCompactView;
    [ObservableProperty] private ExplorerViewMode _viewMode;
    public int ViewModeIndex
    {
        get => (int)ViewMode;
        set { if (Enum.IsDefined(typeof(ExplorerViewMode), value)) ViewMode = (ExplorerViewMode)value; }
    }
    partial void OnViewModeChanged(ExplorerViewMode value) => OnPropertyChanged(nameof(ViewModeIndex));
    [ObservableProperty] private ExplorerSortField _sortField;
    [ObservableProperty] private bool _sortDescending;
    public int SortIndex
    {
        get => (int)SortField;
        set { if (Enum.IsDefined(typeof(ExplorerSortField), value)) SortField = (ExplorerSortField)value; }
    }
    private Func<ExplorerViewPreferences, Task>? _saveViewPreferencesAsync;
    public Func<ExplorerViewPreferences, Task>? SaveViewPreferencesAsync
    {
        get => _saveViewPreferencesAsync;
        set { _saveViewPreferencesAsync = value; SaveDefaultViewCommand.NotifyCanExecuteChanged(); }
    }
    public bool CanSaveDefaultView => SaveViewPreferencesAsync is not null && !IsBusy;
    public ExplorerViewPreferences ViewPreferences => new(SortField, SortDescending, ShowHiddenFiles, IsCompactView, ViewMode, FileListCacheEnabled);
    public void ApplyViewPreferences(ExplorerViewPreferences preferences, bool applyCachePolicy = true)
    {
        if (applyCachePolicy) FileListCacheEnabled = preferences.FileListCacheEnabled;
        SortField = Enum.IsDefined(preferences.SortField) ? preferences.SortField : ExplorerSortField.Name;
        SortDescending = preferences.SortDescending;
        ShowHiddenFiles = preferences.ShowHiddenFiles;
        IsCompactView = preferences.IsCompactView;
        ViewMode = Enum.IsDefined(preferences.ViewMode) ? preferences.ViewMode : ExplorerViewMode.Details;
    }
    public string NameColumnHeader => SortHeader("common.name", ExplorerSortField.Name);
    public string ModifiedColumnHeader => SortHeader("explorer.modified", ExplorerSortField.Modified);
    public string TypeColumnHeader => SortHeader("common.type", ExplorerSortField.Type);
    public string SizeColumnHeader => SortHeader("explorer.size", ExplorerSortField.Size);
    private string SortHeader(string key, ExplorerSortField field)
        => LocalizedText.Get(key) + (SortField == field ? (SortDescending ? " ▼" : " ▲") : "");

    partial void OnSortFieldChanged(ExplorerSortField value)
    {
        OnPropertyChanged(nameof(SortIndex));
        SortEntries();
    }
    partial void OnSortDescendingChanged(bool value) => SortEntries();
    [RelayCommand]
    public void SortBy(ExplorerSortField field)
    {
        if (SortField == field) SortDescending = !SortDescending;
        else { SortDescending = false; SortField = field; }
    }
    private void SortEntries()
    {
        var previouslySelected = GetSelectedEntries().ToHashSet();
        var previouslySelectedEntry = SelectedEntry;
        var sorted = Entries.OrderBy(e => e, new ExplorerEntryComparer(SortField, SortDescending)).ToArray();
        // A Reset-style rebuild is required here. Avalonia's DataGrid can retain its visual
        // row order after a series of collection Move events, especially after resizing a
        // details column. Replacing the visible entries forces it to realize the new order.
        Entries.Clear();
        foreach (var entry in sorted) Entries.Add(entry);

        // Restore selection by entry identity after the grid receives the rebuilt list.
        SelectedEntries.Clear();
        foreach (var entry in sorted.Where(previouslySelected.Contains)) SelectedEntries.Add(entry);
        SelectedEntry = null;
        SelectedEntry = previouslySelectedEntry is not null && Entries.Contains(previouslySelectedEntry)
            ? previouslySelectedEntry
            : SelectedEntries.FirstOrDefault();
        NotifySelectionCommands();
        OnPropertyChanged(nameof(SelectionSummary));
        UpdatePickerEntryName();
        RefreshColumnHeaders();
    }

    private void RefreshColumnHeaders()
    {
        OnPropertyChanged(nameof(NameColumnHeader));
        OnPropertyChanged(nameof(ModifiedColumnHeader));
        OnPropertyChanged(nameof(TypeColumnHeader));
        OnPropertyChanged(nameof(SizeColumnHeader));
    }
    [RelayCommand(CanExecute = nameof(CanSaveDefaultView))]
    private async Task SaveDefaultViewAsync()
    {
        if (SaveViewPreferencesAsync is null) return;
        try
        {
            await SaveViewPreferencesAsync(ViewPreferences);
            StatusText = LocalizedText.Ref("explorer.view_saved");
        }
        catch (Exception ex) { StatusText = LocalizedText.Ref("explorer.view_save_failed", ex.Message); }
    }
    public ObservableCollection<ExplorerBreadcrumb> Breadcrumbs { get; } = [];
    public double EntryRowHeight => IsCompactView ? 28 : 36;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPickerEmptyState))]
    private bool _hasPickerListing;

    public bool ShowPickerEmptyState => HasPickerListing && IsEmpty && !HasPendingPickerAddress;
    public bool HasEntryFilter => !string.IsNullOrWhiteSpace(SearchText);
    public bool HasFilteredOutEntries => Entries.Count == 0 && HasEntryFilter &&
        _directoryEntries.Any(IsVisibleEntry);

    public bool IsEmpty => !IsBusy && Entries.Count == 0;
    public string SelectionSummary => LocalizedText.Format("explorer.status.selection", Entries.Count, SelectedEntries.Count);

    private (FileSystemEntryDto Entry, LocalizedStatus Success)? _hiddenMutation;
    private readonly Dictionary<object, (string? Directory, string Path, FileSystemEntryType Type)> _filterOrigins =
        new(ReferenceEqualityComparer.Instance);

    partial void OnSearchTextChanged(string? oldValue, string newValue)
    {
        // A tab switch also assigns SearchText while the previous listing is being replaced.
        var key = (object?)ActiveTab ?? this;
        var filtering = !string.IsNullOrWhiteSpace(newValue);
        if (!_isSwitchingTabs && filtering && string.IsNullOrWhiteSpace(oldValue) && !IsShowingCachedFiles &&
            CaptureViewportAnchor?.Invoke() is { } start && !ReferenceEquals(start, Entries.FirstOrDefault()))
            _filterOrigins[key] = (AddressbarPath, start.Path, start.Type);

        OnPropertyChanged(nameof(HasEntryFilter));
        ApplyEntryFilter();

        if (!_isSwitchingTabs && !filtering && _filterOrigins.Remove(key, out var origin) &&
            PathEquals(origin.Directory, AddressbarPath) && !IsShowingCachedFiles &&
            Entries.FirstOrDefault(row => row.Path == origin.Path && row.Type == origin.Type) is { } restored)
            RevealViewportAnchor?.Invoke(restored);
    }
    partial void OnShowHiddenFilesChanged(bool value) => ApplyEntryFilter();
    partial void OnIsCompactViewChanged(bool value) => OnPropertyChanged(nameof(EntryRowHeight));

    partial void OnEditingEntryChanged(FileSystemEntryDto? value)
    {
        RenameCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsRenaming));
        OpenFolderInTabCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanChangeTabs));
        NewTabCommand.NotifyCanExecuteChanged();
        CloseTabCommand.NotifyCanExecuteChanged();
    }

    public bool IsRenaming => EditingEntry is not null;

    private void FileClipboard_Changed(object? sender, EventArgs e)
    {
        UpdateCutEntryPaths();
        PasteCommand.NotifyCanExecuteChanged();
    }

    private void UpdateCutEntryPaths()
    {
        CutEntryPaths = _fileClipboard.Operation == RemoteFileClipboardOperation.Cut
            ? _fileClipboard.Entries.Select(entry => entry.Path).ToArray()
            : Array.Empty<string>();
        OnPropertyChanged(nameof(CutEntryPaths));
    }

    private bool IsVisibleEntry(FileSystemEntryDto entry)
        => (ShowHiddenFiles || !entry.IsHidden)
            && (!IsFilePickerMode || entry.Type != FileSystemEntryType.File || MatchesSelectedFilter(entry.Name));

    private void ApplyEntryFilter()
    {
        SelectedEntry = null;
        SelectedEntries.Clear();
        Entries.Clear();
        var folderCount = 0;
        var matches = FileName.CreateFilter(SearchText);
        foreach (var entry in _directoryEntries.Where(e => IsVisibleEntry(e) && matches(e.Name))
                     .OrderBy(e => e, new ExplorerEntryComparer(SortField, SortDescending)))
        {
            if (entry.Type == FileSystemEntryType.Directory) folderCount++;
            Entries.Add(entry);
        }
        _visibleFolderCount = folderCount;
        if (_showPickerCounts) ShowPickerCounts();
        NotifySelectionCommands();
        OnPropertyChanged(nameof(HasFilteredOutEntries));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ShowPickerEmptyState));
        OnPropertyChanged(nameof(SelectionSummary));
        UpdatePickerEntryName();

        // A newly visible operation result takes precedence over the old reading position.
        // Only reveal the original listing object, never select a newly matching file.
        if (!_isSwitchingTabs && _hiddenMutation is { } pending &&
            Entries.Any(row => ReferenceEquals(row, pending.Entry)))
        {
            _filterOrigins.Remove((object?)ActiveTab ?? this);
            StatusText = pending.Success;
            RevealViewportAnchor?.Invoke(pending.Entry);
        }
    }

    public void CancelAddressEdit()
    {
        _addressRead?.Cancel();
        AddressInput = AddressbarPath;
        IsEditingAddress = false;
    }

    private void UpdateBreadcrumbs()
    {
        Breadcrumbs.Clear();
        Breadcrumbs.Add(new ExplorerBreadcrumb(LocalizedText.Get("explorer.computer"), null));
        foreach (var crumb in ExplorerBreadcrumb.FromPath(AddressbarPath)) Breadcrumbs.Add(crumb);
    }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PickerStatusText))]
    private LocalizedStatus _statusText;
    public string PickerStatusText => StatusText.ToString();

    private int _visibleFolderCount;
    private bool _showPickerCounts;
    private bool _pickerLookupFailed;
    partial void OnStatusTextChanged(LocalizedStatus value)
    {
        _hiddenMutation = null;
        _showPickerCounts = false;
        _pickerLookupFailed = false;
    }

    private void ReportPickerLookupFailure(LocalizedStatus problem)
    {
        StatusText = problem;
        _pickerLookupFailed = true;
    }

    private void ShowListingStatus(LocalizedStatus directoryStatus)
    {
        if (IsPickerMode) ShowPickerCounts();
        else StatusText = directoryStatus;
    }

    private void ShowPickerCounts()
    {
        StatusText = AddressbarPath is null
            ? LocalizedText.Ref("explorer.status.drives_ready", Entries.Count)
            : IsFolderPickerMode
                ? LocalizedText.Ref("explorer.picker.folder_count", _visibleFolderCount)
                : LocalizedText.Ref("explorer.status.directory_ready", _visibleFolderCount, Entries.Count - _visibleFolderCount);
        _showPickerCounts = true;
    }

    private void RefreshNavigationLabels()
    {
        // Keep the focused breadcrumb, expanded nodes and server-provided names intact.
        var computer = LocalizedText.Get("explorer.computer");
        if (Breadcrumbs.FirstOrDefault() is { Path: null } root) root.Label = computer;
        foreach (var node in Nodes)
        {
            if (node.IsComputer) node.Label = computer;
            else if (node.IconKind == TreeNodeIconKind.Home) node.Label = LocalizedText.Get("explorer.home");
        }
    }

    internal void RefreshPickerLabels()
    {
        RefreshNavigationLabels();
        OnPropertyChanged(nameof(PickerStatusText));
        OnPropertyChanged(nameof(PickerEntryLabel));
        OnPropertyChanged(nameof(PickerConfirmLabel));
    }
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private FileSystemEntryDto? _selectedEntry;
    [ObservableProperty] private TreeNodeModel? _selectedNode;
    [ObservableProperty] private ExplorerFileFilter? _selectedFilter;
    [ObservableProperty] private string _pickerEntryName = string.Empty;

    // 对话框/宿主回调（由 ExplorerApp 注入）
    /// <summary>校验器返回错误提示或 null。取消时对话框返回 null。</summary>
    public delegate Task<string?> TextInputRequest(string title, string prompt, string defaultValue,
        string confirmLabel, Func<string, string?>? validate);
    public TextInputRequest? RequestTextInputAsync { get; set; }
    /// <summary>请求确认对话框。参数：(title, message, confirmLabel) → 返回 true/false。</summary>
    public Func<IReadOnlyList<string>, Task<bool>>? RequestDeleteConfirmationAsync { get; set; }
    public Func<string, string, string, Task<bool>>? RequestConfirmAsync { get; set; }
    /// <summary>读取宿主机剪贴板及最近一次远端复制的标记。</summary>
    public Func<Task<HostFileClipboardSnapshot>>? ReadHostFileClipboardAsync { get; set; }
    public Func<IReadOnlyList<FileSystemEntryDto>, Task>? PublishRemoteFilesAsync { get; set; }
    /// <summary>Ensures direct or short-lived elevated access before a protected file is opened or downloaded.</summary>
    public Func<string, FileElevationCapability, Task<bool>>? RequestFileElevationAsync { get; set; }
    /// <summary>Requests a five-minute elevated directory grant after a mutating operation was denied.</summary>
    public Func<IReadOnlyList<string>, FileElevationCapability, Task<bool>>? RequestFileOperationElevationAsync { get; set; }
    public Func<StartFileOperationRequest, Action<FileOperationDto>, Task>? QueueOperationAsync { get; set; }
    public Action<IReadOnlyList<FileOperationItem>, long, Func<Action<string, long, int>, CancellationToken, Task>>? QueueUpload { get; set; }
    public Action<IReadOnlyList<FileOperationItem>, long, Func<Action<string, long, int>, CancellationToken, Task>>? QueueDownload { get; set; }
    /// <summary>Resumable uploader for files past the single-shot threshold. When it is absent every file
    /// stays on the single-shot route, which is correct but cannot carry a large one.</summary>
    public ILargeFileUploader? LargeFileUploader { get; set; }
    public Action? ShowFileOperations { get; set; }
    [RelayCommand] private void ShowOperations() => ShowFileOperations?.Invoke();
    /// <summary>使用默认程序打开一个远程文件。</summary>
    public Func<FileSystemEntryDto, Task>? OpenFileAsync { get; set; }
    /// <summary>选择程序后打开一个远程文件。</summary>
    public Func<FileSystemEntryDto, Task>? RequestOpenWithAsync { get; set; }
    /// <summary>在指定远程目录中打开内置终端。</summary>
    public Func<string, Task>? OpenTerminalAtPathAsync { get; set; }
    /// <summary>显示远程文件或目录的属性。</summary>
    public Func<FilePropertiesDto, Task>? ShowPropertiesAsync { get; set; }
    /// <summary>显示消息（About 等）。参数：(title, message)。</summary>
    public Func<string, string, Task>? ShowMessageAsync { get; set; }
    /// <summary>关闭 Explorer 窗口。</summary>
    public Action? CloseAction { get; set; }
    /// <summary>Cancels the surrounding picker dialog when file-picker mode is active.</summary>
    public Action? CancelAction { get; set; }

    public bool HasSelection => !IsBusy && (SelectedEntries.Count != 0 || SelectedEntry is not null);
    public bool CanOpenTerminal => SelectedEntry is { } entry && IsFolder(entry)
        || !string.IsNullOrWhiteSpace(AddressbarPath);
    public bool IsPickerMode => _pickerOptions is not null && _selectPaths is not null;
    public bool IsFolderPickerMode => IsPickerMode && _pickerOptions!.Mode == ExplorerPickerMode.SelectFolder;
    public bool IsSaveFilePickerMode => IsPickerMode && _pickerOptions!.Mode == ExplorerPickerMode.SaveFile;
    public bool IsFilePickerMode => IsPickerMode && !IsFolderPickerMode;
    public bool AllowMultipleFiles => IsFilePickerMode && _pickerOptions!.AllowMultiple;
    public DataGridSelectionMode EntrySelectionMode => !IsPickerMode || AllowMultipleFiles
        ? DataGridSelectionMode.Extended
        : DataGridSelectionMode.Single;
    public string PickerEntryLabel => IsFolderPickerMode ? LocalizedText.Get("explorer.picker.folder_label") : LocalizedText.Get("explorer.picker.file_name_label");
    public string PickerConfirmLabel => IsFolderPickerMode
        ? LocalizedText.Get("explorer.picker.select_folder")
        : IsSaveFilePickerMode ? LocalizedText.Get("common.save") : LocalizedText.Get("common.open");
    public bool HasPendingPickerAddress => IsPickerMode &&
        !string.Equals(AddressInput ?? string.Empty, AddressbarPath ?? string.Empty, StringComparison.Ordinal);

    partial void OnAddressInputChanged(string? value)
    {
        if (!IsPickerMode) return;
        ConfirmPickerCommand.Cancel();
        OnPropertyChanged(nameof(HasPendingPickerAddress));
        OnPropertyChanged(nameof(ShowPickerEmptyState));
        ConfirmPickerCommand.NotifyCanExecuteChanged();
    }

    partial void OnHasPickerListingChanged(bool value)
    {
        if (!value) ConfirmPickerCommand.Cancel();
        ConfirmPickerCommand.NotifyCanExecuteChanged();
    }

    private bool CanUsePickerListing => IsPickerMode && !_disposed && !IsBusy && HasPickerListing &&
        !HasPendingPickerAddress && (_usageMemory?.IsCurrent ?? true) && FileListCacheScope?.Invoke() == _listingScope;

    public bool IsPickerNameReadOnly => IsFolderPickerMode || (IsBusy && !IsSaveFilePickerMode);
    public bool ShowInvalidSaveName => IsSaveFilePickerMode && !string.IsNullOrEmpty(PickerEntryName) &&
        !IsValidSaveFileName(PickerEntryName);

    public bool CanConfirmPicker => CanUsePickerListing && (IsFolderPickerMode
        ? SelectedEntries.Any(IsFolder) || !string.IsNullOrWhiteSpace(AddressbarPath)
        : IsSaveFilePickerMode
            ? !string.IsNullOrWhiteSpace(AddressbarPath) && IsValidSaveFileName(PickerEntryName)
        : SelectedEntries.Any(IsSelectableFile) || !string.IsNullOrWhiteSpace(PickerEntryName));

    // ---- 双击条目 ----

    public async Task InvokeEntryAsync(FileSystemEntryDto entry)
    {
        if (entry.Type == FileSystemEntryType.Directory || entry.Type == FileSystemEntryType.Drive)
            await NavigateToAsync(entry.Path);
        else if (IsFilePickerMode)
        {
            if (ConfirmPickerCommand.CanExecute(null)) await ConfirmPickerCommand.ExecuteAsync(null);
        }
        else
            await OpenEntryAsync(entry);
    }

    /// <summary>Called by the view whenever the list selection changes.</summary>
    public void UpdatePickerSelection(IEnumerable<object> selectedItems)
    {
        SelectedEntries.Clear();
        foreach (var entry in selectedItems.OfType<FileSystemEntryDto>())
            SelectedEntries.Add(entry);
        NotifySelectionCommands();
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionSummary));
        if (IsPickerMode) UpdatePickerEntryName();
    }

    [RelayCommand]
    private void CancelPicker()
    {
        ConfirmPickerCommand.Cancel();
        CancelAction?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanConfirmPicker))]
    private async Task ConfirmPickerAsync(CancellationToken cancellationToken)
    {
        if (!CanUsePickerListing || _selectPaths is null) return;

        if (IsSaveFilePickerMode)
        {
            if (string.IsNullOrWhiteSpace(AddressbarPath))
            {
                StatusText = LocalizedText.Ref("explorer.status.enter_target_directory_first");
                return;
            }
            if (!IsValidSaveFileName(PickerEntryName))
            {
                StatusText = LocalizedText.Ref("explorer.status.file_name_invalid");
                return;
            }

            _selectPaths([CombineRemotePath(AddressbarPath, PickerEntryName.Trim())]);
            return;
        }

        var selected = IsFolderPickerMode
            ? SelectedEntries.Where(IsFolder).Select(entry => entry.Path).ToArray()
            : SelectedEntries.Where(IsSelectableFile).Select(entry => entry.Path).ToArray();

        if (selected.Length == 0 && IsFolderPickerMode && !string.IsNullOrWhiteSpace(AddressbarPath))
            selected = [AddressbarPath];

        if (selected.Length == 0 && IsFilePickerMode && !string.IsNullOrWhiteSpace(PickerEntryName))
        {
            var path = ExplorerPath.IsAbsolute(PickerEntryName)
                ? PickerEntryName
                : string.IsNullOrWhiteSpace(AddressbarPath)
                    ? PickerEntryName
                    : ExplorerPath.Resolve(AddressbarPath, PickerEntryName);
            try
            {
                // A remote provider may finish after cancellation. Release the dialog for a new name immediately.
                var entry = await _client.GetInfoAsync(path, cancellationToken).WaitAsync(cancellationToken);
                if (cancellationToken.IsCancellationRequested || !CanUsePickerListing) return;
                if (entry is null)
                {
                    ReportPickerLookupFailure(LocalizedText.Ref("explorer.status.file_not_found"));
                    return;
                }
                if (IsFolder(entry))
                {
                    await NavigateToAsync(entry.Path);
                    return;
                }
                if (!IsSelectableFile(entry))
                {
                    ReportPickerLookupFailure(LocalizedText.Ref("explorer.status.file_type_mismatch"));
                    return;
                }
                selected = [entry.Path];
            }
            catch (Exception ex)
            {
                if (cancellationToken.IsCancellationRequested || !CanUsePickerListing) return;
                ReportPickerLookupFailure(LocalizedText.Ref("explorer.status.file_select_failed", ex.Message));
                return;
            }
        }

        if (selected.Length > 0 && CanUsePickerListing && !cancellationToken.IsCancellationRequested)
            _selectPaths(selected);
    }

    private bool IsSelectableFile(FileSystemEntryDto entry)
        => entry.Type == FileSystemEntryType.File && (!IsFilePickerMode || MatchesSelectedFilter(entry.Name));

    private bool IsValidSaveFileName(string? name) => ExplorerPath.IsValidName(name?.Trim(), AddressbarPath);

    private static bool IsFolder(FileSystemEntryDto entry)
        => entry.Type is FileSystemEntryType.Directory or FileSystemEntryType.Drive;

    private bool MatchesSelectedFilter(string name)
        => SelectedFilter is { } filter
            && (filter.Patterns.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, name,
                    ignoreCase: ExplorerPath.IsWindows(AddressbarPath)))
                || (filter.IncludeExtensionlessFiles && FileName.Extension(name).Length == 0));

    private void UpdatePickerEntryName()
    {
        if (!IsPickerMode) return;
        ConfirmPickerCommand.Cancel();
        // A selected file belongs to the current list. A typed name belongs to the directory.
        if (_typedOpenName && SelectedEntries.Count == 0)
        {
            ConfirmPickerCommand.NotifyCanExecuteChanged();
            return;
        }
        _typedOpenName = false;
        _isUpdatingPickerText = true;
        PickerEntryName = IsFolderPickerMode
            ? SelectedEntries.FirstOrDefault(IsFolder)?.Name ?? string.Empty
            : IsSaveFilePickerMode
                ? SelectedEntries.FirstOrDefault(IsSelectableFile)?.Name ?? PickerEntryName
                : string.Join(" ", SelectedEntries.Where(IsSelectableFile).Select(entry => $"\"{entry.Name}\""));
        _isUpdatingPickerText = false;
        ConfirmPickerCommand.NotifyCanExecuteChanged();
    }

    public bool CanOpenSelection => HasSingleSelection || (!IsBusy && IsFilePickerMode
        && SelectedEntry?.Type == FileSystemEntryType.File && CanConfirmPicker);

    [RelayCommand(CanExecute = nameof(CanOpenSelection))]
    private async Task OpenAsync()
    {
        if (SelectedEntry is { } entry)
            await InvokeEntryAsync(entry);
    }

    [RelayCommand(CanExecute = nameof(HasSingleFileSelection))]
    private async Task OpenWithSelectedAsync()
    {
        if (SelectedEntry is { } entry && entry.Type == FileSystemEntryType.File)
            await (RequestOpenWithAsync?.Invoke(entry) ?? Task.CompletedTask);
    }

    [RelayCommand(CanExecute = nameof(HasSingleSelection))]
    private async Task PropertiesAsync()
    {
        if (SelectedEntry is not { } entry) return;
        try
        {
            var properties = await _client.GetPropertiesAsync(entry.Path);
            if (properties is null) { StatusText = LocalizedText.Ref("explorer.status.item_missing"); return; }
            await (ShowPropertiesAsync?.Invoke(properties) ?? Task.CompletedTask);
        }
        catch (Exception ex) { StatusText = LocalizedText.Ref("explorer.status.properties_read_failed", ex.Message); }
    }

    private async Task OpenEntryAsync(FileSystemEntryDto entry)
    {
        try
        {
            if (RequestFileElevationAsync is not null && !await RequestFileElevationAsync(entry.Path, FileElevationCapability.Read)) return;
            if (OpenFileAsync is null) { StatusText = LocalizedText.Ref("explorer.status.no_file_opener"); return; }
            await OpenFileAsync(entry);
        }
        catch (Exception ex) { StatusText = LocalizedText.Ref("explorer.status.file_open_failed", ex.Message); }
    }

    [RelayCommand(CanExecute = nameof(CanOpenTerminal))]
    private async Task OpenTerminalAsync()
    {
        var workingDirectory = SelectedEntry is { } entry && IsFolder(entry)
            ? entry.Path
            : AddressbarPath;
        if (string.IsNullOrWhiteSpace(workingDirectory)) return;

        try
        {
            if (OpenTerminalAtPathAsync is null)
            {
                StatusText = LocalizedText.Ref("explorer.status.terminal_unavailable");
                return;
            }
            await OpenTerminalAtPathAsync(workingDirectory);
        }
        catch (Exception ex)
        {
            StatusText = LocalizedText.Ref("explorer.status.terminal_start_failed", ex.Message);
        }
    }

    private IReadOnlyList<FileSystemEntryDto> GetSelectedEntries()
        => SelectedEntries.Count > 0 ? SelectedEntries.ToArray()
            : SelectedEntry is null ? [] : [SelectedEntry];

    private void NotifySelectionCommands()
    {
        OpenFolderInTabCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        RenameCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
        CutCommand.NotifyCanExecuteChanged();
        MoveCommand.NotifyCanExecuteChanged();
        OpenCommand.NotifyCanExecuteChanged();
        OpenWithSelectedCommand.NotifyCanExecuteChanged();
        OpenTerminalCommand.NotifyCanExecuteChanged();
        PropertiesCommand.NotifyCanExecuteChanged();
        CompressCommand.NotifyCanExecuteChanged();
        CompressTarCommand.NotifyCanExecuteChanged();
        CompressTarGZipCommand.NotifyCanExecuteChanged();
        CompressSevenZipCommand.NotifyCanExecuteChanged();
        CompressEncryptedZipCommand.NotifyCanExecuteChanged();
        CompressEncryptedSevenZipCommand.NotifyCanExecuteChanged();
        ExtractCommand.NotifyCanExecuteChanged();
        ExtractToCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Leaves the first mutation to the host OS. Only its explicit elevation-required response
    /// opens the system authentication flow, then retries once with the JWT-scoped grant.

    [RelayCommand]
    private async Task AboutAsync()
    {
        await (ShowMessageAsync?.Invoke(LocalizedText.Get("explorer.about_title"),
            LocalizedText.Get("explorer.about_message"))
            ?? Task.CompletedTask);
    }

    [RelayCommand]
    private void Close() => CloseAction?.Invoke();

    partial void ObserveBrowserLanguage(bool enabled);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_windowTabs is not null) ObserveBrowserLanguage(false);
        if (IsPickerMode) ConfirmPickerCommand.Cancel();
        _lifetime.Cancel(); _lifetime.Dispose(); RequestArchivePasswordAsync = null;
        _listingGeneration++; _listingCache.Clear();
        _fileClipboard.Changed -= FileClipboard_Changed;
    }

}
