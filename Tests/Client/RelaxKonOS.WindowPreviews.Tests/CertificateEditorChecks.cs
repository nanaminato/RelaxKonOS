using RelaxKonOS.App.Certificates;
using RelaxKonOS.App.Certificates.Views;
using RelaxKonOS.AppSDK;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.Client.Apps.Certificates;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Dialogs;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.WindowManager;
using WindowManagerService = RelaxKonOS.WindowManager.WindowManager;

internal static class CertificateEditorChecks
{
    public static void Run(ISystemLanguage language)
    {
        ConfirmSelection(language);
        foreach (var selfSigned in new[] { false, true })
        {
            var client = DispatchProxy.Create<IServerCertificates, CertificateEditorClient>();
            var stub = (CertificateEditorClient)(object)client;
            var vm = new CertificateManagerViewModel(client, new FirewallTestPermissions(), language)
            {
                Domains = "example.test", ContactEmail = "test@example.test", AcceptedTerms = true,
                SelfSignedDomains = "example.test"
            };
            var manager = new WindowManagerService();
            manager.Attach(new Canvas { Width = 1000, Height = 700 });
            var owner = manager.Create(new WindowCreateOptions(new("test.certificates"), "Owner", new TextBlock(),
                new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 600)));
            ModalDialog<bool>? handle = null;
            Control? editor = null;
            var result = manager.ShowDialogAsync<bool>(owner, "Certificate", dialog =>
            {
                handle = dialog;
                editor = selfSigned
                    ? new SelfSignedCertificateDialogView(vm, dialog, DraftDialogGuard.Attach)
                    : new CertificateRequestDialogView(vm, dialog, DraftDialogGuard.Attach);
                return editor;
            });
            if (selfSigned) vm.SelfSignedValidityDays = 366;
            else vm.PublicReachabilityConfirmed = true;
            handle!.Cancel();
            Check(manager.Windows.Count == 3, "Certificate edits require discard confirmation.");
            Confirmation(manager).NoCommand.Execute(null);
            PumpUntil(() => manager.Windows.Count == 2);
            Check(!result.IsCompleted && (selfSigned ? vm.SelfSignedValidityDays == 366 : vm.PublicReachabilityConfirmed),
                "Keeping changes preserves certificate options.");
            vm.SelectedKeyAlgorithm = null;
            var invalid = selfSigned ? vm.TryCreateSelfSignedCertificateAsync() : vm.TryRequestCertificateAsync();
            Check(!invalid.GetAwaiter().GetResult() && stub.Calls == 0, "Invalid certificate input sends no request.");
            Dispatcher.UIThread.RunJobs();
            var feedback = editor!.FindControl<TextBlock>("EditorValidationFeedback")!;
            Check(feedback.IsVisible && feedback.Text == LocalizedText.Get("certificates.validation.key_algorithm_required"),
                "Certificate validation failure is visible inside its editor.");
            vm.SelectedKeyAlgorithm = vm.KeyAlgorithms[0];
            var submitted = selfSigned ? vm.TryCreateSelfSignedCertificateAsync() : vm.TryRequestCertificateAsync();
            Check(vm.IsOperationRunning && !vm.CanEditCertificateDraft, "Certificate submission locks fields.");
            Dispatcher.UIThread.RunJobs();
            Check(editor.FindControl<Button>("StopOperationButton") is { IsVisible: true, Content: string stop }
                && stop == LocalizedText.Get("common.stop"),
                "The certificate editor localizes the stop action while an operation is running.");
            var repeated = selfSigned ? vm.TryCreateSelfSignedCertificateAsync() : vm.TryRequestCertificateAsync();
            Check(!repeated.GetAwaiter().GetResult() && stub.Calls == 1, "Direct repeated certificate submission is blocked.");
            manager.Close(handle.Window!);
            Check(!result.IsCompleted && manager.Windows.Count == 2, "Certificate window close is blocked while running.");
            if (selfSigned)
            {
                vm.SelfSignedValidityDays = 400;
                Check(stub.Request is CreateSelfSignedCertificateRequest { ValidityDays: 366 }, "Self-signed request freezes the validated validity period.");
            }
            stub.Pending.SetResult(new(Guid.Empty, null, "test", CertificateOperationState.Failed, "failed", "certificate.test_rejected", null, null));
            PumpUntil(() => submitted.IsCompleted);
            Check(!submitted.GetAwaiter().GetResult() && vm.CanEditCertificateDraft && !result.IsCompleted,
                "A rejected certificate request restores editing without closing the draft.");
            handle.Cancel();
            Confirmation(manager).YesCommand.Execute(null);
            PumpUntil(() => manager.Windows.Count == 1);
            Check(result.IsCompleted, "Confirmed certificate discard closes the editor.");
            manager.Close(owner);
        }
        VerifyCancellationObservation(language);
        Console.WriteLine("Certificate editor checks passed.");
    }
    private static void VerifyCancellationObservation(ISystemLanguage language)
    {
        foreach (var terminal in new[] { CertificateOperationState.Cancelled, CertificateOperationState.Succeeded })
        {
            var client = DispatchProxy.Create<IServerCertificates, CertificateCancellationClient>();
            var stub = (CertificateCancellationClient)(object)client;
            var vm = new CertificateManagerViewModel(client, new FirewallTestPermissions(), language)
            { SelfSignedDomains = "example.test" };
            var submitted = vm.TryCreateSelfSignedCertificateAsync();
            Check(vm.IsOperationRunning && vm.CancelOperationCommand.CanExecute(null), "Only a server operation with a known ID can request cancellation.");
            vm.CancelActiveOperationAsync().GetAwaiter().GetResult();
            vm.CancelActiveOperationAsync().GetAwaiter().GetResult();
            Check(stub.CancelCalls == 1 && stub.CancelledId == stub.Operation.OperationId && vm.IsOperationRunning && !submitted.IsCompleted && !vm.CanEditCertificateDraft,
                "Accepted cancel-requested keeps the original task observed and the editor locked instead of declaring local cancellation.");
            Check(vm.OperationText.Resolve().Contains(LocalizedText.Get("certificates.operation.stage.cancel_requested")),
                "The active cancellation receipt displays that real work is still finishing.");
            PumpCancellationUntil(() => stub.ReadCalls > 0);
            Check(!stub.ObservationToken.IsCancellationRequested && vm.IsOperationRunning && !vm.CancelOperationCommand.CanExecute(null),
                "Cancellation does not cancel the poll token or resubmit the request while the original operation remains active.");
            stub.Read.SetResult(stub.Operation with { State = terminal, Stage = terminal.ToString().ToLowerInvariant() });
            PumpCancellationUntil(() => submitted.IsCompleted);
            Check(submitted.GetAwaiter().GetResult() == (terminal == CertificateOperationState.Succeeded) && !vm.IsOperationRunning,
                "Only the server's terminal receipt unlocks the editor and determines whether cancellation actually won.");
            if (terminal == CertificateOperationState.Cancelled)
                Check(vm.OperationText.Resolve() == LocalizedText.Get("certificates.operation.cancelled"), "Confirmed server cancellation uses the terminal cancelled message.");
        }
        var disconnectedClient = DispatchProxy.Create<IServerCertificates, CertificateCancellationClient>();
        var disconnected = (CertificateCancellationClient)(object)disconnectedClient;
        var disconnectedVm = new CertificateManagerViewModel(disconnectedClient, new FirewallTestPermissions(), language)
        { SelfSignedDomains = "example.test" };
        var observation = disconnectedVm.TryCreateSelfSignedCertificateAsync();
        PumpCancellationUntil(() => disconnected.ReadCalls > 0);
        disconnected.Read.SetCanceled();
        PumpCancellationUntil(() => observation.IsCompleted);
        Check(!observation.GetAwaiter().GetResult() && disconnected.CancelCalls == 0
            && disconnectedVm.OperationText.Resolve().Contains(disconnected.Operation.OperationId.ToString("D"))
            && disconnectedVm.OperationText.Resolve() != LocalizedText.Get("certificates.operation.cancelled"),
            "A cancelled observation retains the original operation identity and never claims that the server cancelled it.");
    }
    private static void ConfirmSelection(ISystemLanguage language)
    {
        var client = DispatchProxy.Create<IServerCertificates, CertificateEditorClient>();
        var stub = (CertificateEditorClient)(object)client;
        var vm = new CertificateManagerViewModel(client, new FirewallTestPermissions(), language);
        var target = new CertificateDto(Guid.NewGuid(), "api.example.test", ["api.example.test"], null,
            null, null, null, null, CertificateStatus.Active, CertificateChallengeType.Dns01,
            CertificateKeyAlgorithm.EcdsaP256, null, null, null, null, DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow, FingerprintSha256: "AB:CD:EF");
        vm.SelectedCertificate = target;
        vm.DeleteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.Calls == 0, "Deletion requires a confirmation surface.");
        foreach (var command in new[] { vm.DeleteCommand, vm.RevokeCommand })
        {
            vm.SelectedCertificate = target;
            var decision = new TaskCompletionSource<bool>();
            vm.ConfirmCertificateActionAsync = (title, message, action) =>
            {
                Check(title.Contains(target.PrimaryDomain) && message.Contains("AB:CD:EF") && action.Length > 0,
                    "Confirmation identifies the domain, certificate and action.");
                return decision.Task;
            };
            var attempt = command.ExecuteAsync(null);
            vm.SelectedCertificate = target with { Id = Guid.NewGuid() };
            decision.SetResult(true);
            PumpUntil(() => attempt.IsCompleted);
            attempt.GetAwaiter().GetResult();
            Check(stub.Calls == 0, "A changed selection invalidates the confirmation.");
            vm.SelectedCertificate = target;
            vm.ConfirmCertificateActionAsync = (_, _, _) => Task.FromResult(false);
            command.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(stub.Calls == 0, "Cancelling the confirmation sends no certificate operation.");
        }
        vm.ConfirmCertificateActionAsync = (_, _, _) => Task.FromResult(true);
        stub.Pending.SetResult(new(Guid.NewGuid(), target.Id, "delete", CertificateOperationState.Failed,
            "failed", null, null, null));
        vm.DeleteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.Calls == 1 && Equals(stub.Request, target.Id), "Confirmation submits exactly the selected certificate.");
    }

    private static void PumpCancellationUntil(Func<bool> condition)
    {
        if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return condition(); }, 7000))
            throw new Exception("Certificate cancellation observation did not complete.");
    }
    private static ConfirmDialogViewModel Confirmation(WindowManagerService manager)
        => (ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!;
    private static void PumpUntil(Func<bool> condition)
    {
        if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return condition(); }, 2000))
            throw new Exception("Certificate editor transition did not complete.");
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
}

