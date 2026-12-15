using System.Collections.ObjectModel;
using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.App.Git;

public sealed partial class GitClientViewModel
{
    public Action<GitClientViewModel>? ConfigureLogSession { get; set; }
    private int _graphRequestVersion;
    public ObservableCollection<GitGraphCommitDto> GraphCommits { get; } = [];
    public Func<string, Task>? OpenFileHistoryTabAsync { get; set; }
    public Task<IReadOnlyList<GitConsoleEntryDto>> ReadConsoleAsync(long after, CancellationToken ct)
        => SelectedRepository is { } repo ? client.GetConsoleAsync(repo.Id, after, ct) : Task.FromResult<IReadOnlyList<GitConsoleEntryDto>>([]);

    public void CloseLogSession()
    {
        Stop(); CloseInlineDiffCommand.Execute(null); SelectedRepository = null;
    }

    public GitClientViewModel CreateLogSession()
    {
        var session = new GitClientViewModel(client, localize)
        {
            IsStarting = false, IsPickerMode = false, HasLoadedRepositories = true,
            RepositoryPathComparison = RepositoryPathComparison,
            PrepareEditorOperationAsync = PrepareEditorOperationAsync,
            OpenEditorFileAsync = OpenEditorFileAsync, OpenEditorDiffAsync = OpenEditorDiffAsync,
            OpenFileHistoryTabAsync = OpenFileHistoryTabAsync, OpenPatchAsync = OpenPatchAsync,
            ShowCreateBranchDialogAsync = ShowCreateBranchDialogAsync,
            ShowPullDialogAsync = ShowPullDialogAsync, ShowConflictResolutionDialogAsync = ShowConflictResolutionDialogAsync,
            ShowPushRejectedDialogAsync = ShowPushRejectedDialogAsync, ShowConfirmAsync = ShowConfirmAsync,
            ShowMessageAsync = ShowMessageAsync, ShowRenameBranchDialogAsync = ShowRenameBranchDialogAsync,
            ShowMergeDialogAsync = ShowMergeDialogAsync, ShowSetTrackingDialogAsync = ShowSetTrackingDialogAsync,
            ShowResetDialogAsync = ShowResetDialogAsync,
            ShowWorkspaceInputAsync = ShowWorkspaceInputAsync, ShowGitCredentialsDialogAsync = ShowGitCredentialsDialogAsync,
            ShowFileDiffAsync = ShowFileDiffAsync,
        };
        session.SelectedRepository = SelectedRepository;
        session.Status = Status;
        foreach (var branch in Branches) session.Branches.Add(branch);
        foreach (var tag in Tags) session.Tags.Add(tag);
        foreach (var remote in Remotes) session.Remotes.Add(remote);
        session.IsBusy = IsBusy;
        ConfigureLogSession?.Invoke(session);
        session.RefreshEditorLocalization();
        return session;
    }
    public void CopyLogFiltersFrom(GitClientViewModel source)
    {
        _updatingLogFilterOptions = true;
        try
        {
            LogAuthorOptions.Clear(); foreach (var option in source.LogAuthorOptions) LogAuthorOptions.Add(option);
            SelectedLogBranch = source.SelectedLogBranch; SelectedLogAuthor = source.SelectedLogAuthor; SelectedLogDate = source.SelectedLogDate;
            SelectedCommit = source.SelectedCommit;
            CommitSearchText = source.CommitSearchText; BranchSearchText = source.BranchSearchText; LogPathFilter = source.LogPathFilter;
            IsLogCaseSensitive = source.IsLogCaseSensitive; IsLogRegex = source.IsLogRegex;
        }
        finally { _updatingLogFilterOptions = false; }
    }
    private async Task RefreshLogMetadataAsync(string repository)
    {
        var request = Interlocked.Increment(ref _graphRequestVersion);
        var reference = SelectedLogBranch?.Value;
        var graphTask = client.GetGraphAsync(repository, reference);
        var tagsTask = client.ListTagsAsync(repository);
        try { await Task.WhenAll(graphTask, tagsTask); }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException(localize("git.log.metadata_unavailable"), ex);
        }
        if (SelectedRepository?.Id != repository || SelectedLogBranch?.Value != reference || request != Volatile.Read(ref _graphRequestVersion)) return;
        GraphCommits.Clear(); foreach (var item in await graphTask) GraphCommits.Add(item);
        Tags.Clear(); foreach (var item in await tagsTask) Tags.Add(item);
        RebuildLogBranchOptions();
    }
}
