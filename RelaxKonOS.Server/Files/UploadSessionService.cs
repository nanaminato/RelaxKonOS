using System.Security.Claims;
using RelaxKonOS.Server.Identity;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.Files;

/// <summary>A refusal with a stable problem code and the HTTP status it maps to.</summary>
public sealed class UploadSessionException(string problemCode, int statusCode, string detail) : Exception(detail)
{
    public string ProblemCode { get; } = problemCode;

    public int StatusCode { get; } = statusCode;

    /// <summary>Offset the server actually holds, for the two answers that mean "resynchronise and
    /// continue" rather than "give up". Carried so a client does not need a second round trip.</summary>
    public long? AuthoritativeOffset { get; init; }
}

/// <summary>Process-wide gates shared by every request scope that operates on upload sessions.</summary>
public sealed class UploadSessionConcurrency
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _busy = new(StringComparer.Ordinal);

    internal IDisposable? TryEnter(string id) => _busy.TryAdd(id, 0) ? new Reservation(this, id) : null;

    internal IDisposable Enter(UploadSessionRecord record) => TryEnter(record.SessionId)
        ?? throw new UploadSessionException(FileUploadProblemCodes.ConcurrentChunk, 409,
            "Another operation is using this upload session.") { AuthoritativeOffset = record.Offset };

    private sealed class Reservation(UploadSessionConcurrency owner, string id) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner._busy.TryRemove(id, out _);
        }
    }

    public SemaphoreSlim CreationGate { get; } = new(1, 1);
}

