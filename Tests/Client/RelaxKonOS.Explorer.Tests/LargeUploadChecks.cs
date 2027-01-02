using System.Reflection;
using RelaxKonOS.Client.Services.Auth;
using System.Security.Cryptography;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Apps.Explorer.Uploads;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Protocol.Files;

/// <summary>
/// Checks the resumable upload orchestrator on the desktop client: chunk arithmetic, resumption after a
/// lost response and after a commit that reports fewer bytes than the client believed, the journal, route
/// dispatch by declared length, and the memory invariant that the whole point of the redesign rests on.
/// </summary>
public static class LargeUploadChecks
{
    private sealed class KeySlot : IPlatformSecretStore
    {
        public string? Key;
        public bool Available = true;
        public bool TryRead(out string? value) { value = Key; return Available; }
        public bool TryWrite(string value) { Key = value; return Available; }
        public bool TryClear() { Key = null; return true; }
    }

    private static readonly KeySlot TestSlot = new();
    private static UploadResumeJournal Journal(string path) => OperatingSystem.IsWindows()
        ? new(path) : new(path, TestSlot);

    private static async Task VerifyBindingAsync(string root, Action<bool, string> check)
    {
        var (source, length) = WriteFile(root, "binding.bin", 4096);
        var journal = Journal(Path.Combine(root, "binding-journal.json"));
        var modified = File.GetLastWriteTimeUtc(source);
        var request = new LargeFileUploadRequest(source, "/target", "binding.bin", length, modified);
        var channel = new FakeUploadChannel();
        var key = "server-a";
        var login = new object();
        var uploader = new LargeFileUploader(channel, journal, () => new(key, login), _ => TimeSpan.Zero);
        var prompts = 0;
        channel.Rejections.Enqueue(new UploadChannelException(FileUploadProblemCodes.ElevationRequired, 403, null, false, "expired"));
        await uploader.UploadAsync(request, (paths, capability) =>
        {
            prompts++;
            return Task.FromResult(paths.Single() == "/target" && capability == FileElevationCapability.Upload);
        }, null);
        check(prompts == 1 && channel.GetCalls == 1 && channel.CreateCalls == 1 && channel.StoredBytes == length,
            "Expired elevation rechecks the same upload and resumes once");
        channel = new FakeUploadChannel();
        uploader = new LargeFileUploader(channel, journal, () => new(key, login), _ => TimeSpan.Zero);
        try
        {
            await uploader.UploadAsync(request, (_, _) => Task.FromResult(false), progress => key = "server-b");
            throw new Exception("A changed server committed the old request");
        }
        catch (UnauthorizedAccessException) { }
        check(channel.CommittedUploadId is null && !channel.Aborted, "Server switch prevents late commit and cancellation");
        key = "stable-key";
        channel = new FakeUploadChannel();
        uploader = new LargeFileUploader(channel, journal, () => new(key, login), _ => TimeSpan.Zero);
        try
        {
            await uploader.UploadAsync(request, (_, _) => Task.FromResult(false), _ => login = new object());
            throw new Exception("A replacement login inherited an active transfer");
        }
        catch (UnauthorizedAccessException) { }
        check(channel.CommittedUploadId is null && !channel.Aborted
            && journal.Find(key, source, "/target", "binding.bin", length, modified) is not null,
            "Same-account relogin stops the old pump but preserves its stable resume record");
        await uploader.UploadAsync(request, (_, _) => Task.FromResult(false), null);
        check(channel.GetCalls == 1 && channel.CreateCalls == 1 && channel.CommittedUploadId is not null,
            "A new explicit upload can resume after relogin using the server's confirmed offset");
        var (changedPath, changedLength) = WriteFile(root, "changed.bin", 4096);
        var before = File.GetLastWriteTimeUtc(changedPath);
        var changed = new LargeFileUploadRequest(changedPath, "/target", "changed.bin", changedLength, before);
        File.WriteAllBytes(changedPath, new byte[changedLength]);
        File.SetLastWriteTimeUtc(changedPath, before.AddMinutes(1));
        channel = new FakeUploadChannel();
        uploader = new LargeFileUploader(channel, journal, () => new(key, login), _ => TimeSpan.Zero);
        try
        {
            await uploader.UploadAsync(changed, (_, _) => Task.FromResult(false), null);
            throw new Exception("An equal-length replacement inherited the old source identity");
        }
        catch (IOException) { }
        check(channel.ChunkAttempts == 0 && channel.CommittedUploadId is null && channel.Aborted,
            "A changed source timestamp at the same length stops the upload before sending bytes");
        foreach (var wrongId in new[] { true, false })
        {
            key = wrongId ? "server-c" : "server-d";
            channel = new FakeUploadChannel
            {
                ResponseLostAtOffset = 0,
                AlterResponse = dto => wrongId ? dto with { UploadId = "foreign" } : dto with { Offset = length + 1 }
            };
            uploader = new LargeFileUploader(channel, journal, () => new(key, login), _ => TimeSpan.Zero);
            try
            {
                await uploader.UploadAsync(request, (_, _) => Task.FromResult(false), null);
                throw new Exception("An unrelated or invalid session was accepted");
            }
            catch (IOException) { }
            check(channel.GetCalls == 1 && channel.CommittedUploadId is null && !channel.Aborted,
                "Resynchronization rejects an invalid upload identity or offset without mutating the target");
        }
    }

