using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.App.Docker;

public sealed partial class DockerManagerViewModel
{
    public Func<DockerSourceUninstallAuthorization, Func<bool>, Task>? ShowSourceAuthorizationAsync { get; set; }
    private long _sourceEdit;
    partial void OnDiscardProjectChanged(string value) => _sourceEdit++;

    [RelayCommand(CanExecute = nameof(CanDiscardSource))]
    private async Task AuthorizeSourceUninstallAsync()
    {
        if (!CanDiscardSource || !HasManagementAccess || RequestStackConfirmationAsync is not { } confirm ||
            ShowSourceAuthorizationAsync is not { } show) return;
        var name = DiscardProject;
        var edit = _sourceEdit;
        var read = _stackRead;
        bool Current() => HasManagementAccess && edit == _sourceEdit && read == _stackRead &&
            IsDockerAvailable && !IsLoading && !IsEngineActionRunning;
        _reviewingStack = true;
        NotifyStackCommands();
        string? revoke = null;
        var status = "docker.uninstall_failed";
        try
        {
            var review = await resources.ReviewSourceUninstallAsync(name, WorkspaceLifetime);
            // Allow small host clock differences without extending the local five-minute window.
            var deadline = DateTimeOffset.UtcNow.AddMinutes(5);
            if (!Current() || review.ProjectName != name || !BrowserApiRoutes.IsRemovalPlanId(review.PlanId) ||
                review.Revision is not { Length: 64 } || !review.Revision.All(char.IsAsciiHexDigitUpper) ||
                review.ReviewId is not { Length: 75 } proof || proof[10] != '.' || !proof[11..].All(char.IsAsciiHexDigitUpper) ||
                proof[..10] != review.ExpiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) ||
                review.ExpiresAt <= DateTimeOffset.UtcNow || review.ExpiresAt > deadline.AddSeconds(5)) return;
            if (!await confirm(text.Format("docker.uninstall_confirm", name, review.Revision[..12], review.PlanId),
                text.Get("docker.uninstall_source")))
            {
                status = null;
                return;
            }
            if (review.ExpiresAt < deadline) deadline = review.ExpiresAt;
            if (!Current() || deadline <= DateTimeOffset.UtcNow) return;
            status = "docker.uninstall_uncertain";
            var grant = await resources.AuthorizeSourceUninstallAsync(name, new(review, true), WorkspaceLifetime);
            var project = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..32];
            if (!DockerApiRoutes.IsSourceAuthorization(grant.AuthorizationId) ||
                grant.AuthorizationId[4..36] != project) return;
            revoke = grant.AuthorizationId;
            if (grant.ExpiresAt < deadline) deadline = grant.ExpiresAt;
            bool Valid() => Current() && deadline > DateTimeOffset.UtcNow;
            if (!Valid() || grant.PlanId != review.PlanId || grant.ProjectName != name ||
                grant.ExpiresAt > review.ExpiresAt) return;
            await show(grant with { ExpiresAt = deadline }, Valid);
        }
        catch (Exception)
        {
            // Never surface HTTP details or retry an ambiguous authorization.
        }
        finally
        {
            if (revoke != null)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                try
                {
                    await resources.RevokeSourceUninstallAsync(revoke, timeout.Token);
                    status = "docker.uninstall_closed";
                }
                catch (Exception) { status = "docker.uninstall_uncertain"; }
            }
            _reviewingStack = false;
            NotifyStackCommands();
            if (status != null && !WorkspaceLifetime.IsCancellationRequested) StatusText = text.Ref(status);
        }
    }
}
