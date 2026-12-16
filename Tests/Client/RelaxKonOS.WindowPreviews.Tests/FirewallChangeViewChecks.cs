using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.App.Firewall;
using RelaxKonOS.App.Firewall.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;

internal static class FirewallChangeViewChecks
{
    internal static async Task RunAsync()
    {
        var client = new Manager();
        var model = new FirewallObservationViewModel(client, key => key);
        await model.RefreshAsync();
        model.Selected = model.Rows[0];
        model.EditRuleCommand.Execute(null);
        if (model.Port != "443" || !model.ShowFields) throw new Exception("Draft did not match selected scope");
        model.Port = "8443";
        await model.PreviewAsync();
        if (!model.Ready || !model.Impact.Contains("IPv4") || !model.Impact.Contains("IPv6") ||
            client.Last is not { Kind: FirewallRuleChangeKind.Update, Desired.Port: "8443" } ||
            client.Last.RuleRef != model.Rows[0].Reference) throw new Exception("Lost linked rule or frozen target");
        await model.SubmitAsync();
        if (client.Writes != 0) throw new Exception("Unconfirmed rule sent");
        model.Confirmed = true;
        model.Destination = "192.0.2.1";
        if (model.Ready || model.Confirmed || model.SubmitCommand.CanExecute(null)) throw new Exception("Confirmation survived edit");
        client.Delay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = model.PreviewAsync();
        model.Port = "9443";
        client.Delay.SetResult();
        await pending;
        client.Delay = null;
        if (model.Ready || model.Port != "9443") throw new Exception("Late review replaced draft");
        client.Block = true;
        await model.PreviewAsync();
        if (model.Ready || model.ReviewStatus != "firewall.observe.unsafe") throw new Exception("Missing safety gate ignored");
        client.Block = false;
        await model.PreviewAsync();
        model.Confirmed = true;
        model.ExpireReview(DateTimeOffset.UtcNow.AddHours(1));
        if (model.Ready || model.Confirmed || model.Port != "9443") throw new Exception("Review expiry damaged draft");
        model.CloseEditorCommand.Execute(null);
        model.NewRuleCommand.Execute(null);
        model.Port = "8080";
        await model.PreviewAsync();
        if (!model.Ready || client.Last is not { Kind: FirewallRuleChangeKind.Create, RuleRef: null, ExpectedRevision: null })
            throw new Exception("Creation inherited previous target");
        model.CloseEditorCommand.Execute(null);
        model.Selected = model.Rows[1];
        model.RemoveRuleCommand.Execute(null);
        await model.PreviewAsync();
        if (!model.Ready || model.ShowFields || client.Last is not { Kind: FirewallRuleChangeKind.Remove, Desired: null })
            throw new Exception("Removal included edited fields");
        model.Confirmed = true;
        await model.SubmitAsync();
        await model.SubmitAsync();
        await model.RefreshAsync();
        if (!model.ShowRecovery || model.ShowActions || client.Writes != 1 ||
            !model.OperationStatus.Contains(client.Id.ToString())) throw new Exception("Uncertain request was retried or forgotten");
        client.Phase = FirewallOperationPhase.RecoveryRequired;
        await model.RecoverAsync();
        if (!model.ShowRecovery || !model.OperationStatus.Contains("firewall.observe.recovery"))
            throw new Exception("Manual recovery displayed as verified");
        model.Retire();
        if (model.HasOperation || model.ReceiptId.Length > 0) throw new Exception("Operation leaked after retirement");
        var reopened = new FirewallObservationViewModel(client, k => k);
        reopened.ReceiptId = "bad";
        await reopened.LookupAsync();
        if (client.Queries != 1) throw new Exception("Invalid lookup reached server");
        reopened.ReceiptId = client.Id.ToString();
        client.Phase = FirewallOperationPhase.Restored;
        await reopened.LookupAsync();
        if (client.Writes != 1 || client.Queries != 2 || reopened.ShowRecovery ||
            !reopened.OperationStatus.Contains("firewall.observe.restored") || reopened.Rows.Count != 2)
            throw new Exception("GET-only recovery lost restored status or forgot to refresh");
        await PolicyAsync();
        Console.WriteLine("PASS Firewall edit binding, dual-stack review, expiry, explicit confirmation and lost-response recovery.");
    }

