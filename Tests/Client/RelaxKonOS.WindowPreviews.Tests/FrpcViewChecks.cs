using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.App.Tunnels;
using RelaxKonOS.App.Tunnels.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tunnels;

internal sealed class FrpcViewChecks : IServerFrpcObservation
{
    private readonly FrpcDraftDto draft = new(Guid.NewGuid(), "edge", 3, TunnelAuthKind.Token);
    private FrpcWorkspace? current;
    private FrpcBindingDto? binding;
    private int mutations;
    private TaskCompletionSource<FrpcProxyView>? wait;

    public Task<FrpcWorkspace> ObserveAsync(CancellationToken ct)
    {
        var summary = ObservationSummary.Create(DateTimeOffset.UtcNow, [new("frpc.instances", ObservationSourceStatus.Succeeded, [])]);
        var item = new FrpcInstanceDto(new('A', 128), new('B', 64), FrpcInstanceOrigin.ServerChild, false,
            new("frpc.bind", binding == null ? ActionAvailability.RequiresConfirmation : ActionAvailability.Denied, "confirm"),
            new("frpc.unbind", binding == null ? ActionAvailability.Denied : ActionAvailability.RequiresConfirmation, "confirm"),
            new("frpc.publish", binding == null ? ActionAvailability.Denied : ActionAvailability.RequiresConfirmation, "confirm"), binding);
        current = new(new(summary, [item, item with { InstanceRef = new('C', 128), Origin = FrpcInstanceOrigin.WindowsComponent,
            ConfigurationGap = true, Binding = null }]), [draft]);
        return Task.FromResult(current);
    }

    public bool IsCurrent(FrpcWorkspace workspace) => ReferenceEquals(current, workspace);
    public bool CanBind(FrpcWorkspace workspace, FrpcInstanceDto instance, FrpcDraftDto profile) =>
        IsCurrent(workspace) && instance.Binding == null && profile == draft;
    public bool CanUnbind(FrpcWorkspace workspace, FrpcInstanceDto instance) => IsCurrent(workspace) && instance.Binding != null;
    public bool CanPublish(FrpcWorkspace workspace, FrpcInstanceDto instance, FrpcDraftDto profile) =>
        IsCurrent(workspace) && instance.Binding != null && !instance.ConfigurationGap && profile == draft;
    public Task<FrpcProxyView> DetailsAsync(FrpcWorkspace workspace, FrpcInstanceDto item, CancellationToken ct) =>
        wait?.Task ?? Task.FromResult(Details(item));
    private static FrpcProxyView Details(FrpcInstanceDto item) => new(item.InstanceRef, item.Revision, new('D', 64), 7000,
        true, [new("api", TunnelProtocol.Tcp, 80, 8080)]);

    public Task<FrpcBindingReceipt> BindAsync(FrpcWorkspace workspace, FrpcInstanceDto item, FrpcDraftDto profile, CancellationToken ct)
    {
        if (!CanBind(workspace, item, profile)) throw new Exception("Unexpected bind");
        mutations++;
        binding = new(Guid.NewGuid(), draft.Id, draft.Revision);
        return Task.FromResult(new FrpcBindingReceipt(item.InstanceRef, binding.Id, false, profile.Id, profile.Revision));
    }

    public Task<FrpcBindingReceipt> UnbindAsync(FrpcWorkspace workspace, FrpcInstanceDto item, CancellationToken ct)
    {
        mutations++;
        binding = null;
        return Task.FromResult(new FrpcBindingReceipt(item.InstanceRef, item.Binding!.Id, true, null, null));
    }

    public Task<FrpcPublishReviewDto> PreviewPublishAsync(FrpcWorkspace workspace, FrpcInstanceDto item, FrpcDraftDto profile, CancellationToken ct) =>
        Task.FromResult(new FrpcPublishReviewDto(item.InstanceRef, item.Revision, item.Binding!.Id, profile.Revision,
            Guid.NewGuid(), DateTimeOffset.UtcNow.AddMinutes(2), 1, 2, new('E', 64)));

    public Task<FrpcPublishReceiptDto> ApplyPublishAsync(FrpcWorkspace workspace, FrpcPublishReviewDto review, CancellationToken ct)
    {
        mutations++;
        return Task.FromResult(new FrpcPublishReceiptDto(review.OperationId, FrpcPublishCommitState.Published, FrpcPublishOutcomeKind.Verified));
    }

