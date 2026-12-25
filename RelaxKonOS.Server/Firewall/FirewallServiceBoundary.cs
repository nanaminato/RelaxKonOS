using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.ServerModule.Firewall.Contracts;

namespace RelaxKonOS.Server.Firewall;

/// <summary>Materialized shared DTOs and fresh Host exceptions cross the collectible execution boundary.</summary>
internal sealed class FirewallServiceBoundary(IFirewallExecutionModule service) : IUfwObservation, IWindowsFirewallObservation
{
    private IFirewallExecutionModule? _service = service;
    internal void Release() => _service = null;
    public Task<UfwSnapshot> ObserveUfwAsync(CancellationToken ct) =>
        Call(firewall => firewall.ObserveUfwAsync(ct), ct);
    public Task<WindowsFirewallSnapshot> ObserveWindowsAsync(CancellationToken ct) =>
        Call(firewall => firewall.ObserveWindowsAsync(ct), ct);
    private async Task<T> Call<T>(Func<IFirewallExecutionModule, Task<T>> action, CancellationToken ct)
    {
        try { return await action(_service ?? throw new ObjectDisposedException(nameof(FirewallServiceBoundary))).ConfigureAwait(false); }
        catch (FirewallRulesUnavailableException failure)
        { throw new FirewallRulesUnavailableException(SafeProblem(failure.ProblemCode)); }
        catch (OperationCanceledException)
        { throw new OperationCanceledException(ct); }
        catch (Exception)
        { throw new FirewallExecutionException("firewall.operation_failed"); }
    }
    private static string SafeProblem(string problem) => problem is { Length: > 0 and <= 128 }
        && problem.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-')
            ? problem : "firewall.operation_failed";
}