    private static async Task PolicyAsync()
    {
        var client = new Manager();
        var model = new FirewallObservationViewModel(client, key => key);
        await model.SwitchPageAsync();
        if (model.ShowRuleActions || !model.ShowPolicyActions || !model.EnableCommand.CanExecute(null) ||
            !model.DisableCommand.CanExecute(null) || model.Defaults.Length != 2)
            throw new Exception("Mixed Windows policy lost its scope");
        model.SetDefaultsCommand.Execute(null);
        if (model.Incoming != null || model.Outgoing?.Value != "allow" || model.PreviewCommand.CanExecute(null))
            throw new Exception("Mixed profile silently chose an incoming policy");
        model.Incoming = model.Defaults.Single(o => o.Value == "deny");
        await model.PreviewAsync();
        if (!model.Ready || !model.Impact.Contains("→") || client.Intent is not
            { Enabled: null, Action: FirewallPolicyAction.SetDefaults, Incoming: "deny", Outgoing: "allow" })
            throw new Exception("Default review lost its impact");
        model.Confirmed = true;
        model.Outgoing = model.Incoming;
        if (model.Ready || model.Confirmed) throw new Exception("Policy edit retained approval");
        client.PolicyDelay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = model.PreviewAsync();
        model.Outgoing = model.Defaults.Single(o => o.Value == "allow");
        client.PolicyDelay.SetResult();
        await late;
        client.PolicyDelay = null;
        if (model.Ready || model.Confirmed) throw new Exception("Late policy preview revived edited approval");
        client.Mismatch = true;
        await model.PreviewAsync();
        if (model.Ready) throw new Exception("Changed policy baseline accepted");
        client.Mismatch = false;
        model.CloseEditorCommand.Execute(null);
        model.EnableCommand.Execute(null);
        await model.PreviewAsync();
        if (!model.Ready || client.Intent is not { Enabled: true, Incoming: null, Outgoing: null })
            throw new Exception("Enable did not target the disabled profile");
        model.Confirmed = true;
        model.ExpireReview(DateTimeOffset.UtcNow.AddMinutes(3));
        if (model.Ready || model.Confirmed) throw new Exception("Expired policy remained approved");
        model.CloseEditorCommand.Execute(null);
        model.DisableCommand.Execute(null);
        await model.PreviewAsync();
        if (!model.Ready || model.ShowDefaults || client.Intent is not { Enabled: false, Incoming: null, Outgoing: null })
            throw new Exception("Disable request inherited defaults");
        await model.SubmitAsync();
        if (client.Writes != 0) throw new Exception("Policy confirmation skipped");
        model.Confirmed = true;
        await model.SubmitAsync();
        await model.SwitchPageAsync();
        if (!model.PolicyPage || !model.ShowRecovery || client.Writes != 1 || client.PolicyWrites != 1)
            throw new Exception("Unresolved policy switched recovery domain");
        model.Retire();
        if (model.PolicyText.Length != 0) throw new Exception("Policy survived retirement");
        var reopened = new FirewallObservationViewModel(client, key => key);
        await reopened.SwitchPageAsync();
        reopened.ReceiptId = client.Id.ToString("D");
        await reopened.LookupAsync();
        if (client.PolicyReads != 1 || client.Writes != 1 || client.Queries != 0 || reopened.ShowRecovery ||
            !reopened.OperationStatus.Contains("verified")) throw new Exception("Policy receipt used wrong operation domain");
        client.Inactive = true;
        await reopened.RefreshAsync();
        if (reopened.EnableCommand.CanExecute(null) || reopened.SetDefaultsCommand.CanExecute(null) ||
            !reopened.Status.Contains("inactive") || reopened.PolicyText.Contains("domain"))
            throw new Exception("Inactive UFW was editable or showed stale Windows profiles");
        Console.WriteLine("PASS Firewall policy UI mixed profiles, explicit defaults, approval invalidation and scoped recovery.");
    }

