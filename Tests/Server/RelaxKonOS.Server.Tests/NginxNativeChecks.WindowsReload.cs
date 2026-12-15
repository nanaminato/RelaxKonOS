using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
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
            var sites = new[] { "fallback", "before", "control" };
            var text = new StringBuilder("worker_processes 1;\nevents {}\nhttp {\n");
            foreach (var name in sites)
            {
                var directory = root.CreateSubdirectory(name);
                await File.WriteAllTextAsync(Path.Combine(directory.FullName, "marker"), name);
                text.AppendLine($"server {{ listen 127.0.0.1:{port}; server_name {name}.invalid; root {name}; }}");
            }
            await File.WriteAllTextAsync(entry, text.AppendLine("}").ToString());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(70));
            var ct = timeout.Token;
            portLease.Stop();
            if (!await validator.ValidateAsync(null, ct)) throw new Exception("Invalid isolated startup entry.");
            using var job = WindowsComponentJob.Create();
            using var master = LivePlatform.Start(root.FullName, executable, job);
            try
            {
                var source = new NginxDirectorySource([config]);
                var platform = new LivePlatform(root.FullName, executable, job, master, source, validator);
                await platform.RunAsync(entry, port, ct);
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
    private sealed class LivePlatform(string root, string executable, SafeFileHandle job, Process master,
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

        private int[] Workers()
        {
            var data = new byte[8 + 32 * IntPtr.Size];
            if (!QueryInformationJobObject(job, 3, data, data.Length, out _)) throw new IOException("Job evidence unavailable.");
            var count = BitConverter.ToInt32(data, 4);
            if (count is < 1 or > 32 || BitConverter.ToInt32(data) != count) throw new IOException("Incomplete job.");
            var members = Enumerable.Range(0, count).Select(i => BitConverter.ToInt32(data, 8 + i * IntPtr.Size)).ToArray();
            if (!members.Contains(master.Id) || master.HasExited) throw new IOException("Master exited.");
            var workers = new List<int>();
            foreach (var id in members.Where(id => id != master.Id))
            {
                try
                {
                    using var child = Process.GetProcessById(id);
                    if (child.StartTime.ToUniversalTime() >= _started
                        && string.Equals(child.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase)
                        && !child.HasExited) workers.Add(id);
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException
                    or System.ComponentModel.Win32Exception) { return []; }
            }
            return workers.ToArray();
        }

        public Task<bool> ValidateIsolatedAsync(NginxRecoveryImage snapshot, NginxPlannedChange plan, CancellationToken ct) =>
            validator.ValidateAsync(plan.Patch.Candidate, ct);

        public Task<SiteExchange> ExchangeIfUnchangedAsync(NginxRecoveryImage snapshot, NginxFileImage expected,
            ReadOnlyMemory<byte> replacement, bool restore, CancellationToken ct) =>
            files.ExchangeWindowsAsync(snapshot, expected, replacement, restore, ct);

        public Task<bool> ValidateEntryAsync(Guid id, bool original, CancellationToken ct) =>
            validator.ValidateAsync(null, ct);

        public Task<bool> OwnsListenersAsync(Guid id, IReadOnlyList<NginxRouteCheck> checks, CancellationToken ct)
        {
            if (Workers() is not [var pid]) return Task.FromResult(false);
            using var worker = Process.GetProcessById(pid);
            var started = worker.StartTime.ToUniversalTime();
            return Task.FromResult(started >= _started && NginxWindowsListeners.Owns(worker, started, executable, checks, ct)
                && Workers() is [var after] && pid == after && !worker.HasExited);
        }

        public async Task<SiteReload> ReloadAsync(Guid id, bool original, CancellationToken ct)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            var token = deadline.Token;
            using var pid = File.OpenRead(Path.Combine(root, "logs", "nginx.pid"));
            using var reader = new StreamReader(pid);
            if (!int.TryParse(await reader.ReadToEndAsync(token), out var recorded) || recorded != master.Id
                || Workers() is not [var previous]) return SiteReload.Unknown;
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root };
            foreach (var argument in new[] { "-p", root.Replace('\\', '/') + "/", "-c", "conf/nginx.conf", "-s", "reload" })
                start.ArgumentList.Add(argument);
            using var signal = Process.Start(start) ?? throw new IOException();
            _signals++;
            try { await signal.WaitForExitAsync(token); }
            finally { if (!signal.HasExited) signal.Kill(); }
            if (signal.ExitCode != 0) return SiteReload.Unknown;
            while (!token.IsCancellationRequested)
            {
                if (Workers() is [var next] && next != previous)
                {
                    Console.WriteLine($"Worker replaced for {id:N}, compensation={original}.");
                    return SiteReload.Confirmed;
                }
                await Task.Delay(75, token);
            }
            return SiteReload.Unknown;
        }

        internal async Task RunAsync(string entry, int port, CancellationToken ct)
        {
            static NginxRouteMarker Marker(string value) => new(200,
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value))), null);
            NginxRouteCheck[] checks =
            [
                new("before.invalid", port, "/marker", false, false, Marker("before"), Marker("fallback")),
                new("after.invalid", port, "/marker", false, false, Marker("fallback"), Marker("before")),
                new("control.invalid", port, "/marker", false, true, Marker("control"), Marker("control"))
            ];
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(ct);
            startup.CancelAfter(TimeSpan.FromSeconds(12));
            while (Workers().Length != 1 || !await OwnsListenersAsync(default, checks, startup.Token)
                || !await NginxRouteChecks.VerifyAsync(checks, true, startup.Token)) await Task.Delay(100, startup.Token);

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
            TestAssert.Assert((await Apply(bad)).Stage == NativeSiteStage.Restored && _signals == 2
                && await NginxRouteChecks.VerifyAsync(checks, true, ct), "Failed probe must restore the original routes.");
            TestAssert.Assert((await Apply(checks)).Stage == NativeSiteStage.Verified && _signals == 3
                && await NginxRouteChecks.VerifyAsync(checks, false, ct), "Reloaded routes must match the review.");
            graph = await new NginxConfigurationReader(files, clock).ReadGraphAsync(instance.Stamp, entry, ct);
            coverage = NginxFileCoverage.Build(inventory,
                new Dictionary<string, NginxGraph> { [instance.Stamp] = graph }, instance, ct)!;
            var updated = presenter.Project(scope, instance, graph, ct, true).Items.Single(r => r.Names[0].Value == "after.invalid");
            intent = new SiteChangeIntent(SiteChangeKind.Delete, updated.Revision, updated.SiteRef);
            NginxRouteCheck[] removal =
            [
                new("after.invalid", port, "/marker", false, false, Marker("before"), Marker("fallback")),
                checks[2]
            ];
            TestAssert.Assert((await Apply(removal, true)).Stage == NativeSiteStage.Verified && _signals == 4
                && await NginxRouteChecks.VerifyAsync(removal, false, ct)
                && await File.ReadAllTextAsync(Path.Combine(root, "before", "marker"), ct) == "before",
                "Deleting the route must retain its directory and preserve the unrelated site.");
            await store.StopAsync(default);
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
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool QueryInformationJobObject(SafeFileHandle job, int kind, [Out] byte[] data, int size, out int written);
    }
}
