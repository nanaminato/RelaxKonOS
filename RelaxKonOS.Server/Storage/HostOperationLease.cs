namespace RelaxKonOS.Server.Storage;

// Mutex ownership is thread-affine. Keep it on one short-lived dedicated thread while
// asynchronous code owns the lease. An abandoned mutex is also a successful acquisition.
internal sealed class HostOperationLease : IDisposable
{
    private readonly ManualResetEventSlim release = new();
    private readonly Thread owner;
    private readonly TaskCompletionSource<bool> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private HostOperationLease(string domain, Guid id, int waitMilliseconds)
    {
        owner = new Thread(() => Hold(domain, id, waitMilliseconds)) { IsBackground = true, Name = domain + " operation lease" };
        owner.Start();
    }

    internal bool Acquired => ready.Task.GetAwaiter().GetResult();

    private void Hold(string domain, Guid id, int waitMilliseconds)
    {
        try
        {
            using var mutex = new Mutex(false, @"Global\RelaxKonOS." + domain + "." + id.ToString("N"));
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

    internal static HostOperationLease? TryEnter(string domain, Guid id, int waitMilliseconds = 0)
    {
        var lease = new HostOperationLease(domain, id, waitMilliseconds);
        try { if (lease.Acquired) return lease; }
        catch { lease.Dispose(); throw; }
        lease.Dispose();
        return null;
    }
}
