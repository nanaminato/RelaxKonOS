using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Apps.Explorer;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using RelaxKonOS.App.ProcessGuardian;
using System.Runtime.CompilerServices;
using System.Reflection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.ProcessGuardian;

internal static class GuardianCapabilityChecks
{
    public static void VerifyViews(ISystemLanguage language, ShellSettings settings)
    {
        var guardian = DispatchProxy.Create<IServerGuardian, GuardianCapabilityClient>();
        var views = new ProcessGuardianViews(key => key);
        var model = new ProcessGuardianViewModel(guardian, () => "fixture", () => true, key => key, _ => null);
        var workspace = views.CreateWorkspace(model);
        var table = workspace.GetLogicalDescendants().OfType<DataGrid>().Single();
        if (!ReferenceEquals((table.ItemsSource as Avalonia.Collections.DataGridCollectionView)?.SourceCollection, model.Workloads) || table.Columns.Count != 8)
            throw new InvalidOperationException("Guardian workspace did not bind the workload table.");

        var destinations = new List<string>();
        var result = AppActivationStatus.Unavailable;
        model.OpenApplication = id => { destinations.Add(id); return new AppActivationResult(result); };
        model.AgentNeedsInstallation = true;
        var manage = workspace.GetLogicalDescendants().OfType<Button>().Single(b => b.Command == model.ManageInstallationCommand);
        void Open(AppActivationStatus status, string expectedTarget, string expectedMessage, string expectedAction)
        {
            result = status;
            destinations.Clear();
            model.ManageInstallationCommand.Execute(null);
            if (destinations.Count != 1 || destinations[0] != expectedTarget || model.StatusText != expectedMessage ||
                !Equals(manage.Content, expectedAction))
                throw new InvalidOperationException($"Guardian navigation: {status}, {model.StatusText}, {manage.Content}.");
        }
        const string center = "relaxkonos.server-center", installer = "relaxkonos.appinstaller";
        Open(AppActivationStatus.Unavailable, center, "guardian.install.center_failed", "guardian.install.manage");
        Open(AppActivationStatus.AvailabilityCheckPending, center, "guardian.status.install_required", "guardian.install.manage");
        Open(AppActivationStatus.RouteNotFound, center, "guardian.install.center_missing", "guardian.install.installer");
        Open(AppActivationStatus.Unavailable, installer, "guardian.install.installer_failed", "guardian.install.installer");
        Open(AppActivationStatus.Activated, installer, "guardian.status.install_required", "guardian.install.manage");
        Open(AppActivationStatus.Activated, center, "guardian.status.install_required", "guardian.install.manage");

        var pickedExecutable = false;
        var editor = views.CreateEditor(model, () => { },
            () => { pickedExecutable = true; return Task.CompletedTask; }, () => Task.CompletedTask);
        var picker = editor.GetLogicalDescendants().OfType<Button>().First(button => Equals(button.Content, "guardian.create.browse"));
        picker.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (!pickedExecutable) throw new InvalidOperationException("Guardian editor did not delegate executable selection.");
        var readOnly = new ProcessGuardianViewModel(guardian, () => "fixture", () => true, key => key, _ => null, () => false);
        if (readOnly.OpenCreateWorkloadCommand.CanExecute(null) || readOnly.StartWorkloadCommand.CanExecute(null)
            || !readOnly.OpenLogsCommand.CanExecute(null))
            throw new InvalidOperationException("Guardian did not disable management commands for a read-only grant.");

        var previousLanguage = settings.Language;
        settings.Language = "en-US";
        string Label(string key) => ProcessGuardianLocalization.Resolve(language, key);
        var canManage = false;
        var rows = new ProcessGuardianViewModel(guardian, () => "fixture", () => true, Label, _ => null, () => canManage);
        var list = new ProcessGuardianViews(Label).CreateWorkspace(rows);
        var grid = list.GetLogicalDescendants().OfType<DataGrid>().Single();
        var chosen = new GuardianWorkloadDto("second", "Worker", "Running", "Running", 42, 0);
        rows.Workloads.Add(chosen with { Id = "first", Name = "Other", ActualState = "Future" });
        rows.Workloads.Add(chosen);
        var host = new Window { Width = 360, Height = 320, Content = list };
        host.Show();
        try
        {
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            grid.SelectedItem = rows.Workloads[0];
            grid.Focus();
            settings.Language = "zh-CN";
            rows.OnLanguageChanged(null, new SystemLanguageChangedEventArgs("en-US", "zh-CN"));
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var target = grid.GetVisualDescendants().OfType<Button>().Single(b =>
                b.Name == "WorkloadActions" && ReferenceEquals(b.DataContext, chosen));
            if (!Equals(grid.Columns[1].Header, "操作") ||
                target.TranslatePoint(default, host) is not { } point || point.X + target.Bounds.Width > 360 ||
                point.Y + target.Bounds.Height > 320 || !target.Focus())
                throw new InvalidOperationException("Narrow Guardian action was clipped or not translated.");
            var states = grid.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name == "WorkloadState").Select(t => t.Text).ToArray();
            if (!states.Contains("运行中") || !states.Contains("Future"))
                throw new InvalidOperationException("Guardian state translation or unknown state fallback failed.");
            var directory = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa"));
            using var frame = host.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing Guardian frame.");
            frame.Save(Path.Combine(directory.FullName, "guardian-compact.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            host.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            host.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var options = target.ContextMenu!.Items.OfType<MenuItem>().ToArray();
            if (!target.ContextMenu.IsOpen || options.Length != 7 || !options[0].IsFocused ||
                !Equals(options[0].Header, "查看日志") ||
                options.Any(option => !ReferenceEquals(option.CommandParameter, chosen)) ||
                options.Skip(1).Any(option => option.IsEffectivelyEnabled))
                throw new InvalidOperationException("Guardian keyboard menu lost the target, language, or access checks.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            if (!target.IsFocused || target.ContextMenu.IsOpen)
                throw new InvalidOperationException("Escape did not return to the workload.");
            canManage = true;
            rows.RefreshAccess();
            var updated = chosen with { ProcessId = 777 };
            var service = (GuardianCapabilityClient)(object)guardian;
            service.Rows = [.. Enumerable.Range(1, 30).Select(i => chosen with { Id = $"id-{i}" }), updated];
            rows.ConfirmWorkloadAsync = (title, message, action) => Task.FromResult(
                title == Label("guardian.restart.title") && action == Label("guardian.action.restart") &&
                message.Contains(chosen.Name) && message.Contains(chosen.Id));
            rows.RestartWorkloadCommand.ExecuteAsync(chosen).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var restored = grid.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                b.Name == "WorkloadActions" && ReferenceEquals(b.DataContext, updated));
            if (!ReferenceEquals(grid.SelectedItem, updated) || restored?.TranslatePoint(default, host) is not { } visible ||
                visible.Y < 0 || visible.Y + restored.Bounds.Height > host.Height ||
                !rows.StatusText.Contains("重启") || !rows.StatusText.Contains("Worker") || service.Writes != 1)
                throw new InvalidOperationException("Restart did not reveal the updated row and localized result.");
            var search = list.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "WorkloadFilter");
            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                host.KeyPress(key, modifiers, physical, null);
                host.KeyRelease(key, modifiers, physical, null);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            }
            restored.Focus();
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            if (!search.IsFocused || search.Bounds.Width < 200) throw new InvalidOperationException("Narrow workload search is inaccessible.");
            host.KeyTextInput("ＷＯＲＫＥＲ　second ７７７");
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Press(Key.Down, PhysicalKey.ArrowDown);
            if (!grid.IsKeyboardFocusWithin || !ReferenceEquals(grid.SelectedItem, updated) || grid.ItemsSource.Cast<object>().Count() != 1)
                throw new InvalidOperationException("Down did not enter the matching workload.");
            rows.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            if (!grid.IsKeyboardFocusWithin || !grid.IsVisible || grid.ItemsSource.Cast<object>().Count() != 1)
                throw new InvalidOperationException("An intermediate nonmatching row moved focus during refresh.");
            service.Rows = [updated with { ProcessId = 888 }];
            rows.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            if (grid.IsVisible || !list.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Name == "NoWorkloadMatches").IsVisible)
                throw new InvalidOperationException("A changed PID must leave no matching workload.");
            if (!search.IsFocused) throw new InvalidOperationException("A disappearing result lost keyboard focus.");
            Press(Key.Enter, PhysicalKey.Enter);
            if (search.SelectedText != "ＷＯＲＫＥＲ　second ７７７" || service.Writes != 1)
                throw new InvalidOperationException("A missed workload query should be selected unchanged without submitting an action.");
            Press(Key.Escape, PhysicalKey.Escape);
            if (!search.IsFocused || !grid.IsVisible || grid.ItemsSource.Cast<GuardianWorkloadDto>().Single().ProcessId != 888 || service.Writes != 1)
                throw new InvalidOperationException("Clearing search did not restore the refreshed list.");
        }
        finally { host.Close(); settings.Language = previousLanguage; }
        VerifyEditor(language, settings, guardian);
        VerifyLogs(language, guardian);
        Console.WriteLine("Guardian application workspace and editor checks passed.");
    }

    private static void VerifyLogs(ISystemLanguage language, IServerGuardian guardian)
    {
        var service = (GuardianCapabilityClient)(object)guardian;
        string Label(string key) => ProcessGuardianLocalization.Resolve(language, key);
        var model = new GuardianLogWindowViewModel(guardian, new("job", "Job", "Running", "Running", 1, 0), Label);
        var view = new ProcessGuardianViews(Label).CreateLogs(model, () => { });
        var host = new Window { Width = 360, Height = 340, Content = view };
        host.Show();
        var pause = view.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "PauseLogs");
        var filter = view.GetLogicalDescendants().OfType<TextBox>().Single();
        void ClickPause() => pause.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        async IAsyncEnumerable<IReadOnlyList<GuardianLogEntryDto>> Snapshots()
        {
            await Task.CompletedTask;
            var time = DateTimeOffset.UtcNow;
            yield return [];
            if (model.StatusText != Label("guardian.logs.empty") || model.NoMatches || !model.CanTogglePause)
                throw new InvalidOperationException("Empty live logs need a waiting state.");
            yield return [new(time, "stdout", "first"), new(time, "stderr", "Error 1")];
            if (model.StatusText != Label("guardian.logs.live"))
                throw new InvalidOperationException("The first log must replace the waiting status.");
            ClickPause();
            if (model.StatusText != Label("guardian.logs.paused"))
                throw new InvalidOperationException("Paused logs must explain that updates continue.");
            yield return [new(time, "stderr", "Error 2")];
            yield return [new(time, "stderr", "Error 3 " + new string('x', 120)), new(time, "stdout", "last")];
        }
        try
        {
            service.Snapshots = Snapshots();
            model.StartAsync().GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            if (!model.Paused || !pause.IsEnabled || pause.Classes.Contains("primary") || model.Lines.Count != 2 || !model.Lines[0].EndsWith("first"))
                throw new InvalidOperationException("Paused log display moved.");
            filter.Text = " ＥＲＲＯＲ ";
            Dispatcher.UIThread.RunJobs();
            if (!model.Lines.Single().EndsWith("Error 1")) throw new InvalidOperationException("Paused filtering lost the snapshot.");
            ClickPause();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var line = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Text == model.Lines.Single());
            if (model.Paused || !pause.IsEnabled || !pause.Classes.Contains("primary") || !Equals(pause.Content, Label("guardian.logs.reconnect")) || !model.Lines.Single().Contains("Error 3") || line.TextLayout.TextLines.Count < 2 ||
                line.Bounds.Width > host.Width) throw new InvalidOperationException("Latest matching log did not wrap.");
            var clear = view.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "ClearFilter");
            var mark = (Control)clear.Content!;
            if (!clear.IsEffectivelyVisible || clear.Bounds.Width < 28 || clear.Bounds.Height < 28 ||
                mark.TranslatePoint(new Point(6, 6), clear) is not { } center ||
                Math.Abs(center.X - clear.Bounds.Width / 2) > 1 || Math.Abs(center.Y - clear.Bounds.Height / 2) > 1)
                throw new InvalidOperationException($"Misaligned clear icon: {mark.Bounds} in {clear.Bounds}.");
            using var preview = host.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing log preview.");
            preview.Save(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "guardian-logs.png"),
                new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            view.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, Label("process_guardian.logs_timeline"))).Focus();
            host.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            host.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            if (!filter.IsFocused || filter.SelectedText != " ＥＲＲＯＲ ") throw new InvalidOperationException("Cannot replace a log filter.");
            pause.Focus();
            host.KeyPress(Key.F, RawInputModifiers.Meta, PhysicalKey.F, null);
            host.KeyRelease(Key.F, RawInputModifiers.Meta, PhysicalKey.F, null);
            if (!filter.IsFocused || filter.SelectedText != " ＥＲＲＯＲ ") throw new InvalidOperationException("Command+F missed the log filter.");
            host.KeyTextInput("missing");
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            if (!model.NoMatches || model.Lines.Count != 0) throw new InvalidOperationException("Missing log filter empty state.");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            if (filter.SelectedText != "missing") throw new InvalidOperationException("A missed log query should be ready for correction.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            if (!filter.IsFocused || model.NoMatches || !model.Lines.Last().EndsWith("last"))
                throw new InvalidOperationException("Escape did not restore the latest logs.");

            var attempts = 0;
            var gate = new TaskCompletionSource();
            async IAsyncEnumerable<IReadOnlyList<GuardianLogEntryDto>> Reconnect()
            {
                attempts++;
                if (attempts == 1) throw new IOException("private transport detail");
                if (attempts == 2) throw new UnauthorizedAccessException();
                if (attempts == 4) throw new OperationCanceledException();
                await gate.Task;
                yield return [new(DateTimeOffset.UtcNow, "stderr", "Error 4"), new(DateTimeOffset.UtcNow, "stdout", "ignored")];
            }
            service.Snapshots = Reconnect();
            filter.Text = "error";
            Dispatcher.UIThread.RunJobs();
            ClickPause();
            if (model.StatusText != Label("guardian.logs.failed") || !model.Lines.Single().Contains("Error 3") || !pause.IsEnabled)
                throw new InvalidOperationException("Connection failure lost the previous logs or exposed private details.");
            ClickPause();
            if (model.StatusText != Label("guardian.logs.denied") || model.Lines.Count != 0 || model.NoMatches)
                throw new InvalidOperationException("Access denial retained log data or showed an empty search.");
            ClickPause();
            var pending = model.StartAsync();
            if (attempts != 3 || pause.IsEnabled || pending.IsCompleted || model.CanReconnect)
                throw new InvalidOperationException("Pending reconnect allowed duplicate subscriptions.");
            gate.SetResult();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            if (!pending.IsCompletedSuccessfully || !model.Lines.Single().Contains("Error 4") || filter.Text != "error")
                throw new InvalidOperationException("Reconnect did not restore filtered output.");
            ClickPause();
            if (attempts != 4 || model.Lines.Count != 0 || model.NoMatches || model.StatusText != Label("guardian.logs.disconnected"))
                throw new InvalidOperationException("Session cancellation retained the previous log snapshot.");
            model.DisposeAsync().AsTask().GetAwaiter().GetResult();
            model.StartAsync().GetAwaiter().GetResult();
            if (attempts != 4 || model.CanReconnect) throw new InvalidOperationException("Closed logs reconnected.");
        }
        finally
        {
            host.Close();
            service.Snapshots = null;
            model.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static void VerifyEditor(ISystemLanguage language, ShellSettings settings, IServerGuardian guardian)
    {
        var previous = settings.Language;
        var service = (GuardianCapabilityClient)(object)guardian;
        try
        {
            foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = culture;
                string Label(string key) => ProcessGuardianLocalization.Resolve(language, key);
                var model = new ProcessGuardianViewModel(guardian, () => "fixture", () => false, Label, _ => null);
                var closed = false;
                model.CloseEditorAsync = () => { closed = true; return Task.CompletedTask; };
                var editor = new ProcessGuardianViews(Label).CreateEditor(model, () => { }, () => Task.CompletedTask, () => Task.CompletedTask);
                var host = new Window { Width = 360, Height = 320, Content = editor };
                host.Show();
                try
                {
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    var feedback = editor.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "EditorFeedback");
                    var save = editor.GetVisualDescendants().OfType<Button>().Single(b => b.Command == model.CreateWorkloadCommand);
                    void Submit()
                    {
                        model.CreateWorkloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    }
                    var before = service.Writes;
                    foreach (var (name, value) in new[] { ("DefinitionName", "Job"), ("ExecutablePath", "/bin/job"),
                        ("WorkingDirectory", "/work"), ("RunAs", "fixture") })
                    {
                        Submit();
                        var input = editor.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == name);
                        if (!input.IsFocused || !feedback.IsEffectivelyVisible || service.Writes != before ||
                            input.TranslatePoint(default, host) is not { } top || top.Y < 0 ||
                            top.Y + input.Bounds.Height > feedback.TranslatePoint(default, host)!.Value.Y + 1 ||
                            save.TranslatePoint(default, host)!.Value.Y + save.Bounds.Height > host.Height)
                            throw new InvalidOperationException($"Guardian editor {culture} did not reveal {name}, focus={input.IsFocused}.");
                        var field = input.FindAncestorOfType<StackPanel>()!;
                        if (string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetHelpText(input)) ||
                            field.TranslatePoint(default, host) is not { } label || label.Y < -0.5)
                            throw new InvalidOperationException($"Guardian editor {culture} hid the label or help for {name}.");
                        input.Text = value;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        if (feedback.IsVisible) throw new InvalidOperationException("Corrected field retained an error.");
                    }
                    service.RejectSave = true;
                    service.OnSave = () =>
                    {
                        if (editor.GetVisualDescendants().OfType<TextBox>().Any(input => input.IsEffectivelyEnabled))
                            throw new InvalidOperationException("Guardian editor allowed changes while saving.");
                    };
                    Submit();
                    if (!feedback.IsVisible || feedback.Text?.Contains("rejected") != true || closed ||
                        model.ExecutablePath != "/bin/job" || service.Writes != before + 1)
                        throw new InvalidOperationException("Failed save lost the draft or hid the error.");
                    using var shot = host.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing Guardian editor preview.");
                    shot.Save(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", $"guardian-editor-{culture}.png"),
                        new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                    service.LongFailure = true;
                    Submit();
                    var area = feedback.GetVisualAncestors().OfType<ScrollViewer>().First();
                    if (area.Extent.Height <= area.Viewport.Height || save.TranslatePoint(default, host)!.Value.Y + save.Bounds.Height > host.Height)
                        throw new InvalidOperationException("Long feedback displaced the save action.");
                    service.LongFailure = false;
                    service.RejectSave = false;
                    service.OnSave = null;
                    Submit();
                    if (!closed || feedback.IsVisible || service.Writes != before + 3)
                        throw new InvalidOperationException("Retry should save the draft once and close.");
                }
                finally { host.Close(); }
            }
        }
        finally { settings.Language = previous; }
    }

    public static void VerifyHostInteraction(ISystemLanguage language, ShellSettings settings)
    {
        var id = new AppId("relaxkonos.processguardian");
        var grants = new CertificateCapabilityChecks.Permission(id.Value);
        var auth = DispatchProxy.Create<IAuthSession, ProxyServerScopeAuthFixture>();
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "guardian-host-memory.json"));
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        using var http = new HttpClient();
        ExternalAppContextFactory CreateFactory(IServerGuardian service) => new(grants, grants, language, settings, null!, auth, null!,
            windows, null!, new ExplorerClient(http, auth, memory), new SshDesktopSession(null!, settings), null!,
            null!, null!, null!, null!, memory, null!, null!, null!, null!,
            guardian: service);
        var factory = CreateFactory(new RelaxKonOS.Client.Apps.ProcessGuardian.ProcessGuardianClient(http, auth));
        var manifest = new ApplicationManifest(id, "Process Guardian", "1.0.0", "", "",
            [AppPermissions.ServerGuardianRead, AppPermissions.ServerGuardianManage]);
        var context = factory.Create(manifest);
        var guardian = context.GuardianHost
            ?? throw new InvalidOperationException("Missing Guardian host interactions.");
        var foreign = factory.Create(manifest with { Id = new AppId("fixture.other") });
        if (foreign.GuardianHost is not null || guardian.CurrentUsername is not null)
            throw new InvalidOperationException("Guardian host interactions exposed the session without an app grant.");
        grants.Granted.Add(AppPermissions.ServerGuardianRead);
        if (guardian.CurrentUsername != "fixture")
            throw new InvalidOperationException("Guardian could not read the current username with a read grant.");
        grants.Granted.Add(AppPermissions.ServerGuardianManage);
        windows.Attach(new Canvas { Width = 1000, Height = 720 });
        var owner = context.Windows.ShowWindow("Guardian", new Panel());
        var session = (EventAlertsAuthFixture)(object)auth;
        var account = session.UserId;
        var approval = guardian.SaveWithAdministratorApprovalAsync(owner, new("worker", "Worker", "fixture", [], "test"));
        if (approval.IsCompleted || windows.Windows.Count != 2)
            throw new InvalidOperationException("Missing Guardian approval dialog.");
        session.UserId = Guid.NewGuid();
        session.NotifyStateChanged();
        session.UserId = account;
        session.NotifyStateChanged();
        if (!SpinWait.SpinUntil(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return approval.IsCompleted && windows.Windows.Count == 1;
            }, TimeSpan.FromSeconds(5)) || approval.GetAwaiter().GetResult() is not null || windows.Windows.Single() != owner.Window)
            throw new InvalidOperationException("Guardian approval survived an account switch.");
        windows.Close(owner.Window);
        Console.WriteLine("PASS Guardian administrator approval dismissed after switching away and back.");
        var service = DispatchProxy.Create<IServerGuardian, GuardianCapabilityClient>();
        var app = new ProcessGuardianPackageApp();
        var package = CreateFactory(service).Create(app.Manifest);
        app.ActivateAsync(package).GetAwaiter().GetResult();
        var workspace = windows.Windows.Single();
        var model = (ProcessGuardianViewModel)((DockPanel)workspace.View.Content!).DataContext!;
        model.ShowLogsAsync!(new("old", "Worker", "Stopped", "Stopped", null, 0)).GetAwaiter().GetResult();
        session.NotifyStateChanged();
        if (windows.Windows.Count != 2) throw new InvalidOperationException("Unchanged session lost Guardian windows.");
        var picker = new TaskCompletionSource<GuardianBackup?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = false;
        model.OpenBackupAsync = () => picker.Task;
        model.ConfirmWorkloadAsync = (_, _, _) => { asked = true; return Task.FromResult(true); };
        var pending = model.RestoreCommand.ExecuteAsync(null);
        if (pending.IsCompleted) throw new InvalidOperationException("Guardian did not open the restore picker.");
        session.UserId = Guid.NewGuid();
        session.NotifyStateChanged();
        session.UserId = account;
        session.NotifyStateChanged();
        picker.SetResult(new(DefinitionEnvelopeFixture.Guardian));
        if (!SpinWait.SpinUntil(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return pending.IsCompletedSuccessfully && windows.Windows.Count == 0;
            }, TimeSpan.FromSeconds(5)) || asked || ((GuardianCapabilityClient)(object)service).Writes != 0)
            throw new InvalidOperationException("Stale Guardian windows or restore picker survived account change.");
        Console.WriteLine("PASS Guardian workspace and log windows closed and late picker result discarded after account switch.");
        session.ServiceId = "http://replacement.invalid";
        if (guardian.CurrentUsername is not null)
            throw new InvalidOperationException("Guardian host interactions exposed the replaced session.");
        Console.WriteLine("Guardian host interaction access checks passed.");
    }

    public static async Task RunAsync()
    {
        var id = new AppId("relaxkonos.processguardian");
        var grants = new CertificateCapabilityChecks.Permission(id.Value);
        var auth = DispatchProxy.Create<IAuthSession, ProxyServerScopeAuthFixture>();
        var role = (ProxyServerScopeAuthFixture)(object)auth;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "guardian-memory.json"));
        var client = DispatchProxy.Create<IServerGuardian, GuardianCapabilityClient>();
        var calls = (GuardianCapabilityClient)(object)client;
        using var lifetime = new CancellationTokenSource();
        IServerGuardian guardian = new ServerGuardianCapability(id, grants,
            new ExternalServerConnection(memory.Capture(auth)), client, lifetime.Token);

        await RejectAsync<UnauthorizedAccessException>(() => guardian.ListWorkloadsAsync());
        await using (var denied = guardian.WatchLogsAsync("worker").GetAsyncEnumerator())
            await RejectAsync<UnauthorizedAccessException>(() => denied.MoveNextAsync().AsTask());

        grants.Granted.Add(AppPermissions.ServerGuardianManage);
        await RejectAsync<UnauthorizedAccessException>(() => guardian.ApplyActionAsync("worker", "stop"));
        grants.Granted.Remove(AppPermissions.ServerGuardianManage);
        grants.Granted.Add(AppPermissions.ServerGuardianRead);
        await guardian.ListWorkloadsAsync();
        await RejectAsync<UnauthorizedAccessException>(() => guardian.BackupAsync("worker"));
        await RejectAsync<UnauthorizedAccessException>(() => guardian.RestoreAsync(new([1])));
        await RejectAsync<UnauthorizedAccessException>(() => guardian.ApplyActionAsync("worker", "stop"));
        if (calls.Reads != 1 || calls.Writes != 0) throw new InvalidOperationException("Guardian grant check failed.");

        grants.Granted.Add(AppPermissions.ServerGuardianManage);
        role.Role = RelaxKonOS.Protocol.Workspace.DeviceRole.Observer;
        await guardian.ListWorkloadsAsync();
        await RejectAsync<UnauthorizedAccessException>(() => guardian.BackupAsync("worker"));
        await RejectAsync<UnauthorizedAccessException>(() => guardian.RestoreAsync(new([1])));
        await RejectAsync<UnauthorizedAccessException>(() => guardian.ApplyActionAsync("worker", "stop"));
        if (calls.Reads != 2 || calls.Writes != 0) throw new InvalidOperationException("Guardian observer wrote data.");
        role.Role = RelaxKonOS.Protocol.Workspace.DeviceRole.Controller;
        await guardian.ApplyActionAsync("worker", "stop");
        if (calls.Writes != 1) throw new InvalidOperationException("Guardian management call was not delegated.");

        var delayedClient = DispatchProxy.Create<IServerGuardian, GuardianCapabilityClient>();
        var delayed = (GuardianCapabilityClient)(object)delayedClient;
        var scope = new ExternalServerConnection(memory.Capture(auth));
        IServerGuardian transfer = new ServerGuardianCapability(id, grants, scope, delayedClient, CancellationToken.None);
        var receipt = new TaskCompletionSource<GuardianRestoreReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken restoreToken = default;
        delayed.Restore = token => { restoreToken = token; return receipt.Task; };
        delayed.Backup = _ =>
        {
            grants.Revision++;
            return Task.FromResult(new GuardianBackup(DefinitionEnvelopeFixture.Guardian));
        };
        await RejectAsync<UnauthorizedAccessException>(() => transfer.BackupAsync("worker"));
        Console.WriteLine("PASS Guardian rejects a backup completed across an app grant revision.");
        var restore = transfer.RestoreAsync(new(DefinitionEnvelopeFixture.Guardian));
        var account = role.UserId;
        role.NotifyStateChanged();
        if (restoreToken.IsCancellationRequested) throw new InvalidOperationException("An unchanged account cancelled the restore.");
        role.UserId = Guid.NewGuid();
        role.NotifyStateChanged();
        role.UserId = account;
        role.NotifyStateChanged();
        receipt.SetResult(new("old-worker"));
        if (!restoreToken.IsCancellationRequested) throw new InvalidOperationException("Guardian restore survived the account switch.");
        await RejectAsync<OperationCanceledException>(() => restore);

        delayed.Backup = async token =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("Expected backup cancellation.");
        };
        var pendingBackup = transfer.BackupAsync("worker");

        await using (var idle = guardian.WatchLogsAsync("worker").GetAsyncEnumerator())
        {
            if (!await idle.MoveNextAsync()) throw new InvalidOperationException("Missing initial idle log snapshot.");
            var pending = idle.MoveNextAsync().AsTask();
            grants.Revision++;
            await RejectAsync<UnauthorizedAccessException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        Console.WriteLine("PASS Guardian withdrew an idle log stream after grant revision changed without a push.");
        await using var logs = guardian.WatchLogsAsync("worker").GetAsyncEnumerator();
        if (!await logs.MoveNextAsync() || logs.Current.Count != 0)
            throw new InvalidOperationException("Guardian did not forward the log snapshot.");
        var nextSnapshot = logs.MoveNextAsync().AsTask();

        var session = (EventAlertsAuthFixture)(object)auth;
        session.ServiceId = "http://replacement.invalid";
        session.NotifyStateChanged();
        await RejectAsync<InvalidOperationException>(() => guardian.ListWorkloadsAsync());
        await RejectAsync<OperationCanceledException>(async () => await nextSnapshot.WaitAsync(TimeSpan.FromSeconds(5)));
        await RejectAsync<OperationCanceledException>(() => pendingBackup.WaitAsync(TimeSpan.FromSeconds(5)));
        Console.WriteLine("PASS Guardian account switch discarded a late restore receipt and server switch cancelled backup and log streaming.");
        lifetime.Cancel();
        await RejectAsync<OperationCanceledException>(() => guardian.ListWorkloadsAsync());
        if (calls.Reads != 2) throw new InvalidOperationException("Guardian read reached an invalidated connection.");
        var editor = new ProcessGuardianViewModel(client, () => "fixture", () => true, key => key, _ => null)
        {
            DefinitionId = "worker",
            DefinitionName = "Worker",
            ExecutablePath = "/bin/worker",
            WorkingDirectory = "/work",
            RunAs = "other",
        };
        var approvedDraftWasCaptured = false;
        editor.SaveWithAdministratorApprovalAsync = definition =>
        {
            approvedDraftWasCaptured = definition.RunAs == "other" && definition.ExecutablePath == "/bin/worker" && editor.IsLoading;
            return Task.FromResult<GuardianAgentResponse?>(null);
        };
        await editor.CreateWorkloadCommand.ExecuteAsync(null);
        if (!approvedDraftWasCaptured || editor.IsLoading || calls.Writes != 1)
            throw new InvalidOperationException("Cancelling Guardian approval submitted a workload.");

        var allowed = true;
        var delete = new ProcessGuardianViewModel(client, () => "fixture", () => true,
            key => key == "guardian.delete.confirm" ? "{0} / {1}" : key, _ => null, () => allowed);
        var target = new GuardianWorkloadDto("worker-1", "Worker", "Running", "Running", 123, 0);
        delete.Workloads.Add(target);
        var prompts = 0;
        delete.ConfirmWorkloadAsync = (title, message, action) =>
        {
            if (title != "guardian.delete.title" || message != "Worker / worker-1" || action != "guardian.action.delete")
                throw new InvalidOperationException("Incorrect delete confirmation.");
            prompts++;
            if (prompts == 2) allowed = false;
            if (prompts == 3) delete.Workloads[0] = target with { };
            return Task.FromResult(prompts != 1);
        };
        await delete.DeleteWorkloadCommand.ExecuteAsync(target);
        await delete.DeleteWorkloadCommand.ExecuteAsync(target);
        allowed = true;
        await delete.DeleteWorkloadCommand.ExecuteAsync(target);
        if (prompts != 3 || calls.Writes != 1 || delete.IsLoading || delete.StatusText != "guardian.delete.changed")
            throw new InvalidOperationException("Cancelled or stale confirmation must not delete a workload.");
        await delete.DeleteWorkloadCommand.ExecuteAsync(delete.Workloads.Single());
        if (prompts != 4 || calls.Writes != 2 || calls.DeletedId != target.Id || delete.Workloads.Count != 0)
            throw new InvalidOperationException("Confirmed delete must refresh the workload list exactly once.");

        var control = new ProcessGuardianViewModel(client, () => "fixture", () => true,
            key => key.EndsWith(".confirm") ? "{0} / {1}" : key, _ => null, () => allowed);
        control.Workloads.Add(target);
        var decision = new TaskCompletionSource<bool>();
        var asked = 0;
        control.ConfirmWorkloadAsync = (title, message, action) =>
        {
            if (title == "guardian.stop.title" && message == "Worker / worker-1" && action == "guardian.action.stop") asked++;
            return decision.Task;
        };
        var pendingStop = control.StopWorkloadCommand.ExecuteAsync(target);
        await control.RestartWorkloadCommand.ExecuteAsync(target);
        if (asked != 1 || !control.IsLoading || calls.Writes != 2 || control.StartWorkloadCommand.CanExecute(target))
            throw new InvalidOperationException("A pending stop must lock changes before submission.");
        decision.SetResult(false);
        await pendingStop;
        control.ConfirmWorkloadAsync = (_, _, _) => { allowed = false; return Task.FromResult(true); };
        await control.RestartWorkloadCommand.ExecuteAsync(target);
        allowed = true;
        control.ConfirmWorkloadAsync = (_, _, _) => { control.Workloads[0] = target with { }; return Task.FromResult(true); };
        await control.StopWorkloadCommand.ExecuteAsync(target);
        if (calls.Writes != 2 || control.IsLoading || control.StatusText != "guardian.action.changed")
            throw new InvalidOperationException("Cancelled or stale actions must not reach the host.");
        control.ConfirmWorkloadAsync = (_, _, _) => throw new InvalidOperationException();
        await control.StopWorkloadCommand.ExecuteAsync(control.Workloads.Single());
        if (calls.Writes != 2 || control.IsLoading || control.StatusText != "guardian.action.confirm_failed")
            throw new InvalidOperationException("A failed prompt is not an unknown server write.");

        var verb = "重启";
        var actions = new ProcessGuardianViewModel(client, () => "fixture", () => true, key => key switch
        {
            "guardian.action.restart" => verb,
            "guardian.action.failed" => "{0} {1} {2}",
            "guardian.action.succeeded" => "{0} {1}",
            "guardian.action.unconfirmed" => "Unknown {0} {1}",
            _ => key
        }, _ => null);
        actions.Workloads.Add(target);
        actions.ConfirmWorkloadAsync = (_, _, _) => Task.FromResult(true);
        var current = target with { ProcessId = 456 };
        calls.Rows = [current];
        var reads = calls.Reads;
        GuardianWorkloadDto? restored = null;
        actions.WorkloadRefreshed += row => restored = row;
        calls.ActionResult = new(false, "denied");
        await actions.RestartWorkloadCommand.ExecuteAsync(target);
        if (actions.StatusText != "重启 Worker denied" || !ReferenceEquals(restored, current) || calls.Writes != 3)
            throw new InvalidOperationException("Refresh replaced the failure or lost the workload.");
        verb = "Restart";
        if (actions.StatusText != "Restart Worker denied") throw new InvalidOperationException("Action feedback retained the old language.");
        calls.ActionResult = new(true, "");
        calls.FailList = true;
        await actions.RestartWorkloadCommand.ExecuteAsync(current);
        if (actions.StatusText != "Restart Worker" + Environment.NewLine + "guardian.status.failed" || calls.Writes != 4)
            throw new InvalidOperationException("Refresh failure hid the successful action.");
        calls.FailList = false;
        calls.ActionResult = null;
        await actions.RestartWorkloadCommand.ExecuteAsync(current);
        if (actions.StatusText != "Unknown Restart Worker" || calls.Writes != 5 || actions.IsLoading)
            throw new InvalidOperationException("Unknown action outcome was lost or repeated.");
        await actions.RefreshCommand.ExecuteAsync(null);
        if (actions.StatusText != "guardian.status.available" || calls.Writes != 5 || calls.Reads != reads + 4)
            throw new InvalidOperationException("Manual refresh must only read current state.");

        var stopped = current with { ProcessId = null, ActualState = "Stopped" };
        calls.Rows = [stopped];
        calls.ActionResult = new(true, "");
        var confirmations = 0;
        actions.ConfirmWorkloadAsync = (_, _, _) => { confirmations++; return Task.FromResult(true); };
        await actions.StopWorkloadCommand.ExecuteAsync(current);
        if (calls.Writes != 6 || confirmations != 1 || !ReferenceEquals(restored, stopped))
            throw new InvalidOperationException("Stop should confirm once and restore the actual stopped row.");
        calls.Rows = [current];
        await actions.StartWorkloadCommand.ExecuteAsync(stopped);
        if (calls.Writes != 7 || confirmations != 1 || !ReferenceEquals(restored, current))
            throw new InvalidOperationException("Start should stay direct and restore the running row.");
        GuardianBackup? exported = null;
        control.SaveBackupAsync = backup => { exported = backup; return Task.FromResult(true); };
        await control.BackupCommand.ExecuteAsync(target);
        if (exported != null) throw new InvalidOperationException("Stale row exported.");
        await control.BackupCommand.ExecuteAsync(control.Workloads.Single());
        if (exported == null || !exported.Data.SequenceEqual(DefinitionEnvelopeFixture.Guardian) || control.StatusText != "guardian.backup.saved")
            throw new InvalidOperationException("Backup did not reach the file picker.");
        control.OpenBackupAsync = () => Task.FromResult<GuardianBackup?>(new(new byte[GuardianBackup.MaximumBytes + 1]));
        control.ConfirmWorkloadAsync = (_, _, _) => Task.FromResult(true);
        await control.RestoreCommand.ExecuteAsync(null);
        if (control.StatusText != "guardian.restore.failed") throw new InvalidOperationException("Oversized backup accepted.");
        var restorePrompts = 0;
        control.ConfirmWorkloadAsync = (_, _, _) => { restorePrompts++; return Task.FromResult(true); };
        foreach (var wrong in new[] { DefinitionEnvelopeFixture.Subscription, DefinitionEnvelopeFixture.Create("guardian.workload", 1) })
        {
            control.OpenBackupAsync = () => Task.FromResult<GuardianBackup?>(new(wrong));
            await control.RestoreCommand.ExecuteAsync(null);
        }
        if (restorePrompts != 0) throw new InvalidOperationException("Wrong Guardian file reached confirmation.");
        Console.WriteLine("PASS Guardian rejects mixed domains and nonzero watermarks before confirmation.");
        control.OpenBackupAsync = () => Task.FromResult<GuardianBackup?>(exported);
        control.ConfirmWorkloadAsync = (_, _, _) => { allowed = false; return Task.FromResult(true); };
        await control.RestoreCommand.ExecuteAsync(null);
        allowed = true;
        control.ConfirmWorkloadAsync = (_, _, _) => Task.FromResult(false);
        await control.RestoreCommand.ExecuteAsync(null);
        if (calls.Writes != 7) throw new InvalidOperationException("Restore bypassed access or confirmation.");
        calls.Rows = [stopped with { Id = Guid.NewGuid().ToString() }];
        control.ConfirmWorkloadAsync = (_, _, _) => Task.FromResult(true);
        await control.RestoreCommand.ExecuteAsync(null);
        if (calls.Writes != 8 || control.StatusText != "guardian.restore.saved" ||
            !ReferenceEquals(control.Workloads.Single(), calls.Rows[0]) || control.IsLoading)
            throw new InvalidOperationException("Restore did not refresh the stopped workload exactly once.");
        Console.WriteLine("Guardian SDK permission and lifetime checks passed.");
    }

    private static async Task RejectAsync<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}

