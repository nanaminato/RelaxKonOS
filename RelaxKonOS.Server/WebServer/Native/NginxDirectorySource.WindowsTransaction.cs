using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Server.WebServer.Native;

internal sealed record NginxRecoveryImage(Guid Operation, NativeSiteProof Proof, string Path,
    NginxFileImage Original, NginxGraphBinding Graph, DateTimeOffset CapturedAt);

internal sealed partial class NginxDirectorySource
{
    // Never expose a truncated key, pending snapshot or receipt to an independent
    // reader. CREATE_NEW also prevents a replay from replacing a committed record.
    [SupportedOSPlatform("windows")]
    internal void CreateWindowsJournalFile(string path, byte[] contents, Action verifyRoot)
    {
        if (contents.Length == 0) throw new InvalidDataException();
        using var parent = Authorized(Path.GetDirectoryName(Validate(path))!, true);
        try
        {
            using var transaction = CreateTransaction(0, 0, 0, 0, 0, 10000, null);
            if (transaction.IsInvalid) throw new IOException("nginx.journal_transaction_unavailable");
            using (var handle = CreateFileTransactedW(path, 0x40000000, 0, 0, 1, 0x80200000, 0, transaction, 0, 0))
            {
                if (handle.IsInvalid) throw new IOException("nginx.journal_create_failed");
                using var file = new FileStream(handle, FileAccess.Write);
                file.Write(contents);
                file.Flush(true);
            }
            verifyRoot();
            if (!CommitTransaction(transaction)) throw new IOException("nginx.journal_commit_unconfirmed");
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new IOException("nginx.journal_transaction_unavailable", e);
        }
    }

    // Optional NTFS-only execution primitive. TxF is not guaranteed to be available.
    // No nontransactional replacement is safe as a fallback for a failed conditional write.
    [SupportedOSPlatform("windows")]
    internal async Task<SiteExchange> ExchangeWindowsAsync(NginxRecoveryImage snapshot, NginxFileImage expected,
        ReadOnlyMemory<byte> replacement, bool restore, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var original = snapshot.Original;
        var proof = snapshot.Proof;
        if (!proof.Matches(original) || snapshot.Operation == Guid.Empty
            || replacement.Length is <= 0 or > 16 * 1024 * 1024
            || original.Identity != expected.Identity || original.PathStamp != expected.PathStamp
            || original.Security != expected.Security || (restore
                ? !proof.IsCandidate(expected.Bytes) || !replacement.Span.SequenceEqual(original.Bytes)
                : !expected.Bytes.AsSpan().SequenceEqual(original.Bytes) || !proof.IsCandidate(replacement.Span)))
            return SiteExchange.Conflict;

        var committing = false;
        try
        {
            var path = Validate(snapshot.Path);
            using var parents = Authorized(Path.GetDirectoryName(path)!, true);
            using var graph = new TransactionGraph(this, snapshot);
            var before = restore ? snapshot.Graph.CandidateRevision : proof.GraphHash;
            var after = restore ? proof.GraphHash : snapshot.Graph.CandidateRevision;
            using var transaction = CreateTransaction(0, 0, 0, 0, 0, 10000, null);
            if (transaction.IsInvalid) return SiteExchange.Conflict;
            // Closing an uncommitted transaction discards all staged writes. Close the data
            // handle first but keep the ancestors pinned until commit has returned.
            using (var current = Authorized(path, false, target => OpenTransactionalTarget(target, transaction)))
            {
                if (current.Identity != expected.Identity || current.Stamp != expected.PathStamp)
                    return SiteExchange.Conflict;
                using var file = new FileStream(current.Handle, FileAccess.ReadWrite);
                if (file.Length != expected.Bytes.Length || Security(file) != expected.Security)
                    return SiteExchange.Conflict;
                var buffer = new byte[expected.Bytes.Length];
                await file.ReadExactlyAsync(buffer, ct);
                if (!buffer.AsSpan().SequenceEqual(expected.Bytes)
                    || !await graph.VerifyAsync(buffer, before, ct)) return SiteExchange.Conflict;
                file.Position = 0;
                await file.WriteAsync(replacement, ct);
                file.SetLength(replacement.Length);
                file.Flush(true);
                file.Position = 0;
                var candidate = new byte[replacement.Length];
                await file.ReadExactlyAsync(candidate, ct);
                if (!candidate.AsSpan().SequenceEqual(replacement.Span) || Security(file) != expected.Security
                    || !await graph.VerifyAsync(candidate, after, ct))
                    return SiteExchange.Conflict;
            }
            ct.ThrowIfCancellationRequested();
            committing = true;
            if (!CommitTransaction(transaction)) return SiteExchange.Unknown;
            var observed = await CaptureAsync(path, CancellationToken.None);
            if (!await graph.VerifyAsync(observed.Bytes, after, CancellationToken.None)) return SiteExchange.Unknown;
            return observed.Identity == expected.Identity && observed.PathStamp == expected.PathStamp
                && observed.Security == expected.Security && observed.Bytes.AsSpan().SequenceEqual(replacement.Span)
                ? SiteExchange.Applied : SiteExchange.Unknown;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
            or InvalidDataException or DllNotFoundException or EntryPointNotFoundException)
        {
            return committing ? SiteExchange.Unknown : SiteExchange.Conflict;
        }
    }

