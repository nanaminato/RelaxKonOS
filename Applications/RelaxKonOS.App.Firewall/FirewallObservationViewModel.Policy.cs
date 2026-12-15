using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Firewall;

namespace RelaxKonOS.App.Firewall;

public sealed partial class FirewallObservationViewModel
{
    private FirewallPolicyObservation? policy;
    private FirewallPolicyIntent? policyDraft;
    private FirewallPolicyReviewResult? policyApproval;
    private FirewallOption[]? defaults;
    private bool policyPage;
    public bool PolicyPage => policyPage;
    public bool ShowPolicyActions => PolicyPage && ShowActions;
    public bool ShowRuleActions => !PolicyPage && ShowActions;
    public bool ShowDefaults => policyDraft?.Action == FirewallPolicyAction.SetDefaults;
    public FirewallOption[] Defaults => defaults ??= policy?.Profiles is [{ Profile: "ufw" }]
        ? Options("allow", "deny", "reject") : Options("allow", "deny");
    [ObservableProperty] private FirewallOption? incoming;
    [ObservableProperty] private FirewallOption? outgoing;
    partial void OnIncomingChanged(FirewallOption? value) => Invalidate();
    partial void OnOutgoingChanged(FirewallOption? value) => Invalidate();

    public string PageTitle => label(PolicyPage ? "firewall.observe.policy" : "firewall.section.rules");
    public string OtherPage => label(PolicyPage ? "firewall.section.rules" : "firewall.observe.policy");
    public string Confirmation => label(PolicyPage ? "firewall.observe.policy_confirm" : "firewall.observe.confirm");
    public string PolicyText => DescribePolicy(null);
    private string DescribePolicy(FirewallPolicyIntent? change)
    {
        if (policy == null) return "";
        string State(bool? enabled) => label(enabled switch
        {
            true => "firewall.pill.active", false => "firewall.pill.inactive", _ => "firewall.value.unknown"
        });
        string Choice(string? action) => label(action == null ? "firewall.value.unknown" : "firewall.choice." + action);
        static string Diff(string value, string? after) => after == null || after == value ? value : $"{value} → {after}";
        return string.Join("\n\n", policy.Profiles.Select(p =>
        {
            var name = p.Profile switch
            {
                "ufw" => "UFW",
                "unknown" => label("firewall.value.unknown"),
                _ => label("firewall.observe." + p.Profile)
            };
            return name + " · " + Diff(State(p.Enabled), change?.Enabled is { } enabled ? State(enabled) : null) +
                "\n" + label("firewall.fact.incoming") + " · " + Diff(Choice(p.Incoming), change?.Incoming == null ? null : Choice(change.Incoming)) +
                "\n" + label("firewall.fact.outgoing") + " · " + Diff(Choice(p.Outgoing), change?.Outgoing == null ? null : Choice(change.Outgoing));
        }));
    }

    private bool CanSwitch() => !retired && !Editing && dispatch == null && !unresolved;
    [RelayCommand(CanExecute = nameof(CanSwitch))]
    public async Task SwitchPageAsync()
    {
        if (!CanSwitch()) return;
        policyPage = !policyPage;
        snapshot = null;
        policy = null;
        Selected = null;
        ClearOperations();
        RefreshLocalization();
        await RefreshAsync();
    }

    private bool CanSetDefaults() => ShowPolicyActions && reading == null && policy is { CanReview: true, Revision: not null };
    private bool CanEnable() => CanSetDefaults() && policy!.Profiles.Any(p => p.Enabled == false);
    private bool CanDisable() => CanSetDefaults() && policy!.Profiles.Any(p => p.Enabled == true);
    [RelayCommand(CanExecute = nameof(CanEnable))]
    private void Enable() { if (CanEnable()) BeginPolicy(true); }
    [RelayCommand(CanExecute = nameof(CanDisable))]
    private void Disable() { if (CanDisable()) BeginPolicy(false); }
    [RelayCommand(CanExecute = nameof(CanSetDefaults))]
    private void SetDefaults() { if (CanSetDefaults()) BeginPolicy(null); }

    private void BeginPolicy(bool? enabled)
    {
        policyDraft = new(enabled == null ? FirewallPolicyAction.SetDefaults : FirewallPolicyAction.SetEnabled,
            policy!.Revision!, enabled);
        // A mixed value must be chosen explicitly, never copied from the first Windows profile.
        Incoming = Defaults.FirstOrDefault(o => policy.Profiles.All(p => p.Incoming == o.Value));
        Outgoing = Defaults.FirstOrDefault(o => policy.Profiles.All(p => p.Outgoing == o.Value));
        Invalidate();
    }

    private FirewallPolicyIntent PolicyChange() => ShowDefaults
        ? policyDraft! with { Incoming = Incoming?.Value, Outgoing = Outgoing?.Value } : policyDraft!;

    private async Task ReviewPolicyAsync(CancellationTokenSource attempt)
    {
        var request = PolicyChange();
        var result = await client.PreviewPolicyAsync(request, attempt.Token);
        if (reviewing != attempt) return;
        result.OnDeserialized();
        if (!Management || result.Change != request || result.ExpiresAt <= DateTimeOffset.UtcNow ||
            !result.Before.SequenceEqual(policy!.Profiles)) issue = "changed";
        else policyApproval = result;
    }

    private void NotifyPolicy()
    {
        foreach (var name in new[] { nameof(PolicyPage), nameof(PageTitle), nameof(OtherPage), nameof(PolicyText),
            nameof(ShowPolicyActions), nameof(ShowRuleActions), nameof(ShowDefaults), nameof(Confirmation) })
            OnPropertyChanged(name);
        SwitchPageCommand.NotifyCanExecuteChanged();
        EnableCommand.NotifyCanExecuteChanged();
        DisableCommand.NotifyCanExecuteChanged();
        SetDefaultsCommand.NotifyCanExecuteChanged();
    }
}
