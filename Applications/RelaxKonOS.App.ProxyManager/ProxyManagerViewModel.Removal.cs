using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Proxy;

namespace RelaxKonOS.App.ProxyManager;

public sealed partial class ProxyManagerViewModel
{
    public Func<SubscriptionRemovalReview, Task<bool>>? ConfirmSubscriptionRemovalAsync { get; set; }
    public ObservableCollection<OrphanedProxySubscription> OrphanedSubscriptions { get; } = [];

    private bool CanRemoveSubscription(ProxySubscriptionDto? row) =>
        row is { IsActive: false } && CanBackupSubscription(row);

    private bool CanRemoveOrphan(OrphanedProxySubscription? row) =>
        CanRestoreSubscription && row != null && OrphanedSubscriptions.Contains(row);

    [RelayCommand(CanExecute = nameof(CanRestoreSubscription))]
    private async Task CheckOrphansAsync()
    {
        if (!CanRestoreSubscription) return;
        IsBusy = true;
        try
        {
            OrphanedSubscriptions.Clear();
            var rows = await _repository.ListOrphanedSubscriptionsAsync(_lifetime.Token);
            if (!RecoveryAllowed) return;
            if (rows.Any(r => r.SubscriptionId == Guid.Empty || r.ProfileId == Guid.Empty) ||
                rows.DistinctBy(r => r.SubscriptionId).Count() != rows.Count) throw new InvalidDataException();
            Replace(OrphanedSubscriptions, rows);
            StatusText = Message("proxy.orphan_count", rows.Count);
        }
        catch (Exception) { if (RecoveryAllowed) StatusText = Message("proxy.removal_unavailable"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanRemoveSubscription))]
    private Task RemoveSubscriptionAsync(ProxySubscriptionDto? row) =>
        row != null && CanRemoveSubscription(row)
            ? ReviewAndRemoveAsync(row.Id, row.ProfileId, false, () => Subscriptions.Contains(row), () => Subscriptions.Remove(row))
            : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanRemoveOrphan))]
    private Task RemoveOrphanAsync(OrphanedProxySubscription? row) =>
        row != null && CanRemoveOrphan(row)
            ? ReviewAndRemoveAsync(row.SubscriptionId, row.ProfileId, true, () => OrphanedSubscriptions.Contains(row),
                () => OrphanedSubscriptions.Remove(row))
            : Task.CompletedTask;

    private async Task ReviewAndRemoveAsync(Guid id, Guid profile, bool missing, Func<bool> current, Action remove)
    {
        if (ConfirmSubscriptionRemovalAsync == null || id == Guid.Empty || profile == Guid.Empty) return;
        IsBusy = true;
        try
        {
            var plan = await _repository.ReviewSubscriptionRemovalAsync(id, _lifetime.Token);
            if (!RecoveryAllowed || !current()) return;
            if (plan.SubscriptionId != id || plan.ProfileId != profile || plan.ProfileMissing != missing ||
                plan.PlanId is not { Length: 38 } || !plan.PlanId.StartsWith("uplan-", StringComparison.Ordinal) ||
                !Guid.TryParseExact(plan.PlanId.AsSpan(6), "N", out _) || string.IsNullOrWhiteSpace(plan.Proof) ||
                plan.ExpiresAt <= DateTimeOffset.UtcNow) throw new InvalidDataException();
            if (!await ConfirmSubscriptionRemovalAsync(plan) || !RecoveryAllowed || !current()) return;
            if (plan.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                StatusText = Message("proxy.removal_blocked");
                return;
            }

            var auditIncomplete = false;
            bool Matches(SubscriptionRemovalReceipt result) => result.PlanId == plan.PlanId && result.SubscriptionId == id &&
                result.ProfileId == profile && result.ProfileMissing == missing && result.RemovedAt != default;
            try
            {
                var receipt = await _repository.RemoveSubscriptionAsync(id, new(plan, id), _lifetime.Token);
                if (!Matches(receipt)) throw new InvalidDataException();
            }
            catch (ProxyRequestException error) when (error.ProblemCode is ProxyProblemCodes.SubscriptionRemovalBlocked
                or ProxyProblemCodes.SubscriptionAuditUnavailable) { throw; }
            catch (Exception error)
            {
                if (!RecoveryAllowed) return;
                auditIncomplete = error is ProxyRequestException { ProblemCode: ProxyProblemCodes.SubscriptionRemovalAuditIncomplete };
                // A lost response can follow a successful commit. Never resubmit the confirmation.
                try
                {
                    var receipt = await _repository.GetSubscriptionRemovalReceiptAsync(plan.PlanId, _lifetime.Token);
                    if (!Matches(receipt)) throw new InvalidDataException();
                }
                catch (Exception)
                {
                    if (RecoveryAllowed) StatusText = Message("proxy.removal_unknown", plan.PlanId);
                    return;
                }
            }
            if (!RecoveryAllowed) return;
            if (current()) remove();
            RaiseSummaryProperties();
            StatusText = Message(auditIncomplete ? "proxy.removal_audit_incomplete" : "proxy.subscription_removed", plan.PlanId);
        }
        catch (Exception error)
        {
            if (RecoveryAllowed) StatusText = Message(error is ProxyRequestException request ? request.ProblemCode switch
            {
                ProxyProblemCodes.SubscriptionRemovalBlocked => "proxy.removal_blocked",
                ProxyProblemCodes.SubscriptionAuditUnavailable => "proxy.problem.subscription_audit_unavailable",
                _ => "proxy.removal_unavailable"
            } : "proxy.removal_unavailable");
        }
        finally { IsBusy = false; }
    }
}