    public static async Task RunAsync(Action<bool, string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), $"relaxkonos-upload-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            await VerifyPumpAsync(root, check);
            await VerifyBindingAsync(root, check);
            await VerifyResumedContentAsync(root, check);
            await VerifyCreateResponseLostAsync(root, check);
            await VerifyLostResponseAsync(root, check);
            await VerifyShortCommitAsync(root, check);
            await VerifyVanishedSessionAsync(root, check);
            await VerifyRetryBudgetAsync(root, check);
            await VerifyCancellationAsync(root, check);
            await VerifyStalledAnswerIsBoundedAsync(root, check);
            await VerifyServerCeilingAsync(root, check);
            VerifyJournal(root, check);
            await VerifyMemoryAsync(root, check);
            await VerifyRouteDispatchAsync(root, check);
            await VerifyProgressNeverRewindsAsync(root, check);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private static async Task VerifyCreateResponseLostAsync(string root, Action<bool, string> check)
    {
        var (source, length) = WriteFile(root, "create-response.bin", 1024 * 1024);
        var channel = new FakeUploadChannel { LoseCreateResponseOnce = true };
        var uploader = new LargeFileUploader(channel,
            Journal(Path.Combine(root, "create-response-journal.json")), () => new("server/user/workspace/device", channel));
        var request = new LargeFileUploadRequest(source, "/target", "create-response.bin", length,
            File.GetLastWriteTimeUtc(source));
        try { await uploader.UploadAsync(request, (_, _) => Task.FromResult(false), null); }
        catch (HttpRequestException) { }
        await uploader.UploadAsync(request, (_, _) => Task.FromResult(false), null);
        check(channel.IdempotencyKeys.Count == 2 && channel.IdempotencyKeys[0] == channel.IdempotencyKeys[1],
            "A retry after a lost create response reuses the same idempotency key");
    }

    private static async Task VerifyPumpAsync(string root, Action<bool, string> check)
    {
        var (source, length) = WriteFile(root, "pump.bin", 20 * 1024 * 1024);
        var channel = new FakeUploadChannel { ChunkSize = FileUploadProtocol.DefaultChunkSize };
        var journal = Journal(Path.Combine(root, "pump-journal.json"));
        var uploader = new LargeFileUploader(channel, journal, () => new("server/user/workspace/device", channel), _ => TimeSpan.Zero);
        var progress = new List<LargeFileUploadProgress>();

        var entry = await uploader.UploadAsync(new LargeFileUploadRequest(source, "/target", "pump.bin", length,
            File.GetLastWriteTimeUtc(source)), (_, _) => Task.FromResult(false), progress.Add);

        check(entry.Name == "pump.bin", "A completed upload publishes the server's file entry");
        check(channel.Chunks.Count == 3, "A 20 MiB file is sent as three chunks of the advertised size");
        check(channel.Chunks[0] == (0L, 8L * 1024 * 1024), "The first chunk starts at offset zero");
        check(channel.Chunks.Select(chunk => chunk.Offset).SequenceEqual([0L, 8L * 1024 * 1024, 16L * 1024 * 1024]),
            "Chunk offsets advance without gaps or overlaps");
        check(channel.Chunks.Sum(chunk => chunk.Length) == length, "Every declared byte is sent exactly once");
        check(channel.CommittedUploadId is not null, "The session is committed at the end");
        check(journal.Snapshot().Count == 0, "A completed upload leaves no resume entry behind");
        check(progress.Count > 0 && progress[^1].ConfirmedBytes == length, "Progress ends at the full length");
        check(progress.All(item => item.ConfirmedBytes + item.InFlightBytes <= length),
            "Reported progress never exceeds the file length");
        check(channel.IdempotencyKeys.Count == 1 && channel.IdempotencyKeys[0].Length == 32,
            "Session creation carries an idempotency key");
    }

    /// <summary>
    /// The chunk arrived and was stored, but the answer never came back. The client must not assume the
    /// worst: it asks the server where it is and continues, which is the difference between resuming and
    /// re-sending a file that may already be nearly complete.
    /// </summary>
    private static async Task VerifyLostResponseAsync(string root, Action<bool, string> check)
    {
        var (source, length) = WriteFile(root, "resume.bin", 20 * 1024 * 1024);
        var channel = new FakeUploadChannel
        {
            ChunkSize = FileUploadProtocol.DefaultChunkSize,
            ResponseLostAtOffset = 8 * 1024 * 1024,
        };
        var journal = Journal(Path.Combine(root, "resume-journal.json"));
        var uploader = new LargeFileUploader(channel, journal, () => new("server/user/workspace/device", channel), _ => TimeSpan.Zero);
        var progress = new List<LargeFileUploadProgress>();

        var entry = await uploader.UploadAsync(new LargeFileUploadRequest(source, "/target", "resume.bin", length,
            File.GetLastWriteTimeUtc(source)), (_, _) => Task.FromResult(false), progress.Add);

        check(entry.Size == length, "A lost chunk response still ends in a completed file");
        check(channel.GetCalls >= 1, "An uncertain chunk is resolved by asking the server for its offset");
        check(channel.StoredBytes == length, "The server ends up holding every byte");
        check(channel.BytesReceived == length,
            "The lost response restarted nothing: no byte crossed the wire twice");
        check(journal.Snapshot().Count == 0, "The journal is cleared after success");
        // The number a reconciling report carries is meaningless by construction, so the flag is the only
        // thing that can stop the transfer line from showing it as progress.
        check(progress.Any(update => update.Reconciling),
            "A chunk answer that never arrived is reported as a check in flight, not as zero bytes");
    }

