using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Stateless;

// This P5 selection addresses one account's records. It cannot authorize a
// filesystem operation, affect another account, or remove the SQLite database.
internal static class BrowserReviewProof
{
    internal sealed record Approval(string PlanId, BrowserInventory Inventory, DateTimeOffset ExpiresAt);
    private static readonly IDataProtector Reviews = new EphemeralDataProtectionProvider()
        .CreateProtector("RelaxKonOS.Browser.RecordRemoval.v1");

    private static IDataProtector Protector(BusinessRemovalScope scope, string target, bool uninstall) =>
        Reviews.CreateProtector(target).CreateProtector(uninstall ? "uninstall" : "immediate").CreateProtector(scope.Binding);

    internal static (Approval Plan, string Proof) Issue(BusinessRemovalScope scope, string target,
        BrowserInventory inventory, TimeProvider? clock, bool uninstall)
    {
        var plan = new Approval($"uplan-{Guid.NewGuid():N}", inventory, (clock ?? TimeProvider.System).GetUtcNow().AddMinutes(2));
        return (plan, Protector(scope, target, uninstall).Protect(JsonSerializer.Serialize(plan)));
    }

    internal static Approval? Validate(BusinessRemovalScope scope, string target, string planId, int count,
        DateTimeOffset expiresAt, string? proof, bool uninstall)
    {
        if (count <= 0 || proof is not { Length: > 0 and <= 2048 }) return null;
        try
        {
            var plan = JsonSerializer.Deserialize<Approval>(Protector(scope, target, uninstall).Unprotect(proof));
            return plan != null && plan.PlanId == planId && plan.Inventory.Count == count &&
                plan.ExpiresAt == expiresAt && plan.ExpiresAt > DateTimeOffset.UtcNow ? plan : null;
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }
}

internal static class BookmarkRemoval
{
    private const string Target = BookmarkRemovalReview.Target;

    internal static BookmarkRemovalReview Review(BusinessRemovalScope scope, BrowserInventory inventory, TimeProvider? clock = null,
        bool uninstall = false)
    {
        var (plan, proof) = BrowserReviewProof.Issue(scope, Target, inventory, clock, uninstall);
        return new(plan.PlanId, Target, inventory.Count, plan.ExpiresAt, proof);
    }

    internal static BrowserInventory? Verify(BusinessRemovalScope scope, BookmarkRemovalRequest request, bool uninstall) =>
        Validate(scope, request, uninstall)?.Inventory;

    private static BrowserReviewProof.Approval? Validate(BusinessRemovalScope scope, BookmarkRemovalRequest request, bool uninstall) =>
        request is { ConfirmedDataId: Target, Review: { DataId: Target } review }
            ? BrowserReviewProof.Validate(scope, Target, review.PlanId, review.Count, review.ExpiresAt, review.Proof, uninstall)
            : null;

    internal static BookmarkRemovalReceipt? Apply(BusinessRemovalScope scope, IBrowserRepository repository,
        BookmarkRemovalRequest request, Func<bool> authorized, CancellationToken ct)
    {
        var approval = Validate(scope, request, uninstall: false);
        if (approval == null) return null;
        var receipt = new BookmarkRemovalReceipt(approval.PlanId, Target, approval.Inventory.Count);
        bool CanCommit() => authorized() && DateTimeOffset.UtcNow < approval.ExpiresAt && !ct.IsCancellationRequested;
        var succeeded = repository.RemoveBookmarks(scope.UserId, scope.WorkspaceId, receipt, (inventory, delete) =>
            RecordRemovalDriver.Execute(approval.PlanId, approval.ExpiresAt, approval.Inventory.Revision,
                inventory.Revision, inventory.Count, delete, authorized, ct, RecordRemovalDriver.Bookmarks), CanCommit);
        return succeeded ? receipt : null;
    }
}

internal static class HistoryRemoval
{
    private const string Target = HistoryRemovalReview.Target;

    internal static HistoryRemovalReview Review(BusinessRemovalScope scope, BrowserInventory inventory, TimeProvider? clock = null,
        bool uninstall = false)
    {
        var (plan, proof) = BrowserReviewProof.Issue(scope, Target, inventory, clock, uninstall);
        return new(plan.PlanId, Target, inventory.Count, plan.ExpiresAt, proof);
    }

    internal static BrowserInventory? Verify(BusinessRemovalScope scope, HistoryRemovalRequest request, bool uninstall) =>
        Validate(scope, request, uninstall)?.Inventory;

    private static BrowserReviewProof.Approval? Validate(BusinessRemovalScope scope, HistoryRemovalRequest request, bool uninstall) =>
        request is { ConfirmedDataId: Target, Review: { DataId: Target } review }
            ? BrowserReviewProof.Validate(scope, Target, review.PlanId, review.Count, review.ExpiresAt, review.Proof, uninstall)
            : null;

    internal static HistoryRemovalReceipt? Apply(BusinessRemovalScope scope, IBrowserRepository repository,
        HistoryRemovalRequest request, Func<bool> authorized, CancellationToken ct)
    {
        var approval = Validate(scope, request, uninstall: false);
        if (approval == null) return null;
        var receipt = new HistoryRemovalReceipt(approval.PlanId, Target, approval.Inventory.Count);
        bool CanCommit() => authorized() && DateTimeOffset.UtcNow < approval.ExpiresAt && !ct.IsCancellationRequested;
        var succeeded = repository.RemoveHistory(scope.UserId, scope.WorkspaceId, receipt, (inventory, delete) =>
            RecordRemovalDriver.Execute(approval.PlanId, approval.ExpiresAt, approval.Inventory.Revision,
                inventory.Revision, inventory.Count, delete, authorized, ct, RecordRemovalDriver.History), CanCommit);
        return succeeded ? receipt : null;
    }
}
