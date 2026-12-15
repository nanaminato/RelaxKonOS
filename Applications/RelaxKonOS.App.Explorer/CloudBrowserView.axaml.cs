using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.VisualTree;
using RelaxKonOS.AppSDK;
using RelaxKonOS.UI.FileBrowser;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.App.Explorer;

/// <summary>
/// Cloud storage workspace. One rail lists the accounts this session can reach, the path band
/// states where in the provider the list currently points, and the status band reports directory and connection errors.
/// </summary>
public partial class CloudBrowserView : UserControl, IExplorerCloudBrowser, IExplorerLabels
{
    private readonly ObservableCollection<CloudEntryRow> _entries = [];
    private IReadOnlyList<CloudEntryRow> VisibleEntries { get; set; }
    private readonly List<CloudEntryDto> _folders = [];
    // Only ancestors on the current connection's open path own a saved filter.
    private readonly Dictionary<int, string> _ancestorFilters = [];
    private readonly CloudAccountNavigation _navigation = new();
    private readonly CloudDirectoryCache _directoryCache = new();
    private int _cacheRevision;
    private CancellationTokenSource _lifetime = new();
    private IExplorerCloudSource? _client;
    private IReadOnlyList<CloudAccountRow> _accounts = [];
    private Guid? _activeConnection;
    private string? _cursor;
    private bool _changing;
    private bool _busy;
    private CancellationTokenSource? _loading;
    private Guid? _savedConnection;
    private bool _available;
    private bool _hasDirectory;
    private bool _retryPage;
    private bool _enterHeld;
    private bool _escapeHeld;
    private (Guid Connection, string? Parent, CloudEntryDto Entry)? _cutEntry;

    private readonly Func<string, string> _localize = key => key;
    private readonly Func<string?, string> _providerName = protocol => protocol ?? "";
    private readonly Func<double, string> _formatBytes = bytes => bytes.ToString(CultureInfo.CurrentCulture);

    public CloudBrowserView(ISystemLanguage language, Func<string, string> localize,
        Func<string?, string> providerName, Func<double, string> formatBytes) : this()
    {
        Language = language;
        _localize = localize;
        _providerName = providerName;
        _formatBytes = formatBytes;
        DataContext = this;
    }