    /// <summary>
    /// The client sent everything and the commit says the server holds less — the bytes left the socket but
    /// never reached the disk. The client adopts the server's number and sends the remainder.
    /// </summary>
    private static async Task VerifyShortCommitAsync(string root, Action<bool, string> check)
    {
        var (source, length) = WriteFile(root, "short.bin", 20 * 1024 * 1024);
        var channel = new FakeUploadChannel
        {
            ChunkSize = FileUploadProtocol.DefaultChunkSize,
            DropBeforeCommit = 4 * 1024 * 1024,
        };
        var journal = Journal(Path.Combine(root, "short-journal.json"));
        var uploader = new LargeFileUploader(channel, journal, () => new("key", channel), _ => TimeSpan.Zero);

        var entry = await uploader.UploadAsync(new LargeFileUploadRequest(source, "/target", "short.bin", length,
            File.GetLastWriteTimeUtc(source)), (_, _) => Task.FromResult(false), null);

        check(entry.Size == length, "A short commit is recovered into a complete file");
        check(channel.Chunks.Any(chunk => chunk.Offset == 16L * 1024 * 1024),
            "The transfer continues from the server's offset, not from the client's estimate");
        check(channel.BytesReceived > length, "The bytes the server never stored are the only ones re-sent");
        check(journal.Snapshot().Count == 0, "The journal is cleared after the recovered commit");
    }

    /// <summary>A session the server no longer knows must be replaced, not retried forever.</summary>
    private static async Task VerifyVanishedSessionAsync(string root, Action<bool, string> check)
    {
        var (source, length) = WriteFile(root, "vanish.bin", 20 * 1024 * 1024);
        var channel = new FakeUploadChannel { ChunkSize = FileUploadProtocol.DefaultChunkSize };
        channel.Rejections.Enqueue(new UploadChannelException(FileUploadProblemCodes.SessionNotFound, 404, null,
            false, "会话不存在"));
        var journal = Journal(Path.Combine(root, "vanish-journal.json"));
        var uploader = new LargeFileUploader(channel, journal, () => new("key", channel), _ => TimeSpan.Zero);

        await uploader.UploadAsync(new LargeFileUploadRequest(source, "/target", "vanish.bin", length,
            File.GetLastWriteTimeUtc(source)), (_, _) => Task.FromResult(false), null);

        check(channel.CreateCalls == 2, "A vanished session is replaced by a fresh one");
        check(channel.StoredBytes == length, "The replacement session carries the whole file");
        check(journal.Snapshot().Count == 0, "The abandoned session leaves nothing behind in the journal");
    }

    /// <summary>
    /// Giving up must keep the session and the journal entry. Abandoning them would turn a transient network
    /// failure into a full retransmission of a file the server may already hold.
    /// </summary>
    private static async Task VerifyRetryBudgetAsync(string root, Action<bool, string> check)
    {
        var (source, length) = WriteFile(root, "budget.bin", 20 * 1024 * 1024);
        var channel = new FakeUploadChannel
        {
            ChunkSize = FileUploadProtocol.DefaultChunkSize,
            AlwaysReject = new UploadChannelException(null, null, null, true, "网络不可用"),
        };
        var journal = Journal(Path.Combine(root, "budget-journal.json"));
        var uploader = new LargeFileUploader(channel, journal, () => new("key", channel), _ => TimeSpan.Zero);

        var failed = false;
        try
        {
            await uploader.UploadAsync(new LargeFileUploadRequest(source, "/target", "budget.bin", length,
                File.GetLastWriteTimeUtc(source)), (_, _) => Task.FromResult(false), null);
        }
        catch (IOException) { failed = true; }

        check(failed, "Exhausting the retry budget is reported as an upload failure");
        check(channel.Offset == 0, "No chunk was accepted, so the session still stands at its start");
        check(!channel.Aborted, "Giving up does not abandon the session: a retry must be able to continue");
        check(journal.Snapshot().Count == 1, "Giving up keeps the resume entry so the next attempt continues");
    }

