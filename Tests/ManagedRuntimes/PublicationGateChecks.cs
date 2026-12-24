using RelaxKonOS.Server.ProxyServer;

internal static class PublicationGateChecks
{
    internal static async Task<bool> CanEnterAsync(ProxyPublicationGate gate)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        try { await gate.WaitAsync(deadline.Token); }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { return false; }
        gate.Release();
        return true;
    }
}
