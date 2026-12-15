using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

// Dispatch and independent readback are separate boundaries. No path for deletion, pruning or retry.
internal interface IReviewedComposeHost
{
    Task<ComposeCompletion> DispatchAsync(DockerReadGrant grant, Guid operation, VerifiedComposeCandidate candidate,
        Func<CancellationToken, Task> beginDispatch, CancellationToken ct);
    IDockerInventoryReader OpenInventory(DockerReadGrant grant);
}

internal sealed class ReviewedComposeDeployment(ComposeDeploymentJournal journal, DockerComposeSources sources,
    IComposePreviewRenderer renderer, IReviewedComposeHost host, TimeProvider clock,
    Func<DockerReadGrant, CancellationToken, Task<bool>> canExecute)
{
    internal async Task<ComposeReceipt> ApplyAsync(DockerReadGrant grant, Guid id, ComposeDeployIntent intent, CancellationToken ct)
    {
        await AuthorizeAsync(grant, ct);
        if (id == Guid.Empty) throw new DockerReadException("docker.invalid_operation");
        var replay = await journal.FindAsync(grant, id, intent, ct);
        if (replay != null)
        {
            await AuthorizeAsync(grant, ct);
            return replay.Receipt;
        }

        var initial = await sources.RevalidateAsync(grant, intent, canExecute, renderer, ct);
        using var lease = TryEnter(id);
        if (lease == null)
        {
            var active = await journal.FindAsync(grant, id, intent, ct);
            await AuthorizeAsync(grant, ct);
            return active?.Receipt ?? throw new DockerReadException("docker.engine_busy");
        }
        var (entry, created) = await journal.ReserveAsync(grant, id, intent, initial, ct);
        if (!created)
        {
            await AuthorizeAsync(grant, ct);
            return entry.Receipt;
        }

        VerifiedComposeCandidate current;
        try
        {
            // Hold the durable Engine slot during the final check. The first candidate cannot be dispatched.
            current = await sources.RevalidateAsync(grant, intent, canExecute, renderer, ct);
            await AuthorizeAsync(grant, ct);
            if (current.Fingerprint != entry.Fingerprint || current.ExpiresAt <= clock.GetUtcNow())
                throw new DockerReadException("docker.source_conflict");
        }
        catch
        {
            await journal.AdvanceAsync(entry, ComposePhase.NotDispatched, CancellationToken.None);
            throw;
        }

        // Staging and final inventory checks remain Prepared. Only this durable transition permits up.
        async Task BeginDispatch(CancellationToken token)
        {
            ct.ThrowIfCancellationRequested();
            await AuthorizeAsync(grant, token);
            ct.ThrowIfCancellationRequested();
            if (entry.Phase != ComposePhase.Prepared || current.ExpiresAt <= clock.GetUtcNow())
                throw new DockerReadException("docker.source_conflict");
            entry = await journal.AdvanceAsync(entry, ComposePhase.Dispatching, CancellationToken.None);
        }

        var phase = ComposePhase.Unconfirmed;
        try
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var completion = await host.DispatchAsync(grant, id, current, BeginDispatch, budget.Token);
            if (entry.Phase != ComposePhase.Dispatching) throw new DockerReadException("docker.source_conflict");
            entry = await journal.RecordCompletionAsync(grant, entry, completion, CancellationToken.None);
            if (await ComposeReadback.VerifyAsync(host.OpenInventory, grant, entry, budget.Token)) phase = ComposePhase.Verified;
        }
        catch when (entry.Phase == ComposePhase.Prepared)
        {
            await journal.AdvanceAsync(entry, ComposePhase.NotDispatched, CancellationToken.None);
            throw;
        }
        catch (Exception ex) when (ex is IOException or DockerReadException or TimeoutException or
            OperationCanceledException or UnauthorizedAccessException)
        {
            // No compensating deployment. The native operation may have completed.
        }
        return (await journal.AdvanceAsync(entry, phase, CancellationToken.None)).Receipt;
    }

    internal async Task<ComposeReceipt?> GetAsync(DockerReadGrant grant, Guid id, CancellationToken ct)
    {
        await AuthorizeAsync(grant, ct);
        var entry = await journal.FindAsync(grant, id, null, ct);
        await AuthorizeAsync(grant, ct);
        return entry?.Receipt;
    }

    // Mutex ownership is thread-affine. Keep it on one short-lived dedicated thread while
    // asynchronous code owns the lease. An abandoned mutex is also a successful acquisition.
    private sealed class Lease : IDisposable
    {
        private readonly ManualResetEventSlim release = new();
        private readonly Thread owner;
        private readonly TaskCompletionSource<bool> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Lease(Guid id, int waitMilliseconds)
        {
            owner = new Thread(() => Hold(id, waitMilliseconds)) { IsBackground = true, Name = "Compose operation lease" };
            owner.Start();
        }

        internal bool Acquired => ready.Task.GetAwaiter().GetResult();

        private void Hold(Guid id, int waitMilliseconds)
        {
            try
            {
                using var mutex = new Mutex(false, @"Global\RelaxKonOS.Compose." + id.ToString("N"));
                bool acquired;
                try { acquired = mutex.WaitOne(waitMilliseconds); }
                catch (AbandonedMutexException) { acquired = true; }
                ready.SetResult(acquired);
                if (!acquired) return;
                try { release.Wait(); }
                finally { mutex.ReleaseMutex(); }
            }
            catch (Exception error) { ready.TrySetException(error); }
        }

        public void Dispose()
        {
            release.Set();
            owner.Join();
            release.Dispose();
        }
    }

    private static Lease? TryEnter(Guid id, int waitMilliseconds = 0)
    {
        var lease = new Lease(id, waitMilliseconds);
        try { if (lease.Acquired) return lease; }
        catch { lease.Dispose(); throw; }
        lease.Dispose();
        return null;
    }

    // A live dispatcher may only be observed. Recovery never resumes a native write.
    internal async Task<ComposeReceipt?> ReconcileAsync(DockerReadGrant grant, Guid id, CancellationToken ct)
    {
        await AuthorizeAsync(grant, ct);
        var entry = await journal.FindAsync(grant, id, null, ct);
        await AuthorizeAsync(grant, ct);
        if (entry == null || !entry.Pending) return entry?.Receipt;
        return await ReconcilePendingAsync(journal, host.OpenInventory, grant, entry, token => canExecute(grant, token), ct);
    }

    // Receipt recovery deliberately has no source reader, renderer or elevation dependency.
    internal static async Task<ComposeReceipt?> ReconcilePendingAsync(ComposeDeploymentJournal journal,
        Func<DockerReadGrant, IDockerInventoryReader> openInventory, DockerReadGrant grant, ComposeEntry prior,
        Func<CancellationToken, Task<bool>> current, CancellationToken ct)
    {
        var id = prior.Id;
        // The OS may still be releasing a dead worker's handles at the first recovery probe.
        // A timeout means the dispatcher may still be live. Never infer abandonment from elapsed time.
        using var lease = TryEnter(id, prior.HostRun == ComposeDeploymentJournal.HostRun ? 0 : 200);
        ct.ThrowIfCancellationRequested();
        if (lease == null) return prior.Receipt;
        var entry = await journal.FindAsync(grant, id, null, ct);
        if (!await current(ct)) throw new UnauthorizedAccessException();
        if (entry == null || !entry.Pending) return entry?.Receipt;
        if (entry.Phase == ComposePhase.Prepared)
            return (await journal.AdvanceAsync(entry, ComposePhase.NotDispatched, ct)).Receipt;
        var verified = await ComposeReadback.VerifyAsync(openInventory, grant, entry, ct);
        if (!await current(ct)) throw new UnauthorizedAccessException();
        var phase = verified ? ComposePhase.Verified : ComposePhase.Unconfirmed;
        return phase == entry.Phase ? entry.Receipt : (await journal.AdvanceAsync(entry, phase, ct)).Receipt;
    }

    private async Task AuthorizeAsync(DockerReadGrant grant, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!await canExecute(grant, ct)) throw new UnauthorizedAccessException();
        ct.ThrowIfCancellationRequested();
    }
}
