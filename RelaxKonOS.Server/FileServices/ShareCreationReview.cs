using Microsoft.AspNetCore.Http.HttpResults;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.FileServices;

internal sealed partial class ShareChangeReview
{
    private async Task<IResult> EvaluateCreationAsync(HttpContext context, ObservationScope scope, ShareChangeIntent intent,
        CancellationToken ct)
    {
        var creation = intent.Creation!;
        var revision = intent.ExpectedRevision!;
        if (!Hash(revision)) return Results.BadRequest();
        var target = references.ResolveCreation(scope, intent.ShareRef, revision, creation.DirectoryRef);
        if (target == null) return Results.NotFound();
        if (creation.Name != target.Location.Name) return Results.Conflict();
        var check = await reads.CheckCreationAsync(context, scope, target.Location, revision, target, ct);
        if (check is not NoContent) return check;
        if (references.ResolveCreation(scope, intent.ShareRef, revision, creation.DirectoryRef) != target)
            return Results.Conflict();

        var changes = new List<SharePropertyDifference>
        {
            new("name", null, creation.Name),
            new("directory", null, target.Location.Path),
            new("description", null, creation.Description),
            new("readOnly", null, creation.ReadOnly ? "true" : "false"),
            new("enabled", null, creation.Enabled ? "true" : "false"),
            new("guestAllowed", null, creation.GuestAllowed ? "true" : "false")
        };
        foreach (var grant in creation.Permissions)
            changes.Add(new("grant", null, grant.Principal + ":" + (grant.Access == FileShareAccess.Read ? "read" : "readWrite")));
        var blockers = new List<string>();
        if (!creation.Enabled) blockers.Add("disabled_creation_unsupported");
        blockers.Add("creation_publication_unverified");
        var id = references.ReviewId(intent, target.Directory, null, null, changes, blockers, null);
        var preview = new ShareChangePreview(id, references.ExpiresAt(intent.ShareRef), changes, false, true, true, blockers,
            new("apply", ActionAvailability.Denied, blockers[0]));
        return new ShareReviewResult(preview, null, null);
    }
}
