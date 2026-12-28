using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.App.Firewall;
using RelaxKonOS.App.Firewall.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;

internal static class FirewallObservationViewChecks
{
    private sealed class Reader : IServerFirewallObservation
    {
        public bool CanManage => false;
        public Task<FirewallRulePreview> PreviewRuleChangeAsync(FirewallRuleChange change, CancellationToken ct) =>
            throw new Exception("Observation view requested management access");
        public Task<FirewallReceipt> ApplyRuleChangeAsync(Guid operationId, FirewallRulePreview preview, CancellationToken ct) =>
            throw new Exception("Read-only view submitted a firewall change");
        public Task<FirewallReceipt> GetOperationAsync(Guid operationId, CancellationToken ct) =>
            throw new Exception("Read-only view queried an operation");
        internal Task<FirewallRuleSet> Next = Task.FromResult(Snapshot("AB"));
        public Task<FirewallPolicyObservation> ObservePolicyAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<FirewallPolicyReviewResult> PreviewPolicyAsync(FirewallPolicyIntent intent, CancellationToken ct) => throw new NotSupportedException();
        public Task<FirewallReceipt> ApplyPolicyAsync(Guid id, FirewallPolicyReviewResult preview, CancellationToken ct) => throw new NotSupportedException();
        public Task<FirewallReceipt> GetPolicyOperationAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<FirewallRuleSet> ObserveRulesAsync(CancellationToken cancellationToken) => Next;
    }

    private static FirewallRuleSet Snapshot(string keys, bool partial = false, bool windows = false, bool ambiguous = false)
    {
        var provider = windows ? "firewall.windows" : "firewall.ufw";
        List<ObservationSource> sources = [new(provider, ObservationSourceStatus.Succeeded, [])];
        if (partial) sources.Add(new("firewall.port", ObservationSourceStatus.Failed, [new("firewall.port", "filter_unavailable", true)]));
        var rows = keys.Select((key, i) => new ObservedResource<FirewallRuleItem>(provider, new string(key, 64),
            windows ? "policy" : "native", partial || ambiguous ? null : new string('D', 64),
            windows ? new(null, "Same display name", "deny", "out", ambiguous, null,
                new(true, 7, 2, new(true, null), new(false, true), null, new(["Any"], ["192.0.2.1"], null), new(["Ethernet"], true), null))
            : new(i + 1, null, "allow", "in", ambiguous, new("IPv4", "Anywhere", "Anywhere",
                key == 'A' ? "443" : "22", "tcp", null, "eth0"), null),
            [new("update", ActionAvailability.Denied, "read_only"), new("remove", ActionAvailability.Denied, "read_only")])).ToArray();
        return new(partial ? null : new string('E', 64), new("create", ActionAvailability.Denied, "read_only"),
            new(ObservationSummary.Create(DateTimeOffset.UtcNow, sources), rows));
    }

    public static async Task RunAsync()
    {
        var reader = new Reader();
        var vm = new FirewallObservationViewModel(reader, key => key switch
        {
            "firewall.observe.remote" => "Remote {0}",
            "firewall.observe.unknown_negation" => "Unknown exclusion {0}",
            "firewall.observe.excluded" => "Excluded {0}",
            _ => key
        });
        await vm.RefreshAsync();
        vm.Selected = vm.Rows[0];
        reader.Next = Task.FromResult(Snapshot("BA"));
        await vm.RefreshAsync();
        if (vm.Selected != vm.Rows[1] || !vm.Selected.Title.Contains("#2")) throw new Exception("Selection followed number");
        reader.Next = Task.FromResult(Snapshot("BC", true, true));
        await vm.RefreshAsync();
        if (vm.Selected != null || vm.Rows.Count != 2 || vm.Status != "firewall.observe.partial")
            throw new Exception("Missing selection or partial rules hidden");
        if (!vm.Rows[0].Detail.Contains("Unknown exclusion 192.0.2.1") ||
            !vm.Rows[0].Detail.Contains("Unknown exclusion firewall.observe.program") ||
            !vm.Rows[0].Detail.Contains("Excluded firewall.observe.service") ||
            !vm.Rows[0].Detail.Contains("Excluded Ethernet") || !vm.Rows[0].Detail.Contains("firewall.value.unknown"))
            throw new Exception("Missing, excluded and unconfirmed Windows ranges were conflated");
        Console.WriteLine("PASS Windows filter values retain unknown negation and explicit exclusions.");
        vm.Selected = vm.Rows[0];
        reader.Next = Task.FromResult(Snapshot("CB", true, true));
        await vm.RefreshAsync();
        if (vm.Selected != vm.Rows[1]) throw new Exception("Duplicate Windows names merged");
        reader.Next = Task.FromResult(Snapshot("BC", true, true, true));
        await vm.RefreshAsync();
        if (vm.Selected != null) throw new Exception("Ambiguous identity selected");
        reader.Next = Task.FromException<FirewallRuleSet>(new UnauthorizedAccessException());
        await vm.RefreshAsync();
        if (vm.Status != "firewall.pill.no_permission" || vm.Rows.Count != 0) throw new Exception("Denied refresh retained data");

        var late = new TaskCompletionSource<FirewallRuleSet>(TaskCreationOptions.RunContinuationsAsynchronously);
        reader.Next = late.Task;
        var old = vm.RefreshAsync();
        reader.Next = Task.FromResult(Snapshot(""));
        await vm.RefreshAsync();
        late.SetResult(Snapshot("AB"));
        await old;
        if (vm.Status != "firewall.rules.empty_title" || vm.Rows.Count != 0) throw new Exception("Late rule list replaced empty snapshot");
        late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        reader.Next = late.Task;
        old = vm.RefreshAsync();
        vm.Retire();
        late.SetResult(Snapshot("AB"));
        await old;
        if (vm.Rows.Count != 0 || vm.Selected != null) throw new Exception("Retired firewall session retained rules");
        Console.WriteLine("PASS Firewall selection by reference, duplicate names, denied read, late and retired observations.");
    }

    public static void Layout()
    {
        var language = RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>();
        FirewallChangeViewChecks.Layout(language);
        var reader = new Reader();
        var vm = new FirewallObservationViewModel(reader, key => FirewallLocalization.Resolve(language, key, key));
        var view = new FirewallObservationView { DataContext = vm };
        var window = new Window { Content = view, Width = 420, Height = 580 };
        window.Show();
        try
        {
            var list = view.FindControl<ListBox>("NativeRules")!;
            foreach (var snapshot in new[] { Snapshot("AB"), Snapshot("AB", true, true) })
            {
                reader.Next = Task.FromResult(snapshot);
                vm.RefreshAsync().GetAwaiter().GetResult();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                if (list.Bounds.Width is <= 0 or > 420 || list.ItemCount != 2 ||
                    !list.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == vm.Rows[0].Title) ||
                    view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("firewall.") == true))
                    throw new Exception("Compact native firewall list or localization failed");
                list.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                var windows = snapshot.Rules.Items[0].Value.Windows != null;
                reader.Next = Task.FromResult(Snapshot("BA", windows, windows));
                vm.RefreshAsync().GetAwaiter().GetResult();
                Dispatcher.UIThread.RunJobs();
                if (list.SelectedIndex != 1 || vm.Selected?.Reference != new string('A', 64))
                    throw new Exception("Bound list followed the row index after reorder");
            }
        }
        finally { window.Close(); }
    }
}
