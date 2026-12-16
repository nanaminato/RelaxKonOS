namespace RelaxKonOS.Server.Git;

/// <summary>Host lifetime. Waiters and holders retain their gates, never module instances.</summary>
internal static class GitWriteCoordinator
{
    private sealed class Gate
    {
        internal readonly SemaphoreSlim Semaphore = new(1, 1);
        internal int References;
    }

    private static readonly Dictionary<string, Gate> Gates = new(StringComparer.Ordinal);

    private static void Drop(string key, Gate gate)
    {
        lock (Gates)
        {
            if (--gate.References != 0) return;
            Gates.Remove(key);
            gate.Semaphore.Dispose();
        }
    }

    private sealed class Lease(List<(string Key, Gate Gate)> held) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            for (var i = held.Count - 1; i >= 0; --i)
            {
                var (key, gate) = held[i];
                gate.Semaphore.Release();
                Drop(key, gate);
            }
        }
    }

    internal static async Task<IDisposable?> AcquireAsync(string common, string root, string admin, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var held = new List<(string, Gate)>(3);
        var lease = new Lease(held);
        try
        {
            // Common refs first. Order remaining keys identically even for overlapping layouts.
            foreach (var key in new[] { "common:" + common, "tree:" + root, "tree:" + admin }
                         .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                Gate gate;
                lock (Gates)
                {
                    if (!Gates.TryGetValue(key, out gate!)) Gates.Add(key, gate = new Gate());
                    ++gate.References;
                }
                try { await gate.Semaphore.WaitAsync(deadline.Token); }
                catch { Drop(key, gate); throw; }
                held.Add((key, gate));
            }
            return lease;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            lease.Dispose();
            return null;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }
}
