using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using static RelaxKonOS.Server.WebServer.NativeSiteStage;

namespace RelaxKonOS.Server.WebServer.Native;

internal enum NginxRecordKind { Snapshot, Exchange, Compensation }

internal sealed partial class NginxRecoveryVault
{
    private sealed record Receipt(Guid Operation, NativeSiteProof Proof, SiteDiskEvidence Evidence);

    internal static string RecordName(Guid operation, NginxRecordKind kind) => operation.ToString("N") + (kind switch
    {
        NginxRecordKind.Snapshot => ".sealed",
        NginxRecordKind.Exchange => ".exchange.sealed",
        NginxRecordKind.Compensation => ".compensation.sealed",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    });

    private static SiteDiskEvidence Expected(NativeSiteProof proof, NginxGraphBinding graph, bool original) =>
        new(proof.FileHash, original ? proof.OriginalHash : proof.CandidateHash,
            original ? proof.GraphHash : graph.CandidateRevision);

    internal async Task<SiteDiskEvidence?> ObserveAsync(NginxRecoveryImage snapshot, NginxDirectorySource source,
        NginxFileImage current, CancellationToken ct)
    {
        source.RequireSeparateStorage(_directory);
        if (current.Security != snapshot.Original.Security || current.PathStamp != snapshot.Original.PathStamp)
            return null;
        var observed = await new NginxConfigurationReader(source, _clock)
            .ReadGraphAsync(snapshot.Graph.InstanceStamp, snapshot.Graph.Entry, ct);
        if (observed.Revision == null || !observed.FileIdentities.Contains(current.Identity)) return null;
        var after = await source.CaptureAsync(snapshot.Path, ct);
        if (after.Identity != current.Identity || after.PathStamp != current.PathStamp
            || after.Security != current.Security || !after.Bytes.AsSpan().SequenceEqual(current.Bytes)) return null;
        return new(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(current.Identity))),
            Convert.ToHexStringLower(SHA256.HashData(current.Bytes)), observed.Revision);
    }

    internal async Task<bool> RecordExchangeAsync(NginxRecoveryImage snapshot, NginxDirectorySource source,
        NginxFileImage current, bool restore, CancellationToken ct)
    {
        var observed = await ObserveAsync(snapshot, source, current, ct);
        if (observed == null || observed != Expected(snapshot.Proof, snapshot.Graph, restore)) return false;
        if (restore) await ReadExchangeAsync(snapshot.Operation, snapshot.Proof, snapshot.Graph, false, ct);
        var kind = restore ? NginxRecordKind.Compensation : NginxRecordKind.Exchange;
        var protector = For(snapshot.Operation).CreateProtector(kind.ToString());
        var receipt = new Receipt(snapshot.Operation, snapshot.Proof, observed);
        var bytes = protector.Protect(JsonSerializer.SerializeToUtf8Bytes(receipt));
        await _storage.WriteProtectedAsync(_directory, snapshot.Operation, kind, bytes, ct);
        return await ReadExchangeAsync(snapshot.Operation, snapshot.Proof, snapshot.Graph, restore, ct) == observed;
    }

    internal async Task<SiteDiskEvidence> ReadExchangeAsync(Guid id, NativeSiteProof proof, NginxGraphBinding graph,
        bool restore, CancellationToken ct)
    {
        var kind = restore ? NginxRecordKind.Compensation : NginxRecordKind.Exchange;
        var protectedFile = await _storage.ReadAsync(Path.Combine(_directory, RecordName(id, kind)), 16384, ct);
        var bytes = For(id).CreateProtector(kind.ToString()).Unprotect(protectedFile.Bytes.ToArray());
        var receipt = JsonSerializer.Deserialize<Receipt>(bytes);
        if (receipt == null || receipt.Operation != id || receipt.Proof != proof
            || receipt.Evidence != Expected(proof, graph, restore)) throw new InvalidDataException("nginx.receipt");
        return receipt.Evidence;
    }

    internal bool CompensationAbsent(Guid operation)
    {
        _storage.IdentifyDirectory(_directory);
        try
        {
            _ = File.GetAttributes(Path.Combine(_directory, RecordName(operation, NginxRecordKind.Compensation)));
            return false;
        }
        catch (FileNotFoundException)
        {
            _storage.IdentifyDirectory(_directory);
            return true;
        }
    }

    internal async Task<bool> MatchesExchangeAsync(Guid id, NginxDirectorySource source, NginxPlannedChange plan,
        bool original, CancellationToken ct)
    {
        if (!original && !CompensationAbsent(id)) return false;
        var receipt = await ReadExchangeAsync(id, NativeSiteProof.From(plan), plan.Graph, original, ct);
        var graph = await new NginxConfigurationReader(source, _clock)
            .ReadGraphAsync(plan.Graph.InstanceStamp, plan.Graph.Entry, ct);
        return graph.Revision == receipt.GraphHash;
    }
}

// The execution provider must re-establish the approved instance and verify service state,
// entry validation, outstanding dispatches and any reload and business evidence independently.
internal sealed record NginxRecoveryStatus(bool Running, bool EntryValid, bool Quiescent,
    SiteReload Reload, string? ReloadGraphHash, bool? RoutesVerified);

internal interface INginxRecoveryStatusReader
{
    Task<NginxRecoveryStatus?> InspectAsync(NginxRecoveryImage image, SiteDiskEvidence current, CancellationToken ct);
}

internal sealed class NginxLocalRecovery(NginxDirectorySource source, NginxRecoveryVault vault,
    INginxRecoveryStatusReader reader) : INativeSiteRecovery
{
    public async Task<SiteRecoveryEvidence?> InspectAsync(Guid operationId, NativeSiteProof proof,
        NativeSiteStage interruptedAt, CancellationToken ct)
    {
        var snapshot = await vault.ReadAsync(operationId, proof, ct);
        var original = interruptedAt is Restoring or RestoredDisk or RestoringService;
        // Never infer an unattempted exchange from missing or unreadable records.
        if (!original && !vault.CompensationAbsent(operationId)) return null;
        var exchange = await vault.ReadExchangeAsync(operationId, proof, snapshot.Graph, false, ct);
        var compensation = original ? await vault.ReadExchangeAsync(operationId, proof, snapshot.Graph, true, ct) : null;
        async Task<SiteDiskEvidence?> Observe() =>
            await vault.ObserveAsync(snapshot, source, await source.CaptureAsync(snapshot.Path, ct), ct);
        var current = await Observe();
        if (current == null || current != (compensation ?? exchange)) return null;
        var status = await reader.InspectAsync(snapshot, current, ct);
        if (status == null || current != await Observe() || !original && !vault.CompensationAbsent(operationId)) return null;
        return new(operationId, proof, current, exchange, compensation, true, status.Running,
            status.EntryValid, status.Quiescent, status.Reload, status.ReloadGraphHash, status.RoutesVerified);
    }
}
