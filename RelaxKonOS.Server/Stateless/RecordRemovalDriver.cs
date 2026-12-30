using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Stateless;
using Step = (bool Succeeded, string? ErrorCode, string? Message);

namespace RelaxKonOS.Server.Stateless;

// The caller holds the repository write reservation until the final step has
// succeeded. No client-supplied path, selection, or previous receipt is accepted.
internal sealed class RecordRemovalDriver : IUninstallExecutionDriver
{
    public bool PlatformDataDeletionAuthorized => false;
    internal sealed record Selection(string Target, string Owner, string Consequence);
    internal static readonly Selection Profile = new("proxy.profiles", "relaxkonos.proxy",
        "Remove the reviewed inactive profile record. Preserve configuration files and running services.");
    internal static readonly Selection Subscription = new("proxy.subscriptions", "relaxkonos.proxy",
        "Remove the reviewed subscription definition and encrypted source, preserving its profile.");
    internal static readonly Selection Bookmarks = new(BookmarkRemovalReview.Target,
        "relaxkonos.browser", "Remove the reviewed bookmarks of the current account.");

    internal static readonly Selection GitCredential = new(RelaxKonOS.Protocol.Git.GitCredentialRemovalReview.Target,
        "relaxkonos.git", "Remove one build source credential, keeping repository accounts and build receipts.");

    internal static readonly Selection GitHistory = new(RelaxKonOS.Protocol.Git.GitHistoryRemovalReview.Target,
        "relaxkonos.git", "Remove one completed build record and logs. Keep images, deployments and replay protection.");

    internal static readonly Selection History = new(HistoryRemovalReview.Target,
        "relaxkonos.browser", "Remove the reviewed browsing history of the current account.");

    internal static bool Execute(string planId, DateTimeOffset expires, string expected, string current,
        int count, Func<int> remove, Func<bool> authorized, CancellationToken ct, Selection selection) =>
        ExecuteAsync(planId, expires, expected, current, count, () => Task.FromResult(remove()), authorized, ct, selection)
            .GetAwaiter().GetResult();

    internal static async Task<bool> ExecuteAsync(string planId, DateTimeOffset expires, string expected, string current,
        int count, Func<Task<int>> remove, Func<bool> authorized, CancellationToken ct, Selection selection)
    {
        var driver = new RecordRemovalDriver(planId, expires, expected, current, count, remove, authorized, selection);
        var result = await new UninstallPlanCoordinator().ExecuteAsync(driver.plan, driver, cancellationToken: ct);
        return result.Succeeded && result.Completed.Last() is
            { Stage: UninstallExecutionStage.ProcessExplicitBusinessData } last && last.TargetId == selection.Target;
    }

    private readonly DecoupledUninstallPlan plan;
    private readonly string revision;
    private readonly int count;
    private readonly string target;
    private readonly Func<Task<int>> remove;
    private readonly Func<bool> authorized;
    private readonly DateTimeOffset expires;
    private bool frozen;
    private bool dispatched;

    private RecordRemovalDriver(string planId, DateTimeOffset expires, string expected, string revision,
        int count, Func<Task<int>> remove, Func<bool> authorized, Selection selection)
    {
        this.revision = revision;
        this.count = count;
        this.remove = remove;
        this.authorized = authorized;
        this.expires = expires;
        target = selection.Target;
        plan = new(planId, expected, DateTimeOffset.UtcNow,
            new(false, false, [], [], [target], [target]),
            [new("business-data." + target, UninstallResourceScope.BusinessData, target, selection.Owner,
                [], UninstallResourceAction.DestroyData, "No downtime.",
                selection == History || selection == GitCredential || selection == GitHistory ? "This deletion cannot be undone." : "Restore from an independent backup.",
                selection.Consequence)], [], []);
    }

    private static Task<Step> Check(bool ok) => Task.FromResult<Step>(ok
        ? (true, null, null) : (false, "uninstall.record_conflict", "Review the data selection again."));

    public Task<Step> FreezeConflictingWritesAsync(string id, CancellationToken ct)
    {
        if (frozen || id != plan.PlanId) return Check(false);
        frozen = true;
        return Check(true);
    }

    public Task<bool> VerifyExecutionEvidenceAsync(DecoupledUninstallPlan value, UninstallExecutionReceipt? prior,
        CancellationToken ct) => Task.FromResult(frozen && ReferenceEquals(plan, value) && prior == null);

    public Task<string> ReadCurrentHostRevisionAsync(CancellationToken ct) => Task.FromResult(revision);

    public Task<Step> VerifyRetainedIndependenceAsync(DecoupledUninstallPlan value, CancellationToken ct) =>
        Check(ReferenceEquals(plan, value) && count > 0 && value.Selection is
            { RemovePlatformBinaries: false, RemovePlatformData: false, RemoveComponents.Count: 0,
              RemoveIndependentExecutors.Count: 0, DestroyBusinessDataIds: [var selected], ConfirmedBusinessDataIds: [var confirmed] } &&
            selected == target && confirmed == target);

    public async Task<Step> DestroyBusinessDataAsync(string id, CancellationToken ct)
    {
        if (!frozen || dispatched || id != target || !authorized() || expires <= DateTimeOffset.UtcNow)
            return await Check(false);
        ct.ThrowIfCancellationRequested();
        dispatched = true;
        return await Check(await remove() == count);
    }

    public Task<Step> RemoveComponentAsync(string id, CancellationToken ct) => throw new InvalidOperationException();
    public Task<Step> VerifyComponentReceiptAsync(string id, CancellationToken ct) => throw new InvalidOperationException();
    public Task<Step> RemoveIndependentExecutorAsync(string id, CancellationToken ct) => throw new InvalidOperationException();
    public Task<Step> RemovePlatformBinariesAsync(CancellationToken ct) => throw new InvalidOperationException();
    public Task<Step> CleanPlatformDataAsync(CancellationToken ct) => throw new InvalidOperationException();
}
