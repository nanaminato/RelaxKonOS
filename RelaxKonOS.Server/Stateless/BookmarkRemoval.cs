using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Stateless;

// This P5 selection addresses one account's records. It cannot authorize a
// filesystem operation, affect another account, or remove the SQLite database.
internal readonly record struct BookmarkRemovalScope(Guid UserId, Guid WorkspaceId, Guid DeviceId, Guid SessionId)
{
    internal string Binding => $"{UserId:N}/{WorkspaceId:N}/{DeviceId:N}/{SessionId:N}";
}

internal static class BookmarkRemoval
{
    private sealed record Approval(string PlanId, BookmarkInventory Inventory, DateTimeOffset ExpiresAt);
    private const string Target = BookmarkRemovalReview.Target;
    // Outstanding reviews expire on restart too. No additional persistent key
    // or server-side copy of the bookmarks is needed.
    private static readonly IDataProtector Reviews = new EphemeralDataProtectionProvider()
        .CreateProtector("RelaxKonOS.Browser.BookmarkRemoval.v1");

    internal static BookmarkRemovalReview Review(BookmarkRemovalScope scope, BookmarkInventory inventory, TimeProvider? clock = null)
    {
        var approval = new Approval($"uplan-{Guid.NewGuid():N}", inventory, (clock ?? TimeProvider.System).GetUtcNow().AddMinutes(2));
        var proof = Reviews.CreateProtector(scope.Binding).Protect(JsonSerializer.Serialize(approval));
        return new(approval.PlanId, Target, inventory.Count, approval.ExpiresAt, proof);
    }

    internal static BookmarkRemovalReceipt? Apply(BookmarkRemovalScope scope, IBrowserRepository repository,
        BookmarkRemovalRequest request, Func<bool> authorized, CancellationToken ct)
    {
        if (request is not { ConfirmedDataId: Target, Review: { DataId: Target, Count: > 0,
                Proof.Length: > 0 and <= 2048 } review }) return null;
        Approval? approval;
        try
        {
            approval = JsonSerializer.Deserialize<Approval>(Reviews.CreateProtector(scope.Binding).Unprotect(review.Proof));
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
        if (approval == null || approval.PlanId != review.PlanId || approval.Inventory.Count != review.Count ||
            approval.ExpiresAt != review.ExpiresAt || approval.ExpiresAt <= DateTimeOffset.UtcNow) return null;

        var receipt = new BookmarkRemovalReceipt(review.PlanId, Target, review.Count);
        bool CanCommit() => authorized() && DateTimeOffset.UtcNow < approval.ExpiresAt && !ct.IsCancellationRequested;
        var succeeded = repository.RemoveBookmarks(scope.UserId, scope.WorkspaceId, receipt, (inventory, delete) =>
            RecordRemovalDriver.Execute(approval.PlanId, approval.ExpiresAt, approval.Inventory.Revision,
                inventory.Revision, inventory.Count, delete, authorized, ct, RecordRemovalDriver.Bookmarks), CanCommit);
        return succeeded ? receipt : null;
    }
}
