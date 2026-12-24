using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Tunnels;

internal sealed record FrpcTargetRow(Guid Generation, int Owner, string Service, int Rights, long Expires)
{
    internal FrpcTarget Target => new((FrpcOwner)Owner, Service);
    internal bool CanBind => (Rights & (int)FrpcAccess.Bind) != 0;
    internal bool CanPublish => (Rights & (int)FrpcAccess.Publish) != 0;
}

internal sealed partial class FrpcAccessStore
{
    internal async Task<IReadOnlyList<FrpcDraftDto>> DraftsAsync(ObservationScope scope, CancellationToken ct)
    {
        Principal(scope);
        var user = scope.SubjectId.ToString("D");
        return await db.TunnelServerProfiles.AsNoTracking().Where(p => p.UserId == user)
            .OrderBy(p => p.Name).Select(p => new FrpcDraftDto(p.Id, p.Name, p.Revision, p.AuthKind))
            .ToListAsync(ct);
    }

    internal async Task<List<FrpcTargetRow>> TargetsAsync(ObservationScope scope, CancellationToken ct)
    {
        var principal = Principal(scope);
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var rows = await db.Database.SqlQuery<FrpcTargetRow>($"""
            SELECT Generation,Owner,Service,Rights,Expires FROM frpc_grants
            WHERE Principal={principal} AND Expires>{now} ORDER BY Generation LIMIT 65
            """).ToListAsync(ct);
        if (rows.Count > 64) throw new IOException("frpc.target_limit");
        foreach (var row in rows)
        {
            TargetId(row.Target);
            if (row.Generation == Guid.Empty || (row.Rights & ~(int)All) != 0 ||
                (row.Rights & (int)FrpcAccess.Read) == 0) throw new UnauthorizedAccessException();
        }
        return rows;
    }

    internal async Task AuditReadAsync(ObservationScope scope, FrpcTargetRow row, CancellationToken ct)
    {
        if ((await GrantAsync(scope, row.Target, ct))?.Generation != row.Generation)
            throw new UnauthorizedAccessException();
        await AuditAsync(scope, "frpc.observe", TargetId(row.Target), ct);
    }
}

internal sealed partial class FrpcObserver
{
    private string Locator(ObservationScope scope, FrpcTargetRow row, string nativeRef) =>
        Convert.ToHexString(HMACSHA256.HashData(secret, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "frpc/locator/v1", scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId,
            scope.SessionId, scope.AppId, row.Generation, row.Owner, row.Service, nativeRef
        })));

    internal async Task<FrpcTargetRow?> LocateAsync(FrpcAccessStore store, ObservationScope scope,
        string reference, CancellationToken ct)
    {
        if (!FrpcInstanceDto.ValidReference(reference)) return null;
        var rows = await store.TargetsAsync(scope, ct);
        return rows.SingleOrDefault(row => Locator(scope, row, reference[64..]) == reference[..64]);
    }

    internal async Task<Observation<FrpcInstanceDto>> InventoryAsync(FrpcAccessStore store,
        ObservationScope scope, bool manage, Func<Task<bool>> current, CancellationToken ct)
    {
        var rows = await store.TargetsAsync(scope, ct);
        var items = new List<FrpcInstanceDto>();
        var issues = new List<ObservationIssue>();
        const string source = "frpc.instances";
        foreach (var row in rows)
        {
            if (!await current()) throw new UnauthorizedAccessException();
            var view = await ReadAsync(scope, row.Target, store.AuthorizeAsync, null, ct);
            if (view == null)
            {
                issues.Add(new(source, "frpc.instanceUnavailable", true));
                continue;
            }
            var binding = await store.BindingAsync(scope, row.Target, ct);
            var origin = row.Target.Owner switch
            {
                FrpcOwner.ServerChild => FrpcInstanceOrigin.ServerChild,
                FrpcOwner.WindowsComponent => FrpcInstanceOrigin.WindowsComponent,
                FrpcOwner.LinuxSystemd => FrpcInstanceOrigin.LinuxSystemd,
                _ => throw new InvalidDataException()
            };
            var bind = ActionDecisionEvaluator.Evaluate("frpc.bind", manage && row.CanBind, true, true,
                binding != null ? "frpc.alreadyBound" : null);
            var unbind = ActionDecisionEvaluator.Evaluate("frpc.unbind", manage && row.CanBind, true, true,
                binding == null ? "frpc.notBound" : null);
            var publish = ActionDecisionEvaluator.Evaluate("frpc.publish", manage && row.CanPublish, true, true,
                binding == null ? "frpc.notBound" : view.ConfigurationGap ? "frpc.configurationGap" :
                !view.PublicationConfigured && publication?.SupportsPublication(row.Target) != true ? "frpc.publicationUnavailable" : null);
            items.Add(new(Locator(scope, row, view.Instance.InstanceRef) + view.Instance.InstanceRef, view.Instance.Revision, origin,
                view.ConfigurationGap, bind, unbind, publish, binding == null ? null : new(binding.Id, binding.ProfileId, binding.ProfileRevision)));
            if (view.ConfigurationGap) issues.Add(new(source, "frpc.configurationGap", false));
            await store.AuditReadAsync(scope, row, ct);
        }
        if (!rows.SequenceEqual(await store.TargetsAsync(scope, ct))) throw new UnauthorizedAccessException();
        var status = items.Count == 0 && issues.Count != 0 ? ObservationSourceStatus.Failed : ObservationSourceStatus.Succeeded;
        return new(ObservationSummary.Create(DateTimeOffset.UtcNow, [new(source, status, issues.Distinct().ToArray())]), items);
    }
}
