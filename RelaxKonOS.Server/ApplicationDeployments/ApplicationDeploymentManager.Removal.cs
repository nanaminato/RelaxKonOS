using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal sealed partial class ApplicationDeploymentManager
{
    private static readonly IDataProtector RemovalProofs = new EphemeralDataProtectionProvider()
        .CreateProtector("RelaxKonOS.ApplicationDeployments.RetainedRemoval.v2");
    private static readonly RecordRemovalDriver.Selection RetainedInstance = new(
        "application-deployments.instances", "relaxkonos.application-deployments",
        "Remove the retained definition, revision history and secret versions. Preserve all Docker volumes and backups.");
    private sealed record Approval(CatalogRemovalReview Review, string Revision,
        DeploymentUninstallSelection? Selection = null);

    private static IDataProtector Proofs(BusinessRemovalScope scope, bool uninstall) =>
        RemovalProofs.CreateProtector(uninstall ? "uninstall" : "immediate").CreateProtector(scope.Binding);

    private static ApplicationDeploymentException RemovalConflict() =>
        new(ApplicationDeploymentProblemCodes.ResourceConflict);

    internal async Task<CatalogRemovalReview> ReviewRemovalAsync(Guid id, BusinessRemovalScope scope, CancellationToken ct, bool uninstall = false)
    {
        var app = Retained(id);
        var engine = await VerifyRemovalAsync(app, uninstall, ct);
        var approval = InspectRemoval(app, scope, null, null, ct, engine, uninstall);
        return approval.Review with { Proof = Proofs(scope, uninstall)
            .Protect(JsonSerializer.Serialize(approval)) };
    }

    private static Approval Confirm(Guid id, BusinessRemovalScope scope, CatalogRemovalRequest request, bool uninstall)
    {
        if (request is not { Review: { Proof.Length: > 0 and <= 4096 } review }
            || request.ConfirmedApplicationId != id || review.ApplicationId != id || request.ConfirmedName != review.Name)
            throw RemovalConflict();
        Approval? approval;
        try
        {
            approval = JsonSerializer.Deserialize<Approval>(Proofs(scope, uninstall).Unprotect(review.Proof));
        }
        catch (Exception error) when (error is FormatException or CryptographicException or JsonException)
        {
            throw RemovalConflict();
        }
        if (approval?.Review != (review with { Proof = "" }) || (approval.Selection != null) != uninstall)
            throw RemovalConflict();
        return approval;
    }

    internal async Task<DeploymentUninstallSelection> ConfirmUninstallAsync(Guid id, BusinessRemovalScope scope,
        CatalogRemovalRequest request, CancellationToken ct)
    {
        var approval = Confirm(id, scope, request, true);
        if (approval.Review.ExpiresAt <= DateTimeOffset.UtcNow) throw RemovalConflict();
        var app = Retained(id);
        var engine = await VerifyRemovalAsync(app, true, ct);
        return InspectRemoval(app, scope, approval, null, ct, engine, uninstall: true).Selection ?? throw RemovalConflict();
    }

    internal async Task<CatalogRemovalReceipt> ApplyRemovalAsync(Guid id, BusinessRemovalScope scope,
        CatalogRemovalRequest request, Func<bool> authorized, CancellationToken ct)
    {
        var approval = Confirm(id, scope, request, false);
        var review = approval.Review;
        if (!authorized()) throw RemovalConflict();
        if (catalog.RemovalReceipt(id, review.PlanId, scope) is { } prior) return prior;
        if (review.ExpiresAt <= DateTimeOffset.UtcNow) throw RemovalConflict();
        var app = Retained(id);
        var engine = await VerifyRemovalAsync(app, false, ct);
        InspectRemoval(app, scope, approval, authorized, ct, engine, uninstall: false);
        return catalog.RemovalReceipt(id, review.PlanId, scope) ?? throw RemovalConflict();
    }

    private ApplicationRecord Retained(Guid id)
    {
        var app = catalog.Find(id) ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ApplicationNotFound, 404);
        if (app is not { DesiredState: ApplicationDesiredState.Retained, CurrentRevisionId: not null,
            CatalogTemplateId: not null, CatalogTemplateVersion: not null, SourceKind: ApplicationSourceKind.Image,
            ContainerId: null, ContainerName: null, SiteId: null, SiteInstanceId: null,
            Domain: null, PublishedRoute: null } || operations.GetActive(id) is not null || operations.HasUnresolvedOutcome(id))
            throw RemovalConflict();
        return app;
    }

    private ManagedComposeBinding OriginalBinding(ApplicationRecord app)
    {
        if (app.CurrentRevisionId is not { } id || catalog.FindRevision(id) is not { ManagedImages: not null } revision ||
            secrets.ReadCompose(app, revision) is not { } binding) throw RemovalConflict();
        return binding;
    }

    internal Func<Docker.LocalDockerInventoryReader> OpenUninstallInventory { get; init; } =
        Docker.LocalDockerInventoryReader.OpenUninstallEngine;

    private async Task<string> VerifyRemovalAsync(ApplicationRecord app, bool uninstall, CancellationToken ct)
    {
        var binding = app.ManagedCompose ? OriginalBinding(app) : null;
        var claims = binding == null ? null : catalog.ComposeClaims(binding, secrets);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var inventory = await OpenRemovalInventory(budget.Token);
            var engine = await inventory.DetachedDeploymentAsync(app.Id, budget.Token, claims);
            if (engine != (binding?.Engine ?? app.RetainedEngine)) throw RemovalConflict();
            // The offline executor does not inherit the interactive Docker context.
            // Do not issue a ticket for a different daemon behind the system socket.
            if (uninstall)
            {
                using var system = OpenUninstallInventory();
                if (engine != await system.DetachedDeploymentAsync(app.Id, budget.Token, claims)) throw RemovalConflict();
            }
            return engine;
        }
        catch (Exception error) when (!ct.IsCancellationRequested && VolumeReadFailure(error)) { throw RemovalConflict(); }
    }

    private Approval InspectRemoval(ApplicationRecord expected, BusinessRemovalScope scope, Approval? approval,
        Func<bool>? authorized, CancellationToken ct, string engine, bool uninstall)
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
                var volumes = app.ManagedCompose
                    ? catalog.ComposeClaims(OriginalBinding(app), secrets).Length
                    : revisions.SelectMany(r => r.Volumes).Concat(app.Volumes).Select(v => v.Name).Distinct().Count();
                foreach (var field in revisions.SelectMany(r => r.Configuration).Concat(app.Configuration).Where(f => f.IsSecret))
                    if (!secrets.Has(id, field.Name, field.SecretVersion)) throw RemovalConflict();
                var inputs = secrets.InspectRetained(id);
                var stamp = ApplicationDeploymentValidation.Reference(catalog.RemovalStamp(id) + inputs.Stamp + engine);
                var review = new CatalogRemovalReview(approval?.Review.PlanId ?? $"uplan-{Guid.NewGuid():N}", id, app.Name,
                    app.CurrentRevisionId!.Value, revisions.Length, inputs.Count, volumes,
                    approval?.Review.ExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(2), "");
                var selected = uninstall ? catalog.PrepareUninstall(review, scope, secrets, operations, engine) : null;
                result = new(review, stamp, selected);
                if (approval is null) return app;
                if (selected != null)
                {
                    // Re-sealing the same decision generates fresh randomized ciphertext.
                    if (approval.Selection == null || (selected.Ticket == null) != (approval.Selection.Ticket == null)
                        || approval != (result with { Selection = selected with { Ticket = approval.Selection.Ticket } }))
                        throw RemovalConflict();
                    return app;
                }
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
