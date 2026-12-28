using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Tunnels;

namespace RelaxKonOS.App.Tunnels;

internal sealed record TunnelUninstallItem(ReviewTunnelRemovalRequest Target, string Name, string ProfileName, long ProfileRevision);

public sealed partial class TunnelManagerViewModel
{
    internal Func<TunnelUninstallItem[], Task<TunnelUninstallItem[]?>>? SelectUninstallAsync { get; set; }
    internal Func<TunnelUninstallItem[], Task<bool>>? ConfirmUninstallAsync { get; set; }
    internal Func<TunnelUninstallAuthorization[], Task>? ShowAuthorizationsAsync { get; set; }

    private bool UninstallListsCurrent => CanManage && IsConnected && _profilesCurrent && _definitionsLoaded && !DefinitionsStale;
    private bool CanPrepareUninstall => UninstallListsCurrent && !IsBusy;

    private IEnumerable<TunnelUninstallItem> UninstallCandidates()
    {
        var byProfile = Tunnels.ToLookup(t => t.ServerProfileId);
        foreach (var profile in Profiles)
        {
            var drafts = byProfile[profile.Id];
            if (!drafts.Any())
                yield return new(new(profile.Id, profile.Id, profile.Revision, TunnelRemovalReview.Profile),
                    profile.Name, profile.Name, profile.Revision);
            // The server also checks the real process, ownership, bindings and publication state.
            if (drafts.Any(t => t.State is TunnelConnectionState.Connected or TunnelConnectionState.Starting)) continue;
            foreach (var draft in drafts)
                yield return new(new(draft.Id, profile.Id, draft.Revision, TunnelRemovalReview.Definition),
                    draft.Name, profile.Name, profile.Revision);
        }
    }

    [RelayCommand(CanExecute = nameof(CanPrepareUninstall))]
    private async Task PrepareUninstallAsync()
    {
        if (!CanPrepareUninstall || SelectUninstallAsync == null || ConfirmUninstallAsync == null ||
            ShowAuthorizationsAsync == null) return;
        IsBusy = true;
        var issued = new List<TunnelUninstallAuthorization>();
        var uncertain = false;
        try
        {
            var options = UninstallCandidates().ToArray();
            if (options.Length == 0) { StatusText = Message("tunnels.uninstall_empty"); return; }
            var selected = await SelectUninstallAsync(options);
            if (selected == null || !IsConnected) return;
            if (selected.Length is < 1 or > 16 ||
                selected.DistinctBy(s => (s.Target.DataId, s.Target.RecordId)).Count() != selected.Length ||
                selected.Any(s => s.Target.RecordId == Guid.Empty || s.Target.ProfileId == Guid.Empty ||
                    s.Target.Revision <= 0 || !options.Contains(s))) throw new InvalidDataException();

            var reviews = new List<TunnelRemovalReview>();
            void VerifyCurrent()
            {
                if (!UninstallListsCurrent || selected.Except(UninstallCandidates()).Any() ||
                    reviews.Any(r => r.ExpiresAt <= DateTimeOffset.UtcNow) ||
                    issued.Any(g => g.ExpiresAt <= DateTimeOffset.UtcNow)) throw new InvalidDataException();
            }
            foreach (var item in selected)
            {
                VerifyCurrent();
                var target = item.Target;
                var review = await client.ReviewUninstallAsync(target, Lifetime);
                if (review.RecordId != target.RecordId || review.ProfileId != target.ProfileId ||
                    review.Revision != target.Revision || review.DataId != target.DataId ||
                    review.OperationId == Guid.Empty || reviews.Any(r => r.OperationId == review.OperationId) ||
                    string.IsNullOrWhiteSpace(review.Proof)) throw new InvalidDataException();
                reviews.Add(review);
            }
            VerifyCurrent();
            if (!await ConfirmUninstallAsync(selected)) return;
            foreach (var review in reviews)
            {
                VerifyCurrent();
                uncertain = true;
                var grant = await client.AuthorizeUninstallAsync(new(review, review.DataId), Lifetime);
                var prefix = (review.DataId == TunnelRemovalReview.Profile ? "tpf-" : "tdf-") + review.RecordId.ToString("N") + "-";
                if (grant.AuthorizationId is not { Length: 101 } code || !code.StartsWith(prefix, StringComparison.Ordinal) ||
                    !code[37..].All(char.IsAsciiHexDigitLower)) throw new InvalidDataException();
                issued.Add(grant);
                uncertain = false;
                if (grant.OperationId != review.OperationId || grant.DataId != review.DataId ||
                    grant.RecordId != review.RecordId || grant.ExpiresAt > review.ExpiresAt) throw new InvalidDataException();
            }
            VerifyCurrent();
            await ShowAuthorizationsAsync(issued.ToArray());
            if (IsConnected) StatusText = Message("tunnels.uninstall_closed");
        }
        catch (Exception) { if (IsConnected) StatusText = Message("tunnels.uninstall_failed"); }
        finally
        {
            // The capability is pinned to the original connection. Never retry an ambiguous issuance.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            foreach (var grant in issued)
            {
                if (grant.ExpiresAt <= DateTimeOffset.UtcNow) continue;
                try { await client.RevokeUninstallAsync(grant.AuthorizationId, deadline.Token); }
                catch (Exception) { uncertain = true; }
            }
            if (uncertain && IsConnected) StatusText = Message("tunnels.uninstall_uncertain");
            IsBusy = false;
        }
    }
}
