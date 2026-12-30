using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.App.Git;

public sealed partial class GitClientViewModel
{
    public sealed record BuildSummary(Guid Id, string Label);

    public ObservableCollection<BuildSummary> RecentBuilds { get; } = [];
    [ObservableProperty] private bool _buildHistoryBusy;
    [ObservableProperty] private BuildSummary? _selectedBuild;
    [ObservableProperty] private string _buildOperationId = "";
    [ObservableProperty] private string _historyReceiptPlan = "";
    [ObservableProperty] private string _buildHistoryMessage = "";

    partial void OnSelectedBuildChanged(BuildSummary? value)
    {
        if (value != null) BuildOperationId = value.Id.ToString("D");
    }

    partial void OnBuildOperationIdChanged(string value)
    {
        if (SelectedBuild != null && (!Guid.TryParseExact(value.Trim(), "D", out var id) || id != SelectedBuild.Id))
            SelectedBuild = null;
    }

    [RelayCommand]
    private async Task LoadBuildHistoryAsync()
    {
        if (BuildHistoryBusy) return;
        BuildHistoryBusy = true;
        RecentBuilds.Clear();
        BuildOperationId = "";
        try
        {
            var items = await client.ListBuildHistoryAsync();
            foreach (var item in items)
                RecentBuilds.Add(new(item.Id, $"{item.CreatedAt.ToLocalTime():g}  {item.RepositoryUrl}  {item.Reference}  {item.Id:D}"));
            BuildHistoryMessage = items.Count == 0 ? localize("git.history.emptyBuilds") : "";
        }
        catch (Exception) { BuildHistoryMessage = localize("git.history.unavailable"); }
        finally { BuildHistoryBusy = false; }
    }

    [RelayCommand]
    private async Task RemoveBuildHistoryAsync()
    {
        if (BuildHistoryBusy || ShowConfirmAsync is not { } confirm) return;
        if (!Guid.TryParseExact(BuildOperationId.Trim(), "D", out var id) || id == Guid.Empty)
        {
            BuildHistoryMessage = localize("git.history.invalidId");
            return;
        }
        BuildHistoryBusy = true;
        BuildHistoryMessage = "";
        var submitted = false;
        try
        {
            var item = await client.GetBuildOperationAsync(id);
            if (item == null || item.Id != id || item.FinishedAt == null)
            {
                BuildHistoryMessage = localize("git.history.unavailable");
                return;
            }
            var review = await client.ReviewBuildHistoryRemovalAsync(id);
            if (review.OperationId != id || review.DataId != GitHistoryRemovalReview.Target ||
                !GitApiRoutes.IsBuildRemovalPlan(review.PlanId) || string.IsNullOrWhiteSpace(review.Proof) ||
                review.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                BuildHistoryMessage = localize("git.build.invalidReview");
                return;
            }
            if (!await confirm(FormatLabel("git.history.confirmBuild", id, item.RepositoryUrl, item.Reference,
                item.CommitSha, review.PlanId))) return;
            if (review.ExpiresAt <= DateTimeOffset.UtcNow ||
                !Guid.TryParseExact(BuildOperationId.Trim(), "D", out var current) || current != id)
            {
                BuildHistoryMessage = localize("git.build.invalidReview");
                return;
            }

            HistoryReceiptPlan = review.PlanId;
            submitted = true;
            ShowHistoryReceipt(await client.ApplyBuildHistoryRemovalAsync(
                new(review, GitHistoryRemovalReview.Target, id)), review.PlanId, id);
        }
        catch (Exception)
        {
            BuildHistoryMessage = localize(submitted ? "git.build.unknown" : "git.history.unavailable");
        }
        finally { BuildHistoryBusy = false; }
    }

    [RelayCommand]
    private async Task LookupHistoryReceiptAsync()
    {
        if (BuildHistoryBusy) return;
        var plan = HistoryReceiptPlan.Trim();
        if (!GitApiRoutes.IsBuildRemovalPlan(plan))
        {
            BuildHistoryMessage = localize("git.build.invalidPlan");
            return;
        }
        BuildHistoryBusy = true;
        try { ShowHistoryReceipt(await client.GetBuildHistoryRemovalReceiptAsync(plan), plan, null); }
        catch (Exception) { BuildHistoryMessage = localize("git.build.unknown"); }
        finally { BuildHistoryBusy = false; }
    }

    private void ShowHistoryReceipt(GitHistoryRemovalReceipt? receipt, string plan, Guid? expected)
    {
        if (receipt is null || receipt.PlanId != plan || receipt.DataId != GitHistoryRemovalReview.Target ||
            receipt.OperationId == Guid.Empty || expected.HasValue && receipt.OperationId != expected)
        {
            BuildHistoryMessage = localize("git.build.unknown");
            return;
        }
        if (RecentBuilds.FirstOrDefault(x => x.Id == receipt.OperationId) is { } removed) RecentBuilds.Remove(removed);
        if (Guid.TryParseExact(BuildOperationId.Trim(), "D", out var id) && id == receipt.OperationId)
            BuildOperationId = "";
        BuildHistoryMessage = FormatLabel("git.history.removedBuild", receipt.OperationId, plan);
    }
}
