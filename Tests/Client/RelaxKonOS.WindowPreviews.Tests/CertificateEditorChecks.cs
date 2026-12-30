using RelaxKonOS.App.Certificates;
using RelaxKonOS.App.Certificates.Views;
using RelaxKonOS.AppSDK;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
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
        foreach (var selfSigned in new[] { false, true })
        {
            var client = DispatchProxy.Create<IServerCertificates, CertificateEditorClient>();
            var stub = (CertificateEditorClient)(object)client;
            var vm = new CertificateManagerViewModel(client, new FirewallTestPermissions(), language, static () => true)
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
            Check(feedback.IsVisible && feedback.Text == CertificateLocalization.Resolve(language, "certificates.validation.key_algorithm_required"),
                "Certificate validation failure is visible inside its editor.");
            vm.SelectedKeyAlgorithm = vm.KeyAlgorithms[0];
            var submitted = selfSigned ? vm.TryCreateSelfSignedCertificateAsync() : vm.TryRequestCertificateAsync();
            Check(vm.IsOperationRunning && !vm.CanEditCertificateDraft, "Certificate submission locks fields.");
            Dispatcher.UIThread.RunJobs();
            Check(editor.FindControl<Button>("StopOperationButton") is { IsVisible: true, Content: string stop }
                && stop == CertificateLocalization.Resolve(language, "certificates.stop"),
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
            vm.SelectedKeyAlgorithm = vm.KeyAlgorithms[1];
            if (selfSigned) vm.SelfSignedDomains = "discard.local";
            else
            {
                vm.Domains = "discard.example.test";
                vm.ContactEmail = "discard@example.test";
                vm.AcceptedTerms = false;
                vm.SelectedChallengeType = vm.ChallengeTypes[2];
            }
            handle.Cancel();
            Confirmation(manager).YesCommand.Execute(null);
            PumpUntil(() => manager.Windows.Count == 1);
            Check(result.IsCompleted, "Confirmed certificate discard closes the editor.");
            Check(vm.SelectedKeyAlgorithm == vm.KeyAlgorithms[0] && vm.SelfSignedValidityDays == 365 &&
                vm.SelfSignedDomains == "example.test" && vm.Domains == "example.test" && vm.ContactEmail == "test@example.test"
                && vm.AcceptedTerms && !vm.PublicReachabilityConfirmed && vm.SelectedChallengeType == vm.ChallengeTypes[0],
                "Discard restores the opening draft including options shared by both editors.");
            manager.Close(owner);
        }
        CheckPreflight(language);
        VerifyCancellationObservation(language);
        VerifyReceiptScope(language);
        Console.WriteLine("Certificate editor checks passed.");
    }
    private static void CheckEditorLayout(ISystemLanguage language)
    {
        foreach (var selfSigned in new[] { false, true })
        {
            var client = DispatchProxy.Create<IServerCertificates, CertificateEditorClient>();
            var stub = (CertificateEditorClient)(object)client;
            var vm = new CertificateManagerViewModel(client, new FirewallTestPermissions(), language, static () => true);
            var manager = new WindowManagerService();
            manager.Attach(new Canvas { Width = 1024, Height = 768 });
            var owner = manager.Create(new WindowCreateOptions(new("test.layout"), "Owner", new TextBlock(),
                new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 600)));
            ModalDialog<bool>? handle = null;
            var result = manager.ShowDialogAsync<bool>(owner, "Editor", dialog =>
            {
                handle = dialog;
                return new Border();
            });
            UserControl editor = selfSigned
                ? new SelfSignedCertificateDialogView(vm, handle!, DraftDialogGuard.Attach)
                : new CertificateRequestDialogView(vm, handle!, DraftDialogGuard.Attach);
            var window = new Window { Width = 320, Height = 300, Content = editor };
            void Pump()
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
            }
            try
            {
                window.Show();
                Pump();
                var domain = editor.FindControl<TextBox>("DomainInput")!;
                var submit = editor.FindControl<Button>("SubmitButton")!;
                var options = editor.FindControl<Grid>("Options")!;
                var scroll = editor.FindControl<ScrollViewer>("FormScroll")!;
                Check(domain.IsFocused && options.ColumnDefinitions.Count == 1 && scroll.Extent.Height > scroll.Viewport.Height,
                    "Compact certificate editor starts at the domain field with stacked options.");
                submit.Focus();
                submit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Pump();
                Check(domain.IsFocused, "Missing identifiers return focus to the field in both editors.");
                Check(vm.HasEditorStatus && scroll.Bounds.Height > 80 &&
                    submit.TranslatePoint(default, editor)!.Value.Y + submit.Bounds.Height <= 300,
                    "Validation keeps the form and decision buttons reachable at 320 x 300.");
                domain.Text = "app.example.test";
                Pump();
                Check(!vm.HasEditorStatus, "Correcting a missing domain clears the previous validation message.");
                var output = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "certificates");
                using (var compact = new RenderTargetBitmap(new PixelSize(320, 300)))
                {
                    compact.Render(window);
                    compact.Save(Path.Combine(output, $"compact-{selfSigned}-{language.CurrentLanguage}.png"), PngBitmapEncoderOptions.Default);
                }
                if (!selfSigned)
                {
                    var email = editor.FindControl<TextBox>("EmailInput")!;
                    var terms = editor.FindControl<CheckBox>("TermsInput")!;
                    Check(!editor.FindControl<TextBlock>("DnsHint")!.IsVisible, "HTTP hides DNS setup instructions.");
                    void Submit()
                    {
                        submit.Focus();
                        submit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                        Pump();
                    }
                    Submit();
                    Check(email.IsFocused && vm.HasEditorStatus, "Email is validated before terms.");
                    email.Text = "admin@example.test";
                    Submit();
                    Check(terms.IsFocused && !vm.AcceptedTerms && terms.TranslatePoint(default, scroll) is { } at &&
                        at.Y >= -1 && at.Y + terms.Bounds.Height <= scroll.Viewport.Height + 1,
                        "The unchecked agreement scrolls into view without accepting it.");
                    domain.Text = "";
                    editor.FindControl<Button>("PreflightButton")!.Focus();
                    vm.PreflightCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                    Pump();
                    Check(domain.IsFocused && scroll.Offset.Y <= 1 && domain.TranslatePoint(default, scroll) is { } top &&
                        top.Y >= -1 && top.Y + domain.Bounds.Height <= scroll.Viewport.Height + 1,
                        "Invalid preflight reveals both the domain field and its caption.");
                    domain.Text = "app.example.test";
                    Pump();
                }
                window.Width = 600;
                window.Height = 620;
                Pump();
                Check(options.ColumnDefinitions.Count == 2 && options.Bounds.Width <= 600,
                    "Wide certificate editor restores side-by-side fields.");
                if (!selfSigned)
                {
                    stub.Preflight.SetResult(new(true, true, false, [], ""));
                    vm.PreflightCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                    Pump();
                    var report = editor.FindControl<Border>("PreflightReport")!;
                    Check(report.IsVisible && report.TranslatePoint(default, scroll)!.Value.Y < scroll.Bounds.Height,
                        "The completed preflight is brought into the viewport.");
                    vm.SelectedChallengeType = vm.ChallengeTypes.Single(item => item.Value == CertificateChallengeType.Dns01);
                    Pump();
                    Check(editor.FindControl<TextBlock>("DnsHint")!.IsVisible &&
                        !editor.FindControl<CheckBox>("Reachability")!.IsVisible && !report.IsVisible,
                        "DNS hides the HTTP confirmation and its previous report.");
                }
                using var bitmap = new RenderTargetBitmap(new PixelSize(600, 620));
                bitmap.Render(window);
                bitmap.Save(Path.Combine(output, $"editor-{selfSigned}-{language.CurrentLanguage}.png"), PngBitmapEncoderOptions.Default);
            }
            finally
            {
                window.Close();
                handle!.Close(false);
                PumpUntil(() => result.IsCompleted);
                manager.Close(owner);
            }
        }
    }

    private static void CheckPreflight(ISystemLanguage language)
    {
        var client = DispatchProxy.Create<IServerCertificates, CertificateEditorClient>();
        var stub = (CertificateEditorClient)(object)client;
        var vm = new CertificateManagerViewModel(client, new FirewallTestPermissions(), language, static () => true);
        var previous = vm.StatusText.Resolve();
        vm.PreflightCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.HasEditorStatus && vm.StatusText.Resolve() == previous, "Validation stays in the request editor.");
        vm.Domains = "one.example.test";
        vm.PublicReachabilityConfirmed = true;
        var pending = vm.PreflightCommand.ExecuteAsync(null);
        vm.Domains = "two.example.test";
        stub.Preflight.SetResult(new(true, true, false, [], ""));
        PumpUntil(() => pending.IsCompleted);
        Check(!vm.HasPreflightResult && !vm.PublicReachabilityConfirmed && !vm.HasEditorStatus,
            "A late preflight result and HTTP confirmation cannot follow a domain change.");
        vm.PreflightCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.HasPreflightResult && vm.UsesHttpChallenge, "A current HTTP preflight is visible.");
        vm.PublicReachabilityConfirmed = true;
        vm.SelectedChallengeType = vm.ChallengeTypes.Single(item => item.Value == CertificateChallengeType.Dns01);
        Check(!vm.HasPreflightResult && !vm.UsesHttpChallenge && !vm.PublicReachabilityConfirmed,
            "Changing to DNS clears the HTTP check and its confirmation.");
    }

    private static void VerifyReceiptScope(ISystemLanguage language)
    {
        var cases = new[] { "id", "certificate", "kind", "missing", "transport", "switched", "closed" }.Select(reason =>
        {
            var client = DispatchProxy.Create<IServerCertificates, CertificateCancellationClient>();
            var stub = (CertificateCancellationClient)(object)client;
            var lifetime = new CancellationTokenSource();
            var active = true;
            var vm = new CertificateManagerViewModel(client, new FirewallTestPermissions(), language, () => active)
            { SelfSignedDomains = "example.test", WorkspaceLifetime = lifetime.Token };
            var operation = vm.TryCreateSelfSignedCertificateAsync();
            return (reason, stub, vm, lifetime, operation, disconnect: (Action)(() => active = false));
        }).ToArray();
        PumpCancellationUntil(() => cases.All(item => item.stub.ReadCalls == 1));
        foreach (var (reason, stub, vm, lifetime, _, disconnect) in cases)
        {
            var success = stub.Operation with { State = CertificateOperationState.Succeeded, Stage = "succeeded" };
            if (reason == "switched") disconnect();
            if (reason == "closed")
            {
                lifetime.Cancel();
                Check(stub.ObservationToken.IsCancellationRequested, "Closing the workspace stops local observation.");
            }
            if (reason is "switched" or "closed")
            {
                vm.CancelActiveOperationAsync().GetAwaiter().GetResult();
                Check(stub.CancelCalls == 0 && !vm.CancelOperationCommand.CanExecute(null),
                    "An expired workspace refuses cancellation.");
            }
            if (reason == "id")
            {
                stub.CancelReply = success with { CertificateId = Guid.NewGuid() };
                vm.CancelActiveOperationAsync().GetAwaiter().GetResult();
                Check(stub.CancelCalls == 1 && vm.CancelOperationCommand.CanExecute(null) && vm.IsOperationRunning &&
                    vm.StatusText.Resolve() == CertificateLocalization.Resolve(language, "certificates.operation.cancel_request_failed"),
                    "A substituted cancellation receipt leaves observation active and allows explicit retry.");
            }
            if (reason == "transport") stub.Read.SetException(new IOException("test disconnect"));
            else stub.Read.SetResult(reason switch
            {
                "id" => success with { OperationId = Guid.NewGuid() },
                "certificate" => success with { CertificateId = Guid.NewGuid() },
                "kind" => success with { Kind = "renew" },
                "missing" => null,
                _ => success
            });
        }
        PumpCancellationUntil(() => cases.All(item => item.operation.IsCompleted));
        foreach (var (reason, stub, vm, lifetime, operation, _) in cases)
        {
            lifetime.Dispose();
            Check(!operation.GetAwaiter().GetResult() && stub.ListCalls == 0 && stub.ReadCalls == 1 &&
                vm.OperationText.Resolve().Contains(stub.Operation.OperationId.ToString("D")),
                $"The original operation stays unconfirmed without refreshing the list after {reason}.");
        }

        var wrong = DispatchProxy.Create<IServerCertificates, CertificateCancellationClient>();
        var invalid = (CertificateCancellationClient)(object)wrong;
        invalid.Operation = invalid.Operation with { Kind = "delete", State = CertificateOperationState.Succeeded };
        var rejected = new CertificateManagerViewModel(wrong, new FirewallTestPermissions(), language, static () => true)
        { SelfSignedDomains = "example.test" };
        Check(!rejected.TryCreateSelfSignedCertificateAsync().GetAwaiter().GetResult() &&
            invalid.ReadCalls == 0 && invalid.ListCalls == 0, "The editor refuses a different action at submission.");
        Console.WriteLine("PASS desktop certificate receipt identity, transport loss, session switch and closed workspace");
    }

    private static void VerifyCancellationObservation(ISystemLanguage language)
    {
        foreach (var terminal in new[] { CertificateOperationState.Cancelled, CertificateOperationState.Succeeded })
        {
            var client = DispatchProxy.Create<IServerCertificates, CertificateCancellationClient>();
            var stub = (CertificateCancellationClient)(object)client;
            var vm = new CertificateManagerViewModel(client, new FirewallTestPermissions(), language, static () => true)
            { SelfSignedDomains = "example.test" };
            var submitted = vm.TryCreateSelfSignedCertificateAsync();
            Check(vm.IsOperationRunning && vm.CancelOperationCommand.CanExecute(null), "Only a server operation with a known ID can request cancellation.");
            vm.CancelActiveOperationAsync().GetAwaiter().GetResult();
            vm.CancelActiveOperationAsync().GetAwaiter().GetResult();
            Check(stub.CancelCalls == 1 && stub.CancelledId == stub.Operation.OperationId && vm.IsOperationRunning && !submitted.IsCompleted && !vm.CanEditCertificateDraft,
                "Accepted cancel-requested keeps the original task observed and the editor locked instead of declaring local cancellation.");
            Check(vm.OperationText.Resolve().Contains(CertificateLocalization.Resolve(language, "certificates.operation.stage.cancel_requested")),
                "The active cancellation receipt displays that real work is still finishing.");
            PumpCancellationUntil(() => stub.ReadCalls > 0);
            Check(!stub.ObservationToken.IsCancellationRequested && vm.IsOperationRunning && !vm.CancelOperationCommand.CanExecute(null),
                "Cancellation does not cancel the poll token or resubmit the request while the original operation remains active.");
            stub.Read.SetResult(stub.Operation with { State = terminal, Stage = terminal.ToString().ToLowerInvariant() });
            PumpCancellationUntil(() => submitted.IsCompleted);
            Check(submitted.GetAwaiter().GetResult() == (terminal == CertificateOperationState.Succeeded) && !vm.IsOperationRunning,
                "Only the server's terminal receipt unlocks the editor and determines whether cancellation actually won.");
            if (terminal == CertificateOperationState.Cancelled)
                Check(vm.OperationText.Resolve() == CertificateLocalization.Resolve(language, "certificates.operation.cancelled"), "Confirmed server cancellation uses the terminal cancelled message.");
        }
        var disconnectedClient = DispatchProxy.Create<IServerCertificates, CertificateCancellationClient>();
        var disconnected = (CertificateCancellationClient)(object)disconnectedClient;
        var disconnectedVm = new CertificateManagerViewModel(disconnectedClient, new FirewallTestPermissions(), language, static () => true)
        { SelfSignedDomains = "example.test" };
        var observation = disconnectedVm.TryCreateSelfSignedCertificateAsync();
        PumpCancellationUntil(() => disconnected.ReadCalls > 0);
        disconnected.Read.SetCanceled();
        PumpCancellationUntil(() => observation.IsCompleted);
        Check(!observation.GetAwaiter().GetResult() && disconnected.CancelCalls == 0
            && disconnectedVm.OperationText.Resolve().Contains(disconnected.Operation.OperationId.ToString("D"))
            && disconnectedVm.OperationText.Resolve() != CertificateLocalization.Resolve(language, "certificates.operation.cancelled"),
            "A cancelled observation retains the original operation identity and never claims that the server cancelled it.");
    }
    private static void CheckRuns(ISystemLanguage language)
    {
        var client = DispatchProxy.Create<IServerCertificates, CertificateEditorClient>();
        var stub = (CertificateEditorClient)(object)client;
        var vm = new CertificateManagerViewModel(client, new FirewallTestPermissions(), language, static () => true);
        var view = new CertificateRenewalRunsView { DataContext = vm };
        var window = new Window { Width = 296, Height = 340, Content = view };
        void Refresh()
        {
            vm.RefreshRenewalRunsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
        }
        string Label(string key) => CertificateLocalization.Resolve(language, "certificates." + key);
        try
        {
            window.Show();
            Refresh();
            Check(vm.RenewalRunsStatus.Resolve() == Label("renewal.empty"), "An empty renewal response has a distinct status.");
            var now = DateTimeOffset.UtcNow;
            var first = new CertificateRenewalRunDto(Guid.NewGuid(), now, null, true, 0, 0, 1, 0);
            var earlier = first with { RunId = Guid.NewGuid(), StartedAt = now.AddDays(-1), Automatic = false };
            stub.Runs = Task.FromResult<IReadOnlyList<CertificateRenewalRunDto>>([earlier, first]);
            Refresh();
            var grid = view.FindControl<DataGrid>("RunsGrid")!;
            grid.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            var id = view.FindControl<TextBox>("RunIdBox")!;
            var summary = view.FindControl<TextBlock>("RunSummary")!;
            Check(vm.SelectedRun?.Run == first && id.Text == first.RunId.ToString() && id.IsEffectivelyVisible
                && grid.Bounds.Width <= 296 && grid.Bounds.Height > 100, "The narrow renewal table selects the newest run and exposes its ID.");
            Check(summary.IsEffectivelyVisible && summary.Text!.Contains(Label("renewal.pending") + "\u00a01"),
                "The narrow renewal summary exposes pending work without horizontal scrolling.");
            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
                Dispatcher.UIThread.RunJobs();
            }
            grid.Focus();
            Press(Key.Enter, PhysicalKey.Enter);
            Check(id.IsFocused && id.IsReadOnly && id.SelectedText == first.RunId.ToString("D"),
                "Enter selects the exact renewal ID.");
            Press(Key.C, PhysicalKey.C, RawInputModifiers.Control);
            Check(window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == first.RunId.ToString("D"),
                "Copy keeps the full ID with no line breaks.");
            Press(Key.Escape, PhysicalKey.Escape);
            Check(grid.IsKeyboardFocusWithin && vm.SelectedRun?.Run == first, "Escape returns to the same run.");
            var updated = first with { CompletedAt = now, Pending = 0, Succeeded = 1, Failed = 2, Cancelled = 3 };
            stub.Runs = Task.FromResult<IReadOnlyList<CertificateRenewalRunDto>>([updated, earlier]);
            Refresh();
            Check(vm.SelectedRun?.Run == updated && grid.SelectedItem == vm.SelectedRun, "Refresh follows a completed renewal by ID.");
            Check(summary.Text!.Contains(Label("renewal.failed") + "\u00a02") &&
                summary.Text.Contains(Label("renewal.cancelled") + "\u00a03"), "Refresh updates the selected outcome counts.");
            using (var capture = new RenderTargetBitmap(new PixelSize(296, 340)))
            {
                capture.Render(window);
                capture.Save(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "certificates",
                    $"runs-{language.CurrentLanguage}.png"), PngBitmapEncoderOptions.Default);
            }
            window.Width = 980;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Check(!summary.IsEffectivelyVisible && vm.SelectedRun?.Run == updated, "A wide table avoids repeating its counts.");
            grid.Columns[0].Width = new DataGridLength(220);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Check(summary.IsEffectivelyVisible, "Widening a column restores the summary when counts move offscreen.");
            stub.Runs = Task.FromException<IReadOnlyList<CertificateRenewalRunDto>>(new IOException());
            Refresh();
            Check(vm.SelectedRun?.Run == updated && vm.RenewalRunsStatus.Resolve() == Label("status.stale"),
                "An interrupted read retains the last renewal results and marks them stale.");
            var pending = new TaskCompletionSource<IReadOnlyList<CertificateRenewalRunDto>>();
            stub.Runs = pending.Task;
            var loading = vm.RefreshRenewalRunsCommand.ExecuteAsync(null);
            vm.RefreshRenewalRunsCommand.Cancel();
            pending.SetResult([]);
            PumpUntil(() => loading.IsCompleted);
            Check(vm.SelectedRun?.Run == updated && !vm.IsRenewalRunsLoading, "Cancelled renewal reads ignore late responses.");
            stub.Runs = Task.FromException<IReadOnlyList<CertificateRenewalRunDto>>(new UnauthorizedAccessException());
            Refresh();
            Check(!vm.HasSelectedRun && vm.RenewalRuns.Count == 0 && vm.RenewalRunsStatus.Resolve() == Label("renewal.unavailable"),
                "A refused renewal read clears results and does not report an empty history.");
        }
        finally { window.Close(); }
    }

    private static void CheckOverview(ISystemLanguage language, CertificateDto target)
    {
        var client = DispatchProxy.Create<IServerCertificates, CertificateEditorClient>();
        var stub = (CertificateEditorClient)(object)client;
        var vm = new CertificateManagerViewModel(client, new FirewallTestPermissions(), language, static () => true);
        var today = DateTimeOffset.UtcNow;
        var first = target with { NotAfter = today.AddDays(1), PrimaryDomain = new string('x', 55) + ".example.test" };
        stub.Rows = [
            target with { Id = Guid.NewGuid(), NotAfter = today, Status = CertificateStatus.Revoked },
            .. Enumerable.Range(2, 18).Select(i => target with { Id = Guid.NewGuid(), PrimaryDomain = $"site-{i}.example.test", NotAfter = today.AddDays(i) }),
            first
        ];
        vm.StartAsync().GetAwaiter().GetResult();
        var view = CertificateManagerWorkspace.Create(vm, () => Task.CompletedTask, () => Task.CompletedTask, () => { });
        var window = new Window { Width = 320, Height = 640, Content = view };
        void Pump()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        try
        {
            window.Show();
            Pump();
            var rows = view.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.DataContext is CertificateExpiryRow).ToArray();
            Check(rows.Length == 5 && rows[0].DataContext is CertificateExpiryRow row && row.Certificate == first,
                "The compact overview orders unrevoked certificates by expiration.");
            var output = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "certificates");
            using var bitmap = new RenderTargetBitmap(new PixelSize(320, 640));
            bitmap.Render(window);
            bitmap.Save(Path.Combine(output, $"overview-{language.CurrentLanguage}.png"), PngBitmapEncoderOptions.Default);
            vm.CertificateFilter = "site-10";
            rows[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
            var grid = view.GetVisualDescendants().OfType<DataGrid>().Single();
            Check(!vm.HasCertificateFilter && grid.SelectedItem == first && grid.IsKeyboardFocusWithin,
                "Opening an expiry row selects its certificate and moves keyboard focus into the table.");
            window.Width = 1040;
            Pump();
            view.FindControl<Button>("OverviewButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
            view.FindControl<Button>("ListButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
            Check(view.GetVisualDescendants().OfType<DataGrid>().Single() == grid && grid.SelectedItem == first,
                "Switching pages and resizing preserves the certificate table and its selection.");
            void ClickSection(string name)
            {
                var button = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Pump();
            }
            vm.CertificateFilter = "site-10";
            var filtered = vm.VisibleCertificates.OfType<CertificateDto>().Single();
            vm.SelectedCertificate = filtered;
            Pump();
            ClickSection("OverviewButton");
            ClickSection("ListButton");
            Check(vm.CertificateFilter == "site-10" && grid.SelectedItem == filtered,
                "Sidebar navigation retains the current filter and selection.");
            ClickSection("OverviewButton");
            var added = first with { Id = Guid.NewGuid(), PrimaryDomain = "earlier.example.test", NotAfter = today };
            vm.Certificates.Add(added);
            Pump();
            CertificateDto FirstExpiry() => view.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible).Select(button => button.DataContext)
                .OfType<CertificateExpiryRow>().First().Certificate;
            Check(FirstExpiry() == added, "A newly available certificate appears in the overview without a reload.");
            vm.Certificates.Remove(added);
            Pump();
            Check(FirstExpiry() == first, "Removing a certificate immediately updates the expiry order.");
            ClickSection("ShowListButton");
            Check(!vm.HasCertificateFilter && vm.VisibleCertificates.Count == vm.Certificates.Count &&
                grid.SelectedItem == filtered, "View all restores the full list and preserves the selected certificate.");
            vm.CertificateFilter = "absent.example.invalid";
            Pump();
            ClickSection("OverviewButton");
            window.Width = 320;
            Pump();
            ClickSection("ShowListButton");
            Check(!vm.NoCertificateMatches && !vm.HasCertificateFilter && vm.SelectedCertificate is null &&
                vm.VisibleCertificates.Count == vm.Certificates.Count,
                "View all recovers an empty filtered list without selecting an unrelated certificate.");
        }
        finally { window.Close(); }
    }

    private static void CheckList(ISystemLanguage language, CertificateDto target)
    {
        var client = DispatchProxy.Create<IServerCertificates, CertificateEditorClient>();
        var stub = (CertificateEditorClient)(object)client;
        var vm = new CertificateManagerViewModel(client, new FirewallTestPermissions(), language, static () => true);
        var other = target with { Id = Guid.NewGuid(), PrimaryDomain = "other.example.test" };
        target = target with { PrimaryDomain = new string('a', 55) + ".example.test", FingerprintSha256 = new string('F', 64) };
        stub.Rows = [target, other];
        void Refresh() => vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Refresh();
        var view = new CertificateListView(() => Task.CompletedTask, () => Task.CompletedTask, () => { }) { DataContext = vm };
        var window = new Window { Width = 300, Height = 560, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var grid = view.FindControl<DataGrid>("CertificatesGrid")!;
            var actions = view.FindControl<StackPanel>("SelectionActions")!;
            grid.SelectedItem = target;
            Dispatcher.UIThread.RunJobs();
            Check(vm.SelectedCertificate == target && actions.IsVisible, "Certificate actions follow the table selection.");
            var domain = view.FindControl<TextBox>("SelectedDomain")!;
            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
                Dispatcher.UIThread.RunJobs();
            }
            var search = view.FindControl<TextBox>("CertificateSearch")!;
            grid.Focus();
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            window.KeyTextInput("other.example");
            Dispatcher.UIThread.RunJobs();
            Check(search.IsFocused && !actions.IsVisible && vm.VisibleCertificates.Count == 1 &&
                search.Bounds.Width > 120, "Ctrl+F filters the compact table without transferring actions.");
            Press(Key.Down, PhysicalKey.ArrowDown);
            Check(grid.IsKeyboardFocusWithin && vm.SelectedCertificate == other, "Down selects the first visible certificate.");
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            Check(search.SelectedText == "other.example", "Find selects the existing certificate filter.");
            window.KeyTextInput("not-present");
            Dispatcher.UIThread.RunJobs();
            Check(vm.NoCertificateMatches && !grid.IsVisible && !actions.IsVisible, "No match hides the table and actions.");
            Check(vm.ListStatusText.Resolve().Contains("0") && vm.ListStatusText.Resolve().Contains("2") &&
                !vm.StatusText.Resolve().Contains("0"), "Only the list reports the filtered count.");
            using (var capture = new RenderTargetBitmap(new PixelSize(300, 560)))
            {
                capture.Render(window);
                capture.Save(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "certificates",
                    $"search-{language.CurrentLanguage}.png"), PngBitmapEncoderOptions.Default);
            }
            Press(Key.Escape, PhysicalKey.Escape);
            Check(grid.IsVisible && search.IsFocused && !vm.HasSelectedCertificate, "Escape clears the query only.");
            grid.SelectedItem = target;
            Dispatcher.UIThread.RunJobs();
            foreach (var width in new[] { 300, 860 })
            {
                window.Width = width;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Check(grid.Bounds.Height >= 110 && grid.Bounds.Width <= width &&
                    view.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)
                        .All(b => b.TranslatePoint(default, view)!.Value.X + b.Bounds.Width <= width + 1),
                    $"Certificate table and actions fit {width} DIP.");
                Check(domain.IsReadOnly && domain.Text == target.PrimaryDomain && domain.Bounds.Width <= width &&
                    (width > 300 || domain.Bounds.Height > 40), "Long primary domains wrap above certificate actions.");
                grid.Focus();
                Press(Key.L, PhysicalKey.L, RawInputModifiers.Control);
                Check(domain.IsFocused && domain.SelectedText == target.PrimaryDomain, "Ctrl+L selects the exact certificate domain.");
                Press(Key.C, PhysicalKey.C, RawInputModifiers.Control);
                Check(window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == target.PrimaryDomain,
                    "Copy retains the domain suffix without adding line breaks.");
                Press(Key.Escape, PhysicalKey.Escape);
                Check(grid.IsKeyboardFocusWithin && vm.SelectedCertificate == target, "Escape restores the selected certificate.");
                var fingerprint = view.FindControl<TextBox>("SelectedFingerprint")!;
                Check(fingerprint.IsReadOnly && fingerprint.Bounds.Width <= width &&
                    (width > 300 || fingerprint.Bounds.Height > 40), "The SHA-256 fingerprint wraps in compact details.");
                fingerprint.Focus();
                Press(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                Press(Key.C, PhysicalKey.C, RawInputModifiers.Control);
                Check(window.Clipboard.TryGetTextAsync().GetAwaiter().GetResult() == target.FingerprintSha256,
                    "Copy preserves the full SHA-256 fingerprint.");
                Press(Key.Escape, PhysicalKey.Escape);
                Check(grid.IsKeyboardFocusWithin, "Escape returns from the fingerprint to the list.");
                var output = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "certificates");
                Directory.CreateDirectory(output);
                using var bitmap = new RenderTargetBitmap(new PixelSize(width, 560));
                bitmap.Render(window);
                bitmap.Save(Path.Combine(output, $"list-{language.CurrentLanguage}-{width}.png"));
            }
            grid.Focus();
            window.KeyPress(Avalonia.Input.Key.Down, default, Avalonia.Input.PhysicalKey.ArrowDown, null);
            window.KeyRelease(Avalonia.Input.Key.Down, default, Avalonia.Input.PhysicalKey.ArrowDown, null);
            Dispatcher.UIThread.RunJobs();
            Check(vm.SelectedCertificate == other && domain.Text == other.PrimaryDomain, "Keyboard navigation updates the certificate action target and domain.");
            grid.SelectedItem = target;
            stub.ListFailure = new HttpRequestException("offline");
            Refresh();
            Check(vm.IsListStale && vm.SelectedCertificate == target && !vm.DeleteCommand.CanExecute(null)
                && !vm.RenewCommand.CanExecute(null), "Offline rows stay readable without allowing changes.");
            stub.ListFailure = null;
            vm.CertificateFilter = "aaaaa";
            var updated = target with { FingerprintSha256 = "updated" };
            stub.Rows = [other, updated];
            Refresh();
            Dispatcher.UIThread.RunJobs();
            Check(!vm.IsListStale && ReferenceEquals(grid.SelectedItem, updated) && vm.DeleteCommand.CanExecute(null),
                "Refresh restores selection by certificate ID after reordering.");
            stub.Rows = [other, updated with { PrimaryDomain = "renamed.test" }];
            Refresh();
            Dispatcher.UIThread.RunJobs();
            Check(vm.NoCertificateMatches && !vm.HasSelectedCertificate && !actions.IsVisible,
                "A refreshed certificate outside the filter cannot remain an action target.");
            vm.CertificateFilter = string.Empty;
            grid.SelectedItem = other;
            Dispatcher.UIThread.RunJobs();
            stub.ListFailure = new HttpRequestException("denied", null, System.Net.HttpStatusCode.Forbidden);
            Refresh();
            Dispatcher.UIThread.RunJobs();
            Check(!actions.IsVisible && !vm.HasSelectedCertificate && vm.Certificates.Count == 0,
                "A permission refusal removes cached certificates and selection actions.");
        }
        finally { window.Close(); }
    }

    public static void ConfirmSelection(ISystemLanguage language)
    {
        var client = DispatchProxy.Create<IServerCertificates, CertificateEditorClient>();
        var stub = (CertificateEditorClient)(object)client;
        var vm = new CertificateManagerViewModel(client, new FirewallTestPermissions(), language, static () => true);
        var target = new CertificateDto(Guid.NewGuid(), "api.example.test", ["api.example.test"], null,
            null, null, null, null, CertificateStatus.Active, CertificateChallengeType.Dns01,
            CertificateKeyAlgorithm.EcdsaP256, null, null, null, null, DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow, FingerprintSha256: "AB:CD:EF");
        var revision = new string('A', 64);
        stub.Detail = target with { DeletionReview = new(revision, 3, true, true) };
        vm.SelectedCertificate = target with { Kind = CertificateKind.Imported };
        Check(!vm.RenewCommand.CanExecute(null) && !vm.RevokeCommand.CanExecute(null) &&
              vm.DeleteCommand.CanExecute(null), "Imported leaf must remain removable without any ACME authority.");
        var notice = CertificateLocalization.Resolve(language, "certificates.renewal.imported", "");
        Check(!string.IsNullOrWhiteSpace(notice) && vm.SelectedRenewalText == notice,
            "Imported leaf needs a localized manual replacement notice.");
        vm.SelectedCertificate = target;
        Check(vm.RenewCommand.CanExecute(null) && vm.RevokeCommand.CanExecute(null),
            "Switching from an imported leaf left ACME actions disabled.");
        CheckList(language, target);
        CheckOverview(language, target);
        CheckRuns(language);
        CheckEditorLayout(language);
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
        var review = new CertificateUninstallReview("uplan-" + Guid.NewGuid().ToString("N"), target.Id, target.PrimaryDomain,
            target.FingerprintSha256!, stub.Detail.DeletionReview!, DateTimeOffset.UtcNow.AddMinutes(4).ToUnixTimeSeconds(), new string('B', 64));
        var code = $"crt-{target.Id:N}-{new string('c',64)}";
        stub.UninstallGrant = new(review.PlanId, target.Id, code, DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds));
        var shown = 0;
        vm.Certificates.Add(target);
        vm.SelectedCertificate = target;
        vm.ShowUninstallAuthorizationAsync = (grants, current) =>
        {
            var grant = grants.Single();
            if (grant.AuthorizationId == code && current() && !vm.DeleteCommand.CanExecute(null)) shown++;
            return Task.CompletedTask;
        };
        vm.ConfirmCertificateActionAsync = (_, message, _) => Task.FromResult(message.Contains(review.PlanId) &&
            message.Contains(target.PrimaryDomain) && message.Contains(target.FingerprintSha256!) && !message.Contains(code));
        foreach (var invalid in new[] { review with { FingerprintSha256 = "other" }, review with { ExpiresUnixSeconds = 1 },
            review with { CertificateId = Guid.NewGuid() }, review with { Proof = "" } })
        {
            stub.UninstallReview = invalid;
            vm.AuthorizeUninstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(stub.UninstallRequest == null && shown == 0, "An invalid certificate review reached authorization.");
        }
        stub.UninstallReview = review;
        vm.AuthorizeUninstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.UninstallRequest == new CertificateUninstallRequest(review, true) && shown == 1 &&
            stub.Revoked == code && stub.Calls == 0 && !vm.IsLoading, "A certificate grant must close and revoke without deletion.");
        stub.Revoked = null;
        stub.UninstallGrant = stub.UninstallGrant with { PlanId = "uplan-" + Guid.NewGuid().ToString("N") };
        vm.AuthorizeUninstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(shown == 1 && stub.Revoked == code, "A mismatched plan was displayed or left active.");
        stub.UninstallRequest = null;
        vm.ConfirmCertificateActionAsync = (_, _, _) =>
        {
            vm.SelectedCertificate = target with { Id = Guid.NewGuid() };
            return Task.FromResult(true);
        };
        vm.AuthorizeUninstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.UninstallRequest == null && shown == 1, "A changed certificate selection reached authorization.");
        vm.SelectedCertificate = target;
        var other = target with { Id = Guid.NewGuid(), PrimaryDomain = "second.example.test", FingerprintSha256 = "CA:FE" };
        var second = review with { PlanId = "uplan-" + Guid.NewGuid().ToString("N"), CertificateId = other.Id,
            PrimaryDomain = other.PrimaryDomain, FingerprintSha256 = other.FingerprintSha256! };
        var otherCode = $"crt-{other.Id:N}-{new string('b', 64)}";
        stub.SecondReview = second;
        stub.SecondGrant = new(second.PlanId, other.Id, otherCode, DateTimeOffset.FromUnixTimeSeconds(second.ExpiresUnixSeconds));
        stub.UninstallGrant = stub.UninstallGrant with { PlanId = review.PlanId };
        stub.Revocations.Clear();
        vm.Certificates.Add(other);
        vm.SelectedCertificate = target;
        void RunBatch() => vm.AuthorizeUninstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        vm.PickUninstallCertificatesAsync = (_, _) => Task.FromResult<CertificateDto[]?>([other, other]);
        RunBatch();
        Check(stub.UninstallRequest == null, "Duplicate leaf reached issuance.");
        vm.PickUninstallCertificatesAsync = (items, current) =>
        {
            CertificateDto[]? picks = null;
            var picker = CertificatePackageApp.UninstallPicker(items, key => CertificateLocalization.Resolve(language, key),
                current, rows => picks = rows, () => { });
            RecordUninstallHandoffChecks.Choose(picker, [Array.IndexOf(items, other), Array.IndexOf(items, target)], items.Length);
            return Task.FromResult(picks);
        };
        var confirmations = new List<string>();
        var cancelLast = true;
        vm.ConfirmCertificateActionAsync = (_, message, _) =>
        {
            confirmations.Add(message.Contains(second.PlanId) ? second.PlanId : review.PlanId);
            return Task.FromResult(!cancelLast || message.Contains(second.PlanId));
        };
        RunBatch();
        Check(stub.UninstallRequest == null && confirmations.SequenceEqual([second.PlanId, review.PlanId]),
            "Selection order and confirmation of all certificates are required before elevation.");
        cancelLast = false;
        vm.ShowUninstallAuthorizationAsync = (grants, current) =>
        {
            shown++;
            if (current() && grants.Select(g => g.AuthorizationId).SequenceEqual([otherCode, code])) shown++;
            return Task.CompletedTask;
        };
        stub.LoseLastReply = true;
        RunBatch();
        Check(shown == 1 && stub.Revocations.SequenceEqual([otherCode]) &&
            vm.StatusText.Resolve() == CertificateLocalization.Resolve(language, "certificates.uninstall_uncertain"), "Lost last reply exposed a partial certificate batch.");
        stub.LoseLastReply = false;
        stub.Revocations.Clear();
        stub.FailRevocation = otherCode;
        RunBatch();
        Check(shown == 3 && stub.Revocations.SequenceEqual([otherCode, code]) && stub.Calls == 0 &&
            vm.StatusText.Resolve() == CertificateLocalization.Resolve(language, "certificates.uninstall_uncertain"), "Revocation failure skipped a certificate.");
        Console.WriteLine("PASS desktop certificate ordered picker, cancel before elevation, lost last reply and independent revocation");
        vm.Certificates.Remove(other);
        vm.SelectedCertificate = target;
        vm.ConfirmCertificateActionAsync = (_, _, _) => Task.FromResult(true);
        stub.Pending.SetResult(new(Guid.NewGuid(), target.Id, "delete", CertificateOperationState.Failed,
            "failed", null, null, null));
        vm.DeleteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.Calls == 1 && Equals(stub.Request, target.Id) && stub.Deletion == new DeleteCertificateRequest(true, revision),
            "Confirmation submits exactly the reviewed certificate.");
        foreach (var invalid in new[] { target, stub.Detail with { FingerprintSha256 = "CHANGED" } })
        {
            vm.SelectedCertificate = target;
            stub.Detail = invalid;
            vm.ConfirmCertificateActionAsync = (_, _, _) => throw new InvalidOperationException("Confirmed unreviewed material.");
            vm.DeleteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(stub.Calls == 1, "Missing or changed material was submitted.");
        }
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
    public TaskCompletionSource<CertificatePreflightResultDto> Preflight = new();
    public TaskCompletionSource<CertificateOperationDto> Pending = new();
    public Task<IReadOnlyList<CertificateRenewalRunDto>> Runs = Task.FromResult<IReadOnlyList<CertificateRenewalRunDto>>([]);
    public IReadOnlyList<CertificateDto> Rows = [];
    public CertificateDto? Detail;
    public CertificateUninstallReview? UninstallReview;
    public CertificateUninstallRequest? UninstallRequest;
    public CertificateUninstallAuthorization? UninstallGrant;
    public string? Revoked;
    public CertificateUninstallReview? SecondReview;
    public CertificateUninstallAuthorization? SecondGrant;
    public bool LoseLastReply;
    public string? FailRevocation;
    public List<string> Revocations { get; } = [];
    public DeleteCertificateRequest? Deletion;
    public Exception? ListFailure;
    public object? Request;
    public int Calls;
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == "PreflightAsync") return Preflight.Task;
        if (method.Name == "GetAsync") return Task.FromResult(Detail);
        if (method.Name == "ReviewUninstallAsync")
            return Task.FromResult((Guid)args![0]! == SecondReview?.CertificateId ? SecondReview : UninstallReview);
        if (method.Name == "AuthorizeUninstallAsync")
        {
            UninstallRequest = (CertificateUninstallRequest)args![0]!;
            if (UninstallRequest.Review == SecondReview) return Task.FromResult(SecondGrant);
            if (LoseLastReply) throw new IOException();
            return Task.FromResult(UninstallGrant);
        }
        if (method.Name == "RevokeUninstallAsync")
        {
            Revoked = ((RevokeCertificateUninstallRequest)args![0]!).AuthorizationId;
            Revocations.Add(Revoked);
            return Task.FromResult(Revoked != FailRevocation);
        }
        if (method.Name == "DeleteAsync") Deletion = (DeleteCertificateRequest)args![1]!;
        if (method.Name == "ListRenewalRunsAsync") return Runs;
        if (method.Name == "ListAsync")
            return ListFailure is null ? Task.FromResult(Rows) : Task.FromException<IReadOnlyList<CertificateDto>>(ListFailure);
        if (method.Name is not ("RequestAsync" or "CreateSelfSignedAsync" or "DeleteAsync" or "RevokeAsync")) throw new NotSupportedException(method.Name);
        Request = args![0];
        Calls++;
        return Pending.Task;
    }
}

