using System.Collections.ObjectModel;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.App.Git;

public sealed partial class GitClientViewModel
{
    private CancellationTokenSource? _search;
    private GitDiscoverRequest? _nextSearch;
    private bool _incompleteSearch;
    public ObservableCollection<GitWorktreeCandidate> DiscoveryResults { get; } = [];
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private bool _hasMoreCandidates;
    [ObservableProperty] private string? _discoveryHint;

    partial void OnIsPickerModeChanged(bool value)
    {
        if (!value) CancelDiscovery();
    }

    [RelayCommand]
    internal void CancelDiscovery()
    {
        var previous = _search;
        _search = null;
        previous?.Cancel();
        IsSearching = HasMoreCandidates = _incompleteSearch = false;
        DiscoveryResults.Clear();
        DiscoveryHint = null;
        _nextSearch = null;
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SearchWorktreesAsync() => DiscoverAsync(null);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task MoreCandidatesAsync() => _nextSearch is { } next ? DiscoverAsync(next) : Task.CompletedTask;

    private async Task DiscoverAsync(GitDiscoverRequest? request)
    {
        if (!IsPickerMode || IsSearching || IsBusy) return;
        if (request == null) CancelDiscovery();
        using var operation = new CancellationTokenSource();
        _search = operation;
        IsSearching = true;
        HasMoreCandidates = false;
        _nextSearch = null;
        try
        {
            if (request == null)
            {
                if (ShowRemotePathPickerAsync == null) return;
                var root = await ShowRemotePathPickerAsync();
                if (operation.IsCancellationRequested || string.IsNullOrWhiteSpace(root)) return;
                request = new([root], 3);
            }
            DiscoveryHint = localize("git.discovery.running");
            var page = await client.DiscoverWorktreesAsync(request, operation.Token);
            if (operation.IsCancellationRequested) return;
            foreach (var item in page.Observation.Items) DiscoveryResults.Add(item);
            var summary = page.Observation.Summary;
            _incompleteSearch |= summary.Sources.Any(s => s.Issues.Any(i => i.Code != "git.search_truncated"));
            if (page.NextCursor != null)
            {
                _nextSearch = request with { Cursor = page.NextCursor };
                HasMoreCandidates = true;
            }
            DiscoveryHint = localize(summary.Outcome is ObservationOutcome.Unavailable or ObservationOutcome.Unsupported
                ? "git.discovery.failed" : _incompleteSearch || HasMoreCandidates ? "git.discovery.partial"
                : DiscoveryResults.Count == 0 ? "git.discovery.empty" : "git.discovery.results");
        }
        catch (Exception)
        {
            if (!operation.IsCancellationRequested) DiscoveryHint = localize("git.discovery.failed");
        }
        finally
        {
            if (_search == operation)
            {
                _search = null;
                IsSearching = false;
            }
        }
    }

    [RelayCommand]
    private async Task OpenCandidateAsync(GitWorktreeCandidate item)
    {
        if (IsPickerMode && !IsBusy && DiscoveryResults.Contains(item))
            await OpenWorktreePathAsync(item.RootPath);
    }
}