    internal static void Layout(ISystemLanguage language)
    {
        var model = new FirewallObservationViewModel(new Manager(), key => FirewallLocalization.Resolve(language, key, key));
        var view = new FirewallObservationView { DataContext = model };
        var window = new Window { Content = view, Width = 420, Height = 580 };
        window.Show();
        try
        {
            model.RefreshAsync().GetAwaiter().GetResult();
            model.Selected = model.Rows[0];
            model.EditRuleCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            model.PreviewAsync().GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var field = view.FindControl<TextBox>("DraftPort")!;
            if (!model.Ready || field.Text != "443" || field.Bounds.Width is <= 0 or > 420 ||
                !view.GetVisualDescendants().OfType<CheckBox>().Any(c => c.IsEffectivelyVisible) ||
                view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("firewall.") == true))
                throw new Exception("Firewall compact review layout or localization failed: " + language.CurrentLanguage);
            model.CloseEditorCommand.Execute(null);
            model.SwitchPageAsync().GetAwaiter().GetResult();
            model.SetDefaultsCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            var incoming = view.FindControl<ComboBox>("PolicyIncoming")!;
            incoming.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            model.PreviewAsync().GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            if (!model.Ready || !incoming.IsEffectivelyVisible || incoming.Bounds.Width is <= 0 or > 420 ||
                !view.GetVisualDescendants().OfType<CheckBox>().Any(c => c.IsEffectivelyVisible) ||
                view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("firewall.") == true))
                throw new Exception("Firewall compact policy layout or localization failed: " + language.CurrentLanguage);
        }
        finally { window.Close(); }
    }

    private sealed class Manager : IServerFirewallObservation
    {
        internal TaskCompletionSource? Delay;
        internal bool Block;
        internal FirewallRuleChange? Last;
        internal Guid Id;
        internal int Writes, Queries;
        internal FirewallOperationPhase Phase;
        public bool CanManage => true;
        private static ActionDecision Review(string verb) => new(verb, ActionAvailability.RequiresConfirmation, "review_required");
        private static ObservedResource<FirewallRuleItem> Row(int n, char id, string family) =>
            new("firewall.ufw", new string(id, 64), "native", new string('C', 64),
                new(n, null, "allow", "in", false, new(family, "Anywhere", "Anywhere", "443", "tcp", null, null), null),
                [Review("update"), Review("remove")]);
        private readonly FirewallRuleSet rules = new(new string('D', 64), Review("create"),
            new(ObservationSummary.Create(DateTimeOffset.UtcNow, [new("firewall.ufw", ObservationSourceStatus.Succeeded, [])]),
                [Row(1, 'A', "IPv4"), Row(2, 'B', "IPv6")]));
        internal bool Mismatch, Inactive;
        internal TaskCompletionSource? PolicyDelay;
        internal int PolicyWrites, PolicyReads;
        internal FirewallPolicyIntent? Intent;
        private readonly FirewallPolicyProfile[] profiles = [new("domain", true, "allow", "allow"),
            new("private", true, "deny", "allow"), new("public", false, "deny", "allow")];
        public Task<FirewallPolicyObservation> ObservePolicyAsync(CancellationToken ct) =>
            Task.FromResult(Inactive
                ? new FirewallPolicyObservation(rules.Rules.Summary, null, [new("ufw", false, null, null)], false)
                : new FirewallPolicyObservation(rules.Rules.Summary, rules.RuleSetRevision, profiles, true));
        public async Task<FirewallPolicyReviewResult> PreviewPolicyAsync(FirewallPolicyIntent intent, CancellationToken ct)
        {
            Intent = intent;
            if (PolicyDelay != null) await PolicyDelay.Task;
            return new FirewallPolicyReviewResult(intent, Mismatch ? profiles.Reverse().ToArray() : profiles,
                [], "policy", DateTimeOffset.UtcNow.AddMinutes(1));
        }
        public Task<FirewallReceipt> ApplyPolicyAsync(Guid id, FirewallPolicyReviewResult preview, CancellationToken ct)
        {
            Id = id;
            Writes++;
            PolicyWrites++;
            throw new IOException("Lost response");
        }
        public Task<FirewallReceipt> GetPolicyOperationAsync(Guid id, CancellationToken ct)
        {
            PolicyReads++;
            if (id != Id) throw new Exception("Unexpected policy ID");
            return Task.FromResult(new FirewallReceipt(id, FirewallOperationPhase.Verified, DateTimeOffset.UtcNow, new(true, true, true)));
        }
        public Task<FirewallRuleSet> ObserveRulesAsync(CancellationToken ct) => Task.FromResult(rules);

        public async Task<FirewallRulePreview> PreviewRuleChangeAsync(FirewallRuleChange change, CancellationToken ct)
        {
            Last = change;
            if (Delay != null) await Delay.Task;
            return new(Block ? null : "ticket", Block ? null : DateTimeOffset.UtcNow.AddMinutes(1), change,
                change.RuleRef == null ? [] : rules.Rules.Items.Select(i => new FirewallRuleImpact(i.ResourceKey, i.Value)).ToArray(),
                Block ? ["independent_console_required"] : []);
        }

        public Task<FirewallReceipt> ApplyRuleChangeAsync(Guid operationId, FirewallRulePreview preview, CancellationToken ct)
        {
            Id = operationId;
            Writes++;
            throw new IOException("Lost reply");
        }
        public Task<FirewallReceipt> GetOperationAsync(Guid operationId, CancellationToken ct)
        {
            Queries++;
            if (operationId != Id) throw new Exception("Wrong ID");
            return Task.FromResult(new FirewallReceipt(operationId, Phase, DateTimeOffset.UtcNow,
                Phase == FirewallOperationPhase.Restored ? new(true, true, true) : null));
        }
    }
}
