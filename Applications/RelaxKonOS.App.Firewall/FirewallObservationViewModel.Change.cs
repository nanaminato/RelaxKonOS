using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using static RelaxKonOS.Protocol.Firewall.FirewallRuleChangeKind;

namespace RelaxKonOS.App.Firewall;

public sealed partial class FirewallObservationViewModel
{
    private FirewallRuleChange? draft;
    private FirewallRulePreview? approval;
    private CancellationTokenSource? reviewing;
    private string? issue;
    private FirewallOption[]? actions, directions, protocols;

    public FirewallOption[] Actions => actions ??= Options("allow", "deny", "reject", "limit");
    public FirewallOption[] Directions => directions ??= Options("in", "out");
    public FirewallOption[] Protocols => protocols ??= Options("tcp", "udp", "any");
    private FirewallOption[] Options(params string[] names) =>
        names.Select(name => new FirewallOption(name, "firewall.choice." + name, (key, _) => label(key))).ToArray();

    [ObservableProperty] private FirewallOption? action;
    [ObservableProperty] private FirewallOption? direction;
    [ObservableProperty] private FirewallOption? protocol;
    [ObservableProperty] private string source = "";
    [ObservableProperty] private string destination = "";
    [ObservableProperty] private string port = "";
    [ObservableProperty] private bool confirmed;

    partial void OnActionChanged(FirewallOption? value) => Invalidate();
    partial void OnDirectionChanged(FirewallOption? value) => Invalidate();
    partial void OnProtocolChanged(FirewallOption? value) => Invalidate();
    partial void OnSourceChanged(string value) => Invalidate();
    partial void OnDestinationChanged(string value) => Invalidate();
    partial void OnPortChanged(string value) => Invalidate();
    partial void OnConfirmedChanged(bool value) => SubmitCommand.NotifyCanExecuteChanged();
    partial void OnSelectedChanged(FirewallObservationRow? value) => NotifyButtons();

    public bool Editing => draft != null || policyDraft != null;
    public bool ShowFields => draft != null && draft.Kind != Remove;
    public bool Management => !retired && client.CanManage;
    public bool ShowActions => Management && !Editing && !unresolved && dispatch == null;
    private DateTimeOffset? Expiry => approval?.ExpiresAt ?? policyApproval?.ExpiresAt;
    public bool Ready => Editing && Expiry != null && dispatch == null;
    public string Heading => policyDraft != null ? label(policyDraft.Enabled switch
    {
        true => "firewall.confirm.enable_title",
        false => "firewall.confirm.disable_title",
        null => "firewall.confirm.defaults_title"
    }) : draft?.Kind switch
    {
        Create => label("firewall.rule.add"),
        Update => label("firewall.rule.update"),
        Remove => label("firewall.rule.delete"),
        _ => ""
    };

    private ObservedResource<FirewallRuleItem>? Target(string? key) =>
        snapshot?.Rules.Items.SingleOrDefault(r => r.ResourceKey == key);
    private bool CanStart() => ShowRuleActions && reading == null &&
        snapshot?.Create.Availability == ActionAvailability.RequiresConfirmation;
    private bool CanEdit() => CanStart() && Permitted("update");
    private bool CanRemove() => CanStart() && Permitted("remove");
    private bool Permitted(string verb) => Target(Selected?.Reference)?.Actions.Any(a =>
        a.Action == verb && a.Availability == ActionAvailability.RequiresConfirmation) == true;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void NewRule() { if (CanStart()) Begin(Create); }
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void EditRule() { if (CanEdit()) Begin(Update); }
    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void RemoveRule() { if (CanRemove()) Begin(Remove); }

    private void Begin(FirewallRuleChangeKind kind)
    {
        var row = kind == Create ? null : Target(Selected?.Reference);
        var spec = row?.Value.EditableSpec();
        if (kind != Create && (spec == null || row?.Revision == null)) return;
        draft = new(kind, snapshot!.RuleSetRevision, row?.ResourceKey, row?.Revision, null);
        Action = Actions.First(a => a.Value == (spec?.Action ?? "allow"));
        Direction = Directions.First(d => d.Value == (spec?.Direction ?? "in"));
        Protocol = Protocols.First(p => p.Value == (spec?.Protocol ?? "tcp"));
        Source = spec?.Source ?? "any";
        Destination = spec?.Destination ?? "any";
        Port = spec?.Port ?? "";
        Invalidate();
    }

    [RelayCommand]
    private void CloseEditor()
    {
        policyDraft = null;
        Incoming = Outgoing = null;
        draft = null;
        Source = Destination = Port = "";
        Invalidate();
    }

    private void Invalidate()
    {
        var pending = reviewing;
        reviewing = null;
        pending?.Cancel();
        approval = null;
        policyApproval = null;
        Confirmed = false;
        issue = null;
        NotifyChange();
    }