    public Task<FrpcPublishReceiptDto> QueryPublicationAsync(Guid operationId, CancellationToken ct) =>
        Task.FromResult(new FrpcPublishReceiptDto(operationId, FrpcPublishCommitState.Published, FrpcPublishOutcomeKind.Verified));

    internal static void Run(ShellSettings settings, ISystemLanguage language)
    {
        var saved = settings.Language;
        var client = new FrpcViewChecks();
        using var vm = new FrpcObservationViewModel(client, language);
        var view = new FrpcObservationView { DataContext = vm };
        var window = new Window { Content = view, Width = 320, Height = 510 };
        window.Show();
        try
        {
            var instances = view.FindControl<ComboBox>("InstanceBox")!;
            var drafts = view.FindControl<ComboBox>("DraftBox")!;
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
                vm.RefreshCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                if (vm.Instance != null || vm.Draft != null || vm.Instances.Count != 2 || vm.CanBind)
                    throw new Exception("Implicit target selection");
                instances.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
                if (vm.CanInspect || vm.Evidence != vm.Labels("tunnels.native.gap")) throw new Exception("Missing configuration gap");
                instances.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                drafts.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                if (vm.CanBind || !vm.CanInspect) throw new Exception("Missing explicit inspection");
                vm.InspectCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                if (!vm.CanBind || vm.Proxies.Count != 1 || !vm.Evidence.Contains("7000") ||
                    vm.Lifetime != vm.Labels("tunnels.native.child")) throw new Exception("Missing frpc evidence");
                vm.ReviewCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                var question = view.FindControl<TextBlock>("Confirmation")!;
                if (!vm.CanConfirm || !vm.Confirmation.Contains("edge") || vm.Confirmation.Contains("tunnels.native") ||
                    question.Bounds.Width <= 0 || question.Bounds.Right > window.Width || instances.IsEffectivelyEnabled ||
                    drafts.IsEffectivelyEnabled || client.mutations != 0) throw new Exception("Unsafe frpc review");
                vm.CancelCommand.Execute(null);
                if (vm.CanConfirm) throw new Exception("Cancelled review still active");
            }
            vm.ReviewCommand.Execute(null);
            settings.Language = "en-US";
            Dispatcher.UIThread.RunJobs();
            if (!vm.CanConfirm || vm.Instance?.Item.InstanceRef != new string('A', 128) ||
                vm.Draft != client.draft || !vm.Confirmation.Contains("edge") || !vm.Confirmation.Contains("Server child"))
                throw new Exception("Language change replaced the target");
            vm.ConfirmCommand.Execute(null);
            vm.ConfirmCommand.Execute(null);
            if (client.mutations != 1 || vm.Instances.Count != 0 || vm.HasDetails) throw new Exception("Duplicate bind");
            vm.RefreshCommand.Execute(null);
            vm.Instance = vm.Instances[0];
            vm.Draft = vm.Drafts[0];
            vm.InspectCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            if (!vm.CanPublish) throw new Exception("Missing publish action on bound draft");
            vm.PreviewPublishCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            if (!vm.CanConfirm || !vm.Confirmation.Contains("edge") || !vm.Confirmation.Contains("2"))
                throw new Exception("Missing publish confirmation");
            vm.CancelCommand.Execute(null);
            vm.ReviewCommand.Execute(null);
            if (!vm.CanUnbind || !vm.Confirmation.Contains("edge")) throw new Exception("Missing unlink target");
            vm.CancelCommand.Execute(null);
            client.current = null;
            vm.CheckScope();
            if (vm.HasSelection || vm.Drafts.Count != 0 || client.mutations != 1) throw new Exception("Revoked selection retained");
            vm.RefreshCommand.Execute(null);
            vm.Instance = vm.Instances[0];
            var late = Details(vm.Instance.Item);
            client.wait = new();
            vm.InspectCommand.Execute(null);
            window.Close();
            client.wait.SetResult(late);
            Dispatcher.UIThread.RunJobs();
            if (vm.HasDetails || vm.Ready || vm.Instances.Count != 0) throw new Exception("Late result reached closed workspace");
            Console.WriteLine("PASS frpc narrow UI, three languages, explicit review, scope loss and close during inspection.");
        }
        finally { window.Close(); settings.Language = saved; }
    }
}
