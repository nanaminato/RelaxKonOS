using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal sealed partial class ApplicationDeploymentManager
{
    private static readonly IDataProtector RemovalProofs = new EphemeralDataProtectionProvider()
        .CreateProtector("RelaxKonOS.ApplicationDeployments.RetainedRemoval.v1");
    private static readonly RecordRemovalDriver.Selection RetainedInstance = new(
        "application-deployments.instances", "relaxkonos.application-deployments",
        "Remove the retained definition, revision history and secret versions. Preserve all Docker volumes and backups.");
    private sealed record Approval(CatalogRemovalReview Review, string Revision);

    private static ApplicationDeploymentException RemovalConflict() =>
        new(ApplicationDeploymentProblemCodes.ResourceConflict);

    internal async Task<CatalogRemovalReview> ReviewRemovalAsync(Guid id, BusinessRemovalScope scope, CancellationToken ct)
    {
        var app = Retained(id);
        await runtime.RequireDetachedAsync(id, ct);
        var approval = InspectRemoval(app, scope, null, null, ct);
        return approval.Review with { Proof = RemovalProofs.CreateProtector(scope.Binding)
            .Protect(JsonSerializer.Serialize(approval)) };
    }

    internal async Task<CatalogRemovalReceipt> ApplyRemovalAsync(Guid id, BusinessRemovalScope scope,
        CatalogRemovalRequest request, Func<bool> authorized, CancellationToken ct)
    {
        if (request is not { Review: { Proof.Length: > 0 and <= 4096 } review }
            || request.ConfirmedApplicationId != id || review.ApplicationId != id || request.ConfirmedName != review.Name)
            throw RemovalConflict();
        Approval? approval;
        try
        {
            approval = JsonSerializer.Deserialize<Approval>(RemovalProofs.CreateProtector(scope.Binding).Unprotect(review.Proof));
        }
        catch (Exception error) when (error is FormatException or CryptographicException or JsonException)
        {
            throw RemovalConflict();
        }
        if (approval?.Review != (review with { Proof = "" }) || !authorized()) throw RemovalConflict();
        if (catalog.RemovalReceipt(id, review.PlanId, scope) is { } prior) return prior;
        if (review.ExpiresAt <= DateTimeOffset.UtcNow) throw RemovalConflict();
        var app = Retained(id);
        await runtime.RequireDetachedAsync(id, ct);
        InspectRemoval(app, scope, approval, authorized, ct);
        return catalog.RemovalReceipt(id, review.PlanId, scope) ?? throw RemovalConflict();
    }

    private ApplicationRecord Retained(Guid id)
    {
        var app = catalog.Find(id) ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ApplicationNotFound, 404);
        if (app is not { DesiredState: ApplicationDesiredState.Retained, CurrentRevisionId: not null,
            CatalogTemplateId: not null, CatalogTemplateVersion: not null, SourceKind: ApplicationSourceKind.Image,
            ManagedCompose: false, ContainerId: null, ContainerName: null, SiteId: null, SiteInstanceId: null,
            Domain: null, PublishedRoute: null } || operations.GetActive(id) is not null || operations.HasUnresolvedOutcome(id))
            throw RemovalConflict();
        return app;
    }

    private Approval InspectRemoval(ApplicationRecord expected, BusinessRemovalScope scope, Approval? approval,
        Func<bool>? authorized, CancellationToken ct)
    {
        var id = expected.Id;
        Approval? result = null;
        try
        {
            // Use the same lock order as definition writes. The catalog lock also excludes
            // admission of a reinstall until the receipt and both ledgers have committed.
            secrets.WithDefinition(() => catalog.WithApplication(id, app =>
            {
                ct.ThrowIfCancellationRequested();
                if (app != expected || Retained(id) != app) throw RemovalConflict();
                var revisions = catalog.ReadRevisions(id);
                if (!revisions.Any(r => r.Id == app.CurrentRevisionId && r.CatalogTemplateId == app.CatalogTemplateId
                        && r.CatalogTemplateVersion == app.CatalogTemplateVersion)
                    || revisions.Any(r => r.SourceKind != ApplicationSourceKind.Image || r.SiteId != null))
                    throw RemovalConflict();
                var volumes = revisions.SelectMany(r => r.Volumes).Concat(app.Volumes).Select(v => v.Name).Distinct().Count();
                foreach (var field in revisions.SelectMany(r => r.Configuration).Concat(app.Configuration).Where(f => f.IsSecret))
                    if (!secrets.Has(id, field.Name, field.SecretVersion)) throw RemovalConflict();
                var inputs = secrets.InspectRetained(id);
                var stamp = ApplicationDeploymentValidation.Reference(catalog.RemovalStamp(id) + inputs.Stamp);
                var review = new CatalogRemovalReview(approval?.Review.PlanId ?? $"uplan-{Guid.NewGuid():N}", id, app.Name,
                    app.CurrentRevisionId!.Value, revisions.Length, inputs.Count, volumes,
                    approval?.Review.ExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(2), "");
                result = new(review, stamp);
                if (approval is null) return app;
                if (approval != result || authorized is null) throw RemovalConflict();

                int Remove()
                {
                    if (!authorized() || review.ExpiresAt <= DateTimeOffset.UtcNow) return 0;
                    ct.ThrowIfCancellationRequested();
                    secrets.CommitRetainedRemoval(new(review.PlanId, id, DateTimeOffset.UtcNow), scope);
                    return 1;
                }
                if (!RecordRemovalDriver.Execute(review.PlanId, review.ExpiresAt, approval.Revision, stamp, 1,
                    Remove, authorized, ct, RetainedInstance)) throw RemovalConflict();
                return app;
            }));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw RemovalConflict();
        }
        return result ?? throw RemovalConflict();
    }
}
