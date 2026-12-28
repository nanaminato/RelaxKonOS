using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Proxy;

namespace RelaxKonOS.App.ProxyManager;

internal sealed record ProxyUninstallItem(Guid Id, string Name, Guid? ProfileId, bool Missing, long? Revision)
{
    internal bool IsProfile => ProfileId == null;
    internal string DataId => IsProfile ? "proxy.profiles" : "proxy.subscriptions";
}

public sealed partial class ProxyManagerViewModel
{
    internal Func<ProxyUninstallItem[], Task<ProxyUninstallItem[]?>>? SelectUninstallAsync { get; set; }
    internal Func<ProxyUninstallItem[], Task<bool>>? ConfirmUninstallAsync { get; set; }
    internal Func<ProxyUninstallAuthorization[], Task>? ShowAuthorizationsAsync { get; set; }

    private IEnumerable<ProxyUninstallItem> Candidates() =>
        Subscriptions.Where(s => !s.IsActive).Select(s => new ProxyUninstallItem(s.Id, s.Name, s.ProfileId, false, null))
            .Concat(OrphanedSubscriptions.Select(s => new ProxyUninstallItem(s.SubscriptionId, "", s.ProfileId, true, null)))
            .Concat(InactiveDrafts.Select(p => new ProxyUninstallItem(p.Id, p.Name, null, false, p.Revision)));

    private sealed record Review(ProxyUninstallItem Item, string Plan, DateTimeOffset Deadline,
        Func<Task<ProxyUninstallAuthorization>> Authorize);

    private async Task<Review> ReviewUninstallAsync(ProxyUninstallItem item)
    {
        var ct = _lifetime.Token;
        var id = item.Id;
        if (item.IsProfile)
        {
            var plan = await _repository.ReviewProfileUninstallAsync(id, ct);
            if (plan.ProfileId != id || plan.Name != item.Name || plan.Revision != item.Revision ||
                string.IsNullOrWhiteSpace(plan.Proof)) throw new InvalidDataException();
            return new(item, plan.PlanId, plan.ExpiresAt,
                () => _repository.AuthorizeProfileUninstallAsync(id, new(plan, id), ct));
        }

        var subscription = await _repository.ReviewSubscriptionUninstallAsync(id, ct);
        if (subscription.SubscriptionId != id || subscription.ProfileId != item.ProfileId ||
            subscription.ProfileMissing != item.Missing || string.IsNullOrWhiteSpace(subscription.Proof))
            throw new InvalidDataException();
        return new(item, subscription.PlanId, subscription.ExpiresAt,
            () => _repository.AuthorizeSubscriptionUninstallAsync(id, new(subscription, id), ct));
    }

    [RelayCommand(CanExecute = nameof(CanRestoreSubscription))]
    private async Task PrepareUninstallAsync()
    {
        if (!CanRestoreSubscription || SelectUninstallAsync == null || ConfirmUninstallAsync == null ||
            ShowAuthorizationsAsync == null) return;
        IsBusy = true;
        var issued = new List<ProxyUninstallAuthorization>();
        var uncertain = false;
        try
        {
            var options = Candidates().ToArray();
            if (options.Length == 0) { StatusText = Message("proxy.uninstall_empty"); return; }
            var selected = await SelectUninstallAsync(options);
            if (selected == null || !RecoveryAllowed) return;
            if (selected.Length is < 1 or > 16 || selected.DistinctBy(s => (s.DataId, s.Id)).Count() != selected.Length ||
                selected.Any(s => s.Id == Guid.Empty || s.ProfileId == Guid.Empty || !options.Contains(s)))
                throw new InvalidDataException();

            var reviews = new List<Review>();
            void VerifyCurrent()
            {
                if (!RecoveryAllowed || selected.Except(Candidates()).Any() ||
                    reviews.Any(r => r.Deadline <= DateTimeOffset.UtcNow) ||
                    issued.Any(g => g.ExpiresAt <= DateTimeOffset.UtcNow)) throw new InvalidDataException();
            }
            foreach (var item in selected)
            {
                VerifyCurrent();
                var review = await ReviewUninstallAsync(item);
                if (!RelaxKonOS.Protocol.Browser.BrowserApiRoutes.IsRemovalPlanId(review.Plan) ||
                    reviews.Any(r => r.Plan == review.Plan)) throw new InvalidDataException();
                reviews.Add(review);
            }
            VerifyCurrent();
            if (!await ConfirmUninstallAsync(selected)) return;
            foreach (var review in reviews)
            {
                VerifyCurrent();
                uncertain = true;
                var grant = await review.Authorize();
                var item = review.Item;
                var prefix = (item.IsProfile ? "prf-" : "sub-") + item.Id.ToString("N") + "-";
                if (grant.AuthorizationId is not { Length: 101 } code || !code.StartsWith(prefix, StringComparison.Ordinal) ||
                    !code[37..].All(char.IsAsciiHexDigitLower)) throw new InvalidDataException();
                issued.Add(grant);
                uncertain = false;
                if (grant.PlanId != review.Plan || grant.DataId != item.DataId || grant.RecordId != item.Id ||
                    grant.ExpiresAt > review.Deadline) throw new InvalidDataException();
            }
            VerifyCurrent();
            await ShowAuthorizationsAsync(issued.ToArray());
            if (RecoveryAllowed) StatusText = Message("proxy.uninstall_closed");
        }
        catch (Exception) { if (RecoveryAllowed) StatusText = Message("proxy.uninstall_failed"); }
        finally
        {
            // Never retry a lost authorization or direct a revocation to a new session.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            foreach (var grant in issued)
            {
                if (grant.ExpiresAt <= DateTimeOffset.UtcNow) continue;
                try { await _repository.RevokeUninstallAuthorizationAsync(grant.AuthorizationId, deadline.Token); }
                catch (Exception) { uncertain = true; }
            }
            if (uncertain && RecoveryAllowed) StatusText = Message("proxy.uninstall_uncertain");
            IsBusy = false;
        }
    }
}