    public void ExpireReview(DateTimeOffset now)
    {
        if (Expiry is not { } expiry || now < expiry) return;
        Invalidate();
        issue = "expired";
        NotifyChange();
    }

    public string Impact
    {
        get
        {
            if (policyDraft != null) return label(policyDraft.Enabled switch
            {
                true => "firewall.confirm.enable_message",
                false => "firewall.confirm.disable_message",
                null => "firewall.section.defaults_hint"
            }) + "\n\n" + DescribePolicy(PolicyChange());
            if (draft == null) return "";
            var keys = approval?.Affected.Select(a => a.RuleRef) ??
                (draft.RuleRef == null ? Array.Empty<string>() : [draft.RuleRef]);
            return string.Join("\n", keys.Select(key => Rows.Single(r => r.Reference == key))
                .Select(row => $"{row.Title} · {row.Summary}\n{row.Detail}"));
        }
    }

    public string ReviewStatus => reviewing != null ? label("firewall.pill.loading") :
        issue != null ? label("firewall.observe." + issue) :
        Expiry is { } until ? Format("ready", until.ToLocalTime()) :
        (approval?.Blockers ?? policyApproval?.Blockers) is { } reasons ? string.Join("\n", reasons.Select(Blocker).Distinct()) : "";

    private string Blocker(string code) => code == "unchanged" ? label("firewall.defaults.unchanged") : label("firewall.observe." + (code switch
    {
        "rule_collision" => "collision",
        "references_unresolved" => "referenced",
        "management_unverified" or "independent_console_required" or "recovery_required" => "unsafe",
        "managed_policy" or "unsupported_scope" or "unsupported_profile" => "restricted",
        _ => "blocked"
    }));

    private bool CanPreview() => Management && Editing && reviewing == null && dispatch == null && !unresolved &&
        (!ShowDefaults || Incoming != null && Outgoing != null) &&
        (!ShowFields || Action != null && Direction != null && Protocol != null &&
            !string.IsNullOrWhiteSpace(Port) && !string.IsNullOrWhiteSpace(Source) && !string.IsNullOrWhiteSpace(Destination));

    [RelayCommand(CanExecute = nameof(CanPreview), AllowConcurrentExecutions = true)]
    public async Task PreviewAsync()
    {
        if (!CanPreview()) return;
        Invalidate();
        using var attempt = new CancellationTokenSource();
        reviewing = attempt;
        NotifyChange();
        try
        {
            if (policyDraft != null) { await ReviewPolicyAsync(attempt); return; }
            var request = draft! with { Desired = ShowFields ? new(Action!.Value, Direction!.Value, Protocol!.Value,
                Source.Trim(), Destination.Trim(), Port.Trim()) : null };
            var result = await client.PreviewRuleChangeAsync(request, attempt.Token);
            if (reviewing != attempt) return;
            result.OnDeserialized();
            if (!Management || result.Change != request || result.ExpiresAt <= DateTimeOffset.UtcNow ||
                result.Affected.Any(a => Target(a.RuleRef)?.Value is not { } row ||
                    row.EditableSpec() != a.Before.EditableSpec() || row.DisplayNumber != a.Before.DisplayNumber ||
                    row.Ufw?.Family != a.Before.Ufw?.Family)) issue = "changed";
            else approval = result;
        }
        catch (Exception error)
        {
            if (reviewing != attempt) return;
            if (error is InvalidOperationException) { Retire(); return; }
            issue = error switch
            {
                HttpRequestException { StatusCode: HttpStatusCode.Conflict or HttpStatusCode.PreconditionRequired } => "changed",
                HttpRequestException { StatusCode: HttpStatusCode.BadRequest } => "invalid",
                _ => "blocked"
            };
        }
        finally
        {
            if (reviewing == attempt) { reviewing = null; NotifyChange(); }
        }
    }

    private void NotifyButtons()
    {
        NewRuleCommand.NotifyCanExecuteChanged();
        EditRuleCommand.NotifyCanExecuteChanged();
        RemoveRuleCommand.NotifyCanExecuteChanged();
    }

    private void NotifyChange()
    {
        foreach (var name in new[] { nameof(Editing), nameof(ShowFields), nameof(Management), nameof(ShowActions),
            nameof(Heading), nameof(Ready), nameof(Impact), nameof(ReviewStatus), nameof(OperationStatus),
            nameof(ShowLookup), nameof(ShowRecovery), nameof(HasOperation) }) OnPropertyChanged(name);
        NotifyPolicy();
        NotifyButtons();
        PreviewCommand.NotifyCanExecuteChanged();
        SubmitCommand.NotifyCanExecuteChanged();
        LookupCommand.NotifyCanExecuteChanged();
        RecoverCommand.NotifyCanExecuteChanged();
    }
}