/// <summary>
/// The resumable upload path: open a session, append raw chunks at explicit offsets, commit once.
/// </summary>
/// <remarks>
/// Two properties are load-bearing and must not be traded away:
/// <list type="bullet">
/// <item>The server never buffers a whole file. A chunk is copied straight from the request body into the
/// staging file with a fixed buffer, so memory use is independent of file size.</item>
/// <item>An offset is confirmed only after its bytes were flushed. The value returned to the client is
/// therefore the only value it may treat as received — that is what makes <c>GET</c> authoritative and
/// resumption exact.</item>
/// </list>
/// </remarks>
public sealed class UploadSessionService(
    IFileService files,
    IPrivilegedFileService privileged,
    IHostFileAuthorizationService authorizations,
    UploadSessionStore store,
    UploadSessionOptions options,
    UploadSessionConcurrency concurrency,
    SessionValidityService validity,
    ILogger<UploadSessionService> logger)
{
    /// <summary>Opens a session, or returns the one the same idempotency key already opened.</summary>
    public async Task<UploadSessionDto> CreateAsync(ClaimsPrincipal user, CreateUploadRequest request,
        string idempotencyKey, CancellationToken cancellationToken)
    {
        RequireControl(user);
        var owner = OwnerOf(user);
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128)
            throw new UploadSessionException(FileUploadProblemCodes.IdempotencyRequired, 400,
                "Creating an upload session requires an Idempotency-Key of 1–128 characters.");

        if (!FileUploadNamePolicy.IsValidFileName(request.FileName))
            throw new UploadSessionException(FileUploadProblemCodes.InvalidFileName, 400,
                $"The file name must be a single path segment: {FileUploadNamePolicy.DescribeForLog(request.FileName)}");
        if (string.IsNullOrWhiteSpace(request.TargetDirectoryPath) || !Path.IsPathFullyQualified(request.TargetDirectoryPath))
            throw new UploadSessionException("invalid-path", 400, "The target directory must be an absolute path.");
        if (request.Length < 0)
            throw new UploadSessionException("invalid-input", 400, "The file length cannot be negative.");
        if (request.Length > options.MaximumFileLengthBytes)
            throw new UploadSessionException("invalid-input", 400,
                $"File length exceeds the server limit of {options.MaximumFileLengthBytes} bytes.");

        // The key check, quota check, and insertion are one operation. Two concurrent retries of the
        // same POST must not open two staging files before either request reaches the index.
        await concurrency.CreationGate.WaitAsync(cancellationToken);
        try { return await CreateUnderGateAsync(user, request, idempotencyKey, owner, cancellationToken); }
        finally { concurrency.CreationGate.Release(); }
    }

    private async Task<UploadSessionDto> CreateUnderGateAsync(ClaimsPrincipal user, CreateUploadRequest request,
        string idempotencyKey, UploadOwner owner, CancellationToken cancellationToken)
    {
        RequireControl(user);
        var digest = DigestOf(request);
        if (store.FindByIdempotencyKey(owner, idempotencyKey) is { } existing)
        {
            using var reservation = concurrency.Enter(existing);
            if (!store.TryGet(existing.SessionId, out existing))
                throw new UploadSessionException(FileUploadProblemCodes.SessionNotFound, 404, "The upload session ended.");
            if (existing.Elevated) RequireSessionAuthorization(user, existing);
            if (existing.IsExpired(options, DateTimeOffset.UtcNow))
            {
                // A deterministic client key may be used again after the session lifetime. Expired
                // records must not make a fresh attempt resume a session that GET would reject with 410.
                RequireControl(user);
                if (!await AbandonAsync(existing, cancellationToken))
                    throw new UploadSessionException("cleanup-unavailable", 503,
                        "Staging files of expired upload sessions cannot be cleaned up right now; try again later.");
            }
            else
            {
                if (!string.Equals(existing.IdempotencyDigest, digest, StringComparison.Ordinal))
                    throw new UploadSessionException(FileUploadProblemCodes.IdempotencyConflict, 409,
                        "That Idempotency-Key was already used for a request with different content.");
                // The retry gets the same session back, so a lost response never leaks a staging file and a
                // client can simply continue from the offset reported here.
                return ToDto(RequireLive(user, existing.SessionId));
            }
        }

        if (store.CountFor(owner.SubjectId) >= options.MaximumSessionsPerIdentity || store.Count >= options.MaximumSessions)
            throw new UploadSessionException(FileUploadProblemCodes.TooManyUploads, 429,
                "Too many unfinished upload sessions; wait for one to finish or abandon some.");

        EnsureStagingVolumeHasRoom(request.TargetDirectoryPath, request.Length);
        RequireControl(user);

        var sessionId = Guid.NewGuid().ToString("N");
        var stagingPath = Path.Combine(request.TargetDirectoryPath,
            FileUploadNamePolicy.BuildStagingFileName(request.FileName, sessionId));

        PrivilegedFileAuthorizationSource? authorization = null;
        try
        {
            if (authorizations.IsRoot(user))
            {
                authorization = RequireAuthorization(user, request.TargetDirectoryPath);
                await privileged.CreateStagingAsync(authorization.Value, stagingPath, cancellationToken);
            }
            else
            {
                try { files.CreateStagingFile(stagingPath); }
                catch (UnauthorizedAccessException)
                {
                    authorization = RequireAuthorization(user, request.TargetDirectoryPath);
                    await privileged.CreateStagingAsync(authorization.Value, stagingPath, cancellationToken);
                }
            }
        }
        catch (UnauthorizedAccessException ex)
        { throw new UploadSessionException("access-denied", 403, ex.Message); }
        catch (InvalidOperationException ex)
        { throw new UploadSessionException("privileged-helper-unavailable", 503, ex.Message); }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
        {
            throw new UploadSessionException("not-found", 404, ex.Message);
        }

        var now = DateTimeOffset.UtcNow;
        // The chunk size is a property of the session, not of the request: an elevated session must fit its
        // base64 form into one Helper message, so the server, not the client, decides the ceiling.
        var chunkSize = authorization is not null ? FileUploadProtocol.ElevatedChunkSize : FileUploadProtocol.DefaultChunkSize;
        var record = new UploadSessionRecord(sessionId, owner, request.TargetDirectoryPath, request.FileName,
            stagingPath, request.Length, 0, chunkSize, authorization, idempotencyKey, digest, now, now);
        try
        {
            RequireControl(user);
            store.Add(record);
        }
        catch
        {
            if (authorization is { } source)
            {
                try
                {
                    if (!await privileged.DeleteStagingAsync(source, stagingPath, CancellationToken.None))
                        logger.LogWarning("Unindexed staging file cleanup was not confirmed. SessionId={SessionId}", sessionId);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    logger.LogWarning(exception, "Failed to clean up an unindexed staging file. SessionId={SessionId}", sessionId);
                }
            }
            else if (!files.DeleteStagingFile(stagingPath))
                logger.LogWarning("Unindexed staging file cleanup was not confirmed. SessionId={SessionId}", sessionId);
            throw;
        }
        logger.LogInformation(
            "File upload session opened. SessionId={SessionId}, Length={Length}, ChunkSize={ChunkSize}, Elevated={Elevated}, TargetDirectoryHash={TargetDirectoryHash}",
            sessionId, request.Length, chunkSize, authorization is not null, Hash(request.TargetDirectoryPath));
        return ToDto(record);
    }

    /// <summary>Reads the authoritative offset. This is how a client removes ambiguity after any doubt.</summary>
    public UploadSessionDto Get(ClaimsPrincipal user, string sessionId)
        => ToDto(RequireLive(user, sessionId));

    /// <summary>Appends one chunk and returns the offset the server now holds.</summary>
    public async Task<long> AppendAsync(ClaimsPrincipal user, string sessionId, long? offset, long? contentLength,
        Stream body, CancellationToken cancellationToken)
    {
        var session = RequireLive(user, sessionId);
        if (contentLength is null)
            throw new UploadSessionException(FileUploadProblemCodes.LengthRequired, 411,
                "Chunks must declare Content-Length; offset arithmetic needs a known body length.");
        if (contentLength.Value > session.ChunkSize)
            throw new UploadSessionException(FileUploadProblemCodes.ChunkTooLarge, 413,
                $"A single chunk must not exceed {session.ChunkSize} bytes.")
            { AuthoritativeOffset = session.Offset };
        if (offset is null || offset.Value != session.Offset)
            throw new UploadSessionException(FileUploadProblemCodes.OffsetMismatch, 409,
                $"Upload-Offset does not match the server offset ({session.Offset}).")
            { AuthoritativeOffset = session.Offset };
        if (offset.Value + contentLength.Value > session.Length)
            throw new UploadSessionException(FileUploadProblemCodes.LengthExceeded, 409,
                "This chunk would exceed the declared session length; the data was discarded.")
            { AuthoritativeOffset = session.Offset };

        using var reservation = concurrency.Enter(session);
        // The first offset check ran before the gate. A previous chunk may have completed while this
        // request was waiting to enter, so never truncate a now-confirmed tail using that stale view.
        session = RequireLive(user, sessionId);
        if (offset.Value != session.Offset)
            throw new UploadSessionException(FileUploadProblemCodes.OffsetMismatch, 409,
                $"Upload-Offset does not match the server offset ({session.Offset}).")
            { AuthoritativeOffset = session.Offset };
        RequireControl(user);
        long newOffset;
        if (session.Elevated)
        {
            var source = RequireSessionAuthorization(user, session);
            var appended = await PrivilegedAsync(() => privileged.AppendChunkAsync(
                source, session.StagingPath, offset.Value, body, cancellationToken));
            if (appended != offset.Value + contentLength.Value)
            {
                // An inconsistent staging file cannot be repaired through the shape-constrained Helper
                // primitives, so the honest answer is that this session no longer exists. A well-formed
                // HTTP request cannot produce this state; it is a guard, not a path.
                await AbandonAsync(session, cancellationToken);
                throw new UploadSessionException(FileUploadProblemCodes.SessionNotFound, 404,
                    "The staging file no longer matches the server record; the session was discarded. Start again.");
            }
            newOffset = appended;
        }
        else
        {
            try
            {
                newOffset = await files.AppendStagingAsync(session.StagingPath, offset.Value, contentLength.Value, body, cancellationToken);
            }
            catch (FileNotFoundException)
            {
                await AbandonAsync(session, cancellationToken);
                throw new UploadSessionException(FileUploadProblemCodes.SessionNotFound, 404,
                    "The staging file no longer exists; the session was discarded. Start again.");
            }
            catch (DirectoryNotFoundException)
            {
                await AbandonAsync(session, cancellationToken);
                throw new UploadSessionException(FileUploadProblemCodes.SessionNotFound, 404,
                    "The target directory no longer exists; the session was discarded. Start again.");
            }
        }

        RequireControl(user);
        store.Advance(sessionId, newOffset, DateTimeOffset.UtcNow);
        return newOffset;
    }

    /// <summary>Publishes a fully received session as the destination file. This is the only step that
    /// creates or replaces that file, so a cancelled or failed upload never leaves a partial one behind.</summary>
    public async Task<FileEntryDto> CommitAsync(ClaimsPrincipal user, string sessionId, string? contentHash,
        CancellationToken cancellationToken)
    {
        var session = RequireLive(user, sessionId);
        using var reservation = concurrency.Enter(session);
        session = RequireLive(user, sessionId);
        if (session.Offset != session.Length)
            throw new UploadSessionException(FileUploadProblemCodes.Incomplete, 409,
                $"The session has received only {session.Offset}/{session.Length} bytes.")
            { AuthoritativeOffset = session.Offset };

        var actualLength = session.AuthorizationSource is { } source
            ? await PrivilegedAsync(() => privileged.StagingLengthAsync(source, session.StagingPath, cancellationToken))
            : files.StagingLength(session.StagingPath);
        if (actualLength < 0)
            throw new UploadSessionException("staging-unavailable", 503, "Cannot verify the staged upload.");
        if (actualLength != session.Length)
            throw new UploadSessionException(FileUploadProblemCodes.Incomplete, 409,
                "The staging length no longer matches the confirmed upload. Restart the upload.");
        if (!string.IsNullOrWhiteSpace(contentHash))
            await VerifyHashAsync(session, contentHash, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        session = RequireLive(user, sessionId);
        // Persist before dispatch. A lost reply or failed index removal must not let a
        // restarted service rename or delete a new file occupying the old staging path.
        RequireControl(user);
        session = store.SetCommitStarted(session, true);
        PrivilegedFileAuthorizationSource? AuthorizePublication(bool privilegedMove)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                RequireControl(user);
                if (!privilegedMove) return null;
                return session.Elevated ? RequireSessionAuthorization(user, session)
                    : RequireAuthorization(user, session.TargetDirectoryPath);
            }
            catch (Exception error) when (error is UploadSessionException or OperationCanceledException)
            {
                // No move was dispatched. A renewed grant can resume the same bytes.
                store.SetCommitStarted(session, false);
                throw;
            }
        }

        FileEntryDto dto;
        if (session.Elevated)
        {
            dto = await CommitPrivilegedAsync(session, AuthorizePublication(true)!.Value, cancellationToken);
        }
        else
        {
            var destination = Path.Combine(session.TargetDirectoryPath, session.FileName);
            try
            {
                AuthorizePublication(false);
                dto = files.CommitStagingFile(session.StagingPath, destination);
            }
            catch (UnauthorizedAccessException)
            {
                dto = await CommitPrivilegedAsync(session, AuthorizePublication(true)!.Value, cancellationToken);
            }
            catch (DirectoryNotFoundException ex)
            {
                throw new UploadSessionException("not-found", 404, ex.Message);
            }
        }

        store.Remove(sessionId);
        logger.LogInformation(
            "File upload session committed. SessionId={SessionId}, Bytes={Bytes}, Elevated={Elevated}, TargetDirectoryHash={TargetDirectoryHash}",
            sessionId, session.Length, session.Elevated, Hash(session.TargetDirectoryPath));
        return dto;
    }

    /// <summary>Abandons a session: the staging file is removed (best effort) and the record dropped.
    /// Idempotent — abandoning an unknown session is a success, because the caller's goal is "not there".</summary>
    public async Task AbortAsync(ClaimsPrincipal user, string sessionId, CancellationToken cancellationToken)
    {
        if (!store.TryGet(sessionId, out var session) || !OwnedBy(session, user)) return;
        using var reservation = concurrency.Enter(session);
        if (!store.TryGet(sessionId, out session) || !OwnedBy(session, user)) return;
        if (session.Elevated) RequireSessionAuthorization(user, session);
        RequireControl(user);
        if (await AbandonAsync(session, cancellationToken))
            logger.LogInformation("File upload session abandoned. SessionId={SessionId}, Bytes={Bytes}", sessionId, session.Offset);
    }

    /// <summary>Removes sessions past their lifetime. Runs from the index only.</summary>
    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var removed = 0;
        foreach (var session in store.Snapshot())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!session.IsExpired(options, now)) continue;
            if (await SweepAsync(session.SessionId, cancellationToken)) removed++;
        }
        return removed;
    }

    /// <summary>Attempts to remove one expired session. A failed file cleanup retains the index record so
    /// the hosted sweep can retry instead of permanently orphaning the staging file.</summary>
    public async Task<bool> SweepAsync(string sessionId, CancellationToken cancellationToken)
    {
        if (!store.TryGet(sessionId, out var session) || !session.IsExpired(options, DateTimeOffset.UtcNow)) return false;
        using var reservation = concurrency.TryEnter(sessionId);
        if (reservation is null || !store.TryGet(sessionId, out session) || !session.IsExpired(options, DateTimeOffset.UtcNow)) return false;
        using var auditActor = PrivilegedAuditActorScope.Enter(session.Owner.SubjectId.ToString("D"));
        if (!await AbandonAsync(session, cancellationToken)) return false;
        logger.LogInformation("File upload session expired and was removed. SessionId={SessionId}, Bytes={Bytes}, CreatedAt={CreatedAt}",
            session.SessionId, session.Offset, session.CreatedAt);
        return true;
    }

    private async Task<FileEntryDto> CommitPrivilegedAsync(UploadSessionRecord session, PrivilegedFileAuthorizationSource source, CancellationToken cancellationToken)
        => await PrivilegedAsync(() => privileged.CommitAsync(
            source, session.StagingPath, session.FileName, cancellationToken));

    /// <summary>Drops the session and its staging file. Delegates deletion of a protected file to the Helper.</summary>
    private async Task<bool> AbandonAsync(UploadSessionRecord session, CancellationToken cancellationToken)
    {
        if (!IsOwnedStagingPath(session))
        {
            logger.LogError("Refusing to clean an upload session whose staging path is not attributable to its record. SessionId={SessionId}",
                session.SessionId);
            return false;
        }
        if (session.CommitStarted) return store.Remove(session.SessionId);
        var removed = false;
        if (session.AuthorizationSource is { } source)
        {
            try
            {
                removed = await privileged.DeleteStagingAsync(source, session.StagingPath, cancellationToken);
            }
            catch (FileNotFoundException) { removed = true; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                logger.LogWarning(exception, "Failed to clean up upload staging file. SessionId={SessionId}", session.SessionId);
            }
        }
        else
        {
            removed = files.DeleteStagingFile(session.StagingPath);
        }
        if (!removed) return false;
        store.Remove(session.SessionId);
        return true;
    }

    internal static bool IsOwnedStagingPath(UploadSessionRecord session)
    {
        try
        {
            var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(session.TargetDirectoryPath));
            var staging = Path.GetFullPath(session.StagingPath);
            var parent = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(staging) ?? string.Empty);
            var stagingName = Path.GetFileName(staging);
            return string.Equals(target, parent, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                && string.Equals(stagingName,
                    FileUploadNamePolicy.BuildStagingFileName(session.FileName, session.SessionId), StringComparison.Ordinal)
                && FileUploadNamePolicy.TryParseStagingFileName(stagingName, out var parsed)
                && string.Equals(parsed, session.SessionId, StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private async Task VerifyHashAsync(UploadSessionRecord session, string contentHash, CancellationToken cancellationToken)
    {
        var expected = contentHash.StartsWith("sha256-", StringComparison.OrdinalIgnoreCase)
            ? contentHash["sha256-".Length..] : contentHash;
        string actual;
        var opened = session.AuthorizationSource is { } source
            ? (await PrivilegedAsync(() => privileged.OpenReadAsync(source, session.StagingPath, cancellationToken))).Stream
            : files.OpenRead(session.StagingPath)?.Stream
                ?? throw new UploadSessionException("staging-unavailable", 503, "Cannot read the staged upload.");
        await using (var stream = opened)
        {
            actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
        }
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new UploadSessionException(FileUploadProblemCodes.HashMismatch, 409,
                "The declared content hash does not match the received bytes; the target file was not replaced.");
    }

    private UploadSessionRecord RequireLive(ClaimsPrincipal user, string sessionId)
    {
        if (!store.TryGet(sessionId, out var session) || !OwnedBy(session, user))
            // Not found and not yours answer the same thing, so a session id cannot be probed for existence.
            throw new UploadSessionException(FileUploadProblemCodes.SessionNotFound, 404, "The upload session does not exist or belongs to another identity.");
        if (session.IsExpired(options, DateTimeOffset.UtcNow))
            throw new UploadSessionException(FileUploadProblemCodes.SessionExpired, 410, "The upload session expired; start again.");
        if (!IsOwnedStagingPath(session))
            throw new UploadSessionException(FileUploadProblemCodes.SessionNotFound, 404, "Invalid upload staging record.");
        if (session.Elevated) RequireSessionAuthorization(user, session);
        if (session.CommitStarted)
            throw new UploadSessionException("staging-unavailable", 503,
                "The previous commit outcome is unknown. Verify the destination before abandoning this upload.");
        return session;
    }

    private static bool OwnedBy(UploadSessionRecord session, ClaimsPrincipal user)
        => session.Owner == OwnerOf(user);

    private PrivilegedFileAuthorizationSource RequireAuthorization(ClaimsPrincipal user, string target)
    {
        try
        {
            return authorizations.Authorize(user, FileElevationCapability.Upload, target)
                ?? throw new UploadSessionException(FileUploadProblemCodes.ElevationRequired, 403,
                    "Writing to the target directory needs administrator authorization.");
        }
        catch (InvalidOperationException ex)
        { throw new UploadSessionException("privileged-helper-unavailable", 503, ex.Message); }
        catch (UnauthorizedAccessException ex)
        { throw new UploadSessionException("access-denied", 403, ex.Message); }
    }

    private static async Task<T> PrivilegedAsync<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (FileNotFoundException ex) { throw new UploadSessionException("not-found", 404, ex.Message); }
        catch (DirectoryNotFoundException ex) { throw new UploadSessionException("not-found", 404, ex.Message); }
        catch (UnauthorizedAccessException ex) { throw new UploadSessionException("access-denied", 403, ex.Message); }
        catch (InvalidOperationException ex) { throw new UploadSessionException("privileged-helper-unavailable", 503, ex.Message); }
        catch (ArgumentException ex) { throw new UploadSessionException("invalid-path", 400, ex.Message); }
        catch (IOException ex) { throw new UploadSessionException("io-error", 500, ex.Message); }
    }

    private PrivilegedFileAuthorizationSource RequireSessionAuthorization(ClaimsPrincipal user, UploadSessionRecord session)
    {
        var source = RequireAuthorization(user, session.TargetDirectoryPath);
        if (source != session.AuthorizationSource)
            throw new UploadSessionException(FileUploadProblemCodes.ElevationRequired, 403,
                "The administrator authorization for this upload session expired; authenticate again.");
        return source;
    }

    private void RequireControl(ClaimsPrincipal user)
    {
        if (!validity.HasFileControl(user))
            throw new UploadSessionException(FileUploadProblemCodes.ControlRequired, 403, "This login no longer controls the workspace.");
    }

    internal static UploadOwner OwnerOf(ClaimsPrincipal user)
    {
        var capability = user.HasClaim(RelaxKonOsAuthSchemes.TokenTypeClaim, RelaxKonOsAuthSchemes.FileCapabilityTokenType);
        var app = capability ? user.FindFirstValue("app_id") : null;
        if (!Guid.TryParse(user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier), out var subject)
            || subject == Guid.Empty || !Guid.TryParse(user.FindFirstValue("workspace_id"), out var workspace)
            || workspace == Guid.Empty || !Guid.TryParse(user.FindFirstValue("device_id"), out var device)
            || device == Guid.Empty || capability && string.IsNullOrWhiteSpace(app))
            throw new UploadSessionException("invalid-upload-owner", 403, "Missing upload owner.");
        return new(subject, workspace, device, app);
    }

    private static string DigestOf(CreateUploadRequest request) => Hash(JsonSerializer.Serialize(request, RelaxKonOsJsonOptions.Default));

    /// <summary>Hashes a value for a log line. Paths and names are not written verbatim.</summary>
    private static string Hash(string value)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];

    private void EnsureStagingVolumeHasRoom(string targetDirectoryPath, long length)
    {
        var available = AvailableFreeSpace(targetDirectoryPath);
        if (available is null)
        {
            // Not measurable on every host. Refusing every upload because a number is missing would be
            // worse than the risk the guard exists to avoid.
            logger.LogDebug("Available space could not be read for {Hash}; the staging volume guard is skipped.", Hash(targetDirectoryPath));
            return;
        }
        if (available.Value < length + options.StagingVolumeReserveBytes)
            throw new UploadSessionException(FileUploadProblemCodes.InsufficientStorage, 507,
                "The staging volume does not have enough free space (including its reserve); the upload session was refused.");
    }

    private static long? AvailableFreeSpace(string directory)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            if (string.IsNullOrEmpty(root)) return null;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private UploadSessionDto ToDto(UploadSessionRecord session)
        => new(session.SessionId, session.Offset, session.Length, session.ChunkSize, session.Elevated,
            session.ExpiresAt(options));
}
