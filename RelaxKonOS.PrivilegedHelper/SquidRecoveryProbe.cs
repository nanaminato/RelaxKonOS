using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.GatewayProxy;

namespace RelaxKonOS.PrivilegedHelper;

internal static partial class SquidOperations
{
    private static readonly JsonSerializerOptions RecoveryJson = new()
    {
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 8
    };

    // Inspect journals separately: failure in one domain cannot erase a positive marker in another.
    internal static async Task<SquidRecoveryInventory> InspectRecoveryAsync(ISquidSource source, SquidMarkerState listener, CancellationToken ct)
    {
        var file = SquidPublicationMatch.Unknown;
        PublicationRecord? pending = null;
        var publication = await InspectAsync(PublicationDirectory, PendingPath, (id, bytes) =>
        {
            var record = JsonSerializer.Deserialize<PublicationRecord>(bytes, RecoveryJson);
            if (record == null || record.OperationId != id || !ValidHash(record.PreviousHash) ||
                !ValidHash(record.CandidateHash)) throw new JsonException();
            if (record.Receipt is not { } receipt) { pending = record; return false; }
            if (receipt.OperationId != id || receipt.CandidateHash != record.CandidateHash ||
                receipt.ObservedHash != (receipt.Applied ? record.CandidateHash : record.PreviousHash))
                throw new JsonException();
            return true;
        });
        if (publication.Journal == SquidJournalState.Pending && pending != null)
        {
            try
            {
                // Existing publications target only squid.conf, even if systemd now points elsewhere.
                var current = await source.ReadAsync(ConfigurationPath, 1024 * 1024, ct);
                var digest = Convert.ToHexStringLower(SHA256.HashData(current.Bytes));
                var previous = digest.Equals(pending.PreviousHash, StringComparison.OrdinalIgnoreCase);
                var candidate = digest.Equals(pending.CandidateHash, StringComparison.OrdinalIgnoreCase);
                file = (previous, candidate) switch
                {
                    (true, true) => SquidPublicationMatch.Identical,
                    (true, false) => SquidPublicationMatch.Previous,
                    (false, true) => SquidPublicationMatch.Candidate,
                    _ => SquidPublicationMatch.Diverged
                };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var lifecycle = await InspectAsync(LifecycleDirectory, LifecyclePendingPath, (id, bytes) =>
        {
            var record = JsonSerializer.Deserialize<LifecycleRecord>(bytes, RecoveryJson);
            if (record == null || record.OperationId != id || !Enum.IsDefined(record.Action)) throw new JsonException();
            return record.Completed;
        });
        var account = await InspectAsync(AccountReceiptDirectory, AccountPendingPath, (id, bytes) =>
        {
            var record = JsonSerializer.Deserialize<AccountRecord>(bytes, RecoveryJson);
            if (record == null || record.OperationId != id || !ValidHash(record.RequestIdentity)) throw new JsonException();
            if (record.Receipt is not { } receipt) return false;
            if (receipt.OperationId != id || receipt.RequestIdentity != record.RequestIdentity ||
                receipt.Problem != null && !KnownAccountProblem(receipt.Problem)) throw new JsonException();
            return true;
        });
        ct.ThrowIfCancellationRequested();
        return new(publication, lifecycle, account, file, listener);

        async Task<SquidRecoveryEvidence> InspectAsync(string directory, string markerPath, Func<Guid, byte[], bool> completed)
        {
            ct.ThrowIfCancellationRequested();
            var marker = SquidMarkerState.Unknown;
            Guid? marked = null;
            try
            {
                var value = await source.ReadAsync(markerPath, 4096, ct);
                marker = SquidMarkerState.Present;
                // The shared configuration marker contains recovery instructions, not an operation ID.
                if (markerPath != PendingPath)
                {
                    if (!Guid.TryParseExact(Encoding.ASCII.GetString(value.Bytes), "D", out var id) || id == Guid.Empty)
                        return new(SquidJournalState.Conflict, marker);
                    marked = id;
                }
            }
            catch (FileNotFoundException) { marker = SquidMarkerState.Missing; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

            try
            {
                IReadOnlyList<string> paths;
                try { paths = await source.MatchAsync(directory + "/*.json", 128, ct); }
                catch (FileNotFoundException) { paths = []; }
                if (paths.Count > 128) return new(SquidJournalState.Unknown, marker);
                Guid? incomplete = null;
                var seen = new HashSet<Guid>();
                foreach (var path in paths)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id) ||
                        id == Guid.Empty || path != directory + "/" + id.ToString("N") + ".json" || !seen.Add(id))
                        return new(SquidJournalState.Conflict, marker);
                    var record = await source.ReadAsync(path, 4096, ct);
                    if (completed(id, record.Bytes)) continue;
                    if (incomplete != null) return new(SquidJournalState.Conflict, marker);
                    incomplete = id;
                }
                if (marked != null && marked != incomplete) return new(SquidJournalState.Conflict, marker);
                return new(incomplete != null ? SquidJournalState.Pending :
                    seen.Count == 0 ? SquidJournalState.NoRecords : SquidJournalState.Recorded, marker);
            }
            catch (JsonException) { return new(SquidJournalState.Conflict, marker); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { return new(SquidJournalState.Unknown, marker); }
        }
    }
}
