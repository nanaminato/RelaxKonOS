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
