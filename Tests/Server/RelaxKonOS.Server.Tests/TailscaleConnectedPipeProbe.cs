using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Tailscale;
using RelaxKonOS.ServerModule.Tailscale.Contracts;

internal static class TailscaleConnectedPipeProbe
{
    private sealed class ProbeTransport(IPrivilegedOperationTransport inner) : IPrivilegedOperationTransport
    {
        public async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken ct = default)
        {
            var response = await inner.ExecuteAsync(request, ct);
            Console.WriteLine($"Pipe {request.Operation} success={response.Success} code={response.ProblemCode}");
            return response;
        }
    }

    internal static async Task<TailscaleNodeSample?> ReadAsync(IPrivilegedOperationTransport transport)
    {
        var reader = new HelperTailscaleNodeReader(new ProbeTransport(transport));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var first = await reader.ReadAsync(timeout.Token);
        first.OnDeserialized();
        // Independent read contracts. A successful control read cannot replace missing node evidence.
        async Task<T?> ObserveAsync<T>(Func<CancellationToken, Task<T>> observe) where T : class
        {
            try { return await observe(timeout.Token); }
            catch (TailscaleControlException error)
            {
                Console.WriteLine($"FAIL observation {error.StatusCode} {error.ProblemCode}");
                return null;
            }
        }
        var login = await ObserveAsync(reader.ReadLoginAsync);
        var control = await ObserveAsync(reader.ReadControlAsync);
        if (login == null || control == null) return null;
        var confirmed = await ObserveAsync(reader.ReadLoginAsync);
        if (login != confirmed || login.CanStart || login.BackendState != "Running"
            || login.Revision is not { Length: 64 } || login.PreferencesRevision is not { Length: 64 }
            || !control.Authenticated || !control.Connected || control.Revision is not { Length: 64 })
            throw new InvalidOperationException("Connected node did not yield a stable, non-startable login and control observation.");
        Console.WriteLine("PASS authenticated Helper: stable login revision, login blocked and control reports connected.");
        if (first is not { State: TailscaleNodeState.Connected, Status.Self.Id.Length: > 0, Instance.Length: > 0 })
            throw new InvalidOperationException($"Connected node required, observed {first.Service}/{first.State}.");
        var second = await reader.ReadAsync(timeout.Token);
        second.OnDeserialized();
        if (first.Instance != second.Instance || first.State != second.State ||
            first.Status.Self.Id != second.Status?.Self?.Id || first.Status.TailnetName != second.Status?.TailnetName)
            throw new InvalidOperationException("Tailscale identity changed during control observation.");
        Console.WriteLine("PASS stable connected node and network through authenticated Helper.");
        return second;
    }
}
