using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Server.WebServer.Native;

internal sealed partial class NginxDirectorySource
{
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
            using var transaction = CreateTransaction(0, 0, 0, 0, 0, 10000, null);
            if (transaction.IsInvalid) return SiteExchange.Conflict;
            // Closing an uncommitted transaction discards all staged writes. Close the data
            // handle first but keep the ancestors pinned until commit has returned.
            using (var current = Authorized(path, false, transaction))
            {
                if (current.Identity != expected.Identity || current.Stamp != expected.PathStamp)
                    return SiteExchange.Conflict;
                using var file = new FileStream(current.Handle, FileAccess.ReadWrite);
                if (file.Length != expected.Bytes.Length || Security(file) != expected.Security)
                    return SiteExchange.Conflict;
                var buffer = new byte[expected.Bytes.Length];
                await file.ReadExactlyAsync(buffer, ct);
                if (!buffer.AsSpan().SequenceEqual(expected.Bytes)) return SiteExchange.Conflict;
                file.Position = 0;
                await file.WriteAsync(replacement, ct);
                file.SetLength(replacement.Length);
                file.Flush(true);
                file.Position = 0;
                var candidate = new byte[replacement.Length];
                await file.ReadExactlyAsync(candidate, ct);
                if (!candidate.AsSpan().SequenceEqual(replacement.Span) || Security(file) != expected.Security)
                    return SiteExchange.Conflict;
            }
            ct.ThrowIfCancellationRequested();
            committing = true;
            if (!CommitTransaction(transaction)) return SiteExchange.Unknown;
            var observed = await CaptureAsync(path, CancellationToken.None);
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
