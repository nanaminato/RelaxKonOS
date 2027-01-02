using RelaxKonOS.PrivilegedHelper;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.HostMode;

namespace RelaxKonOS.Server.Files;

/// <summary>In-memory, identity-scoped file jobs. Never replays jobs after a server restart.</summary>
public sealed partial class FileOperationService(IPrivilegedFileService privileged,
    IServerModeResolver mode,
    IServiceScopeFactory executionScopes, IUserExecutionTransport executionTransport) : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Job> _jobs = [];
    private readonly HashSet<Job> _active = [];
    private readonly SemaphoreSlim _workers = new(2);
    private bool _disposed;
    private readonly byte[] _credentialKey = RandomNumberGenerator.GetBytes(32);
    private static StringComparison Comparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public FileOperationDto Start(Func<FileOperationKind, bool> authorized, string owner, ClaimsPrincipal principal, StartFileOperationRequest request)
    {
        if (!authorized(request.Kind)) throw new UnauthorizedAccessException();
        // A job outlives its HTTP request. Resolve and freeze the authenticated OS identity now;
        // background work must never fall back to the Server service account later.
        UserExecutionContext? executionContext = null;
        var rootExecution = false;
        if (mode.Mode == ServerMode.System || OperatingSystem.IsWindows())
        {
            // A file job outlives the request. Resolve the identity in a short-lived scope and
            // retain only the immutable execution context, never the scoped resolver itself.
            using var scope = executionScopes.CreateScope();
            var authorization = scope.ServiceProvider.GetRequiredService<IHostFileAuthorizationService>();
            rootExecution = authorization.IsRoot(principal);
            if (!rootExecution)
                executionContext = scope.ServiceProvider.GetRequiredService<IUserExecutionContextResolver>().Resolve(principal);
        }
        if (request.RequestId == Guid.Empty || !Enum.IsDefined(request.Kind) || request.Items is null
            || request.Items.Count is < 1 or > 1000 || request.Items.Any(item => item is null)) throw new ArgumentException("Invalid operation request (1–1000 items required).");
        var archive = request.Kind is FileOperationKind.Compress or FileOperationKind.Extract;
        request.Credentials?.Validate();
        if (!archive && request.Credentials is not null) throw new ArgumentException("Passwords are only valid for archive operations.");
        var fingerprint = request.Credentials is null ? [] : HMACSHA256.HashData(_credentialKey, Encoding.UTF8.GetBytes(request.Credentials.Password));
        if (request.Kind == FileOperationKind.Extract && request.Items.Count != 1)
            throw new ArgumentException("Extraction requires one archive.");
        var cloud = request.Kind is FileOperationKind.CloudUpload or FileOperationKind.CloudDownload;
        if (cloud != (request.Cloud is not null)) throw new ArgumentException("Invalid cloud transfer options.");
        var items = cloud ? NormalizeCloudItems(request) : request.Items.Select(item =>
        {
            var source = Normalize(item.SourcePath);
            if (Path.GetPathRoot(source) == source) throw new ArgumentException("A filesystem root cannot be operated on.");
            var destination = request.Kind == FileOperationKind.Delete ? null : Normalize(item.DestinationPath!);
            if (destination is not null && ((PathSafety.IsWithin(source, destination) || PathSafety.IsWithin(destination, source))
                && !(request.Kind == FileOperationKind.Extract && !PathSafety.IsWithin(source, destination))
                && !(request.Kind == FileOperationKind.Copy && string.Equals(source, destination, Comparison))))
                throw new ArgumentException("Cannot move or copy an item into itself or its descendants.");
            return new FileOperationItem(source, destination);
        }).ToArray();
        if (!cloud && items.Any(item => items.Any(other => other != item && PathSafety.IsWithin(other.SourcePath, item.SourcePath))))
            throw new ArgumentException("Overlapping source selections must be normalized before submission.");
        if (items.Select(x => x.SourcePath).Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Count() != items.Length)
            throw new ArgumentException("Duplicate sources.");
        if (request.Kind == FileOperationKind.Compress && items.Select(i => i.DestinationPath).Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Count() != 1)
            throw new ArgumentException("Compression requires one shared destination.");
        if (!cloud && !archive && items.Any(item => item.DestinationPath is { } destination && items.Any(other => other != item
            && (PathSafety.IsWithin(other.SourcePath, destination) || PathSafety.IsWithin(destination, other.SourcePath)
                || other.DestinationPath is { } d && (PathSafety.IsWithin(d, destination) || PathSafety.IsWithin(destination, d))))))
            throw new ArgumentException("Overlapping source and destination selections.");
        if (request.Kind == FileOperationKind.Compress && items.Any(item => items.Any(other => PathSafety.IsWithin(other.SourcePath, item.DestinationPath!) || PathSafety.IsWithin(item.DestinationPath!, other.SourcePath))))
            throw new ArgumentException("Archive source and destination trees overlap.");
        if (mode.Mode == ServerMode.User && !OperatingSystem.IsWindows())
        {
            var local = new LocalFileService(mode);
            foreach (var item in items)
            {
                if (request.Kind != FileOperationKind.CloudDownload) local.EnsureUserModePath(item.SourcePath);
                if (item.DestinationPath is { } destination) local.EnsureUserModePath(destination);
            }
        }
        request = request with { Items = items };
        lock (_gate)
        {
            if (!authorized(request.Kind)) throw new UnauthorizedAccessException();
            ObjectDisposedException.ThrowIf(_disposed, this);
            var existing = _jobs.Values.FirstOrDefault(j => j.Owner == owner && j.Request.RequestId == request.RequestId);
            if (existing is not null)
            {
                if (existing.Request.Kind != request.Kind || existing.Request.Cloud != request.Cloud || !existing.Request.Items.SequenceEqual(items)
                    || !CryptographicOperations.FixedTimeEquals(existing.CredentialFingerprint, fingerprint))
                    throw new ArgumentException("Request ID was already used for a different operation.");
                return existing.Snapshot();
            }
            foreach (var old in _jobs.Values.Where(j => j.Snapshot().IsTerminal && j.CreatedAt < DateTimeOffset.UtcNow.AddHours(-1)).ToArray())
                _jobs.Remove(old.Id);
            while (_jobs.Count >= 256)
            {
                var oldest = _jobs.Values.Where(j => j.Snapshot().IsTerminal).OrderBy(j => j.CreatedAt).FirstOrDefault();
                if (oldest is null) break;
                _jobs.Remove(oldest.Id);
            }
            if (_jobs.Count >= 256 || _jobs.Values.Count(j => !j.Snapshot().IsTerminal) >= 32)
                throw new InvalidOperationException("Operation capacity reached. Clear or wait for existing operations.");
            var job = new Job(owner, new ClaimsPrincipal(principal.Identities.Select(identity => identity.Clone())), request, executionContext, rootExecution, fingerprint);
            _jobs.Add(job.Id, job);
            // Only the detached actor and job data may reach the worker, never the request context.
            using (ExecutionContext.SuppressFlow())
                _ = Task.Run(() => RunAsync(job));
            return job.Snapshot();
        }
    }

    private static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new ArgumentException("Absolute paths required.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    public IReadOnlyList<FileOperationDto> List(string owner)
    {
        lock (_gate) return _jobs.Values.Where(j => j.Owner == owner).Select(j => j.Snapshot()).OrderBy(j => j.CreatedAt).ToArray();
    }
    private Job Find(string owner, Guid id)
    {
        lock (_gate) return _jobs.TryGetValue(id, out var job) && job.Owner == owner ? job : throw new KeyNotFoundException();
    }
    public FileOperationDto Get(string owner, Guid id) => Find(owner, id).Snapshot();
    public FileOperationDto Cancel(Func<FileOperationKind, bool> authorized, string owner, Guid id)
    {
        var job = Find(owner, id);
        lock (job.Gate)
        {
            if (!authorized(job.Request.Kind)) throw new UnauthorizedAccessException();
            if (!job.Snapshot().IsTerminal)
            {
                job.State = FileOperationState.Cancelling;
                job.Cancellation.Cancel();
            }
            return job.Snapshot();
        }
    }
    public FileOperationDto Decide(Func<FileOperationKind, bool> authorized, string owner, Guid id, FileOperationDecisionRequest request, ClaimsPrincipal? principal = null)
    {
        var job = Find(owner, id);
        lock (job.Gate)
        {
            if (!authorized(job.Request.Kind)) throw new UnauthorizedAccessException();
            if (job.LastDecision == request with { Credentials = null }) return job.Snapshot();
            if (job.State != FileOperationState.WaitingForDecision || job.Decision?.Task.IsCompleted == true || job.Issue?.Id != request.IssueId
                || !job.Issue.Choices.Contains(request.Action)) throw new ArgumentException("The issue or decision is no longer valid.");
            var passwordIssue = job.Issue.Code is "archive-password-required" or "archive-password-invalid";
            if (passwordIssue && request.Action == FileOperationDecision.Retry)
            {
                if (request.Credentials is null || request.ApplyToAll) throw new ArgumentException("An archive password is required for this retry.");
                request.Credentials.Validate();
                job.Credentials = request.Credentials;
            }
            else if (request.Credentials is not null) throw new ArgumentException("Unexpected archive password.");
            if (principal is not null) job.Principal = new ClaimsPrincipal(principal.Identities.Select(identity => identity.Clone()));
            job.LastDecision = request with { Credentials = null };
            job.Decision!.TrySetResult(request with { Credentials = null });
            return job.Snapshot();
        }
    }

    private async Task RunAsync(Job job)
    {
        using var auditActor = PrivilegedAuditActorScope.Enter(job.Principal.FindFirstValue("sub") ?? job.Owner);
        var ct = job.Cancellation.Token;
        var outcome = FileOperationState.Failed;
        try
        {
            // Reserve intersecting path trees before entering the bounded I/O pool.
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    if (!_active.Any(other => Paths(job).Any(a => Paths(other).Any(b => PathSafety.IsWithin(a, b) || PathSafety.IsWithin(b, a)))))
                    { _active.Add(job); break; }
                }
                await Task.Delay(100, ct);
            }
            await _workers.WaitAsync(ct);
            job.HasWorker = true;
            job.SetState(FileOperationState.Running);
            if (job.Request.Kind is FileOperationKind.Compress or FileOperationKind.Extract)
                await ProcessArchiveAsync(job);
            else if (job.Request.Cloud is not null)
                await ProcessCloudAsync(job);
            else
            {
                foreach (var item in job.Request.Items)
                {
                    ct.ThrowIfCancellationRequested();
                    var destination = item.DestinationPath;
                    if (destination is not null && string.Equals(item.SourcePath, destination, Comparison))
                        destination = job.ExecutionContext is not null || job.RootExecution
                            ? await CopyNameUserAsync(job, destination, ct) : CopyName(destination);
                    if (await ProcessAsync(job, item.SourcePath, destination))
                        lock (job.Gate) job.Completed.Add(item.SourcePath);
                }
            }
            outcome = job.Cancellation.IsCancellationRequested ? FileOperationState.Cancelled
                : job.Skipped > 0 ? FileOperationState.CompletedWithIssues : FileOperationState.Completed;
        }
        catch (OperationCanceledException) { outcome = FileOperationState.Cancelled; }
        catch (Exception ex) { job.Detail(string.Empty, "failed", ex.Message); outcome = FileOperationState.Failed; }
        finally
        {
            if (outcome is FileOperationState.Cancelled or FileOperationState.Failed)
                foreach (var item in job.Request.Items.Where(i => !job.Completed.Contains(i.SourcePath)))
                    job.Detail(item.SourcePath, "incomplete", null);
            job.SetState(outcome);
            if (job.HasWorker) _workers.Release();
            lock (_gate) _active.Remove(job);
        }
    }
    private static IEnumerable<string> Paths(Job job) => job.Request.Kind == FileOperationKind.CloudDownload
        ? [Path.GetDirectoryName(job.Request.Items[0].DestinationPath!)!]
        : job.Request.Items.SelectMany(i =>
        // Reserve the parent for generated same-directory copies as their final name is not known yet.
        i.DestinationPath is { } d ? new[] { i.SourcePath, string.Equals(d, i.SourcePath, Comparison) ? Path.GetDirectoryName(d)! : d }
            : new[] { i.SourcePath });

    private async Task<bool> ProcessAsync(Job job, string source, string? destination)
    {
        if (mode.Mode == ServerMode.System || job.RootExecution)
            return await ProcessUserExecutionAsync(job, source, destination);

        var ct = job.Cancellation.Token;
        var replace = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            lock (job.Gate) { job.CurrentPath = source; job.Bytes = 0; job.TotalBytes = 0; }
            var identifiedFile = false;
            try
            {
                // Personal jobs run as the process account only after checking the frozen
                // execution identity. Repeat after every conflict, retry and child traversal.
                if (OperatingSystem.IsWindows())
                {
                    var context = job.ExecutionContext ?? throw new UnauthorizedAccessException();
                    var operation = job.Request.Kind switch
                    {
                        FileOperationKind.Copy => UserExecutionOperationKind.FileCopy,
                        FileOperationKind.Move => UserExecutionOperationKind.FileMove,
                        _ => UserExecutionOperationKind.FileDelete
                    };
                    if (context.Identity.Platform != HostPlatformKind.Windows ||
                        !new DirectUserExecutionService(mode).Validate(context, new UserExecutionRequest(
                            context.Identity, operation, Path: source, DestinationPath: destination,
                            Overwrite: replace, OperationId: Guid.NewGuid())).Success)
                        throw new UnauthorizedAccessException("Personal execution identity changed.");
                }
                else
                {
                    var local = new LocalFileService(mode);
                    local.EnsureUserModePath(source);
                    if (destination is not null) local.EnsureUserModePath(destination);
                }
                RejectLinks(source);
                if (destination is not null) RejectLinks(destination);
                var attributes = File.GetAttributes(source);
                var directory = attributes.HasFlag(FileAttributes.Directory);
                identifiedFile = !directory;
                var exists = destination is not null && Exists(destination);
                if (exists && !(directory && Directory.Exists(destination)) && !replace)
                {
                    var choices = !directory && !Directory.Exists(destination)
                        ? new[] { FileOperationDecision.Replace, FileOperationDecision.Skip, FileOperationDecision.KeepBoth }
                        : new[] { FileOperationDecision.Skip, FileOperationDecision.KeepBoth };
                    var decision = await AskAsync(job, "conflict", source, destination, "Destination already exists.", choices);
                    switch (decision)
                    {
                        case FileOperationDecision.Skip:
                            return Skip(job, source, "Destination already exists.");
                        case FileOperationDecision.KeepBoth:
                            destination = CopyName(destination!, directory);
                            break;
                    }

                    replace = decision == FileOperationDecision.Replace;
                    continue;
                }
                if (directory)
                {
                    if (destination is not null) Directory.CreateDirectory(destination);
                    var complete = true;
                    // Snapshot children before mutations. Reparse points are rejected per child.
                    foreach (var child in Directory.GetFileSystemEntries(source))
                        complete &= await ProcessAsync(job, child, destination is null ? null : Path.Combine(destination, Path.GetFileName(child)));
                    if (job.Request.Kind != FileOperationKind.Copy && complete)
                    {
                        ct.ThrowIfCancellationRequested();
                        Directory.Delete(source, recursive: false);
                    }
                    job.ProcessedOne(source, complete);
                    return complete;
                }
                if (job.Request.Kind == FileOperationKind.Delete)
                    File.Delete(source);
                else
                {
                    ct.ThrowIfCancellationRequested();
                    if (job.Request.Kind == FileOperationKind.Move && FileOperationRename.TryMove(source, destination!, replace))
                    {
                        job.ProcessedOne(source);
                        return true;
                    }
                    // A stream copy supports cancellation within large files, across volumes as well.
                    await CopyFileAsync(job, source, destination!, replace);
                    if (job.Request.Kind == FileOperationKind.Move)
                    {
                        // Once committed, finish removing the source before honoring cancellation.
                        // A deletion failure may leave both copies; report it and never claim a completed move.
                        identifiedFile = false; // A failed unlink must not trigger a second, privileged move.
                        File.Delete(source);
                    }
                }
                job.ProcessedOne(source);
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Existing privileged helper calls are opaque: no invented byte progress or forced interruption.
                if (ex is UnauthorizedAccessException && identifiedFile && TryAuthorize(job, source, destination) is { } authorized)
                {
                    try
                    {
                        // Never let the legacy helper recursively replace a directory or overwrite an unconfirmed file.
                        if (destination is not null && Directory.Exists(destination)) throw new IOException("Destination is a directory.");
                        await ExecutePrivilegedAsync(job, authorized, source, destination, replace);
                        job.ProcessedOne(source);
                        return true;
                    }
                    catch (Exception elevatedError) { ex = elevatedError; }
                }
                var code = ex switch
                {
                    UnauthorizedAccessException => "access-denied",
                    NotSupportedException => "unsupported",
                    FileNotFoundException or DirectoryNotFoundException => "not-found",
                    IOException when OperatingSystem.IsWindows() && (ex.HResult & 0xffff) is 32 or 33 => "in-use",
                    IOException when !OperatingSystem.IsWindows() && (ex.HResult & 0xffff) is 11 or 16 => "in-use",
                    IOException when (ex.HResult & 0xffff) == (OperatingSystem.IsWindows() ? 112 : 28) => "disk-full",
                    _ => "io-error",
                };
                var decision = await AskAsync(job, code, source, destination, ex.Message,
                    [FileOperationDecision.Retry, FileOperationDecision.Skip]);
                if (decision == FileOperationDecision.Skip) return Skip(job, source, ex.Message);
                replace = false; // A retry always rechecks destination conflicts.
            }
        }
    }

    /// <summary>
    /// System Mode counterpart of <see cref="ProcessAsync"/>. Each filesystem observation and
    /// mutation is a dedicated one-shot Helper request executed as the stored login identity;
    /// this background worker never opens a user path under the Server service account.
    /// </summary>
    private async Task<bool> ProcessUserExecutionAsync(Job job, string source, string? destination)
    {
        var ct = job.Cancellation.Token;
        var replace = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            lock (job.Gate) { job.CurrentPath = source; job.Bytes = 0; job.TotalBytes = 0; }
            FileSystemEntryDto? sourceInfo = null;
            FileSystemEntryDto? destinationInfo = null;
            var directory = false;
            try
            {
                sourceInfo = await GetUserInfoAsync(job, source, ct) ?? throw new FileNotFoundException("Source path was not found.", source);
                directory = sourceInfo.Type == FileSystemEntryType.Directory;
                destinationInfo = destination is null ? null : await GetUserInfoAsync(job, destination, ct);
                if (destinationInfo is not null && !(directory && destinationInfo.Type == FileSystemEntryType.Directory) && !replace)
                {
                    var choices = !directory && destinationInfo.Type != FileSystemEntryType.Directory
                        ? new[] { FileOperationDecision.Replace, FileOperationDecision.Skip, FileOperationDecision.KeepBoth }
                        : new[] { FileOperationDecision.Skip, FileOperationDecision.KeepBoth };
                    var decision = await AskAsync(job, "conflict", source, destination, "Destination already exists.", choices);
                    switch (decision)
                    {
                        case FileOperationDecision.Skip:
                            return Skip(job, source, "Destination already exists.");
                        case FileOperationDecision.KeepBoth:
                            destination = await CopyNameUserAsync(job, destination!, ct);
                            break;
                    }

                    replace = decision == FileOperationDecision.Replace;
                    continue;
                }

                switch (job.Request.Kind)
                {
                    case FileOperationKind.Delete:
                        await ExecuteUserAsync<bool>(job, UserExecutionOperationKind.FileDelete, source, cancellationToken: ct);
                        break;
                    case FileOperationKind.Move when (directory && destinationInfo?.Type == FileSystemEntryType.Directory):
                    {
                        // Directory.Move cannot merge into an existing directory. Reproduce the
                        // established job semantics through identity-bound enumeration and child
                        // moves, then remove the now-empty source directory as that same user.
                        var children = await ExecuteUserAsync<DirectoryDto>(job, UserExecutionOperationKind.FileListDirectory, source, cancellationToken: ct);
                        var complete = true;
                        foreach (var child in children.Directories.Select(item => item.Path).Concat(children.Files.Select(item => item.Path)))
                            complete &= await ProcessUserExecutionAsync(job, child, Path.Combine(destination!, Path.GetFileName(child)));
                        if (complete)
                            await ExecuteUserAsync<bool>(job, UserExecutionOperationKind.FileDelete, source, cancellationToken: ct);
                        job.ProcessedOne(source, complete);
                        return complete;
                    }
                    default:
                        await ExecuteUserAsync<FileSystemEntryDto>(job,
                            job.Request.Kind == FileOperationKind.Copy ? UserExecutionOperationKind.FileCopy : UserExecutionOperationKind.FileMove,
                            source, destination, overwrite: replace, cancellationToken: ct);
                        break;
                }
                job.ProcessedOne(source);
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or TimeoutException)
            {
                var code = ex switch
                {
                    UnauthorizedAccessException => "access-denied",
                    NotSupportedException => "unsupported",
                    InvalidOperationException => "user-execution-unavailable",
                    TimeoutException => "timeout",
                    FileNotFoundException or DirectoryNotFoundException => "not-found",
                    IOException when OperatingSystem.IsWindows() && (ex.HResult & 0xffff) is 32 or 33 => "in-use",
                    IOException when !OperatingSystem.IsWindows() && (ex.HResult & 0xffff) is 11 or 16 => "in-use",
                    IOException when (ex.HResult & 0xffff) == (OperatingSystem.IsWindows() ? 112 : 28) => "disk-full",
                    _ => "io-error",
                };
                var decision = await AskAsync(job, code, source, destination, ex.Message,
                    [FileOperationDecision.Retry, FileOperationDecision.Skip]);
                if (decision == FileOperationDecision.Skip) return Skip(job, source, ex.Message);
                replace = false;
            }
        }
    }

    private async Task<FileSystemEntryDto?> GetUserInfoAsync(Job job, string path, CancellationToken cancellationToken)
        => await ExecuteUserAsync<FileSystemEntryDto?>(job, UserExecutionOperationKind.FileGetInfo, path, cancellationToken: cancellationToken);

    private async Task<string> CopyNameUserAsync(Job job, string path, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(path);
        var dot = name.LastIndexOf('.');
        var stem = dot > 0 ? name[..dot] : name;
        var extension = dot > 0 ? name[dot..] : string.Empty;
        for (long number = 2; ; number++)
        {
            var candidate = Path.Combine(Path.GetDirectoryName(path)!, $"{stem} ({number}){extension}");
            if (await GetUserInfoAsync(job, candidate, cancellationToken) is null) return candidate;
        }
    }

    private async Task<T> ExecuteUserAsync<T>(Job job, UserExecutionOperationKind operation, string? path = null,
        string? destinationPath = null, bool overwrite = false, CancellationToken cancellationToken = default,
        long? offset = null, long? expectedBytes = null, string? content = null, ArchiveCredentials? archiveCredentials = null,
        Action<ArchiveExtractionProgress>? archiveProgress = null)
    {
        if (job.RootExecution)
            return await ExecutePrivilegedOperationAsync<T>(
                TryAuthorize(job, path!, destinationPath, Capability(operation)) == PrivilegedFileAuthorizationSource.HostRoot
                    ? PrivilegedFileAuthorizationSource.HostRoot : throw new UnauthorizedAccessException("Root session is no longer authorized."),
                operation, path, destinationPath, overwrite, cancellationToken, offset, expectedBytes, content);
        var context = job.ExecutionContext ?? throw new InvalidOperationException("A user-execution context is required.");
        if (mode.Mode == ServerMode.User && OperatingSystem.IsWindows())
        {
            var request = new UserExecutionRequest(context.Identity, operation, Path: path,
                DestinationPath: destinationPath, Overwrite: overwrite, OperationId: Guid.NewGuid(),
                Offset: offset, ExpectedBytes: expectedBytes, ContentBase64: content, ArchiveCredentials: archiveCredentials);
            if (!new DirectUserExecutionService(mode).Validate(context, request).Success)
                throw new UnauthorizedAccessException("Personal execution identity changed.");
            try { return (T)(await DirectUserExecutionOperations.ExecuteAsync(new LocalFileService(mode), request, cancellationToken, archiveProgress))!; }
            catch (UnauthorizedAccessException)
            {
                if (operation == UserExecutionOperationKind.FileExtractArchive
                    || TryAuthorize(job, path!, destinationPath, Capability(operation)) is not { } personalAuthorization) throw;
                return await ExecutePrivilegedOperationAsync<T>(personalAuthorization, operation, path, destinationPath, overwrite, cancellationToken, offset, expectedBytes, content);
            }
        }
        var executionRequest = new UserExecutionRequest(context.Identity, operation,
            Path: path, DestinationPath: destinationPath, Overwrite: overwrite, OperationId: Guid.NewGuid(),
            Offset: offset, ExpectedBytes: expectedBytes, ContentBase64: content, ArchiveCredentials: archiveCredentials);
        var response = operation == UserExecutionOperationKind.FileExtractArchive && archiveProgress is not null
            ? await executionTransport.ExecuteArchiveAsync(executionRequest, archiveProgress, cancellationToken)
            : await executionTransport.ExecuteAsync(executionRequest, cancellationToken);
        switch (response.Success)
        {
            case false when operation != UserExecutionOperationKind.FileExtractArchive && response.ProblemCode == UserExecutionProblemCode.AccessDenied
                && TryAuthorize(job, path!, destinationPath, Capability(operation)) is { } authorized:
                return await ExecutePrivilegedOperationAsync<T>(authorized, operation, path, destinationPath, overwrite, cancellationToken, offset, expectedBytes, content);
            case false:
                throw response.ProblemCode switch
                {
                    UserExecutionProblemCode.AccessDenied => new UnauthorizedAccessException("Access denied for the authenticated OS user."),
                    UserExecutionProblemCode.NotFound => new FileNotFoundException("User-execution path was not found.", path),
                    UserExecutionProblemCode.Conflict => new IOException("User-execution file operation failed."),
                    UserExecutionProblemCode.InvalidRequest or UserExecutionProblemCode.ContentTooLarge => new ArgumentException("Invalid user-execution file request."),
                    UserExecutionProblemCode.TimedOut => new TimeoutException("User-execution file operation timed out."),
                    UserExecutionProblemCode.ArchivePasswordRequired => new ArchivePasswordException(),
                    UserExecutionProblemCode.ArchivePasswordInvalid => new ArchivePasswordException(true),
                    UserExecutionProblemCode.ArchiveInvalid => new InvalidDataException("Invalid archive content."),
                    _ => new InvalidOperationException("User-execution Helper is unavailable."),
                };
        }

        try { return JsonSerializer.Deserialize<T>(Convert.FromBase64String(response.OutputBase64!), RelaxKonOsJsonOptions.Default)!; }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            throw new InvalidOperationException("User-execution Helper returned an invalid result.");
        }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    private static void RejectLinks(string path)
    {
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    throw new NotSupportedException("Symbolic links and reparse points are not supported by file jobs yet.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
    private static string CopyName(string path, bool? isDirectory = null)
    {
        var name = Path.GetFileName(path);
        var dot = (isDirectory ?? Directory.Exists(path)) ? -1 : name.LastIndexOf('.');
        var stem = dot > 0 ? name[..dot] : name;
        var extension = dot > 0 ? name[dot..] : string.Empty;
        for (long n = 2; ; n++)
        {
            var candidate = Path.Combine(Path.GetDirectoryName(path)!, $"{stem} ({n}){extension}");
            if (!Exists(candidate)) return candidate;
        }
    }
    private static bool Skip(Job job, string path, string message)
    {
        lock (job.Gate) { job.Skipped++; job.Processed++; }
        job.Detail(path, "skipped", message);
        return false;
    }

    private async Task<FileOperationDecision> AskAsync(Job job, string code, string source, string? destination,
        string message, FileOperationDecision[] choices)
    {
        Task<FileOperationDecisionRequest> pending;
        lock (job.Gate)
        {
            if (job.Defaults.TryGetValue(code, out var automatic) && choices.Contains(automatic)) return automatic;
            job.Issue = new FileOperationIssue(Guid.NewGuid(), code, source, destination, message, choices);
            job.Decision = new TaskCompletionSource<FileOperationDecisionRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending = job.Decision.Task;
            job.State = FileOperationState.WaitingForDecision;
        }
        _workers.Release();
        job.HasWorker = false;
        try
        {
            var decision = await pending.WaitAsync(job.Cancellation.Token);
            lock (job.Gate)
            {
                if (decision.ApplyToAll && decision.Action != FileOperationDecision.Retry) job.Defaults[code] = decision.Action;
            }
            await _workers.WaitAsync(job.Cancellation.Token);
            job.HasWorker = true;
            job.SetState(FileOperationState.Running);
            return decision.Action;
        }
        finally { lock (job.Gate) { job.Issue = null; job.Decision = null; } }
    }

    private static async Task CopyFileAsync(Job job, string source, string destination, bool replace)
    {
        var ct = job.Cancellation.Token;
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".relaxkonos-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
            {
                lock (job.Gate) job.TotalBytes = input.Length;
                var buffer = new byte[131072];
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    lock (job.Gate) job.Bytes += read;
                }
                await output.FlushAsync(ct);
            }
            ct.ThrowIfCancellationRequested();
            File.SetLastWriteTimeUtc(temporary, File.GetLastWriteTimeUtc(source));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(source));
            RejectLinks(destination);
            if (Directory.Exists(destination)) throw new IOException("Destination is a directory.");
            ct.ThrowIfCancellationRequested();
            if (replace) File.Move(temporary, destination, overwrite: true);
            else FileOperationRename.PublishNew(temporary, destination);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception ex) { job.Detail(temporary, "cleanup-failed", ex.Message); }
        }
    }
    private PrivilegedFileAuthorizationSource? TryAuthorize(Job job, string source, string? destination,
        FileElevationCapability? capability = null)
    {
        using var scope = executionScopes.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IHostFileAuthorizationService>().Authorize(job.Principal,
            capability ?? Capability(job.Request.Kind), destination is null ? [source] : [source, destination]);
    }
    private static FileElevationCapability Capability(UserExecutionOperationKind kind) => kind switch
    {
        UserExecutionOperationKind.FileCopy => FileElevationCapability.Copy,
        UserExecutionOperationKind.FileMove => FileElevationCapability.Move,
        UserExecutionOperationKind.FileDelete => FileElevationCapability.Delete,
        UserExecutionOperationKind.FileCreateDirectory => FileElevationCapability.CreateDirectory,
        UserExecutionOperationKind.FileCreateStaging or UserExecutionOperationKind.FileAppendStaging => FileElevationCapability.Upload,
        _ => FileElevationCapability.Read,
    };
    private static FileElevationCapability Capability(FileOperationKind kind) => kind switch
    {
        FileOperationKind.Copy => FileElevationCapability.Copy,
        FileOperationKind.Move => FileElevationCapability.Move,
        FileOperationKind.Delete => FileElevationCapability.Delete,
        _ => throw new InvalidOperationException("Archive jobs authorize each filesystem request separately."),
    };
    private async Task ExecutePrivilegedAsync(Job job, PrivilegedFileAuthorizationSource authorization, string source, string? destination, bool replace)
    {
        // Cancellation is honored after the opaque helper finishes; passing a cancelled token would
        // only abandon the IPC response and could falsely report that its mutation was cancelled.
        lock (job.Gate) { job.Bytes = 0; job.TotalBytes = 0; }
        switch (job.Request.Kind)
        {
            case FileOperationKind.Copy: await privileged.CopyAsync(authorization, source, destination!, replace); break;
            case FileOperationKind.Move: await privileged.MoveAsync(authorization, source, destination!, replace); break;
            case FileOperationKind.Delete: await privileged.DeleteAsync(authorization, source); break;
            default: throw new InvalidOperationException("Unsupported privileged file job operation.");
        }
    }
    private async Task<T> ExecutePrivilegedOperationAsync<T>(PrivilegedFileAuthorizationSource source,
        UserExecutionOperationKind operation, string? path, string? destination, bool overwrite, CancellationToken ct,
        long? offset = null, long? expectedBytes = null, string? content = null)
    {
        object? result = operation switch
        {
            UserExecutionOperationKind.FileGetInfo => await privileged.GetInfoAsync(source, path!, ct),
            UserExecutionOperationKind.FileGetProperties => await privileged.GetPropertiesAsync(source, path!, ct),
            UserExecutionOperationKind.FileRead => await ReadPrivilegedArchiveChunkAsync(source, path!, offset!.Value, expectedBytes!.Value, ct),
            UserExecutionOperationKind.FileCreateDirectory => await CreatePrivilegedArchiveDirectoryAsync(source, path!, ct),
            UserExecutionOperationKind.FileCreateStaging => await CreatePrivilegedArchiveStagingAsync(source, path!, ct),
            UserExecutionOperationKind.FileAppendStaging => await AppendPrivilegedArchiveChunkAsync(source, path!, offset!.Value, content!, ct),
            UserExecutionOperationKind.FileListDirectory => await privileged.ListDirectoryAsync(source, path!, ct),
            UserExecutionOperationKind.FileCopy => await privileged.CopyAsync(source, path!, destination!, overwrite, ct),
            UserExecutionOperationKind.FileMove => await privileged.MoveAsync(source, path!, destination!, overwrite, ct),
            UserExecutionOperationKind.FileDelete => await DeletePrivilegedAsync(source, path!, ct),
            _ => throw new InvalidOperationException("Unsupported file job operation."),
        };
        return (T)result!;
    }
    private async Task<bool> DeletePrivilegedAsync(PrivilegedFileAuthorizationSource source, string path, CancellationToken ct)
    { await privileged.DeleteAsync(source, path, ct); return true; }
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var job in _jobs.Values) job.Cancellation.Cancel();
        }
    }
    private sealed class Job(string owner, ClaimsPrincipal principal, StartFileOperationRequest request, UserExecutionContext? executionContext, bool rootExecution,
        byte[] credentialFingerprint)
    {
        public readonly object Gate = new();
        public Guid Id { get; } = Guid.NewGuid();
        public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;
        public string Owner { get; } = owner;
        public ClaimsPrincipal Principal { get; set; } = principal;
        public StartFileOperationRequest Request { get; } = request with { Credentials = null };
        public ArchiveCredentials? Credentials = request.Credentials;
        public byte[] CredentialFingerprint { get; } = credentialFingerprint;
        public UserExecutionContext? ExecutionContext { get; } = executionContext;
        public bool RootExecution { get; } = rootExecution;
        public CancellationTokenSource Cancellation { get; } = new();
        public FileOperationState State = FileOperationState.Queued;
        public string? CurrentPath;
        public long Bytes, TotalBytes, Revision;
        public int Processed, Skipped;
        public bool HasWorker;
        public List<string> Completed { get; } = [];
        public List<FileOperationDetail> Details { get; } = [];
        public bool Truncated;
        public FileOperationIssue? Issue;
        public TaskCompletionSource<FileOperationDecisionRequest>? Decision;
        public FileOperationDecisionRequest? LastDecision;
        public Dictionary<string, FileOperationDecision> Defaults { get; } = [];
        public void SetState(FileOperationState state)
        {
            lock (Gate)
            {
                State = state;
                if (state is FileOperationState.Completed or FileOperationState.CompletedWithIssues or FileOperationState.Cancelled or FileOperationState.Failed)
                    Credentials = null;
            }
        }
        public void ProcessedOne(string path, bool complete = true)
        {
            lock (Gate) Processed++;
            Detail(path, complete ? "completed" : "partial", null);
        }
        public void Detail(string path, string outcome, string? message)
        {
            lock (Gate) { if (Details.Count < 200) Details.Add(new FileOperationDetail(path, outcome, message)); else Truncated = true; }
        }
        public FileOperationDto Snapshot()
        {
            lock (Gate) return new FileOperationDto(Id, Request.Kind, State, Request.Items, CurrentPath, Bytes, TotalBytes,
                Processed, Skipped, Completed.ToArray(), Issue, Details.ToArray(), Truncated, CreatedAt, Request.RequestId, ++Revision);
        }
    }
}
