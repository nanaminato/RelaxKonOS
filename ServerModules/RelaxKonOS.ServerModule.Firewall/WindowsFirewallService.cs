using System.Text.Json;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.ServerModule.Firewall.Contracts;

namespace RelaxKonOS.ServerModule.Firewall;

/// <summary>Validate the native snapshot received from the privileged Helper.</summary>
internal sealed class WindowsFirewallService(IFirewallHostOperations transport) : IWindowsFirewallObservation
{
    public async Task<WindowsFirewallSnapshot> ObserveWindowsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = await transport.ExecuteAsync(new(FirewallHostOperation.WindowsObserveRules), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!result.Success) throw new FirewallRulesUnavailableException(Problem(result));
        try
        {
            if (result.OutputBase64 is not { Length: > 0 and <= 11184812 }) throw new JsonException();
            var snapshot = JsonSerializer.Deserialize<WindowsFirewallSnapshot>(
                Convert.FromBase64String(result.OutputBase64), new JsonSerializerOptions
                {
                    RespectRequiredConstructorParameters = true,
                    AllowDuplicateProperties = false,
                    UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
                }) ?? throw new JsonException();
            if (((snapshot.ReadFilters | snapshot.DeniedFilters) & ~WindowsFilterSources.All) != 0 ||
                (snapshot.ReadFilters & snapshot.DeniedFilters) != 0 ||
                snapshot.Rules is not { Length: <= 16384 } || snapshot.Profiles is { Length: > 16384 } ||
                snapshot.Profiles?.Any(p => p == null || string.IsNullOrWhiteSpace(p.Id)) == true ||
                snapshot.Rules.Any(r => r == null || string.IsNullOrWhiteSpace(r.Id) ||
                    r.Application != null && !snapshot.ReadFilters.HasFlag(WindowsFilterSources.Application) ||
                    r.Service != null && !snapshot.ReadFilters.HasFlag(WindowsFilterSources.Service) ||
                    r.Ports != null && !snapshot.ReadFilters.HasFlag(WindowsFilterSources.Port) ||
                    r.Addresses != null && !snapshot.ReadFilters.HasFlag(WindowsFilterSources.Address) ||
                    r.Interfaces != null && !snapshot.ReadFilters.HasFlag(WindowsFilterSources.Interface) ||
                    r.InterfaceType != null && !snapshot.ReadFilters.HasFlag(WindowsFilterSources.InterfaceType)) ||
                snapshot.Rules.GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
                    .Any(g => g.Any(r => r.DuplicateId != (g.Count() > 1) ||
                        r.DuplicateId && (r.Application != null || r.Service != null || r.Ports != null ||
                            r.Addresses != null || r.Interfaces != null || r.InterfaceType != null)))) throw new JsonException();
            return snapshot;
        }
        catch (Exception error) when (error is JsonException or FormatException)
        {
            throw new FirewallRulesUnavailableException("firewall.invalid_observation");
        }
    }

    private static string Problem(FirewallHostResult result) => result.ProblemCode switch
    {
        PrivilegedProblemCode.HelperUnavailable or PrivilegedProblemCode.AccessDenied => "firewall.privileged_proxy_required",
        PrivilegedProblemCode.InvalidRequest => "firewall.invalid_rule",
        _ => "firewall.operation_failed",
    };
}
