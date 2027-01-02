using Microsoft.Extensions.DependencyInjection;
using Avalonia.LogicalTree;
using RelaxKonOS.App.ApplicationDeployments.ViewModels;
using RelaxKonOS.App.ApplicationDeployments;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.AppPermissions;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.ApplicationDeployments;
using RelaxKonOS.App.ApplicationDeployments.Views;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.WindowManager;
using AppContext = System.AppContext;

internal static class ApplicationDeploymentsWorkspaceChecks
{
    private static string DeploymentLabel(string key) => ApplicationDeploymentsLocalization.Resolve(
        RelaxKonOS.Client.App.Services.GetRequiredService<RelaxKonOS.Client.Services.LocalizationService>(), key, key);

    private sealed class SdkUploadProgress : IProgress<DeploymentUploadProgress>
    {
        public int Count { get; private set; }
        public void Report(DeploymentUploadProgress value) => Count++;
    }

    private sealed class CallbackQueue : SynchronizationContext
    {
        private readonly Queue<Action> _pending = new();
        public override void Post(SendOrPostCallback callback, object? state) => _pending.Enqueue(() => callback(state));
        public void Drain() { while (_pending.TryDequeue(out var callback)) callback(); }
    }

    public static async Task CheckSdkAsync()
    {
        var id = new RelaxKonOS.Core.Applications.AppId("relaxkonos.application-deployments");
        var permissions = new CertificateCapabilityChecks.Permission(id.Value);
        var auth = DispatchProxy.Create<IAuthSession, ProxyServerScopeAuthFixture>();
        var session = (ProxyServerScopeAuthFixture)(object)auth;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "deployment-sdk-memory.json"));
        using var lifetime = new CancellationTokenSource();
        var transport = DispatchProxy.Create<IServerApplicationDeployments, DeploymentHostStub>();
        var stub = (DeploymentHostStub)(object)transport;
        IServerApplicationDeployments sdk = new ServerApplicationDeploymentsCapability(id, permissions,
            new ExternalServerConnection(memory.Capture(auth)), transport, lifetime.Token);

        await RejectAsync<UnauthorizedAccessException>(() => sdk.ListApplicationsAsync());
        permissions.Granted.Add(AppPermissions.ServerApplicationDeploymentsRead);
        await sdk.ListApplicationsAsync();
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ListDefinitionBackupsAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ReviewCatalogUninstallAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.AuthorizeCatalogUninstallAsync(Guid.NewGuid(), null!));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.RevokeCatalogUninstallAsync("grant"));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ListRetainedVolumesAsync());
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ReviewRetainedVolumeAsync(Guid.NewGuid(), "content"));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ApplyRetainedVolumeAsync(Guid.NewGuid(), "content", null!));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.GetRetainedVolumeReceiptAsync(Guid.NewGuid(), "content", "plan"));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ReviewCatalogRemovalAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ApplyCatalogRemovalAsync(Guid.NewGuid(), null!));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.GetCatalogRemovalReceiptAsync(Guid.NewGuid(), "plan"));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ReviewDefinitionBackupRemovalAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ReviewDefinitionBackupUninstallAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.AuthorizeDefinitionBackupUninstallAsync(Guid.NewGuid(), null!));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.RevokeDefinitionBackupUninstallAsync("invalid"));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ApplyDefinitionBackupRemovalAsync(Guid.NewGuid(), null!));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.GetDefinitionBackupRemovalReceiptAsync(Guid.NewGuid(), "plan"));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ExportDescriptorAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.RestoreDescriptorAsync(Guid.NewGuid(), new([1], true), "fixture"));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.UploadArchiveAsync("fixture.zip", Stream.Null));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.InstallCatalogAsync(null!, "fixture"));
        permissions.Granted.Add(AppPermissions.ServerApplicationDeploymentsManage);
        await sdk.InstallCatalogAsync(null!, "fixture");

        var export = new TaskCompletionSource<DeploymentDescriptorBackup>(TaskCreationOptions.RunContinuationsAsynchronously);
        stub.PendingExport = export.Task;
        var pending = sdk.ExportDescriptorAsync(Guid.NewGuid());
        if (pending.IsCompleted || stub.Exports != 1) throw new InvalidOperationException("Expected a pending export.");
        session.Role = RelaxKonOS.Protocol.Workspace.DeviceRole.Observer;
        export.SetResult(new([1]));
        await RejectAsync<UnauthorizedAccessException>(() => pending);
        await sdk.ListApplicationsAsync();
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ListDefinitionBackupsAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ReviewCatalogUninstallAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.AuthorizeCatalogUninstallAsync(Guid.NewGuid(), null!));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.RevokeCatalogUninstallAsync("grant"));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ListRetainedVolumesAsync());
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ReviewRetainedVolumeAsync(Guid.NewGuid(), "content"));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ApplyRetainedVolumeAsync(Guid.NewGuid(), "content", null!));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.GetRetainedVolumeReceiptAsync(Guid.NewGuid(), "content", "plan"));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ReviewCatalogRemovalAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ApplyCatalogRemovalAsync(Guid.NewGuid(), null!));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.GetCatalogRemovalReceiptAsync(Guid.NewGuid(), "plan"));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ReviewDefinitionBackupRemovalAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ReviewDefinitionBackupUninstallAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.AuthorizeDefinitionBackupUninstallAsync(Guid.NewGuid(), null!));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.RevokeDefinitionBackupUninstallAsync("invalid"));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ApplyDefinitionBackupRemovalAsync(Guid.NewGuid(), null!));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.GetDefinitionBackupRemovalReceiptAsync(Guid.NewGuid(), "plan"));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ExportDescriptorAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.RestoreDescriptorAsync(Guid.NewGuid(), new([1], true), "fixture"));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.UploadArchiveAsync("fixture.zip", Stream.Null));
        await RejectAsync<UnauthorizedAccessException>(() => sdk.InstallCatalogAsync(null!, "fixture"));
        if (stub.Exports != 1 || stub.Rebinds != 0) throw new InvalidOperationException("Observer request reached transport.");
        session.Role = RelaxKonOS.Protocol.Workspace.DeviceRole.Controller;
        await sdk.ExportDescriptorAsync(Guid.NewGuid());
        await sdk.InstallCatalogAsync(null!, "fixture");
        stub.Seed(busy: true);
        var active = stub.ActiveOperation!;
        var snapshot = stub.Snapshots[active.ApplicationId];
        var wrong = Guid.NewGuid();
        foreach (var invalid in new[]
        {
            snapshot with { Application = snapshot.Application with { Id = wrong } },
            snapshot with { Revisions = [snapshot.Revisions[0] with { ApplicationId = wrong }] },
            snapshot with { Operations = [active with { ApplicationId = wrong }] },
            snapshot with { ActiveOperation = active with { ApplicationId = wrong } }
        })
        {
            stub.NextSnapshot = Task.FromResult<ApplicationDeploymentSnapshotDto?>(invalid);
            await RejectAsync<InvalidOperationException>(() => sdk.GetSnapshotAsync(active.ApplicationId));
        }
        await sdk.GetSnapshotAsync(active.ApplicationId);
        await RejectAsync<InvalidOperationException>(() => sdk.GetOperationAsync(wrong));
        await RejectAsync<InvalidOperationException>(() => sdk.GetActiveOperationAsync(wrong));
        await RejectAsync<InvalidOperationException>(() => sdk.CancelOperationAsync(wrong, "fixture"));
        await RejectAsync<InvalidOperationException>(() => sdk.GetOperationDiagnosticsAsync(wrong));
        await sdk.GetOperationAsync(active.OperationId);
        await sdk.CancelOperationAsync(active.OperationId, "fixture");
        await sdk.GetOperationDiagnosticsAsync(active.OperationId);
        Console.WriteLine("PASS deployment aggregate, operation, diagnostic and cancel reply targets.");
        stub.AcceptedDeployment = active with { Kind = DeploymentOperationKind.Stop };
        await RejectAsync<InvalidOperationException>(() => sdk.DeployAsync(active.ApplicationId, null!, "test"));
        await RejectAsync<InvalidOperationException>(() => sdk.UpdateCatalogAsync(active.ApplicationId, null!, "test"));
        await RejectAsync<InvalidOperationException>(() => sdk.RollbackAsync(active.ApplicationId, null!, "test"));
        await RejectAsync<InvalidOperationException>(() => sdk.ReinstallCatalogAsync(active.ApplicationId, null!, "test"));
        await RejectAsync<InvalidOperationException>(() => sdk.DeleteAsync(active.ApplicationId, null!, "test"));
        await RejectAsync<InvalidOperationException>(() => sdk.LifecycleAsync(active.ApplicationId, "restart", new(snapshot.Application.UpdatedAt), "test"));
        await sdk.LifecycleAsync(active.ApplicationId, "stop", new(snapshot.Application.UpdatedAt, Confirmed: true), "test");
        stub.AcceptedDeployment = null;
        Console.WriteLine("PASS deployment SDK rejects same-application foreign actions and accepts the requested stop.");

        var liveAuth = DispatchProxy.Create<IAuthSession, DeploymentRefreshFixture>();
        var refresh = (DeploymentRefreshFixture)(object)liveAuth;
        refresh.Login = new SessionDto(Guid.NewGuid(), liveAuth.CurrentWorkspace!.Id, Guid.NewGuid(),
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SessionStatus.Active, liveAuth.CurrentUser!.Id, "fixture", DateTimeOffset.UtcNow);
        refresh.Device = new(refresh.Login.DeviceId, "test", "windows", "1", null);
        var originalLogin = new DeploymentLogSession(liveAuth, CancellationToken.None);
        var waiting = originalLogin.AccessTokenAsync();
        if (waiting.IsCompleted) throw new InvalidOperationException("Expected pending token refresh.");
        refresh.Login = refresh.Login with { Id = Guid.NewGuid() };
        refresh.Refresh.SetResult("synthetic");
        if (await waiting is not null || await originalLogin.AccessTokenAsync() is not null || refresh.Requests != 1)
            throw new InvalidOperationException("A replacement login supplied credentials to an old hub.");
        var freshLogin = new DeploymentLogSession(liveAuth, CancellationToken.None);
        if (await freshLogin.AccessTokenAsync() != "synthetic") throw new InvalidOperationException("New login blocked.");
        var matchingDevice = refresh.Device;
        refresh.Device = matchingDevice with { Id = Guid.NewGuid() };
        if (await freshLogin.AccessTokenAsync() is not null || refresh.Requests != 2)
            throw new InvalidOperationException("A replacement device supplied credentials to an old hub.");
        refresh.Device = matchingDevice;
        refresh.ServiceId = "https://replacement.invalid";
        if (await freshLogin.AccessTokenAsync() is not null || refresh.Requests != 2)
            throw new InvalidOperationException("A replacement endpoint supplied credentials to an old hub.");
        refresh.ServiceId = "http://fixture.invalid";
        refresh.Refresh = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var stop = new CancellationTokenSource())
        {
            var cancelling = new DeploymentLogSession(liveAuth, stop.Token).AccessTokenAsync();
            stop.Cancel();
            await RejectAsync<OperationCanceledException>(() => cancelling.WaitAsync(TimeSpan.FromSeconds(2)));
            if (!refresh.Refresh.TrySetResult("synthetic")) throw new InvalidOperationException("Shared refresh was cancelled.");
        }
        Console.WriteLine("PASS deployment token refresh rejects replacement session, device and endpoint, cancellation detaches the waiter.");

        var upload = new TaskCompletionSource<DeploymentStagedFileDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        stub.Upload = upload.Task;
        var progress = new SdkUploadProgress();
        var staged = sdk.UploadArchiveAsync("fixture.zip", Stream.Null, progress);
        stub.UploadProgress!.Report(new(0, 1, TimeSpan.Zero));
        if (progress.Count != 1) throw new InvalidOperationException("Missing initial upload progress.");
        permissions.Granted.Remove(AppPermissions.ServerApplicationDeploymentsManage);
        permissions.Revision++;
        permissions.Granted.Add(AppPermissions.ServerApplicationDeploymentsManage);
        permissions.Revision++;
        await RejectAsync<UnauthorizedAccessException>(() =>
        {
            stub.UploadProgress.Report(new(1, 1, TimeSpan.Zero));
            return Task.CompletedTask;
        });
        upload.SetResult(new("ref", "fixture.zip", 1, DateTimeOffset.UtcNow.AddMinutes(1)));
        await RejectAsync<UnauthorizedAccessException>(() => staged);
        if (progress.Count != 1) throw new InvalidOperationException("Stale upload progress escaped.");
        using var source = new MemoryStream([1, 2, 3]);
        var noProgress = new TaskCompletionSource<DeploymentStagedFileDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        stub.Upload = noProgress.Task;
        var pendingArchive = sdk.UploadArchiveAsync("fixture.zip", source);
        permissions.Revision++;
        await RejectAsync<UnauthorizedAccessException>(() => stub.UploadSource!.ReadAsync(new byte[1]).AsTask());
        if (source.Position != 0) throw new InvalidOperationException("An expired grant read from the source.");
        noProgress.SetResult(await upload.Task);
        await RejectAsync<UnauthorizedAccessException>(() => pendingArchive);
        await sdk.UploadArchiveAsync("fixture.zip", source);
        Console.WriteLine("PASS deployment SDK blocked an expired archive reader without progress callbacks.");

        var operation = Guid.NewGuid();
        var received = 0;
        var connected = 0;
        var ended = 0;
        var queue = new CallbackQueue();
        var previous = SynchronizationContext.Current;
        IAsyncDisposable subscription;
        try
        {
            SynchronizationContext.SetSynchronizationContext(queue);
            subscription = sdk.WatchLogs(operation, _ => received++, state =>
            {
                if (state == DeploymentLogConnectionState.AccessEnded) ended++;
                else connected++;
            });
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        stub.Receive!(new(Guid.NewGuid(), 1, [], false));
        stub.Receive(new(operation, 2, [], false));
        stub.ConnectionChanged!(DeploymentLogConnectionState.Live);
        queue.Drain();
        if (received != 1 || connected != 1) throw new InvalidOperationException("Bad deployment log target.");
        stub.Receive(new(operation, 3, [], false));
        stub.ConnectionChanged(DeploymentLogConnectionState.Connecting);
        permissions.Granted.Remove(AppPermissions.ServerApplicationDeploymentsRead);
        permissions.Revision++;
        permissions.Granted.Add(AppPermissions.ServerApplicationDeploymentsRead);
        permissions.Revision++;
        queue.Drain();
        stub.Receive(new(operation, 4, [], false));
        if (!stub.LogToken.IsCancellationRequested || received != 1 || connected != 1 || ended != 1)
            throw new InvalidOperationException("Old deployment stream survived permission replacement.");
        await subscription.DisposeAsync();
        await using (sdk.WatchLogs(operation, _ => received++, _ => connected++))
            stub.Receive!(new(operation, 5, [], false));
        stub.Receive!(new(operation, 6, [], false));
        if (received != 2) throw new InvalidOperationException("Disposed stream remained live.");
        Console.WriteLine("PASS deployment grant replacement rejects upload result, progress, queued and late log callbacks.");
        session.ServiceId = "http://replacement.invalid";
        await RejectAsync<InvalidOperationException>(() => sdk.ListApplicationsAsync());
        lifetime.Cancel();
        await RejectAsync<OperationCanceledException>(() => sdk.ListApplicationsAsync());
        await DeploymentReconnectChecks.RunAsync();
        Console.WriteLine("Application deployment SDK scope checks passed.");

        static async Task RejectAsync<T>(Func<Task> call) where T : Exception
        {
            try { await call(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Expected {typeof(T).Name}.");
        }
    }

    private static void CheckAccess(ShellSettings settings, string language)
    {
        var entry = new ApplicationDeploymentsPackageApp();
        var permissions = new CertificateCapabilityChecks.Permission(entry.Manifest.Id.Value);
        var navigation = new PackageNavigationProbe(permissions) { Accept = true };
        var auth = DispatchProxy.Create<IAuthSession, DesktopDistributionAuth>();
        var session = (DesktopDistributionAuth)(object)auth;
        var memory = new UsageMemoryStore(Path.Combine(AppContext.BaseDirectory, "preview-qa", "deployment-access.json"));
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        var canvas = new Canvas { Width = 320, Height = 220 };
        windows.Attach(canvas);
        var host = new Window { Width = 320, Height = 220, Content = canvas };
        var client = DispatchProxy.Create<IServerApplicationDeployments, DeploymentHostStub>();
        ((DeploymentHostStub)(object)client).Seed();
        var factory = new ExternalAppContextFactory(permissions, navigation,
            RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>(), settings, null!, auth, null!,
            windows, null!, null!, new SshDesktopSession(null!, settings), null!, null!, null!, null!, navigation,
            memory, null!, null!, null!, null!, applicationDeployments: client);
        ApplicationDeploymentsLoginRequiredView Open(string reason, IExternalAppContext? context = null)
        {
            entry.ActivateAsync(context ?? factory.Create(entry.Manifest)).GetAwaiter().GetResult();
            Pump(host);
            var view = (ApplicationDeploymentsLoginRequiredView)windows.Windows.Single().View.Content!;
            Check(view.FindControl<TextBlock>("Notice")!.Text == DeploymentLabel("application_deployments." + reason),
                language + " deployment access: " + reason);
            CheckNoLeakedKeys(view, language + " access");
            return view;
        }
        void Click(Control view, string name)
        {
            view.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(host);
        }
        try
        {
            host.Show();
            session.State = AuthSessionState.Unauthenticated;
            var login = Open("login_required");
            Check(!login.FindControl<Button>("SettingsButton")!.IsVisible, "Sign-in does not request app permissions.");
            Click(login, "RetryButton");
            Check(windows.Windows.Count == 0 && navigation.Request?.Uri == RelaxKonOsActivationUris.LaunchApplication(entry.Manifest.Id),
                "Retry releases the single-window instance and requests a fresh deployment context.");
            session.State = AuthSessionState.Authenticated;
            var stale = factory.Create(entry.Manifest);
            session.ServiceId = "http://replacement.invalid";
            Click(Open("session_changed", stale), "CloseButton");
            session.Server = new ServerDescriptorDto(HostPlatformKind.Linux, []);
            Click(Open("status.endpoint_unavailable"), "CloseButton");
            session.Server = new ServerDescriptorDto(HostPlatformKind.Linux, [ServerCapabilities.ApplicationDeployments]);
            var denied = Open("access.read");
            var owner = windows.Windows.Single();
            Click(denied, "SettingsButton");
            Click(denied, "RetryButton");
            Check(navigation.SettingsApp == entry.Manifest.Id && owner.View.Content == denied,
                "Denied retry keeps the notice and opens only the deployment permission settings.");
            permissions.Granted.Add(AppPermissions.ServerApplicationDeploymentsRead);
            Click(denied, "RetryButton");
            Check(windows.Windows.Single() == owner && owner.View.Content is ApplicationDeploymentsWorkspace
                { DataContext: ApplicationDeploymentsViewModel { CanManage: false, CanRead: true, HasApplications: true } },
                "Read permission resumes in the same window without granting write access.");
        }
        finally
        {
            foreach (var window in windows.Windows.ToArray()) windows.ForceClose(window);
            host.Close();
        }
    }

    public static void Run(ShellSettings settings)
    {
        var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "application-deployments");
        Directory.CreateDirectory(output);
        var languageBefore = settings.Language;
        var appearanceBefore = settings.Appearance;
        try
        {
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = language;
                Dispatcher.UIThread.RunJobs();
                CheckAccess(settings, language);
                Wide(language, output);
                RetainedActions(language);
            }
            Narrow(settings, output);
            VerifyDeploymentLogs();
            VerifyObservationTargets();
            VerifyWizardWithdrawal();
            Console.WriteLine("PASS deployment observation target checks complete.");
            VerifyDeleteConfirmation();
            var switching = Model(out var host);
            var late = new TaskCompletionSource<ApplicationDeploymentSnapshotDto?>();
            host.NextSnapshot = late.Task;
            switching.SelectedApplication = switching.Applications[1];
            switching.SelectedApplication = switching.Applications[0];
            late.SetResult(host.Snapshots[switching.Applications[1].Id]);
            Dispatcher.UIThread.RunJobs();
            Check(switching.Revisions.Count == 2 && switching.Operations.Count == 2,
                "A late response cannot replace the current application history.");
            EmptyState(settings, output);
            CatalogReceipt();
            ManagedCatalogForm();
            WizardView();
            WizardArchives();
            DefinitionRemoval();
            DescriptorRecovery();
            WizardIntents();
            CatalogUpgradeOptions();
            BusyState(settings, output);
            RefusedState(settings, output);
            DarkAppearance(settings, output);
        }
        finally
        {
            settings.Language = languageBefore;
            settings.Appearance = appearanceBefore;
            Dispatcher.UIThread.RunJobs();
        }
        Console.WriteLine("Application deployment workspace checks passed (" + output + ").");
    }

    private static void VerifyWizardWithdrawal()
    {
        void Finish(Task task)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!task.IsCompleted && DateTime.UtcNow < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(10);
            }
            Check(task.IsCompletedSuccessfully, "Wizard did not finish after withdrawal.");
        }

        foreach (var scenario in new[] { "close-definition", "close-submit", "wrong-kind", "withdraw", "close",
            "denied", "wrong-stage", "wrong-problem", "final" })
        {
            var client = DispatchProxy.Create<IServerApplicationDeployments, DeploymentHostStub>();
            var host = (DeploymentHostStub)(object)client;
            host.Seed(busy: true);
            var failed = host.ActiveOperation! with
            {
                State = DeploymentOperationState.Failed, ProblemCode = "application-deployment.health_check_timeout",
                RecoveryProblemCode = scenario == "final" ? ApplicationDeploymentProblemCodes.PreviousInstanceRestored
                    : ApplicationDeploymentProblemCodes.CandidateUnverified,
                Cancellable = false
            };
            var app = host.Applications.Single(a => a.Id == failed.ApplicationId);
            var create = scenario == "close-definition";
            var model = new DeploymentWizardViewModel(client,
                create ? DeploymentWizardIntent.Create : DeploymentWizardIntent.DeployNewRevision,
                [], DeploymentLabel, create ? null : app) { ImageReference = "nginx:1.27", DeployNow = true };
            var definition = new TaskCompletionSource<ApplicationDto>();
            var receipt = new TaskCompletionSource<DeploymentOperationDto>();
            var diagnostics = new TaskCompletionSource<DeploymentOperationDiagnosticsDto?>();
            if (create)
            {
                model.Name = "test-app";
                model.HostPort = "18080";
                host.DefinitionReply = definition.Task;
            }
            if (scenario == "close-submit") host.DeploymentReply = receipt.Task;
            host.AcceptedDeployment = scenario == "wrong-kind" ? failed with { Kind = DeploymentOperationKind.Delete } : failed;
            host.DiagnosticsReply = diagnostics.Task;
            for (var i = 0; i < 6 && !model.IsPreviewStep; i++) model.NextCommand.Execute(null);
            Check(model.IsPreviewStep, "Cannot review wizard fixture " + scenario);
            var work = model.SubmitCommand.ExecuteAsync(null);
            if (create || scenario is "close-submit" or "wrong-kind")
            {
                if (scenario != "wrong-kind")
                {
                    Check(!work.IsCompleted, "Submission must wait for the delayed reply.");
                    model.StopObserving();
                    definition.SetResult(app);
                    receipt.SetResult(failed);
                }
                Finish(work);
                Check(!model.Submitted && host.Receive == null && host.DeploymentCalls == (create ? 0 : 1),
                    "Closed dialog or foreign operation started observation " + scenario);
                continue;
            }
            Check(!work.IsCompleted && model.IsFinished && host.Receive != null, "Diagnostics should be pending.");
            host.Receive!(new(failed.OperationId, 1, [new(DateTimeOffset.UtcNow, "active")], true));
            Check(model.LiveLogText.Contains("active"), "Missing authorized live log.");
            if (scenario == "withdraw") host.ConnectionChanged!(DeploymentLogConnectionState.AccessEnded);
            if (scenario == "close") model.StopObserving();
            if (scenario == "denied") diagnostics.SetException(new ApplicationDeploymentClientException("denied", 403));
            else diagnostics.SetResult(new(failed.OperationId, failed.ApplicationId, failed.Kind,
                scenario == "wrong-stage" ? DeploymentStage.Building : failed.Stage,
                scenario == "wrong-problem" ? "foreign" : failed.ProblemCode, ["diagnostic"], true));
            Finish(work);
            if (scenario is "wrong-stage" or "wrong-problem")
            {
                Check(!model.HasDiagnostics && !model.IsDiagnosticsTruncated, "Unrelated diagnostics were shown.");
                continue;
            }
            if (scenario == "final")
            {
                Check(model.ErrorText.Resolve() == DeploymentLabel(failed.ProblemCode!) + Environment.NewLine +
                    DeploymentLabel(failed.RecoveryProblemCode!), "Wizard lost the original error or the verified restoration.");
                Console.WriteLine("PASS deployment wizard shows the initiating problem and original instance restoration together.");
                Check(model.HasDiagnostics && model.IsDiagnosticsTruncated, "Authorized diagnostics were lost.");
                host.ConnectionChanged!(DeploymentLogConnectionState.AccessEnded);
            }
            host.Receive(new(failed.OperationId, 2, [new(DateTimeOffset.UtcNow, "late")], true));
            Check(host.LogToken.IsCancellationRequested && !model.HasDiagnostics && !model.IsDiagnosticsTruncated &&
                model.LiveLogText.Length == 0 && !model.IsLiveLogTruncated, "Output survived " + scenario);
        }
        Console.WriteLine("PASS deployment wizard blocks late definition and publish replies, wrong kind, stage and problem, clears live and diagnostic output on withdrawal, close and 403.");
    }

    private static void VerifyObservationTargets()
    {
        var client = DispatchProxy.Create<IServerApplicationDeployments, DeploymentHostStub>();
        var host = (DeploymentHostStub)(object)client;
        host.Seed(busy: true);
        var requested = host.ActiveOperation!;
        host.AcceptedDeployment = requested;
        host.ActiveOperation = null;
        var wizard = new DeploymentWizardViewModel(client, DeploymentWizardIntent.DeployNewRevision, [],
            DeploymentLabel, host.Applications.Single(item => item.Id == requested.ApplicationId))
        {
            ImageReference = "nginx:1.27"
        };
        wizard.NextCommand.Execute(null);
        var submitting = wizard.SubmitCommand.ExecuteAsync(null);
        host.Receive!(new(requested.OperationId, 1, [new(DateTimeOffset.UtcNow, "before withdrawal")], true));
        Check(wizard.LiveLogText.Contains("before withdrawal") && wizard.IsLiveLogTruncated,
            "The deployment wizard shows an authorized tail.");
        host.ConnectionChanged!(DeploymentLogConnectionState.AccessEnded);
        host.Receive(new(requested.OperationId, 2, [new(DateTimeOffset.UtcNow, "stale")], true));
        host.ConnectionChanged(DeploymentLogConnectionState.Live);
        Check(wizard.LiveLogText.Length == 0 && !wizard.IsLiveLogTruncated &&
            wizard.LiveLogStatus.Resolve() == DeploymentLabel("application_deployments.logs_access_ended"),
            "The deployment wizard clears the tail and rejects queued callbacks after withdrawal.");
        var missing = new DeploymentWizardViewModel(client, DeploymentWizardIntent.DeployNewRevision, [],
            DeploymentLabel, host.Applications.Single(item => item.Id == requested.ApplicationId))
        {
            ImageReference = "nginx:1.27"
        };
        missing.NextCommand.Execute(null);
        var polling = missing.SubmitCommand.ExecuteAsync(null);
        host.Receive!(new(requested.OperationId, 1, [new(DateTimeOffset.UtcNow, "visible")], true));
        Check(missing.LiveLogText.Contains("visible"), "The second observer has its own live log.");
        var observing = Model(out var other, busy: true);
        var original = observing.ActiveOperation!.Id;
        other.ActiveOperation = other.ActiveOperation! with { ApplicationId = Guid.NewGuid(), State = DeploymentOperationState.Succeeded };

        var changing = Model(out var cancelling, busy: true);
        var response = new TaskCompletionSource<DeploymentOperationDto>();
        cancelling.Cancellation = response.Task;
        var pending = changing.CancelOperationCommand.ExecuteAsync(null);
        Check(!pending.IsCompleted, "Cancellation awaits its original operation receipt.");
        changing.SelectedApplication = changing.Applications[1];
        response.SetResult(cancelling.ActiveOperation!);
        var limit = System.Diagnostics.Stopwatch.StartNew();
        while ((!pending.IsCompleted || !submitting.IsCompleted || !polling.IsCompleted || observing.CanCancelActiveOperation)
            && limit.Elapsed < TimeSpan.FromSeconds(8))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Check(pending.IsCompletedSuccessfully && changing.ActiveOperation is null,
            "A late cancellation receipt does not restore the previous application's operation.");
        Check(submitting.IsCompletedSuccessfully && wizard.Submitted && !wizard.IsFinished &&
            wizard.Operation is { Cancellable: false } current && current.OperationId == requested.OperationId,
            "A missing operation cannot finish the wizard or authorize cancellation.");
        Check(observing.ActiveOperation?.Id == original && observing.IsOperationRunning &&
            !observing.CanCancelActiveOperation && !observing.CanAct,
            "A foreign application terminal reply cannot finish the original operation or authorize another action.");
        host.Receive!(new(requested.OperationId, 2, [new(DateTimeOffset.UtcNow, "late")], true));
        Check(polling.IsCompletedSuccessfully && missing.LiveLogText.Length == 0 && !missing.IsLiveLogTruncated &&
            missing.LiveLogStatus.Resolve() == DeploymentLabel("application_deployments.logs_access_ended"),
            "A missing operation clears the live tail without a hub withdrawal and rejects late output.");
        missing.StopObserving();
        observing.StopObserving();
        changing.StopObserving();
        wizard.StopObserving();
    }

    private static void DefinitionRemoval()
    {
        var client = DispatchProxy.Create<IServerApplicationDeployments, DeploymentHostStub>();
        var host = (DeploymentHostStub)(object)client;
        host.Seed();
        var model = new ApplicationDeploymentsViewModel(client, new DeploymentTestPermissions(), DeploymentLabel);
        model.StartAsync().GetAwaiter().GetResult();
        var app = model.SelectedApplication!.Id;
        var id = Guid.NewGuid();
        var verified = DateTimeOffset.UtcNow;
        host.Backup = new(id, Guid.NewGuid(), app, null, BackupRecoveryOperationState.Verified, "test", "AES-256-GCM",
            [new(BackupObjectKind.ApplicationDefinition, app.ToString("D"), "catalog-transaction", 128, new string('A', 64))],
            verified, verified);
        var current = true;
        model.CanTransferDescriptor = () => current;
        void Load()
        {
            model.RefreshDefinitionBackupsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            model.SelectedBackup = model.DefinitionBackups.Single();
        }
        void Apply() => model.RemoveDefinitionBackupCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        void Authorize() => model.AuthorizeBackupUninstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        var shown = 0;
        model.ShowBackupGrantAsync = (grants, allowed) =>
        {
            var grant = grants.Single();
            if (allowed() && grant.BackupId == id && model.IsBusy &&
                !grant.ToString().Contains(grant.AuthorizationId)) shown++;
            return Task.CompletedTask;
        };
        Load();
        model.ConfirmAsync = _ => Task.FromResult(false);
        Authorize();
        model.ConfirmAsync = _ => { current = false; return Task.FromResult(true); };
        Authorize();
        current = true;
        model.ConfirmAsync = _ => { model.SelectedBackup = null; return Task.FromResult(true); };
        Authorize();
        Check(host.Issued == 0 && shown == 0, "Changed or cancelled selections must not issue uninstall grants.");
        Load();
        model.ConfirmAsync = m => Task.FromResult(m.Resolve().Contains(id.ToString("D")));
        foreach (var fault in new[] { "plan", "expiry", "lost", "identity" })
        {
            host.GrantFault = fault;
            Authorize();
        }
        Check(shown == 0 && host.Issued == 4 && host.Revoked == 2, "Never show invalid grants or retry an ambiguous issuance.");
        host.GrantFault = "";
        Authorize();
        Check(shown == 1 && host.Issued == 5 && host.Revoked == 3 && host.RemovedBackups == 0 &&
            !model.IsBusy, "Closing a verified grant must revoke it without deleting the backup.");
        Console.WriteLine("PASS desktop backup uninstall review, control loss, mismatched grants, lost reply, close and revoke");

        var other = Guid.NewGuid();
        host.SecondBackup = host.Backup with { BackupId = other };
        model.RefreshDefinitionBackupsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(model.CanAuthorizeBackups && !model.CanRemoveBackup, "Batch authorization must not enable immediate removal.");
        model.PickBackupsAsync = (rows, _) => Task.FromResult<DefinitionBackupRow[]?>([rows[1], rows[1]]);
        Authorize();
        Check(host.Issued == 5, "Reject duplicate targets.");
        model.PickBackupsAsync = (rows, _) => Task.FromResult<DefinitionBackupRow[]?>(
            [rows.Single(row => row.Id == other), rows.Single(row => row.Id == id)]);
        var reviewed = new List<Guid>();
        var cancelLast = true;
        model.ConfirmAsync = message =>
        {
            reviewed.Add(message.Resolve().Contains(other.ToString("D")) ? other : id);
            return Task.FromResult(!cancelLast || reviewed.Count == 1);
        };
        Authorize();
        Check(host.Issued == 5 && reviewed.SequenceEqual([other, id]), "Confirm the whole batch in order before signing.");
        cancelLast = false;
        model.PickBackupsAsync = (rows, _) =>
        {
            model.SelectedBackup = rows[0];
            model.SelectedBackup = null;
            return Task.FromResult<DefinitionBackupRow[]?>(rows);
        };
        Authorize();
        Check(host.Issued == 5 && reviewed.Count == 2, "Restoring the prior selection must invalidate the picker.");
        model.PickBackupsAsync = (rows, _) => Task.FromResult<DefinitionBackupRow[]?>(
            [rows.Single(row => row.Id == other), rows.Single(row => row.Id == id)]);
        model.ShowBackupGrantAsync = (grants, allowed) =>
        {
            shown++;
            if (allowed() && grants.Select(g => g.BackupId).SequenceEqual([other, id])) shown++;
            return Task.CompletedTask;
        };
        host.GrantFault = "lost-last";
        Authorize();
        Check(host.Issued == 7 && shown == 1 && host.Revoked == 4 &&
            host.RevokedBackupCodes.Last().StartsWith($"bdf-{other:N}-") &&
            model.ErrorText.Resolve() == DeploymentLabel("application_deployments.uninstall_uncertain"),
            "A lost final reply must revoke the known prefix and never disclose a partial batch.");
        host.GrantFault = "revoke-first";
        Authorize();
        Check(host.Issued == 9 && shown == 3 && host.Revoked == 6 && host.RemovedBackups == 0 &&
            host.RevokedBackupCodes.Last().StartsWith($"bdf-{id:N}-") &&
            model.ErrorText.Resolve() == DeploymentLabel("application_deployments.uninstall_uncertain"),
            "Revocation failure must not skip the other authorization.");
        Console.WriteLine("PASS desktop backup ordered batch, cancel, duplicate, changed selection, lost final reply and independent revoke");
        host.SecondBackup = null;
        host.GrantFault = "";
        Load();
        model.ConfirmAsync = _ => Task.FromResult(false);
        Apply();
        model.ConfirmAsync = _ => { current = false; return Task.FromResult(true); };
        Apply();
        current = true;
        model.ConfirmAsync = _ => { model.SelectedBackup = null; return Task.FromResult(true); };
        Apply();
        Check(host.RemovedBackups == 0, "Cancelled, changed or revoked approval must not remove backups.");
        Load();
        model.ConfirmAsync = message => Task.FromResult(message.Resolve().Contains(id.ToString("D")));
        Apply();
        Check(host.RemovedBackups == 1 && host.ReceiptReads == 1 && model.HasPendingBackupRemoval &&
            model.DefinitionBackups.Count == 0, "Lost response must reconcile only the matching plan.");
        model.CheckBackupReceiptCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!model.HasPendingBackupRemoval && host.ReceiptReads == 2 && host.RemovedBackups == 1, "Receipt poll repeated deletion.");
        Console.WriteLine("PASS desktop backup selection, confirmation, control loss, pending cleanup and receipt reconciliation.");
    }

    private static void DescriptorRecovery()
    {
        var client = DispatchProxy.Create<IServerApplicationDeployments, DeploymentHostStub>();
        var host = (DeploymentHostStub)(object)client;
        host.Seed();
        var model = new ApplicationDeploymentsViewModel(client, new DeploymentTestPermissions(), DeploymentLabel);
        model.StartAsync().GetAwaiter().GetResult();
        var id = model.SelectedApplication!.Id;
        var bundle = Guid.NewGuid();
        host.Original = host.Applications.Single(row => row.Id == id);
        var manifest = new RelaxKonOS.Protocol.Stateless.BusinessStateBundleManifest(bundle,
            $"application-deployments.descriptor.{id:D}", Guid.NewGuid().ToString("D"), Guid.NewGuid(), DateTimeOffset.UtcNow,
            new string('A',64), new string('B',64), 0, 1);
        byte[] Envelope(long watermark = 0, int nonceSize = 12, int tagSize = 16, string ciphertext = "AQ==") =>
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
            {
                Manifest = manifest with { RevocationWatermark = watermark }, Nonce = new byte[nonceSize],
                Tag = new byte[tagSize], Ciphertext = ciphertext
            });
        host.Descriptor = Envelope();
        byte[]? file = null;
        var valid = true;
        model.CanTransferDescriptor = () => valid;
        model.SaveDescriptorFile = (app, bytes) => { if (app == id) file = bytes; return Task.FromResult(true); };
        model.ExportDescriptorCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(file == host.Descriptor, "Export checks the selected application.");
        model.OpenDescriptorFile = () => Task.FromResult(file);
        void Restore() => model.RestoreDescriptorCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        model.ConfirmAsync = _ => Task.FromResult(true);
        Restore();
        host.Applications.Clear();
        model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        file = new byte[DeploymentDescriptorBackup.MaximumBytes + 1];
        Restore();
        var prompts = 0;
        model.ConfirmAsync = _ => { prompts++; return Task.FromResult(true); };
        foreach (var invalid in new[] { Envelope(1), Envelope(nonceSize: 11), Envelope(tagSize: 15),
            Envelope(ciphertext: ""), Envelope(ciphertext: "AQ"), Envelope(ciphertext: "AQ== "),
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { Manifest = manifest }) })
        {
            file = invalid;
            Restore();
        }
        Check(prompts == 0 && host.Rebinds == 0, "Invalid descriptor prompted or reached Server.");
        Console.WriteLine("PASS seven malformed deployment envelopes rejected before confirmation.");
        file = host.Descriptor;
        model.ConfirmAsync = _ => Task.FromResult(false);
        Restore();
        model.ConfirmAsync = _ => { valid = false; return Task.FromResult(true); };
        Restore();
        Check(host.Rebinds == 0, "Existing, oversized, cancelled and obsolete restores are refused.");
        var pickerBuffer = host.Descriptor.ToArray();
        file = pickerBuffer;
        model.ConfirmAsync = _ => { pickerBuffer[0] ^= 1; return Task.FromResult(true); };
        valid = true;
        Restore();
        Check(host.Rebinds == 1 && host.RebindKey == bundle.ToString("N") && model.SelectedApplication?.Id == id,
            "Restore uses a stable key and refreshes the recovered application.");
    }

    private static void WizardIntents()
    {
        var client = DispatchProxy.Create<IServerApplicationDeployments, DeploymentHostStub>();
        var host = (DeploymentHostStub)(object)client;
        host.Seed();
        var app = host.Applications.First(item => item.Name == "shop-api");
        var revision = new DeploymentWizardViewModel(client, DeploymentWizardIntent.DeployNewRevision, [], DeploymentLabel, app);
        revision.DeployNow = false;
        revision.ImageReference = "nginx:1.27";
        revision.BaseImage = "hidden:1";
        revision.RuntimeVersion = new string('x', 65);
        revision.ProgramEntry = "hidden";
        revision.SelfContained = true;
        foreach (var invalid in new[] { new string('a', 4097), new string('\n', 64), "bad\targument" })
        {
            revision.ArgumentsText = invalid;
            revision.NextCommand.Execute(null);
            Check(revision.ShowEntryStep && revision.HasError, "Invalid launch arguments stay on the revision input page.");
        }
        revision.ArgumentsText = "  first  \r\n\r\nlast";
        revision.SubmitCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(revision.ShowEntryStep && !revision.CanGoBack && revision.PublishesRevision &&
            revision.StepCounterText == "1 / 3" && host.DeployTargets.Count == 0,
            "Revision starts at the artifact and cannot skip review or silently switch to definition creation.");
        revision.NextCommand.Execute(null);
        Check(revision.ShowPreviewStep && revision.StepCounterText == "2 / 3" &&
            revision.PreviewText.ToString().Contains("shop-api") && revision.PreviewText.ToString().Contains("nginx:1.27"),
            "Revision review identifies the existing target and new image.");
        var summary = revision.PreviewText.Resolve();
        Check(summary.Contains("1. “  first  ”\n2. “”\n3. “last”") && summary.Contains("512") &&
            summary.Contains("18080") && !summary.Contains("hidden"),
            "Review preserves argument boundaries and shows published ports and memory without hidden overrides.");
        revision.BackCommand.Execute(null);
        Check(revision.ShowEntryStep && revision.ImageReference == "nginx:1.27", "Revision returns directly to the retained artifact.");
        revision.NextCommand.Execute(null);
        revision.SubmitCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(revision.ShowProgressStep && revision.HasError && !revision.Submitted &&
            host.DeployTargets.SequenceEqual(new[] { app.Id }), "A rejected publication reports failure on the original target, never creation.");

        Check(host.LastSource is { ImageReference: "nginx:1.27", BaseImage: null, RuntimeVersion: null,
            ProgramEntry: null, SelfContained: false, Arguments: ["  first  ", "", "last"] },
            "Only the reviewed image inputs reach the deployment request.");

        foreach (var create in new[] { true, false })
        {
            var draft = new DeploymentWizardViewModel(client, create ? DeploymentWizardIntent.Create :
                DeploymentWizardIntent.EditDefinition, [], DeploymentLabel, create ? null : app)
                { Name = "test-app", HostPort = "18080", DeployNow = !create };
            draft.NextCommand.Execute(null);
            Check(draft.ShowRuntimeStep && !draft.PublishesRevision && draft.StepCounterText == "2 / 6",
                "Definition-only navigation skips artifact selection.");
            for (var i = 0; i < 3; i++) draft.NextCommand.Execute(null);
            Check(draft.IsPreviewStep && draft.SubmitLabel == DeploymentLabel("application_deployments.wizard." +
                (create ? "create" : "save")), "Definition review names the exact save action.");
            draft.SubmitCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(draft.IsFinished && draft.Submitted && host.DeployTargets.Count == 1,
                "Saving a definition requires no artifact and queues no revision.");
        }
    }

    private static void WizardArchives()
    {
        var client = DispatchProxy.Create<IServerApplicationDeployments, DeploymentHostStub>();
        var host = (DeploymentHostStub)(object)client;
        var wizard = new DeploymentWizardViewModel(client, DeploymentWizardIntent.Create, [], DeploymentLabel);
        wizard.SelectedSourceKind = wizard.SourceKinds.Single(option => option.Value == ApplicationSourceKind.JavaJar);
        wizard.Name = "sample-app";
        wizard.NextCommand.Execute(null);
        Check(wizard.ShowEntryStep, "The archive test runs on the file selection page.");
        wizard.PickServerArchiveAsync = () => Task.FromResult<string?>("/apps/current.jar");
        wizard.ChooseServerArchiveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(wizard.ArchiveReferenceId == "current", "A selected server file is ready for deployment.");

        wizard.PickLocalArchiveAsync = () => Task.FromResult<LocalDeploymentArchive?>(
            new("next.jar", () => Task.FromResult<Stream>(new MemoryStream())));
        var pending = new TaskCompletionSource<DeploymentStagedFileDto>();
        host.Upload = pending.Task;
        var upload = wizard.ChooseLocalArchiveCommand.ExecuteAsync(null);
        wizard.ChooseServerArchiveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(wizard.IsUploading && wizard.IsBusy && host.FileRequests == 1,
            "A second file cannot replace an upload in progress.");
        var manager = new RelaxKonOS.WindowManager.WindowManager();
        manager.Attach(new Canvas { Width = 1000, Height = 800 });
        var owner = manager.Create(new WindowCreateOptions(new("test.archive"), "Owner", new TextBlock(),
            new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 600)));
        DeploymentWizardView? view = null;
        var dialogTask = manager.ShowDialogAsync<bool>(owner, "Wizard", dialog => view = new DeploymentWizardView(wizard, dialog));
        var escape = new Avalonia.Input.KeyEventArgs
        {
            RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
            Key = Avalonia.Input.Key.Escape
        };
        view!.RaiseEvent(escape);
        Check(escape.Handled && !dialogTask.IsCompleted, "Esc cancels the upload without dismissing the draft.");
        pending.SetResult(new("next", "next.jar", 42, DateTimeOffset.UtcNow.AddHours(1)));
        Dispatcher.UIThread.RunJobs();
        Check(upload.IsCompletedSuccessfully && !wizard.IsBusy && !wizard.IsUploading &&
            wizard.ArchiveReferenceId == "current" && wizard.HasStatus && !wizard.HasError,
            "A cancelled upload keeps the previous file even if the server returns success.");

        host.Upload = Task.FromException<DeploymentStagedFileDto>(new IOException("transfer failed"));
        wizard.ChooseLocalArchiveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(wizard.HasError && !wizard.HasStatus && wizard.ArchiveFileName == "current.jar",
            "A failed replacement leaves the original file and one error.");
        host.Upload = pending.Task;
        wizard.ChooseLocalArchiveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!wizard.HasError && !wizard.HasStatus && wizard.ArchiveReferenceId == "next",
            "A successful retry replaces the file and clears the error.");

        var picker = new TaskCompletionSource<string?>();
        wizard.PickServerArchiveAsync = () => picker.Task;
        var choosing = wizard.ChooseServerArchiveCommand.ExecuteAsync(null);
        wizard.CloseCommand.Execute(null);
        Check(dialogTask.IsCompletedSuccessfully, "Closing the wizard ends its dialog.");
        manager.Close(owner);
        picker.SetResult("/apps/late.jar");
        Dispatcher.UIThread.RunJobs();
        Check(choosing.IsCompletedSuccessfully && host.FileRequests == 1 && !wizard.IsBusy,
            "Closing during file selection prevents a late staging request.");
    }

    private static void WizardView()
    {
        var client = DispatchProxy.Create<IServerApplicationDeployments, DeploymentHostStub>();
        var wizard = new DeploymentWizardViewModel(client, DeploymentWizardIntent.Create, [],
            DeploymentLabel);
        var host = (DeploymentHostStub)(object)client;
        var pending = new TaskCompletionSource<ApplicationImageTagsDto>();
        host.TagLookup = pending.Task;
        wizard.ImageReference = "old";
        var first = wizard.LoadImageTagsCommand.ExecuteAsync(null);
        wizard.ImageReference = "new";
        Check(!wizard.IsImageTagLookupRunning && !wizard.HasImageTagLookupText,
            "Editing the image releases the lookup immediately.");
        host.TagLookup = Task.FromResult(new ApplicationImageTagsDto("new", [new("2", "new:2")], true));
        wizard.LoadImageTagsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        pending.SetResult(new("old", [new("1", "old:1")], true));
        Dispatcher.UIThread.RunJobs();
        Check(first.IsCompletedSuccessfully && wizard.ImageTags.Single().ImageReference == "new:2",
            "An old registry response cannot replace the new image tags.");
        wizard.SelectedImageTag = wizard.ImageTags.Single();
        Check(wizard.ImageReference == "new:2" && wizard.HasImageTags,
            "Selecting a tag updates the image while keeping the choices available.");
        var manager = new RelaxKonOS.WindowManager.WindowManager();
        var canvas = new Canvas { Width = 1000, Height = 800 };
        manager.Attach(canvas);
        var window = new Window { Content = canvas, Width = 1000, Height = 800 };
        window.Show();
        var owner = manager.Create(new WindowCreateOptions(new("test.wizard"), "Owner", new TextBlock(),
            new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 600)));
        DeploymentWizardView? view = null;
        var result = manager.ShowDialogAsync<bool>(owner, "Wizard", dialog => view = new DeploymentWizardView(wizard, dialog));
        Dispatcher.UIThread.RunJobs();
        var heading = view!.FindControl<TextBlock>("StepHeading")!;
        var scroll = view.FindControl<ScrollViewer>("WizardScrollViewer")!;
        Check(ReferenceEquals(view.DataContext, wizard) && heading.Text == DeploymentLabel("application_deployments.wizard.step_source")
            && !heading.GetLogicalAncestors().Contains(scroll), "The wizard pins the step title above the form.");
        scroll.Height = 80;
        window.UpdateLayout();
        scroll.ScrollToEnd();
        var bottom = scroll.Offset.Y;
        wizard.NextCommand.Execute(null);
        Check(bottom > 0 && wizard.ShowSourceStep && scroll.Offset.Y == bottom, "Validation preserves the form position.");
        wizard.Name = "sample-app";
        wizard.NextCommand.Execute(null);
        window.UpdateLayout();
        Check(wizard.ShowEntryStep && scroll.Offset.Y == 0 && wizard.StepCounterText == "2 / 7" &&
            heading.Text == DeploymentLabel("application_deployments.wizard.step_entry"), "Next starts at the top with the new heading.");
        scroll.ScrollToEnd();
        Check(scroll.Offset.Y > 0, "The source form scrolls independently.");
        wizard.BackCommand.Execute(null);
        Check(wizard.ShowSourceStep && scroll.Offset.Y == 0 && wizard.Name == "sample-app",
            "Back resets the viewport and retains the draft.");
        wizard.CloseRequested?.Invoke();
        Check(result.IsCompletedSuccessfully, "The application-owned wizard can close its managed dialog.");
        manager.Close(owner);
        window.Close();
    }

    private static void ManagedCatalogForm()
    {
        var client = DispatchProxy.Create<IServerApplicationDeployments, DeploymentHostStub>();
        var host = (DeploymentHostStub)(object)client;
        host.Seed();
        var requirements = new[] { ServerCapabilities.ApplicationDeployments, ServerCapabilities.Docker, ServerCapabilities.ApplicationDeploymentsCompose };
        var release = new ApplicationCatalogTemplateDto("2", "added-from-catalog", "1.2.3", "RelaxKonOS", "built-in", true,
            "Managed test release", "A release supplied after the client was built.", ["linux/amd64"], requirements, new(),
            [new("databaseToken", "secret", true, null, [], new("Token", "令牌", "トークン"))], [], 8080, "/healthz", "Maintenance");
        var descriptor = new ServerDescriptorDto(HostPlatformKind.Linux, requirements);
        Check(!ApplicationCatalogView.CanInstall(release, descriptor with { Capabilities = requirements[..2] })
            && !ApplicationCatalogView.CanInstall(release, descriptor with { Platform = HostPlatformKind.Windows })
            && ApplicationCatalogView.CanInstall(release, descriptor), "The same desktop client gates a multi-service release by authenticated Server capabilities.");
        var application = host.Applications[0];
        host.InstallReceipt = new(application, host.Snapshots[application.Id].Operations[0], release.Id, release.Version);
        host.Topology = new(release.Id, release.Version, "127.0.0.1", 18083, "web", "/healthz",
            [new("web", "image", 8080, ["db"], []), new("db", "image", 5432, [], [new("db-data", "/db-data")])]);
        var manager = new RelaxKonOS.WindowManager.WindowManager();
        manager.Attach(new Canvas { Width = 1000, Height = 800 });
        var owner = manager.Create(new WindowCreateOptions(new("test.catalog"), "Owner", new TextBlock(),
            new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 600)));
        ApplicationCatalogView? view = null;
        ModalDialog<CatalogApplicationInstallDto?>? handle = null;
        _ = manager.ShowDialogAsync<CatalogApplicationInstallDto?>(owner, "Catalog", dialog =>
        {
            handle = dialog;
            return view = new ApplicationCatalogView(client, [release], descriptor, dialog, DeploymentLabel, RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>());
        });
        var form = (StackPanel)((ScrollViewer)view!.Content!).Content!;
        var port = form.Children.OfType<TextBox>().Single(text => text.Name == "CatalogHostPort");
        form.Children.OfType<TextBox>().Single(text => text.Name == "CatalogInstanceName").Text = "managed-test";
        var secret = form.Children.OfType<StackPanel>().First().Children.OfType<TextBox>().Single();
        secret.Text = "synthetic-password";
        var preview = form.Children.OfType<Button>().Single(button => button.Name == "CatalogPreviewTopology");
        var install = form.Children.OfType<StackPanel>().Last().Children.OfType<Button>().Single(button => button.Name == "CatalogInstall");
        var topology = form.Children.OfType<TextBlock>().Single(text => text.Name == "CatalogTopology");
        port.Text = "18083";
        Dispatcher.UIThread.RunJobs();
        Check(secret.PasswordChar != '\0' && preview.IsVisible && !install.IsEnabled, "The package field is masked and installation waits for a topology preview.");
        preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(host.PreviewRequest == (release.Id, release.Version, 18083) && install.IsEnabled
            && topology.Text?.Contains("127.0.0.1:18083", StringComparison.Ordinal) == true
            && topology.Text.Contains("/db-data", StringComparison.Ordinal),
            "The preview binds the exact release and port and displays the internal database volume.");
        port.Text = "18084";
        Dispatcher.UIThread.RunJobs();
        Check(!install.IsEnabled && string.IsNullOrEmpty(topology.Text), "Changing the requested port invalidates the previous approval.");
        port.Text = "18083";
        Dispatcher.UIThread.RunJobs();
        preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        install.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(handle!.Result.IsCompletedSuccessfully && host.InstallRequest is { Confirmed: true, HostPort: 18083,
            Fields: [{ Id: "databaseToken", Value: "synthetic-password" }] }
            && host.InstallRequest.TemplateId == release.Id && host.InstallRequest.TemplateVersion == release.Version,
            "The desktop submits the approved release with the server-defined field and receives the original install receipt.");
    }

    private static void CatalogReceipt()
    {
        var model = Model(out var host);
        var view = ApplicationDeploymentsWorkspace.Create(model);
        var application = host.Applications[1];
        var operation = host.Snapshots[host.Applications[0].Id].Operations[0] with { ApplicationId = application.Id };
        var release = new ApplicationCatalogTemplateDto("2", "added-by-data", "4.3.2", "RelaxKonOS", "built-in", true,
            "New package", "A release returned by the test host.", ["linux/amd64"], [], new(),
            [new("serviceToken", "secret", true, null, [], new("Token", "令牌", "トークン"))],
            [], 8080, "/healthz", "Maintenance");
        host.Catalog = [release];
        model.ShowCatalogAsync = releases =>
        {
            Check(releases.Count == 1 && releases[0] == release, "Catalog command forwards arbitrary release and field metadata to the dialog.");
            return Task.FromResult<CatalogApplicationInstallDto?>(new(application, operation, release.Id, release.Version));
        };
        Dispatcher.UIThread.RunJobs();
        Check(view.FindControl<Button>("OpenCatalogButton")?.Command == model.OpenCatalogCommand, "Workspace binds its official catalog action.");
        var submitted = model.OpenCatalogCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Check(submitted.IsCompletedSuccessfully && model.SelectedApplication?.Id == application.Id,
            "Catalog install receipt selects its instance instead of the previous selection.");
    }

    private static void CatalogUpgradeOptions()
    {
        var model = Model(out var host);
        var application = host.Applications[0] with { CatalogTemplateId = "data-app", CatalogTemplateVersion = "1.0.0" };
        host.Applications[0] = application;
        host.Snapshots[application.Id] = host.Snapshots[application.Id] with { Application = application };
        var candidate = new ApplicationCatalogTemplateDto("2", "data-app", "2.0.0", "RelaxKonOS", "built-in", true,
            "New version", "Target release", ["linux/amd64"], [], new(), [], [], 8080, "/healthz", "Maintenance");
        host.Catalog = [candidate, candidate with { Version = "1.0.0" }, candidate with { Id = "other-app" },
            candidate with { Version = "3.0.0", Withdrawn = true }];
        model.StartAsync().GetAwaiter().GetResult();
        Check(model.ShowCatalogUpgradeAction && !model.ShowManualDeployAction, "Catalog instances expose the catalog upgrade entry point.");
        var showedPreview = false;
        model.ShowCatalogUpgradeAsync = (current, releases) =>
        {
            Check(current.Id == application.Id && releases.SequenceEqual([candidate]),
                "Upgrade picker excludes the installed release, other packages and withdrawn releases.");
            showedPreview = true;
            return Task.FromResult<DeploymentOperationDto?>(null);
        };
        model.UpgradeCatalogCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(showedPreview, "The catalog upgrade command loads targets from the server.");
    }

    private static void RetainedActions(string language)
    {
        var model = Model(out var host);
        var application = host.Applications[0] with
        {
            DesiredState = ApplicationDesiredState.Retained,
            ActualState = ApplicationActualState.Stopped,
            CatalogTemplateId = "added-by-data",
            Endpoint = null,
        };
        host.Applications[0] = application;
        host.Snapshots[application.Id] = host.Snapshots[application.Id] with { Application = application };
        model.StartAsync().GetAwaiter().GetResult();
        Check(model.ShowReinstallAction && !model.ShowStartAction && !model.CanActOnSelection && !model.HasEndpointAddress,
            "A retained catalog instance offers reinstall without advertising a live endpoint or ordinary lifecycle actions.");
        var current = true;
        model.CanTransferDescriptor = () => current;
        void Remove() => model.RemoveCatalogInstanceCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        void Authorize() => model.AuthorizeCatalogUninstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        var shown = 0;
        model.ShowCatalogGrantAsync = (grant, allowed) =>
        {
            if (allowed() && grant.ApplicationId == application.Id && model.IsBusy &&
                !grant.ToString().Contains(grant.AuthorizationId) && ApplicationDeploymentApiRoutes.IsCatalogUninstallAuthorization(grant.AuthorizationId))
                shown++;
            return Task.CompletedTask;
        };
        model.ConfirmAsync = _ => Task.FromResult(false);
        Authorize();
        model.ConfirmAsync = _ => { current = false; return Task.FromResult(true); };
        Authorize();
        current = true;
        model.ConfirmAsync = _ => { model.SelectedApplication = model.Applications.Last(); return Task.FromResult(true); };
        Authorize();
        model.SelectedApplication = model.Applications.First();
        model.ConfirmAsync = m => Task.FromResult(m.Resolve().Contains(application.Id.ToString("D"))
            && m.Resolve().Contains(application.Name) && !m.Resolve().Contains("uninstall-proof"));
        host.BadReview = true;
        Authorize();
        host.BadReview = false;
        Check(host.Issued == 0 && shown == 0, "Cancelled, changed and mismatched reviews cannot issue a grant.");
        foreach (var fault in new[] { "plan", "expiry", "lost", "identity" })
        {
            host.GrantFault = fault;
            Authorize();
        }
        Check(host.Issued == 4 && shown == 0 && host.Revoked == 2, "No ambiguous authorization is shown or retried.");
        host.GrantFault = "";
        Authorize();
        Check(host.Issued == 5 && shown == 1 && host.Revoked == 3 && host.Retired == 0 && !model.IsBusy,
            "Closing a retained deployment grant must attempt revocation without deleting anything.");
        Console.WriteLine($"PASS {language} desktop deployment uninstall grant checked scope, cancellation, stale review, lost reply and revocation.");
        model.ConfirmAsync = _ => Task.FromResult(false);
        Remove();
        model.ConfirmAsync = _ => { current = false; return Task.FromResult(true); };
        Remove();
        current = true;
        model.ConfirmAsync = _ => { model.SelectedApplication = model.Applications.Last(); return Task.FromResult(true); };
        Remove();
        Check(host.Retired == 0, "Cancelled, stale and changed selections must not destroy an instance.");
        model.SelectedApplication = model.Applications.First();
        model.ConfirmAsync = text => Task.FromResult(text.Resolve().Contains(application.Name)
            && text.Resolve().Contains(application.Id.ToString("D")) && !text.Resolve().Contains("approval-proof"));
        host.BadReview = true;
        Remove();
        Check(host.Retired == 0, "A review for a different revision cannot be approved.");
        host.BadReview = false;
        Remove();
        Check(host.Retired == 1 && host.RemovalQueries == 1 && model.HasPendingCatalogRemoval,
            "A lost response and wrong receipt keep the pending plan.");
        Authorize();
        Check(host.Issued == 5 && shown == 1, "An unresolved immediate removal prevents a new uninstall authorization.");
        Remove();
        model.CheckCatalogRemovalCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.Retired == 1 && host.RemovalQueries == 2 && !model.HasPendingCatalogRemoval
            && model.Applications.All(a => a.Id != application.Id), "Only a matching receipt clears the deleted instance.");
        Console.WriteLine($"PASS {language} desktop retained removal checked review, selection and control changes, lost response and matching receipt.");
        model.SelectedApplication = null;
        void Volumes() => model.ManageRetainedVolumesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        var volume = host.Volume = new RetainedVolumeDto(application.Id, "content",
            "relaxkonos-ad-" + application.Id.ToString("N")[..12] + "-content",
            $"uplan-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, null);
        var selections = 0;
        model.SelectRetainedVolumeAsync = rows =>
        {
            selections++;
            return Task.FromResult<RetainedVolumeDto?>(rows.Single());
        };
        model.ConfirmAsync = _ => Task.FromResult(false);
        host.Volume = volume with { Name = $"relaxkonos-ca-{application.Id:N}_foreign" };
        Volumes();
        Check(selections == 0 && host.VolumeWrites == 0, "A mismatched Compose key cannot reach the picker.");
        host.Volume = volume with { Name = $"relaxkonos-ca-{application.Id:N}_content" };
        Volumes();
        Check(selections == 1 && host.VolumeWrites == 0, "A database volume must be selectable independently.");
        host.Volume = volume;
        model.ConfirmAsync = _ => Task.FromResult(false);
        Volumes();
        model.ConfirmAsync = _ => { current = false; return Task.FromResult(true); };
        Volumes();
        current = true;
        model.ConfirmAsync = text => Task.FromResult(text.Resolve().Contains(volume.Name) &&
            text.Resolve().Contains(volume.ApplicationId.ToString("D")) && !text.Resolve().Contains("volume-proof"));
        host.BadReview = true;
        Volumes();
        host.BadReview = false;
        Check(host.VolumeWrites == 0, "Cancelled, stale or mismatched volume selection cannot dispatch.");
        Volumes();
        Check(host.VolumeWrites == 1 && host.VolumeReads == 1 && !model.HasError && model.StatusText.Resolve().Contains(volume.Name),
            "A single dispatch and receipt lookup must recover a lost response.");
        Volumes();
        Check(host.VolumeReads == 2 && model.HasError && !model.HasStatus, "Unverified volume receipt cannot be reported as successful.");
        Volumes();
        Check(host.VolumeReads == 3 && model.HasError && !model.HasStatus, "Unrelated volume receipt cannot be reported as successful.");
        foreach (var result in new[] { RetainedVolumeOutcome.Unverified, RetainedVolumeOutcome.Removed })
        {
            host.Volume = volume with { LastAttempt = new($"uplan-{Guid.NewGuid():N}", volume.ApplicationId, volume.Key,
                result, DateTimeOffset.UtcNow) };
            Volumes();
            Check(host.VolumeWrites == 3, "An unresolved or completed volume is never dispatched again.");
        }
        Console.WriteLine($"PASS {language} desktop retained volume checked detached selection, control change, review drift, lost reply and replay.");
    }

    /// <summary>The two-pane workspace: the list, the facts, and the actions that apply to the observed state.</summary>
    private static void Wide(string language, string output)
    {
        var model = Model(out var backupHost);
        var view = ApplicationDeploymentsWorkspace.Create(model);
        var window = new Window { Width = 1220, Height = 800, Content = view };
        try
        {
            window.Show();
            Pump(window);

            Check(model.Applications.Count == 2 && model.HasSelection,
                language + ": the list loads every application and selects one.");
            Check(model.EndpointAddress == "127.0.0.1:18080" && model.CanOpenEndpoint && model.IsReadinessHealthy,
                language + ": a running HTTP workload reads back a dialable address and a healthy readiness verdict.");
            Check(model.ShowStopAction && model.ShowRestartAction && !model.ShowStartAction,
                language + ": a running instance offers stop and restart, not start.");
            Check(view.FindControl<StackPanel>("EmptyDetailPanel")!.IsVisible == false,
                language + ": the detail page replaces the empty notice as soon as an application is selected.");
            Capture(window, Path.Combine(output, language + "-overview.png"), 1220, 800);

            // Rollback is reached from the revision it returns to.
            Check(model.ShowRollbackHint && !model.CanRollback,
                language + ": rollback is unavailable before a revision is chosen.");
            model.SelectedRevision = model.Revisions.First(revision => !revision.IsCurrent);
            Dispatcher.UIThread.RunJobs();
            Check(model.CanRollback && model.RollbackActionText.Contains(model.SelectedRevision.NumberText, StringComparison.Ordinal),
                language + ": selecting an older revision names the rollback target.");
            model.SelectedRevision = model.Revisions.First(revision => revision.IsCurrent);
            Dispatcher.UIThread.RunJobs();
            Check(!model.CanRollback && model.SelectedRevisionIsCurrent,
                language + ": the current revision reads as the running one instead of as a disabled rollback.");

            Check(model.Operations.Count == 2 && model.Operations[0].StateSucceeded && model.Operations[1].StateFailed
                && !model.Operations[0].StateFailed,
                language + ": operation rows carry the tone of the state the server recorded.");
            CheckNoLeakedKeys(view, language);

            view.FindControl<TabControl>("DetailTabs")!.SelectedIndex = 0;
            Pump(window);
            Capture(window, Path.Combine(output, language + "-revisions.png"), 1220, 800);
            view.FindControl<TabControl>("DetailTabs")!.SelectedIndex = 1;
            Pump(window);
            Capture(window, Path.Combine(output, language + "-operations.png"), 1220, 800);

            view.FindControl<TabControl>("DetailTabs")!.SelectedIndex = 3;
            model.CanTransferDescriptor = () => true;
            var appId = model.SelectedApplication!.Id;
            var time = DateTimeOffset.UtcNow;
            backupHost.Backup = new(Guid.NewGuid(), Guid.NewGuid(), appId, null, BackupRecoveryOperationState.Verified, "test",
                "AES-256-GCM", [new(BackupObjectKind.ApplicationDefinition, appId.ToString("D"), "catalog-transaction", 128,
                    new string('A', 64))], time, time);
            model.RefreshDefinitionBackupsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Pump(window);
            var list = view.FindControl<ListBox>("DefinitionBackupsList")!;
            list.SelectedIndex = 0;
            Pump(window);
            Check(list.IsEffectivelyVisible && model.CanRemoveBackup && model.SelectedBackup!.Id == backupHost.Backup.BackupId,
                language + " verified backup tab binds selection to the reviewed ID.");
            CheckNoLeakedKeys(view, language);
            Capture(window, Path.Combine(output, language + "-backups.png"), 1220, 800);

            // A stopped instance swaps the lifecycle pair.
            model.SelectedApplication = model.Applications[1];
            Dispatcher.UIThread.RunJobs();
            Check(model.SelectedBackup == null && model.DefinitionBackups.Count == 0,
                language + " application switch clears backup selection.");
            Check(model.ShowStartAction && !model.ShowStopAction,
                language + ": a stopped instance offers start instead of stop and restart.");
            Check(model.HasEndpointAddress == false && model.CanOpenEndpoint == false,
                language + ": a workload without a published port offers no address and no browser action.");
        }
        finally { window.Close(); }
    }

    /// <summary>Below 900 DIP the list and the detail become two pages instead of two crushed columns.</summary>
    private static void Narrow(ShellSettings settings, string output)
    {
        var languageBefore = settings.Language;
        settings.Language = "zh-CN";
        Dispatcher.UIThread.RunJobs();
        try
        {
            var model = Model(out _);
            var view = ApplicationDeploymentsWorkspace.Create(model);
            var window = new Window { Width = 640, Height = 760, Content = view };
            try
            {
                window.Show();
                Pump(window);
                var list = view.FindControl<Border>("ListPane")!;
                var detail = view.FindControl<Grid>("DetailHost")!;
                var back = view.FindControl<Button>("BackToListButton")!;
                Check(list.IsVisible && !detail.IsVisible,
                    "A narrow window opens on the application list instead of two squeezed columns.");
                Capture(window, Path.Combine(output, "narrow-list.png"), 640, 760);

                model.SelectedApplication = model.Applications[1];
                Pump(window);
                Check(detail.IsVisible && !list.IsVisible && back.IsVisible,
                    "Selecting an application moves a narrow window to its detail page and offers the way back.");
                Capture(window, Path.Combine(output, "narrow-detail.png"), 640, 760);

                back.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Pump(window);
                Check(list.IsVisible && !detail.IsVisible && model.HasSelection,
                    "The back action returns to the list without dropping the selection.");
                var items = view.FindControl<ListBox>("ApplicationList")!;
                Check(items.IsKeyboardFocusWithin, "Back restores keyboard focus to the application list.");
                window.KeyPress(Avalonia.Input.Key.Enter, default, Avalonia.Input.PhysicalKey.Enter, null);
                window.KeyRelease(Avalonia.Input.Key.Enter, default, Avalonia.Input.PhysicalKey.Enter, null);
                Pump(window);
                Check(detail.IsVisible, "Enter reopens the selected application.");
                back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(window);
                model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Pump(window);
                Check(list.IsVisible && !detail.IsVisible, "Refresh preserves the list page.");
                var item = items.ContainerFromIndex(items.SelectedIndex)!;
                var point = item.TranslatePoint(new Point(16, 16), window)!.Value;
                window.MouseDown(point, Avalonia.Input.MouseButton.Left);
                window.MouseUp(point, Avalonia.Input.MouseButton.Left);
                Pump(window);
                Check(detail.IsVisible, "Clicking the selected row reopens its detail.");
            }
            finally { window.Close(); }
        }
        finally
        {
            settings.Language = languageBefore;
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>A server with no deployments must not look like a failed load.</summary>
    private static void EmptyState(ShellSettings settings, string output)
    {
        var languageBefore = settings.Language;
        settings.Language = "zh-CN";
        Dispatcher.UIThread.RunJobs();
        try
        {
            var model = Model(out _, empty: true);
            var view = ApplicationDeploymentsWorkspace.Create(model);
            var window = new Window { Width = 1220, Height = 800, Content = view };
            try
            {
                window.Show();
                Pump(window);
                Check(!model.HasApplications && view.FindControl<Border>("EmptyListPanel")!.IsVisible
                    && view.FindControl<StackPanel>("EmptyDetailPanel")!.IsVisible,
                    "An empty server explains the list and the detail page instead of showing two blank surfaces.");
                Capture(window, Path.Combine(output, "empty.png"), 1220, 800);
            }
            finally { window.Close(); }
        }
        finally
        {
            settings.Language = languageBefore;
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>While an operation is running, every write is withheld and cancel is the live action.</summary>
    private static void BusyState(ShellSettings settings, string output)
    {
        var languageBefore = settings.Language;
        settings.Language = "zh-CN";
        Dispatcher.UIThread.RunJobs();
        try
        {
            var model = Model(out _, busy: true);
            var view = ApplicationDeploymentsWorkspace.Create(model);
            var window = new Window { Width = 1220, Height = 800, Content = view };
            try
            {
                window.Show();
                Pump(window);
                Check(model.IsOperationRunning && model.HasActiveOperation,
                    "The workspace reattaches to a running operation instead of waiting for the request that queued it.");
                Check(!model.CanAct && !view.FindControl<Button>("NewDeploymentButton")!.IsEffectivelyEnabled,
                    "Starting a second deployment is withheld while one is running.");
                Check(model.CanCancelActiveOperation
                    && view.FindControl<Button>("CancelOperationButton")!.IsEffectivelyEnabled,
                    "Cancelling stays available while the operation is running and cancellable.");
                Check(view.FindControl<Border>("ActiveOperationBar")!.IsVisible,
                    "The running operation keeps its own bar with the stage and the log toggle.");
                Capture(window, Path.Combine(output, "busy.png"), 1220, 800);
            }
            finally { window.Close(); }
        }
        finally
        {
            settings.Language = languageBefore;
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>A refused read is stated in the page and the status bar, not only in a tooltip.</summary>
    private static void RefusedState(ShellSettings settings, string output)
    {
        var languageBefore = settings.Language;
        settings.Language = "zh-CN";
        Dispatcher.UIThread.RunJobs();
        try
        {
            var model = Model(out var stub);
            stub.FailSnapshots = true;
            model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            var view = ApplicationDeploymentsWorkspace.Create(model);
            var window = new Window { Width = 1220, Height = 800, Content = view };
            try
            {
                window.Show();
                Pump(window);
                Check(model.HasError && model.Applications.Count == 2,
                    "A refused snapshot keeps the loaded list and states the failure.");
                Check(model.Revisions.Count == 2 && model.Operations.Count == 2,
                    "A refused refresh keeps the revisions and operations already on screen.");
                CheckNoLeakedKeys(view, "zh-CN refused");
                Capture(window, Path.Combine(output, "refused.png"), 1220, 800);
            }
            finally { window.Close(); }
        }
        finally
        {
            settings.Language = languageBefore;
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static void DarkAppearance(ShellSettings settings, string output)
    {
        var languageBefore = settings.Language;
        var appearanceBefore = settings.Appearance;
        settings.Language = "zh-CN";
        settings.Appearance = settings.Appearance with { Mode = ThemeKind.Dark };
        Dispatcher.UIThread.RunJobs();
        try
        {
            var model = Model(out _);
            var view = ApplicationDeploymentsWorkspace.Create(model);
            var window = new Window { Width = 1220, Height = 800, Content = view };
            try
            {
                window.Show();
                Pump(window);
                CheckNoLeakedKeys(view, "zh-CN dark");
                Capture(window, Path.Combine(output, "dark.png"), 1220, 800);
            }
            finally { window.Close(); }
        }
        finally
        {
            settings.Language = languageBefore;
            settings.Appearance = appearanceBefore;
            Dispatcher.UIThread.RunJobs();
        }
    }

    internal static Control BusyWorkspace() => ApplicationDeploymentsWorkspace.Create(Model(out _, busy: true));

    private static void VerifyDeleteConfirmation()
    {
        foreach (var action in new[] { "stop", "restart" })
        {
            var selection = Model(out var fixture);
            var first = selection.SelectedApplication!;
            var command = action == "stop" ? selection.StopApplicationCommand : selection.RestartApplicationCommand;
            var receipt = fixture.Snapshots[first.Id].Operations.First() with
            {
                Kind = action == "stop" ? DeploymentOperationKind.Stop : DeploymentOperationKind.Restart
            };
            fixture.AcceptedDeployment = receipt;
            var prompts = 0;
            selection.ConfirmAsync = _ =>
            {
                prompts++;
                selection.SelectedApplication = selection.Applications.Last();
                selection.SelectedApplication = first;
                return Task.FromResult(true);
            };
            command.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(prompts == 1 && fixture.DeploymentCalls == 0, "Reselecting the original application invalidates " + action);
            selection.ConfirmAsync = _ => Task.FromResult(true);
            var delayed = new TaskCompletionSource<DeploymentOperationDto>();
            fixture.DeploymentReply = delayed.Task;
            var work = command.ExecuteAsync(null);
            Check(fixture.DeploymentCalls == 1 && !work.IsCompleted &&
                fixture.LifecycleRequest is { Confirmed: true } lifecycle && lifecycle.ExpectedUpdatedAt == first.Model.UpdatedAt,
                "Fresh confirmation queues the reviewed version for " + action);
            selection.SelectedApplication = selection.Applications.Last();
            delayed.SetResult(receipt);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!work.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
            Check(work.IsCompletedSuccessfully && selection.SelectedApplication?.Id != first.Id &&
                selection.ActiveOperation == null, "Late receipt cannot change another application after " + action);
        }
        Console.WriteLine("PASS desktop stop and restart reject stale confirmations and ignore late receipts after selection changes.");
        var model = Model(out var host);
        var reviewed = model.SelectedApplication!.Model;
        void Submit() => model.DeleteApplicationCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        model.ConfirmAsync = _ =>
        {
            model.SelectedApplication = model.Applications.Last();
            return Task.FromResult(true);
        };
        Submit();
        Check(host.DeleteRequests.Count == 0, "Switching applications invalidates a delete confirmation.");
        model.SelectedApplication = model.Applications.First();
        var changed = reviewed with { UpdatedAt = reviewed.UpdatedAt.AddTicks(1) };
        model.ConfirmAsync = _ =>
        {
            host.Applications[0] = changed;
            host.Snapshots[changed.Id] = host.Snapshots[changed.Id] with { Application = changed };
            model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            return Task.FromResult(true);
        };
        Submit();
        Check(host.DeleteRequests.Count == 0, "Refreshing the selected definition invalidates its delete confirmation.");
        model.ConfirmAsync = _ => Task.FromResult(true);
        Submit();
        Check(host.DeleteRequests is [{ Confirmed: true, DeleteVolumes: false } request] &&
            request.ExpectedUpdatedAt == changed.UpdatedAt, "Only a fresh confirmation may delete the reviewed definition.");
        Console.WriteLine("PASS desktop delete confirmation binds application and definition version and retains volumes.");
    }

    private static void VerifyDeploymentLogs()
    {
        var model = Model(out var host);
        var app = model.SelectedApplication!.Model;
        var receipt = new DeploymentLogDto(app.Id, app.ContainerId, app.CurrentRevisionId, ["authorized"], true);
        void Read(Task<DeploymentLogDto> result)
        {
            host.LogResult = result;
            model.LoadLogsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        }
        Read(Task.FromResult(receipt));
        Check(model.LogText == "authorized" && model.IsLogTruncated, "The selected deployment can read its own logs.");
        foreach (var changed in new[] { receipt with { ApplicationId = Guid.NewGuid() },
            receipt with { ContainerId = new string('b', 64) }, receipt with { RevisionId = Guid.NewGuid() },
            receipt with { ContainerId = null }, receipt with { Lines = [new string('a', 513)] } })
        {
            Read(Task.FromResult(changed));
            Check(!model.HasLog && !model.IsLogTruncated && model.LogText.Length == 0, "Mismatched deployment log receipt displayed.");
        }
        Read(Task.FromResult(receipt));
        Read(Task.FromException<DeploymentLogDto>(new UnauthorizedAccessException()));
        Check(!model.HasLog && !model.IsLogTruncated, "A denied read retained output.");
        var pending = new TaskCompletionSource<DeploymentLogDto>();
        host.LogResult = pending.Task;
        var late = model.LoadLogsCommand.ExecuteAsync(null);
        host.Applications[0] = app with { ContainerId = new string('e', 64) };
        model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        pending.SetResult(receipt);
        Dispatcher.UIThread.RunJobs();
        Check(late.IsCompletedSuccessfully && !model.HasLog, "Late log response survived a same-application refresh.");
        Console.WriteLine("PASS desktop deployment log identity, denied refresh and stale same-application response.");
    }

    private static ApplicationDeploymentsViewModel Model(out DeploymentHostStub stub, bool empty = false, bool busy = false)
    {
        var client = DispatchProxy.Create<IServerApplicationDeployments, DeploymentHostStub>();
        stub = (DeploymentHostStub)(object)client;
        stub.Seed(empty, busy);
        var model = new ApplicationDeploymentsViewModel(client, new DeploymentTestPermissions(), DeploymentLabel);
        model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        return model;
    }

    private static void Capture(Window window, string path, int width, int height)
    {
        Pump(window);
        var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The window did not render a frame.");
        using var fallback = frame;
        using (var bitmap = new RenderTargetBitmap(new PixelSize(width, height)))
        {
            bitmap.Render(window);
            bitmap.Save(path);
        }
    }

    private static void Pump(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static void CheckNoLeakedKeys(Control view, string label)
    {
        var leaked = view.GetVisualDescendants().OfType<TextBlock>()
            .Select(block => block.Text)
            .Where(text => text is not null
                && (text.Contains("application_deployments.", StringComparison.Ordinal)
                    || text.Contains("application-deployment.", StringComparison.Ordinal)
                    || text.Contains("[missing", StringComparison.Ordinal)))
            .ToList();
        Check(leaked.Count == 0, label + ": every visible label resolves"
            + (leaked.Count > 0 ? " (" + leaked[0] + ")" : ""));
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
}

/// <summary>A server-side fixture with two deployments, two revisions, one succeeded and one failed
/// operation, and an optional running operation for the busy state.</summary>
public class DeploymentRefreshFixture : EventAlertsAuthFixture
{
    public SessionDto? Login { get; set; }
    public TaskCompletionSource<string?> Refresh { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Requests { get; private set; }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name == "get_CurrentSession") return Login;
        if (method?.Name != nameof(IAuthSession.GetAccessTokenAsync)) return base.Invoke(method, args);
        Requests++;
        return Refresh.Task;
    }
}

public class DeploymentHostStub : DispatchProxy
{
    public IReadOnlyList<ApplicationCatalogTemplateDto> Catalog { get; set; } = [];
    public List<ApplicationDto> Applications { get; } = [];
    public List<DeleteApplicationRequest> DeleteRequests { get; } = [];
    private Task<DeploymentOperationDto> RejectDelete(DeleteApplicationRequest request)
    {
        DeleteRequests.Add(request);
        return Task.FromException<DeploymentOperationDto>(new IOException("test refusal"));
    }
    public Task<DeploymentLogDto>? LogResult { get; set; }
    public BackupManifestDto? Backup { get; set; }
    public int VolumeReads, VolumeWrites;
    public RetainedVolumeDto Volume = null!;
    private Task<RetainedVolumeReceipt> DeleteVolume(RetainedVolumeRequest request)
    {
        if (request.ConfirmedApplicationId != Volume.ApplicationId || request.ConfirmedVolumeName != Volume.Name ||
            request.Review.Proof != "volume-proof" || request.Review.PlanId != _removalPlan) throw new InvalidDataException();
        VolumeWrites++;
        return Task.FromException<RetainedVolumeReceipt>(new IOException("lost response"));
    }

    public int Retired, RemovalQueries;
    public bool BadReview;
    private readonly string _removalPlan = $"uplan-{Guid.NewGuid():N}";
    private Task<CatalogRemovalReceipt> Retire(Guid id, CatalogRemovalRequest request)
    {
        if (request.ConfirmedApplicationId != id || request.ConfirmedName != Applications[0].Name
            || request.Review.PlanId != _removalPlan || request.Review.Proof != "approval-proof"
            || request.ToString().Contains("approval-proof")) throw new InvalidDataException();
        Retired++;
        Applications.RemoveAll(a => a.Id == id);
        Snapshots.Remove(id);
        return Task.FromException<CatalogRemovalReceipt>(new IOException("lost response"));
    }

    public int RemovedBackups, ReceiptReads;
    public int Issued, Revoked;
    public string GrantFault = "";
    private string? _issuedCode;

    private Task<CatalogUninstallAuthorization> IssueCatalogGrant(Guid id, CatalogRemovalRequest request)
    {
        if (id != Applications[0].Id || request.ConfirmedApplicationId != id ||
            request.ConfirmedName != Applications[0].Name || request.Review.PlanId != _removalPlan ||
            request.Review.Proof != "uninstall-proof" || request.ToString().Contains("uninstall-proof"))
            throw new InvalidDataException();
        Issued++;
        if (GrantFault == "lost") throw new IOException();
        var target = GrantFault == "identity" ? Guid.NewGuid() : id;
        _issuedCode = $"dpl-{target:N}-" + new string('a', 64);
        return Task.FromResult(new CatalogUninstallAuthorization(GrantFault == "plan" ? "other" : _removalPlan,
            id, _issuedCode, request.Review.ExpiresAt.AddSeconds(GrantFault == "expiry" ? 1 : -1)));
    }

    private Task<DefinitionBackupUninstallAuthorization> IssueGrant(Guid id, DefinitionBackupRemovalRequest request)
    {
        var plan = BackupPlan(id);
        if (request.ConfirmedBackupId != id || request.Review.PlanId != plan ||
            request.Review.Proof != "uninstall-proof" || request.ToString().Contains("uninstall-proof"))
            throw new InvalidDataException();
        Issued++;
        if (GrantFault == "lost" || GrantFault == "lost-last" && id == Backup!.BackupId) throw new IOException();
        var target = GrantFault == "identity" ? Guid.NewGuid() : id;
        var code = $"bdf-{target:N}-{Guid.NewGuid():N}{Guid.NewGuid():N}";
        _backupCodes.Add(code);
        return Task.FromResult(new DefinitionBackupUninstallAuthorization(GrantFault == "plan" ? "other" : plan,
            id, code, request.Review.ExpiresAt.AddSeconds(GrantFault == "expiry" ? 1 : -1)));
    }

    public BackupManifestDto? SecondBackup { get; set; }
    private readonly string _secondBackupPlan = $"uplan-{Guid.NewGuid():N}";
    private readonly HashSet<string> _backupCodes = [];
    public List<string> RevokedBackupCodes { get; } = [];
    private string BackupPlan(Guid id) => id == Backup!.BackupId ? _backupPlan :
        id == SecondBackup?.BackupId ? _secondBackupPlan : throw new InvalidDataException();

    private Task RevokeBackupGrant(string code)
    {
        if (!_backupCodes.Remove(code)) throw new InvalidDataException();
        Revoked++;
        RevokedBackupCodes.Add(code);
        if (GrantFault == "revoke-first" && code.StartsWith($"bdf-{SecondBackup!.BackupId:N}-")) throw new IOException();
        return Task.CompletedTask;
    }

    private Task RevokeGrant(string code)
    {
        if (code != _issuedCode) throw new InvalidDataException();
        Revoked++;
        _issuedCode = null;
        return Task.CompletedTask;
    }

    private readonly string _backupPlan = $"uplan-{Guid.NewGuid():N}";
    private Task<DefinitionBackupRemovalReceipt> RemoveBackup(Guid id, DefinitionBackupRemovalRequest request)
    {
        if (id != Backup!.BackupId || request.ConfirmedBackupId != id || request.Review.PlanId != _backupPlan)
            throw new InvalidDataException();
        RemovedBackups++;
        return Task.FromException<DefinitionBackupRemovalReceipt>(new IOException("lost response"));
    }
    public byte[] Descriptor { get; set; } = [];
    public ApplicationDto? Original { get; set; }
    public Task<DeploymentDescriptorBackup>? PendingExport { get; set; }
    public int Exports { get; private set; }
    private Task<DeploymentDescriptorBackup> Export()
    {
        Exports++;
        return PendingExport ?? Task.FromResult(new DeploymentDescriptorBackup(Descriptor));
    }
    public int Rebinds { get; private set; }
    public string? RebindKey { get; private set; }
    private Task<ApplicationDto> Rebind(Guid id, RestoreDeploymentDescriptorRequest request, string key)
    {
        Rebinds++;
        if (Original?.Id != id || !request.Confirmed || !request.Data.SequenceEqual(Descriptor)) throw new InvalidDataException();
        RebindKey = key;
        Applications.Add(Original);
        return Task.FromResult(Original);
    }
    public List<Guid> DeployTargets { get; } = [];

    public DeploymentSourceInputDto? LastSource { get; private set; }

    private Task<DeploymentOperationDto> RejectDeployment(Guid target, DeployApplicationRequest request)
    {
        LastSource = request.Source;
        DeployTargets.Add(target);
        return Task.FromException<DeploymentOperationDto>(new IOException("test refusal"));
    }
    public Dictionary<Guid, ApplicationDeploymentSnapshotDto> Snapshots { get; } = [];
    public DeploymentOperationDto? ActiveOperation { get; set; }
    public Task<ApplicationDto>? DefinitionReply { get; set; }
    public Task<DeploymentOperationDto>? DeploymentReply { get; set; }
    public Task<DeploymentOperationDiagnosticsDto?>? DiagnosticsReply { get; set; }
    public int DeploymentCalls { get; private set; }
    public ApplicationLifecycleRequest? LifecycleRequest { get; private set; }
    private Task<DeploymentOperationDto> AcceptLifecycle(ApplicationLifecycleRequest request, DeploymentOperationDto value)
    {
        LifecycleRequest = request;
        return Accept(value);
    }
    private Task<DeploymentOperationDto> Accept(DeploymentOperationDto value)
    {
        DeploymentCalls++;
        return DeploymentReply ?? Task.FromResult(value);
    }
    public DeploymentOperationDto? AcceptedDeployment { get; set; }
    public Task<DeploymentOperationDto>? Cancellation { get; set; }
    public Task<ApplicationDeploymentSnapshotDto?>? NextSnapshot { get; set; }
    public Task<ApplicationImageTagsDto>? TagLookup { get; set; }
    public Task<DeploymentStagedFileDto>? Upload { get; set; }
    public IProgress<DeploymentUploadProgress>? UploadProgress { get; private set; }
    public Action<DeploymentLiveLogSnapshot>? Receive { get; private set; }
    public Action<DeploymentLogConnectionState>? ConnectionChanged { get; private set; }
    public CancellationToken LogToken { get; private set; }

    private IAsyncDisposable Watch(object?[] args)
    {
        Receive = (Action<DeploymentLiveLogSnapshot>)args[1]!;
        ConnectionChanged = (Action<DeploymentLogConnectionState>)args[2]!;
        LogToken = (CancellationToken)args[3]!;
        return new MemoryStream();
    }

    public Stream? UploadSource { get; private set; }
    private Task<DeploymentStagedFileDto> StartUpload(object?[] args)
    {
        UploadSource = (Stream)args[1]!;
        UploadProgress = (IProgress<DeploymentUploadProgress>?)args[2];
        return Upload!;
    }
    public int FileRequests { get; private set; }
    public bool FailSnapshots { get; set; }
    public CatalogApplicationTopologyDto? Topology { get; set; }
    public CatalogApplicationInstallDto? InstallReceipt { get; set; }
    public (string Id, string Version, int Port)? PreviewRequest { get; private set; }
    public InstallCatalogApplicationRequest? InstallRequest { get; private set; }

    public void Seed(bool empty = false, bool busy = false)
    {
        Applications.Clear();
        Snapshots.Clear();
        if (empty) return;

        var shopId = Guid.NewGuid();
        var workerId = Guid.NewGuid();
        var revision1 = Guid.NewGuid();
        var revision2 = Guid.NewGuid();
        var now = DateTimeOffset.Now;

        var shop = new ApplicationDto(shopId, "shop-api", "user:ops", ApplicationSourceKind.Image,
            ApplicationWorkloadKind.Web, ApplicationDesiredState.Running, ApplicationActualState.Running,
            ApplicationReadinessLevel.Http, "/healthz", 8080, 18080, "127.0.0.1",
            new ApplicationEndpointDto("http", 8080, 18080, "127.0.0.1"),
            new ApplicationResourceLimitsDto(1, 512L * 1024 * 1024, 128),
            [new ApplicationVolumeDto("shop-data", "/data")],
            [new ApplicationConfigEntryDto("ASPNETCORE_ENVIRONMENT", "Production")],
            revision2, 2, "relaxkonos-shop-api", new string('a', 64), null, "shop.example.com",
            now.AddDays(-9), now.AddMinutes(-4));
        var shopRevision2 = new ApplicationRevisionDto(revision2, shopId, 2, ApplicationSourceKind.Image, "2026.1",
            "registry.example.com/shop/api:2.4.0", "registry.example.com/shop/api:2.4.0", "sha256:9f2c0a4d5e6b7c8d9e0f",
            "linux/amd64", null, ApplicationWorkloadKind.Web, ApplicationReadinessLevel.Http, "/healthz",
            "dotnet", ["shop.dll"], 8080, 18080, "127.0.0.1", new ApplicationResourceLimitsDto(),
            [new ApplicationVolumeDto("shop-data", "/data")],
            [new ApplicationConfigEntryDto("ASPNETCORE_ENVIRONMENT", "Production")],
            null, true, "user:ops", now.AddMinutes(-30));
        var shopRevision1 = new ApplicationRevisionDto(revision1, shopId, 1, ApplicationSourceKind.Image, "2026.1",
            "registry.example.com/shop/api:2.3.1", "registry.example.com/shop/api:2.3.1", "sha256:1a2b3c4d5e6f7a8b9c0d",
            "linux/amd64", null, ApplicationWorkloadKind.Web, ApplicationReadinessLevel.Http, "/healthz",
            "dotnet", ["shop.dll"], 8080, 18080, "127.0.0.1", new ApplicationResourceLimitsDto(),
            [new ApplicationVolumeDto("shop-data", "/data")],
            [new ApplicationConfigEntryDto("ASPNETCORE_ENVIRONMENT", "Production")],
            null, false, "user:ops", now.AddDays(-3));

        var worker = new ApplicationDto(workerId, "worker-report", "user:ops", ApplicationSourceKind.PythonProject,
            ApplicationWorkloadKind.Worker, ApplicationDesiredState.Stopped, ApplicationActualState.Stopped,
            ApplicationReadinessLevel.Process, null, 9000, null, "127.0.0.1", null,
            new ApplicationResourceLimitsDto(), [], [], revision1, 1, "relaxkonos-worker-report", new string('c', 64),
            null, null, now.AddDays(-2), now.AddHours(-3));
        var workerRevision = new ApplicationRevisionDto(revision1, workerId, 1, ApplicationSourceKind.PythonProject,
            "2026.1", "report-worker", "localhost/relaxkonos/worker-report:1", "sha256:7a8b9c0d1e2f3a4b5c6d",
            "linux/amd64", "python:3.12-slim", ApplicationWorkloadKind.Worker, ApplicationReadinessLevel.Process,
            null, "python", ["worker.py"], 9000, null, "127.0.0.1", new ApplicationResourceLimitsDto(),
            [], [], null, true, "user:ops", now.AddDays(-2));

        var succeeded = new DeploymentOperationDto(Guid.NewGuid(), shopId, "shop-api",
            DeploymentOperationKind.Deploy, revision2, 2, DeploymentOperationState.Succeeded,
            DeploymentStage.Completed, 100, null, null, "user:ops",
            now.AddMinutes(-35), now.AddMinutes(-35), now.AddMinutes(-31), false);
        var failed = new DeploymentOperationDto(Guid.NewGuid(), shopId, "shop-api",
            DeploymentOperationKind.Deploy, revision2, 2, DeploymentOperationState.Failed,
            DeploymentStage.HealthChecking, null, "application-deployment.health_check_timeout",
            "application-deployment.drift_container_missing", "user:ops",
            now.AddMinutes(-52), now.AddMinutes(-52), now.AddMinutes(-49), false);
        var running = new DeploymentOperationDto(Guid.NewGuid(), shopId, "shop-api",
            DeploymentOperationKind.Deploy, revision2, 2, DeploymentOperationState.Running,
            DeploymentStage.HealthChecking, 60, null, null, "user:ops",
            now.AddMinutes(-2), now.AddMinutes(-2), null, true);

        Applications.Add(shop);
        Applications.Add(worker);
        Snapshots[shopId] = new ApplicationDeploymentSnapshotDto(shop, [shopRevision2, shopRevision1],
            [succeeded, failed], busy ? running : null);
        Snapshots[workerId] = new ApplicationDeploymentSnapshotDto(worker, [workerRevision], []);
        ActiveOperation = busy ? running : null;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        "ReviewCatalogUninstallAsync" => Task.FromResult(new CatalogRemovalReview(_removalPlan, Applications[0].Id,
            Applications[0].Name, BadReview ? Guid.NewGuid() : Applications[0].CurrentRevisionId!.Value,
            2, 1, 1, DateTimeOffset.UtcNow.AddMinutes(2), "uninstall-proof")),
        "AuthorizeCatalogUninstallAsync" => IssueCatalogGrant((Guid)args![0]!, (CatalogRemovalRequest)args[1]!),
        "RevokeCatalogUninstallAsync" => RevokeGrant((string)args![0]!),
        "ListRetainedVolumesAsync" => Task.FromResult<IReadOnlyList<RetainedVolumeDto>>([Volume]),
        "ReviewRetainedVolumeAsync" => Task.FromResult(new RetainedVolumeReview(_removalPlan, Volume.ApplicationId,
            Volume.Key, Volume.Name, BadReview ? "other" : Volume.InstanceRemovalPlanId, DateTimeOffset.UtcNow.AddMinutes(1), "volume-proof")),
        "ApplyRetainedVolumeAsync" => DeleteVolume((RetainedVolumeRequest)args![2]!),
        "GetRetainedVolumeReceiptAsync" => Task.FromResult(new RetainedVolumeReceipt((string)args![2]!, (Guid)args[0]!,
            ++VolumeReads == 3 ? "other" : (string)args[1]!,
            VolumeReads == 2 ? RetainedVolumeOutcome.Unverified : RetainedVolumeOutcome.Removed, DateTimeOffset.UtcNow)),
        "ReviewCatalogRemovalAsync" => Task.FromResult(new CatalogRemovalReview(_removalPlan, Applications[0].Id,
            Applications[0].Name, BadReview ? Guid.NewGuid() : Applications[0].CurrentRevisionId!.Value,
            2, 1, 1, DateTimeOffset.UtcNow.AddMinutes(2), "approval-proof")),
        "ApplyCatalogRemovalAsync" => Retire((Guid)args![0]!, (CatalogRemovalRequest)args[1]!),
        "GetCatalogRemovalReceiptAsync" => Task.FromResult(new CatalogRemovalReceipt((string)args![1]!,
            ++RemovalQueries == 1 ? Guid.NewGuid() : (Guid)args[0]!, DateTimeOffset.UtcNow)),
        "ListTemplatesAsync" => Task.FromResult<IReadOnlyList<ApplicationDeploymentTemplateDto>>([]),
        "ListCatalogAsync" => Task.FromResult(Catalog),
        "PreviewCatalogTopologyAsync" => PreviewTopology((string)args![0]!, (string)args[1]!, (int)args[2]!),
        "InstallCatalogAsync" => Install((InstallCatalogApplicationRequest)args![0]!),
        "ListDefinitionBackupsAsync" => Task.FromResult<IReadOnlyList<BackupManifestDto>>(SecondBackup is { } second ? [Backup!, second] : [Backup!]),
        "ReviewDefinitionBackupUninstallAsync" => Task.FromResult(new DefinitionBackupRemovalReview(BackupPlan((Guid)args![0]!),
            (Guid)args[0]!, Backup!.ApplicationId, Backup.VerifiedAt!.Value, 128, DateTimeOffset.UtcNow.AddMinutes(2), "uninstall-proof")),
        "AuthorizeDefinitionBackupUninstallAsync" => IssueGrant((Guid)args![0]!, (DefinitionBackupRemovalRequest)args[1]!),
        "RevokeDefinitionBackupUninstallAsync" => RevokeBackupGrant((string)args![0]!),
        "ReviewDefinitionBackupRemovalAsync" => Task.FromResult(new DefinitionBackupRemovalReview(_backupPlan,
            Backup!.BackupId, Backup.ApplicationId, Backup.VerifiedAt!.Value, 128, DateTimeOffset.UtcNow.AddMinutes(2), "proof")),
        "ApplyDefinitionBackupRemovalAsync" => RemoveBackup((Guid)args![0]!, (DefinitionBackupRemovalRequest)args[1]!),
        "GetDefinitionBackupRemovalReceiptAsync" => Task.FromResult(new DefinitionBackupRemovalReceipt((string)args![1]!,
            (Guid)args[0]!, Backup!.ApplicationId, DateTimeOffset.UtcNow, ++ReceiptReads == 1)),
        "ExportDescriptorAsync" => Export(),
        "RestoreDescriptorAsync" => Rebind((Guid)args![0]!, (RestoreDeploymentDescriptorRequest)args[1]!, (string)args[2]!),
        "ListApplicationsAsync" => Task.FromResult<IReadOnlyList<ApplicationDto>>([.. Applications]),
        "LifecycleAsync" when AcceptedDeployment is { } lifecycle => AcceptLifecycle((ApplicationLifecycleRequest)args![2]!, lifecycle),
        "DeployAsync" or "UpdateCatalogAsync" or "RollbackAsync" or "ReinstallCatalogAsync" or "DeleteAsync"
            when AcceptedDeployment is { } accepted => Accept(accepted),
        "DeployAsync" => RejectDeployment((Guid)args![0]!, (DeployApplicationRequest)args[1]!),
        "CreateApplicationAsync" or "UpdateApplicationAsync" => DefinitionReply ?? Task.FromResult(Applications[0]),
        "UploadArchiveAsync" => StartUpload(args!),
        "WatchLogs" => Watch(args!),
        "CreateFileReferenceAsync" => StageFile(),
        "ListImageTagsAsync" => TagLookup!,
        "GetSnapshotAsync" => Snapshot((Guid)args![0]!),
        "GetOperationAsync" => Task.FromResult(ActiveOperation),
        "CancelOperationAsync" => Cancellation ?? Task.FromResult(ActiveOperation!),
        "GetOperationDiagnosticsAsync" => DiagnosticsReply ?? Task.FromResult<DeploymentOperationDiagnosticsDto?>(
            new(ActiveOperation!.OperationId, ActiveOperation.ApplicationId, ActiveOperation.Kind, ActiveOperation.Stage, null, ["fixture"], false)),
        "DeleteAsync" => RejectDelete((DeleteApplicationRequest)args![1]!),
        "GetLogsAsync" => LogResult ?? Task.FromResult(new DeploymentLogDto((Guid)args![0]!,
            Applications.Single(a => a.Id == (Guid)args[0]!).ContainerId,
            Applications.Single(a => a.Id == (Guid)args[0]!).CurrentRevisionId,
            ["2026-11-02T12:00:00Z info: application started", "2026-11-02T12:00:01Z info: listening on :8080"], false)),
        "GetActiveOperationAsync" => Task.FromResult(ActiveOperation),
        _ => throw new InvalidOperationException(method.Name),
    };

    private Task<CatalogApplicationTopologyDto> PreviewTopology(string id, string version, int port)
    {
        PreviewRequest = (id, version, port);
        return Task.FromResult(Topology!);
    }

    private Task<CatalogApplicationInstallDto> Install(InstallCatalogApplicationRequest request)
    {
        InstallRequest = request;
        return Task.FromResult(InstallReceipt!);
    }

    private Task<DeploymentStagedFileDto> StageFile()
    {
        FileRequests++;
        return Task.FromResult(new DeploymentStagedFileDto("current", "current.jar", 42, DateTimeOffset.UtcNow.AddHours(1)));
    }

    private Task<ApplicationDeploymentSnapshotDto?> Snapshot(Guid applicationId)
    {
        if (NextSnapshot is { } pending) { NextSnapshot = null; return pending; }
        if (FailSnapshots) throw new HttpRequestException("the host is unreachable");
        return Task.FromResult(Snapshots.GetValueOrDefault(applicationId));
    }
}

internal sealed class DeploymentTestPermissions : IAppPermissionScope
{
    public AppPermissionStatus GetStatus(string permissionId) => AppPermissionStatus.Granted;
    public bool IsGranted(string permissionId) => true;
    public Task<AppPermissionStatus> RequestAsync(string permissionId, CancellationToken cancellationToken = default)
        => Task.FromResult(AppPermissionStatus.Granted);
    public Task OpenSettingsAsync() => Task.CompletedTask;
}
