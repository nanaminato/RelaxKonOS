namespace RelaxKonOS.Server.Files;

/// <summary>Recheck long responses without querying the session repository for every buffer.</summary>
internal sealed class MediaLeaseResponse(MediaLeaseStore leases, string leaseId, IResult response) : IResult
{
    public async Task ExecuteAsync(HttpContext context)
    {
        var sending = response.ExecuteAsync(context);
        if (!sending.IsCompleted)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (!sending.IsCompleted)
            {
                var tick = timer.WaitForNextTickAsync().AsTask();
                if (await Task.WhenAny(sending, tick) == sending || !await tick) break;
                if (context.RequestAborted.IsCancellationRequested || !leases.TryGetActive(leaseId, out _))
                {
                    if (!sending.IsCompleted) context.Abort();
                    break;
                }
            }
        }
        try { await sending; }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
    }
}
