using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.ManagedRuntimes.ComponentPackages;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Protocol.Installations;

namespace RelaxKonOS.Server.Components;

internal sealed class ComponentObservationService(ComponentLifecycleRegistry registry, IAuthorizationService authorization,
    InstallationCoordinator coordinator, TimeProvider? clock = null)
{
    public async Task<ComponentStateView> ReadAsync(string id, ClaimsPrincipal principal, ObservationScope scope, CancellationToken ct)
    {
        if (scope.Policy != ObservationPolicy.Components) throw new InvalidOperationException("Wrong observation scope.");
        var facts = await registry.Require(id).ReadFactsAsync(ct);
        ct.ThrowIfCancellationRequested();
        var observedAt = (clock ?? TimeProvider.System).GetUtcNow();
        var manage = ComponentEndpoints.CanManage(principal, id)
            && (await authorization.AuthorizeAsync(principal, null, RuntimeCatalogEndpoints.ManagePolicy)).Succeeded;
        ct.ThrowIfCancellationRequested();
        try
        {
            facts = Verify(facts, coordinator.Inspect(ComponentEndpoints.ManageRights[id]), principal, manage);
        }
        catch (Exception ex) when (ex is InstallationException or UnauthorizedAccessException)
        {
            facts = facts with { PendingOperationId = null, CommittedOperationId = null,
                VerifiedOperation = ComponentOperationStatus.ReviewRequired };
        }
        return facts.Project(id, observedAt, manage);
    }

    internal static ComponentObservationFacts Verify(ComponentObservationFacts facts,
        (InstallationEntry Entry, bool Live)[] entries, ClaimsPrincipal user, bool control)
    {
        var status = ComponentOperationStatus.ReviewRequired;
        var pending = facts.PendingOperationId;
        var match = entries.SingleOrDefault(x => x.Entry.Operation.OperationId == pending);
        var conflict = entries.Any(x => x.Entry.Operation.OperationId != pending &&
            (x.Live || InstallationOperationStore.Active(x.Entry.Operation)));
        if (pending is null && !conflict && facts.State?.RecoveryRequired != true)
            status = ComponentOperationStatus.None;
        else if (match.Entry is null || !InstallationEndpoints.CanObserve(user, match.Entry, control))
            pending = null;
        else if (!conflict && match.Live && InstallationOperationStore.Active(match.Entry.Operation))
            status = ComponentOperationStatus.Active;
        else if (!conflict && !match.Live && facts.State?.RecoveryRequired == true &&
            match.Entry.Operation.State is InstallationOperationState.Failed or InstallationOperationState.Cancelled or InstallationOperationState.Interrupted)
            status = ComponentOperationStatus.RecoveryRequired;

        return facts with { VerifiedOperation = status, PendingOperationId = pending,
            CommittedOperationId = entries.Any(x => x.Entry.Operation.OperationId == facts.CommittedOperationId
                && InstallationEndpoints.CanObserve(user, x.Entry, control)) ? facts.CommittedOperationId : null };
    }
}

