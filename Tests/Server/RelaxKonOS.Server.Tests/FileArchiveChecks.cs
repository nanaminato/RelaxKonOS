using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Server.Files;

public static class FileArchiveChecks
{
    public static async Task RunAsync(string root)
    {
        var fs = new LocalArchiveFileSystem();
        var source = Path.Combine(root, "资料"); Directory.CreateDirectory(source);
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        await File.WriteAllTextAsync(Path.Combine(source, "中文.txt"), "archive test 😀");
        await File.WriteAllBytesAsync(Path.Combine(source, "zero"), []);
        var zipPath = Path.Combine(root, "bundle.zip");
        var count = 0;
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine($"PASS ARCHIVE {++count}: {message}"); }
        var sampledFrames = new[] { 1, 30, 70, 100 }.Select(n => new UserExecutionResult(true, ArchiveProgress: new(n, 100, n, 100))).ToArray();
        var terminalFrame = new UserExecutionResult(true, Convert.ToBase64String(Encoding.UTF8.GetBytes("{}")));
        string Wire(UserExecutionResult frame) => JsonSerializer.Serialize(frame, RelaxKonOsJsonOptions.Default);
        var sampledWire = string.Join('\n', sampledFrames.Select(Wire).Append(Wire(terminalFrame)));
        var sampledCounts = new List<int>();
        var terminal = await UserExecutionArchiveStream.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(sampledWire)), s => sampledCounts.Add(s.Entries), default);
        Check(terminal == terminalFrame && sampledCounts.SequenceEqual(new[] { 1, 30, 70, 100 }), "Streaming worker delivers sampled progress before its terminal result");
        foreach (var invalidWire in new[] { Wire(sampledFrames[0]), Wire(terminalFrame) + "\n" + Wire(terminalFrame), new string('x', 65537) })
        {
            try { await UserExecutionArchiveStream.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(invalidWire)), null, default); throw new Exception("Accepted invalid archive frames"); }
            catch (InvalidDataException) { Check(true, "Missing terminal, duplicate terminal or oversized extraction frames are rejected"); }
        }
        Task Run(FileOperationKind kind, string[] sources, string destination, Action<string, long, long, bool>? progress = null, CancellationToken ct = default) =>
            FileArchiveService.ExecuteAsync(fs, kind, sources, destination, progress ?? ((_, _, _, _) => { }), (_, error) => throw error, ct);
        var progress = 0;
        await Run(FileOperationKind.Compress, [source], zipPath, (_, _, _, done) => { if (done) progress++; });
        var output = Path.Combine(root, "result");
        await Run(FileOperationKind.Extract, [zipPath], output);
        Check(await File.ReadAllTextAsync(Path.Combine(output, "资料", "中文.txt")) == "archive test 😀", "Unicode directory and file ZIP roundtrip");
        Check(Directory.Exists(Path.Combine(output, "资料", "empty")) && new FileInfo(Path.Combine(output, "资料", "zero")).Length == 0 && progress == 4,
            "Empty directory, empty file and measured item progress");
        try { await Run(FileOperationKind.Extract, [zipPath], output); throw new Exception("Overwrote destination"); }
        catch (IOException) { Check(Directory.Exists(output), "Existing destination is protected"); }
        var selectedFolder = Path.Combine(root, "selected-folder");
        Directory.CreateDirectory(selectedFolder);
        await File.WriteAllTextAsync(Path.Combine(selectedFolder, "keep.txt"), "keep");
        await Run(FileOperationKind.Extract, [zipPath], selectedFolder);
        Check(File.Exists(Path.Combine(selectedFolder, "资料", "中文.txt"))
            && await File.ReadAllTextAsync(Path.Combine(selectedFolder, "keep.txt")) == "keep",
            "Extract into an existing selected directory preserves unrelated files");
        try { await Run(FileOperationKind.Extract, [zipPath], root); throw new Exception("Overwrote source directory"); }
        catch (IOException) { Check(await File.ReadAllTextAsync(Path.Combine(source, "中文.txt")) == "archive test 😀",
            "Extract here protects existing top-level entries including the source"); }
        async Task Bad(string label, Action<ZipArchive> write)
        {
            var bad = Path.Combine(root, "bad.zip");
            using (var zip = ZipFile.Open(bad, ZipArchiveMode.Create)) write(zip);
            var destination = Path.Combine(root, "bad-result");
            try { await Run(FileOperationKind.Extract, [bad], destination); throw new Exception("Accepted " + label); }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
            { Check(!Directory.Exists(destination), label + " rejected before publication"); }
            File.Delete(bad);
        }
        foreach (var name in new[] { "../escape", "/absolute", "C:/absolute", "a\\escape", "a/./b", "a//b", "CON", "file:ads", "trailing.", "a/../../b" })
            await Bad("Unsafe name " + name, zip => zip.CreateEntry(name));
        await Bad("Case-insensitive duplicate", zip => { zip.CreateEntry("A"); zip.CreateEntry("a"); });
        await Bad("Ancestor file collision", zip => { zip.CreateEntry("a"); zip.CreateEntry("a/b"); });
        await Bad("Symlink", zip => zip.CreateEntry("link").ExternalAttributes = unchecked((int)0xa1ff0000));
        await Bad("Too many entries", zip => { for (var i = 0; i <= FileArchiveService.MaximumEntries; i++) zip.CreateEntry("file" + i); });
        await Bad("Expansion ratio", zip => { using var stream = zip.CreateEntry("bomb").Open(); stream.Write(new byte[3 * 1024 * 1024]); });
        var corrupt = Path.Combine(root, "corrupt.zip");
        using (var zip = ZipFile.Open(corrupt, ZipArchiveMode.Create)) { using var stream = zip.CreateEntry("data", CompressionLevel.NoCompression).Open(); stream.Write(Encoding.UTF8.GetBytes("CHECKSUM-PAYLOAD")); }
        var archiveBytes = File.ReadAllBytes(corrupt); var payload = Encoding.UTF8.GetBytes("CHECKSUM-PAYLOAD");
        var index = archiveBytes.AsSpan().IndexOf(payload); archiveBytes[index] ^= 1; File.WriteAllBytes(corrupt, archiveBytes);
        try { await Run(FileOperationKind.Extract, [corrupt], Path.Combine(root, "corrupt-result")); throw new Exception("Accepted CRC mismatch"); }
        catch (InvalidDataException) { Check(!Directory.Exists(Path.Combine(root, "corrupt-result")), "CRC mismatch removes staged extraction"); }
        using (var cancel = new CancellationTokenSource())
        {
            try { await Run(FileOperationKind.Compress, [source], Path.Combine(root, "cancel.zip"), (_, _, _, _) => cancel.Cancel(), cancel.Token); throw new Exception("Ignored cancellation"); }
            catch (OperationCanceledException) { Check(!File.Exists(Path.Combine(root, "cancel.zip")), "Cancelled compression never publishes partial ZIP"); }
        }
        using (var cancel = new CancellationTokenSource())
        {
            try { await Run(FileOperationKind.Extract, [zipPath], Path.Combine(root, "cancel-extract"), (_, _, _, _) => cancel.Cancel(), cancel.Token); throw new Exception("Ignored extraction cancellation"); }
            catch (OperationCanceledException) { Check(!Directory.Exists(Path.Combine(root, "cancel-extract")), "Cancelled extraction removes the entire staged directory"); }
        }
        var extra = Path.Combine(root, "extra.txt"); await File.WriteAllTextAsync(extra, "second selection");
        var multi = Path.Combine(root, "multi.zip"); await Run(FileOperationKind.Compress, [source, extra], multi);
        using (var zip = ZipFile.OpenRead(multi)) Check(zip.Entries.Any(e => e.FullName == "extra.txt") && zip.Entries.Any(e => e.FullName == "资料/中文.txt"), "Multiple source selections preserve top-level names");
        await Bad("Unicode normalization duplicate", zip => { zip.CreateEntry("é"); zip.CreateEntry("e\u0301"); });
        // Construct a small valid ZIP64 end record without allocating a multi-GiB fixture.
        var original = File.ReadAllBytes(zipPath);
        var endOffset = original.Length - 22;
        var zip64End = new byte[56]; var locator = new byte[20]; var legacyEnd = original[endOffset..];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(zip64End, 0x06064b50);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(zip64End.AsSpan(4), 44);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(zip64End.AsSpan(12), 45);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(zip64End.AsSpan(14), 45);
        var entryCount = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(legacyEnd.AsSpan(10));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(zip64End.AsSpan(24), entryCount);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(zip64End.AsSpan(32), entryCount);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(zip64End.AsSpan(40), System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(legacyEnd.AsSpan(12)));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(zip64End.AsSpan(48), System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(legacyEnd.AsSpan(16)));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(locator, 0x07064b50);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(locator.AsSpan(8), (ulong)endOffset);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(locator.AsSpan(16), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(legacyEnd.AsSpan(8), ushort.MaxValue);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(legacyEnd.AsSpan(10), ushort.MaxValue);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(legacyEnd.AsSpan(12), uint.MaxValue);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(legacyEnd.AsSpan(16), uint.MaxValue);
        var zip64Path = Path.Combine(root, "zip64.zip");
        File.WriteAllBytes(zip64Path, original[..endOffset].Concat(zip64End).Concat(locator).Concat(legacyEnd).ToArray());
        await Run(FileOperationKind.Extract, [zip64Path], Path.Combine(root, "zip64-result"));
        Check(File.Exists(Path.Combine(root, "zip64-result", "资料", "中文.txt")), "ZIP64 end records pass bounded preflight and extract correctly");
        var badDirectory = File.ReadAllBytes(zipPath);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(badDirectory.AsSpan(badDirectory.Length - 22 + 12), (uint)FileArchiveService.MaximumMetadataBytes + 1);
        var badDirectoryPath = Path.Combine(root, "bad-directory.zip"); File.WriteAllBytes(badDirectoryPath, badDirectory);
        try { await Run(FileOperationKind.Extract, [badDirectoryPath], Path.Combine(root, "metadata-result")); throw new Exception("Accepted oversized metadata"); }
        catch (InvalidDataException) { Check(!Directory.Exists(Path.Combine(root, "metadata-result")), "Central directory is bounded before BCL metadata allocation"); }
        Check(!Directory.EnumerateFileSystemEntries(root).Any(path => Path.GetFileName(path).StartsWith(".archive.") || Path.GetFileName(path).StartsWith(".relaxkonos-archive-")), "Failed and cancelled staging is cleaned");
        await ArchiveProviderChecks.RunAsync(root);
        await ArchiveEncryptionChecks.RunAsync(root);
        await CheckJobs(root, Check);
        await TarArchiveChecks.RunAsync(root);
    }

    private static async Task CheckJobs(string root, Action<bool, string> check)
    {
        var identity = new UserExecutionContext(Guid.NewGuid(), new(HostPlatformKind.Linux, "1001", "archive-user", root));
        var transport = new ArchiveTestTransport(identity.Identity);
        using var provider = new ServiceCollection().AddSingleton<IUserExecutionContextResolver>(new ArchiveContexts(identity))
            .AddSingleton<IHostFileAuthorizationService>(new ArchiveAuthorization()).BuildServiceProvider();
        using var jobs = new FileOperationService(DispatchProxy.Create<IPrivilegedFileService, RejectProxy>(), new ArchiveSystemMode(),
            provider.GetRequiredService<IServiceScopeFactory>(), transport);
        var source = Path.Combine(root, "资料", "中文.txt"); var destination = Path.Combine(root, "job.zip");
        var request = new StartFileOperationRequest(Guid.NewGuid(), FileOperationKind.Compress, [new(source, destination)]);
        var job = jobs.Start(static _ => true, "owner", new ClaimsPrincipal(new ClaimsIdentity()), request);
        check(jobs.Start(static _ => true, "owner", new ClaimsPrincipal(new ClaimsIdentity()), request).Id == job.Id, "Archive submission is idempotent");
        async Task<FileOperationDto> Wait(Guid id, Func<FileOperationDto, bool>? predicate = null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true)
            {
                var dto = jobs.Get("owner", id);
                if (predicate?.Invoke(dto) ?? dto.IsTerminal) return dto;
                await Task.Delay(5, timeout.Token);
            }
        }
        var done = await Wait(job.Id);
        check(done.State == FileOperationState.Completed && done.CompletedSources.SequenceEqual(new[] { source }), "Archive job completes through captured identity transport");
        var extractHere = jobs.Start(static _ => true, "owner", new ClaimsPrincipal(), new(Guid.NewGuid(), FileOperationKind.Extract,
            [new(destination, root)]));
        check((await Wait(extractHere.Id)).State == FileOperationState.Completed
            && File.ReadAllText(Path.Combine(root, "中文.txt")) == "archive test 😀",
            "Identity job accepts the archive parent as the extraction destination");
        check(transport.Requests.All(request => request.Identity == identity.Identity && UserExecutionRequestPolicy.IsValid(request, false))
            && transport.Requests.Any(request => request.Operation == UserExecutionOperationKind.FileRead)
            && transport.Requests.Any(request => request.Operation == UserExecutionOperationKind.FileAppendStaging), "Every archive I/O request keeps the closed identity-bound contract");
        var extract = jobs.Start(static _ => true, "owner", new ClaimsPrincipal(new ClaimsIdentity()), new(Guid.NewGuid(), FileOperationKind.Extract, [new(destination, Path.Combine(root, "job-result"))]));
        check((await Wait(extract.Id)).State == FileOperationState.Completed && File.Exists(Path.Combine(root, "job-result", "中文.txt")), "Extraction job uses identity-bound seekable reads and staged writes");
        // Count real protocol requests, rather than timing a fake Helper without process startup.
        var bulkBytes = new byte[2 * 1024 * 1024 + 17];
        new Random(42).NextBytes(bulkBytes);
        var bulkArchive = Path.Combine(root, "bulk.zip");
        using (var zip = ZipFile.Open(bulkArchive, ZipArchiveMode.Create))
        {
            using (var content = zip.CreateEntry("bulk.bin", CompressionLevel.NoCompression).Open()) content.Write(bulkBytes);
            for (var i = 0; i < 100; i++)
            { using var writer = new StreamWriter(zip.CreateEntry($"small/file-{i}.txt").Open()); writer.Write("small file " + i); }
        }
        var requestStart = transport.Requests.Count;
        var snapshotStart = transport.Snapshots.Count;
        var bulkOutput = Path.Combine(root, "bulk-output");
        var bulkJob = jobs.Start(static _ => true, "owner", new ClaimsPrincipal(), new(Guid.NewGuid(), FileOperationKind.Extract, [new(bulkArchive, bulkOutput)]));
        check((await Wait(bulkJob.Id)).State == FileOperationState.Completed
            && File.ReadAllBytes(Path.Combine(bulkOutput, "bulk.bin")).SequenceEqual(bulkBytes), "Batched identity extraction preserves multi-chunk contents");
        var bulkRequests = transport.Requests.Skip(requestStart).ToArray();
        check(bulkRequests.Count(r => r.Operation == UserExecutionOperationKind.FileExtractArchive) == 1
            && !bulkRequests.Any(r => r.Operation is UserExecutionOperationKind.FileAppendStaging or UserExecutionOperationKind.FileRead),
            "Extraction uses one identity worker without per-file or per-chunk wire operations");
        var snapshots = transport.Snapshots.Skip(snapshotStart).ToArray();
        check(snapshots.Length is > 0 and < 101 && snapshots[^1].Entries == 101
            && snapshots[^1].TotalEntries == 101 && snapshots[^1].Bytes == snapshots[^1].TotalBytes
            && jobs.Get("owner", bulkJob.Id).ProcessedItems == 101,
            "One hundred small files use sampled snapshots and an exact final count");
        check(bulkRequests.Count(r => r.Operation == UserExecutionOperationKind.FileGetInfo) <= 4
            && bulkRequests.Any(r => r.Operation == UserExecutionOperationKind.FileGetProperties),
            "Ancestor safety checks use properties without duplicate info requests");
        transport.PauseExtraction = true;
        var cancelledOutput = Path.Combine(root, "cancelled-worker-output");
        var cancelledWorker = jobs.Start(static _ => true, "owner", new ClaimsPrincipal(), new(Guid.NewGuid(), FileOperationKind.Extract, [new(bulkArchive, cancelledOutput)]));
        await transport.ExtractionPaused.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var liveSnapshot = jobs.Get("owner", cancelledWorker.Id);
        check(liveSnapshot.State == FileOperationState.Running && liveSnapshot.CurrentPath == bulkArchive,
            "Running extraction snapshots retain the archive path rather than individual entry names");
        jobs.Cancel(static _ => true, "owner", cancelledWorker.Id);
        check((await Wait(cancelledWorker.Id)).State == FileOperationState.Cancelled && !Directory.Exists(cancelledOutput)
            && !Directory.EnumerateDirectories(root, ".relaxkonos-archive-*").Any(), "Cancelled worker stops before staging cleanup and never publishes partial output");
        transport.PauseExtraction = false;
        var conflict = jobs.Start(static _ => true, "owner", new ClaimsPrincipal(new ClaimsIdentity()), request with { RequestId = Guid.NewGuid() });
        var waiting = await Wait(conflict.Id, dto => dto.State == FileOperationState.WaitingForDecision || dto.IsTerminal);
        check(waiting.Issue?.Choices.SequenceEqual(new[] { FileOperationDecision.KeepBoth, FileOperationDecision.Skip }) == true, "Archive conflicts never offer destructive replace");
        jobs.Decide(static _ => true, "owner", conflict.Id, new(waiting.Issue!.Id, FileOperationDecision.KeepBoth));
        check((await Wait(conflict.Id)).State == FileOperationState.Completed && File.Exists(Path.Combine(root, "job (2).zip")), "Keep both reserves a new archive name");
        try { jobs.Get("other", job.Id); throw new Exception("Leaked archive job"); } catch (KeyNotFoundException) { check(true, "Archive jobs remain identity-scoped"); }
        try { jobs.Start(static _ => true, "owner", new ClaimsPrincipal(), new(Guid.NewGuid(), FileOperationKind.Extract, [new(destination, source), new(source, destination)])); throw new Exception("Accepted multi-archive extraction"); }
        catch (ArgumentException) { check(true, "Extraction request requires exactly one source"); }
        var tarDestination = Path.Combine(root, "job.tar.gz");
        var tarRequest = request with { RequestId = Guid.NewGuid(), Items = [new(source, tarDestination)] };
        var tarJob = jobs.Start(static _ => true, "owner", new ClaimsPrincipal(new ClaimsIdentity()), tarRequest);
        if ((await Wait(tarJob.Id)).State != FileOperationState.Completed) throw new Exception("TAR identity job failed.");
        var tarConflict = jobs.Start(static _ => true, "owner", new ClaimsPrincipal(new ClaimsIdentity()), tarRequest with { RequestId = Guid.NewGuid() });
        var tarWaiting = await Wait(tarConflict.Id, dto => dto.State == FileOperationState.WaitingForDecision || dto.IsTerminal);
        jobs.Decide(static _ => true, "owner", tarConflict.Id, new(tarWaiting.Issue!.Id, FileOperationDecision.KeepBoth));
        check((await Wait(tarConflict.Id)).State == FileOperationState.Completed && File.Exists(Path.Combine(root, "job (2).tar.gz")), "TAR identity jobs preserve compound suffixes when keeping both");
        var cliDestination = Path.Combine(root, "identity-cli-output");
        var cliJob = jobs.Start(static _ => true, "owner", new ClaimsPrincipal(), new(Guid.NewGuid(), FileOperationKind.Extract,
            [new(Path.Combine(root, "actual.7z"), cliDestination)]));
        check((await Wait(cliJob.Id)).State == FileOperationState.Completed
            && File.ReadAllText(Path.Combine(cliDestination, "中文.txt")) == "7-Zip preview 内容",
            "Real CLI extraction uses captured identity reads and writes");
        transport.DenyReads = true;
        var cliDenied = jobs.Start(static _ => true, "owner", new ClaimsPrincipal(), new(Guid.NewGuid(), FileOperationKind.Extract,
            [new(Path.Combine(root, "actual.7z"), Path.Combine(root, "identity-cli-denied"))]));
        var cliDeniedState = await Wait(cliDenied.Id, dto => dto.State == FileOperationState.WaitingForDecision || dto.IsTerminal);
        check(cliDeniedState.State == FileOperationState.WaitingForDecision && cliDeniedState.Issue?.Code == "access-denied"
            && !Directory.Exists(Path.Combine(root, "identity-cli-denied")), "CLI cannot bypass denied identity reads");
        jobs.Cancel(static _ => true, "owner", cliDenied.Id);
        transport.DenyReads = false;
        var encryptedPath = Path.Combine(root, "encrypted.7z");
        var encryptedOutput = Path.Combine(root, "identity-encrypted-output");
        var encryptedRequest = new StartFileOperationRequest(Guid.NewGuid(), FileOperationKind.Extract, [new(encryptedPath, encryptedOutput)]);
        var encryptedJob = jobs.Start(static _ => true, "owner", new ClaimsPrincipal(), encryptedRequest);
        var passwordIssue = await Wait(encryptedJob.Id, dto => dto.State == FileOperationState.WaitingForDecision || dto.IsTerminal);
        check(passwordIssue.Issue?.Code == "archive-password-required", "Encrypted identity job asks for a password");
        jobs.Decide(static _ => true, "owner", encryptedJob.Id, new(passwordIssue.Issue!.Id, FileOperationDecision.Retry, Credentials: new("wrong")));
        var invalidIssue = await Wait(encryptedJob.Id, dto => dto.Issue?.Id != passwordIssue.Issue.Id && (dto.State == FileOperationState.WaitingForDecision || dto.IsTerminal));
        check(invalidIssue.Issue?.Code == "archive-password-invalid" && !Directory.Exists(encryptedOutput), "Wrong task password is retryable without publishing output");
        var secret = new ArchiveCredentials(" 密码🔐 test -p@ ");
        jobs.Decide(static _ => true, "owner", encryptedJob.Id, new(invalidIssue.Issue!.Id, FileOperationDecision.Retry, Credentials: secret));
        var decrypted = await Wait(encryptedJob.Id);
        check(decrypted.State == FileOperationState.Completed && File.ReadAllText(Path.Combine(encryptedOutput, "encrypted-source", "中文.txt")) == "encrypted 内容",
            "Password retry decrypts through captured identity writes");
        var snapshotJson = JsonSerializer.Serialize(decrypted, RelaxKonOsJsonOptions.Default);
        check(!snapshotJson.Contains("password", StringComparison.OrdinalIgnoreCase) && !snapshotJson.Contains("credentials", StringComparison.OrdinalIgnoreCase),
            "Terminal operation snapshots exclude credentials and password errors");
        var privateRequest = encryptedRequest with { RequestId = Guid.NewGuid(), Items = [new(encryptedPath, Path.Combine(root, "identity-encrypted-direct"))], Credentials = secret };
        var privateJob = jobs.Start(static _ => true, "owner", new ClaimsPrincipal(), privateRequest);
        check(jobs.Start(static _ => true, "owner", new ClaimsPrincipal(), privateRequest with { Credentials = new(secret.Password) }).Id == privateJob.Id,
            "Secret-bearing archive submissions stay idempotent");
        try { jobs.Start(static _ => true, "owner", new ClaimsPrincipal(), privateRequest with { Credentials = new("different") }); throw new Exception("Reused credential request ID accepted"); }
        catch (ArgumentException) { check(true, "Idempotency rejects changed credentials without exposing them"); }
        check((await Wait(privateJob.Id)).State == FileOperationState.Completed, "Initial task credentials decrypt successfully");
        transport.DenyReads = true;
        var deniedPath = Path.Combine(root, "denied.zip");
        var denied = jobs.Start(static _ => true, "owner", new ClaimsPrincipal(new ClaimsIdentity()), request with { RequestId = Guid.NewGuid(), Items = [new(source, deniedPath)] });
        var deniedState = await Wait(denied.Id, dto => dto.State == FileOperationState.WaitingForDecision || dto.IsTerminal);
        check(deniedState.Issue?.Code == "access-denied" && !File.Exists(deniedPath), "Permission denial cannot fall back to service-account reads");
        jobs.Cancel(static _ => true, "owner", denied.Id);
        check((await Wait(denied.Id)).State == FileOperationState.Cancelled && !File.Exists(deniedPath), "Waiting archive jobs remain cancellable");
        check(transport.Requests.Where(r => r.Operation == UserExecutionOperationKind.FileAppendStaging).All(r => r.ExpectedBytes <= 1024 * 1024)
            && transport.Requests.Where(r => r.Operation == UserExecutionOperationKind.FileRead).All(r => r.ExpectedBytes <= UserExecutionFileReads.MaximumChunkBytes), "Archive wire payloads stay within bounded chunk limits");
    }
}

