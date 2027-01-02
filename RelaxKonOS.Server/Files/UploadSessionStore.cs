using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.Files;

/// <summary>Limits and lifetimes of the resumable upload surface. Every value is enforced server-side.</summary>
public sealed class UploadSessionOptions
{
    /// <summary>ContentRoot-relative directory holding the session index. Kept out of the business
    /// database: it is server-private bookkeeping, like the application-deployment ledger.</summary>
    public string RootDirectory { get; set; } = "data/file-uploads";

    /// <summary>Largest declared file length a session may open.</summary>
    public long MaximumFileLengthBytes { get; set; } = FileUploadProtocol.DefaultMaximumFileLength;

    /// <summary>Free space the staging volume must retain beyond the declared length. A host whose disk
    /// fills up stops serving everything, so a transfer is refused before it can do that.</summary>
    public long StagingVolumeReserveBytes { get; set; } = 1024L * 1024 * 1024;

    /// <summary>Concurrent unfinished sessions one identity may hold.</summary>
    public int MaximumSessionsPerIdentity { get; set; } = 4;

    /// <summary>Concurrent unfinished sessions across the whole host.</summary>
    public int MaximumSessions { get; set; } = 64;

    /// <summary>How long a session may go without a chunk before it expires.</summary>
    public int IdleLifetimeMinutes { get; set; } = 120;

    /// <summary>Hard ceiling on a session's age, whatever its activity. Bounds the lifetime of the
    /// elevation decision a session carries.</summary>
    public int AbsoluteLifetimeDays { get; set; } = 7;

    /// <summary>How often the sweeper looks for expired or orphaned sessions.</summary>
    public int SweepIntervalMinutes { get; set; } = 15;

    public TimeSpan IdleLifetime => TimeSpan.FromMinutes(Math.Max(1, IdleLifetimeMinutes));

    public TimeSpan AbsoluteLifetime => TimeSpan.FromDays(Math.Max(1, AbsoluteLifetimeDays));

    public TimeSpan SweepInterval => TimeSpan.FromMinutes(Math.Clamp(SweepIntervalMinutes, 1, 1440));
}

// A renewed login may resume on the same device. User and app credentials are separate owners.
public sealed record UploadOwner(Guid SubjectId, Guid WorkspaceId, Guid DeviceId, string? AppId);

/// <summary>
/// One in-flight upload. It is the only record of "what the server already has", so it survives a server
/// restart: without it, a client resuming a multi-hour transfer would be told to start again, which is
/// not support for large files.
/// </summary>
public sealed record UploadSessionRecord(
    string SessionId,
    UploadOwner Owner,
    string TargetDirectoryPath,
    string FileName,
    string StagingPath,
    long Length,
    long Offset,
    int ChunkSize,
    PrivilegedFileAuthorizationSource? AuthorizationSource,
    string? IdempotencyKey,
    string? IdempotencyDigest,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastActivityAt)
{
    // Once a move may have consumed this name, neither retries nor cleanup own it.
    public bool CommitStarted { get; init; }
    public bool Elevated => AuthorizationSource is not null;
    public DateTimeOffset ExpiresAt(UploadSessionOptions options)
    {
        var idle = LastActivityAt + options.IdleLifetime;
        var absolute = CreatedAt + options.AbsoluteLifetime;
        return idle < absolute ? idle : absolute;
    }

    public bool IsExpired(UploadSessionOptions options, DateTimeOffset now) => ExpiresAt(options) <= now;
}

