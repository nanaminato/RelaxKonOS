using System.IO.Pipes;
using Microsoft.Extensions.Hosting;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.ServerModule.Certificates.Contracts;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text.RegularExpressions;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.WebServer;

[SupportedOSPlatform("windows")]
internal static class WindowsPersonalNginxChecks
{
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LogonUserW(string name, string domain, string password, int type, int provider,
        out SafeAccessTokenHandle token);

    // Read-only diagnostic for the disposable owner's detached, intact Nginx tree.
    // Do not request a grant, stage a receipt or launch an elevated worker.
    internal static int CheckReadLock()
    {
        var tree = new NginxRetainedTree(PersonalNginxRetention.Parent);
        var id = tree.Targets().Single();
        var summary = tree.ReadReceipt(id).Tree;
        var probe = new PersonalNginxInspection(new(id, summary.Revision, summary.Files,
            summary.Directories, summary.Bytes, null), Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        if (!PersonalNginxRetention.Inspect(probe)) return 65;
        Console.WriteLine("PASS personal Helper verified the detached tree");
        if (PersonalNginxRetention.Inspect(probe with { Target = probe.Target with { Bytes = summary.Bytes + 1 } })) return 68;
        var sample = Path.Combine(tree.RetainedPath(id), "conf", "mime.types");
        var stamp = tree.IdentifySharedFile(sample);
        using (var held = File.Open(sample, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            tree.VerifySharedFile(sample, held.SafeFileHandle, stamp);
            try
            {
                using var second = File.OpenRead(sample);
                Console.WriteLine("SKIP second reader allowed on protected configuration, no exclusive read lock");
                return 69;
            }
            catch (IOException e) when ((e.HResult & 0xffff) == 32) { }
            if (PersonalNginxRetention.Inspect(probe)) return 66;
            Console.WriteLine("PASS personal Helper refused inspection of exclusively held configuration");
        }
        if (!PersonalNginxRetention.Inspect(probe) || tree.ReadReceipt(id).Tree != summary) return 67;
        Console.WriteLine("PASS original protected inventory accepted after release without UAC");
        return 0;
    }

    // The SSH service station cannot host a second interactive desktop. Use the
    // disposable owner's standard account token across all file and pipe awaits.
    internal static async Task<int> RunAsync(string sid, Guid first, Guid second)
    {
        var identity = new SecurityIdentifier(sid);
        var account = identity.Translate(typeof(NTAccount)).Value.Split('\\');
        if (account.Length != 2 || !account[0].Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(account[1], "^rkhelper[0-9a-f]{9}$") || !Console.IsInputRedirected ||
            Console.ReadLine() is not { Length: 44 } password ||
            !LogonUserW(account[1], ".", password, 2, 0, out var token)) return 77;
        var data = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "Users", account[1],
            "AppData", "Local", "RelaxKonOS-Personal", "data");
        using (token)
            return await WindowsIdentity.RunImpersonatedAsync(token, () => Exercise(sid, first, second, data));
    }

    private static async Task CheckReload(PrivilegedNginxOperations helper, string root, string data, StreamWriter log)
    {
        using var reservation = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        reservation.ExclusiveAddressUse = true;
        reservation.Start();
        int port = ((System.Net.IPEndPoint)reservation.LocalEndpoint).Port;
        var entry = Path.Combine(root, "conf", "nginx.conf");
        var first = Guid.NewGuid().ToString("N");
        var second = Guid.NewGuid().ToString("N");
        async Task Write(string marker)
        {
            var text = $$"""
                worker_processes 1;
                events { worker_connections 64; }
                http { server { listen 127.0.0.1:{{port}}; location / { return 200 "{{marker}}"; } } }
                """;
            var result = await helper.WriteManagedFileAsync(entry, Encoding.UTF8.GetBytes(text));
            if (!result.Success) throw new InvalidOperationException(result.ProblemCode.ToString());
        }
        async Task Run(ManagedRuntimeAction action)
        {
            var result = await helper.ApplyWindowsRuntimeAsync(action);
            if (!result.Success) throw new InvalidOperationException(result.ProblemCode.ToString());
        }
        async Task ExpectUnknown(Guid id)
        {
            if (await helper.ApplyWindowsRuntimeAsync(ManagedRuntimeAction.Status, nginxReloadId: id)
                is not { Success: false, ProblemCode: PrivilegedProblemCode.RecoveryRequired, NginxReloadReceipt: null })
                throw new InvalidDataException();
        }
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(4) };
        http.DefaultRequestHeaders.ConnectionClose = true;
        async Task ExpectBody(string expected)
        {
            using var response = await http.GetAsync($"http://127.0.0.1:{port}/");
            if (response.StatusCode != System.Net.HttpStatusCode.OK || await response.Content.ReadAsStringAsync() != expected)
                throw new InvalidDataException();
        }

        await Write(first);
        reservation.Stop();
        await Run(ManagedRuntimeAction.Start);
        await ExpectBody(first);
        await Write(second);
        async Task<Guid> ReloadAndVerify(Func<Task> probe)
        {
            var operation = Guid.NewGuid();
            foreach (var action in new[] { ManagedRuntimeAction.Reload, ManagedRuntimeAction.Status })
            {
                var result = await helper.ApplyWindowsRuntimeAsync(action, nginxReloadId: operation);
                if (!result.Success) throw new InvalidOperationException(result.ProblemCode.ToString());
                if (result is not { NginxRunning: true, NginxReloadReceipt: { Succeeded: true } receipt }
                    || receipt.OperationId != operation) throw new InvalidDataException();
                await probe();
            }
            return operation;
        }
        var operation = await ReloadAndVerify(() => ExpectBody(second));
        log.WriteLine("PASS personal owner reloaded loopback HTTP and queried original receipt over dedicated Helper pipe");
        try
        {
            using var proof = File.OpenRead(Path.Combine(root, ".helper-last-reload.json"));
            throw new InvalidDataException();
        }
        catch (UnauthorizedAccessException) { }
        await ExpectUnknown(Guid.NewGuid());
        await Write(first);
        await ExpectUnknown(operation);
        await ExpectBody(second);
        await Write(second);
        await Run(ManagedRuntimeAction.Reload);
        await ExpectUnknown(operation);
        await ExpectBody(second);
        log.WriteLine("PASS owner could not read private proof, foreign operation and changed graph and worker refused");

        // Two synthetic leaves have the same name and serve identical bodies.
        // A successful HTTPS request alone cannot prove which slot is active.
        const string host = "reload.example.test";
        (string Certificate, string Key, string Fingerprint) Issue()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=" + host, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(host);
            request.CertificateExtensions.Add(names.Build());
            var now = DateTimeOffset.UtcNow;
            using var leaf = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(2));
            return (leaf.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem(), leaf.GetCertHashString(HashAlgorithmName.SHA256));
        }
        async Task<string> CreateLeaf(string slot)
        {
            var (chain, secret, pin) = Issue();
            foreach (var (suffix, content) in new[] { (".pem", chain), (".key", secret) })
            {
                var path = Path.Combine(root, "conf", slot + suffix);
                var written = await helper.WriteManagedFileAsync(path, Encoding.ASCII.GetBytes(content));
                if (!written.Success) throw new InvalidOperationException(written.ProblemCode.ToString());
            }
            return pin;
        }

        async Task VerifyLeaf(string expected)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            using var socket = new System.Net.Sockets.TcpClient();
            await socket.ConnectAsync(System.Net.IPAddress.Loopback, port, timeout.Token);
            using var stream = new SslStream(socket.GetStream(), false, (_, cert, _, errors) =>
                cert != null && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == 0 &&
                cert.GetCertHashString(HashAlgorithmName.SHA256) == expected);
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host, AllowTlsResume = false,
                CertificateChainPolicy = new X509ChainPolicy { DisableCertificateDownloads = true,
                    RevocationMode = X509RevocationMode.NoCheck }
            }, timeout.Token);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET / HTTP/1.0\r\nHost: {host}\r\nConnection: close\r\n\r\n"), timeout.Token);
            using var reader = new StreamReader(stream, Encoding.ASCII);
            var response = (await reader.ReadToEndAsync(timeout.Token)).Split("\r\n\r\n", 2);
            if (response.Length != 2 || (!response[0].StartsWith("HTTP/1.1 200 ", StringComparison.Ordinal)
                && !response[0].StartsWith("HTTP/1.0 200 ", StringComparison.Ordinal))
                || response[1] != second) throw new InvalidDataException();
        }

        var primary = await CreateLeaf("primary");
        var alternate = await CreateLeaf("alternate");
        if (primary == alternate) throw new InvalidDataException();
        Guid? previousId = null;
        foreach (var (slot, fingerprint) in new[] { ("primary", primary), ("alternate", alternate), ("primary", primary) })
        {
            var text = $$"""
                worker_processes 1;
                events { worker_connections 64; }
                http { server { listen 127.0.0.1:{{port}} ssl; server_name {{host}};
                    ssl_certificate {{slot}}.pem; ssl_certificate_key {{slot}}.key;
                    location / { return 200 "{{second}}"; } } }
                """;
            var written = await helper.WriteManagedFileAsync(entry, Encoding.UTF8.GetBytes(text));
            if (!written.Success) throw new InvalidOperationException(written.ProblemCode.ToString());
            if (previousId is { } old)
            {
                await ExpectUnknown(old);
                await VerifyLeaf(slot == "alternate" ? primary : alternate);
            }
            previousId = await ReloadAndVerify(() => VerifyLeaf(fingerprint));
        }
        log.WriteLine("PASS personal TLS primary to alternate and back, fresh SNI pins and bodies, stale graph denied before reload");

        // Use the production stable paths. Renewing the pair does not change
        // nginx.conf, so only a receipt bound to the actual inputs can detect it.
        var server = Path.Combine(data, "server");
        var storage = Path.Combine(server, "managed-certificates");
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = server });
        builder.Configuration["Storage:Provider"] = "memory";
        var store = new FileCertificateStore(builder.Environment, new() { StorageRoot = storage },
            new CertificateMetadataRepository(builder.Environment, builder.Configuration));
        var certificateId = Guid.NewGuid();
        async Task<string> Renew()
        {
            var (chain, secret, pin) = Issue();
            await store.SaveAsync(new CertificateMaterial(certificateId, [host], CertificateChallengeType.WebRootHttp01,
                CertificateKeyAlgorithm.Rsa2048, null, chain, secret, DateTimeOffset.UtcNow), default);
            return pin;
        }
        var firstPin = await Renew();
        var paths = await store.GetNginxPathsAsync(certificateId, default) ?? throw new InvalidDataException();
        var stable = $$"""
            worker_processes 1;
            events { worker_connections 64; }
            http { server { listen 127.0.0.1:{{port}} ssl; server_name {{host}};
                ssl_certificate "{{paths.FullChainPath.Replace('\\', '/')}}";
                ssl_certificate_key "{{paths.PrivateKeyPath.Replace('\\', '/')}}";
                location / { return 200 "{{second}}"; } } }
            """;
        var applied = await helper.WriteManagedFileAsync(entry, Encoding.UTF8.GetBytes(stable));
        if (!applied.Success) throw new InvalidOperationException(applied.ProblemCode.ToString());
        var initialId = await ReloadAndVerify(() => VerifyLeaf(firstPin));
        var nextPin = await Renew();
        if (firstPin == nextPin || await store.GetNginxPathsAsync(certificateId, default) != paths)
            throw new InvalidDataException();
        await ExpectUnknown(initialId);
        if (await helper.ApplyWindowsRuntimeAsync(ManagedRuntimeAction.Reload, nginxReloadId: initialId)
            is not { Success: false, ProblemCode: PrivilegedProblemCode.RecoveryRequired, NginxReloadReceipt: null })
            throw new InvalidDataException();
        await VerifyLeaf(firstPin);
        var newId = await ReloadAndVerify(() => VerifyLeaf(nextPin));
        using (File.Open(paths.PrivateKeyPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            await ExpectUnknown(newId);
        var restored = await helper.ApplyWindowsRuntimeAsync(ManagedRuntimeAction.Status, nginxReloadId: newId);
        if (restored is not { Success: true, NginxReloadReceipt: { Succeeded: true } recovered } || recovered.OperationId != newId)
            throw new InvalidDataException();
        await VerifyLeaf(nextPin);
        log.WriteLine("PASS stable certificate store paths, old query and replay refused, previous leaf live until fresh reload, key writer blocks proof");
    }

    private static async Task<int> Exercise(string sid, Guid first, Guid second, string data)
    {
        if (sid != PersonalNginxRetention.OwnerSid || first == Guid.Empty || second == Guid.Empty || first == second)
            return 64;
        var parent = PersonalNginxRetention.Parent;
        var status = Path.Combine(data, "retention-test.txt");
        using var log = new StreamWriter(new FileStream(status, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
            { AutoFlush = true };
        string stage = "configuration";
        try
        {
            var archive = Path.Combine(data, "server", "webserver-packages", "nginx-1.30.6.zip");
            if (Directory.Exists(parent) || Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(archive))) !=
                "C6EE35EDB0A861063323F709192AE50D1EEFAF2EA7D00678BD2B22D8542DC61E") return 64;
            using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(NginxRetainedTree.PersonalRoot(sid), "helper.json")));
            var client = new WindowsNamedPipePrivilegedOperationTransport(new()
            {
                PipeName = "relaxkonos-personal-" + sid, SharedSecret = config.RootElement.GetProperty("sharedSecret").GetString()!
            }, NullLogger<WindowsNamedPipePrivilegedOperationTransport>.Instance);
            async Task Apply(ManagedRuntimeRequest request)
            {
                var result = await client.ExecuteAsync(new(PrivilegedOperationKind.ManagedRuntime, ManagedRuntime: request));
                if (!result.Success) throw new InvalidOperationException(result.ProblemCode.ToString());
            }
            stage = "install";
            await Apply(new(ManagedRuntime.Nginx, ManagedRuntimeAction.Install, "1.30.6", ArchivePath: archive));
            if (!File.Exists(Path.Combine(parent, "nginx", "nginx.exe"))) return 66;
            stage = "reload";
            bool verified = false;
            try
            {
                await CheckReload(new PrivilegedNginxOperations(client), Path.Combine(parent, "nginx"), data, log);
                verified = true;
            }
            catch (Exception e)
            {
                // Still exercise the normal retention path and leave no live fixture on failure.
                log.WriteLine("FAILED reload " + e.GetType().Name);
                if (e is InvalidOperationException && Enum.TryParse<PrivilegedProblemCode>(e.Message, out var code))
                    log.WriteLine("FAILED helper " + code);
            }
            stage = "uninstall";
            await Apply(new(ManagedRuntime.Nginx, ManagedRuntimeAction.Uninstall));
            var tree = new NginxRetainedTree(parent);
            var id = tree.Targets().Single();
            var retained = tree.RetainedPath(id);
            var summary = tree.ReadReceipt(id).Tree;
            if (File.Exists(Path.Combine(retained, "nginx.exe")) || summary.Bytes < 1 || summary.Files < 1) return 66;
            log.WriteLine("PASS owner installed pinned Nginx through dedicated Helper, removed executable and read protected witness");
            if (sid != PersonalNginxRetention.OwnerSid) return 77;
            stage = "database";
            var dbPath = Path.Combine(data, "server", "relaxkonos.db");
            if (File.Exists(dbPath)) return 64;
            using var db = new RelaxKonOsDbContext(new DbContextOptionsBuilder<RelaxKonOsDbContext>()
                .UseSqlite($"Data Source={dbPath};Pooling=False").Options);
            db.Database.OpenConnection();
            db.Database.ExecuteSqlRaw("CREATE TABLE test_marker(value TEXT)");
            var scope = new BusinessRemovalScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            var binding = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                $"{scope.UserId:N}/{scope.WorkspaceId:N}/{BusinessUninstall.Stamp(db)}")));
            var target = NginxRetainedSelection.Inventory(db, scope, id, true);
            stage = "inspect";
            if (!PersonalNginxRetention.Inspect(new(target, binding)) ||
                PersonalNginxRetention.Inspect(new(target with { Bytes = target.Bytes + 1 }, binding))) return 66;
            log.WriteLine("PASS owner pipe verified protected contents and rejected altered inventory");
            stage = "sharing";
            foreach (var item in new[] { "content", "witness" })
            {
                log.WriteLine("READY " + item);
                if (Console.ReadLine() != "held" ||
                    tree.ReadReceipt(id).Tree != summary ||
                    PersonalNginxRetention.Inspect(new(target, binding))) return 66;
                log.WriteLine("READY release");
                if (Console.ReadLine() != "released" ||
                    !PersonalNginxRetention.Inspect(new(target, binding)) ||
                    tree.ReadIntent(id, binding) != null) return 66;
            }
            log.WriteLine("PASS dedicated Helper rejected readable content and witness denying delete sharing and accepted both after release");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var ct = timeout.Token;
            var originalPlan = "uplan-" + Guid.NewGuid().ToString("N");
            foreach (var attempt in new[] { first, second })
            {
                if (sid != PersonalNginxRetention.OwnerSid) return 77;
                var retry = attempt == second;
                stage = retry ? "recover" : "remove";
                var plan = retry ? "uplan-" + Guid.NewGuid().ToString("N") : originalPlan;
                var grant = new NginxRetainedSelection(plan, target, DateTimeOffset.UtcNow.AddMinutes(4), true);
                using var tx = db.Database.BeginTransaction();
                if (!grant.Stage(db, scope)) return 66;
                using var pipe = new NamedPipeClientStream(".", PersonalNginxApproval.PipeName(attempt),
                    PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.WriteThrough, TokenImpersonationLevel.Identification);
                log.WriteLine("READY " + stage);
                await pipe.ConnectAsync(45000, ct);
                bool started = false, called = false;
                var committed = PersonalNginxRetention.Coordinate(pipe, new(new(target, binding), plan, grant.ExpiresAt),
                    () => true, () => started = true, () =>
                    {
                        if (called || !tree.CanConfirmRemoval(id) ||
                            tree.ReadIntent(id, binding)?.Intent.PlanId != originalPlan) throw new InvalidDataException();
                        called = true;
                        if (!retry) return false;
                        tx.Commit();
                        return true;
                    }, ct);
                pipe.Dispose();
                if (committed != retry || !started || !called) return 66;
                if (!retry)
                {
                    tx.Rollback();
                    target = NginxRetainedSelection.Inventory(db, scope, id, true);
                    if (target.Recovery is not { ReceiptCommitted: false } recovery || recovery.OriginalPlanId != originalPlan ||
                        !PersonalNginxRetention.Inspect(new(target, binding)) ||
                        PersonalNginxRetention.Inspect(new(target, new string('C', 64)))) return 66;
                    log.WriteLine("PASS refused receipt preserved protected recovery journal, original identity required");
                }
            }
            stage = "receipt";
            if (tree.Targets().Any() ||
                NginxRetainedSelection.Find(db, scope, originalPlan) != new NginxRetainedRemovalReceipt(originalPlan, id, summary.Revision) ||
                NginxRetainedSelection.Find(db, scope with { UserId = Guid.NewGuid() }, originalPlan) != null) return 66;
            log.WriteLine("PASS fresh confirmation committed original SQLite receipt once and removed protected journal");
            return verified ? 0 : 66;
        }
        catch (Exception e)
        {
            log.WriteLine("FAILED " + stage + " " + e.GetType().Name);
            if (e is InvalidOperationException && Enum.TryParse<PrivilegedProblemCode>(e.Message, out var code))
                log.WriteLine("FAILED helper " + code);
            return 66;
        }
    }
}