public class CertificateEditorClient : DispatchProxy
{
    public TaskCompletionSource<CertificateOperationDto> Pending = new();
    public object? Request;
    public int Calls;
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name is not ("RequestAsync" or "CreateSelfSignedAsync" or "DeleteAsync" or "RevokeAsync")) throw new NotSupportedException(method.Name);
        Request = args![0];
        Calls++;
        return Pending.Task;
    }
}

public class CertificateCancellationClient : DispatchProxy
{
    public CertificateOperationDto Operation = new(Guid.NewGuid(), null, "create-self-signed", CertificateOperationState.Running, "running", null, null, null);
    public TaskCompletionSource<CertificateOperationDto?> Read = new();
    public int CancelCalls, ReadCalls;
    public Guid CancelledId;
    public CancellationToken ObservationToken;
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        "CreateSelfSignedAsync" => Task.FromResult(Operation),
        "CancelOperationAsync" => Cancel(args!),
        "GetOperationAsync" => Observe(args!),
        "ListAsync" => Task.FromResult<IReadOnlyList<CertificateDto>>([]),
        _ => throw new NotSupportedException(method.Name),
    };
    private Task<CertificateOperationDto?> Cancel(object?[] args)
    { CancelCalls++; CancelledId = (Guid)args[0]!; return Task.FromResult<CertificateOperationDto?>(Operation with { Stage = "cancel-requested" }); }
    private Task<CertificateOperationDto?> Observe(object?[] args)
    { ReadCalls++; ObservationToken = (CancellationToken)args[1]!; return Read.Task; }
}