/// <summary>
/// Persistent index of upload sessions. Restart recovery and cleanup both start from this index rather
/// than from a scan of the filesystem: the server may only ever remove files it can attribute to one of
/// its own sessions, and "find every file that looks like a staging file" is neither safe nor cheap.
/// </summary>
public sealed class UploadSessionStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, UploadSessionRecord> _sessions = new(StringComparer.Ordinal);
    private readonly string _indexPath;
    private readonly IDataProtector _protector;
    private bool _unavailable;

    internal void EnsureAvailable()
    {
        if (_unavailable)
            throw new UploadSessionException(FileUploadProblemCodes.IndexUnavailable, 503,
                "The protected upload index cannot be opened. Restore the index and its host keys before restarting.");
    }
    private readonly ILogger<UploadSessionStore> _logger;

    public UploadSessionStore(IHostEnvironment environment, UploadSessionOptions options, IDataProtectionProvider protection, ILogger<UploadSessionStore> logger)
    {
        _protector = protection.CreateProtector("RelaxKonOS.Files.UploadIndex.v1");
        this._logger = logger;
        var directory = Path.Combine(environment.ContentRootPath, options.RootDirectory);
        Directory.CreateDirectory(directory);
        _indexPath = Path.Combine(directory, "index.json");
        Load();
    }

    /// <summary>Path of the index file. Exposed so a test can corrupt it deliberately.</summary>
    public string IndexPath => _indexPath;

    public IReadOnlyList<UploadSessionRecord> Snapshot()
    {
        lock (_gate) return [.. _sessions.Values];
    }

    public bool TryGet(string? sessionId, out UploadSessionRecord record)
    {
        EnsureAvailable();
        record = null!;
        if (string.IsNullOrWhiteSpace(sessionId)) return false;
        lock (_gate) return _sessions.TryGetValue(sessionId, out record!);
    }

    /// <summary>The identity that already opened a session for this key, if any. Makes creation retry-safe.</summary>
    public UploadSessionRecord? FindByIdempotencyKey(UploadOwner owner, string idempotencyKey)
    {
        EnsureAvailable();
        if (string.IsNullOrWhiteSpace(idempotencyKey)) return null;
        lock (_gate)
        {
            foreach (var session in _sessions.Values)
                if (string.Equals(session.IdempotencyKey, idempotencyKey, StringComparison.Ordinal)
                    && session.Owner == owner)
                    return session;
        }
        return null;
    }

    public int CountFor(Guid subjectId)
    {
        lock (_gate)
        {
            var count = 0;
            foreach (var session in _sessions.Values)
                if (session.Owner.SubjectId == subjectId) count++;
            return count;
        }
    }

    public int Count
    {
        get { lock (_gate) return _sessions.Count; }
    }

    public void Add(UploadSessionRecord record)
    {
        lock (_gate)
        {
            EnsureAvailable();
            _sessions.Add(record.SessionId, record);
            try { Persist(); }
            catch { _sessions.Remove(record.SessionId); throw; }
        }
    }

    /// <summary>Advances the confirmed offset and activity stamp of a live session.</summary>
    public UploadSessionRecord? Advance(string sessionId, long offset, DateTimeOffset activity)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(sessionId, out var session)) return null;
            var updated = session with { Offset = offset, LastActivityAt = activity };
            _sessions[sessionId] = updated;
            try { Persist(); }
            catch { _sessions[sessionId] = session; throw; }
            return updated;
        }
    }

    internal UploadSessionRecord SetCommitStarted(UploadSessionRecord expected, bool started)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(expected.SessionId, out var current) || current != expected
                || current.CommitStarted == started || current.Offset != current.Length)
                throw new InvalidOperationException("Upload session changed before commit.");
            var updated = current with { CommitStarted = started };
            _sessions[current.SessionId] = updated;
            try { Persist(); }
            catch { _sessions[current.SessionId] = current; throw; }
            return updated;
        }
    }

    public bool Remove(string sessionId)
    {
        lock (_gate)
        {
            if (!_sessions.Remove(sessionId, out var session)) return false;
            try { Persist(); }
            catch { _sessions[sessionId] = session; throw; }
            return true;
        }
    }

    private void Load()
    {
        try
        {
            string payload;
            try { payload = File.ReadAllText(_indexPath); }
            catch (FileNotFoundException) { return; }

            var envelope = JsonSerializer.Deserialize<string>(payload) ?? throw new JsonException();
            var loaded = JsonSerializer.Deserialize<List<UploadSessionRecord>>(
                _protector.Unprotect(envelope), RelaxKonOsJsonOptions.Default) ?? throw new JsonException();
            foreach (var session in loaded)
            {
                if (session?.Owner is not { } owner || owner.SubjectId == Guid.Empty ||
                    owner.WorkspaceId == Guid.Empty || owner.DeviceId == Guid.Empty ||
                    owner.AppId is not null && string.IsNullOrWhiteSpace(owner.AppId) ||
                    !Guid.TryParseExact(session.SessionId, "N", out _) ||
                    session.Offset < 0 || session.Offset > session.Length || session.ChunkSize <= 0 ||
                    !UploadSessionService.IsOwnedStagingPath(session) || !_sessions.TryAdd(session.SessionId, session))
                    throw new JsonException("Invalid protected upload record.");
            }
        }
        catch (Exception exception) when (exception is JsonException or CryptographicException or IOException or UnauthorizedAccessException)
        {
            // Never let an empty dictionary supersede an index whose keys are temporarily unavailable.
            _sessions.Clear();
            _unavailable = true;
            _logger.LogError("Upload index unavailable. Recovery and cleanup suspended ({Failure}).", exception.GetType().Name);
        }
    }

    private void Persist()
    {
        var temporary = _indexPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var created = false;
        try
        {
            var envelope = _protector.Protect(JsonSerializer.Serialize(_sessions.Values.ToArray(), RelaxKonOsJsonOptions.Default));
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(output, envelope);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, _indexPath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(exception, "File upload session index could not be written. Index={IndexPath}", _indexPath);
            try { if (created) File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
