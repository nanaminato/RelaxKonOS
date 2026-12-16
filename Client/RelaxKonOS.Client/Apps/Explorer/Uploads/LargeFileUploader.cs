using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer.Uploads;

/// <summary>What one file needs to be uploaded: where it comes from, where it goes, and how big it is.</summary>
public sealed record LargeFileUploadRequest(
    string SourcePath,
    string TargetDirectoryPath,
    string FileName,
    long Length,
    DateTimeOffset LastWriteUtc);

/// <summary>
/// Progress of one large upload, split the way the number is actually known: bytes the server has
/// confirmed, and bytes of the current chunk already handed to the socket. A caller that shows
/// <c>confirmed + inFlight</c> never displays more than the server can already have, which is what stops
/// the bar from filling up while the data is still local.
/// </summary>
/// <param name="Reconciling">True while the client is re-reading the offset after a doubt. Callers should
/// say "checking with the server" rather than moving the bar backwards.</param>
public sealed record LargeFileUploadProgress(long ConfirmedBytes, long InFlightBytes, bool Reconciling);

/// <summary>Uploads one file through the resumable session protocol.</summary>
public interface ILargeFileUploader
{
    Task<FileEntryDto> UploadAsync(LargeFileUploadRequest request,
        Func<IReadOnlyList<string>, FileElevationCapability, Task<bool>> requestElevation,
        Action<LargeFileUploadProgress>? progress, CancellationToken ct = default);
}

/// <summary>Only the stable journal key survives a login. In-flight work belongs to the exact login instance.</summary>
public sealed record UploadBinding(string JournalKey, object Login);

