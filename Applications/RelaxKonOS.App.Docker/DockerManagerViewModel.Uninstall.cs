using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.App.Docker;

public sealed partial class DockerManagerViewModel
{
    public Func<IReadOnlyList<DockerSourceUninstallAuthorization>, Func<bool>, Task>? ShowSourceAuthorizationAsync { get; set; }
    private long _sourceEdit;
    partial void OnDiscardProjectChanged(string value) => _sourceEdit++;

    private static string[] SourceProjects(string input)
    {
        if (input is not { Length: > 0 and <= 1023 }) return [];
        var names = input.Split(',', StringSplitOptions.TrimEntries);
        return names.Length <= 16 && names.All(ValidSourceProject) &&
            names.Distinct(StringComparer.Ordinal).Count() == names.Length ? names : [];
    }

    private bool CanAuthorizeSources => CanReviewSources && HasManagementAccess && SourceProjects(DiscardProject).Length > 0;

    [RelayCommand(CanExecute = nameof(CanAuthorizeSources))]
    private async Task AuthorizeSourceUninstallAsync()
    {
        if (!CanAuthorizeSources || RequestStackConfirmationAsync is not { } confirm ||
            ShowSourceAuthorizationAsync is not { } show) return;
        var names = SourceProjects(DiscardProject);
        var edit = _sourceEdit;
        var read = _stackRead;
        var deadline = DateTimeOffset.MaxValue;
        bool Current() => HasManagementAccess && !WorkspaceLifetime.IsCancellationRequested &&
            edit == _sourceEdit && read == _stackRead && IsDockerAvailable && !IsLoading &&
            !IsEngineActionRunning && DateTimeOffset.UtcNow < deadline;
        _reviewingStack = true;
        NotifyStackCommands();
        var reviews = new List<DockerSourceUninstallReview>();
        var grants = new List<DockerSourceUninstallAuthorization>();
        string? status = "docker.uninstall_failed";
        try
        {
            // Finish all confirmations before issuing any one-time code.
            foreach (var name in names)
            {
                if (!Current()) return;
                var review = await resources.ReviewSourceUninstallAsync(name, WorkspaceLifetime);
                var limit = DateTimeOffset.UtcNow.AddMinutes(5);
                if (!Current() || review.ProjectName != name || !BrowserApiRoutes.IsRemovalPlanId(review.PlanId) ||
                    reviews.Any(r => r.PlanId == review.PlanId) ||
                    review.Revision is not { Length: 64 } || !review.Revision.All(char.IsAsciiHexDigitUpper) ||
                    review.ReviewId is not { Length: 75 } proof || proof[10] != '.' || !proof[11..].All(char.IsAsciiHexDigitUpper) ||
                    proof[..10] != review.ExpiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) ||
                    review.ExpiresAt <= DateTimeOffset.UtcNow || review.ExpiresAt > limit.AddSeconds(5)) return;
                if (limit < deadline) deadline = limit;
                if (review.ExpiresAt < deadline) deadline = review.ExpiresAt;
                var message = text.Format("docker.uninstall_confirm", name, review.Revision[..12], review.PlanId);
                if (names.Length > 1) message = $"({reviews.Count + 1}/{names.Length})  {message}";
                if (!await confirm(message, text.Get("docker.uninstall_source")))
                {
                    status = null;
                    return;
                }
                reviews.Add(review);
            }
            foreach (var review in reviews)
            {
                if (!Current()) return;
                status = "docker.uninstall_uncertain";
                var name = review.ProjectName;
                var grant = await resources.AuthorizeSourceUninstallAsync(name, new(review, true), WorkspaceLifetime);
                var project = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..32];
                if (!DockerApiRoutes.IsSourceAuthorization(grant.AuthorizationId) ||
                    grant.AuthorizationId[4..36] != project) return;
                grants.Add(grant);
                if (grant.ExpiresAt < deadline) deadline = grant.ExpiresAt;
                if (!Current() || grant.PlanId != review.PlanId || grant.ProjectName != name ||
                    grant.ExpiresAt > review.ExpiresAt) return;
                status = "docker.uninstall_failed";
            }
            await show(grants.Select(g => g with { ExpiresAt = deadline }).ToArray(), Current);
            status = "docker.uninstall_closed";
        }
        catch (Exception)
        {
            // Never surface HTTP details or retry an ambiguous authorization.
        }
        finally
        {
            // A lost response for one project must not suppress revocation of any other known code.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            async Task<bool> RevokeAsync(DockerSourceUninstallAuthorization grant)
            {
                try
                {
                    await resources.RevokeSourceUninstallAsync(grant.AuthorizationId, timeout.Token);
                    return true;
                }
                catch (Exception) { return false; }
            }
            if ((await Task.WhenAll(grants.Select(RevokeAsync))).Contains(false)) status = "docker.uninstall_uncertain";
            _reviewingStack = false;
            NotifyStackCommands();
            if (status != null && !WorkspaceLifetime.IsCancellationRequested) StatusText = text.Ref(status);
        }
    }
}