internal static class ComponentActionPolicy
{
    internal static IReadOnlyList<ComponentActionDecision> Evaluate(ComponentObservationFacts facts,
        ObservationSummary summary, bool manage)
    {
        var decisions = new List<ComponentActionDecision>();
        var state = facts.State;
        var complete = summary.Outcome == ObservationOutcome.Complete;
        var known = state is not null && state.Ownership != RuntimeOwnership.Unknown;
        var packageIdentity = PackageIdentityPolicy.Valid(facts.InstalledPackage)
            && facts.InstalledPackage!.PackageName == HostPackageDefinitions.Find(facts.ComponentId)?.PackageName
            && facts.InstalledPackage.Version == state?.ActiveVersion;
        foreach (var support in facts.Modes.Where(m => m.Platform == (state?.Target.Os ?? ComponentPlatforms.Name))
                     .DistinctBy(m => m.Mode))
        {
            var mode = support.Mode;
            var package = mode == ComponentSourceMode.SystemPackage;
            var pair = facts.ComponentId is ComponentIds.Frpc or ComponentIds.Frps;
            var archive = mode == ComponentSourceMode.ManagedArchive;
            var canChange = facts.ComponentId != ComponentIds.PostgreSql &&
                (package || mode == ComponentSourceMode.NativeInstaller || pair
                    || archive && facts.ComponentId is ComponentIds.Nginx or ComponentIds.Mihomo);
            var canRecover = package || mode == ComponentSourceMode.NativeInstaller;
            var mismatch = state is not null && state.Mode != mode;
            var blocked = !support.Available || mismatch || facts.Problems.Contains(ComponentProblemCodes.ExecutionUnavailable)
                ? ComponentProblemCodes.ExecutionUnavailable
                : facts.OperationStatus != ComponentOperationStatus.None
                    ? ComponentProblemCodes.RecoveryRequired : null;
            var installed = state?.Ownership is RuntimeOwnership.Managed or RuntimeOwnership.External;
            var identity = package ? packageIdentity : state?.Ownership == RuntimeOwnership.Managed;
            var candidate = !facts.Problems.Any(p => p is ComponentProblemCodes.PackageUnresolved
                or ComponentProblemCodes.PackageVersionMismatch or ComponentProblemCodes.PackageIndexUnavailable);
            var pins = !pair || facts.PinnedArchives is { Count: > 0 };
            Add("install", known && complete && candidate && pins,
                blocked ?? (installed ? ComponentProblemCodes.PackageAlreadyInstalled : null));
            // Refreshing sources can resolve a missing package index. It never clears a transaction.
            if (package && facts.ComponentId != ComponentIds.PostgreSql && state?.Target.Os == "linux")
                Add("repair", complete || summary.Outcome == ObservationOutcome.Partial &&
                    summary.Sources.All(s => s.Status == ObservationSourceStatus.Succeeded &&
                        s.Issues.All(i => i.Code == ComponentProblemCodes.PackageIndexUnavailable)), blocked);
            if (canChange)
            {
                var missing = blocked ?? (state?.Ownership == RuntimeOwnership.Absent ? ComponentProblemCodes.PackageAbsent
                    : !package && state?.Ownership == RuntimeOwnership.External ? ComponentProblemCodes.PackageOwnershipRequired : null);
                Add("update", known && complete && identity && candidate && pins,
                    missing ?? (facts.Problems.Contains(ComponentProblemCodes.PackageNoUpdate) ? ComponentProblemCodes.PackageNoUpdate : null));
                var indexOnly = summary.Outcome == ObservationOutcome.Partial && package &&
                    summary.Sources.All(s => s.Status == ObservationSourceStatus.Succeeded
                        && s.Issues.All(i => i.Code == ComponentProblemCodes.PackageIndexUnavailable));
                if (!archive || facts.ComponentId != ComponentIds.Mihomo)
                    Add("uninstall", known && identity && (complete || indexOnly), missing);
                if (pair)
                    Add("rollback", known && identity && complete, missing);
                if (package)
                    Add("register", known && complete && packageIdentity,
                        missing ?? (state?.Ownership == RuntimeOwnership.Managed && !facts.ExternalPackageChange
                            ? ComponentProblemCodes.PackageOwnershipRequired : null));
            }
            if (canRecover && state?.RecoveryRequired == true)
                Add("recover", facts.OperationStatus == ComponentOperationStatus.RecoveryRequired && complete,
                    !support.Available || mismatch ? ComponentProblemCodes.ExecutionUnavailable : null);

            void Add(string action, bool evidence, string? denied)
            {
                var decision = ActionDecisionEvaluator.Evaluate(action, manage, evidence, true, denied);
                decisions.Add(new(mode, decision));
            }
        }
        return decisions;
    }
}
