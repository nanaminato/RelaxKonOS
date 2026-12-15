namespace RelaxKonOS.Server.Docker;

// Dispatch and independent readback are separate boundaries. No path for deletion, pruning or retry.
internal interface IReviewedComposeHost
{
    Task DispatchAsync(DockerReadGrant grant, Guid operation, VerifiedComposeCandidate candidate, CancellationToken ct);
    Task<bool> VerifyAsync(DockerReadGrant grant, ComposeEntry expected, CancellationToken ct);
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

        // After this compare-and-set even a disconnected caller may only query the original operation.
        entry = await journal.AdvanceAsync(entry, ComposePhase.Dispatching, ct);
        var phase = ComposePhase.Unconfirmed;
        try
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await host.DispatchAsync(grant, id, current, budget.Token);
            if (await host.VerifyAsync(grant, entry, budget.Token)) phase = ComposePhase.Verified;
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

    // Run only after the previous dispatcher is known to have stopped. Never resume a write.
    internal async Task<ComposeReceipt?> ReconcileAsync(DockerReadGrant grant, Guid id, CancellationToken ct)
    {
        await AuthorizeAsync(grant, ct);
        var entry = await journal.FindAsync(grant, id, null, ct);
        await AuthorizeAsync(grant, ct);
        if (entry == null || !entry.Pending) return entry?.Receipt;
        if (entry.HostRun == ComposeDeploymentJournal.HostRun && entry.Phase != ComposePhase.Unconfirmed)
            return entry.Receipt;
        if (entry.Phase == ComposePhase.Prepared)
            return (await journal.AdvanceAsync(entry, ComposePhase.NotDispatched, ct)).Receipt;
        var verified = await host.VerifyAsync(grant, entry, ct);
        await AuthorizeAsync(grant, ct);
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
