using System.Globalization;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;

namespace RelaxKonOS.App.Firewall;

public sealed record FirewallObservationRow(string Reference, bool Ambiguous, string Title, string Summary, string Detail);

public sealed partial class FirewallObservationViewModel(IServerFirewallObservation client, Func<string, string> label)
    : ObservableObject
{
    private FirewallRuleSet? snapshot;
    private CancellationTokenSource? reading;
    private bool retired;
    private string? problem;
    public Func<string, string> Labels => label;
    public IReadOnlyList<FirewallObservationRow> Rows { get; private set; } = [];
    [ObservableProperty] private FirewallObservationRow? selected;

    public string Status
    {
        get
        {
            if (reading != null) return label("firewall.pill.loading");
            if (problem != null) return label(problem);
            if (PolicyPage)
            {
                if (policy == null || policy.Profiles.Count == 0) return label("firewall.pill.unavailable");
                if (policy.Profiles is [{ Profile: "ufw", Enabled: false }]) return label("firewall.observe.inactive");
                if (policy.Revision == null) return label("firewall.observe.policy_gap");
                return label(Management && policy.CanReview ? "firewall.observe.needs_review" : "firewall.read_only_title");
            }
            if (snapshot == null) return "";
            var summary = snapshot.Rules.Summary;
            if (summary.Sources.Any(s => s.Issues.Any(i => i.Code == "inactive"))) return label("firewall.observe.inactive");
            if (summary.Sources.Any(s => s.Issues.Any(i => i.Code == "changed"))) return label("firewall.observe.changed");
            return summary.Outcome switch
            {
                ObservationOutcome.Complete when Rows.Count == 0 => label("firewall.rules.empty_title"),
                ObservationOutcome.Complete => Format("complete", Rows.Count),
                ObservationOutcome.Partial => Format("partial", Rows.Count, string.Join(", ", summary.Sources
                    .Where(s => s.Status != ObservationSourceStatus.Succeeded || s.Issues.Count != 0)
                    .Select(s => Gap(s.SourceId)).Distinct())),
                ObservationOutcome.Unsupported => label("firewall.problem.unsupported_platform"),
                _ => label("firewall.pill.unavailable")
            };
        }
    }

    private string Gap(string source) => source switch
    {
        "firewall.port" => label("firewall.rule.port"),
        "firewall.address" => label("firewall.observe.addresses"),
        "firewall.application" => label("firewall.observe.program"),
        "firewall.service" => label("firewall.observe.service"),
        "firewall.interface" or "firewall.interface_type" => label("firewall.observe.interfaces"),
        "firewall.policy" => label("firewall.section.defaults"),
        _ => label("firewall.section.rules")
    };

    private string Format(string key, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, label("firewall.observe." + key), values);

    [RelayCommand(AllowConcurrentExecutions = true)]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (retired || Editing || dispatch != null) return;
        using var read = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var previous = reading;
        reading = read;
        previous?.Cancel();
        NotifyChange();
        problem = null;
        OnPropertyChanged(nameof(Status));
        try
        {
            if (PolicyPage)
            {
                var observed = await client.ObservePolicyAsync(read.Token);
                read.Token.ThrowIfCancellationRequested();
                observed.OnDeserialized();
                if (reading == read)
                {
                    policy = observed;
                    defaults = null;
                    OnPropertyChanged(nameof(Defaults));
                }
                return;
            }
            var next = await client.ObserveRulesAsync(read.Token);
            read.Token.ThrowIfCancellationRequested();
            next.OnDeserialized();
            if (reading == read) snapshot = next;
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested)
        {
            if (reading == read) { snapshot = null; policy = null; }
        }
        catch (Exception error)
        {
            if (reading != read) return;
            snapshot = null;
            policy = null;
            if (error is InvalidOperationException) { Retire(); return; }
            problem = error is UnauthorizedAccessException or HttpRequestException
                { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized }
                ? "firewall.pill.no_permission" : "firewall.pill.unavailable";
        }
        finally
        {
            if (reading == read)
            {
                reading = null;
                RefreshLocalization();
            }
        }
    }

    public void Retire()
    {
        retired = true;
        ClearOperations();
        var read = reading;
        reading = null;
        read?.Cancel();
        snapshot = null;
        policy = null;
        problem = "firewall.login_required";
        RefreshLocalization();
    }

    public void RefreshLocalization()
    {
        var reference = Selected is { Ambiguous: false } selected ? selected.Reference : null;
        Rows = snapshot?.Rules.Items.Select(Project).ToArray() ?? [];
        OnPropertyChanged(nameof(Rows));
        Selected = Rows.SingleOrDefault(row => !row.Ambiguous && row.Reference == reference);
        foreach (var option in Actions.Concat(Directions).Concat(Protocols).Concat(Defaults)) option.RefreshLocalization();
        NotifyChange();
        OnPropertyChanged(nameof(Labels));
        OnPropertyChanged(nameof(Status));
    }

    private FirewallObservationRow Project(ObservedResource<FirewallRuleItem> resource)
    {
        var rule = resource.Value;
        string Choice(string value) => value switch
        {
            "unknown" => label("firewall.value.unknown"),
            "fwd" => label("firewall.observe.forward"),
            _ => label("firewall.choice." + value)
        };
        string Endpoint(string value, string? nic) =>
            (value == "Anywhere" ? label("firewall.value.any") : value) + (nic == null ? "" : " · " + nic);
        var action = Choice(rule.Action) + " · " + Choice(rule.Direction);
        var notice = rule.Ambiguous ? label("firewall.observe.ambiguous") :
            Management && resource.Actions.Any(a => a.Availability == ActionAvailability.RequiresConfirmation)
                ? label("firewall.observe.needs_review") : label("firewall.read_only_title");
        if (rule.Ufw is { } u)
        {
            var port = u.Port == "any" ? label("firewall.value.any") : u.Port;
            return new(resource.ResourceKey, rule.Ambiguous, $"UFW · #{rule.DisplayNumber} · {action}",
                $"{u.Family} · {Choice(u.Protocol)} · {port}",
                $"{Endpoint(u.Source, u.SourceInterface)} → {Endpoint(u.Destination, u.DestinationInterface)}\n{notice}");
        }
        var w = rule.Windows!;
        var unknown = label("firewall.value.unknown");
        string Join(string[]? values, bool? negated)
        {
            if (values is not { Length: > 0 }) return unknown;
            var range = string.Join(", ", values.Select(v => v is "Any" or "*" ? label("firewall.value.any") : v));
            return negated switch
            {
                true => Format("excluded", range),
                false => range,
                null => Format("unknown_negation", range)
            };
        }
        string Side(string[]? addresses, string[]? ports) =>
            Join(addresses, w.Addresses?.Negated) + " · " + Join(ports, w.Ports?.Negated);
        var local = Side(w.Addresses?.Local, w.Ports?.Local);
        var remote = Side(w.Addresses?.Remote, w.Ports?.Remote);
        var state = label(w.Enabled switch { true => "firewall.pill.active", false => "firewall.pill.inactive", _ => "firewall.value.unknown" });
        var profiles = new List<string>();
        if (w.Profiles is { } mask and <= 7)
        {
            if (mask == 0 || (mask & 1) != 0) profiles.Add(label("firewall.observe.domain"));
            if (mask == 0 || (mask & 2) != 0) profiles.Add(label("firewall.observe.private"));
            if (mask == 0 || (mask & 4) != 0) profiles.Add(label("firewall.observe.public"));
        }
        var details = new List<string>
        {
            Format("profiles", profiles.Count == 0 ? unknown : string.Join(", ", profiles)),
            Format("local", local), Format("remote", remote),
            label("firewall.observe.interfaces") + " · " + Join(w.Interfaces?.Aliases, w.Interfaces?.Negated)
        };
        void Identity(string key, WindowsIdentityFilter? filter)
        {
            var caption = label(key);
            if (filter == null) details.Add($"{caption} · {unknown}");
            else if (filter.Restricted || filter.Negated != false)
            {
                var scope = filter.Restricted ? caption : $"{caption} · {label("firewall.value.any")}";
                details.Add(filter.Negated switch
                {
                    true => Format("excluded", scope),
                    null => Format("unknown_negation", scope),
                    false => scope
                });
            }
        }
        Identity("firewall.observe.program", w.Application);
        Identity("firewall.observe.service", w.Service);
        details.Add(notice);
        var origin = resource.Origin is "policy" or "system" or "local" ? label("firewall.observe.origin_" + resource.Origin) : unknown;
        return new(resource.ResourceKey, rule.Ambiguous, rule.DisplayName ?? unknown,
            $"{origin} · {state} · {action} · {w.Ports?.Protocol ?? unknown}", string.Join("\n", details));
    }
}
