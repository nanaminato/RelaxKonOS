using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.ServerModule.Firewall.Contracts;

namespace RelaxKonOS.Server.Firewall;

// The Host supplies both the platform and the live connection generation. Neither comes from a rule request.
internal sealed record FirewallReadGrant(ObservationScope Scope, Guid Generation, HostPlatformKind Platform);

internal sealed class FirewallRuleObservation(IUfwObservation linux, IWindowsFirewallObservation windows,
    TimeProvider clock, Func<FirewallReadGrant, CancellationToken, Task<bool>> current)
{
    private static readonly byte[] Secret = RandomNumberGenerator.GetBytes(32);
    private static string Hash(params object?[] fields) =>
        Convert.ToHexString(HMACSHA256.HashData(Secret, JsonSerializer.SerializeToUtf8Bytes(fields)));

    private static string Binding(FirewallReadGrant grant)
    {
        var scope = grant.Scope;
        return Hash(scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId, scope.SessionId,
            scope.AppId, grant.Generation, grant.Platform);
    }

    internal static string WindowsLocalRef(FirewallReadGrant grant, string id) =>
        Hash(Binding(grant), (ushort)1, "PersistentStore", id);

    internal async Task<FirewallRuleSet> ReadAsync(FirewallReadGrant grant, CancellationToken ct) =>
        (await ObserveAsync(grant, ct)).Rules;

    internal async Task<(FirewallRuleSet Rules, FirewallPolicyState Policy)> ObserveAsync(
        FirewallReadGrant grant, CancellationToken ct)
    {
        var policy = new FirewallPolicyState(null, null, null, null);
        var scope = grant.Scope;
        ct.ThrowIfCancellationRequested();
        if (scope.Policy != ObservationPolicy.Firewall || scope.SubjectId == Guid.Empty ||
            scope.WorkspaceId == Guid.Empty || scope.DeviceId == Guid.Empty || string.IsNullOrWhiteSpace(scope.HostId) ||
            grant.Generation == Guid.Empty) throw new UnauthorizedAccessException();
        await Check();
        var binding = Binding(grant);
        FirewallRuleSet result;
        try
        {
            switch (grant.Platform)
            {
                case HostPlatformKind.Linux:
                    var ufw = await linux.ObserveUfwAsync(ct);
                    result = Ufw(binding, ufw);
                    if (ufw.Coverage is UfwCoverage.Complete or UfwCoverage.Partial)
                        policy = new(true, ufw.Incoming, ufw.Outgoing, null);
                    else if (ufw.Coverage == UfwCoverage.Inactive)
                        policy = new(false, null, null, null);
                    break;
                case HostPlatformKind.Windows:
                    var first = await windows.ObserveWindowsAsync(ct);
                    await Check();
                    var next = await windows.ObserveWindowsAsync(ct);
                    if (Hash(first) != Hash(next)) result = Gap("changed");
                    else
                    {
                        result = Windows(binding, next);
                        policy = new(null, null, null, next.Profiles);
                    }
                    break;
                default:
                    result = Gap("unsupported", true);
                    break;
            }
        }
        catch (Exception e) when (e is FirewallExecutionException or FirewallRulesUnavailableException or IOException or TimeoutException)
        {
            result = Gap("read_failed");
        }
        await Check();
        result.OnDeserialized();
        return (result, policy);

        async Task Check()
        {
            ct.ThrowIfCancellationRequested();
            if (!await current(grant, ct)) throw new UnauthorizedAccessException();
            ct.ThrowIfCancellationRequested();
        }
    }

    private static readonly ActionDecision ReadOnly = new("create", ActionAvailability.Denied, "read_only");

    internal static FirewallRuleSet ForController(FirewallRuleSet set)
    {
        if (set.RuleSetRevision == null) return set;
        static ActionDecision Review(string action) => new(action, ActionAvailability.RequiresConfirmation, "review_required");
        var rows = set.Rules.Items.Select(row => row.Revision != null && row.Origin is "native" or "local" &&
            row.Value.EditableSpec() != null ? row with { Actions = [Review("update"), Review("remove")] } : row).ToArray();
        var result = set with { Create = Review("create"), Rules = set.Rules with { Items = rows } };
        result.OnDeserialized();
        return result;
    }

    private FirewallRuleSet Gap(string code, bool unsupported = false) => new(null, ReadOnly,
        new(ObservationSummary.Create(clock.GetUtcNow(), [new("firewall.rules", unsupported
            ? ObservationSourceStatus.Unsupported : ObservationSourceStatus.Failed,
            [new("firewall.rules", code, !unsupported)])]), []));

    private static ObservationSource Source(string id, bool complete, string problem) =>
        new(id, ObservationSourceStatus.Succeeded, complete ? [] : [new(id, problem, true)]);

    private FirewallRuleSet Ufw(string binding, UfwSnapshot data)
    {
        if (data.Coverage == UfwCoverage.Inactive) return Gap("inactive");
        if (data.Coverage == UfwCoverage.Changed) return Gap("changed");
        if (data.Coverage is not (UfwCoverage.Complete or UfwCoverage.Partial)) return Gap("read_failed");
        var summary = ObservationSummary.Create(clock.GetUtcNow(), [
            Source("firewall.ufw", data.Coverage == UfwCoverage.Complete && data.Evidence != null, "incomplete_rules"),
            Source("firewall.policy", data.Incoming != null && data.Outgoing != null, "missing_defaults")]);
        var revision = summary.Outcome == ObservationOutcome.Complete ? Hash(binding, data) : null;
        var rules = new List<ObservedResource<FirewallRuleItem>>();
        foreach (var rule in data.Rules)
        {
            var identity = rule with { DisplayNumber = 0, Ambiguous = false };
            var key = rule.Ambiguous ? Hash(binding, Guid.NewGuid()) : Hash(binding, identity);
            var item = new FirewallRuleItem(rule.DisplayNumber, null, rule.Action, rule.Direction, rule.Ambiguous,
                new(rule.Family, rule.Source, rule.Destination, rule.Port, rule.Protocol,
                    rule.SourceInterface, rule.DestinationInterface), null);
            rules.Add(Row("firewall.ufw", key, "native", revision, item, identity));
        }
        return new(revision, ReadOnly, new(summary, rules));
    }

    private FirewallRuleSet Windows(string binding, WindowsFirewallSnapshot data)
    {
        var sources = new List<ObservationSource>
        {
            Source("firewall.windows", data.Rules.All(r => !string.IsNullOrWhiteSpace(r.Store) &&
                r.StoreType is >= 1 and <= 6 && r.Action is 2 or 4 && r.Direction is 1 or 2 &&
                r.Enabled is 1 or 2 && r.Profiles is <= 7), "incomplete_rule"),
            Source("firewall.policy", data.Profiles is { Length: 3 } profiles &&
                profiles.DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase).Count() == 3 &&
                profiles.All(p => p.Enabled != null && p.Incoming != null && p.Outgoing != null &&
                    p.AllowLocalRules != null && p.AllowInboundRules != null), "missing_profiles")
        };
        void Filter(WindowsFilterSources flag, string id, Func<WindowsNativeRule, bool> available)
        {
            var read = data.ReadFilters.HasFlag(flag);
            var denied = data.DeniedFilters.HasFlag(flag);
            var code = denied ? "access_denied" : read ? "unmatched_filter" : "filter_unavailable";
            sources.Add(new(id, read ? ObservationSourceStatus.Succeeded : ObservationSourceStatus.Failed,
                read && data.Rules.All(available) ? [] : [new(id, code, !denied)]));
        }
        Filter(WindowsFilterSources.Application, "firewall.application", r => r.Application != null);
        Filter(WindowsFilterSources.Service, "firewall.service", r => r.Service != null);
        Filter(WindowsFilterSources.Address, "firewall.address", r => r.Addresses is { Local.Length: > 0, Remote.Length: > 0 });
        Filter(WindowsFilterSources.Port, "firewall.port", r => r.Ports is { Protocol.Length: > 0, Local.Length: > 0, Remote.Length: > 0 });
        Filter(WindowsFilterSources.Interface, "firewall.interface", r => r.Interfaces?.Aliases is { Length: > 0 });
        Filter(WindowsFilterSources.InterfaceType, "firewall.interface_type", r => r.InterfaceType?.Types != null);
        var summary = ObservationSummary.Create(clock.GetUtcNow(), sources);
        var revision = summary.Outcome == ObservationOutcome.Complete ? Hash(binding, data) : null;
        var rules = new List<ObservedResource<FirewallRuleItem>>();
        foreach (var rule in data.Rules)
        {
            var key = rule.DuplicateId ? Hash(binding, Guid.NewGuid()) : Hash(binding, rule.StoreType, rule.Store, rule.Id);
            var item = new FirewallRuleItem(null, rule.DisplayName,
                rule.Action switch { 2 => "allow", 4 => "deny", _ => "unknown" },
                rule.Direction switch { 1 => "in", 2 => "out", _ => "unknown" }, rule.DuplicateId, null,
                new(rule.Enabled switch { 1 => true, 2 => false, _ => null }, rule.Profiles, rule.StoreType,
                    rule.Application is { } app ? new(Restricted(app.Program) || Restricted(app.Package), app.Negated) : null,
                    rule.Service is { } svc ? new(Restricted(svc.Service), svc.Negated) : null,
                    rule.Ports, rule.Addresses, rule.Interfaces, rule.InterfaceType));
            var origin = rule.StoreType switch { 1 => "local", 2 or 6 => "policy", 3 or 4 or 5 => "system", _ => "unknown" };
            rules.Add(Row("firewall.windows", key, origin, revision, item, rule));
        }
        return new(revision, ReadOnly, new(summary, rules));

        static bool Restricted(string? value) => !string.IsNullOrWhiteSpace(value) &&
            value != "*" && !value.Equals("Any", StringComparison.OrdinalIgnoreCase);
    }

    private static ObservedResource<FirewallRuleItem> Row(string provider, string key, string origin,
        string? set, FirewallRuleItem item, object evidence)
    {
        var reason = item.Ambiguous ? "ambiguous_rule" : set == null ? "incomplete_evidence" :
            origin is "policy" or "system" ? "managed_policy" : "read_only";
        return new(provider, key, origin, set == null || item.Ambiguous ? null : Hash(key, evidence), item,
            [new("update", ActionAvailability.Denied, reason), new("remove", ActionAvailability.Denied, reason)]);
    }
}
