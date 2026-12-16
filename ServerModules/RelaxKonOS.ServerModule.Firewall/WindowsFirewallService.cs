using System.Text.Json;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.ServerModule.Firewall.Contracts;

namespace RelaxKonOS.ServerModule.Firewall;

/// <summary>All Windows host changes go through the authenticated privileged Helper.</summary>
internal sealed class WindowsFirewallService(IFirewallHostOperations transport) : IHostFirewallService, IWindowsFirewallObservation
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
            if ((snapshot.ReadFilters & ~WindowsFilterSources.All) != 0 ||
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

    public async Task<FirewallStatusDto> GetStatusAsync(CancellationToken ct)
    {
        var result = await transport.ExecuteAsync(new FirewallHostRequest(FirewallHostOperation.WindowsStatus), ct);
        return result.Success ? Read<FirewallStatusDto>(result)
            : new FirewallStatusDto(false, false, "windows-defender", null, null, null, Problem(result));
    }

    public async Task<IReadOnlyList<FirewallRuleDto>> ListRulesAsync(CancellationToken ct)
    {
        var result = await transport.ExecuteAsync(new FirewallHostRequest(FirewallHostOperation.WindowsRules), ct);
        if (!result.Success) throw new FirewallRulesUnavailableException(Problem(result));
        return Read<FirewallRuleDto[]>(result);
    }

    public Task<FirewallOperationResult> SetEnabledAsync(bool enabled, CancellationToken ct) =>
        Run(new(FirewallHostOperation.WindowsSetEnabled, FirewallEnabled: enabled), ct);

    public Task<FirewallOperationResult> SetDefaultsAsync(string incomingPolicy, string outgoingPolicy, CancellationToken ct) =>
        Policy(incomingPolicy, out var incoming) && Policy(outgoingPolicy, out var outgoing)
            ? Run(new(FirewallHostOperation.WindowsSetDefaults, FirewallIncomingPolicy: incoming, FirewallOutgoingPolicy: outgoing), ct)
            : Task.FromResult(new FirewallOperationResult(false, "firewall.invalid_default_policy"));

    public Task<FirewallOperationResult> CreateRuleAsync(CreateFirewallRuleRequest request, CancellationToken ct) =>
        Rule(FirewallHostOperation.WindowsCreateRule, null, request.Action, request.Direction, request.Protocol, request.Source, request.Destination, request.Port, ct);
    public Task<FirewallOperationResult> UpdateRuleAsync(int number, UpdateFirewallRuleRequest request, CancellationToken ct) =>
        Rule(FirewallHostOperation.WindowsReplaceRule, number, request.Action, request.Direction, request.Protocol, request.Source, request.Destination, request.Port, ct);
    public Task<FirewallOperationResult> DeleteRuleAsync(int number, CancellationToken ct) => number is > 0 and <= 10_000
        ? Run(new(FirewallHostOperation.WindowsDeleteRule, FirewallRuleNumber: number), ct)
        : Task.FromResult(new FirewallOperationResult(false, "firewall.invalid_rule_number"));

    private Task<FirewallOperationResult> Rule(FirewallHostOperation operation, int? number, string action, string direction, string protocol, string source, string destination, string port, CancellationToken ct)
    {
        if (!Enum.TryParse<FirewallRuleAction>(action, true, out var a)
            || !Enum.TryParse<FirewallRuleDirection>(direction, true, out var d)
            || !Enum.TryParse<FirewallRuleProtocol>(protocol, true, out var p) || number is <= 0 or > 10_000)
            return Task.FromResult(new FirewallOperationResult(false, "firewall.invalid_rule"));
        var request = new FirewallHostRequest(operation, FirewallRuleAction: a, FirewallRuleDirection: d, FirewallRuleProtocol: p,
            FirewallSource: Normalize(source), FirewallDestination: Normalize(destination), FirewallPort: Normalize(port), FirewallRuleNumber: number);
        return request.FirewallRuleAction is FirewallRuleAction.Allow or FirewallRuleAction.Deny
            && request.FirewallRuleDirection is FirewallRuleDirection.In or FirewallRuleDirection.Out
            && request.FirewallRuleProtocol is FirewallRuleProtocol.Tcp or FirewallRuleProtocol.Udp or FirewallRuleProtocol.Any
            && WindowsFirewallValidation.IsAddress(request.FirewallSource) && WindowsFirewallValidation.IsAddress(request.FirewallDestination)
            && WindowsFirewallValidation.IsPort(request.FirewallPort)
            && (request.FirewallRuleProtocol != FirewallRuleProtocol.Any || request.FirewallPort == "any") ? Run(request, ct)
            : Task.FromResult(new FirewallOperationResult(false, "firewall.invalid_rule"));
    }
    private static string Normalize(string value) => string.IsNullOrWhiteSpace(value) ? "any" : value.Trim().ToLowerInvariant();
    private static bool Policy(string value, out FirewallDefaultPolicy policy) => Enum.TryParse(value, true, out policy) && WindowsFirewallValidation.IsPolicy(policy);
    private async Task<FirewallOperationResult> Run(FirewallHostRequest request, CancellationToken ct)
    {
        var result = await transport.ExecuteAsync(request, ct);
        return new(result.Success, result.Success ? "" : Problem(result));
    }
    private static T Read<T>(FirewallHostResult result) => JsonSerializer.Deserialize<T>(Convert.FromBase64String(result.OutputBase64 ?? ""))
        ?? throw new FirewallRulesUnavailableException("firewall.operation_failed");
    private static string Problem(FirewallHostResult result) => result.ProblemCode switch
    {
        PrivilegedProblemCode.HelperUnavailable or PrivilegedProblemCode.AccessDenied => "firewall.privileged_proxy_required",
        PrivilegedProblemCode.InvalidRequest => "firewall.invalid_rule",
        _ => "firewall.operation_failed",
    };
}
