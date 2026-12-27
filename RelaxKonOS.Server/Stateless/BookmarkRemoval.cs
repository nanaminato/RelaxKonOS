using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Server.Storage;
using Step = (bool Succeeded, string? ErrorCode, string? Message);

namespace RelaxKonOS.Server.Stateless;

// This P5 selection addresses one account's records. It cannot authorize a
// filesystem operation, affect another account, or remove the SQLite database.
internal sealed class BookmarkRemoval : IUninstallExecutionDriver
{
    private sealed record Approval(string PlanId, BookmarkInventory Inventory, DateTimeOffset ExpiresAt);
    private const string Target = BookmarkRemovalReview.Target;
    // Outstanding reviews expire on restart too. No additional persistent key
    // or server-side copy of the bookmarks is needed.
    private static readonly IDataProtector Reviews = new EphemeralDataProtectionProvider()
        .CreateProtector("RelaxKonOS.Browser.BookmarkRemoval.v1");

    internal static BookmarkRemovalReview Review(string scope, BookmarkInventory inventory, TimeProvider? clock = null)
    {
        var approval = new Approval($"uplan-{Guid.NewGuid():N}", inventory, (clock ?? TimeProvider.System).GetUtcNow().AddMinutes(2));
        var proof = Reviews.CreateProtector(scope).Protect(JsonSerializer.Serialize(approval));
        return new(approval.PlanId, Target, inventory.Count, approval.ExpiresAt, proof);
    }

    internal static BookmarkRemovalReceipt? Apply(string scope, Guid user, IBrowserRepository repository,
        BookmarkRemovalRequest request, Func<bool> authorized, CancellationToken ct)
    {
        if (request is not { ConfirmedDataId: Target, Review: { DataId: Target, Count: > 0,
                Proof.Length: > 0 and <= 2048 } review }) return null;
        Approval? approval;
        try
        {
            approval = JsonSerializer.Deserialize<Approval>(Reviews.CreateProtector(scope).Unprotect(review.Proof));
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
        if (approval == null || approval.PlanId != review.PlanId || approval.Inventory.Count != review.Count ||
            approval.ExpiresAt != review.ExpiresAt || approval.ExpiresAt <= DateTimeOffset.UtcNow) return null;

        var succeeded = repository.RemoveBookmarks(user, (inventory, delete) =>
        {
            // The repository owns the write reservation until all steps finish.
            // This driver uses only synchronous local steps under that reservation.
            var driver = new BookmarkRemoval(approval, inventory, delete, authorized);
            var result = new UninstallPlanCoordinator().ExecuteAsync(driver.plan, driver, cancellationToken: ct)
                .GetAwaiter().GetResult();
            return result.Succeeded && result.Completed.Last() is
                { Stage: UninstallExecutionStage.ProcessExplicitBusinessData, TargetId: Target };
        });
        return succeeded ? new(review.PlanId, Target, review.Count) : null;
    }

    private readonly DecoupledUninstallPlan plan;
    private readonly BookmarkInventory current;
    private readonly Func<int> remove;
    private readonly Func<bool> authorized;
    private readonly DateTimeOffset expires;
    private bool frozen;
    private bool dispatched;

    private BookmarkRemoval(Approval approval, BookmarkInventory current, Func<int> remove, Func<bool> authorized)
    {
        this.current = current;
        this.remove = remove;
        this.authorized = authorized;
        expires = approval.ExpiresAt;
        plan = new(approval.PlanId, approval.Inventory.Revision, DateTimeOffset.UtcNow,
            new(false, false, [], [], [Target], [Target]),
            [new("business-data." + Target, UninstallResourceScope.BusinessData, Target, "relaxkonos.browser",
                [], UninstallResourceAction.DestroyData, "No downtime.", "Restore from an independent backup.",
                "Remove the reviewed bookmarks of the current account.")], [], []);
    }

    private static Task<Step> Check(bool ok) => Task.FromResult<Step>(ok
        ? (true, null, null) : (false, "browser.removal_conflict", "Review the current bookmark collection."));

    public Task<Step> FreezeConflictingWritesAsync(string id, CancellationToken ct)
    {
        if (frozen || id != plan.PlanId) return Check(false);
        frozen = true;
        return Check(true);
    }

    public Task<bool> VerifyExecutionEvidenceAsync(DecoupledUninstallPlan value, UninstallExecutionReceipt? prior,
        CancellationToken ct) => Task.FromResult(frozen && ReferenceEquals(plan, value) && prior == null);

    public Task<string> ReadCurrentHostRevisionAsync(CancellationToken ct) => Task.FromResult(current.Revision);

    public Task<Step> VerifyRetainedIndependenceAsync(DecoupledUninstallPlan value, CancellationToken ct) =>
        Check(ReferenceEquals(plan, value) && current.Count > 0 && value.Selection is
            { RemovePlatformBinaries: false, RemovePlatformData: false, RemoveComponents.Count: 0,
              RemoveIndependentExecutors.Count: 0, DestroyBusinessDataIds: [Target], ConfirmedBusinessDataIds: [Target] });

    public Task<Step> DestroyBusinessDataAsync(string id, CancellationToken ct)
    {
        if (!frozen || dispatched || id != Target || !authorized() || expires <= DateTimeOffset.UtcNow)
            return Check(false);
        ct.ThrowIfCancellationRequested();
        dispatched = true;
        return Check(remove() == current.Count);
    }

    public Task<Step> RemoveComponentAsync(string id, CancellationToken ct) => throw new InvalidOperationException();
    public Task<Step> VerifyComponentReceiptAsync(string id, CancellationToken ct) => throw new InvalidOperationException();
    public Task<Step> RemoveIndependentExecutorAsync(string id, CancellationToken ct) => throw new InvalidOperationException();
    public Task<Step> RemovePlatformBinariesAsync(CancellationToken ct) => throw new InvalidOperationException();
    public Task<Step> CleanPlatformDataAsync(CancellationToken ct) => throw new InvalidOperationException();
}
