using RelaxKonOS.Server.Git;
using RelaxKonOS.ServerModule.Abstractions;
using RelaxKonOS.ServerModule.Git.Contracts;

internal static class LocalEngineWriteChecks
{
    private sealed class Source : IModuleWorkLeaseSource, IModuleWorkLease
    {
        internal readonly CancellationTokenSource Stop = new();
        internal int Starts, Releases, Failures;
        internal bool Reject;
        public IModuleWorkLease Acquire()
        {
            if (Reject) throw new OperationCanceledException();
            Starts++;
            return this;
        }
        public CancellationToken Stopping => Stop.Token;
        public void RequireRecovery() => Failures++;
        public void Dispose() => Releases++;
    }

    internal static void DenyBuild()
    {
        var source = new Source();
        using var stop = source.Stop;
        try
        {
            using var unexpected = new GitBuildWorkLeaseSource(source).Acquire();
            throw new Exception("Active Docker change admitted a Git build.");
        }
        catch (GitBuildProblem e) when (e.Code == "git-build.busy" && e.Status == 409) { }
        TestAssert.Assert(source.Starts == 0, "Busy build acquired a residency lease");
    }

    internal static async Task WorkerAsync(string kind)
    {
        using var permit = kind switch
        {
            "build" => LocalEngineWrites.TryBuild(),
            "change" => LocalEngineWrites.TryChange(),
            _ => throw new ArgumentException(nameof(kind))
        };
        Console.WriteLine(permit == null ? "busy" : "owned");
        if (permit != null) await Task.Delay(TimeSpan.FromSeconds(30));
    }

    internal static async Task CrossProcessAsync()
    {
        static async Task ProbeAsync(string kind, bool busy)
        {
            using var worker = DockerProcessRecoveryChecks.StartWorker("--engine-write-worker", kind);
            try
            {
                var reply = await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
                TestAssert.Assert(reply == (busy ? "busy" : "owned"), $"Unexpected {kind} ownership: {reply}");
                if (busy)
                {
                    await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                    TestAssert.Assert(worker.ExitCode == 0, "Competing writer failed");
                }
                else if (kind == "build")
                    TestAssert.Assert(LocalEngineWrites.TryChange() == null, "Docker bypassed a build in another Core");
                else
                    DenyBuild();
            }
            finally { await DockerProcessRecoveryChecks.StopWorkerAsync(worker); }
        }

        using (var first = LocalEngineWrites.TryChange())
        using (var last = LocalEngineWrites.TryChange())
        {
            TestAssert.Assert(first != null && last != null, "Local writers did not share the host");
            first!.Dispose();
            await ProbeAsync("build", true);
            await ProbeAsync("change", true);
        }
        await ProbeAsync("build", false);
        await ProbeAsync("change", false);
        // StopWorkerAsync verified process exit. On Windows the process can
        // signal before the owner thread's mutex becomes abandoned. Keep
        // production nonblocking and allow only this post-exit probe to retry.
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var takeover = LocalEngineWrites.TryBuild();
        var retries = 0;
        while (OperatingSystem.IsWindows() && takeover is null && elapsed.Elapsed < TimeSpan.FromSeconds(2))
        {
            await Task.Delay(10);
            ++retries;
            takeover = LocalEngineWrites.TryBuild();
        }
        using var afterCrash = takeover;
        TestAssert.Assert(afterCrash != null, "Dead worker retained ownership");
        Console.WriteLine($"PASS post-exit build admission after {retries} retries, {elapsed.ElapsedMilliseconds} ms");
        await ProbeAsync("change", true);
        Console.WriteLine("PASS separate processes refuse conflicting writes, last Docker owner drains, killed workers release ownership");
    }

    internal static async Task RunAsync()
    {
        var source = new Source();
        using var stop = source.Stop;
        var git = new GitBuildWorkLeaseSource(source);
        using (var first = LocalEngineWrites.TryChange())
        using (var second = LocalEngineWrites.TryChange())
        {
            TestAssert.Assert(first != null && second != null, "Independent Docker writes serialized");
            DenyBuild();
            first!.Dispose();
            first.Dispose();
            DenyBuild();
        }
        source.Reject = true;
        try { using var unexpected = git.Acquire(); throw new Exception("Admission failure swallowed"); }
        catch (OperationCanceledException) { }
        source.Reject = false;
        using (var build = git.Acquire())
        {
            stop.Cancel();
            TestAssert.Assert(build.Stopping.IsCancellationRequested, "Module stop was lost");
            await Task.Yield();
            TestAssert.Assert(LocalEngineWrites.TryChange() == null, "Cancellation released active build");
            build.RequireRecovery();
            TestAssert.Assert(source.Failures == 1 && source.Releases == 0, "Recovery did not reach the resident owner");
        }
        using var resumed = LocalEngineWrites.TryChange();
        TestAssert.Assert(resumed != null && source.Releases == 1 && source.Starts == 1, "Admission did not drain");
        Console.WriteLine("PASS Git busy before residency, overlapping Docker writers, failed admission, cancellation and cleanup");
    }
}
