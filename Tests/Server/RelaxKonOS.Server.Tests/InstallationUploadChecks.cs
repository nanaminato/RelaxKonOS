using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Server.Installations;
using static TestAssert;

internal static class InstallationUploadChecks
{
    private const InstallationServiceId Service = InstallationServiceId.Frp;
    private const string Owner = "fixture";
    private static readonly byte[] Contents = new byte[200000];

    private static InstallationFileReferenceStore Store(string root, TimeProvider? clock = null) =>
        new(new TestHostEnvironment(root), NullLogger<InstallationFileReferenceStore>.Instance, clock);

    private static string Packages(string root) => Path.Combine(root, "data", "installation-packages");

    private static Task<InstallationFileReferenceDto> Upload(InstallationFileReferenceStore store, Stream? input = null,
        CancellationToken token = default) => store.StageUploadAsync(Service, Owner, "fixture.gz",
            input ?? new MemoryStream(Contents), Contents.Length, token);

    // The second read follows a completed write to the real staging handle.
    private sealed class Interrupted(Action pause) : MemoryStream(Contents)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position > 0) pause();
            return base.ReadAsync(buffer, ct);
        }
    }

    internal static async Task ChildAsync(string root, string phase)
    {
        using var store = Store(root);
        await store.StartAsync(default);
        void Ready()
        {
            Assert(InstallationUploadProbe.Held(Packages(root)), "No private upload handle at " + phase);
            Console.WriteLine("READY " + phase);
            Console.Out.Flush();
            Console.ReadLine();
            throw new InvalidOperationException("Parent released process without interrupting it.");
        }
        var reference = await Upload(store, phase == "writing" ? new Interrupted(Ready) : null);
        using var source = phase == "consumed" ? store.Open(Service, Owner, reference.Id) : null;
        if (source != null) Assert(source.Stream.ReadByte() == 0, "Source did not deliver bytes.");
        Ready();
    }

    private sealed class Clock : TimeProvider
    {
        internal long Minutes;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMinutes(Interlocked.Read(ref Minutes));
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert(dueTime == TimeSpan.FromMinutes(1) && period == dueTime, "Wrong purge interval.");
            return base.CreateTimer(callback, state, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(50));
        }
    }

    internal static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("rk-install-uploads-");
        try
        {
            var path = Directory.CreateDirectory(Packages(root.FullName)).FullName;
            var sentinel = Path.Combine(path, Guid.NewGuid().ToString("N") + ".package");
            File.WriteAllText(sentinel, "unrelated");
            void VerifyClean()
            {
                Assert(SpinWait.SpinUntil(() => Directory.GetFiles(path) is [var only] && only == sentinel, TimeSpan.FromSeconds(5)) && File.ReadAllText(sentinel) == "unrelated" &&
                    !InstallationUploadProbe.Held(path), "Upload leaked or damaged unrelated state.");
            }
            foreach (var phase in new[] { "writing", "pending", "consumed" })
            {
                var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true };
                foreach (var value in new[] { typeof(InstallationUploadChecks).Assembly.Location,
                    "--installation-upload-child", root.FullName, phase }) info.ArgumentList.Add(value);
                using var child = Process.Start(info)!;
                try
                {
                    var ready = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
                    Assert(ready == "READY " + phase, "Child did not reach " + phase);
                    Assert(Directory.GetFiles(path).Length == (OperatingSystem.IsWindows() ? 2 : 1),
                        "Unexpected visible archive count.");
                }
                finally
                {
                    if (!child.HasExited) child.Kill();
                    await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                }
                Assert(child.ExitCode != 0, "Expected abrupt child exit.");
                VerifyClean();
                Console.WriteLine($"PASS forced upload child termination at {phase} left no package and preserved unrelated file.");
            }

            var clock = new Clock();
            using var store = Store(root.FullName, clock);
            await store.StartAsync(default);
            using var cancel = new CancellationTokenSource();
            try
            {
                await Upload(store, new Interrupted(cancel.Cancel), cancel.Token);
                throw new Exception("Cancelled upload accepted.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            VerifyClean();
            var pending = await Upload(store);
            Assert(InstallationUploadProbe.Held(path), "Missing staged upload.");
            Interlocked.Exchange(ref clock.Minutes, 20);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (InstallationUploadProbe.Held(path)) await Task.Delay(20, timeout.Token);
            VerifyClean();
            try { store.Open(Service, Owner, pending.Id); throw new Exception("Expired archive accepted."); }
            catch (InstallationException e) when (e.ProblemCode == InstallationProblemCodes.FileReferenceUnavailable) { }
            var references = new List<InstallationFileReferenceDto>();
            for (var i = 0; i < InstallationFileReferenceStore.MaximumConcurrentUploads; i++)
                references.Add(await Upload(store));
            using (var active = store.Open(Service, Owner, references[0].Id))
            {
                async Task AssertFull()
                {
                    using var body = new MemoryStream(Contents);
                    try { await Upload(store, body); throw new Exception("Upload cap bypassed."); }
                    catch (InstallationException e) when (e.ProblemCode == InstallationProblemCodes.StoreUnavailable) { }
                    Assert(body.Position == 0, "Read body despite upload limit.");
                }
                await AssertFull();
                active.Dispose();
                active.Dispose();
                references[0] = await Upload(store);
                await AssertFull();
            }
            foreach (var reference in references) store.Discard(Service, Owner, reference.Id);
            VerifyClean();
            Console.WriteLine("PASS upload limit includes claimed sources, rejects before reads and releases each slot once.");
            var claimed = await Upload(store);
            using (var source = store.Open(Service, Owner, claimed.Id))
            {
                await Upload(store);
                await store.StopAsync(default);
                Assert(source.Stream.ReadByte() == 0 && InstallationUploadProbe.Held(path),
                    "Shutdown interrupted a transferred source.");
            }
            VerifyClean();
            Console.WriteLine("PASS partial cancellation, idle timer expiry at 20 simulated minutes, pending shutdown cleanup and claimed source lifetime.");
        }
        finally { root.Delete(true); }
    }
}
