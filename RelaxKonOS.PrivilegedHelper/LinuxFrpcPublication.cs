using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.Tunnels;

namespace RelaxKonOS.PrivilegedHelper;

internal static partial class LinuxFrpServiceManager
{
    internal static bool PublicationConfigured(Guid target) => Publication.Configured(target);

    internal static async Task<PrivilegedOperationResult> PublishAsync(PrivilegedOperationRequest request)
    {
        var action = request.Operation;
        var query = action == PrivilegedOperationKind.FrpcPublicationStatus;
        static PrivilegedOperationResult Invalid() => new(false, 64, ProblemCode: PrivilegedProblemCode.InvalidRequest);
        if (!OperatingSystem.IsLinux() || action is not (PrivilegedOperationKind.FrpcPreviewService or
                PrivilegedOperationKind.FrpcPublishService or PrivilegedOperationKind.FrpcPublicationStatus) ||
            request.OperationId is not Guid id || id == Guid.Empty || request.Correlation?.IsValid() != true ||
            request.Correlation.OperationId != id || request.Correlation.Action != "privileged.operation" ||
            request.FrpcPublication is not { } command || query != (command.Change == null) ||
            request != new PrivilegedOperationRequest(action, OperationId: id, Correlation: request.Correlation,
                FrpcPublication: command)) return Invalid();
        try { command.OnDeserialized(); }
        catch (JsonException) { return Invalid(); }
        PrivilegedOperationResult Reply(FrpcServiceOutcome result) =>
            new(true, FrpcPublicationReceipt: new(id, command.Target, result));
        try
        {
            if (query) return Reply(Publication.Query(command, id));
            using var gate = Publication.Acquire();
            if (Removal.Pending()) return Reply(FrpcServiceOutcome.Conflict);
            return Reply(await Publication.ApplyAsync(command, id, action == PrivilegedOperationKind.FrpcPreviewService));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return Reply(FrpcServiceOutcome.Reconcile); }
        finally { if (command.Change != null) CryptographicOperations.ZeroMemory(command.Change.Query.Context); }
    }

    // Only an administrator-selected loopback TCP route can be switched. No raw TOML,
    // arbitrary probe URL, command or file name is accepted from Core.
    private sealed class Publication : LinuxTrustedFiles
    {
        private const string Parent = "/var/lib/relaxkonos-components";
        private const string Base = Parent + "/frpc-publications";
        private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        private sealed record Policy(int ServerPort, int RemotePort, int First, int Second);
        private sealed record Files(string DirectoryId, string ConfigStamp, string MetadataStamp,
            string ConfigHash, string MetadataHash, uint Group);
        private static string Folder(Guid id) => Base + "/" + id.ToString("N");
        private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
        private static void Require(bool ok) { if (!ok) throw new IOException(); }

