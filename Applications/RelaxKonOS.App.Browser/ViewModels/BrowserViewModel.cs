using RelaxKonOS.AppSDK;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Browser;

namespace RelaxKonOS.App.Browser.ViewModels;

/// <summary>RemoteBrowser 主视图模型。
///
/// 数据流：
/// - 用户输入地址 → <see cref="NavigateCommand"/> → 更新当前标签，通过 <see cref="ViewNavigateRequested"/> 请求导航
/// - NativeWebView.NavigationStarted/Completed 事件由 View code-behind 转发到
///   <see cref="OnNavigationStarted"/> / <see cref="OnNavigationCompleted"/>，更新地址栏 + 记录历史
/// - 书签/历史通过 <see cref="IBrowserData"/> 调用 Server REST API（JWT via IAuthSession）
/// - Sidebar 双标签页（书签 / 历史），点击条目导航，X 删除单条，"清空"清全部
///
/// 注意：网页在客户端渲染（Windows/macOS 使用 NativeWebView，Linux 委托宿主浏览器），
/// 网页内容走客户端网络而非 Server；Server 仅持久化书签与历史（按用户隔离）。</summary>
public sealed partial class BrowserViewModel : BrowserLocalizedObject
{
    private readonly IBrowserData _client;
    private BookmarkDto? _currentBookmark;
    private BookmarkRemovalReceipt? _pendingRemoval;
    private int _bookmarkOffset;
    private int _historyOffset;
    private int _bookmarkGeneration;
    private int _historyGeneration;
    private int _settingsRevision;
    private int _starGeneration;
    private bool? _historyEnabled;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanLoadMoreBookmarks))] private bool _hasMoreBookmarks;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanLoadMoreHistory))] private bool _hasMoreHistory;
    [ObservableProperty] private bool _isSyncingCollections;
    private Uri? _currentUri;          // 当前 WebView 实际加载的 URI（区别于地址栏文本，可能正在输入未提交）

    private readonly ISystemLanguage? _language;
    private readonly Action<string>? _recordDiagnostic;

    public BrowserViewModel(IBrowserData client, ISystemLanguage? language = null, Action<string>? recordDiagnostic = null) : base(language)
    {
        _language = language;
        _recordDiagnostic = recordDiagnostic;
        _client = client;
        Bookmarks = new ObservableCollection<BookmarkDto>();
        History = new ObservableCollection<HistoryEntryDto>();
        Bookmarks.CollectionChanged += (_, _) =>
        {
            if (!IsHistorySidebar && HasCollectionFilter && !IsSyncingCollections) RefreshFilter();
            OnPropertyChanged(nameof(HasBookmarks));
            OnPropertyChanged(nameof(IsBookmarksEmpty));
            OnPropertyChanged(nameof(CollectionCountText));
        };
        History.CollectionChanged += OnHistoryCollectionChanged;
        VisibleBookmarks = Bookmarks;
        VisibleHistory = HistoryRows;
        AddTab();
    }

    public ObservableCollection<BrowserTabViewModel> Tabs { get; } = new();
    [ObservableProperty] private BrowserTabViewModel? _selectedTab;
    public Action<Uri>? ViewNavigateRequested { get; set; }
    public Action<BrowserTabViewModel>? ViewTabSelectedRequested { get; set; }
    public Action<BrowserTabViewModel>? ViewTabClosedRequested { get; set; }
    public bool HasCurrentPage => SelectedTab?.Source is not null;
    public string ConnectionSymbol => _currentUri?.Scheme == Uri.UriSchemeHttps ? "◈" : "ⓘ";
    public string ConnectionDescription => Text.Get(_currentUri?.Scheme == Uri.UriSchemeHttps
        ? "browser.connection_https" : "browser.connection_information");

    [RelayCommand]
    private void AddTab()
    {
        var tab = new BrowserTabViewModel(_language);
        Tabs.Add(tab);
        SelectedTab = tab;
    }

    [RelayCommand]
    private void CloseTab(BrowserTabViewModel? tab)
    {
        if (tab is null || !Tabs.Contains(tab)) return;
        var index = Tabs.IndexOf(tab);
        if (SelectedTab == tab)
            SelectedTab = Tabs.Count > 1 ? Tabs[index == 0 ? 1 : index - 1] : null;
        Tabs.Remove(tab);
        ViewTabClosedRequested?.Invoke(tab);
        if (Tabs.Count == 0) AddTab();
    }

    public void CloseSelectedTab() => CloseTab(SelectedTab);

    public void CycleTab(bool reverse)
    {
        if (Tabs.Count < 2 || SelectedTab is null) return;
        var index = Tabs.IndexOf(SelectedTab);
        SelectedTab = Tabs[(index + (reverse ? -1 : 1) + Tabs.Count) % Tabs.Count];
    }

    partial void OnSelectedTabChanging(BrowserTabViewModel? value)
    {
        if (SelectedTab is { } current)
            current.AddressDraft = AddressText == (current.Source?.ToString() ?? "") ? null : AddressText;
    }

    partial void OnSelectedTabChanged(BrowserTabViewModel? value)
    {
        if (value is not null) ViewTabSelectedRequested?.Invoke(value);
        _currentUri = value?.Source;
        AddressText = value?.AddressDraft ?? value?.Source?.ToString() ?? "";
        IsLoading = value?.IsLoading ?? false;
        StatusText = value?.Source is { } current
            ? Text.Ref(value.IsLoading ? "browser.status.loading_url" : "browser.status.completed", current)
            : Text.Ref("browser.status.ready");
        UpdateNavigationState(value?.CanGoBack ?? false, value?.CanGoForward ?? false);
        IsCurrentBookmarked = false;
        _currentBookmark = null;
        if (_currentUri is { } source) _ = RefreshBookmarkStarAsync(source);
        NotifyPageState();
    }

    private void NotifyPageState()
    {
        OnPropertyChanged(nameof(HasCurrentPage));
        OnPropertyChanged(nameof(HasAddressDraft));
        OnPropertyChanged(nameof(ConnectionSymbol));
        OnPropertyChanged(nameof(ConnectionDescription));
    }

    /// <summary>书签列表（侧边栏"书签"标签页绑定）。</summary>
    public ObservableCollection<BookmarkDto> Bookmarks { get; }

    /// <summary>历史记录列表（侧边栏"历史记录"标签页绑定，按 LastVisitedAt 倒序）。</summary>
    public ObservableCollection<HistoryEntryDto> History { get; }
    public ObservableCollection<BrowserHistoryRow> HistoryRows { get; } = new();
    public bool HasBookmarks => Bookmarks.Count > 0;
    public bool HasHistory => History.Count > 0;
    [ObservableProperty] private string _collectionFilter = "";
    public bool HasCollectionFilter => !string.IsNullOrWhiteSpace(CollectionFilter);
    public IReadOnlyList<BookmarkDto> VisibleBookmarks { get; private set; } = [];
    public IReadOnlyList<BrowserHistoryRow> VisibleHistory { get; private set; } = [];
    public bool NoCollectionMatches => HasCollectionFilter &&
        (IsHistorySidebar ? VisibleHistory.Count : VisibleBookmarks.Count) == 0;

    partial void OnActiveSidebarTabChanging(SidebarTab value) => CollectionFilter = "";
    partial void OnCollectionFilterChanged(string value)
    {
        OnPropertyChanged(nameof(HasCollectionFilter));
        RefreshFilter();
    }

    partial void OnIsSyncingCollectionsChanged(bool value)
    {
        if (!value && HasCollectionFilter) RefreshFilter();
    }

    private void RefreshFilter()
    {
        var terms = RelaxKonOS.Core.Input.SearchText.FoldWidth(CollectionFilter)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        bool Matches(string? title, string url)
        {
            var name = RelaxKonOS.Core.Input.SearchText.FoldWidth(title ?? "");
            var address = RelaxKonOS.Core.Input.SearchText.FoldWidth(url);
            return terms.All(term => name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                address.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        VisibleBookmarks = HasCollectionFilter && !IsHistorySidebar
            ? Bookmarks.Where(item => Matches(item.Title, item.Url)).ToArray() : Bookmarks;
        VisibleHistory = HasCollectionFilter && IsHistorySidebar
            ? HistoryRows.Where(row => Matches(row.Item.Title, row.Item.Url)).ToArray() : HistoryRows;
        for (var i = 0; i < VisibleHistory.Count; i++)
            VisibleHistory[i].ShowDateHeading = i == 0 || VisibleHistory[i].Date != VisibleHistory[i - 1].Date;
        OnPropertyChanged(nameof(VisibleBookmarks));
        OnPropertyChanged(nameof(VisibleHistory));
        OnPropertyChanged(nameof(NoCollectionMatches));
        OnPropertyChanged(nameof(IsBookmarksEmpty));
        OnPropertyChanged(nameof(IsHistoryEmpty));
    }

    public bool IsBookmarksEmpty => !HasCollectionFilter && !IsHistorySidebar && !HasBookmarks;
    public bool IsHistoryEmpty => !HasCollectionFilter && IsHistorySidebar && !HasHistory;
    public bool IsHistorySidebar => ActiveSidebarTab == SidebarTab.History;
    public string SidebarTitle => Text.Get(IsHistorySidebar ? "browser.history" : "browser.bookmarks");
    public string CollectionCountText => Text.Format("browser.collection_count", IsHistorySidebar ? History.Count : Bookmarks.Count);

    private void OnHistoryCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Reset:
                HistoryRows.Clear();
                break;
            case NotifyCollectionChangedAction.Add:
                for (var i = 0; i < e.NewItems!.Count; i++)
                {
                    HistoryRows.Insert(e.NewStartingIndex + i, new BrowserHistoryRow((HistoryEntryDto)e.NewItems[i]!, _language));
                    UpdateDateBoundary(e.NewStartingIndex + i);
                }
                UpdateDateBoundary(e.NewStartingIndex + e.NewItems.Count);
                break;
            case NotifyCollectionChangedAction.Remove:
                for (var i = 0; i < e.OldItems!.Count; i++) HistoryRows.RemoveAt(e.OldStartingIndex);
                UpdateDateBoundary(e.OldStartingIndex);
                break;
            case NotifyCollectionChangedAction.Replace:
                for (var i = 0; i < e.NewItems!.Count; i++)
                {
                    HistoryRows[e.NewStartingIndex + i] = new BrowserHistoryRow((HistoryEntryDto)e.NewItems[i]!, _language);
                    UpdateDateBoundary(e.NewStartingIndex + i);
                }
                UpdateDateBoundary(e.NewStartingIndex + e.NewItems.Count);
                break;
            default:
                HistoryRows.Clear();
                foreach (var item in History) HistoryRows.Add(new BrowserHistoryRow(item, _language));
                for (var i = 0; i < HistoryRows.Count; i++) UpdateDateBoundary(i);
                break;
        }
        if (IsHistorySidebar && HasCollectionFilter && !IsSyncingCollections) RefreshFilter();
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(IsHistoryEmpty));
        OnPropertyChanged(nameof(CollectionCountText));
    }

    private void UpdateDateBoundary(int index)
    {
        if (index >= 0 && index < HistoryRows.Count)
            HistoryRows[index].ShowDateHeading = index == 0 || HistoryRows[index].Date != HistoryRows[index - 1].Date;
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasAddressDraft))]
    private string _addressText = string.Empty;
    public bool HasAddressDraft => !string.IsNullOrWhiteSpace(AddressText) && AddressText != (_currentUri?.ToString() ?? "");
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageActionCommand), nameof(PageActionLabel))]
    private bool _isLoading;
    public ICommand PageActionCommand => IsLoading ? StopCommand : RefreshCommand;
    public string PageActionLabel => Text.Get(IsLoading ? "common.stop" : "common.refresh");
    [ObservableProperty] private BrowserLabel _statusText;
    [ObservableProperty] private bool _canGoBack;
    [ObservableProperty] private bool _canGoForward;
    [ObservableProperty] private bool _isCurrentBookmarked;
    public bool CanLoadMoreBookmarks => HasMoreBookmarks && ActiveSidebarTab == SidebarTab.Bookmarks;
    public bool CanLoadMoreHistory => HasMoreHistory && ActiveSidebarTab == SidebarTab.History;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanLoadMoreBookmarks)), NotifyPropertyChangedFor(nameof(CanLoadMoreHistory)), NotifyPropertyChangedFor(nameof(IsHistorySidebar), nameof(CanCheckBookmarkRemoval), nameof(CanCheckHistoryRemoval)), NotifyPropertyChangedFor(nameof(SidebarTitle)), NotifyPropertyChangedFor(nameof(CollectionCountText)), NotifyPropertyChangedFor(nameof(IsBookmarksEmpty)), NotifyPropertyChangedFor(nameof(IsHistoryEmpty))] private SidebarTab _activeSidebarTab = SidebarTab.Bookmarks;
    [ObservableProperty] private bool _isSidebarVisible;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullScreenMenuText))]
    private bool _isFullScreen;
    [ObservableProperty] private BrowserLinkOpenTarget _linkOpenTarget = BrowserLinkOpenTarget.BuiltInBrowser;

    /// <summary>主页 URI（地址栏"主页"按钮的目标）。可空：未设置时不显示主页按钮或 no-op。</summary>
    public Uri? HomePage { get; private set; } = new(BrowserSettingsDto.Default.HomePage!);

    /// <summary>关闭窗口回调（由 BrowserApp 注入）。</summary>
    public Action? CloseAction { get; set; }
    /// <summary>Host-provided action that switches the owning desktop window in or out of full screen.</summary>
    public Action? ToggleFullScreenAction { get; set; }
    public Func<IBrowserUninstallAuthorization, Task>? ShowUninstallAuthorizationAsync { get; set; }
    public Func<string, string, string, Task<bool>>? ConfirmClearAsync { get; set; }
    public Func<Task>? RequestSettingsAsync { get; set; }

    /// <summary>由 View code-behind 在 NativeWebView.CanGoBack/CanGoForward 变化时调用。</summary>
    public void UpdateNavigationState(bool canGoBack, bool canGoForward)
    {
        CanGoBack = canGoBack;
        CanGoForward = canGoForward;
        if (SelectedTab is { } tab)
        {
            tab.CanGoBack = canGoBack;
            tab.CanGoForward = canGoForward;
        }
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();
    }

    private void FollowPageAddress(Uri url)
    {
        // Redirects can start and finish after the user has begun editing the next address.
        var follow = AddressText == (_currentUri?.ToString() ?? "");
        if (SyncAddress(_currentUri) != SyncAddress(url)) { _currentBookmark = null; IsCurrentBookmarked = false; }
        _currentUri = url;
        if (follow) AddressText = url.ToString();
    }

    /// <summary>由 View code-behind 在 NativeWebView.NavigationStarted 触发时调用。
    /// 更新地址栏为实际正在加载的 URI；记录"开始加载"状态。</summary>
    public void OnNavigationStarted(Uri url)
    {
        FollowPageAddress(url);
        IsLoading = true;
        if (SelectedTab is { } tab) { tab.Source = url; tab.IsLoading = true; }
        NotifyPageState();
        StatusText = Text.Ref("browser.status.loading_url", url);
    }

    /// <summary>由 View code-behind 在 NativeWebView.NavigationCompleted 触发时调用。
    /// 成功加载时记录历史（去重，单次导航只记一次），刷新书签星标。</summary>
    public async void OnNavigationCompleted(Uri? url, bool isSuccess)
    {
        IsLoading = false;
        if (SelectedTab is { } tab) { tab.IsLoading = false; if (url is not null) tab.Source = url; }
        NotifyPageState();
        if (url is not null && isSuccess)
        {
            FollowPageAddress(url);
            StatusText = Text.Ref("browser.status.completed", url);
            // 异步记录到服务端历史（fire-and-forget 友好：失败只更新状态栏不阻塞 UI）
            _ = RecordVisitAsync(url);
            _ = RefreshBookmarkStarAsync(url);
        }
        else
        {
        StatusText = url is null
            ? Text.Ref("browser.status.stopped")
            : Text.Ref("browser.status.load_failed", url);
        }
    }

    /// <summary>由 View code-behind 在 NativeWebView.GoBack/GoForward 实际执行后调用，
    /// 同步当前 URI（用于历史记录与书签星标刷新）。</summary>
    public void OnNavigatedToExisting(Uri url)
    {
        _currentUri = url;
        AddressText = url.IsAbsoluteUri ? url.ToString() : url.OriginalString;
        NotifyPageState();
        _ = RefreshBookmarkStarAsync(url);
    }

    public bool RestoreAddress()
    {
        var current = _currentUri?.ToString() ?? string.Empty;
        if (AddressText == current) return false;
        AddressText = current;
        return true;
    }

    // ---- 导航命令 ----

    [RelayCommand]
    private Task NavigateAsync(string? address)
    {
        _recordDiagnostic?.Invoke("Browser navigation requested from command.");
        var uri = NormalizeAddress(address);
        if (uri is null)
        {
            StatusText = Text.Ref("browser.status.invalid_address");
            return Task.CompletedTask;
        }

        if (LinkOpenTarget == BrowserLinkOpenTarget.HostBrowser)
        {
            OpenWithHostRequested?.Invoke(uri);
            _currentUri = uri;
            AddressText = uri.ToString();
            StatusText = Text.Ref("browser.status.opened_on_host", uri);
            if (SelectedTab is { } hostTab) hostTab.Source = uri;
            NotifyPageState();
            _ = RecordVisitAsync(uri);
            return Task.CompletedTask;
        }

        if (SyncAddress(_currentUri) != SyncAddress(uri)) { _currentBookmark = null; IsCurrentBookmarked = false; }
        _currentUri = uri;
        AddressText = uri.ToString();
        if (SelectedTab is { } tab) { tab.Source = uri; tab.IsLoading = true; }
        IsLoading = true;
        StatusText = Text.Ref("browser.status.loading_url", uri);
        NotifyPageState();
        ViewNavigateRequested?.Invoke(uri);
        return Task.CompletedTask;
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack() => ViewGoBackRequested?.Invoke();

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void GoForward() => ViewGoForwardRequested?.Invoke();

    [RelayCommand]
    private void Refresh() => ViewRefreshRequested?.Invoke();

    [RelayCommand]
    private void Stop() => ViewStopRequested?.Invoke();

    [RelayCommand]
    private async Task GoHomeAsync()
    {
        if (HomePage is not null)
        {
            _recordDiagnostic?.Invoke("Browser home command invoked.");
            await NavigateAsync(HomePage.ToString());
        }
    }

    /// <summary>由 View code-behind 注入：当 GoBack/GoForward/Refresh/Stop 命令触发时，
    /// View 接管实际调用 NativeWebView 对应方法（VM 不持有 WebView 引用）。</summary>
    public Action? ViewGoBackRequested { get; set; }
    public Action? ViewGoForwardRequested { get; set; }
    public Action? ViewRefreshRequested { get; set; }
    public Action? ViewStopRequested { get; set; }
    /// <summary>由 View 注入，使用运行 RelaxKonOS Client 的宿主机默认浏览器打开链接。</summary>
    public Action<Uri>? OpenWithHostRequested { get; set; }

    public string FullScreenMenuText => IsFullScreen ? Text.Get("browser.exit_full_screen") : Text.Get("browser.enter_full_screen");

    [RelayCommand]
    private void ToggleFullScreen() => ToggleFullScreenAction?.Invoke();

    // ---- 书签 ----

    [RelayCommand]
    private async Task ToggleBookmarkAsync()
    {
        if (SyncAddress(_currentUri) is not { } url) return;
        if (IsCurrentBookmarked)
        {
            // 找到当前 URL 对应书签并删除
            var bm = _currentBookmark;
            if (bm is not null)
            {
                try
                {
                    await _client.DeleteBookmarkAsync(bm.Id);
                    ++_starGeneration;
                    if (_currentBookmark?.Id == bm.Id)
                    {
                        IsCurrentBookmarked = false;
                        _currentBookmark = null;
                    }
                    await ReloadBookmarksAsync();
                    StatusText = Text.Ref("browser.status.bookmark_deleted", url);
                }
                catch (Exception ex) { StatusText = Text.Ref("browser.status.bookmark_delete_failed", ex.Message); }
            }
        }
        else
        {
            var title = url;
            try
            {
                var dto = await _client.AddBookmarkAsync(title, url);
                ++_starGeneration;
                if (SyncAddress(_currentUri) == url)
                {
                    _currentBookmark = dto;
                    IsCurrentBookmarked = true;
                }
                await ReloadBookmarksAsync();
                StatusText = Text.Ref("browser.status.bookmark_added", title);
            }
            catch (Exception ex) { StatusText = Text.Ref("browser.status.bookmark_add_failed", ex.Message); }
        }
    }

    [RelayCommand]
    private async Task OpenBookmarkAsync(BookmarkDto? bookmark)
    {
        if (bookmark is null) return;
        await NavigateAsync(bookmark.Url);
    }

    [RelayCommand]
    private async Task DeleteBookmarkAsync(BookmarkDto? bookmark)
    {
        if (bookmark is null) return;
        try
        {
            await _client.DeleteBookmarkAsync(bookmark.Id);
            ++_starGeneration;
            await ReloadBookmarksAsync();
            if (bookmark.Url == SyncAddress(_currentUri))
            {
                IsCurrentBookmarked = false;
                _currentBookmark = null;
            }
            StatusText = Text.Ref("browser.status.bookmark_deleted", bookmark.Title);
        }
        catch (Exception ex) { StatusText = Text.Ref("browser.status.bookmark_delete_failed", ex.Message); }
    }

    [RelayCommand]
    private Task AuthorizeBookmarkUninstallAsync() => AuthorizeUninstallAsync(history: false);

    [RelayCommand]
    private Task AuthorizeHistoryUninstallAsync() => AuthorizeUninstallAsync(history: true);

    private async Task AuthorizeUninstallAsync(bool history)
    {
        if (!(history ? HasHistory : HasBookmarks) || ConfirmClearAsync is not { } confirm ||
            ShowUninstallAuthorizationAsync is not { } show) return;
        IBrowserUninstallAuthorization? approval = null;
        string? planId = null;
        bool ValidId(string? id) => history ? BrowserApiRoutes.IsHistoryUninstallAuthorizationId(id)
            : BrowserApiRoutes.IsUninstallAuthorizationId(id);

        async Task<bool> ConfirmAsync(string id, string dataId, int count, DateTimeOffset expires, string proof)
        {
            if (!BrowserApiRoutes.IsRemovalPlanId(id) || count <= 0 || proof is not { Length: > 0 and <= 2048 } ||
                dataId != (history ? HistoryRemovalReview.Target : BookmarkRemovalReview.Target) ||
                expires <= DateTimeOffset.UtcNow) throw new InvalidDataException();
            if (!await confirm(Text.Get(history ? "browser.uninstall.history_title" : "browser.uninstall.title"),
                    Text.Format(history ? "browser.uninstall.history_confirm" : "browser.uninstall.confirm", count),
                    Text.Get("browser.uninstall.authorize"))) return false;
            if (expires <= DateTimeOffset.UtcNow) throw new InvalidDataException();
            planId = id;
            return true;
        }

        try
        {
            int count;
            DateTimeOffset expires;
            if (history)
            {
                var review = await _client.ReviewHistoryUninstallAsync();
                count = review.Count;
                expires = review.ExpiresAt;
                if (!await ConfirmAsync(review.PlanId, review.DataId, count, expires, review.Proof)) return;
                approval = await _client.AuthorizeHistoryUninstallAsync(new(review, HistoryRemovalReview.Target));
            }
            else
            {
                var review = await _client.ReviewBookmarkUninstallAsync();
                count = review.Count;
                expires = review.ExpiresAt;
                if (!await ConfirmAsync(review.PlanId, review.DataId, count, expires, review.Proof)) return;
                approval = await _client.AuthorizeBookmarkUninstallAsync(new(review, BookmarkRemovalReview.Target));
            }
            if (approval.PlanId != planId || approval.Count != count || !ValidId(approval.AuthorizationId) ||
                approval.ExpiresAt > expires || approval.ExpiresAt <= DateTimeOffset.UtcNow)
                throw new InvalidDataException();
            await show(approval);
        }
        catch (Exception)
        {
            // Transport diagnostics can contain the authorization. Do not expose them in browser status.
            StatusText = Text.Ref("browser.uninstall.unconfirmed");
        }
        finally
        {
            if (approval != null && ValidId(approval.AuthorizationId))
            {
                if (approval.ExpiresAt <= DateTimeOffset.UtcNow)
                    StatusText = Text.Ref("browser.uninstall.expired");
                else
                {
                    try
                    {
                        if (history) await _client.RevokeHistoryUninstallAsync(approval.AuthorizationId);
                        else await _client.RevokeBookmarkUninstallAsync(approval.AuthorizationId);
                        StatusText = Text.Ref("browser.uninstall.revoked");
                    }
                    catch (Exception) { StatusText = Text.Ref("browser.uninstall.revoke_unconfirmed", planId!); }
                }
            }
        }
    }

    [RelayCommand]
    private async Task ClearBookmarksAsync()
    {
        try
        {
            if (!HasBookmarks || ConfirmClearAsync is not { } confirm) return;
            var review = await _client.ReviewBookmarkRemovalAsync();
            if (!BrowserApiRoutes.IsRemovalPlanId(review.PlanId) || review.DataId != BookmarkRemovalReview.Target || review.Count <= 0 ||
                !await confirm(Text.Get("browser.clear_bookmarks"), Text.Format("browser.confirm_clear_bookmarks", review.Count),
                    Text.Get("browser.clear"))) return;
            if (review.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                StatusText = Text.Ref("browser.status.review_expired");
                return;
            }
            var expected = new BookmarkRemovalReceipt(review.PlanId, review.DataId, review.Count);
            try
            {
                var receipt = await _client.RemoveBookmarksAsync(new(review, BookmarkRemovalReview.Target));
                if (receipt == expected)
                {
                    PendingRemoval = null;
                    await RefreshAfterRemovalAsync(receipt);
                    return;
                }
            }
            catch (Exception error) when (error is HttpRequestException or IOException or
                OperationCanceledException or TimeoutException or System.Text.Json.JsonException)
            {
                // The server may already have committed. Only a scoped GET is safe.
            }
            PendingRemoval = expected;
            await CheckBookmarkRemovalAsync();
        }
        catch (Exception ex) { StatusText = Text.Ref("browser.status.bookmarks_clear_failed", ex.Message); }
    }

    private BookmarkRemovalReceipt? PendingRemoval
    {
        get => _pendingRemoval;
        set
        {
            _pendingRemoval = value;
            OnPropertyChanged(nameof(CanCheckBookmarkRemoval));
        }
    }
    public bool CanCheckBookmarkRemoval => !IsHistorySidebar && PendingRemoval != null;

    [RelayCommand]
    private async Task CheckBookmarkRemovalAsync()
    {
        if (PendingRemoval is not { } expected) return;
        try
        {
            var receipt = await _client.GetBookmarkRemovalReceiptAsync(expected.PlanId);
            if (PendingRemoval != expected) return;
            if (receipt == expected)
            {
                PendingRemoval = null;
                await RefreshAfterRemovalAsync(receipt);
                return;
            }
        }
        catch (Exception)
        {
            // Keep the plan number available for an explicit check after reconnect.
        }
        if (PendingRemoval == expected)
            StatusText = Text.Ref("browser.status.removal_unconfirmed", expected.PlanId);
    }

    private async Task RefreshAfterRemovalAsync(BookmarkRemovalReceipt receipt)
    {
        // A receipt covers the reviewed records, not later additions from another session.
        StatusText = Text.Ref("browser.status.removal_confirmed", receipt.Removed);
        try
        {
            await ReloadBookmarksAsync();
            if (_currentUri is { } current) await RefreshBookmarkStarAsync(current);
        }
        catch (Exception ex) { StatusText = Text.Ref("browser.status.sync_failed", ex.Message); }
    }

    // ---- 历史 ----

    [RelayCommand]
    private async Task OpenHistoryAsync(HistoryEntryDto? entry)
    {
        if (entry is null) return;
        await NavigateAsync(entry.Url);
    }

    [RelayCommand]
    private async Task DeleteHistoryAsync(HistoryEntryDto? entry)
    {
        if (entry is null) return;
        try
        {
            await _client.DeleteHistoryAsync(entry.Id);
            await ReloadHistoryAsync();
            StatusText = Text.Ref("browser.status.history_deleted", entry.Title);
        }
        catch (Exception ex) { StatusText = Text.Ref("browser.status.history_delete_failed", ex.Message); }
    }

    [RelayCommand]
    private async Task ClearHistoryAsync()
    {
        if (!HasHistory || ConfirmClearAsync is not { } confirm) return;
        try
        {
            var review = await _client.ReviewHistoryRemovalAsync();
            if (!BrowserApiRoutes.IsRemovalPlanId(review.PlanId) || review.DataId != HistoryRemovalReview.Target ||
                review.Count <= 0 || review.Proof is not { Length: > 0 and <= 2048 } || review.ExpiresAt <= DateTimeOffset.UtcNow)
                throw new InvalidDataException();
            if (!await confirm(Text.Get("browser.clear_history"), Text.Format("browser.confirm_clear_history", review.Count),
                    Text.Get("browser.clear"))) return;
            if (review.ExpiresAt <= DateTimeOffset.UtcNow) throw new InvalidDataException();
            var expected = new HistoryRemovalReceipt(review.PlanId, review.DataId, review.Count);
            try
            {
                if (await _client.RemoveHistoryAsync(new(review, HistoryRemovalReview.Target)) == expected)
                {
                    await ConfirmHistoryRemovalAsync(expected);
                    return;
                }
            }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or
                OperationCanceledException or TimeoutException or System.Text.Json.JsonException)
            {
                // Only query this plan after an ambiguous response. Never retry a deletion here.
            }
            PendingHistoryRemoval = expected;
            await CheckHistoryRemovalAsync();
        }
        catch (Exception) { StatusText = Text.Ref("browser.status.history_clear_failed"); }
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanCheckHistoryRemoval))]
    private HistoryRemovalReceipt? _pendingHistoryRemoval;
    public bool CanCheckHistoryRemoval => IsHistorySidebar && PendingHistoryRemoval != null;

    [RelayCommand]
    private async Task CheckHistoryRemovalAsync()
    {
        if (PendingHistoryRemoval is not { } expected) return;
        try
        {
            var receipt = await _client.GetHistoryRemovalReceiptAsync(expected.PlanId);
            if (PendingHistoryRemoval != expected) return;
            if (receipt == expected)
            {
                await ConfirmHistoryRemovalAsync(receipt);
                return;
            }
        }
        catch (Exception) { /* The user can check the same receipt after reconnecting. */ }
        if (PendingHistoryRemoval == expected)
            StatusText = Text.Ref("browser.status.history_unconfirmed", expected.PlanId);
    }

    private async Task ConfirmHistoryRemovalAsync(HistoryRemovalReceipt receipt)
    {
        PendingHistoryRemoval = null;
        StatusText = Text.Ref("browser.status.history_cleared", receipt.Removed);
        try { await ReloadHistoryAsync(); }
        catch (Exception ex) { StatusText = Text.Ref("browser.status.sync_failed", ex.Message); }
    }

    // ---- 侧边栏切换 ----

    [RelayCommand]
    private void SwitchToBookmarks()
    {
        ActiveSidebarTab = SidebarTab.Bookmarks;
        IsSidebarVisible = true;
    }

    [RelayCommand]
    private void SwitchToHistory()
    {
        ActiveSidebarTab = SidebarTab.History;
        IsSidebarVisible = true;
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarVisible = !IsSidebarVisible;

    [RelayCommand]
    private async Task OpenSettingsAsync()
        => await (RequestSettingsAsync?.Invoke() ?? Task.CompletedTask);

    [RelayCommand]
    private void Close() => CloseAction?.Invoke();

    public BrowserSettingsViewModel CreateSettingsEditor(Action<bool> close, Func<bool> canManage, CancellationToken closed) =>
        new(_client, _language, HomePage?.AbsoluteUri ?? BrowserSettingsDto.Default.HomePage!, _historyEnabled,
            async () =>
            {
                await ReloadBookmarksAsync();
                if (_currentUri is { } current) await RefreshBookmarkStarAsync(current);
            }, saved =>
        {
            _settingsRevision++;
            ApplySettings(saved);
            StatusText = Text.Ref("browser.settings.saved");
        }, close, canManage, closed);

    // ---- 初始化加载 ----

    /// <summary>登录后由 BrowserApp 调用：加载书签列表 + 最近历史。</summary>
    public async Task LoadAsync()
    {
        IsLoading = true;
        var settingsRevision = _settingsRevision;
        StatusText = Text.Ref("browser.status.syncing");
        try
        {
            await ReloadBookmarksAsync();
            await ReloadHistoryAsync();
            var settings = await _client.GetSettingsAsync();
            if (settingsRevision != _settingsRevision) return;
            ApplySettings(settings);
            StatusText = Text.Ref("browser.status.summary", Bookmarks.Count, History.Count);
        }
        catch (Exception ex) { StatusText = Text.Ref("browser.status.sync_failed", ex.Message); }
        finally { IsLoading = false; }
    }

    private void ApplySettings(BrowserSettingsDto settings)
    {
        HomePage = new Uri(settings.HomePage ?? BrowserSettingsDto.Default.HomePage!);
        LinkOpenTarget = settings.LinkOpenTarget;
        _historyEnabled = settings.HistoryEnabled;
    }

    // Another device may have changed ordering, so restart both cursors. Keep the
    // page, address draft, filter and navigation state independent of this read.
    public async Task RefreshWorkspaceAsync(Func<bool> current, CancellationToken closed)
    {
        if (!current() || closed.IsCancellationRequested) return;
        var settingsRevision = ++_settingsRevision;
        var bookmarks = ++_bookmarkGeneration;
        var history = ++_historyGeneration;
        bool Current() => !closed.IsCancellationRequested && current() && settingsRevision == _settingsRevision;
        try
        {
            var settings = await _client.GetSettingsAsync(closed);
            if (!Current()) return;
            ApplySettings(settings);
            var page = await _client.ListBookmarksAsync(ct: closed);
            if (!Current()) return;
            if (bookmarks == _bookmarkGeneration)
            {
                bookmarks = ++_bookmarkGeneration;
                SetBookmarks(page);
            }
            var recent = await _client.ListHistoryAsync(ct: closed);
            if (!Current()) return;
            if (history == _historyGeneration)
            {
                ++_historyGeneration;
                SetHistory(recent);
            }
            if (bookmarks == _bookmarkGeneration && _currentUri is { } url)
                await RefreshBookmarkStarAsync(url);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (Current()) StatusText = Text.Ref("browser.status.sync_failed", ex.Message);
        }
    }

    /// <summary>记录一次访问到服务端历史（仅 fire-and-forget 调用，错误不抛出）。</summary>
    public void RecordBackgroundVisit(Uri url) => _ = RecordVisitAsync(url);

    private async Task RecordVisitAsync(Uri url)
    {
        if (_historyEnabled != true || SyncAddress(url) is not { } urlStr) return;
        try
        {
            await _client.RecordVisitAsync(urlStr, urlStr);
            // A visit changes ordering; restart the bounded first page rather than using a stale offset.
            await ReloadHistoryAsync();
        }
        catch
        {
            // 历史记录失败不阻塞浏览
        }
    }

    /// <summary>刷新当前 URL 是否已加书签（用于星标 UI）。</summary>
    private static string? SyncAddress(Uri? address) =>
        address is { IsAbsoluteUri: true } && BrowserAddress.CanSync(address.AbsoluteUri)
            ? address.AbsoluteUri : null;

    private async Task RefreshBookmarkStarAsync(Uri url)
    {
        try
        {
            var generation = ++_starGeneration;
            var address = SyncAddress(url);
            var result = address is null ? null : await _client.FindBookmarkAsync(address);
            if (generation != _starGeneration || SyncAddress(_currentUri) != address) return;
            _currentBookmark = result;
            IsCurrentBookmarked = _currentBookmark is not null;
        }
        catch (Exception ex) { StatusText = Text.Ref("browser.status.sync_failed", ex.Message); }
    }

    private async Task ReloadBookmarksAsync()
    {
        var generation = ++_bookmarkGeneration;
        var page = await _client.ListBookmarksAsync();
        if (generation != _bookmarkGeneration) return;
        ++_bookmarkGeneration;
        SetBookmarks(page);
    }

    private void SetBookmarks(IReadOnlyList<BookmarkDto> page)
    {
        Bookmarks.Clear();
        foreach (var item in page) Bookmarks.Add(item);
        _bookmarkOffset = page.Count;
        HasMoreBookmarks = page.Count == BrowserQueryLimits.DefaultPageSize;
    }

    private async Task ReloadHistoryAsync()
    {
        var generation = ++_historyGeneration;
        var page = await _client.ListHistoryAsync();
        if (generation != _historyGeneration) return;
        ++_historyGeneration;
        SetHistory(page);
    }

    private void SetHistory(IReadOnlyList<HistoryEntryDto> page)
    {
        History.Clear();
        foreach (var item in page) History.Add(item);
        _historyOffset = page.Count;
        HasMoreHistory = page.Count == BrowserQueryLimits.DefaultPageSize;
    }

    [RelayCommand]
    private async Task LoadMoreBookmarksAsync()
    {
        if (!HasMoreBookmarks || IsSyncingCollections) return;
        IsSyncingCollections = true;
        try
        {
            var generation = _bookmarkGeneration;
            var page = await _client.ListBookmarksAsync(offset: _bookmarkOffset);
            if (generation != _bookmarkGeneration) return;
            foreach (var item in page)
                if (!Bookmarks.Any(existing => existing.Id == item.Id)) Bookmarks.Add(item);
            _bookmarkOffset += page.Count;
            HasMoreBookmarks = page.Count == BrowserQueryLimits.DefaultPageSize;
        }
        catch (Exception ex) { StatusText = Text.Ref("browser.status.sync_failed", ex.Message); }
        finally { IsSyncingCollections = false; }
    }

    [RelayCommand]
    private async Task LoadMoreHistoryAsync()
    {
        if (!HasMoreHistory || IsSyncingCollections) return;
        IsSyncingCollections = true;
        try
        {
            var generation = _historyGeneration;
            var page = await _client.ListHistoryAsync(offset: _historyOffset);
            if (generation != _historyGeneration) return;
            foreach (var item in page)
                if (!History.Any(existing => existing.Id == item.Id)) History.Add(item);
            _historyOffset += page.Count;
            HasMoreHistory = page.Count == BrowserQueryLimits.DefaultPageSize;
        }
        catch (Exception ex) { StatusText = Text.Ref("browser.status.sync_failed", ex.Message); }
        finally { IsSyncingCollections = false; }
    }

    /// <summary>Try parsing addresses without throwing on user input. Malformed explicit URLs
    /// are rejected; domain names get HTTPS, loopback addresses get HTTP, and words become searches.</summary>
    private static Uri? NormalizeAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        var trimmed = address.Trim();
        var hasExplicitScheme = trimmed.Contains("://", StringComparison.Ordinal);
        var hasWhitespace = trimmed.Any(char.IsWhiteSpace);
        // Test local host:port before absolute parsing, which otherwise treats localhost as a scheme.
        if (!hasExplicitScheme && !hasWhitespace)
        {
            if (Uri.TryCreate("http://" + trimmed, UriKind.Absolute, out var loopback)
                && IsLoopbackAddress(loopback))
                return loopback;
            if (trimmed.StartsWith("localhost:", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith('['))
                return null;
        }
        var firstDot = trimmed.IndexOf('.');
        var firstColon = trimmed.IndexOf(':');
        // A domain:port must not be mistaken for an opaque URI whose scheme is the domain name.
        if (!hasExplicitScheme && !hasWhitespace && firstDot >= 0 && (firstColon < 0 || firstDot < firstColon))
            return Uri.TryCreate("https://" + trimmed, UriKind.Absolute, out var domain) ? domain : null;
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute)
            && Uri.IsWellFormedUriString(trimmed, UriKind.Absolute))
            return absolute;
        // Never prepend a second scheme to a malformed explicit URL.
        if (hasExplicitScheme) return null;
        return Uri.TryCreate("https://www.bing.com/search?q=" + Uri.EscapeDataString(trimmed),
            UriKind.Absolute, out var search) ? search : null;
    }

    private static bool IsLoopbackAddress(Uri uri)
        => uri.IsAbsoluteUri
           && uri.IsLoopback
           && (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
               || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));
}

/// <summary>侧边栏标签页枚举。</summary>
public enum SidebarTab
{
    Bookmarks,
    History,
}
