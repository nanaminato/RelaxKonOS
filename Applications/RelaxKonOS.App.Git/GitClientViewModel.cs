using RelaxKonOS.AppSDK;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Git;

public sealed record GitFavoriteInput(string Name, string Path);

public sealed record GitProjectItem(string Id, string Name, string Path, string? CurrentBranch = null,
    GitFavoriteDto? Favorite = null)
{
    public static GitProjectItem FromFavorite(GitFavoriteDto favorite) =>
        new(string.Empty, favorite.DisplayName, favorite.PathHint, Favorite: favorite);
}

public enum GitClientPage { Overview, Workspace, Log, Remotes }

/// <summary>A display/value pair used by the compact history filter controls.</summary>
public sealed record GitLogFilterOption(string Value, string Label);

/// <summary>State and typed operations for the Git RelaxKonOS.Client. Uses DispatcherTimer (10s) for status refresh with Interlocked reentrancy guard.
/// Each window owns its own ViewModel instance — supports multiple projects open simultaneously (MultiWindow instance policy).</summary>
public sealed partial class GitClientViewModel(IServerGit client, Func<string, string> localize) : ObservableObject
{
    public Func<GitProjectItem, Task<bool>>? OpenEditorProjectAsync { get; set; }
    public Func<string, Task>? OpenPlainFolderAsync { get; set; }
    public Func<Task<bool>>? PrepareEditorOperationAsync { get; set; }
    public Func<GitFileChangeDto, Task>? OpenEditorFileAsync { get; set; }
    public Func<GitFileChangeDto, string?, Task>? OpenEditorDiffAsync { get; set; }
    public StringComparison RepositoryPathComparison { get; set; } = StringComparison.Ordinal;
    private bool _preparingEditor;

    private async Task<bool> PrepareEditorAsync()
    {
        if (_preparingEditor) return false;
        _preparingEditor = true;
        try { return await (PrepareEditorOperationAsync?.Invoke() ?? Task.FromResult(true)); }
        finally { _preparingEditor = false; }
    }