/// <summary>
/// Drives one session from "nothing sent" to "file exists on the server".
/// </summary>
/// <remarks>
/// The rules that make resumption exact, and that this type exists to enforce:
/// <list type="bullet">
/// <item>Any doubt about what the server received is resolved by asking it (<see cref="IExplorerUploadChannel.GetSessionAsync"/>),
/// never by assuming an in-flight chunk arrived.</item>
/// <item>An offset reported by the server is adopted even when it is lower than the local view. The local
/// view is an estimate; the server's number is the truth.</item>
/// <item>Exhausting the retry budget does not delete the session or the journal entry, so "retry" continues
/// from the offset rather than starting again.</item>
/// </list>
/// </remarks>
/// <param name="retryDelay">Backoff between chunk retries. Injectable so a check can exhaust the retry budget
/// without waiting out real delays; the default is exponential with jitter.</param>
public sealed class LargeFileUploader(
    IExplorerUploadChannel channel,
    UploadResumeJournal journal,
    Func<UploadBinding?> currentBinding,
    Func<int, TimeSpan>? retryDelay = null) : ILargeFileUploader
{
    /// <summary>Chunk attempts allowed before the file is reported as failed (the session is kept).</summary>
    public const int MaximumTransportFailures = 10;

    /// <summary>
    /// Chunk size floor after repeated failures. Smaller chunks retry more cheaply on a bad link.
    /// It is a preference, not a right: see <see cref="FloorOf"/>, which clamps it to what the server allows.
    /// </summary>
    private const int MinimumChunkSize = 1024 * 1024;

    /// <summary>How long a chunk may make no progress before it is cancelled and retried.</summary>
    public static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

    public async Task<FileEntryDto> UploadAsync(LargeFileUploadRequest request,
        Func<IReadOnlyList<string>, FileElevationCapability, Task<bool>> requestElevation,
        Action<LargeFileUploadProgress>? progress, CancellationToken ct = default)
    {
        if (!File.Exists(request.SourcePath))
            throw new FileNotFoundException(LocalizedText.Format("explorer.upload.problem.local_file_missing", request.SourcePath), request.SourcePath);
        if (!FileUploadNamePolicyBridge.IsSingleComponent(request.FileName))
            throw new ArgumentException(LocalizedText.Format("explorer.upload.problem.invalid_file_name", request.FileName), nameof(request));

        var key = currentBinding() ?? throw Expired();
        UploadSessionDto session;
        try
        {
            session = await EnsureSessionAsync(request, key, requestElevation, progress, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cancelled during the one round trip that asks about a remembered session. Cancelling is
            // terminal, so that session and its entry go together. A session this attempt had itself just
            // opened is the one case nothing can be done about: its id never reached the client, so the
            // server's idle lifetime is the only cleanup left.
            if (journal.Find(key.JournalKey, request.SourcePath, request.TargetDirectoryPath, request.FileName, request.Length, request.LastWriteUtc) is { } remembered)
                await AbandonAsync(key, remembered.UploadId);
            throw;
        }

        RequireCurrent(key);
        ValidateSession(session, request.Length);
        var uploadId = session.UploadId;
        var confirmed = session.Offset;
        var resumedBytes = confirmed > 0;
        var chunkSize = CeilingOf(session);
        var floor = FloorOf(session);
        var failures = 0;

        using var source = new FileStream(request.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81_920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        async Task VerifySourceAsync()
        {
            RequireCurrent(key);
            if (source.Length == request.Length && File.GetLastWriteTimeUtc(source.SafeFileHandle) == request.LastWriteUtc.UtcDateTime)
                return;
            await AbandonAsync(key, uploadId);
            throw new IOException(LocalizedText.Get("explorer.upload.problem.local_file_changed"));
        }

        try
        {
            await VerifySourceAsync();
            Record(key, request, uploadId);
            await PumpAsync();

            var commitPrompted = false;
            while (true)
            {
                await VerifySourceAsync();
                try
                {
                    string? contentHash = null;
                    if (resumedBytes)
                    {
                        // The prefix was uploaded by a different attempt. Matching length and
                        // timestamp do not establish that it still belongs to this source.
                        source.Position = 0;
                        contentHash = "sha256-" + Convert.ToHexStringLower(await SHA256.HashDataAsync(source, ct));
                        await VerifySourceAsync();
                    }
                    var entry = await channel.CommitAsync(uploadId, contentHash, ct);
                    RequireCurrent(key);
                    journal.Remove(key.JournalKey, uploadId);
                    return entry;
                }
                catch (UploadChannelException exception) when (exception.ProblemCode == FileUploadProblemCodes.HashMismatch)
                {
                    RequireCurrent(key);
                    await AbandonAsync(key, uploadId);
                    throw new IOException(LocalizedText.Get("explorer.upload.problem.local_file_changed"), exception);
                }
                catch (UploadChannelException exception) when (exception.ProblemCode == FileUploadProblemCodes.Incomplete
                                                              || exception.ProblemCode == FileUploadProblemCodes.OffsetMismatch)
                {
                    // The server holds fewer bytes than the client believed. Adopt its number and send the
                    // remainder instead of failing a transfer that is nearly done.
                    var authoritative = await ResynchroniseAsync(exception.AuthoritativeOffset);
                    confirmed = authoritative;
                    if (authoritative >= request.Length)
                        throw new IOException(LocalizedText.Get("explorer.upload.problem.server_length_mismatch"));
                    await PumpAsync();
                }
                catch (UploadChannelException exception) when (exception.IsElevationRequired)
                {
                    RequireCurrent(key);
                    if (commitPrompted) throw;
                    commitPrompted = true;
                    if (!await requestElevation([request.TargetDirectoryPath], FileElevationCapability.Upload))
                        throw new UnauthorizedAccessException(LocalizedText.Get("explorer.upload.problem.elevation_required"));
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cancelling is terminal and must leave nothing behind. Without this, a cancelled multi-gigabyte
            // upload keeps a hidden staging file in the user's own directory for the rest of the session's
            // idle lifetime, and the journal still offers to "continue" a file the user cancelled.
            await AbandonAsync(key, uploadId);
            throw;
        }

        async Task<long> ResynchroniseAsync(long? hint)
        {
            RequireCurrent(key);
            progress?.Invoke(new LargeFileUploadProgress(0, 0, true));
            RequireCurrent(key);
            if (hint is { } offset)
            {
                if (offset < 0 || offset > request.Length)
                    throw new IOException(LocalizedText.Get("explorer.upload.problem.server_length_mismatch"));
                return offset;
            }
            UploadSessionDto current;
            try { current = await channel.GetSessionAsync(uploadId, ct); }
            catch (UploadChannelException error) when (error.IsElevationRequired)
            {
                RequireCurrent(key);
                if (!await requestElevation([request.TargetDirectoryPath], FileElevationCapability.Upload))
                    throw new UnauthorizedAccessException(LocalizedText.Get("explorer.upload.problem.elevation_required"));
                RequireCurrent(key);
                current = await channel.GetSessionAsync(uploadId, ct);
            }
            RequireCurrent(key);
            ValidateSession(current, request.Length, uploadId);
            return current.Offset;
        }

        async Task PumpAsync()
        {
            var prompted = false;
            while (confirmed < request.Length)
            {
                ct.ThrowIfCancellationRequested();
                RequireCurrent(key);
                var length = Math.Min(chunkSize, request.Length - confirmed);
                try
                {
                    var newOffset = await SendChunkAsync(key, uploadId, source, confirmed, length, progress, ct);
                    RequireCurrent(key);
                    if (newOffset <= confirmed || newOffset > confirmed + length)
                        throw new UploadChannelException(null, null, null, isTransport: true, LocalizedText.Get("explorer.upload.problem.server_confirmed_nothing"));
                    prompted = false;
                    confirmed = newOffset;
                    failures = 0;
                    var ceiling = CeilingOf(session);
                    if (chunkSize < ceiling) chunkSize = Math.Min(ceiling, chunkSize * 2);
                    progress?.Invoke(new LargeFileUploadProgress(confirmed, 0, false));
                }
                catch (UploadChannelException exception) when (exception.IsElevationRequired)
                {
                    RequireCurrent(key);
                    if (prompted || !await requestElevation([request.TargetDirectoryPath], FileElevationCapability.Upload))
                        throw new UnauthorizedAccessException(LocalizedText.Get("explorer.upload.problem.elevation_required"));
                    prompted = true;
                    RequireCurrent(key);
                    var resumed = await channel.GetSessionAsync(uploadId, ct);
                    RequireCurrent(key);
                    ValidateSession(resumed, request.Length, uploadId);
                    confirmed = resumed.Offset;
                }
                catch (UploadChannelException exception) when (exception.IsSessionLost)
                {
                    RequireCurrent(key);
                    // The server does not know this session any more: open a fresh one rather than retrying.
                    journal.Remove(key.JournalKey, uploadId);
                    session = await CreateSessionAsync(request, key, requestElevation, ct);
                    RequireCurrent(key);
                    ValidateSession(session, request.Length);
                    uploadId = session.UploadId;
                    confirmed = session.Offset;
                    resumedBytes = confirmed > 0;
                    chunkSize = CeilingOf(session);
                    floor = FloorOf(session);
                    Record(key, request, uploadId);
                }
                catch (UploadChannelException exception) when (exception.IsUnauthorized)
                {
                    RequireCurrent(key);
                    if (!await channel.RefreshSessionAsync(ct))
                        throw new UnauthorizedAccessException(LocalizedText.Get("explorer.upload.problem.session_expired"));
                    confirmed = await ResynchroniseAsync(exception.AuthoritativeOffset);
                }
                catch (UploadChannelException exception) when (exception.CanContinue)
                {
                    // "Resynchronise and continue" is a normal answer, not a failure — but every one of these
                    // answers is "not a failure", so a server that keeps giving the same one would spin this
                    // loop forever. An answer that leaves the offset where it was is counted against the same
                    // budget as a transport failure; an answer that moved it made progress and is not counted.
                    // A chunk that was too large is the one refusal with an obvious remedy, so it is shrunk
                    // rather than merely retried.
                    var previous = confirmed;
                    if (exception.ProblemCode == FileUploadProblemCodes.ChunkTooLarge)
                        chunkSize = Math.Max(floor, chunkSize / 2);
                    confirmed = await ResynchroniseAsync(exception.AuthoritativeOffset);
                    if (confirmed <= previous)
                    {
                        if (++failures >= MaximumTransportFailures)
                            throw new IOException(
                                LocalizedText.Format("explorer.upload.problem.retry_exhausted_consecutive", failures), exception);
                        await DelayAsync(failures, ct);
                    }
                }
                catch (Exception exception) when (exception is UploadChannelException or HttpRequestException
                                                      or IOException or OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) throw;
                    if (++failures >= MaximumTransportFailures)
                        // Keep the session and the journal entry: the user's retry continues from here.
                        throw new IOException(LocalizedText.Format("explorer.upload.problem.retry_exhausted", failures), exception);
                    await DelayAsync(failures, ct);
                    chunkSize = Math.Max(floor, chunkSize / 2);
                    confirmed = await ResynchroniseAsync(null);
                }
            }
        }
    }

    private async Task<UploadSessionDto> EnsureSessionAsync(LargeFileUploadRequest request, UploadBinding key,
        Func<IReadOnlyList<string>, FileElevationCapability, Task<bool>> requestElevation,
        Action<LargeFileUploadProgress>? progress, CancellationToken ct)
    {
        if (journal.Find(key.JournalKey, request.SourcePath, request.TargetDirectoryPath, request.FileName, request.Length, request.LastWriteUtc) is { } remembered)
        {
            try
            {
                UploadSessionDto existing;
                RequireCurrent(key);
                try { existing = await channel.GetSessionAsync(remembered.UploadId, ct); }
                catch (UploadChannelException error) when (error.IsElevationRequired)
                {
                    RequireCurrent(key);
                    if (!await requestElevation([request.TargetDirectoryPath], FileElevationCapability.Upload))
                        throw new UnauthorizedAccessException(LocalizedText.Get("explorer.upload.problem.elevation_required"));
                    RequireCurrent(key);
                    existing = await channel.GetSessionAsync(remembered.UploadId, ct);
                }
                RequireCurrent(key);
                ValidateSession(existing, request.Length, remembered.UploadId);
                progress?.Invoke(new LargeFileUploadProgress(existing.Offset, 0, false));
                return existing;
            }
            catch (UploadChannelException exception) when (exception.IsSessionLost)
            {
                RequireCurrent(key);
                journal.Remove(key.JournalKey, remembered.UploadId);
            }
            catch (Exception exception) when (exception is UploadChannelException or HttpRequestException
                                                  or IOException or OperationCanceledException)
            {
                if (ct.IsCancellationRequested) throw;
                // Cannot confirm the remembered session right now (offline, server restarting). Opening a
                // second session for the same file would leak a staging file and split the transfer, so the
                // failure is reported and the entry is kept for the next attempt.
                throw new IOException(LocalizedText.Get("explorer.upload.problem.progress_unknown"), exception);
            }
        }

        return await CreateSessionAsync(request, key, requestElevation, ct);
    }

    private void RequireCurrent(UploadBinding key)
    {
        if (!IsCurrent(key)) throw Expired();
    }

    private bool IsCurrent(UploadBinding key) => currentBinding() is { } current
        && current.JournalKey == key.JournalKey && ReferenceEquals(current.Login, key.Login);

    private static UnauthorizedAccessException Expired() =>
        new(LocalizedText.Get("explorer.upload.problem.session_expired"));

    private static void ValidateSession(UploadSessionDto session, long length, string? expectedId = null)
    {
        if (string.IsNullOrWhiteSpace(session.UploadId) || expectedId != null && session.UploadId != expectedId
            || session.Length != length || session.Offset < 0 || session.Offset > length || session.ChunkSize <= 0)
            throw new IOException(LocalizedText.Get("explorer.upload.problem.server_length_mismatch"));
    }

    private async Task<UploadSessionDto> CreateSessionAsync(LargeFileUploadRequest request, UploadBinding key,
        Func<IReadOnlyList<string>, FileElevationCapability, Task<bool>> requestElevation, CancellationToken ct)
    {
        var body = new CreateUploadRequest(request.TargetDirectoryPath, request.FileName, request.Length, request.LastWriteUtc);
        var idempotencyKey = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{key.JournalKey}\0{request.TargetDirectoryPath}\0{request.FileName}\0{request.SourcePath}\0{request.Length}\0{request.LastWriteUtc:O}")))[..32];
        try
        {
            RequireCurrent(key);
            return await channel.CreateSessionAsync(body, idempotencyKey, ct);
        }
        catch (UploadChannelException exception) when (exception.IsElevationRequired)
        {
            RequireCurrent(key);
            if (!await requestElevation([request.TargetDirectoryPath], FileElevationCapability.Upload))
                throw new UnauthorizedAccessException(LocalizedText.Get("explorer.upload.problem.elevation_required"));
            RequireCurrent(key);
            return await channel.CreateSessionAsync(body, idempotencyKey, ct);
        }
    }

    private async Task<long> SendChunkAsync(UploadBinding key, string uploadId, Stream source, long offset, long length,
        Action<LargeFileUploadProgress>? progress, CancellationToken ct)
    {
        using var stall = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stall.Token);
        using var watchdog = new StallWatchdog(StallTimeout, stall);
        long inFlight = 0;
        watchdog.Touch();
        try
        {
            return await channel.SendChunkAsync(uploadId, offset, length, source, () =>
            {
                RequireCurrent(key);
                inFlight += 81_920;
                if (inFlight > length) inFlight = length;
                watchdog.Touch();
                progress?.Invoke(new LargeFileUploadProgress(offset, inFlight, false));
            }, linked.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The watchdog fired: the connection is half-dead and would otherwise hang forever, because the
            // upload client deliberately has no whole-request timeout.
            throw new UploadChannelException(null, null, null, isTransport: true, LocalizedText.Get("explorer.upload.problem.chunk_stalled"));
        }
    }

    private void Record(UploadBinding key, LargeFileUploadRequest request, string uploadId)
    {
        journal.Record(new UploadJournalEntry(uploadId, key.JournalKey, request.TargetDirectoryPath, request.FileName,
            request.SourcePath, request.Length, request.LastWriteUtc, DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Leaves nothing behind after a cancellation: the entry goes first, so a later attempt cannot be offered
    /// to continue a file the user cancelled, then the session. Both steps are best effort — cancelling is a
    /// decision the user already made, and it must not be reported as a failure because a cleanup step could
    /// not be completed. A session the client never learns the id of is left to the server's idle lifetime,
    /// which exists for exactly this.
    /// </summary>
    private async Task AbandonAsync(UploadBinding key, string uploadId)
    {
        if (!IsCurrent(key)) return;
        try { journal.Remove(key.JournalKey, uploadId); }
        catch (Exception) { /* A journal that cannot be written is a separate problem; the cancel stands. */ }
        if (!IsCurrent(key)) return;
        try { await channel.AbortAsync(uploadId, CancellationToken.None); }
        catch (Exception) { /* The server expires it on its own. */ }
    }

    private Task DelayAsync(int failures, CancellationToken ct)
        => Task.Delay(retryDelay?.Invoke(failures) ?? DefaultRetryDelay(failures), ct);

    /// <summary>
    /// The largest chunk this session accepts. The server sets the route's body limit from the value it
    /// advertises here, so sending more is refused every single time rather than occasionally
    /// (`RelaxKonOS.FileUpload.Design.md` §3.8).
    /// </summary>
    private static int CeilingOf(UploadSessionDto session) => Math.Max(1, session.ChunkSize);

    /// <summary>
    /// The smallest chunk a failing transfer shrinks to, never above the server's ceiling. Pinning the
    /// floor at the client's preferred 1 MiB would leave a session that allows less in a loop of
    /// "refused every time, shrunk never" until the retry budget ran out.
    /// </summary>
    private static int FloorOf(UploadSessionDto session) => Math.Min(MinimumChunkSize, CeilingOf(session));

    /// <summary>Exponential backoff with jitter, so many clients on one server do not retry in lockstep.</summary>
    private static TimeSpan DefaultRetryDelay(int failures)
    {
        var seconds = Math.Min(30, Math.Pow(2, Math.Min(failures, 5)));
        var jitter = Random.Shared.NextDouble() * 0.25 + 0.875;
        return TimeSpan.FromSeconds(seconds * jitter);
    }

    /// <summary>
    /// Cancels its token when no byte has moved for the configured interval. A client with no whole-request
    /// timeout needs this: without it, a half-open connection would wait forever rather than retrying.
    /// </summary>
    private sealed class StallWatchdog : IDisposable
    {
        private readonly TimeSpan _timeout;
        private readonly CancellationTokenSource _target;
        private readonly object _gate = new();
        private readonly Task _loop;
        private DateTimeOffset _lastActivity = DateTimeOffset.UtcNow;

        public StallWatchdog(TimeSpan timeout, CancellationTokenSource target)
        {
            _timeout = timeout;
            _target = target;
            _loop = MonitorAsync();
        }

        public void Touch()
        {
            lock (_gate) _lastActivity = DateTimeOffset.UtcNow;
        }

        private async Task MonitorAsync()
        {
            while (!_target.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
                catch (Exception) { return; }
                bool stalled;
                lock (_gate) stalled = DateTimeOffset.UtcNow - _lastActivity > _timeout;
                if (!stalled) continue;
                try { _target.Cancel(); } catch (ObjectDisposedException) { }
                return;
            }
        }

        public void Dispose()
        {
            try { _target.Cancel(); } catch (ObjectDisposedException) { }
            _ = _loop;
        }
    }
}

/// <summary>
/// The name rule a client applies before it starts: the server enforces the same thing and answers
/// <c>invalid-file-name</c>, but failing early gives the user a readable message without a round trip.
/// Kept as a small mirror of the server policy rather than shared code, because the server policy is
/// about host paths and lives with them.
/// </summary>
internal static class FileUploadNamePolicyBridge
{
    public static bool IsSingleComponent(string? name)
        => !string.IsNullOrWhiteSpace(name)
            && name.Length <= 255
            && name is not ("." or "..")
            && name[^1] is not ('.' or ' ' or ':')
            && name.IndexOfAny(['/', '\\', '\0', ':', '*', '?', '"', '<', '>', '|']) < 0
            && !name.Any(char.IsControl);
}