    /// <summary>
    /// Cancelling is terminal. The orchestrator has to hand back a cancellation (not a failure), abandon the
    /// session rather than leaving a hidden staging file in the user's directory, and drop the resume entry —
    /// otherwise the next attempt is offered the chance to "continue" a file the user cancelled.
    /// </summary>
    private static async Task VerifyCancellationAsync(string root, Action<bool, string> check)
    {
        var (source, length) = WriteFile(root, "cancel.bin", 20 * 1024 * 1024);
        var channel = new FakeUploadChannel { ChunkSize = FileUploadProtocol.DefaultChunkSize };
        var journal = Journal(Path.Combine(root, "cancel-journal.json"));
        var uploader = new LargeFileUploader(channel, journal, () => new("key", channel), _ => TimeSpan.Zero);
        using var cancellation = new CancellationTokenSource();
        channel.CancelOnFirstChunk = cancellation;

        var cancelled = false;
        try
        {
            await uploader.UploadAsync(new LargeFileUploadRequest(source, "/target", "cancel.bin", length,
                File.GetLastWriteTimeUtc(source)), (_, _) => Task.FromResult(false), null, cancellation.Token);
        }
        catch (OperationCanceledException) { cancelled = true; }

        check(cancelled, "A cancelled upload surfaces as cancellation rather than as a failure");
        check(channel.Aborted, "Cancelling abandons the session instead of leaving it for the idle lifetime");
        check(channel.CommittedUploadId is null, "A cancelled upload never commits");
        check(journal.Snapshot().Count == 0, "Cancelling removes the resume entry together with the session");
    }

    /// <summary>
    /// A server that keeps answering "resynchronise and continue" without moving the offset is the same kind
    /// of live lock as a dead socket, and it is harder to diagnose because nothing errors. It has to consume
    /// the same budget and end the same way: a reported failure with the session left intact.
    /// </summary>
    private static async Task VerifyStalledAnswerIsBoundedAsync(string root, Action<bool, string> check)
    {
        var (source, length) = WriteFile(root, "stalled.bin", 20 * 1024 * 1024);
        var channel = new FakeUploadChannel
        {
            ChunkSize = FileUploadProtocol.DefaultChunkSize,
            AlwaysRefuse = offset => new UploadChannelException(FileUploadProblemCodes.OffsetMismatch, 409,
                offset, false, "服务器持有的偏移与请求不一致。"),
        };
        var journal = Journal(Path.Combine(root, "stalled-journal.json"));
        var uploader = new LargeFileUploader(channel, journal, () => new("key", channel), _ => TimeSpan.Zero);

        var failed = false;
        try
        {
            await uploader.UploadAsync(new LargeFileUploadRequest(source, "/target", "stalled.bin", length,
                File.GetLastWriteTimeUtc(source)), (_, _) => Task.FromResult(false), null);
        }
        catch (IOException) { failed = true; }

        check(failed, "An answer that never advances the offset fails out instead of spinning forever");
        check(channel.ChunkAttempts == LargeFileUploader.MaximumTransportFailures,
            "A stalled answer spends the same retry budget a transport failure does");
        check(!channel.Aborted && journal.Snapshot().Count == 1,
            "A stalled answer keeps the session and the resume entry, so a retry continues from here");
    }

    /// <summary>
    /// The size the server advertises is the size it accepts, so the client's own shrinking floor must never
    /// end up above it. A session that allows 32 KiB at a time is served 32 KiB at a time; the failure mode
    /// of a floor pinned higher is a chunk refused on every attempt, forever.
    /// </summary>
    private static async Task VerifyServerCeilingAsync(string root, Action<bool, string> check)
    {
        const int ceiling = 32 * 1024;
        var (source, length) = WriteFile(root, "ceiling.bin", 256 * 1024);
        var channel = new FakeUploadChannel { ChunkSize = ceiling };
        var journal = Journal(Path.Combine(root, "ceiling-journal.json"));
        var uploader = new LargeFileUploader(channel, journal, () => new("key", channel), _ => TimeSpan.Zero);

        var entry = await uploader.UploadAsync(new LargeFileUploadRequest(source, "/target", "ceiling.bin", length,
            File.GetLastWriteTimeUtc(source)), (_, _) => Task.FromResult(false), null);

        check(entry.Size == length, "A session that allows less than the client's preferred chunk still completes");
        check(channel.Chunks.Count == length / ceiling, "The file is sent in chunks of the advertised size");
        check(channel.Chunks.All(chunk => chunk.Length <= ceiling),
            "No chunk is ever larger than the size the server advertised");
    }

