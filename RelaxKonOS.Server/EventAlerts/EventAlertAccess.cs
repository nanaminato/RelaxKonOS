using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.EventAlerts;

/// <summary>One projection only. Never reuse a permission decision across audit, commit or response.</summary>
internal sealed class EventAlertAccess(HttpContext http)
{
    private readonly IServerModeResolver mode = http.RequestServices.GetRequiredService<IServerModeResolver>();
    private readonly IAuthorizationService authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
    private readonly Dictionary<string, bool> policies = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, bool> tunnels = new();
    private readonly ClaimsPrincipal actor = http.User;
    private static readonly RemediationTargetDto Restricted = new(RemediationTargetKind.None);

    private async Task<bool> AllowedAsync(string policy)
    {
        if (!policies.TryGetValue(policy, out var allowed))
            policies[policy] = allowed = (await authorization.AuthorizeAsync(actor, http, policy)).Succeeded;
        return allowed;
    }

    internal Task<bool> CanReadAsync(OperationalAlertDto alert) => CanReadAsync(alert.Type, alert.RemediationTarget);

    private async Task<bool> CanReadAsync(string type, RemediationTargetDto target, OperationalEventSource? source = null)
    {
        if (!ReferenceEquals(actor, http.User) || !EventAlertCatalog.TryGet(type, out var definition) ||
            source != null && source != definition.Source || definition.TargetKind != target.Kind ||
            target.ResourceId is not Guid id || id == Guid.Empty) return false;

        return definition.Source switch
        {
            OperationalEventSource.Deployment => mode.Supports(ServerHostFeature.ApplicationDeployments) &&
                await AllowedAsync(ApplicationDeploymentEndpoints.ReadPolicy),
            OperationalEventSource.Guardian => await AllowedAsync(ProcessGuardianEndpoints.ReadPolicy),
            OperationalEventSource.Certificate => mode.Supports(ServerHostFeature.Certificates) &&
                await AllowedAsync(CertificateEndpoints.ReadPolicy),
            OperationalEventSource.Docker => mode.Supports(ServerHostFeature.Docker) &&
                await AllowedAsync(ObservationPolicy.Docker.ReadPolicy),
            OperationalEventSource.Tunnel => mode.Supports(ServerHostFeature.Tunnels) &&
                await AllowedAsync(ObservationPolicy.Tunnels.ReadPolicy) && await OwnsTunnelAsync(id),
            OperationalEventSource.EventCenter => await AllowedAsync(EventAlertEndpoints.ReadPolicy),
            _ => false
        };
    }

    private async Task<bool> OwnsTunnelAsync(Guid id)
    {
        if (tunnels.TryGetValue(id, out var allowed)) return allowed;
        var owner = actor.FindFirstValue(ClaimTypes.NameIdentifier) ?? actor.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(owner)) return false;
        var db = http.RequestServices.GetRequiredService<RelaxKonOsDbContext>();
        return tunnels[id] = await (from definition in db.TunnelDefinitions.AsNoTracking()
                      join profile in db.TunnelServerProfiles.AsNoTracking() on definition.ServerProfileId equals profile.Id
                      where definition.Id == id && definition.UserId == owner && profile.UserId == owner
                      select definition.Id).AnyAsync(http.RequestAborted);
    }

    internal async Task<object?> ProjectAsync(object? result)
    {
        if (result is not IValueHttpResult value) return result;
        switch (value.Value)
        {
            case EventAlertPageDto<OperationalAlertDto> page:
            {
                var items = page.Items.ToArray();
                for (var i = 0; i < items.Length; i++)
                    if (!await CanReadAsync(items[i]))
                        items[i] = items[i] with { RemediationTarget = Restricted, AcknowledgedByReference = null,
                            AcknowledgedAt = null, ResolutionReason = null, LastEventId = Guid.Empty };
                return Results.Ok(page with { Items = items });
            }
            case EventAlertPageDto<OperationalEventDto> page:
            {
                var items = page.Items.ToArray();
                for (var i = 0; i < items.Length; i++)
                {
                    var row = items[i];
                    if (!await CanReadAsync(row.Type, row.RemediationTarget, row.Source))
                        items[i] = row with { RemediationTarget = Restricted, CorrelationId = Guid.Empty, OperationId = null,
                            ResourceReference = "", ResourceType = "", Evidence = null };
                }
                return Results.Ok(page with { Items = items });
            }
            case OperationalAlertDetailDto detail:
                if (!await CanReadAsync(detail.Alert)) return Results.Forbid();
                foreach (var row in detail.Events)
                    if (row.Type != detail.Alert.Type || row.RemediationTarget.ResourceId != detail.Alert.RemediationTarget.ResourceId ||
                        !await CanReadAsync(row.Type, row.RemediationTarget, row.Source)) return Results.Forbid();
                break;
            case OperationalAlertDto alert when !await CanReadAsync(alert):
                return Results.Forbid();
        }
        return result;
    }
}
