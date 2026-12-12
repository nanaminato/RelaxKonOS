using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Git;

public sealed partial class GitClientViewModel
{
    public System.Collections.ObjectModel.ObservableCollection<GitConflictBlock> ConflictBlocks { get; } = [];
    [ObservableProperty] private GitConflictBlock? _selectedConflictBlock;
    private readonly Dictionary<(string Repo, string Path), (GitConflictFileDto Detail, string Text)> _conflictDrafts = [];
    private string? _conflictDetailRepository;
    private Task _pendingConflictRead = Task.CompletedTask;
    [ObservableProperty] private string _conflictError = "";
    [ObservableProperty] private bool _readingConflict;
    public bool CanSelectConflict => !ConflictBusy && !IsBusy;
    public bool CanReloadConflict => SelectedConflictPath is not null && CanSelectConflict && !ReadingConflict;
    public bool HasConflictMarkers { get; private set; }
    public bool CanSaveConflict => CanEditConflict && !HasConflictMarkers;
    public bool CanApplyBlock => CanEditConflict && SelectedConflictBlock is not null;
    public bool ShowConflictPage => HasConflicts || ConflictOperation is not null;

    /// <summary>
    /// Keeps conflict handling in a modal workflow.  The command that detected the conflict is
    /// otherwise still busy, which would disable the resolver's own save/continue controls.
    /// </summary>
    private async Task PresentConflictResolutionAsync(ManagedWindow? owner = null)
    {
        if (ShowConflictResolutionDialogAsync is null || (!HasConflicts && ConflictOperation is null)) return;
        var restoreBusy = IsBusy;
        IsBusy = false;
        try { await ShowConflictResolutionDialogAsync(owner); }
        finally { if (restoreBusy) IsBusy = true; }
    }

    private bool CanOpenConflictResolution() => (HasConflicts || ConflictOperation is not null) && !ConflictBusy;