    public ObservableCollection<GitProjectItem> Repositories { get; } = [];
    public ObservableCollection<GitBranchDto> Branches { get; } = [];
    public ObservableCollection<GitCommitDto> Commits { get; } = [];
    public ObservableCollection<GitFileChangeDto> StagedFiles { get; } = [];
    public ObservableCollection<GitFileChangeDto> UnstagedFiles { get; } = [];
    public ObservableCollection<GitFileChangeDto> UntrackedFiles { get; } = [];
    public ObservableCollection<GitFileChangeDto> ConflictFiles { get; } = [];
    public ObservableCollection<GitRemoteDto> Remotes { get; } = [];
    public ObservableCollection<GitEditorChangeItem> EditorStagedFiles { get; } = [];
    public ObservableCollection<GitEditorChangeItem> EditorUnstagedFiles { get; } = [];
    public ObservableCollection<GitEditorChangeItem> EditorUntrackedFiles { get; } = [];
    public ObservableCollection<GitEditorChangeItem> EditorConflictFiles { get; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCleanWorkingTree))]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(CommitAndPushCommand))]
    private string? _changesReadError;
    public bool ShowCleanWorkingTree => Status is not null && ChangesReadError is null && !HasEditorChanges;
    public bool HasEditorChanges => EditorStagedFiles.Count + EditorUnstagedFiles.Count + EditorUntrackedFiles.Count + EditorConflictFiles.Count > 0;
    public ObservableCollection<GitFileChangeDto> CommitChangedFiles { get; } = [];
    public ObservableCollection<GitLogFilterOption> LogBranchOptions { get; } = [];
    public ObservableCollection<GitLogFilterOption> LogAuthorOptions { get; } = [];
    public ObservableCollection<GitLogFilterOption> LogDateOptions { get; } =
        [.. new[] { "all", "today", "week", "month" }
            .Select(range => new GitLogFilterOption(range, localize($"git.editor.date_{range}")))];

    /// <summary>Files shown in the Changes list (union of unstaged + untracked, excluding .gitignored).</summary>
    public ObservableCollection<GitFileChangeItem> Changes { get; } = [];

    /// <summary>Tracked files with modifications (already in version control).</summary>
    public ObservableCollection<GitFileChangeItem> TrackedChanges { get; } = [];

    /// <summary>Untracked files (new, not yet in version control).</summary>
    public ObservableCollection<GitFileChangeItem> UntrackedChanges { get; } = [];

    /// <summary>Number of selected files for commit.</summary>
    public int SelectedCount => Changes.Count(c => c.IsSelected);
    public string SelectedCountLabel => FormatLabel("git.workspace.file_count_format", SelectedCount);

    private void NotifySelectedCountChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedCountLabel));
        CommitCommand.NotifyCanExecuteChanged();
        CommitAndPushCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Gets the selected file paths for commit.</summary>
    public IReadOnlyList<string> SelectedFilePaths => Changes.Where(c => c.IsSelected).Select(c => c.Path).ToArray();

    // These commands share CanManage.  Notify them when a project is opened from
    // the picker (including a recent/history entry), otherwise their initial
    // disabled state is retained by Avalonia.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanManage), nameof(CanOpenProject))]
    [NotifyCanExecuteChangedFor(nameof(ApplyPatchFileCommand), nameof(CheckoutReferenceCommand), nameof(OpenWorktreeCommand), nameof(NewTagCommand), nameof(RebaseOntoCommand), nameof(MergeIntoHeadCommand), nameof(ResetHeadCommand), nameof(NewWorktreeCommand), nameof(RemoveWorktreeCommand), nameof(SaveStashCommand), nameof(ApplyStashCommand), nameof(PopStashCommand), nameof(DropStashCommand), nameof(ExportWorkingPatchCommand), nameof(CloneRepositoryCommand), nameof(NewProjectCommand), nameof(OpenProjectCommand), nameof(OpenFolderCommand), nameof(AddFavoriteCommand), nameof(RemoveFavoriteCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshRemotesCommand), nameof(AddRemoteCommand), nameof(EditRemoteCommand),
        nameof(RemoveRemoteCommand), nameof(FetchSelectedRemoteCommand))]
    [NotifyCanExecuteChangedFor(nameof(PullCommand), nameof(PushCommand), nameof(FetchCommand), nameof(RefreshCommand), nameof(ApplyLogFiltersCommand))]
    [NotifyCanExecuteChangedFor(nameof(CheckoutAndUpdateBranchCommand), nameof(CheckoutBranchCommand), nameof(CheckoutCommand), nameof(CheckoutCommitCommand), nameof(CherryPickCommitCommand), nameof(CommitAndPushCommand))]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(CompareBranchCommand), nameof(CreateBranchCommand), nameof(CreateBranchFromHereCommand), nameof(DeleteBranchCommand), nameof(DeleteBranchContextCommand))]
    [NotifyCanExecuteChangedFor(nameof(FetchBranchCommand), nameof(MergeBranchCommand), nameof(PullBranchCommand), nameof(PushAllBeforeCommand), nameof(PushBranchCommand), nameof(RebaseBranchCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshChangesCommand), nameof(RenameBranchCommand), nameof(ResetToCommitCommand), nameof(RevertCommand), nameof(RevertFileChangeCommand))]
    [NotifyCanExecuteChangedFor(nameof(SetUpstreamBranchCommand), nameof(StageFileContextCommand), nameof(UndoCommitCommand), nameof(UnstageFileCommand))]
    private GitProjectItem? _selectedRepository;
    [ObservableProperty] private GitClientPage _activePage = GitClientPage.Overview;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpstream), nameof(HasRepositoryStatus))]
    private GitStatusDto? _status;
    public bool HasRepositoryStatus => Status is not null;
    [ObservableProperty] private GitBranchDto? _selectedBranch;
    [ObservableProperty] private GitCommitDto? _selectedCommit;
    [ObservableProperty] private GitFileChangeDto? _selectedFile;
    [ObservableProperty] private GitDiffDto? _fileDiff;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FetchSelectedRemoteCommand))]
    private GitRemoteDto? _selectedRemote;
    private string _literalStatus = string.Empty;
    private (string Key, object?[] Arguments)? _localizedStatus;

    public string StatusText
    {
        get => _localizedStatus is { } status ? FormatLabel(status.Key, status.Arguments) : _literalStatus;
        set
        {
            _localizedStatus = null;
            _literalStatus = value;
            OnPropertyChanged();
        }
    }

    private void SetStatus(string key, params object?[] arguments)
    {
        _localizedStatus = (key, arguments);
        OnPropertyChanged(nameof(StatusText));
    }

    internal string FormatLabel(string key, params object?[] arguments) => arguments.Length == 0
        ? localize(key)
        : string.Format(CultureInfo.CurrentCulture, localize(key), arguments);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanManage), nameof(CanOpenProject))]
    [NotifyCanExecuteChangedFor(nameof(ApplyPatchFileCommand), nameof(CheckoutReferenceCommand), nameof(OpenWorktreeCommand), nameof(NewTagCommand), nameof(RebaseOntoCommand), nameof(MergeIntoHeadCommand), nameof(ResetHeadCommand), nameof(NewWorktreeCommand), nameof(RemoveWorktreeCommand), nameof(SaveStashCommand), nameof(ApplyStashCommand), nameof(PopStashCommand), nameof(DropStashCommand), nameof(ExportWorkingPatchCommand), nameof(CloneRepositoryCommand), nameof(NewProjectCommand), nameof(OpenProjectCommand), nameof(OpenFolderCommand), nameof(AddFavoriteCommand), nameof(RemoveFavoriteCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshRemotesCommand), nameof(AddRemoteCommand), nameof(EditRemoteCommand),
        nameof(RemoveRemoteCommand), nameof(FetchSelectedRemoteCommand))]
    [NotifyCanExecuteChangedFor(nameof(PullCommand), nameof(PushCommand), nameof(FetchCommand), nameof(RefreshCommand), nameof(ApplyLogFiltersCommand))]
    [NotifyCanExecuteChangedFor(nameof(CheckoutAndUpdateBranchCommand), nameof(CheckoutBranchCommand), nameof(CheckoutCommand), nameof(CheckoutCommitCommand), nameof(CherryPickCommitCommand), nameof(CommitAndPushCommand))]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(CompareBranchCommand), nameof(CreateBranchCommand), nameof(CreateBranchFromHereCommand), nameof(DeleteBranchCommand), nameof(DeleteBranchContextCommand))]
    [NotifyCanExecuteChangedFor(nameof(FetchBranchCommand), nameof(MergeBranchCommand), nameof(PullBranchCommand), nameof(PushAllBeforeCommand), nameof(PushBranchCommand), nameof(RebaseBranchCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshChangesCommand), nameof(RenameBranchCommand), nameof(ResetToCommitCommand), nameof(RevertCommand), nameof(RevertFileChangeCommand))]
    [NotifyCanExecuteChangedFor(nameof(SetUpstreamBranchCommand), nameof(StageFileContextCommand), nameof(UndoCommitCommand), nameof(UnstageFileCommand))]
    private bool _isBusy;
    [ObservableProperty] private bool _isAutoRefresh = true;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(CommitAndPushCommand))]
    private string _commitMessage = string.Empty;
    [ObservableProperty] private bool _amendCommit;
    [ObservableProperty] private bool _hasConflicts;
    [ObservableProperty] private GitCommitDetailDto? _commitDetail;
    [ObservableProperty] private string _branchSearchText = string.Empty;
    [ObservableProperty] private string _commitSearchText = string.Empty;
    [ObservableProperty] private GitFileChangeDto? _selectedCommitFile;
    [ObservableProperty] private GitLogFilterOption? _selectedLogBranch;
    [ObservableProperty] private GitLogFilterOption? _selectedLogAuthor;
    [ObservableProperty] private GitLogFilterOption? _selectedLogDate;
    [ObservableProperty] private string _logPathFilter = string.Empty;
    [ObservableProperty] private bool _isLogCaseSensitive;
    [ObservableProperty] private bool _isLogRegex;

    // ── Push dialog state ──
    public ObservableCollection<GitCommitDto> PushCommits { get; } = [];
    public ObservableCollection<GitFileChangeDto> PushChangedFiles { get; } = [];
    public ObservableCollection<PushFileTreeNode> PushFileTree { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PushSelectedCommitLabel))]
    private GitCommitDto? _pushSelectedCommit;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanConfirmPush))] private string _pushSelectedRemote = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanConfirmPush))] private string _pushSelectedBranch = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanConfirmPush))] private string _pushLocalBranchName = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanConfirmPush))] private bool _pushIsLoading;
    [ObservableProperty] private string _pushStatusMessage = string.Empty;

    private int _pushSelectionVersion;

    /// <summary>Whether the preview is focused on a concrete commit rather than the aggregate "all commits" item.</summary>
    public bool PushHasSelectedCommit => PushSelectedCommit is not null;

    public string PushSelectedCommitLabel => PushSelectedCommit is { } commit
        ? $"{commit.ShortSha} {(string.IsNullOrWhiteSpace(commit.Author) ? "unknown" : commit.Author)}"
            + (string.IsNullOrWhiteSpace(commit.AuthorDate) ? string.Empty : $", {commit.AuthorDate}")
        : string.Empty;
    public bool PushAllCommitsActive => !PushHasSelectedCommit;
    public string PushBranchLineText => string.IsNullOrWhiteSpace(PushSelectedRemote) || string.IsNullOrWhiteSpace(PushSelectedBranch)
        ? string.Empty
        : FormatLabel("git.dialog.push.branch_line_format", PushLocalBranchName, PushSelectedRemote, PushSelectedBranch);
    public int PushFileCount => PushChangedFiles.Count;
    /// <summary>Ahead total reported by the server; the materialized <see cref="PushCommits"/> list is capped.</summary>
    public int PushCommitCount => _pushAheadCount;
    public string PushCommitCountLabel => FormatLabel("git.dialog.push.n_commits_format", PushCommitCount);
    public string PushScopeLabel => PushCommitCount > PushCommits.Count
        ? FormatLabel("git.dialog.push.preview_scope", PushCommits.Count, PushCommitCount)
        : localize("git.dialog.push.all_commits");
    public string PushFileCountLabel => FormatLabel("git.dialog.push.n_files_format", PushFileCount);
    public bool PushHasCommits => PushCommits.Count > 0;

    // ── 项目选择器状态：IsPickerMode=true 时显示项目选择视图而非工作区 ──
    [ObservableProperty] private bool _isPickerMode = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoadingProjects))]
    private bool _isStarting = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoadingProjects))]
    private bool _isLoadingRepositories;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PickerProjects), nameof(ShowEmptyProjects), nameof(ShowNoProjectMatches))]
    private bool _hasLoadedRepositories;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PickerProjects), nameof(ShowNoProjectMatches))]
    private string? _projectSearch;
    public IReadOnlyList<GitProjectItem> PickerProjects => ProjectSearch?.Trim() is { Length: > 0 } query
        ? Repositories.Where(repo => repo.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || repo.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray()
        : Repositories;
    public bool ShowEmptyProjects => HasLoadedRepositories && Repositories.Count == 0;
    public bool ShowNoProjectMatches => HasLoadedRepositories && Repositories.Count > 0 && PickerProjects.Count == 0;
    [ObservableProperty] private string? _repositoryLoadError;
    public bool IsLoadingProjects => IsStarting || IsLoadingRepositories;

    [ObservableProperty] private string _probeHint = string.Empty;
    [ObservableProperty] private bool _isProbing;

    // ── Host Git engine status & install flow (like DockerManagerViewModel) ──
    [ObservableProperty] private bool _isGitAvailable = true;
    [ObservableProperty] private bool _isGitInstallRequired;
    [ObservableProperty] private string _engineVersion = "—";
    [ObservableProperty] private string _enginePath = "—";
    [ObservableProperty] private string _problemCode = string.Empty;

    private DispatcherTimer? _timer;
    private DispatcherTimer? _logFilterTimer;
    private int _refreshing;
    private int _logFilterRequestVersion;
    private bool _updatingLogFilterOptions;

    /// <summary>Shows the new-branch dialog.  The optional source drives the dialog
    /// title and default name when the action originates from a branch context menu.</summary>
    public Func<GitBranchDto?, Task<GitBranchCreateRequest?>>? ShowCreateBranchDialogAsync { get; set; }
    public Func<GitBranchDto?, Task<GitPullRequest?>>? ShowPullDialogAsync { get; set; }
    /// <summary>Opens the modal resolver when an operation leaves the repository conflicted.</summary>
    public Func<ManagedWindow?, Task>? ShowConflictResolutionDialogAsync { get; set; }
    /// <summary>Offers merge/rebase integration when a push is rejected because the remote advanced.</summary>
    public Func<ManagedWindow?, Task<GitPullRequest?>>? ShowPushRejectedDialogAsync { get; set; }
    public Func<Task<GitFavoriteInput?>>? ShowFavoriteDialogAsync { get; set; }
    public Func<string, Task<bool>>? ShowConfirmAsync { get; set; }
    /// <summary>Assigned by the app shell so operations can surface an unavailable engine immediately.</summary>
    public Func<Task>? ShowGitUnavailableAsync { get; set; }

    /// <summary>Remote folder picker — opens an Explorer-like dialog and returns the selected server-side path, or null on cancel.</summary>
    public Func<Task<string?>>? ShowRemotePathPickerAsync { get; set; }
    /// <summary>Confirms with the user whether to initialize a Git repository at the supplied path.</summary>
    public Func<string, Task<bool>>? ShowInitConfirmAsync { get; set; }
    /// <summary>Prompts the user for new remote name + fetch URL (+ optional push URL).</summary>
    public Func<GitRemoteDto?, Task<GitRemoteRequest?>>? ShowRemoteDialogAsync { get; set; }
    /// <summary>Prompts the user for a new branch name when renaming. Returns null if user cancels.</summary>
    public Func<GitBranchDto, Task<string?>>? ShowRenameBranchDialogAsync { get; set; }
    /// <summary>Prompts the user for merge strategy (merge/no-ff/ff-only/squash) + optional message.
    /// The <paramref name="sourceBranch"/> argument is pre-filled so the dialog can show context.
    /// Returns null if user cancels.</summary>
    public Func<GitBranchDto, Task<GitMergeRequest?>>? ShowMergeDialogAsync { get; set; }
    /// <summary>Prompts the user for an upstream (remote/branch) to track, or choose "Unset" / auto <c>origin/{branch}</c>.
    /// Returns null if user cancels.</summary>
    public Func<GitBranchDto, Task<GitBranchTrackingRequest?>>? ShowSetTrackingDialogAsync { get; set; }
    /// <summary>Displays a modal message box with a single OK button. Used for error/validation
    /// reminders that must grab the user's attention (rather than being silently tucked into StatusText).</summary>
    public Func<string, Task>? ShowMessageAsync { get; set; }
    /// <summary>Provided by the window to surface unavailable privileged operations prominently.</summary>
    public Func<string?, Task>? ShowPrivilegedHelperUnavailableAsync { get; set; }

    /// <summary>Shows the push preview dialog with commit list and file changes.
    /// Returns true if user confirms push, false if cancelled.</summary>
    public Func<Task<bool>>? ShowPushDialogAsync { get; set; }

    /// <summary>Shows a read-only native diff viewer for a single changed file.</summary>
    public Func<ManagedWindow?, GitDiffDto, Task>? ShowFileDiffAsync { get; set; }

    /// <summary>Shows the remote/branch picker dialog for push target selection.
    /// Input: owner window (for correct Z-order), current remote name (may be null), current branch name.
    /// Returns: (remoteName, branchName) tuple or null on cancel.</summary>
    public Func<ManagedWindow?, string?, string?, Task<(string Remote, string Branch)?>>? ShowRemoteBranchPickerDialogAsync { get; set; }

    /// <summary>Shows the credential prompt as a child of the push preview dialog. Returned credentials
    /// are used only by the retry request and are never retained by this view model.</summary>
    public Func<ManagedWindow?, string?, Task<GitCredentialRequest?>>? ShowGitCredentialsDialogAsync { get; set; }

    public bool HasUpstream => !string.IsNullOrWhiteSpace(Status?.Upstream);
    public bool CanManage => SelectedRepository is not null && !IsBusy;
    public bool CanOpenProject => !IsBusy;

    public async Task StartAsync()
    {
        IsStarting = true;
        try
        {
            SelectedLogDate ??= LogDateOptions[0];
            Log("StartAsync 开始");
            await RefreshEngineStatusAsync();
            Log($"引擎状态: IsAvailable={IsGitAvailable} Version={EngineVersion} Problem={ProblemCode}");
            if (!IsGitAvailable)
            {
                IsGitInstallRequired = IsInstallRequired(IsGitAvailable, ProblemCode);
                SetStatus("git.vm.git_unavailable");
                if (ShowGitUnavailableAsync is not null)
                    await ShowGitUnavailableAsync();
                if (!IsGitAvailable) return; // still unavailable after dialog → stop further init
            }

            await RefreshRepositoriesAsync();
            Log($"项目列表: Repositories.Count={Repositories.Count} IsPickerMode={IsPickerMode}");
            if (RepositoryLoadError is null)
                SetStatus(IsPickerMode
                    ? Repositories.Count > 0 ? "git.status.select_project" : "git.status.click_open_folder"
                    : "git.status.ready");

            if (!IsPickerMode && IsAutoRefresh)
                StartStatusTimer();
        }
        finally { IsStarting = false; }
    }

    public void Stop()
    {
        _timer?.Stop();
        _timer = null;
        _logFilterTimer?.Stop();
        _logFilterTimer = null;
    }

    private void StartStatusTimer()
    {
        _timer?.Stop();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _timer.Tick += async (_, _) => await RefreshStatusAsync();
        _timer.Start();
    }

    /// <summary>Reloads the current user’s favorites (project picker source) without leaving picker mode.</summary>
    [RelayCommand]
    public async Task RefreshRepositoriesAsync()
    {
        if (IsLoadingRepositories) return;
        IsLoadingRepositories = true;
        HasLoadedRepositories = false;
        RepositoryLoadError = null;
        Log("RefreshRepositoriesAsync 开始调用 client.ListFavoritesAsync …");
        try
        {
            var repos = await client.ListFavoritesAsync();
            Repositories.Clear();
            foreach (var favorite in repos) Repositories.Add(GitProjectItem.FromFavorite(favorite));
            HasLoadedRepositories = true;
            Log($"RefreshRepositoriesAsync 完成，项目数={Repositories.Count}");
        }
        catch (Exception ex)
        {
            RepositoryLoadError = FormatLabel("git.vm.load_repositories_failed_format", ex.Message);
            SetStatus("git.vm.load_repositories_failed_format", ex.Message);
            Log($"RefreshRepositoriesAsync 异常：{ex.GetType().Name} {ex.Message}\n{ex.StackTrace}");
        }
        finally { IsLoadingRepositories = false; }
    }

    private async Task RefreshAllAsync()
    {
        if (SelectedRepository is null) { Log("RefreshAllAsync: SelectedRepository=null → 跳过"); return; }
        var repository = SelectedRepository;
        while (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0)
        {
            await Task.Delay(20);
            if (SelectedRepository?.Id != repository.Id) return;
        }
        try
        {
            Log("RefreshAllAsync: 并行请求 GetStatus / ListBranches / GetLog(100) …");
            var statusTask = client.GetStatusAsync(repository.Id);
            var branchesTask = client.ListBranchesAsync(repository.Id);
            var logTask = client.GetLogAsync(repository.Id, limit: 100, query: BuildLogQuery());

            await Task.WhenAll(statusTask, branchesTask, logTask);
            if (SelectedRepository?.Id != repository.Id) return;
            Status = await statusTask;
            var branches = await branchesTask;
            var commits = await logTask;
            Log($"收到数据: Status.Branch={Status?.Branch ?? "(null)"} Branches={branches.Count} Commits={commits.Count}");

            ReplaceBranches(branches);

            ReplaceCommits(commits);
            RebuildLogBranchOptions();

            StagedFiles.Clear();
            UnstagedFiles.Clear();
            UntrackedFiles.Clear();
            ConflictFiles.Clear();

            if (Status is not null)
            {
                foreach (var f in Status.Staged) StagedFiles.Add(f);
                foreach (var f in Status.Unstaged) UnstagedFiles.Add(f);
                foreach (var f in Status.Untracked) UntrackedFiles.Add(f);
                foreach (var f in Status.Conflicts) ConflictFiles.Add(f);
                if (ConflictFiles.Count > 0) HasConflicts = true;
                Log($"文件变更计数: Staged={StagedFiles.Count} Unstaged={UnstagedFiles.Count} " +
                    $"Untracked={UntrackedFiles.Count} Conflicts={ConflictFiles.Count}");
            }
            else
            {
                Log("⚠ Status 返回为 null — 工作区变更与分支信息无法呈现");
            }

            await RefreshLogMetadataAsync(repository.Id);
            await RefreshConflictStateAsync();
            if (!ReferenceEquals(SelectedRepository, repository)) return;
            ChangesReadError = null;
            RebuildChangesList();
            SetStatus("git.status.ready_branch_format", Status?.Branch ?? localize("git.status.unknown_branch"));
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(SelectedRepository, repository)) return;
            ChangesReadError = FormatLabel("git.vm.refresh_failed_format", ex.Message);
            SetStatus("git.vm.refresh_failed_format", ex.Message);
            Log($"RefreshAllAsync 异常：{ex.GetType().Name} {ex.Message}\n{ex.StackTrace}");
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    private async Task RefreshStatusAsync(bool report = false)
    {
        if (SelectedRepository is null || IsBusy) return;
        if (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0) return;
        var repository = SelectedRepository;
        try
        {
            var status = await client.GetStatusAsync(repository.Id);
            if (!ReferenceEquals(SelectedRepository, repository)) return;
            Status = status;
            StagedFiles.Clear();
            UnstagedFiles.Clear();
            UntrackedFiles.Clear();
            ConflictFiles.Clear();
            if (Status is not null)
            {
                foreach (var f in Status.Staged) StagedFiles.Add(f);
                foreach (var f in Status.Unstaged) UnstagedFiles.Add(f);
                foreach (var f in Status.Untracked) UntrackedFiles.Add(f);
                foreach (var f in Status.Conflicts) ConflictFiles.Add(f);
                if (ConflictFiles.Count > 0) HasConflicts = true;
            }
            await RefreshConflictStateAsync();
            if (!ReferenceEquals(SelectedRepository, repository)) return;
            ChangesReadError = null;
            RebuildChangesList();
            if (report) SetStatus("git.status.refreshed_changes", Changes.Count);
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(SelectedRepository, repository)) return;
            ChangesReadError = FormatLabel("git.vm.refresh_failed_format", ex.Message);
            if (report) SetStatus("git.vm.refresh_failed_format", ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    [RelayCommand]
    private async Task RefreshEngineStatusAsync()
    {
        try
        {
            var status = await client.GetEngineStatusAsync();
            IsGitAvailable = status.IsAvailable;
            ProblemCode = status.ProblemCode ?? string.Empty;
            EngineVersion = string.IsNullOrWhiteSpace(status.Version) ? "—" : status.Version;
            EnginePath = string.IsNullOrWhiteSpace(status.ExecutablePath) ? "—" : status.ExecutablePath;
            IsGitInstallRequired = IsInstallRequired(IsGitAvailable, ProblemCode);
            }
        catch (Exception ex)
        {
            IsGitAvailable = false;
            ProblemCode = "error";
            EngineVersion = "—";
            EnginePath = "—";
            IsGitInstallRequired = false;
            SetStatus("git.vm.engine_check_failed_format", ex.Message);
        }
    }



    private static bool IsInstallRequired(bool isAvailable, string problemCode)
    {
        if (isAvailable) return false;
        return string.Equals(problemCode, "not_installed", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task RefreshAsync()
    {
        await RefreshAllAsync();
    }

    /// <summary>Writes [TRACE] logs to the Debug Output window only — does not touch user-facing StatusText.
    /// Use SetStatus for messages that follow display-language changes.</summary>
    private void Log(string message)
    {
        System.Diagnostics.Debug.WriteLine($"[TRACE] {message}");
    }

    private long _detailRequest;
    [ObservableProperty] private bool _isLoadingCommit;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommitDetailError))]
    private string? _detailFailure;
    public string? CommitDetailError => DetailFailure is null ? null : FormatLabel("git.vm.load_commit_detail_failed_format", DetailFailure);

    [RelayCommand]
    private Task RetryCommitDetailAsync() => LoadCommitDetailAsync(SelectedCommit);

    private async Task LoadCommitDetailAsync(GitCommitDto? commit)
    {
        var request = ++_detailRequest;
        SelectedCommitFile = null;
        CommitChangedFiles.Clear();
        CommitDetail = null;
        DetailFailure = null;
        IsLoadingCommit = false;
        if (commit is null || SelectedRepository is not { } repo) return;
        IsLoadingCommit = true;
        bool Current() => request == _detailRequest && ReferenceEquals(SelectedRepository, repo) && SelectedCommit?.Sha == commit.Sha;
        try
        {
            var detail = await client.GetCommitDetailAsync(repo.Id, commit.Sha);
            if (!Current()) return;
            CommitDetail = detail;
            foreach (var file in detail.ChangedFiles) CommitChangedFiles.Add(file);
        }
        catch (Exception ex)
        {
            if (Current()) DetailFailure = ex.Message;
        }
        finally { if (Current()) IsLoadingCommit = false; }
    }

}