    [SupportedOSPlatform("windows")]
    private sealed class TransactionGraph(NginxDirectorySource source, NginxRecoveryImage snapshot)
        : INginxSource, IDisposable
    {
        private readonly Dictionary<string, Opened> _files = new(StringComparer.Ordinal);
        private int _handles;
        private bool _visited;
        private ReadOnlyMemory<byte> _bytes;

        internal async Task<bool> VerifyAsync(ReadOnlyMemory<byte> bytes, string revision, CancellationToken ct)
        {
            _visited = false;
            _bytes = bytes;
            var graph = await new NginxConfigurationReader(this, TimeProvider.System)
                .ReadGraphAsync(snapshot.Graph.InstanceStamp, snapshot.Graph.Entry, ct);
            return _visited && graph.Revision != null && graph.Revision == revision;
        }

        public ValueTask<NginxFile> ReadAsync(string path, int remainingBytes, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (path == snapshot.Path)
            {
                _visited = true;
                if (_bytes.Length > remainingBytes) throw new InvalidDataException();
                return ValueTask.FromResult(new NginxFile(snapshot.Original.Identity, snapshot.Original.PathStamp, _bytes));
            }
            Pin(path, false);
            return source.ReadAsync(path, remainingBytes, ct);
        }

        public ValueTask<NginxMatches> MatchAsync(string pattern, int remainingEntries, CancellationToken ct)
        {
            Pin(Path.GetDirectoryName(pattern) ?? throw new InvalidDataException(), true);
            return source.MatchAsync(pattern, remainingEntries, ct);
        }

        private void Pin(string path, bool folder)
        {
            if (_files.ContainsKey(path)) return;
            var opened = source.Authorized(path, folder);
            _files.Add(path, opened);
            _handles += opened.Handles.Count;
            if (_handles > 4096) throw new IOException("nginx.handle_budget");
        }

        public void Dispose()
        {
            foreach (var opened in _files.Values) opened.Dispose();
            _files.Clear();
        }
    }

    [SupportedOSPlatform("windows")]
    private static SafeFileHandle OpenTransactionalTarget(string path, SafeFileHandle transaction) =>
        // GENERIC_READ | GENERIC_WRITE, exclusive, OPEN_EXISTING, OPEN_REPARSE_POINT | WRITE_THROUGH.
        CreateFileTransactedW(path, 0xc0000000, 0, 0, 3, 0x80200000, 0, transaction, 0, 0);

    [DllImport("KtmW32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateTransaction(nint attributes, nint unitOfWork, uint options,
        uint isolation, uint flags, uint timeout, string? description);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileTransactedW(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template, SafeFileHandle transaction, nint miniVersion, nint extended);

    [DllImport("KtmW32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool CommitTransaction(SafeFileHandle transaction);
}