public sealed class ArchiveContexts(UserExecutionContext context) : IUserExecutionContextResolver
{ public UserExecutionContext Resolve(ClaimsPrincipal principal) => context; }
public sealed class ArchiveAuthorization : IHostFileAuthorizationService
{
    public bool IsRoot(ClaimsPrincipal principal) => false;
    public PrivilegedFileAuthorizationSource? Authorize(ClaimsPrincipal principal, FileElevationCapability capability, params string[] paths) => null;
}
public sealed class ArchiveSystemMode : IServerModeResolver
{
    public ServerMode Mode => ServerMode.System;
    public ServerCapabilitiesDto Describe() => throw new NotSupportedException();
    public bool Supports(ServerHostFeature feature) => false;
}
public sealed class ArchiveTestTransport(UserExecutionIdentity identity) : IUserExecutionTransport
{
    private readonly LocalArchiveFileSystem fs = new();
    public List<UserExecutionRequest> Requests { get; } = [];
    public bool DenyReads;
    public List<ArchiveExtractionProgress> Snapshots { get; } = [];
    public bool PauseExtraction;
    public TaskCompletionSource ExtractionPaused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<UserExecutionResult> ExecuteAsync(UserExecutionRequest request, CancellationToken cancellationToken = default) => ExecuteCoreAsync(request, null, cancellationToken);
    public Task<UserExecutionResult> ExecuteArchiveAsync(UserExecutionRequest request, Action<ArchiveExtractionProgress> progress,
        CancellationToken cancellationToken = default) => ExecuteCoreAsync(request, progress, cancellationToken);
    private async Task<UserExecutionResult> ExecuteCoreAsync(UserExecutionRequest request, Action<ArchiveExtractionProgress>? progress, CancellationToken cancellationToken)
    {
        if (request.Identity != identity || !UserExecutionRequestPolicy.IsValid(request, false)) throw new Exception("Invalid identity-bound archive request");
        Requests.Add(request);
        if (DenyReads && request.Operation is UserExecutionOperationKind.FileRead or UserExecutionOperationKind.FileExtractArchive) return new(false, ProblemCode: UserExecutionProblemCode.AccessDenied);
        object? result;
        switch (request.Operation)
        {
            case UserExecutionOperationKind.FileExtractArchive:
                try { result = await FileArchiveService.ExtractContentsAsync(fs, request.Path!, request.DestinationPath!, (_, _, _, _) => { }, request.ArchiveCredentials, cancellationToken,
                    snapshot =>
                    {
                        Snapshots.Add(snapshot); progress?.Invoke(snapshot);
                        if (PauseExtraction) { ExtractionPaused.TrySetResult(); cancellationToken.WaitHandle.WaitOne(); cancellationToken.ThrowIfCancellationRequested(); }
                    }); }
                catch (ArchivePasswordException ex) { return new(false, ProblemCode: ex.Code == "archive-password-required" ? UserExecutionProblemCode.ArchivePasswordRequired : UserExecutionProblemCode.ArchivePasswordInvalid); }
                catch (InvalidDataException) { return new(false, ProblemCode: UserExecutionProblemCode.ArchiveInvalid); }
                break;
            case UserExecutionOperationKind.FileGetInfo: result = await fs.Info(request.Path!, cancellationToken); break;
            case UserExecutionOperationKind.FileGetProperties: result = await fs.Properties(request.Path!, cancellationToken); break;
            case UserExecutionOperationKind.FileListDirectory: result = await fs.List(request.Path!, cancellationToken); break;
            case UserExecutionOperationKind.FileRead:
                await using (var stream = await fs.Read(request.Path!, cancellationToken))
                    result = UserExecutionFileReads.Read(stream, Path.GetFileName(request.Path!), "application/octet-stream", request.Offset!.Value, request.ExpectedBytes!.Value, cancellationToken);
                break;
            case UserExecutionOperationKind.FileCreateStaging: await fs.CreateFile(request.Path!, cancellationToken); result = true; break;
            case UserExecutionOperationKind.FileCreateDirectory: await fs.CreateDirectory(request.Path!, cancellationToken); result = true; break;
            case UserExecutionOperationKind.FileAppendStaging: result = await fs.Append(request.Path!, request.Offset!.Value, Convert.FromBase64String(request.ContentBase64!), cancellationToken); break;
            case UserExecutionOperationKind.FileMove: await fs.Move(request.Path!, request.DestinationPath!, cancellationToken); result = await fs.Info(request.DestinationPath!, cancellationToken); break;
            case UserExecutionOperationKind.FileDelete: await fs.Delete(request.Path!, cancellationToken); result = true; break;
            default: throw new NotSupportedException(request.Operation.ToString());
        }
        return new(true, Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(result, RelaxKonOsJsonOptions.Default)));
    }
}
