using RelaxKonOS.CloudStorage.Transport;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.ServerModule.CloudStorage;

internal sealed class CloudUploadSessions(string dataPath, Func<Guid, Guid, string, bool> current)
{
    internal const long MaximumFileBytes = 4L * 1024 * 1024 * 1024;
    private const long QuotaBytes = 2 * MaximumFileBytes;
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);
    private readonly string _root = Path.Combine(dataPath, "uploads");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private sealed class Publication(Session session, CancellationTokenSource cancellation)
    {
        internal Session Session { get; } = session;
        internal CancellationTokenSource Cancellation { get; } = cancellation;
        internal Task Task { get; set; } = System.Threading.Tasks.Task.CompletedTask;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Publication> _publishing = new();

    // Connection writes can be triggered by OAuth refresh inside a publication. Never wait
    // on the staging gate or provider callbacks while holding the connection writer lock.
    internal void CancelInvalidPublications()
    {
        foreach (var job in _publishing.Values)
        {
            if (IsCurrent(job.Session)) continue;
            try { _ = job.Cancellation.CancelAsync(); }
            catch (ObjectDisposedException) { /* The publication already finished. */ }
        }
    }

    private bool IsCurrent(Session session) => current(session.Owner, session.Connection, session.Revision);
    private Task? _sweeper;

    internal void StartSweep() => _sweeper = SweepAsync();

    private sealed record Session(string Id, Guid Owner, Guid Connection, string Revision, string Key, string Path,
        long Length, DateTimeOffset? LastModifiedUtc, long Offset, DateTimeOffset ExpiresAt,
        string State = "receiving", int FailureStatus = 0, bool CredentialsRejected = false, bool Replace = false);

    internal async Task<IResult> CreateAsync(Guid owner, Guid connection, string revision, string key, string path,
        long length, DateTimeOffset? lastModifiedUtc, bool replace, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || length < 0)
            return Problem(400, "cloud-upload-invalid");
        if (length > MaximumFileBytes) return Problem(413, "cloud-upload-file-too-large");
        await _gate.WaitAsync(ct);
        try
        {
            if (!current(owner, connection, revision)) return Problem(404, FileUploadProblemCodes.SessionNotFound);
            Directory.CreateDirectory(_root);
            var active = new List<Session>();
            foreach (var file in Directory.EnumerateFiles(_root, "*.json"))
            {
                var record = await ReadAsync(Path.GetFileNameWithoutExtension(file), ct);
                if (record is null) continue;
                if ((record.ExpiresAt <= DateTimeOffset.UtcNow || record.Owner == owner && record.Connection == connection
                    && !IsCurrent(record)) && !_publishing.ContainsKey(record.Id))
                    Remove(record);
                else active.Add(record);
            }

            var previous = active.FirstOrDefault(record => record.Owner == owner && record.Connection == connection
                && record.Revision == revision && record.Key == key);
            if (previous is not null)
                return previous.Path == path && previous.Length == length && previous.LastModifiedUtc == lastModifiedUtc
                    && previous.Replace == replace
                    ? Results.Ok(Describe(previous))
                    : Problem(409, FileUploadProblemCodes.IdempotencyConflict);
            if (active.Count >= 4096 || active.Count(record => record.State is "receiving" or "publishing") >= 128
                || active.Count(record => record.Owner == owner && record.State is "receiving" or "publishing") >= 8)
                return Problem(429, FileUploadProblemCodes.TooManyUploads);
            var reserved = active.Where(record => File.Exists(Data(record.Id))).Sum(record => record.Length);
            var remaining = active.Where(record => File.Exists(Data(record.Id))).Sum(record => record.Length - record.Offset);
            if (reserved + length > QuotaBytes
                || new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_root))!).AvailableFreeSpace < length + remaining)
                return Problem(507, FileUploadProblemCodes.InsufficientStorage);
            if (!current(owner, connection, revision)) return Problem(404, FileUploadProblemCodes.SessionNotFound);
            var session = new Session(Guid.NewGuid().ToString("N"), owner, connection, revision, key, path, length, lastModifiedUtc, 0,
                DateTimeOffset.UtcNow + Lifetime, Replace: replace);
            using (File.Open(Data(session.Id), FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            try { await SaveAsync(session, ct); }
            catch { File.Delete(Data(session.Id)); throw; }
            return Results.Ok(Describe(session));
        }
        finally { _gate.Release(); }
    }

    internal async Task<IResult> HandleAsync(HttpContext http, Guid owner, Guid connection, string revision, string id,
        string action, long? offset, long? length, string? contentHash,
        Func<string, Stream, bool, CancellationToken, Task> publish,
        Func<CancellationToken, ValueTask<bool>>? canPublish = null)
    {
        var ct = http.RequestAborted;
        await _gate.WaitAsync(ct);
        try
        {
            var session = await ReadAsync(id, ct);
            if (session is null || session.Owner != owner || session.Connection != connection || session.Revision != revision
                || !IsCurrent(session))
                return Problem(404, FileUploadProblemCodes.SessionNotFound);
            if (session.ExpiresAt <= DateTimeOffset.UtcNow && !_publishing.ContainsKey(id))
            {
                Remove(session);
                return Problem(410, FileUploadProblemCodes.SessionExpired);
            }
            switch (action)
            {
                case "get":
                    return Results.Ok(Describe(session));
                case "abort":
                {
                    if (_publishing.TryGetValue(id, out var publication))
                    {
                        publication.Cancellation.Cancel();
                        return Results.Accepted();
                    }
                    Remove(session);
                    return Results.NoContent();
                }
                case "append":
                {
                    http.Response.Headers[FileUploadProtocol.OffsetHeader] = session.Offset.ToString(CultureInfo.InvariantCulture);
                    if (session.State != "receiving") return Problem(409, "cloud-upload-not-receiving");
                    switch (length)
                    {
                        case null or <= 0:
                            return Problem(411, FileUploadProblemCodes.LengthRequired);
                        case > FileUploadProtocol.DefaultChunkSize:
                            return Problem(413, FileUploadProblemCodes.ChunkTooLarge);
                    }

                    if (offset != session.Offset) return Problem(409, FileUploadProblemCodes.OffsetMismatch);
                    if (length > session.Length - session.Offset) return Problem(409, FileUploadProblemCodes.LengthExceeded);
                    long confirmed;
                    try
                    {
                        using var chunkDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        chunkDeadline.CancelAfter(TimeSpan.FromSeconds(90));
                        confirmed = await ResumableUploadStaging.AppendAsync(Data(id), session.Offset, length.Value,
                            http.Request.Body, chunkDeadline.Token, requireEndOfBody: true);
                    }
                    catch (Exception error) when (error is EndOfStreamException or InvalidDataException)
                    {
                        return Problem(400, "cloud-upload-chunk-length-mismatch");
                    }
                    if (!IsCurrent(session)) return Problem(404, FileUploadProblemCodes.SessionNotFound);
                    await SaveAsync(session with { Offset = confirmed, ExpiresAt = DateTimeOffset.UtcNow + Lifetime }, ct);
                    http.Response.Headers[FileUploadProtocol.OffsetHeader] = confirmed.ToString(CultureInfo.InvariantCulture);
                    return Results.NoContent();
                }
            }

            switch (session.State)
            {
                case "complete":
                    return Results.Ok(Entry(session));
                case "failed":
                    return session.CredentialsRejected
                        ? CloudStorageModule.CredentialProblem()
                        : Problem(session.FailureStatus, session.FailureStatus == 409 && !session.Replace
                            ? CloudStorageApi.UploadReplaceAvailable : "cloud-upload-publish-failed");
                case "publishing":
                    return _publishing.ContainsKey(id) ? Results.Accepted() : Problem(409, "cloud-upload-publish-unconfirmed");
            }

            if (session.Offset != session.Length) return Problem(409, FileUploadProblemCodes.Incomplete);
            if (contentHash is not null && (contentHash.Length != 64 || !contentHash.All(char.IsAsciiHexDigit)))
                return Problem(400, "cloud-upload-invalid-hash");
            if (_publishing.Count >= 4) return Problem(429, FileUploadProblemCodes.TooManyUploads);
            if (canPublish is not null && !await canPublish(ct)) return Problem(503, CloudStorageApi.ProviderUnavailable);
            if (!IsCurrent(session)) return Problem(404, FileUploadProblemCodes.SessionNotFound);
            session = session with { State = "publishing", ExpiresAt = DateTimeOffset.UtcNow + Lifetime };
            await SaveAsync(session, ct);
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
            var job = new Publication(session, cancellation);
            _publishing[id] = job;
            job.Task = PublishAsync(session, contentHash, publish, cancellation);
            return Results.Accepted();
        }
        finally { _gate.Release(); }
    }

    private async Task PublishAsync(Session session, string? contentHash, Func<string, Stream, bool, CancellationToken, Task> publish,
        CancellationTokenSource cancellation)
    {
        var status = 0;
        var credentialsRejected = false;
        try
        {
            await using var file = File.OpenRead(Data(session.Id));
            if (file.Length != session.Length) status = 422;
            else if (contentHash is not null && !Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file,
                cancellation.Token)).Equals(contentHash, StringComparison.OrdinalIgnoreCase))
                status = 422;
            else
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (!IsCurrent(session)) throw new InvalidOperationException("cloud-storage-connection-changed");
                file.Position = 0;
                await publish(session.Path, file, session.Replace, cancellation.Token);
            }
        }
        catch (Exception error)
        {
            credentialsRejected = CloudStorageModule.CredentialsRejected(error);
            var upstream = (error as HttpRequestException)?.StatusCode;
            status = upstream is System.Net.HttpStatusCode.PreconditionFailed or System.Net.HttpStatusCode.Conflict ? 409 : 502;
        }

        await _gate.WaitAsync();
        try
        {
            if (!IsCurrent(session) || cancellation.IsCancellationRequested && !_stopping.IsCancellationRequested) Remove(session);
            else
            {
                await SaveAsync(session with { State = status == 0 ? "complete" : "failed", FailureStatus = status, CredentialsRejected = credentialsRejected }, default);
                File.Delete(Data(session.Id));
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally { _publishing.TryRemove(session.Id, out _); cancellation.Dispose(); _gate.Release(); }
    }

    internal async Task StopAsync(CancellationToken ct)
    {
        await _stopping.CancelAsync();
        if (_sweeper is not null) await _sweeper.WaitAsync(ct);
        await _gate.WaitAsync(ct);
        Task[] jobs;
        try { jobs = _publishing.Values.Select(publication => publication.Task).ToArray(); }
        finally { _gate.Release(); }
        await Task.WhenAll(jobs).WaitAsync(ct);
    }

    private async Task SweepAsync()
    {
        var ct = _stopping.Token;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        try
        {
            do
            {
                await _gate.WaitAsync(ct);
                try
                {
                    if (!Directory.Exists(_root)) continue;
                    foreach (var file in Directory.EnumerateFiles(_root, "*.json"))
                    {
                        var session = await ReadAsync(Path.GetFileNameWithoutExtension(file), ct);
                        if (session is not null && session.ExpiresAt <= DateTimeOffset.UtcNow
                            && !_publishing.ContainsKey(session.Id)) Remove(session);
                    }
                    foreach (var file in Directory.EnumerateFiles(_root, "*" + FileUploadProtocol.StagingExtension))
                    {
                        var id = Path.GetFileNameWithoutExtension(file);
                        if (id.Length == 32 && id.All(char.IsAsciiHexDigitLower) && !_publishing.ContainsKey(id)
                            && !File.Exists(Metadata(id))) File.Delete(file);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
                finally { _gate.Release(); }
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task<Session?> ReadAsync(string id, CancellationToken ct)
    {
        if (id.Length != 32 || !id.All(char.IsAsciiHexDigitLower)) return null;
        var file = Metadata(id);
        if (!File.Exists(file)) return null;
        var record = JsonSerializer.Deserialize<Session>(await File.ReadAllBytesAsync(file, ct));
        return record is not null && record.Id == id && record.Length is >= 0 and <= MaximumFileBytes
            && record.Offset >= 0 && record.Offset <= record.Length ? record : null;
    }

    private async Task SaveAsync(Session session, CancellationToken ct)
    {
        var file = Metadata(session.Id);
        var temporary = file + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(session), ct);
            File.Move(temporary, file, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private void Remove(Session session)
    {
        File.Delete(Data(session.Id));
        File.Delete(Metadata(session.Id));
    }

    private string Data(string id) => Path.Combine(_root, id + FileUploadProtocol.StagingExtension);
    private string Metadata(string id) => Path.Combine(_root, id + ".json");

    private static UploadSessionDto Describe(Session session) =>
        new(session.Id, session.Offset, session.Length, FileUploadProtocol.DefaultChunkSize, false, session.ExpiresAt);

    private static FileEntryDto Entry(Session session) => new(CloudTransport.Reference(session.Path),
        session.Path.Split('/')[^1], Path.GetExtension(session.Path), session.Length, null, null, null, false, false, "application/octet-stream");

    private static IResult Problem(int status, string code) =>
        Results.Problem(statusCode: status, title: code, extensions: new Dictionary<string, object?> { ["problemCode"] = code });
}