        internal static FileStream Acquire()
        {
            const string path = Parent + "/frp.lock";
            using var handle = Open(path, false, default);
            var file = new FileStream(Pinned(handle), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            try { Recheck(path, handle, false, Inspect(handle, false).Stamp, default); return file; }
            catch { file.Dispose(); throw; }
        }

        private static Metadata Stat(string path, bool directory, int mode)
        {
            using var handle = Open(path, directory, default);
            var info = Inspect(handle, directory);
            Require((info.Mode & 0xfff) == mode);
            return info;
        }

        private static byte[] Read(string path, int mode, int limit)
        {
            using var handle = Open(path, false, default);
            var info = Inspect(handle, false);
            Require((info.Mode & 0xfff) == mode && info.Size > 0 && info.Size <= (ulong)limit);
            var bytes = new byte[info.Size];
            using var file = File.OpenRead(Pinned(handle));
            file.ReadExactly(bytes);
            Require(file.ReadByte() == -1);
            Recheck(path, handle, false, info.Stamp, default);
            return bytes;
        }

        private static Policy Settings(string root)
        {
            Stat(root, true, 0x1c0);
            var policy = JsonSerializer.Deserialize<Policy>(Read(root + "/policy.json", 0x180, 2048),
                new JsonSerializerOptions { AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow }) ?? throw new IOException();
            int[] ports = [policy.ServerPort, policy.RemotePort, policy.First, policy.Second];
            Require(ports.All(p => p is >= 1024 and <= 65535) && ports.Distinct().Count() == ports.Length);
            Require(Stat(root + "/journal.key", false, 0x180).Size == 32 &&
                Stat(root + "/probe.key", false, 0x180).Size == 32);
            return policy;
        }

        internal static bool Configured(Guid id)
        {
            try { _ = Settings(Folder(id)); return !Exists(Folder(id) + "/pending", false); }
            catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        }

        private static bool Exists(string path, bool dir)
        {
            try { using var handle = Open(path, dir, default); return true; }
            catch (FileNotFoundException) { return false; }
        }

        internal static bool Protected(string key, bool pendingOnly)
        {
            if (!key.StartsWith("frpc-", StringComparison.Ordinal) || !Exists(Base, true)) return false;
            var folder = Folder(Guid.ParseExact(key[5..], "N"));
            return Exists(folder, true) && (Exists(folder + "/pending", false) ||
                !pendingOnly && Exists(folder + "/policy.json", false));
        }

        [DllImport("libc", SetLastError = true)] private static extern int open(string path, int flags);
        [DllImport("libc", SetLastError = true)] private static extern int close(int fd);
        [DllImport("libc", SetLastError = true)] private static extern int fsync(int fd);
        [DllImport("libc", SetLastError = true)] private static extern int renameat2(int d1, string a, int d2, string b, uint flags);
        private static void Sync(string path)
        {
            using var pin = Open(path, true, default);
            var fd = open(Pinned(pin), 0x80000);
            Require(fd >= 0);
            try { Require(fsync(fd) == 0); }
            finally { close(fd); }
        }

        private static FrpcRecoveryJournal Journal(string root)
        {
            var stamp = Stat(root, true, 0x1c0).Identity;
            var key = Read(root + "/journal.key", 0x180, 32);
            try
            {
                Require(key.Length == 32 && key.AsSpan().ContainsAnyExcept((byte)0));
                var hash = Hash(key);
                return new(root, key, () =>
                {
                    Require(Stat(root, true, 0x1c0).Identity == stamp);
                    var current = Read(root + "/journal.key", 0x180, 32);
                    try { Require(Hash(current) == hash); }
                    finally { CryptographicOperations.ZeroMemory(current); }
                    Sync(root);
                });
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }

        internal static FrpcServiceOutcome Query(FrpcPublicationCommand command, Guid operation)
        {
            using var journal = Journal(Folder(command.Target));
            return journal.Query(command.Scope, operation).Outcome switch
            {
                FrpcPublishOutcome.Verified => FrpcServiceOutcome.Verified,
                FrpcPublishOutcome.Compensated => FrpcServiceOutcome.Restored,
                _ => FrpcServiceOutcome.Reconcile
            };
        }

        private static Files Capture(string path)
        {
            var directory = Stat(path, true, 0x1e8);
            Require(Directory.EnumerateFileSystemEntries(path).Select(Path.GetFileName)
                .Order(StringComparer.Ordinal).SequenceEqual(["active.toml", "instance.json"]));
            var config = Stat(path + "/active.toml", false, 0x1a0);
            var meta = Stat(path + "/instance.json", false, 0x1a0);
            Require(directory.Group == config.Group && meta.Group == config.Group);
            var bytes = Read(path + "/active.toml", 0x1a0, 1048576);
            try
            {
                return new(directory.Identity, config.Stamp, meta.Stamp, Hash(bytes),
                    Hash(Read(path + "/instance.json", 0x1a0, 4096)), directory.Group);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }

        private static async Task<Files> Stage(string path, byte[] config, string applied)
        {
            Require(!Exists(path, true));
            Directory.CreateDirectory(path, Private);
            await RunAsync("/usr/bin/chown", [$"root:{Account}", path]);
            File.SetUnixFileMode(path, Private | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
            var metadata = JsonSerializer.SerializeToUtf8Bytes(new Instance(Version, applied));
            foreach (var (file, input) in new[] { ("active.toml", config), ("instance.json", metadata) })
            {
                var dest = path + "/" + file;
                using (var output = new FileStream(dest, new FileStreamOptions { Access = FileAccess.Write,
                    Mode = FileMode.CreateNew, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
                {
                    output.Write(input);
                    await RunAsync("/usr/bin/chown", [$"root:{Account}", dest]);
                    File.SetUnixFileMode(dest, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
                    output.Flush(true);
                }
            }
            Sync(path);
            var result = Capture(path);
            Require(result.ConfigHash == Hash(config) && result.MetadataHash == Hash(metadata));
            return result;
        }

        private static void Exchange(string active, Files current, string stage, Files next)
        {
            Require(Capture(active) == current && Capture(stage) == next);
            Require(renameat2(-100, active, -100, stage, 2) == 0);
            Sync(Root + "/instances");
            Require(Capture(active) == next && Capture(stage) == current);
        }

        private static void Discard(string stage, Files expected)
        {
            Require(Capture(stage) == expected);
            File.Delete(stage + "/instance.json");
            File.Delete(stage + "/active.toml");
            Directory.Delete(stage);
            Sync(Root + "/instances");
        }

        // The controlled HTTP origin signs the challenge with its own listening port.
        // No redirects, proxies, DNS, cached connections or ambient credentials.
        private static async Task<bool> Probe(string root, Policy policy, int origin)
        {
            var key = Read(root + "/probe.key", 0x180, 32);
            var journal = Read(root + "/journal.key", 0x180, 32);
            try
            {
                Require(key.Length == 32 && key.AsSpan().ContainsAnyExcept((byte)0) && !key.SequenceEqual(journal));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var client = new HttpClient(new SocketsHttpHandler
                {
                    AllowAutoRedirect = false, UseProxy = false, UseCookies = false, MaxResponseHeadersLength = 8
                }) { MaxResponseContentBufferSize = 128 };
                while (!timeout.IsCancellationRequested)
                {
                    var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                    var challenge = Encoding.ASCII.GetBytes(FormattableString.Invariant($"frpc/v1/{origin}/{nonce}"));
                    var expected = HMACSHA256.HashData(key, challenge);
                    try
                    {
                        var url = FormattableString.Invariant($"http://127.0.0.1:{policy.RemotePort}/.well-known/relaxkonos-frpc/{nonce}");
                        using var request = new HttpRequestMessage(HttpMethod.Get, url);
                        request.Headers.ConnectionClose = true;
                        using var response = await client.SendAsync(request, timeout.Token);
                        if (response.StatusCode != HttpStatusCode.OK) return false;
                        var body = await response.Content.ReadAsByteArrayAsync(timeout.Token);
                        return CryptographicOperations.FixedTimeEquals(body, expected);
                    }
                    catch (HttpRequestException) { await Task.Delay(120, timeout.Token); }
                }
                return false;
            }
            catch (OperationCanceledException) { return false; }
            finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(journal); }
        }

        private static async Task<FrpcSample> Current(FrpcServiceChange change, Policy policy, int port, bool checkRevision)
        {
            var (sample, view) = await ObserveClientAsync(change.Query.Target, change.Query.Context, default);
            var instance = FrpcInstanceEvidence.Resolve(sample, sample, change.Query.Context);
            Require(instance != null && (!checkRevision ||
                instance.InstanceRef == change.Query.ExpectedRef && instance.Revision == change.Revision));
            Require(view is { WriterLayout: true, Proxies: [{ Protocol: TunnelProtocol.Tcp }]} &&
                view.ServerRef == FrpcConfigurationReader.ServerReference(change.Query.Context, "127.0.0.1") &&
                view.ServerPort == policy.ServerPort && view.Proxies[0].RemotePort == policy.RemotePort &&
                view.Proxies[0].LocalPort == port);
            return sample;
        }

        private static byte[] Candidate(byte[] original, int current, FrpcServiceChange change)
        {
            var text = new UTF8Encoding(false, true).GetString(original);
            var line = FormattableString.Invariant($"\nlocalPort = {current}\n");
            Require(text.Contains("\nlocalIP = \"127.0.0.1\"\n", StringComparison.Ordinal) &&
                text.IndexOf(line, StringComparison.Ordinal) >= 0 &&
                text.IndexOf(line, StringComparison.Ordinal) == text.LastIndexOf(line, StringComparison.Ordinal));
            // Module TOML has a blank line before each proxy. The original Helper
            // layout is retained on disk. Only the selected port may differ.
            var updated = text.Replace(line, FormattableString.Invariant($"\nlocalPort = {change.LocalPort}\n"), StringComparison.Ordinal);
            var normalized = updated.Replace("\n\n[[proxies]]\n", "\n[[proxies]]\n", StringComparison.Ordinal)
                .Replace("\n[[proxies]]\n", "\n\n[[proxies]]\n", StringComparison.Ordinal);
            var bytes = Encoding.UTF8.GetBytes(normalized);
            try { Require(Hash(bytes) == change.CandidateHash); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            return Encoding.UTF8.GetBytes(updated);
        }

        internal static async Task<FrpcServiceOutcome> ApplyAsync(FrpcPublicationCommand command, Guid operation, bool preview)
        {
            var change = command.Change!;
            var id = command.Target;
            var root = Folder(id);
            var key = "frpc-" + id.ToString("N");
            var active = DirectoryFor(key);
            var stage = DirectoryFor(".publish-" + id.ToString("N"));
            var started = false;
            Files? staged = null;
            byte[]? original = null, candidate = null;
            try
            {
                using var journal = Journal(root);
                if (Exists(root + "/" + operation.ToString("N") + ".receipt", false)) return Query(command, operation);
                if (Exists(root + "/pending", false) || Exists(stage, true)) return FrpcServiceOutcome.Reconcile;
                var policy = Settings(root);
                Require(change.ExpiresAt > DateTimeOffset.UtcNow && change.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(2));
                var port = change.LocalPort;
                Require(port == policy.First || port == policy.Second);
                var before = port == policy.First ? policy.Second : policy.First;
                var sample = await Current(change, policy, before, true);
                var prior = Capture(active);
                original = Read(active + "/active.toml", 0x1a0, 1048576);
                Require(sample.ConfigRevision == prior.ConfigHash && prior.ConfigHash == Hash(original));
                candidate = Candidate(original, before, change);
                var record = new FrpcRecoveryJournal.IntentRecord(operation, command.Scope, new(FrpcOwner.LinuxSystemd,
                    id.ToString("N")), prior.ConfigHash, Hash(candidate));
                Require(journal.Lookup(record) == null);
                if (preview) return FrpcServiceOutcome.Ready;
                Require(await Probe(root, policy, before));
                staged = await Stage(stage, candidate, change.AppliedIdentity);
                Require(staged.Group == prior.Group);
                await RunAsync("/usr/sbin/runuser", ["-u", Account, "--", Executable(Version, false),
                    "verify", "-c", stage + "/active.toml"]);
                await Current(change, policy, before, true);
                Require(Capture(active) == prior && Capture(stage) == staged && Settings(root) == policy &&
                    change.ExpiresAt > DateTimeOffset.UtcNow);
                started = true;
                journal.Begin(record, new(JsonSerializer.Serialize(prior), prior.ConfigHash, original));
                Require(change.ExpiresAt > DateTimeOffset.UtcNow && Settings(root) == policy);
                Exchange(active, prior, stage, staged);

                async Task<bool> Verify(Files expected, int local)
                {
                    try
                    {
                        Require(Capture(active) == expected && Settings(root) == policy);
                        await RunAsync("/usr/bin/systemctl", ["restart", Unit(key)]);
                        // Type=simple reports active before exec and before FRPC has registered the proxy.
                        // Wait only for a fresh, stable process. Never retry a failed signed traffic proof.
                        FrpcSample? live = null;
                        for (var attempt = 0; attempt < 20; attempt++)
                        {
                            await Task.Delay(150);
                            Require(Capture(active) == expected && Settings(root) == policy);
                            try
                            {
                                live = await Current(change, policy, local, false);
                                break;
                            }
                            catch (Exception e) when (e is IOException or InvalidDataException or
                                UnauthorizedAccessException or InvalidOperationException) { }
                        }
                        if (live == null) return false;
                        Require(live.ServiceGeneration != sample.ServiceGeneration && live.ConfigRevision == expected.ConfigHash);
                        if (!await Probe(root, policy, local)) return false;
                        var after = await Current(change, policy, local, false);
                        return after.ServiceGeneration == live.ServiceGeneration && Capture(active) == expected &&
                            Settings(root) == policy;
                    }
                    catch (Exception e) when (e is not OutOfMemoryException) { return false; }
                }

                if (await Verify(staged, port))
                {
                    Discard(stage, prior);
                    journal.Finish(record, new(FrpcCommitState.Published, FrpcPublishOutcome.Verified));
                    return FrpcServiceOutcome.Verified;
                }
                Require(journal.Recovery(record) != null && Settings(root) == policy);
                Exchange(active, staged, stage, prior);
                Require(await Verify(prior, before));
                Discard(stage, staged);
                journal.Finish(record, new(FrpcCommitState.Restored, FrpcPublishOutcome.Compensated));
                return FrpcServiceOutcome.Restored;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                return started ? FrpcServiceOutcome.Reconcile : FrpcServiceOutcome.Conflict;
            }
            finally
            {
                if (original != null) CryptographicOperations.ZeroMemory(original);
                if (candidate != null) CryptographicOperations.ZeroMemory(candidate);
                if (!started && staged != null) Discard(stage, staged);
            }
        }
    }
}
