using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.App.Git;

public sealed partial class GitClientViewModel
{
    public sealed record BuildRemovalItem(GitBuildUninstallTarget Target, string Label);
    public CancellationToken BuildUninstallLifetime { get; set; }
    public Func<bool>? CanManageBuildUninstall { get; set; }
    public Func<BuildRemovalItem[], Func<bool>, Task<BuildRemovalItem[]?>>? PickBuildUninstallAsync { get; set; }
    public Func<string[], Func<bool>, Task<bool>>? ConfirmBuildUninstallAsync { get; set; }
    public Func<GitBuildUninstallAuthorization[], Func<bool>, Task>? ShowBuildUninstallAsync { get; set; }
    [ObservableProperty] private string _buildUninstallMessage = "";

    [RelayCommand]
    private async Task PrepareBuildUninstallAsync()
    {
        if (BuildCredentialsBusy || BuildHistoryBusy || PickBuildUninstallAsync is not { } pick ||
            ConfirmBuildUninstallAsync is not { } confirm || ShowBuildUninstallAsync is not { } show) return;
        BuildUninstallMessage = "";
        var ct = BuildUninstallLifetime;
        var deadline = DateTimeOffset.MaxValue;
        bool Current() => !ct.IsCancellationRequested && deadline > DateTimeOffset.UtcNow && CanManageBuildUninstall?.Invoke() == true;
        var grants = new List<GitBuildUninstallAuthorization>();
        string? status = "git.uninstall_failed";
        try
        {
            if (!Current()) return;
            var credentials = await client.ListBuildCredentialsAsync(ct);
            if (!Current()) return;
            var history = await client.ListBuildHistoryAsync(ct);
            if (!Current()) return;
            var items = credentials.Select(c => new BuildRemovalItem(new(GitCredentialRemovalReview.Target, c.Id),
                $"{localize("git.build.title")}  {c.Name}\n{c.Id:D}")).ToList();
            BuildRemovalItem Describe(GitBuildOperationDto b) => new(new(GitHistoryRemovalReview.Target, b.Id),
                $"{localize("git.history.builds")}  {b.RepositoryUrl}  {b.Reference}\n{b.CommitSha}\n{b.Id:D}");
            items.AddRange(history.Where(b => b.FinishedAt != null).Select(Describe));
            if (Guid.TryParseExact(BuildOperationId.Trim(), "D", out var requested) && requested != Guid.Empty &&
                !history.Any(b => b.Id == requested))
            {
                var older = await client.GetBuildOperationAsync(requested, ct);
                if (!Current() || older?.Id != requested || older.FinishedAt == null) return;
                items.Add(Describe(older));
            }
            if (items.Count == 0)
            {
                status = "git.uninstall_empty";
                return;
            }
            var selected = await pick(items.ToArray(), Current);
            if (selected == null) { status = null; return; }
            if (!Current() || selected.Length is < 1 or > 16 || selected.Any(i => !items.Contains(i)) ||
                selected.Select(i => i.Target).Distinct().Count() != selected.Length) return;

            var reviews = new List<GitBuildUninstallReview>();
            foreach (var item in selected)
            {
                if (!Current()) return;
                var review = await client.ReviewBuildUninstallAsync(item.Target, ct);
                if (review.Target != item.Target || !GitApiRoutes.IsBuildRemovalPlan(review.PlanId) ||
                    string.IsNullOrWhiteSpace(review.Proof) || reviews.Any(r => r.PlanId == review.PlanId)) return;
                if (review.ExpiresAt < deadline) deadline = review.ExpiresAt;
                reviews.Add(review);
            }
            if (!Current()) return;
            if (!await confirm(selected.Select((item, i) => $"{item.Label}\n{reviews[i].PlanId}").ToArray(), Current))
            {
                status = null;
                return;
            }
            foreach (var review in reviews)
            {
                if (!Current()) return;
                status = "git.uninstall_uncertain";
                var grant = await client.AuthorizeBuildUninstallAsync(new(review, review.Target), ct);
                var prefix = review.Target.DataId == GitCredentialRemovalReview.Target ? "gcr-" : "ghr-";
                if (!GitApiRoutes.IsBuildAuthorization(grant.AuthorizationId) ||
                    grant.AuthorizationId[..36] != prefix + review.Target.RecordId.ToString("N")) return;
                grants.Add(grant);
                if (grant.ExpiresAt < deadline) deadline = grant.ExpiresAt;
                if (!Current() || grant.Target != review.Target || grant.PlanId != review.PlanId ||
                    grant.ExpiresAt > review.ExpiresAt) return;
                status = "git.uninstall_failed";
            }
            await show(grants.ToArray(), Current);
            status = "git.uninstall_closed";
        }
        catch (Exception) { /* Never include a server response or approval in the UI. */ }
        finally
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            async Task<bool> Revoke(GitBuildUninstallAuthorization grant)
            {
                try { await client.RevokeBuildUninstallAsync(grant.AuthorizationId, timeout.Token); return true; }
                catch (Exception) { return false; }
            }
            if ((await Task.WhenAll(grants.Select(Revoke))).Contains(false)) status = "git.uninstall_uncertain";
            if (status != null && !ct.IsCancellationRequested) BuildUninstallMessage = localize(status);
        }
    }
}