    public CloudBrowserView()
    {
        InitializeComponent();
        BreadcrumbNavigation.Attach(CrumbScroll);
        SizeChanged += (_, e) => UpdateLayoutMode(e.NewSize);
        CloudEntries.ItemsSource = VisibleEntries = _entries;
        FindEntries.Click += (_, _) => FocusFilter();
        ClearEntryFilter.Click += (_, _) => CloseFilter();
        EntryFilter.PropertyChanged += (_, change) =>
        {
            if (change.Property != TextBox.TextProperty) return;
            ApplyFilter();
            UpdateButtons();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || CloudEntries.ContextMenu?.IsOpen == true) return;
            if ((e.Key == Key.Enter && _enterHeld) || (e.Key == Key.Escape && _escapeHeld))
            {
                e.Handled = true;
                return;
            }
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || _loading is null ||
                !(FilterBar.IsKeyboardFocusWithin || LocationBar.IsKeyboardFocusWithin ||
                  CloudEntries.IsKeyboardFocusWithin || StopLoadingButton.IsFocused)) return;
            e.Handled = _escapeHeld = true;
            CancelDirectoryRead();
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) _enterHeld = false;
            if (e.Key == Key.Escape) _escapeHeld = false;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        LostFocus += (_, _) => { if (!IsKeyboardFocusWithin) _enterHeld = _escapeHeld = false; };
        FilterBar.AddHandler(KeyDownEvent, Navigation_KeyDown, RoutingStrategies.Tunnel);
        LocationBar.AddHandler(KeyDownEvent, Navigation_KeyDown, RoutingStrategies.Tunnel);
        CloudEntries.AddHandler(KeyDownEvent, Navigation_KeyDown, RoutingStrategies.Tunnel);
        CloudEntries.AddHandler(KeyDownEvent, Entries_KeyDown, RoutingStrategies.Tunnel);
        // The status band keeps one line: a message replaces the page's own explanation rather
        // than sitting above or below it.
        Status.PropertyChanged += (_, change) =>
        {
            if (change.Property != TextBlock.TextProperty) return;
            var hasMessage = !string.IsNullOrEmpty(Status.Text);
            Status.IsVisible = hasMessage;
            UpdateIdleStatus();
        };
        DetachedFromVisualTree += (_, _) => Reset();
        UpdateButtons();
    }

    private void UpdateIdleStatus()
    {
        var showAccount = CompactAccounts.IsVisible && Current is not null;
        var cutName = _cutEntry is { } cut && cut.Connection == CurrentConnection?.Id ? cut.Entry.Name : null;
        CutSummary.Text = cutName is null ? null : Format("explorer.cloud.cut_entry", cutName);
        ToolTip.SetTip(CutSummary, CutSummary.Text);
        CutSummary.IsVisible = !Status.IsVisible && cutName is not null;
        CancelCutButton.IsVisible = cutName is not null && _loading is null;
        CancelCutButton.IsEnabled = !_busy;
        StatusHint.IsVisible = !Status.IsVisible && cutName is null && !showAccount;
        AccountSummary.IsVisible = !Status.IsVisible && cutName is null && showAccount;
    }

    private void UpdateLayoutMode(Size size)
    {
        var compact = size.Width < 833;
        var narrow = size.Width < 600;
        var reflow = CloudEntries.Classes.Contains("narrow") != narrow;
        CloudEntries.Classes.Set("narrow", narrow);
        CloudEntries.RowHeight = narrow ? 46 : 34;
        foreach (var column in CloudEntries.Columns.Skip(1)) column.IsVisible = !narrow;
        var moveFocus = compact ? Accounts.IsKeyboardFocusWithin : CompactAccounts.IsKeyboardFocusWithin;
        AccountRail.IsVisible = RailDivider.IsVisible = TitleSummary.IsVisible = !compact;
        CompactAccounts.IsVisible = compact;
        UpdateIdleStatus();
        HostFilesLabel.IsVisible = AddLabel.IsVisible = !compact;
        AddGlyph.IsVisible = compact;
        EntryActions.MaxHeight = Math.Clamp(size.Height * 0.22, 38, 118);
        if (reflow && CloudEntries.SelectedItem is CloudEntryRow selected)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(CloudEntries.SelectedItem, selected))
                    CloudEntries.ScrollIntoView(selected, null);
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
        if (moveFocus)
        {
            if (compact) CompactAccounts.Focus();
            else Accounts.Focus();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Language is not null) Language.LanguageChanged += OnLanguageChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (Language is not null) Language.LanguageChanged -= OnLanguageChanged;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    /// Account rows, the path band and the form's own labels are composed here rather than bound,
    /// so a language change rebuilds them; the XAML half follows its own resource lookups.
    /// </summary>
    private void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs e)
    {
        if (_accounts.Count > 0)
        {
            var selected = _activeConnection;
            _accounts = _accounts.Select(row => AccountRow(row.Connection)).ToArray();
            _changing = true;
            Accounts.ItemsSource = _accounts;
            Accounts.SelectedItem = _accounts.FirstOrDefault(row => row.Id == selected);
            _changing = false;
        }
        var selectedReference = (CloudEntries.SelectedItem as CloudEntryRow)?.Reference;
        if (_entries.Count > 0)
        {
            // Entry kinds are statement-like: each row was built with the words of its own language.
            var rows = _entries.Select(row => EntryRow(row.Entry)).ToArray();
            _entries.Clear();
            foreach (var row in rows) _entries.Add(row);
        }
        PresentPath();
        RestoreEntry(selectedReference);
        UpdateButtons();
    }

    public Func<ExplorerCloudFilePickRequest, Task<string[]?>>? PickHostFiles { get; set; }
    public Func<StartFileOperationRequest, Action<FileOperationDto>, Action?, Task>? SubmitTransfer { get; set; }
    public Func<string, string, string, Task<bool>>? RequestConfirmAsync { get; set; }

    public event EventHandler? CloseRequested;
    public event Action<CloudConnectionDto?, bool>? ConfigurationRequested;
    public event Action<IReadOnlyList<CloudConnectionDto>>? ConnectionsChanged;

    public Task OpenAsync(IExplorerCloudSource client, Guid? connection)
    {
        _client = client;
        return RunAsync(ct => RefreshAsync(ct, connection, openRoot: connection is not null), loading: true);
    }

    public Task ConnectionSavedAsync(Guid connection)
    {
        InvalidateConnection(connection);
        if (_busy)
        {
            _savedConnection = connection;
            return Task.CompletedTask;
        }
        return RunAsync(ct => RefreshAsync(ct, connection), loading: true);
    }

    public void InvalidateConnection(Guid connection)
    {
        _cacheRevision++;
        _directoryCache.RemoveConnection(connection);
    }

    public void Reset()
    {
        CreateFolderButton.Flyout?.Hide();
        _cutEntry = null;
        StopLoading();
        _lifetime.Cancel();
        _lifetime.Dispose();
        _lifetime = new CancellationTokenSource();
        _busy = false;
        _savedConnection = null;
        _available = false;
        _retryPage = false;
        _hasDirectory = false;
        _client = null;
        _navigation.Clear();
        _ancestorFilters.Clear();
        _directoryCache.Clear();
        _activeConnection = null;
        _cursor = null;
        _accounts = [];
        _changing = true;
        Accounts.ItemsSource = null;
        Accounts.SelectedItem = null;
        _changing = false;
        FilterBar.IsVisible = false;
        EntryFilter.Text = string.Empty;
        _entries.Clear();
        _folders.Clear();
        Breadcrumbs.ItemsSource = null;
        EntryCount.Text = "";
        TitleSummary.Text = "";
        LocationBar.IsVisible = false;
        EntriesHost.IsVisible = false;
        FolderEmpty.IsVisible = false;
        Status.Text = "";
        UpdateButtons();
    }

    private CloudAccountRow? Current => Accounts.SelectedItem as CloudAccountRow;
    private CloudConnectionDto? CurrentConnection => Current?.Connection;

    private async Task RefreshAsync(CancellationToken ct, Guid? select = null, bool openRoot = false, bool reload = false)
    {
        var selected = select ?? _activeConnection;
        var sources = await _client!.CloudConnectionsAsync(ct);
        ct.ThrowIfCancellationRequested();
        _available = sources is not null;
        if (sources is not null)
        {
            _navigation.Retain(sources.Select(item => item.Id));
            _directoryCache.RetainConnections(sources.Select(item => item.Id));
            ConnectionsChanged?.Invoke(sources);
        }
        // Rows are rebuilt from the server's answer, so the rail can never advertise a connection
        // this session can no longer address.
        _accounts = sources?.Select(item => AccountRow(item)).ToArray() ?? [];
        _changing = true;
        Accounts.ItemsSource = _accounts;
        var source = _accounts.FirstOrDefault(item => item.Id == selected) ?? _accounts.FirstOrDefault();
        Accounts.SelectedItem = source;
        _changing = false;
        if (source is null)
        {
            // Preserve navigation when an installed ModuleHost is temporarily offline.
            if (sources is not null)
            {
                _activeConnection = null;
                _folders.Clear();
                _hasDirectory = false;
                _entries.Clear();
                _cursor = null;
                PresentPath();
            }
            Status.Text = sources is null ? Text("unavailable") : "";
            UpdateButtons();
        }
        else
        {
            if (openRoot || source.Id != _activeConnection)
            {
                _folders.Clear();
                if (!openRoot) _folders.AddRange(_navigation.Get(source.Id));
                _hasDirectory = false;
                _entries.Clear();
                _cursor = null;
            }
            _activeConnection = source.Id;
            PresentPath();
            UpdateButtons();
            if (IsVisible) await LoadAsync(source.Id, _folders.ToArray(), null, ct, reload);
        }
    }

    private async Task LoadAsync(Guid id, IReadOnlyList<CloudEntryDto> folders, string? cursor, CancellationToken ct,
        bool reload = false, Button? navigationButton = null)
    {
        var reference = folders.LastOrDefault()?.Reference;
        if (reload) _directoryCache.Remove(id, reference);
        if (cursor is not null || !_directoryCache.TryGet(id, reference, out var page))
        {
            var revision = _cacheRevision;
            page = await _client!.CloudEntriesAsync(id, reference, cursor, ct);
            ct.ThrowIfCancellationRequested();
            // Keep the folder-first ordering within each page, including on a return visit.
            page = page with { Entries = page.Entries.OrderByDescending(entry => entry.IsDirectory).ToArray() };
            if (revision == _cacheRevision)
            {
                if (cursor is null) _directoryCache.Put(id, reference, page);
                else _directoryCache.Append(id, reference, cursor, page);
            }
        }
        // Check after the read, before rebuilding the path removes its focused button.
        var returnToTable = navigationButton?.IsFocused == true && folders.Count < _folders.Count;
        string? restore = null;
        if (cursor is null)
        {
            restore = ChangeDirectory(id, folders);
            _entries.Clear();
            _folders.Clear();
            _folders.AddRange(folders);
        }
        _hasDirectory = true;
        foreach (var item in page.Entries) _entries.Add(EntryRow(item));
        _navigation.Save(id, _folders);
        _cursor = page.NextCursor;
        PresentPath();
        RestoreEntry(restore);
        UpdateButtons();
        if (returnToTable) CloudEntries.Focus(NavigationMethod.Directional);
    }

    // Called only after a successful directory read. Paging never changes the active path.
    private string? ChangeDirectory(Guid connection, IReadOnlyList<CloudEntryDto> next)
    {
        var depth = Math.Min(next.Count, _folders.Count);
        var sameBranch = _activeConnection == connection && _hasDirectory &&
            next.Take(depth).Select(folder => folder.Reference).SequenceEqual(
                _folders.Take(depth).Select(folder => folder.Reference));
        if (sameBranch && next.Count == _folders.Count)
            return (CloudEntries.SelectedItem as CloudEntryRow)?.Reference;

        string? restore = null;
        var query = string.Empty;
        if (!sameBranch) _ancestorFilters.Clear();
        else if (next.Count > _folders.Count)
        {
            if (!string.IsNullOrWhiteSpace(EntryFilter.Text))
                _ancestorFilters[depth] = EntryFilter.Text;
        }
        else
        {
            restore = _folders[depth].Reference;
            query = _ancestorFilters.GetValueOrDefault(depth, string.Empty);
            for (var index = depth; index < _folders.Count; index++) _ancestorFilters.Remove(index);
        }
        FilterBar.IsVisible = query.Length > 0;
        EntryFilter.Text = query;
        return restore;
    }

    /// <summary>States the account, the crumb stops and the loaded count in one pass.</summary>
    private void PresentPath()
    {
        var name = Current?.Name ?? "";
        var crumbs = CloudBreadcrumb.Build(name, _folders);
        // Paging and status updates must not replace the focused ancestor.
        if (Breadcrumbs.ItemsSource is not IEnumerable<CloudBreadcrumb> previous || !previous.SequenceEqual(crumbs))
        {
            Breadcrumbs.ItemsSource = crumbs;
            BreadcrumbNavigation.RevealLocation(CrumbScroll);
        }
        LocationBar.IsVisible = Current is not null;
        if (!_hasDirectory)
        {
            _ancestorFilters.Clear();
            FilterBar.IsVisible = false;
            EntryFilter.Text = string.Empty;
        }
        ApplyFilter();
        // The crumbs already state the path; the toolbar states what kind of account it is.
        UpdateIdleStatus();
        TitleSummary.Text = Current is null ? "" : Current.KindText + " · " + Current.AccessText;
    }

    private void StopLoading()
    {
        var loading = _loading;
        _loading = null;
        if (loading is null) return;
        loading.Cancel();
        Status.Text = "";
        UpdateButtons();
    }

    private async Task RunAsync(Func<CancellationToken, Task> operation, bool loading = false, bool paging = false)
    {
        if (_busy || _client is null || (!loading && _loading is not null)) return;
        if (loading)
        {
            StopLoading();
            _retryPage = false;
        }
        var lifetime = _lifetime.Token;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        if (loading) _loading = request;
        else _busy = true;
        UpdateButtons();
        Status.Text = loading ? Text("loading") : "";
        if (loading) request.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = request.Token;
        void ReportFailure(bool timedOut)
        {
            if (paging) _retryPage = true;
            Status.Text = Text(timedOut ? "timeout" : paging ? "page_failed" : "error");
        }
        try
        {
            await operation(ct);
            if (loading && ReferenceEquals(_loading, request) && Status.Text == Text("loading")) Status.Text = "";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested
            || (loading && !ReferenceEquals(_loading, request))) { }
        catch (OperationCanceledException) { ReportFailure(timedOut: true); }
        catch (ExplorerCloudRequestException error) when (error.CredentialsRejected)
        {
            if (!ct.IsCancellationRequested && CurrentConnection is { } source) ShowCredentialError(source);
        }
        catch (ExplorerCloudRequestException error) when (error.TimedOut)
        {
            if (!ct.IsCancellationRequested) ReportFailure(timedOut: true);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or UnauthorizedAccessException
            or System.Text.Json.JsonException)
        {
            if (!ct.IsCancellationRequested) ReportFailure(timedOut: false);
        }
        finally
        {
            switch (loading)
            {
                case true when ReferenceEquals(_loading, request):
                    _loading = null;
                    UpdateButtons();
                    break;
                case false when !lifetime.IsCancellationRequested:
                {
                    _busy = false;
                    UpdateButtons();
                    if (_savedConnection is { } saved)
                    {
                        _savedConnection = null;
                        _ = ConnectionSavedAsync(saved);
                    }

                    break;
                }
            }
        }
    }

    private void ShowCredentialError(CloudConnectionDto source)
    {
        InvalidateConnection(source.Id);
        Status.Text = Text("credentials_rejected");
        if (IsVisible) ConfigurationRequested?.Invoke(source, true);
    }

    private void ReportTransferCredentialError(CloudConnectionDto source, CancellationToken lifetime)
    {
        if (lifetime.IsCancellationRequested) return;
        if (IsVisible && CurrentConnection?.Id == source.Id) ShowCredentialError(source);
        else
        {
            InvalidateConnection(source.Id);
            ConfigurationRequested?.Invoke(source, true);
        }
    }

    private void UpdateButtons()
    {
        if (AddButton is null || ManageButton is null) return;
        var loading = _loading is not null;
        var browsing = Current is not null;
        var empty = _available && Current is null && !loading;
        var selected = !_busy && !loading && browsing;
        var directoryReady = selected && _hasDirectory;
        StopLoadingButton.IsVisible = loading;
        RefreshButton.IsEnabled = !_busy;
        LocationBar.IsVisible = browsing;
        EntriesHost.IsVisible = browsing;
        EmptyState.IsVisible = empty;
        AddButton.IsVisible = _available && browsing;
        Accounts.IsEnabled = !_busy;
        AddButton.IsEnabled = _available;
        ManageButton.IsEnabled = browsing;
        ReplaceButton.IsEnabled = browsing;
        RevokeButton.IsEnabled = selected;
        UpButton.IsEnabled = !_busy && browsing && _folders.Count > 0;
        Breadcrumbs.IsEnabled = !_busy;
        FindEntries.IsVisible = !FilterBar.IsVisible;
        LoadFilteredPage.Content = MoreButton.Content = _retryPage ? Localize("explorer.operations.retry") : Text("more");
        MoreButton.IsVisible = browsing && _cursor is not null && !FilterBar.IsVisible;
        LoadFilteredPage.IsVisible = browsing && _cursor is not null && FilterBar.IsVisible;
        LoadFilteredPage.IsEnabled = MoreButton.IsEnabled = selected && _cursor is not null;
        var writable = CurrentConnection?.CanWrite == true;
        var canMutate = writable;
        CutButton.IsVisible = PasteButton.IsVisible = DeleteButton.IsVisible = canMutate;
        CutButton.IsEnabled = canMutate && directoryReady && CloudEntries.SelectedItem is CloudEntryRow;
        DeleteButton.IsEnabled = CutButton.IsEnabled && RequestConfirmAsync is not null;
        PasteButton.IsEnabled = canMutate && directoryReady && CanPasteHere();
        UpdateIdleStatus();
        CreateFolderButton.IsVisible = writable;
        UploadButton.IsVisible = writable && PickHostFiles is not null && SubmitTransfer is not null;
        UploadFolderButton.IsVisible = UploadButton.IsVisible;
        UploadFolderButton.IsEnabled = directoryReady;
        CreateFolderButton.IsEnabled = directoryReady && writable;
        UploadButton.IsEnabled = directoryReady;
        FolderName.IsReadOnly = !CreateFolderButton.IsEnabled;
        SubmitFolder.IsEnabled = CreateFolderButton.IsEnabled && ValidFolderName(FolderName.Text);
        OpenButton.IsEnabled = !_busy && browsing && CloudEntries.SelectedItem is CloudEntryRow { IsDirectory: true };
        DownloadButton.IsEnabled = selected && PickHostFiles is not null && SubmitTransfer is not null
            && CloudEntries.SelectedItem is CloudEntryRow;
        FindEntries.IsEnabled = directoryReady;
        FilterEmpty.IsVisible = browsing && _hasDirectory && !loading && _entries.Count > 0 && VisibleEntries.Count == 0;
        var noEntries = browsing && _hasDirectory && !loading && _entries.Count == 0;
        FolderEmpty.IsVisible = noEntries && _cursor is null;
        PageEmpty.IsVisible = noEntries && _cursor is not null;
    }

    private void Close_Click(object? sender, RoutedEventArgs e)
    {
        StopLoading();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
    private async void Refresh_Click(object? sender, RoutedEventArgs e) =>
        await RunAsync(ct => RefreshAsync(ct, reload: true), loading: true);
    private void StopLoading_Click(object? sender, RoutedEventArgs e) => CancelDirectoryRead();

    private void CancelDirectoryRead()
    {
        // Move focus before hiding the cancel button. Leave any other focused control alone.
        if (StopLoadingButton.IsFocused)
        {
            if (FilterBar.IsVisible) EntryFilter.Focus(NavigationMethod.Directional);
            else if (_hasDirectory) CloudEntries.Focus(NavigationMethod.Directional);
            else RefreshButton.Focus(NavigationMethod.Directional);
        }
        StopLoading();
    }
    private void Add_Click(object? sender, RoutedEventArgs e) => ConfigurationRequested?.Invoke(null, false);
    private void Replace_Click(object? sender, RoutedEventArgs e)
    {
        if (CurrentConnection is { } source) ConfigurationRequested?.Invoke(source, false);
    }
    private void Entries_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        UpdateButtons();
    }

    private void Entries_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var row = (e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true);
        var entry = row?.DataContext as CloudEntryRow;
        if (entry is null && !e.TryGetPosition(CloudEntries, out _))
            entry = CloudEntries.SelectedItem as CloudEntryRow;
        if (entry is null || !_entries.Contains(entry)) return;

        CloudEntries.SelectedItem = entry;
        e.Handled = OpenEntryMenu(entry, keyboard: false);
    }

    private bool OpenEntryMenu(CloudEntryRow entry, bool keyboard)
    {
        var menu = new ContextMenu { Placement = keyboard ? PlacementMode.Bottom : PlacementMode.Pointer };
        void Add(Button command, Action<object?, RoutedEventArgs> invoke, KeyGesture? shortcut = null)
        {
            if (!command.IsEnabled || !command.IsVisible) return;
            var action = new MenuItem { Header = command.Content, InputGesture = shortcut };
            action.Click += (sender, args) =>
            {
                if (command.IsEnabled && command.IsVisible && _entries.Contains(entry) &&
                    ReferenceEquals(CloudEntries.SelectedItem, entry)) invoke(sender, args);
            };
            menu.Items.Add(action);
        }
        Add(OpenButton, Open_Click, new KeyGesture(Key.Enter));
        Add(DownloadButton, Download_Click);
        Add(CutButton, Cut_Click, new KeyGesture(Key.X, KeyModifiers.Control));
        Add(DeleteButton, Delete_Click, new KeyGesture(Key.Delete));
        if (menu.Items.Count == 0) return false;
        if (keyboard)
        {
            CloudEntries.ScrollIntoView(entry, null);
            CloudEntries.UpdateLayout();
            menu.PlacementTarget = CloudEntries.GetVisualDescendants().OfType<DataGridRow>()
                .FirstOrDefault(row => ReferenceEquals(row.DataContext, entry));
            menu.AddHandler(KeyUpEvent, (_, args) =>
            {
                if (args.Key == Key.Apps && args.KeyModifiers == KeyModifiers.None) args.Handled = true;
            }, RoutingStrategies.Tunnel);
        }
        CloudEntries.ContextMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(CloudEntries.ContextMenu, menu)) CloudEntries.ContextMenu = null;
        };
        menu.Open(CloudEntries);
        if (keyboard) menu.Items.OfType<MenuItem>().First().Focus(NavigationMethod.Tab);
        return true;
    }

    private async void Accounts_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_changing || _busy || CurrentConnection is not { } source) return;
        await SelectAccountAsync(source);
    }

    private Task SelectAccountAsync(CloudConnectionDto source)
    {
        _activeConnection = source.Id;
        _hasDirectory = false;
        _entries.Clear();
        _folders.Clear();
        _cursor = null;
        _folders.AddRange(_navigation.Get(source.Id));
        PresentPath();
        CreateFolderButton.Flyout?.Hide();
        UpdateButtons();
        return RunAsync(ct => LoadAsync(source.Id, _folders.ToArray(), null, ct), loading: true);
    }

    internal void FocusFilter()
    {
        if (!_hasDirectory || Current is null) return;
        FilterBar.IsVisible = true;
        UpdateButtons();
        EntryFilter.Focus(NavigationMethod.Directional);
        EntryFilter.SelectAll();
    }

    private void CloseFilter()
    {
        EntryFilter.Text = string.Empty;
        FilterBar.IsVisible = false;
        UpdateButtons();
        CloudEntries.Focus(NavigationMethod.Directional);
    }

    private void ApplyFilter()
    {
        var previous = (CloudEntries.SelectedItem as CloudEntryRow)?.Reference;
        var filtered = !string.IsNullOrWhiteSpace(EntryFilter.Text);
        var matches = FileName.CreateFilter(EntryFilter.Text);
        VisibleEntries = filtered ? _entries.Where(row => matches(row.Name)).ToArray() : _entries;
        CloudEntries.ItemsSource = VisibleEntries;
        RestoreEntry(previous);
        var count = _entries.Count;
        EntryCount.Text = !_hasDirectory ? "" : filtered
            ? $"{VisibleEntries.Count} / {count}{(_cursor is null ? "" : "+")}"
            : count == 0 && _cursor is null ? Localize("explorer.cloud.item_none")
            : Format(_cursor is null ? "explorer.cloud.item_count" : "explorer.cloud.item_count_more", count);
    }

    private void RestoreEntry(string? reference)
    {
        if (reference is null || VisibleEntries.FirstOrDefault(row => row.Reference == reference) is not { } entry) return;
        CloudEntries.SelectedItem = entry;
        CloudEntries.ScrollIntoView(entry, null);
    }

    private void Navigation_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _busy || _loading is not null || CloudEntries.ContextMenu?.IsOpen == true) return;
        if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && _hasDirectory)
        {
            FocusFilter();
            e.Handled = true;
            return;
        }
        if (FilterBar.IsVisible && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            _escapeHeld = true;
            CloseFilter();
            e.Handled = true;
            return;
        }
        if (FilterBar.IsKeyboardFocusWithin)
        {
            if (EntryFilter.IsFocused && e.KeyModifiers == KeyModifiers.None && e.Key is Key.Enter or Key.Down or Key.Up)
            {
                if (e.Key == Key.Enter) _enterHeld = true;
                if (VisibleEntries.Count > 0)
                {
                    RestoreEntry((e.Key == Key.Up ? VisibleEntries[^1] : VisibleEntries[0]).Reference);
                    CloudEntries.Focus(NavigationMethod.Directional);
                }
                else if (e.Key == Key.Enter) EntryFilter.SelectAll();
                e.Handled = true;
            }
            return;
        }
        switch (e.KeyModifiers, e.Key)
        {
            case (KeyModifiers.Alt, Key.Up) or (KeyModifiers.None, Key.Back) when UpButton.IsEnabled:
                e.Handled = true;
                // LoadAsync can restore table focus only if the initiating button still owns it.
                Up_Click(e.Source as Button, e);
                break;
            case (KeyModifiers.None, Key.F5) when RefreshButton.IsEnabled:
                e.Handled = true;
                Refresh_Click(sender, e);
                break;
        }
    }

    private void Entries_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _busy || _loading is not null || CloudEntries.ContextMenu?.IsOpen == true) return;
        switch (e.KeyModifiers, e.Key)
        {
            case (KeyModifiers.None, Key.Apps) or (KeyModifiers.Shift, Key.F10):
                if (CloudEntries.SelectedItem is CloudEntryRow entry && _entries.Contains(entry))
                    e.Handled = OpenEntryMenu(entry, keyboard: true);
                break;
            case (KeyModifiers.None, Key.Escape) when CancelCutButton.IsVisible && CancelCutButton.IsEnabled:
                e.Handled = true;
                CancelCut_Click(sender, e);
                break;
            case (KeyModifiers.Control, Key.X) when CutButton.IsEnabled:
                e.Handled = true;
                Cut_Click(sender, e);
                break;
            case (KeyModifiers.Control, Key.V) when PasteButton.IsVisible && PasteButton.IsEnabled:
                e.Handled = true;
                Paste_Click(sender, e);
                break;
            case (KeyModifiers.None, Key.Delete) when DeleteButton.IsEnabled:
                e.Handled = true;
                Delete_Click(sender, e);
                break;
            case (KeyModifiers.None, Key.Enter) when OpenButton.IsEnabled:
                e.Handled = true;
                Open_Click(sender, e);
                break;
        }
    }

    private async void Up_Click(object? sender, RoutedEventArgs e)
    {
        if (CurrentConnection is { } source && _folders.Count > 0)
            await RunAsync(ct => LoadAsync(source.Id, _folders.Take(_folders.Count - 1).ToArray(), null, ct,
                navigationButton: sender as Button), loading: true);
    }

    private async void Breadcrumb_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int depth } button || CurrentConnection is not { } source) return;
        // The first crumb is the connection root; deeper crumbs count folders below it.
        if (depth > _folders.Count) return;
        await RunAsync(ct => LoadAsync(source.Id, _folders.Take(depth).ToArray(), null, ct,
            navigationButton: button), loading: true);
    }

    private async void More_Click(object? sender, RoutedEventArgs e)
    {
        if (CurrentConnection is { } source && _cursor is { } cursor)
        {
            // The page button is disabled while loading and disappears after the last page.
            if (sender == LoadFilteredPage) EntryFilter.Focus(NavigationMethod.Directional);
            else if (MoreButton.IsFocused) CloudEntries.Focus(NavigationMethod.Directional);
            await RunAsync(ct => LoadAsync(source.Id, _folders.ToArray(), cursor, ct), loading: true, paging: true);
        }
    }

    private async void Open_Click(object? sender, RoutedEventArgs e)
    {
        if (CloudEntries.SelectedItem is CloudEntryRow { IsDirectory: true } entry) await OpenEntryAsync(entry);
    }

    private Task OpenEntryAsync(CloudEntryRow entry) => CurrentConnection is { } source
        ? RunAsync(ct => LoadAsync(source.Id, [.. _folders, entry.Entry], null, ct), loading: true)
        : Task.CompletedTask;

    private async void Download_Click(object? sender, RoutedEventArgs e)
    {
        if (CloudEntries.SelectedItem is CloudEntryRow entry) await DownloadEntryAsync(entry);
    }

    private async Task DownloadEntryAsync(CloudEntryRow entry)
    {
        if (CurrentConnection is not { } source || PickHostFiles is not { } pick || SubmitTransfer is not { } submit) return;
        await RunAsync(async ct =>
        {
            var lifetime = _lifetime.Token;
            var paths = await pick(entry.IsDirectory
                ? new ExplorerCloudFilePickRequest(ServerFilePickerMode.SelectFolder)
                : new ExplorerCloudFilePickRequest(ServerFilePickerMode.SaveFile, SuggestedFileName: entry.Name));
            if (paths is not { Length: 1 }) return;
            ct.ThrowIfCancellationRequested();
            await submit(new StartFileOperationRequest(Guid.NewGuid(), FileOperationKind.CloudDownload, [new FileOperationItem(entry.Name, paths[0])],
                Cloud: new CloudFileTransfer(source.Id, entry.Reference, entry.IsDirectory)), _ => { }, () => ReportTransferCredentialError(source, lifetime));
        });
    }

    private async void Upload_Click(object? sender, RoutedEventArgs e) => await UploadAsync(directory: false);
    private async void UploadFolder_Click(object? sender, RoutedEventArgs e) => await UploadAsync(directory: true);

    private async Task UploadAsync(bool directory)
    {
        if (CurrentConnection is not { CanWrite: true } source || PickHostFiles is not { } pick
            || SubmitTransfer is not { } submit) return;
        await RunAsync(async ct =>
        {
            var folders = _folders.ToArray();
            var reference = folders.LastOrDefault()?.Reference;
            var paths = await pick(directory
                ? new ExplorerCloudFilePickRequest(ServerFilePickerMode.SelectFolder)
                : new ExplorerCloudFilePickRequest(ServerFilePickerMode.OpenFile, AllowMultiple: true));
            if (paths is not { Length: > 0 }) return;
            ct.ThrowIfCancellationRequested();
            var lifetime = _lifetime.Token;
            await submit(new StartFileOperationRequest(Guid.NewGuid(), FileOperationKind.CloudUpload, paths.Select(path => new FileOperationItem(path)).ToArray(),
                Cloud: new CloudFileTransfer(source.Id, reference, directory)), result =>
            {
                if (directory || result.CompletedSources.Count > 0)
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (lifetime.IsCancellationRequested) return;
                        _cacheRevision++;
                        _directoryCache.Remove(source.Id, reference);
                        if (IsVisible && CurrentConnection?.Id == source.Id
                            && _folders.LastOrDefault()?.Reference == reference && _loading is null)
                            _ = RunAsync(token => LoadAsync(source.Id, folders, null, token), loading: true);
                    });
            }, () => ReportTransferCredentialError(source, lifetime));
        });
    }

    private static bool ValidFolderName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 4096 && name is not ("." or "..")
        && !name.Any(c => char.IsControl(c) || c is '/' or '\\');

    private void FolderEditor_Opened(object? sender, EventArgs e) => FolderName.Focus();

    private void FolderEditor_Closed(object? sender, EventArgs e)
    {
        FolderName.Text = null;
        FolderProblem.IsVisible = false;
    }

    private void CancelFolder_Click(object? sender, RoutedEventArgs e) => CreateFolderButton.Flyout?.Hide();

    private void FolderName_Changed(object? sender, TextChangedEventArgs e)
    {
        if (SubmitFolder is null) return;
        var valid = ValidFolderName(FolderName.Text);
        SubmitFolder.IsEnabled = CreateFolderButton.IsEnabled && valid;
        FolderProblem.Text = Text("invalid_folder_name");
        FolderProblem.IsVisible = !valid && !string.IsNullOrEmpty(FolderName.Text);
    }

    private void FolderName_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape) CancelFolder_Click(sender, e);
        else if (e.Key == Key.Enter) CreateFolder_Click(sender, e);
        else return;
        e.Handled = true;
    }

    private async void CreateFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (CreateFolderButton.Flyout is not { IsOpen: true } editor || !CreateFolderButton.IsEnabled ||
            CurrentConnection is not { CanWrite: true } source || FolderName.Text is not { } name ||
            !ValidFolderName(name)) return;
        var folders = _folders.ToArray();
        FolderProblem.IsVisible = false;
        await RunAsync(async ct =>
        {
            await _client!.CreateCloudFolderAsync(source.Id, folders.LastOrDefault()?.Reference, name, ct);
            ct.ThrowIfCancellationRequested();
            editor.Hide();
            await LoadAsync(source.Id, folders, null, ct, reload: true);
        });
        if (editor.IsOpen && !string.IsNullOrEmpty(Status.Text))
        {
            FolderProblem.Text = Status.Text;
            Status.Text = "";
            FolderProblem.IsVisible = true;
            FolderName.Focus();
        }
    }

    private void Cut_Click(object? sender, RoutedEventArgs e)
    {
        if (CurrentConnection is not { CanWrite: true } source || CloudEntries.SelectedItem is not CloudEntryRow row) return;
        _cutEntry = (source.Id, _folders.LastOrDefault()?.Reference, row.Entry);
        Status.Text = "";
        UpdateButtons();
    }

    private void CancelCut_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _loading is not null || _cutEntry?.Connection != CurrentConnection?.Id) return;
        _cutEntry = null;
        UpdateButtons();
        CloudEntries.Focus();
    }

    private bool CanPasteHere() =>
        _cutEntry is { } cut && cut.Connection == CurrentConnection?.Id &&
        cut.Parent != _folders.LastOrDefault()?.Reference &&
        (!cut.Entry.IsDirectory || !_folders.Any(folder => folder.Reference == cut.Entry.Reference));

    private async void Paste_Click(object? sender, RoutedEventArgs e)
    {
        if (!PasteButton.IsEnabled || !CanPasteHere() || CurrentConnection is not { CanWrite: true } source || _cutEntry is not { } cut) return;
        var folders = _folders.ToArray();
        await RunAsync(async ct =>
        {
            InvalidateConnection(source.Id);
            await _client!.MoveCloudEntryAsync(source.Id, cut.Entry.Reference,
                new CloudMoveRequest(folders.LastOrDefault()?.Reference, cut.Entry.Name), ct);
            _cutEntry = null;
            await LoadAsync(source.Id, folders, null, ct, reload: true);
        });
    }

    private async void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (!DeleteButton.IsEnabled || CurrentConnection is not { CanWrite: true } source ||
            CloudEntries.SelectedItem is not CloudEntryRow row || RequestConfirmAsync is not { } confirm) return;
        var folders = _folders.ToArray();
        await RunAsync(async ct =>
        {
            var title = Localize("common.delete");
            var message = Format(row.IsDirectory ? "explorer.cloud.confirm_delete_tree" : "explorer.cloud.confirm_delete_entry",
                row.Name, source.Name);
            if (!await confirm(title, message, title)) return;
            ct.ThrowIfCancellationRequested();
            if (CurrentConnection is not { CanWrite: true } current || current.Id != source.Id ||
                !ReferenceEquals(CloudEntries.SelectedItem, row) || !_entries.Contains(row)) return;
            InvalidateConnection(source.Id);
            await _client!.DeleteCloudEntryAsync(source.Id, row.Reference, ct);
            if (_cutEntry is { } cut && cut.Connection == source.Id && cut.Entry.Reference == row.Reference)
                _cutEntry = null;
            await LoadAsync(source.Id, folders, null, ct, reload: true);
        });
    }

    private async void Revoke_Click(object? sender, RoutedEventArgs e)
    {
        if (CurrentConnection is not { } source) return;
        await RunAsync(async ct =>
        {
            var title = Text("revoke");
            if (RequestConfirmAsync is not { } confirm
                || !await confirm(title, Format("explorer.cloud.confirm_revoke", source.Name), title))
                return;
            ct.ThrowIfCancellationRequested();
            await _client!.RevokeCloudConnectionAsync(source.Id, ct);
            InvalidateConnection(source.Id);
            await RefreshAsync(ct);
        });
    }

    public ISystemLanguage Language { get; } = null!;

    public string Localize(string key) => _localize(key);

    Control IExplorerCloudBrowser.Content => this;

    private CloudAccountRow AccountRow(CloudConnectionDto connection) => new(connection, _providerName, _localize);

    private CloudEntryRow EntryRow(CloudEntryDto entry) => new(entry, _localize, _formatBytes);

    private string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, _localize(key), arguments);

    private string Text(string key) => Localize("explorer.cloud." + key);
}
