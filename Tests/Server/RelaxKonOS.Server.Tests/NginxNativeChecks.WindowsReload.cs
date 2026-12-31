using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    [SupportedOSPlatform("windows")]
    internal static async Task WindowsReloadAsync(string archive)
    {
        var reload = new ManagedRuntimeRequest(ManagedRuntime.Nginx, ManagedRuntimeAction.Reload, NginxReloadId: Guid.NewGuid());
        TestAssert.Assert(WindowsRuntimeConfigurationWriter.IsValidRequest(reload)
            && WindowsRuntimeConfigurationWriter.IsValidRequest(reload with { Action = ManagedRuntimeAction.Status })
            && !WindowsRuntimeConfigurationWriter.IsValidRequest(reload with { Action = ManagedRuntimeAction.Start })
            && !WindowsRuntimeConfigurationWriter.IsValidRequest(reload with { NginxReloadId = Guid.Empty })
            && !WindowsRuntimeConfigurationWriter.IsValidRequest(reload with { Version = "1.30.6" })
            && !WindowsRuntimeConfigurationWriter.IsValidRequest(reload with { Runtime = ManagedRuntime.Frps, Action = ManagedRuntimeAction.Status }),
            "A Windows reload operation ID is scoped to Nginx reload and its status query.");
        Console.WriteLine("PASS managed Nginx reload ID accepted only for reload and proof lookup.");
        foreach (var (source, expected) in new (string, int)[]
        {
            ("events {} http { include conf.d/*.conf; }", 1), ("include main.conf;", 0),
            ("# worker_processes 1;\nworker_processes 30;", 30), ("worker_processes 31;", 0),
            ("worker_processes 01;", 0), ("worker_processes 0;", 0), ("worker_processes auto;", 0),
            ("worker_processes '1';", 0), ("worker_processes 1; worker_processes 2;", 0)
        })
            TestAssert.Assert(WindowsManagedRuntimeHost.ManagedWorkerCount(Encoding.UTF8.GetBytes(source)) == expected,
                "Managed reload must resolve a single bounded worker count.");
        Console.WriteLine("PASS managed Nginx worker count default, explicit upper limit and ambiguous configurations.");
        foreach (var workers in new[] { 1, 2, 4, 30, 31, 32 })
            await WindowsReloadAsync(archive, workers);
    }

    [SupportedOSPlatform("windows")]
    private static async Task WindowsReloadAsync(string archive, int workers)
    {
        var root = Directory.CreateTempSubdirectory("nginx-loopback-");
        try
        {
            var executable = Path.Combine(root.CreateSubdirectory("bin").FullName, "nginx.exe");
            var validator = await PinnedValidation.CreateAsync(archive, root, executable);
            using var image = File.OpenRead(executable);
            var config = root.CreateSubdirectory("conf").FullName;
            var entry = Path.Combine(config, "nginx.conf");
            using var portLease = new TcpListener(IPAddress.Loopback, 0);
            portLease.Start();
            var port = ((IPEndPoint)portLease.LocalEndpoint).Port;
            using var tlsLease = new TcpListener(IPAddress.Loopback, 0);
            tlsLease.Start();
            var tlsPort = ((IPEndPoint)tlsLease.LocalEndpoint).Port;
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=secure.invalid", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("secure.invalid");
            request.CertificateExtensions.Add(san.Build());
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
            var fingerprint = Convert.ToHexStringLower(certificate.GetCertHash(HashAlgorithmName.SHA256));
            var tls = root.CreateSubdirectory("tls").FullName;
            await File.WriteAllTextAsync(Path.Combine(tls, "leaf.pem"), certificate.ExportCertificatePem());
            await File.WriteAllTextAsync(Path.Combine(tls, "leaf.key"), key.ExportPkcs8PrivateKeyPem());
            var sites = new[] { "fallback", "before", "control" };
            var text = new StringBuilder("worker_processes " + workers + ";\nevents {}\nhttp {\n");
            foreach (var name in sites)
            {
                var directory = root.CreateSubdirectory(name);
                await File.WriteAllTextAsync(Path.Combine(directory.FullName, "marker"), name);
                text.AppendLine($"server {{ listen 127.0.0.1:{port}; server_name {name}.invalid; root {name}; }}");
            }
            var tlsPath = tls.Replace('\\', '/');
            if (tlsPath.IndexOfAny(['$', '"', '\n', '\r']) >= 0) throw new InvalidDataException();
            text.AppendLine($"server {{ listen 127.0.0.1:{tlsPort} ssl; server_name secure.invalid; root control;")
                .AppendLine($"ssl_certificate \"{tlsPath}/leaf.pem\"; ssl_certificate_key \"{tlsPath}/leaf.key\"; }}");
            await File.WriteAllTextAsync(entry, text.AppendLine("}").ToString());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(70));
            var ct = timeout.Token;
            portLease.Stop();
            tlsLease.Stop();
            if (!await validator.ValidateAsync(null, ct)) throw new Exception("Invalid isolated startup entry.");
            using var job = WindowsComponentJob.Create();
            using var master = LivePlatform.Start(root.FullName, executable, job);
            try
            {
                var source = new NginxDirectorySource([config]);
                using var worker = new NginxWindowsWorker(job, master, executable, workers);
                var platform = new LivePlatform(root.FullName, executable, worker, master, source, validator);
                using var stale = new NginxWindowsWorker(job, master, executable, workers);
                using var wrongJob = WindowsComponentJob.Create();
                using var foreign = new NginxWindowsWorker(wrongJob, master, executable, workers);
                await platform.RunAsync(entry, port, tlsPort, fingerprint, stale, foreign, workers, ct);
            }
            finally
            {
                await WindowsComponentJob.ConfirmExitAsync(job, CancellationToken.None);
                await master.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
            Console.WriteLine("PASS isolated Windows nginx process tree drained.");
        }
        finally { root.Delete(true); }
    }

    [SupportedOSPlatform("windows")]
    private sealed class LivePlatform(string root, string executable, NginxWindowsWorker worker, Process master,
        NginxDirectorySource files, PinnedValidation validator) : INginxPlatformSession
    {
        private readonly DateTime _started = master.StartTime.ToUniversalTime();
        private int _signals;

        internal static Process Start(string prefix, string exe, SafeFileHandle job)
        {
            var start = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
            var command = new StringBuilder($"\"{exe}\" -p \"{prefix.Replace('\\', '/')}/\" -c conf/nginx.conf");
            // Start suspended so no worker can escape the fixture's private kill-on-close Job.
            if (!CreateProcessW(exe, command, 0, 0, false, 0x08000004, 0, prefix, ref start, out var info))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            using var process = new SafeFileHandle(info.Process, true);
            using var thread = new SafeFileHandle(info.Thread, true);
            Process? managed = null;
            try
            {
                managed = Process.GetProcessById(info.ProcessId);
                WindowsComponentJob.Attach(job, managed);
                if (ResumeThread(thread) == uint.MaxValue) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                return managed;
            }
            catch
            {
                TerminateProcess(process, 1);
                managed?.Dispose();
                throw;
            }
        }

        public Task<bool> ValidateIsolatedAsync(NginxRecoveryImage snapshot, NginxPlannedChange plan, CancellationToken ct) =>
            validator.ValidateAsync(plan.Patch.Candidate, ct);

        public Task<SiteExchange> ExchangeIfUnchangedAsync(NginxRecoveryImage snapshot, NginxFileImage expected,
            ReadOnlyMemory<byte> replacement, bool restore, CancellationToken ct) =>
            files.ExchangeWindowsAsync(snapshot, expected, replacement, restore, ct);

        public Task<bool> ValidateEntryAsync(Guid id, bool original, CancellationToken ct) =>
            validator.ValidateAsync(null, ct);

        private IReadOnlyList<NginxRouteCheck> _checks = [];
        public Task<bool> OwnsListenersAsync(Guid id, IReadOnlyList<NginxRouteCheck> checks, CancellationToken ct)
        {
            _checks = checks;
            return Task.FromResult(worker.Owns(checks, ct));
        }

        public Task<SiteReload> ReloadAsync(Guid id, bool original, CancellationToken ct) =>
            worker.ReloadAsync(_checks, DispatchAsync, ct);

        private async Task<bool> DispatchAsync(CancellationToken token)
        {
            using var pid = File.OpenRead(Path.Combine(root, "logs", "nginx.pid"));
            using var reader = new StreamReader(pid);
            if (!int.TryParse(await reader.ReadToEndAsync(token), out var recorded) || recorded != master.Id) return false;
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root };
            foreach (var argument in new[] { "-p", root.Replace('\\', '/') + "/", "-c", "conf/nginx.conf", "-s", "reload" })
                start.ArgumentList.Add(argument);
            using var signal = Process.Start(start) ?? throw new IOException();
            _signals++;
            try { await signal.WaitForExitAsync(token); }
            finally { if (!signal.HasExited) signal.Kill(); }
            return signal.ExitCode == 0;
        }

        internal async Task RunAsync(string entry, int port, int tlsPort, string fingerprint, NginxWindowsWorker stale,
            NginxWindowsWorker foreign, int workers, CancellationToken ct)
        {
            static NginxRouteMarker Marker(string value) => new(200,
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value))), null);
            var secure = Marker("control") with { CertificateHash = fingerprint };
            NginxRouteCheck[] checks =
            [
                new("before.invalid", port, "/marker", "127.0.0.1", false, Marker("before"), Marker("fallback")),
                new("after.invalid", port, "/marker", "127.0.0.1", false, Marker("fallback"), Marker("before")),
                new("control.invalid", port, "/marker", "127.0.0.1", true, Marker("control"), Marker("control")),
                new("secure.invalid", tlsPort, "/marker", "127.0.0.1", true, secure, secure)
            ];
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(ct);
            startup.CancelAfter(TimeSpan.FromSeconds(12));
            while (!await OwnsListenersAsync(default, checks, startup.Token)
                || !await NginxRouteChecks.VerifyAsync(checks, true, startup.Token)) await Task.Delay(100, startup.Token);

            using var independent = new NginxWindowsWorker(null, master, executable, workers);
            using var wrongSize = new NginxWindowsWorker(null, master, executable, workers == 1 ? 2 : workers - 1);
            TestAssert.Assert(independent.Owns(checks, ct) && independent.Generation == worker.Generation &&
                !wrongSize.Owns(checks, ct),
                "The process census must match the job and the configured worker count.");
            Console.WriteLine($"PASS pinned {workers} worker(s) with matching independent and Job identity, wrong count refused.");
            async Task<bool> Managed(int count, Func<bool> verified, Func<CancellationToken, Task<bool>> signal)
            {
                var generation = await NginxWindowsWorker.ReloadManagedAsync(master, executable, count, verified, signal, ct);
                if (generation == null) return false;
                TestAssert.Assert(generation == NginxWindowsWorker.ManagedGeneration(master, executable, count),
                    "Managed reload receipt must identify the active workers.");
                return true;
            }
            TestAssert.Assert(!await Managed(workers, () => false, DispatchAsync)
                && !await Managed(workers == 1 ? 2 : 1, () => true, DispatchAsync) && _signals == 0,
                "Managed reload must not signal with stale service identity or wrong worker count.");
            if (workers > 30)
            {
                TestAssert.Assert(!await Managed(workers, () => true, DispatchAsync)
                    && await worker.ReloadAsync(checks, DispatchAsync, ct) == SiteReload.Unknown
                    && await independent.ReloadAsync(checks, DispatchAsync, ct) == SiteReload.Unknown
                    && _signals == 0 && worker.Owns(checks, ct) && independent.Owns(checks, ct)
                    && await NginxRouteChecks.VerifyAsync(checks, true, ct),
                    "A generation without enough successor slots must remain observable without signaling.");
                Console.WriteLine($"PASS {workers} workers retained, no reload signal, original HTTP and HTTPS verified.");
                return;
            }
            var wrongLeaf = secure with { CertificateHash = new string('0', 64) };
            TestAssert.Assert(!await NginxRouteChecks.VerifyAsync([checks[0],
                checks[3] with { Before = wrongLeaf, After = wrongLeaf }], true, ct),
                "A mismatched TLS control certificate must fail verification.");
            TestAssert.Assert(stale.Owns(checks, ct) && !foreign.Owns(checks, ct),
                "A worker must belong to the dedicated job that owns the master.");
            var clock = TimeProvider.System;
            var host = new TestHostEnvironment(root);
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Provider"] = "memory" }).Build();
            using var store = new WebServerOperationStore(host, new HostOperationJournal(host, config),
                NullLogger<WebServerOperationStore>.Instance, new TestResidentBackgroundLeases());
            await store.StartAsync(ct);
            var user = Guid.NewGuid();
            var scope = new ObservationScope("fixture", user, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null,
                ObservationPolicy.Nginx, new(user, new(HostPlatformKind.Windows, "fixture", "fixture", root)));
            var launch = new NginxLaunch(NginxEvidenceKind.MasterProcess, "fixture", $"{master.Id}-{_started.Ticks}",
                executable, root, root, entry, ["-p", root, "-c", "conf/nginx.conf"]);
            var binary = new NginxDirectorySource([Path.GetDirectoryName(executable)!]);
            var instance = NginxLaunchResolver.Resolve(scope.HostId, [launch], binary.Identify, files.Identify,
                new HashSet<string>(), ct).Single();
            var inventory = new Observation<NginxInstance>(ObservationSummary.Create(clock.GetUtcNow(),
                [new("nginx.instances", ObservationSourceStatus.Succeeded, [])]), [instance]);
            var graph = await new NginxConfigurationReader(files, clock).ReadGraphAsync(instance.Stamp, entry, ct);
            var coverage = NginxFileCoverage.Build(inventory,
                new Dictionary<string, NginxGraph> { [instance.Stamp] = graph }, instance, ct)!;
            var presenter = new NginxSiteObservation(clock);
            var planner = new NginxChangePlanner(presenter, clock);
            var row = presenter.Project(scope, instance, graph, ct, true).Items.Single(r => r.Names[0].Value == "before.invalid");
            var intent = new SiteChangeIntent(SiteChangeKind.Update, row.Revision, row.SiteRef,
                Changes: [new(row.Names[0].FieldRef, SiteFieldKind.ServerName, Name: "after.invalid")]);
            var vault = new NginxRecoveryVault(Directory.CreateDirectory(Path.Combine(root, "vault")).FullName,
                scope.HostId, "fixture", DataProtectionProvider.Create(Directory.CreateDirectory(Path.Combine(root, "keys"))), clock);
            async Task<NativeSiteCheckpoint> Apply(NginxRouteCheck[] routes, bool delete = false)
            {
                var id = Guid.NewGuid();
                var grant = new NginxEditGrant("fixture", coverage, true, routes,
                    new Dictionary<string, NginxDirectoryBinding>(), _ => false, _ => delete);
                var plan = await planner.PlanAsync(scope, instance, files, grant, intent, null, ct);
                Task<NativeSiteCheckpoint> Commit() => store.ExecuteSiteAsync(id, "fixture",
                    presenter.InstanceRef(scope, instance), intent, plan.Preview.ReviewId,
                    token => planner.PlanAsync(scope, instance, files, grant, intent, plan.Preview.ReviewId, token),
                    new NginxLocalSiteExecution(id, files, vault, this, clock), ct);
                var receipt = await Commit();
                var disk = await new NginxConfigurationReader(files, clock).ReadGraphAsync(instance.Stamp, entry, ct);
                Console.WriteLine($"Graph {graph.Revision} -> {disk.Revision}");
                TestAssert.Assert(disk.Revision == (receipt.Stage == NativeSiteStage.Restored ? graph.Revision : plan.Graph.CandidateRevision),
                    "The actual graph does not match the recorded outcome.");
                Console.WriteLine($"Operation {id:N}: {receipt.Stage}, validation={receipt.ValidationPassed}, reload={receipt.ReloadConfirmed}, probe={receipt.ProbePassed}.");
                var signals = _signals;
                TestAssert.Assert(await Commit() == receipt && signals == _signals, "A repeated operation dispatched reload.");
                return receipt;
            }
            var bad = checks.ToArray();
            bad[1] = bad[1] with { After = Marker("incorrect") };
            // Check both controls first so the intentional failure cannot short-circuit them.
            TestAssert.Assert((await Apply([bad[3], bad[2], bad[0], bad[1]])).Stage == NativeSiteStage.Restored && _signals == 2
                && await NginxRouteChecks.VerifyAsync(checks, true, ct), "Failed probe must restore the original routes.");
            var attempted = false;
            TestAssert.Assert(!independent.Owns(checks, ct) && !stale.Owns(checks, ct)
                && await stale.ReloadAsync(checks, _ => { attempted = true; return Task.FromResult(true); }, ct) == SiteReload.Unknown
                && !attempted, "A stale worker handle cannot redispatch to a successor.");
            TestAssert.Assert((await Apply(checks)).Stage == NativeSiteStage.Verified && _signals == 3
                && await NginxRouteChecks.VerifyAsync(checks, false, ct), "Reloaded routes must match the review.");
            graph = await new NginxConfigurationReader(files, clock).ReadGraphAsync(instance.Stamp, entry, ct);
            coverage = NginxFileCoverage.Build(inventory,
                new Dictionary<string, NginxGraph> { [instance.Stamp] = graph }, instance, ct)!;
            var updated = presenter.Project(scope, instance, graph, ct, true).Items.Single(r => r.Names[0].Value == "after.invalid");
            intent = new SiteChangeIntent(SiteChangeKind.Delete, updated.Revision, updated.SiteRef);
            NginxRouteCheck[] removal =
            [
                new("after.invalid", port, "/marker", "127.0.0.1", false, Marker("before"), Marker("fallback")),
                checks[2], checks[3]
            ];
            TestAssert.Assert((await Apply(removal, true)).Stage == NativeSiteStage.Verified && _signals == 4
                && await NginxRouteChecks.VerifyAsync(removal, false, ct)
                && await File.ReadAllTextAsync(Path.Combine(root, "before", "marker"), ct) == "before",
                "Deleting the route must retain its directory and preserve the unrelated site.");
            using var remaining = X509Certificate2.CreateFromPem(
                await File.ReadAllTextAsync(Path.Combine(root, "tls", "leaf.pem"), ct));
            TestAssert.Assert(Convert.ToHexStringLower(remaining.GetCertHash(HashAlgorithmName.SHA256)) == fingerprint,
                "The control certificate changed.");
            Console.WriteLine("PASS HTTPS control site responded with the pinned leaf through every reload.");
            await store.StopAsync(default);
            if (workers == 1)
            {
                TestAssert.Assert(!await Managed(1, () => true, _ => Task.FromResult(true))
                    && worker.Owns(removal, ct), "A signal acknowledgement alone must not confirm a managed reload.");
                var dispatched = false;
                TestAssert.Assert(!await Managed(1, () => !dispatched, async token => dispatched = await DispatchAsync(token))
                    && dispatched, "Lost service identity after dispatch must prevent confirmation.");
                Console.WriteLine("PASS managed Nginx no turnover after successful dispatch and changed service after real reload both unconfirmed.");
            }
            TestAssert.Assert(await Managed(workers, () => true, DispatchAsync)
                && !worker.Owns(removal, ct) && await NginxRouteChecks.VerifyAsync(removal, false, ct),
                "Managed reload requires a complete successor generation and preserved routes.");
            Console.WriteLine($"PASS managed Nginx {workers} worker(s) replaced under original master with HTTP and TLS control intact.");
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int Size;
            public string? Reserved, Desktop, Title;
            public int X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
            public short Show, ReservedSize;
            public nint ReservedBytes, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo { public nint Process, Thread; public int ProcessId, ThreadId; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(string application, StringBuilder command, nint processAttributes,
            nint threadAttributes, bool inheritHandles, uint flags, nint environment, string directory,
            ref StartupInfo startup, out ProcessInfo info);
        [DllImport("kernel32.dll")] private static extern uint ResumeThread(SafeFileHandle thread);
        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(SafeFileHandle process, uint code);
    }
}