public class CertificateCancellationClient : DispatchProxy
{
    public CertificateOperationDto Operation = new(Guid.NewGuid(), Guid.NewGuid(), "create-self-signed", CertificateOperationState.Running, "running", null, null, null);
    public TaskCompletionSource<CertificateOperationDto?> Read = new();
    public int CancelCalls, ReadCalls, ListCalls;
    public CertificateOperationDto? CancelReply;
    public Guid CancelledId;
    public CancellationToken ObservationToken;
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        "CreateSelfSignedAsync" => Task.FromResult(Operation),
        "CancelOperationAsync" => Cancel(args!),
        "GetOperationAsync" => Observe(args!),
        "ListAsync" => List(),
        _ => throw new NotSupportedException(method.Name),
    };
    private Task<IReadOnlyList<CertificateDto>> List()
    { ListCalls++; return Task.FromResult<IReadOnlyList<CertificateDto>>([]); }
    private Task<CertificateOperationDto?> Cancel(object?[] args)
    { CancelCalls++; CancelledId = (Guid)args[0]!; return Task.FromResult<CertificateOperationDto?>(CancelReply ?? Operation with { Stage = "cancel-requested" }); }
    private Task<CertificateOperationDto?> Observe(object?[] args)
    { ReadCalls++; ObservationToken = (CancellationToken)args[1]!; return Read.Task; }
}
