using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.GatewayProxy;

internal sealed class SquidRecoveryProbeChecks : ISquidSource
{
    private const string Root = "/etc/squid/";
    private readonly Dictionary<string, byte[]> files = [];
    private string? denied;
    private bool overflow;
    public Task<SquidSourceFile> ReadAsync(string path, int remainingBytes, CancellationToken ct)
    {
        if (path.EndsWith(".passwd") || path.Contains("users.json") || path.EndsWith(".lock")) throw new Exception("Private read");
        if (path == denied) throw new UnauthorizedAccessException();
        if (!files.TryGetValue(path, out var bytes)) throw new FileNotFoundException();
        if (bytes.Length > remainingBytes) throw new SquidSourceLimitException();
        return Task.FromResult(new SquidSourceFile(path, bytes));
    }

    public Task<IReadOnlyList<string>> MatchAsync(string pattern, int remainingFiles, CancellationToken ct)
    {
        if (overflow && pattern.Contains("publications")) throw new SquidSourceLimitException();
        return Task.FromResult<IReadOnlyList<string>>(files.Keys.Where(p => p.StartsWith(pattern[..^6], StringComparison.Ordinal)
            && p.EndsWith(".json", StringComparison.Ordinal)).ToArray());
    }

    internal static async Task RunAsync()
    {
        var source = new SquidRecoveryProbeChecks();
        async Task<SquidRecoveryInventory> Inspect()
        {
            var before = JsonSerializer.Serialize(source.files);
            var result = await SquidOperations.InspectRecoveryAsync(source, default);
            result.OnDeserialized();
            if (before != JsonSerializer.Serialize(source.files)) throw new Exception("Squid recovery wrote files");
            return result;
        }
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
        var empty = await Inspect();
        Check(empty.Publication is { Journal: SquidJournalState.NoRecords, Marker: SquidMarkerState.Missing }
            && empty.CurrentFile == SquidPublicationMatch.Unknown, "Missing evidence promoted");
        var id = Guid.NewGuid();
        var hash = Convert.ToHexStringLower(SHA256.HashData("next"u8));
        var old = Convert.ToHexStringLower(SHA256.HashData("previous"u8));
        var path = Root + "relaxkonos-publications/" + id.ToString("N") + ".json";
        var operation = new { OperationId = id, CandidateHash = hash, PreviousHash = old,
            AdoptExisting = false, Receipt = (SquidPublicationReceipt?)null };
        source.files[path] = JsonSerializer.SerializeToUtf8Bytes(operation);
        foreach (var (text, state) in new[] { ("previous", SquidPublicationMatch.Previous),
            ("next", SquidPublicationMatch.Candidate), ("external", SquidPublicationMatch.Diverged) })
        {
            source.files[Root + "squid.conf"] = Encoding.UTF8.GetBytes(text);
            var pending = await Inspect();
            Check(pending.Publication.Journal == SquidJournalState.Pending && pending.CurrentFile == state,
                "Unmarked publication or file comparison lost");
        }
        source.files[Root + "relaxkonos.pending"] = "private recovery text"u8.ToArray();
        source.files[Root + "relaxkonos-lifecycle.pending"] = Encoding.ASCII.GetBytes(id.ToString("D"));
        source.files[Root + "relaxkonos-lifecycle/" + id.ToString("N") + ".json"] =
            JsonSerializer.SerializeToUtf8Bytes(new { OperationId = id, Action = SquidServiceAction.Stop, Completed = false });
        source.files[Root + "relaxkonos-account.pending"] = Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("D"));
        source.files[Root + "relaxkonos-account-operations/" + id.ToString("N") + ".json"] =
            JsonSerializer.SerializeToUtf8Bytes(new { OperationId = id, RequestIdentity = hash, Receipt = (SquidAccountReceipt?)null });
        var mixed = await Inspect();
        Check(mixed.Lifecycle.Journal == SquidJournalState.Pending && mixed.Account.Journal == SquidJournalState.Conflict &&
            mixed.Publication.Marker == SquidMarkerState.Present, "Mixed recovery domains conflated");
        var wire = JsonSerializer.Serialize(mixed);
        Check(!wire.Contains(hash) && !wire.Contains("private") && !wire.Contains(id.ToString()) &&
            JsonSerializer.Deserialize<SquidRecoveryInventory>(wire) == mixed, "Private evidence escaped");
        source.files[path] = JsonSerializer.SerializeToUtf8Bytes(operation with { Receipt = new(id, hash, hash, true) });
        Check((await Inspect()).Publication is { Journal: SquidJournalState.Recorded, Marker: SquidMarkerState.Present },
            "Stale marker erased by receipt");
        source.files[path] = JsonSerializer.SerializeToUtf8Bytes(operation with { Receipt = new(id, hash, old, true) });
        Check((await Inspect()).Publication.Journal == SquidJournalState.Conflict, "Invalid publication receipt trusted");
        source.files[path] = "{"u8.ToArray();
        Check((await Inspect()).Publication.Journal == SquidJournalState.Conflict, "Malformed journal accepted");
        source.denied = path;
        Check((await Inspect()).Publication is { Journal: SquidJournalState.Unknown, Marker: SquidMarkerState.Present },
            "Unreadable journal hid positive marker");
        source.denied = Root + "relaxkonos.pending";
        source.overflow = true;
        Check((await Inspect()).Publication is { Journal: SquidJournalState.Unknown, Marker: SquidMarkerState.Unknown },
            "Scan limit or denied marker treated as absent");
        try { await SquidOperations.InspectRecoveryAsync(source, new CancellationToken(true)); throw new Exception("Ignored cancellation"); }
        catch (OperationCanceledException) { }
        Console.WriteLine("PASS Squid read-only publication, lifecycle and account recovery evidence, drift and missing markers.");
    }
}