public class GuardianCapabilityClient : DispatchProxy
{
    public IAsyncEnumerable<IReadOnlyList<GuardianLogEntryDto>>? Snapshots { get; set; }
    public int Reads { get; private set; }
    public int Writes { get; private set; }
    public string? DeletedId { get; private set; }
    public IReadOnlyList<GuardianWorkloadDto> Rows { get; set; } = [];
    public GuardianAgentResponse? ActionResult { get; set; } = new(true, "");
    public bool FailList { get; set; }
    public bool RejectSave { get; set; }
    public bool LongFailure { get; set; }
    public Action? OnSave { get; set; }
    public Func<CancellationToken, Task<GuardianRestoreReceipt>>? Restore { get; set; }
    public Func<CancellationToken, Task<GuardianBackup>>? Backup { get; set; }

    protected override object Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case nameof(IServerGuardian.BackupAsync):
                return Backup?.Invoke((CancellationToken)args![1]!) ?? Task.FromResult(new GuardianBackup(DefinitionEnvelopeFixture.Guardian));
            case nameof(IServerGuardian.RestoreAsync):
                Writes++;
                if (args![0] is not GuardianBackup backup || !backup.Data.SequenceEqual(DefinitionEnvelopeFixture.Guardian)) throw new InvalidDataException();
                return Restore?.Invoke((CancellationToken)args[1]!) ?? Task.FromResult(new GuardianRestoreReceipt(Rows.Single().Id));
            case nameof(IServerGuardian.GetStatusAsync):
                return Task.FromResult(new GuardianStatusDto(true, true, string.Empty, "1.0.0"));
            case nameof(IServerGuardian.ListWorkloadsAsync):
                Reads++;
                if (FailList) throw new InvalidOperationException("offline");
                return Task.FromResult(Rows);
            case nameof(IServerGuardian.DeleteAsync):
                DeletedId = (string)args![0]!;
                Writes++;
                return Task.FromResult(new GuardianAgentResponse(true, string.Empty));
            case nameof(IServerGuardian.ApplyActionAsync):
                Writes++;
                return Task.FromResult(ActionResult ?? throw new InvalidOperationException("offline"));
            case nameof(IServerGuardian.UpsertAsync):
                Writes++;
                OnSave?.Invoke();
                var reason = LongFailure ? new string('x', 800) : "rejected";
                return Task.FromResult(new GuardianAgentResponse(!RejectSave, RejectSave ? reason : string.Empty));
            case nameof(IServerGuardian.WatchLogsAsync):
                return Snapshots ?? WatchAsync((CancellationToken)args![1]!);
            default:
                throw new NotSupportedException(method?.Name);
        }
    }

    private static async IAsyncEnumerable<IReadOnlyList<GuardianLogEntryDto>> WatchAsync(
        [EnumeratorCancellation] CancellationToken token)
    {
        yield return [];
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
    }
}