    private static void VerifyJournal(string root, Action<bool, string> check)
    {
        var path = Path.Combine(root, "journal.json");
        var journal = Journal(path);
        var now = DateTimeOffset.UtcNow;
        journal.Record(new UploadJournalEntry("s1", "server-a", "/target", "a.bin", "/local/a.bin", 10, now, now));
        check(journal.Find("server-a", "/local/a.bin", "/target", "a.bin", 10, now)?.UploadId == "s1", "A recorded entry is found again");
        check(journal.Find("server-a", "/local/a.bin", "/other", "a.bin", 10, now) is null
            && journal.Find("server-a", "/local/a.bin", "/target", "renamed.bin", 10, now) is null,
            "Resuming one local source requires both the original directory and the destination name");
        check(journal.Find("server-b", "/local/a.bin", "/target", "a.bin", 10, now) is null, "Another server never resumes this entry");
        check(journal.Find("server-a", "/local/a.bin", "/target", "a.bin", 11, now) is null, "A changed length is not resumed");
        check(journal.Find("server-a", "/local/a.bin", "/target", "a.bin", 10, now.AddMinutes(-1)) is null, "A changed timestamp is not resumed");
        check(journal.Snapshot().Count == 0, "An entry that no longer matches the local file is dropped");

        journal.Record(new UploadJournalEntry("s2", "server-a", "/target", "b.bin", "/local/b.bin", 10, now, now));
        check(Journal(path).Find("server-a", "/local/b.bin", "/target", "b.bin", 10, now)?.UploadId == "s2",
            "The journal survives a restart");

        journal.Record(new UploadJournalEntry("old", "server-a", "/target", "c.bin", "/local/c.bin", 10, now,
            now - UploadResumeJournal.MaximumAge - TimeSpan.FromHours(1)));
        check(journal.Snapshot().All(entry => entry.UploadId != "old"),
            "An entry past the server's session lifetime is dropped");

        check(!File.ReadAllText(path).Contains("server-a") && !File.ReadAllText(path).Contains("/local/b.bin"),
            "Upload journal keeps paths and server identity out of plaintext");
        var protectedPath = path + ".platform";
        var slot = new KeySlot();
        var entry = new UploadJournalEntry("encrypted-session", "private-server", "/target", "file.bin", "/file.bin", 10, now, now);
        new UploadResumeJournal(protectedPath, slot).Record(entry);
        var protectedData = File.ReadAllBytes(protectedPath);
        check(new UploadResumeJournal(protectedPath, slot).Snapshot().Single() == entry,
            "Platform key reopens an encrypted upload journal");
        var live = new UploadResumeJournal(protectedPath, slot);
        var originalKey = slot.Key;
        _ = live.Snapshot();
        foreach (var replacement in new[] { null, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) })
        {
            slot.Key = replacement;
            live.Record(entry with { UploadId = "live" });
            check(slot.Key == replacement && protectedData.SequenceEqual(File.ReadAllBytes(protectedPath)),
                "Key loss or replacement during a live upload preserves the encrypted journal and key slot");
        }
        slot.Key = originalKey;
        foreach (var unavailable in new[] { new KeySlot { Available = false }, new KeySlot(),
            new KeySlot { Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) } })
        {
            var cannotRead = new UploadResumeJournal(protectedPath, unavailable);
            check(cannotRead.Snapshot().Count == 0, "Missing or wrong platform key withholds the journal");
            cannotRead.Record(entry with { UploadId = "another" });
            check(protectedData.SequenceEqual(File.ReadAllBytes(protectedPath)), "Unrecoverable journal survives memory-only uploads");
        }
        var memoryOnly = protectedPath + ".no-store";
        new UploadResumeJournal(memoryOnly, new KeySlot { Available = false }).Record(entry);
        check(!File.Exists(memoryOnly), "Missing platform storage never produces a plaintext resume file");
        File.WriteAllText(path, "{ not json");
        check(Journal(path).Snapshot().Count == 0, "A corrupt journal reads as empty rather than throwing");
    }

    /// <summary>
    /// The invariant the whole redesign rests on: uploading a file must not allocate memory proportional to
    /// its size. A regression here is invisible in every other check, because the upload still succeeds —
    /// it just needs as much RAM as the file is large.
    /// </summary>
    private static async Task VerifyResumedContentAsync(string root, Action<bool, string> check)
    {
        var (source, length) = WriteFile(root, "same-metadata.bin", 4096);
        var modified = File.GetLastWriteTimeUtc(source);
        var request = new LargeFileUploadRequest(source, "/target", "same-metadata.bin", length, modified);
        var journal = Journal(Path.Combine(root, "same-metadata.json"));
        var channel = new FakeUploadChannel { Staged = new byte[length] };
        var opened = await channel.CreateSessionAsync(new("/target", request.FileName, length), "test");
        using (var prefix = File.OpenRead(source))
            await channel.SendChunkAsync(opened.UploadId, 0, length / 2, prefix, null);
        journal.Record(new(opened.UploadId, "key", "/target", request.FileName, source, length, modified, DateTimeOffset.UtcNow));
        var uploader = new LargeFileUploader(channel, journal, () => new("key", channel), _ => TimeSpan.Zero);
        var replacement = new byte[length];
        Array.Fill<byte>(replacement, 7);
        File.WriteAllBytes(source, replacement);
        File.SetLastWriteTimeUtc(source, modified);
        try
        {
            await uploader.UploadAsync(request, (_, _) => Task.FromResult(false), null);
            throw new Exception("A mixed upload was committed");
        }
        catch (IOException error) when (error.InnerException is UploadChannelException { ProblemCode: FileUploadProblemCodes.HashMismatch }) { }
        check(channel.LastHash == "sha256-" + Convert.ToHexStringLower(SHA256.HashData(replacement))
            && channel.CommittedUploadId is null && channel.Aborted && channel.Chunks.Count == 2
            && journal.Find("key", source, "/target", request.FileName, length, modified) is null,
            "A replaced source with identical timestamp and length cannot commit a mixed prefix and suffix");

        var complete = new FakeUploadChannel { Staged = new byte[length] };
        var prior = await complete.CreateSessionAsync(new("/target", request.FileName, length), "complete");
        using (var body = File.OpenRead(source))
            await complete.SendChunkAsync(prior.UploadId, 0, length, body, null);
        journal.Record(new(prior.UploadId, "key", "/target", request.FileName, source, length, modified, DateTimeOffset.UtcNow));
        var retry = new LargeFileUploader(complete, journal, () => new("key", complete), _ => TimeSpan.Zero);
        await retry.UploadAsync(request, (_, _) => Task.FromResult(false), null);
        check(complete.LastHash == channel.LastHash && complete.CommittedUploadId == prior.UploadId
            && complete.ChunkAttempts == 1 && !complete.Aborted,
            "A fully staged resume verifies the whole source without resending any chunks");
    }

    private static async Task VerifyMemoryAsync(string root, Action<bool, string> check)
    {
        const long size = 64L * 1024 * 1024;
        var path = Path.Combine(root, "memory.bin");
        using (var file = new FileStream(path, FileMode.Create, FileAccess.Write))
        {
            file.SetLength(size);
        }
        var channel = new FakeUploadChannel { ChunkSize = FileUploadProtocol.DefaultChunkSize };
        var uploader = new LargeFileUploader(channel, Journal(Path.Combine(root, "memory-journal.json")),
            () => new("key", channel), _ => TimeSpan.Zero);
        var before = GC.GetTotalAllocatedBytes(precise: false);
        await uploader.UploadAsync(new LargeFileUploadRequest(path, "/target", "memory.bin", size,
            File.GetLastWriteTimeUtc(path)), (_, _) => Task.FromResult(false), null);
        var allocated = GC.GetTotalAllocatedBytes(precise: false) - before;
        check(channel.StoredBytes == size, "The 64 MiB file is fully transferred");
        check(allocated < 16 * 1024 * 1024,
            $"Uploading 64 MiB allocated only {allocated / (1024 * 1024)} MiB, so no whole-file buffer exists");
    }

    private static async Task VerifyRouteDispatchAsync(string root, Action<bool, string> check)
    {
        var client = DispatchProxy.Create<IExplorerClient, DispatchFake>();
        var fake = (DispatchFake)(object)client;
        var uploader = new RecordingUploader { RequestElevation = true };
        var capabilities = new List<FileElevationCapability>();
        var vm = new ExplorerViewModel(client, fileClipboard: new RemoteFileClipboard())
        {
            LargeFileUploader = uploader,
            RequestFileOperationElevationAsync = (_, capability) =>
            {
                capabilities.Add(capability);
                return Task.FromResult(true);
            },
        };
        await vm.NavigateToAsync("/target");
        check(vm.AddressbarPath == "/target", "The upload destination is the committed directory");

        var (small, _) = WriteFile(root, "small.bin", 1024);
        var (large, largeLength) = WriteFile(root, "large.bin", FileUploadProtocol.SingleShotThresholdBytes + 1);
        check(largeLength > FileUploadProtocol.SingleShotThresholdBytes,
            "The large test file is past the single-shot threshold");

        vm.ReadHostFileClipboardAsync = () => Task.FromResult(new HostFileClipboardSnapshot(false, [new(small)]));
        await vm.PasteCommand.ExecuteAsync(null);
        check(fake.SingleShotUploads == 1 && uploader.Requests.Count == 0,
            "A small file stays on the single-shot route");

        vm.ReadHostFileClipboardAsync = () => Task.FromResult(new HostFileClipboardSnapshot(false, [new(large)]));
        await vm.PasteCommand.ExecuteAsync(null);
        check(uploader.Requests.Count == 1 && uploader.Requests[0].Length == largeLength,
            "A file past the threshold is uploaded through a resumable session");
        check(uploader.Requests[0].TargetDirectoryPath == "/target" && uploader.Requests[0].FileName == "large.bin",
            "The session receives the committed destination and the file name, not the relative path");
        check(fake.SingleShotUploads == 1, "The large file is not also sent through the single-shot route");
        check(capabilities.SequenceEqual([FileElevationCapability.Upload]),
            "The session asks the host for the upload capability, so authorization is settled before any chunk");
        Func<Action<string, long, int>, CancellationToken, Task>? queued = null;
        using var desktopTransfer = new ExplorerViewModel(client)
        {
            LargeFileUploader = uploader,
            QueueUpload = (_, _, run) => queued = run,
            RequestFileOperationElevationAsync = vm.RequestFileOperationElevationAsync,
        };
        await desktopTransfer.PasteHostFilesAsync("/desktop", [new(large)]);
        check(queued is not null && string.IsNullOrEmpty(desktopTransfer.AddressbarPath),
            "Desktop host paste queues without opening or navigating a file browser");
        await queued!((_, _, _) => { }, CancellationToken.None);
        check(uploader.Requests[^1].TargetDirectoryPath == "/desktop" && uploader.Requests[^1].Length == largeLength,
            "Desktop large-file paste uses the resumable uploader and captured desktop destination");
    }

    private static async Task VerifyProgressNeverRewindsAsync(string root, Action<bool, string> check)
    {
        var client = DispatchProxy.Create<IExplorerClient, DispatchFake>();
        var uploader = new RecordingUploader
        {
            // The server reports less than the client last showed: the bar must hold, not rewind.
            Progress = [new(8 * 1024 * 1024, 0, false), new(2 * 1024 * 1024, 0, true), new(9 * 1024 * 1024, 0, false)],
        };
        var vm = new ExplorerViewModel(client, fileClipboard: new RemoteFileClipboard()) { LargeFileUploader = uploader };
        await vm.NavigateToAsync("/target");
        var (large, _) = WriteFile(root, "progress.bin", 32L * 1024 * 1024);
        vm.ReadHostFileClipboardAsync = () => Task.FromResult(new HostFileClipboardSnapshot(false, [new(large)]));
        var samples = new List<long>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ExplorerViewModel.TransferBytesCompleted)) samples.Add(vm.TransferBytesCompleted);
        };
        await vm.PasteCommand.ExecuteAsync(null);
        check(samples.Count > 0, "Transfer progress is observable while an upload runs");
        check(samples.Zip(samples.Skip(1)).All(pair => pair.Second >= pair.First),
            "Reported progress never moves backwards, even when the server reports a smaller offset");
        check(vm.TransferBytesCompleted == 32L * 1024 * 1024, "A finished large upload reports its whole length");
    }

    private static (string Path, long Length) WriteFile(string root, string name, long length)
    {
        var path = Path.Combine(root, name);
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write);
        file.SetLength(length);
        return (path, length);
    }

    /// <summary>
    /// Stands in for the upload data plane and models a server that actually stores bytes at an offset it
    /// owns. It only ever advances the offset by what it really persisted, which is the property every
    /// resumption check depends on.
    /// </summary>
    public sealed class FakeUploadChannel : IExplorerUploadChannel
    {
        public int ChunkSize { get; set; } = FileUploadProtocol.DefaultChunkSize;
        public List<(long Offset, long Length)> Chunks { get; } = [];
        public List<string> IdempotencyKeys { get; } = [];
        /// <summary>Bytes the server currently holds for this session.</summary>
        public long Offset { get; private set; }
        public long StoredBytes { get; private set; }
        /// <summary>Every byte read off the wire, including a re-send. The measure of wasted work.</summary>
        public long BytesReceived { get; private set; }
        public int CreateCalls { get; private set; }
        public bool LoseCreateResponseOnce { get; set; }
        public int GetCalls { get; private set; }
        public int RefreshCalls { get; private set; }
        public bool Aborted { get; private set; }
        public string? CommittedUploadId { get; private set; }
        public byte[]? Staged { get; init; }
        public string? LastHash { get; private set; }

        /// <summary>When set, the chunk at this offset is stored and then its response is lost in transit.</summary>
        public long? ResponseLostAtOffset { get; set; }

        /// <summary>Bytes the server accepts off the socket but never persists; the next commit reports the shortfall.</summary>
        public long DropBeforeCommit { get; set; }

        /// <summary>Rejections consumed in order, one per chunk send.</summary>
        public Queue<UploadChannelException> Rejections { get; } = new();

        /// <summary>Rejects every chunk send, which is how the client's retry budget is exhausted.</summary>
        public UploadChannelException? AlwaysReject { get; set; }

        /// <summary>Builds a refusal for every chunk send, at the offset the client asked for.</summary>
        public Func<long, UploadChannelException>? AlwaysRefuse { get; set; }

        /// <summary>Chunk sends attempted, including the ones this fake refused before reading anything.</summary>
        public int ChunkAttempts { get; private set; }

        /// <summary>Cancelled after the first chunk is read, which is how a user's cancel reaches the loop.</summary>
        public CancellationTokenSource? CancelOnFirstChunk { get; set; }

        private long _length;
        private string _fileName = "committed.bin";
        private string _target = "/target";

        public Task<UploadSessionDto> CreateSessionAsync(CreateUploadRequest request, string idempotencyKey,
            CancellationToken ct = default)
        {
            CreateCalls++;
            IdempotencyKeys.Add(idempotencyKey);
            if (LoseCreateResponseOnce)
            {
                LoseCreateResponseOnce = false;
                throw new HttpRequestException("Create response was lost.");
            }
            _length = request.Length;
            _fileName = request.FileName;
            _target = request.TargetDirectoryPath;
            return Task.FromResult(Describe());
        }

        public Func<UploadSessionDto, UploadSessionDto>? AlterResponse { get; init; }
        public Task<UploadSessionDto> GetSessionAsync(string uploadId, CancellationToken ct = default)
        {
            GetCalls++;
            return Task.FromResult(AlterResponse?.Invoke(Describe()) ?? Describe());
        }

        public async Task<long> SendChunkAsync(string uploadId, long offset, long length, Stream source,
            Action? onInFlight, CancellationToken ct = default)
        {
            if (AlwaysReject is { } always) throw always;
            if (Rejections.Count > 0) throw Rejections.Dequeue();
            ChunkAttempts++;
            if (AlwaysRefuse is { } refuse) throw refuse(offset);

            // The advertised size is also the route's body limit, so a larger chunk is refused every time.
            if (length > ChunkSize)
                throw new UploadChannelException(FileUploadProblemCodes.ChunkTooLarge, 413, Offset, false,
                    "分片超过服务端允许的大小。");

            // A real server accepts the offset it actually holds and nothing else.
            if (offset != Offset)
                throw new UploadChannelException(FileUploadProblemCodes.OffsetMismatch, 409, Offset, false,
                    "服务器持有的偏移与请求不一致。");

            if (source.CanSeek) source.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[81_920];
            long read = 0;
            var remaining = length;
            while (remaining > 0)
            {
                var count = source.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (count <= 0) break;
                if (Staged is not null) Array.Copy(buffer, 0, Staged, offset + read, count);
                remaining -= count;
                read += count;
                BytesReceived += count;
                onInFlight?.Invoke();
            }
            Chunks.Add((offset, read));
            StoredBytes += read;
            Offset = offset + read;
            await Task.Yield();
            // A real cancel lands between chunks: the one being sent has already left the socket.
            if (CancelOnFirstChunk is { } cancel)
            {
                CancelOnFirstChunk = null;
                cancel.Cancel();
            }
            if (ResponseLostAtOffset == offset)
                throw new UploadChannelException(null, null, null, isTransport: true, "响应在传输中丢失。");
            return Offset;
        }

        public Task<FileEntryDto> CommitAsync(string uploadId, string? contentHash, CancellationToken ct = default)
        {
            if (DropBeforeCommit > 0)
            {
                // The bytes were taken off the socket but never reached the disk: exactly the case
                // resumption exists for. The commit reports how much really arrived.
                StoredBytes -= DropBeforeCommit;
                Offset = StoredBytes;
                DropBeforeCommit = 0;
                throw new UploadChannelException(FileUploadProblemCodes.Incomplete, 409, Offset, false, "上传未完成。");
            }
            if (StoredBytes < _length)
                throw new UploadChannelException(FileUploadProblemCodes.Incomplete, 409, Offset, false, "上传未完成。");
            LastHash = contentHash;
            if (Staged is not null && contentHash is not null && contentHash != "sha256-" + Convert.ToHexStringLower(SHA256.HashData(Staged)))
                throw new UploadChannelException(FileUploadProblemCodes.HashMismatch, 409, null, false, "Content mismatch");
            CommittedUploadId = uploadId;
            return Task.FromResult(new FileEntryDto($"{_target}/{_fileName}", _fileName, null, StoredBytes,
                null, null, null, false, false, "application/octet-stream"));
        }

        public Task AbortAsync(string uploadId, CancellationToken ct = default)
        {
            Aborted = true;
            return Task.CompletedTask;
        }

        public Task<bool> RefreshSessionAsync(CancellationToken ct = default)
        {
            RefreshCalls++;
            return Task.FromResult(true);
        }

        private UploadSessionDto Describe() => new($"session-{CreateCalls}", Offset, _length, ChunkSize, false,
            DateTimeOffset.UtcNow.AddHours(1));
    }

    /// <summary>Records what the view model asked for, and drives progress the way a real upload would.</summary>
    public sealed class RecordingUploader : ILargeFileUploader
    {
        public List<LargeFileUploadRequest> Requests { get; } = [];
        public List<LargeFileUploadProgress> Progress { get; set; } = [];
        /// <summary>When set, the uploader asks the host for the upload capability, as a protected destination would.</summary>
        public bool RequestElevation { get; set; }

        public async Task<FileEntryDto> UploadAsync(LargeFileUploadRequest request,
            Func<IReadOnlyList<string>, FileElevationCapability, Task<bool>> requestElevation,
            Action<LargeFileUploadProgress>? progress, CancellationToken ct = default)
        {
            Requests.Add(request);
            if (RequestElevation
                && !await requestElevation([request.TargetDirectoryPath], FileElevationCapability.Upload))
                throw new UnauthorizedAccessException("目标目录需要管理员授权。");
            foreach (var update in Progress) progress?.Invoke(update);
            progress?.Invoke(new(request.Length, 0, false));
            return new FileEntryDto($"{request.TargetDirectoryPath}/{request.FileName}", request.FileName, null,
                request.Length, null, null, null, false, false, "application/octet-stream");
        }
    }

    /// <summary>Records single-shot uploads so a check can prove which route a file took.</summary>
    public class DispatchFake : DispatchProxy
    {
        public int SingleShotUploads { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(IExplorerClient.GetDirectoryAsync):
                    var path = (string?)args![0] ?? "/";
                    return Task.FromResult(new DirectoryDto(path, path, FileSystemEntryType.Directory, [], [], null, null));
                case nameof(IExplorerClient.UploadAsync):
                    SingleShotUploads++;
                    return Task.FromResult(new FileEntryDto("/target/uploaded", "uploaded", null, 0, null, null, null,
                        false, false, "application/octet-stream"));
                default:
                    throw new NotSupportedException(method.Name);
            }
        }
    }
}