    [RelayCommand(CanExecute = nameof(CanOpenConflictResolution))]
    private Task OpenConflictResolutionAsync() => PresentConflictResolutionAsync();
    partial void OnConflictResultChanged(string value)
    {
        HasConflictMarkers = value.Split('\n').Any(line => line.StartsWith("<<<<<<<", StringComparison.Ordinal)
            || line.StartsWith("=======", StringComparison.Ordinal) || line.StartsWith(">>>>>>>", StringComparison.Ordinal)
            || line.StartsWith("|||||||", StringComparison.Ordinal));
        OnPropertyChanged(nameof(HasConflictMarkers));
        SaveConflictCommand.NotifyCanExecuteChanged();
        var index = SelectedConflictBlock is null ? 0 : ConflictBlocks.IndexOf(SelectedConflictBlock);
        ConflictBlocks.Clear();
        foreach (var block in GitConflictBlock.Parse(value)) ConflictBlocks.Add(block);
        SelectedConflictBlock = ConflictBlocks.ElementAtOrDefault(Math.Clamp(index, 0, Math.Max(0, ConflictBlocks.Count - 1)));
    }
    partial void OnSelectedConflictBlockChanged(GitConflictBlock? value) => ApplyConflictBlockCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanApplyBlock))]
    private void ApplyConflictBlock(string choice)
    {
        var block = SelectedConflictBlock;
        if (!CanApplyBlock || block is null || !ConflictBlocks.Contains(block)) return;
        var replacement = choice switch { "ours" => block.Ours, "theirs" => block.Theirs, "both" => block.Ours + block.Theirs, _ => null };
        if (replacement is not null) ConflictResult = ConflictResult.Remove(block.Start, block.Length).Insert(block.Start, replacement);
    }
    public System.Collections.ObjectModel.ObservableCollection<string> ConflictPaths { get; } = [];
    [ObservableProperty] private string? _selectedConflictPath;
    [ObservableProperty] private GitConflictFileDto? _conflictDetail;
    [ObservableProperty] private string _conflictResult = "";
    [ObservableProperty] private string? _conflictOperation;
    [ObservableProperty] private bool _conflictBusy;
    public bool CanEditConflict => CanResolveConflict && ConflictDetail?.CanEdit == true;
    public bool CanResolveConflict => CanReloadConflict && ConflictDetail is { } detail &&
        SelectedRepository?.Id == _conflictDetailRepository && detail.Path == SelectedConflictPath && ConflictPaths.Contains(detail.Path);
    public bool CanContinueConflict => ConflictOperation is not null && ConflictPaths.Count == 0 && !ConflictBusy && !IsBusy;
    public bool CanAbortConflict => ConflictOperation is not null && !ConflictBusy && !IsBusy;
    public bool IsRebaseConflict => ConflictOperation == "rebase";
    public string ConflictOperationLabel => ConflictOperation is null ? localize("git.conflicts.no_operation") :
        FormatLabel("git.conflicts.operation", ConflictOperation);
    private int _conflictLoad;

    partial void OnReadingConflictChanged(bool value) => UpdateConflictCommands();
    partial void OnConflictBusyChanged(bool value) => UpdateConflictCommands();
    partial void OnIsBusyChanged(bool value) => UpdateConflictCommands();
    partial void OnConflictDetailChanged(GitConflictFileDto? value) => UpdateConflictCommands();
    partial void OnConflictOperationChanged(string? value)
    {
        OnPropertyChanged(nameof(ConflictOperationLabel));
        OnPropertyChanged(nameof(IsRebaseConflict));
        UpdateConflictCommands();
    }
    private void UpdateConflictCommands()
    {
        OnPropertyChanged(nameof(CanEditConflict));
        OnPropertyChanged(nameof(CanSelectConflict));
        ReloadConflictCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowConflictPage));
        ApplyConflictBlockCommand.NotifyCanExecuteChanged();
        ResolveConflictCommand.NotifyCanExecuteChanged();
        SaveConflictCommand.NotifyCanExecuteChanged();
        ContinueConflictCommand.NotifyCanExecuteChanged();
        AbortConflictCommand.NotifyCanExecuteChanged();
        OpenConflictResolutionCommand.NotifyCanExecuteChanged();
    }
    partial void OnSelectedConflictPathChanged(string? value)
    {
        if (ConflictDetail is { } previous && _conflictDetailRepository is { } repo)
        {
            if (ConflictResult != (previous.Result ?? ""))
                _conflictDrafts[(repo, previous.Path)] = (previous, ConflictResult);
            else
                _conflictDrafts.Remove((repo, previous.Path));
        }
        ConflictDetail = null;
        ConflictResult = "";
        _pendingConflictRead = LoadConflictAsync(value);
    }

    private async Task LoadConflictAsync(string? path, bool reload = false)
    {
        var generation = ++_conflictLoad;
        var repo = SelectedRepository;
        ConflictError = "";
        ReadingConflict = false;
        UpdateConflictCommands();
        if (repo is null || path is null) return;
        if (!reload && _conflictDrafts.TryGetValue((repo.Id, path), out var draft))
        {
            _conflictDetailRepository = repo.Id;
            ConflictDetail = draft.Detail;
            ConflictResult = draft.Text;
            return;
        }
        ReadingConflict = true;
        try
        {
            var detail = await client.GetConflictAsync(repo.Id, path);
            if (generation != _conflictLoad || !ReferenceEquals(repo, SelectedRepository)) return;
            _conflictDrafts.Remove((repo.Id, path));
            _conflictDetailRepository = repo.Id;
            ConflictDetail = detail;
            ConflictResult = detail.Result ?? "";
        }
        catch (Exception ex)
        {
            if (generation == _conflictLoad) ConflictError = ex.Message;
        }
        finally { if (generation == _conflictLoad) ReadingConflict = false; }
    }

    private async Task RefreshConflictStateAsync()
    {
        if (SelectedRepository is not { } repo) return;
        var state = await client.GetConflictStateAsync(repo.Id);
        if (!ReferenceEquals(repo, SelectedRepository)) return;
        HasConflicts = state.Paths.Count > 0;
        ConflictOperation = state.Operation;
        if (!ConflictPaths.SequenceEqual(state.Paths))
        {
            var selected = SelectedConflictPath;
            ConflictPaths.Clear();
            foreach (var path in state.Paths) ConflictPaths.Add(path);
            SelectedConflictPath = selected is not null && state.Paths.Contains(selected) ? selected : state.Paths.FirstOrDefault();
        }
        foreach (var key in _conflictDrafts.Keys.Where(k => k.Repo == repo.Id && !state.Paths.Contains(k.Path)).ToArray())
            _conflictDrafts.Remove(key);
        UpdateConflictCommands();
        if (SelectedConflictPath is not null && ConflictDetail is null && !ReadingConflict && ConflictError.Length == 0)
            _pendingConflictRead = LoadConflictAsync(SelectedConflictPath);
        await _pendingConflictRead;
    }

    [RelayCommand(CanExecute = nameof(CanReloadConflict))]
    private async Task ReloadConflictAsync()
    {
        if (!CanReloadConflict) return;
        var generation = _conflictLoad;
        ConflictBusy = true;
        try
        {
            if (ConflictDetail is not null && ConflictResult != (ConflictDetail.Result ?? "") &&
                (ShowConfirmAsync is null || !await ShowConfirmAsync(localize("git.conflicts.discard")))) return;
            if (generation == _conflictLoad && !IsBusy)
                await LoadConflictAsync(SelectedConflictPath, reload: true);
        }
        finally { ConflictBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanSaveConflict))]
    private Task SaveConflictAsync() => ResolveConflictAsync("edited");

    [RelayCommand(CanExecute = nameof(CanResolveConflict))]
    private async Task ResolveConflictAsync(string choice)
    {
        if (!CanResolveConflict || ConflictDetail is not { } detail || SelectedRepository is not { } repo ||
            choice is not ("ours" or "theirs" or "delete" or "edited") || choice == "edited" && !CanSaveConflict) return;
        var generation = _conflictLoad;
        var text = ConflictResult;
        bool Current() => generation == _conflictLoad && ReferenceEquals(repo, SelectedRepository)
            && ReferenceEquals(detail, ConflictDetail) && text == ConflictResult && ConflictPaths.Contains(detail.Path);
        ConflictBusy = true;
        try
        {
            if (choice != "edited" && (ShowConfirmAsync is null ||
                !await ShowConfirmAsync(FormatLabel("git.conflicts.confirm_" + choice, detail.Path)))) return;
            if (!Current() || IsBusy || !await PrepareEditorAsync() || !Current() || IsBusy) return;
            IsBusy = true;
            try
            {
                var result = await client.ResolveConflictsAsync(repo.Id, new GitResolveRequest(detail.Path, detail.Revision,
                    choice, choice == "edited" ? text : null));
                if (!Current()) return;
                if (result.Success)
                {
                    _conflictDrafts.Remove((repo.Id, detail.Path));
                    ConflictDetail = null;
                    ConflictResult = "";
                }
                await RefreshAllAsync();
                if (!result.Success && ReferenceEquals(repo, SelectedRepository))
                    await NotifyAsync(result.Message ?? localize("git.conflicts.failed"));
            }
            finally { IsBusy = false; }
        }
        catch (Exception ex) { if (ReferenceEquals(repo, SelectedRepository)) await NotifyAsync(ex.Message); }
        finally { ConflictBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanContinueConflict))]
    private Task ContinueConflictAsync() => RunConflictOperationAsync("continue");
    [RelayCommand(CanExecute = nameof(CanAbortConflict))]
    private Task AbortConflictAsync() => RunConflictOperationAsync("abort");
    private async Task RunConflictOperationAsync(string action)
    {
        if (SelectedRepository is not { } repo || ConflictOperation is not { } operation ||
            !(action == "abort" ? CanAbortConflict : CanContinueConflict)) return;
        var paths = ConflictPaths.ToArray();
        bool Current() => ReferenceEquals(repo, SelectedRepository) && ConflictOperation == operation && ConflictPaths.SequenceEqual(paths);
        ConflictBusy = true;
        try
        {
            if (action == "abort" && (ShowConfirmAsync is null ||
                !await ShowConfirmAsync(localize("git.conflicts.confirm_abort")))) return;
            if (!Current() || IsBusy || !await PrepareEditorAsync() || !Current() || IsBusy) return;
            IsBusy = true;
            try
            {
                var result = await client.ConflictOperationAsync(repo.Id, new GitConflictOperationRequest(operation, action));
                if (!ReferenceEquals(repo, SelectedRepository)) return;
                if (result.Success)
                {
                    foreach (var key in _conflictDrafts.Keys.Where(k => k.Repo == repo.Id).ToArray()) _conflictDrafts.Remove(key);
                    ConflictDetail = null;
                    ConflictResult = "";
                }
                await RefreshAllAsync();
                if (!result.Success && ReferenceEquals(repo, SelectedRepository))
                    await NotifyAsync(result.Message ?? localize("git.conflicts.failed"));
            }
            finally { IsBusy = false; }
        }
        catch (Exception ex) { if (ReferenceEquals(repo, SelectedRepository)) await NotifyAsync(ex.Message); }
        finally { ConflictBusy = false; }
    }
}
