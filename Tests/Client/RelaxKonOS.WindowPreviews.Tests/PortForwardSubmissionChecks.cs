using RelaxKonOS.AppSDK;
using System.Reflection;
using RelaxKonOS.Client.Apps.PortForwarding;
using RelaxKonOS.App.PortForwarding;
using RelaxKonOS.App.PortForwarding.Views;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.WindowManager;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
using RelaxKonOS.Client.Services;
using Avalonia.Threading;

internal static class PortForwardSubmissionChecks
{
    private static void CheckPackageAccess(IPortForwardingService host)
    {
        var id = new RelaxKonOS.Core.Applications.AppId("relaxkonos.port-forwarding");
        var grants = new CertificateCapabilityChecks.Permission(id.Value);
        using var lifetime = new CancellationTokenSource();
        var scoped = new RelaxKonOS.Client.Services.AppPermissions.PortForwardingCapability(id, grants, host, lifetime.Token);
        try { scoped.List(); throw new InvalidOperationException("Missing forwarding grant was accepted."); }
        catch (UnauthorizedAccessException) { }
        grants.Granted.Add(RelaxKonOS.Core.Applications.AppPermissions.DesktopPortForwardingManage);
        scoped.List();
        lifetime.Cancel();
        try { scoped.GetSettings(); throw new InvalidOperationException("Closed forwarding scope returned preferences."); }
        catch (OperationCanceledException) { }
    }

    public static void Run(ShellSettings settings, ISystemLanguage language)
    {
        var previous = settings.Language;
        try
        {
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
                CheckConnection(language);
                CheckWorkspace(language);
                CheckEditor(language);
            }
        }
        finally { settings.Language = previous; }
        var temporary = Path.Combine(Path.GetTempPath(), "RelaxKonOS-forward-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        var blocker = Path.Combine(temporary, "blocker");
        var replacementBlocker = Path.Combine(temporary, "settings.json");
        var successfulPath = Path.Combine(temporary, "valid-settings.json");
        try
        {
            File.WriteAllText(blocker, "test");
            var actual = new PortForwardingService(null!, new PortForwardingSettingsStore(Path.Combine(blocker, "settings.json")));
            var before = actual.GetSettings();
            try { actual.SaveSettings(new PortForwardingSettings("new-host", "new-user", 2222)); throw new Exception("Real settings failure was swallowed."); }
            catch (IOException) { }
            if (actual.GetSettings() != before) throw new Exception("Failed disk save changed active settings.");
            Directory.CreateDirectory(replacementBlocker);
            var replacementService = new PortForwardingService(null!, new PortForwardingSettingsStore(replacementBlocker));
            var replacementBefore = replacementService.GetSettings();
            try { replacementService.SaveSettings(new PortForwardingSettings("new-host", "new-user", 2222)); throw new Exception("Replacement failure was swallowed."); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (replacementService.GetSettings() != replacementBefore || Directory.EnumerateFiles(temporary, "*.tmp").Any())
                throw new Exception("Replacement failure changed memory or retained temporary settings.");
            var concurrentStore = new PortForwardingSettingsStore(successfulPath);
            var concurrentService = new PortForwardingService(null!, concurrentStore);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try { concurrentService.StartAsync(PortForwardRequest.Localhost(80), cancelled.Token).GetAwaiter().GetResult(); throw new Exception("Cancelled start reached SSH launch."); }
            catch (OperationCanceledException) { }
            if (concurrentService.List().Count != 0) throw new Exception("Cancelled start registered a forward.");
            Parallel.For(0, 12, index => concurrentService.SaveSettings(new PortForwardingSettings("host-" + index, "user-" + index, 2200 + index)));
            if (concurrentService.GetSettings() != concurrentStore.Load() || Directory.EnumerateFiles(temporary, "*.tmp").Any())
                throw new Exception("Concurrent setting saves diverged between memory and disk.");
        }
        finally { File.Delete(blocker); File.Delete(successfulPath); if (Directory.Exists(replacementBlocker)) Directory.Delete(replacementBlocker); Directory.Delete(temporary); }
        var service = DispatchProxy.Create<IPortForwardingService, PendingForwardService>();
        CheckPackageAccess(DispatchProxy.Create<IPortForwardingService, PendingForwardService>());
        var fake = (PendingForwardService)service;
        using var vm = new PortForwardingViewModel(service, RelaxKonOS.Client.Localization.LocalizedText.Get) { TargetAddress = "localhost:80", PreferredLocalPortText = "7300" };
        foreach (var invalid in new[] { "http://remote.test:80", "ftp://localhost:80", "http://test:test@localhost:80", "http://localhost:80/#section" })
        {
            vm.TargetAddress = invalid;
            vm.StartCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            if (fake.Saves != 0 || fake.Starts != 0 || vm.TargetAddress != invalid) throw new Exception("Invalid forward persisted settings or lost its input.");
        }
        vm.TargetAddress = "localhost:80";
        var pending = vm.StartCommand.ExecuteAsync(null);
        if (!vm.IsBusy || fake.Saves != 1 || fake.Starts != 1) throw new Exception("Forward submission did not enter busy state.");
        vm.StartCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        vm.SaveConnectionSettingsCommand.Execute(null);
        vm.OpenCreateForwardCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        if (fake.Saves != 1 || fake.Starts != 1 || vm.TargetAddress != "localhost:80" || vm.PreferredLocalPortText != "7300")
            throw new Exception("Busy forwarding commands changed settings, request count or draft.");
        fake.Pending.SetException(new InvalidOperationException("test refusal"));
        pending.GetAwaiter().GetResult();
        if (vm.IsBusy || vm.TargetAddress != "localhost:80") throw new Exception("Rejected forward lost the draft.");
        fake.FailSave = true;
        vm.SshHost = "unsaved-host";
        vm.SshPassword = "test-only-secret";
        vm.StartCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        if (fake.Starts != 1 || vm.IsBusy || vm.SshHost != "unsaved-host" || vm.SshPassword != "test-only-secret"
            || vm.StatusText != "test settings refusal") throw new Exception("Settings failure was not retained locally before forward submission.");
        Console.WriteLine("PASS: Forward submission blocks duplicate settings writes and draft resets, and retains rejected input.");
        fake.FailSave = false;
        var original = new PortForwardInfo(Guid.NewGuid(), "localhost", 80, 7300, "http", "/", DateTimeOffset.UtcNow, "Running");
        var other = original with { Id = Guid.NewGuid(), RemotePort = 81 };
        fake.Items = [original, other];
        vm.RefreshCommand.Execute(null);
        vm.SelectedForward = original;
        vm.ShowForwardEditorAsync = async _ =>
        {
            var modeSaves = fake.Saves;
            var modeStarts = fake.Starts;
            await vm.StartCommand.ExecuteAsync(null);
            if (fake.Saves != modeSaves || fake.Starts != modeStarts) throw new Exception("Edit-mode forward was submitted as a new connection.");
            vm.TargetAddress = "http://localhost:90";
            vm.SelectedForward = other;
            vm.RefreshCommand.Execute(null);
            if (vm.TargetAddress != "http://localhost:90") throw new Exception("Forward refresh/selection replaced an open draft.");
            await vm.UpdateSelectedCommand.ExecuteAsync(null);
            if (fake.UpdatedId != original.Id) throw new Exception("Open forward editor updated another selection.");
            fake.Items = [original with { RemotePort = 99 }, other];
            var beforeConflict = fake.Saves;
            await vm.UpdateSelectedCommand.ExecuteAsync(null);
            if (fake.Saves != beforeConflict || vm.TargetAddress != "http://localhost:90") throw new Exception("Changed forwarding configuration was overwritten by an old draft.");
            fake.Items = [other];
            var before = fake.Saves;
            await vm.UpdateSelectedCommand.ExecuteAsync(null);
            if (fake.Saves != before || vm.TargetAddress != "http://localhost:90"
                || vm.StatusText != RelaxKonOS.Client.Localization.LocalizedText.Get("port_forwarding.error.target_changed"))
                throw new Exception("Missing original forward changed settings/draft or lacked recovery feedback.");
        };
        vm.OpenEditForwardCommand.ExecuteAsync(original).GetAwaiter().GetResult();
        var manager = new RelaxKonOS.WindowManager.WindowManager();
        manager.Attach(new Canvas { Width = 1000, Height = 700 });
        var owner = manager.Create(new WindowCreateOptions(new("test.forward"), "Owner", new TextBlock(), new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 600)));
        ModalDialog<bool>? handle = null;
        var result = manager.ShowDialogAsync<bool>(owner, "Forward", dialog =>
        { handle = dialog; return new PortForwardingEditorDialogView(vm, dialog, false, RelaxKonOS.Client.Services.Dialogs.DraftDialogGuard.Attach); });
        vm.TargetAddress = "http://changed.test:80";
        handle!.Cancel();
        if (manager.Windows.Count != 3) throw new Exception("Forward draft closed without confirmation.");
        ((ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!).NoCommand.Execute(null);
        Pump(() => manager.Windows.Count == 2);
        if (result.IsCompleted || vm.TargetAddress != "http://changed.test:80") throw new Exception("Keeping forward edits lost the draft.");
        vm.IsBusy = true;
        manager.Close(handle.Window!);
        if (result.IsCompleted) throw new Exception("Busy forward dialog closed.");
        vm.IsBusy = false;
        handle.Cancel();
        ((ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!).YesCommand.Execute(null);
        Pump(() => result.IsCompleted);
        manager.Close(owner);
        vm.SshPassword = "test-only-secret";
        var readsBeforeClose = fake.Reads;
        var writesBeforeClose = fake.Saves;
        vm.Dispose();
        vm.RefreshCommand.Execute(null);
        vm.StartCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        if (vm.SshPassword.Length != 0 || fake.Reads != readsBeforeClose || fake.Saves != writesBeforeClose)
            throw new Exception("Disposed forwarding window retained a password or continued reading/submitting.");
        Console.WriteLine("PASS: Forward modal retains kept drafts, blocks busy closing and supports confirmed discard.");
        var lateService = DispatchProxy.Create<IPortForwardingService, PendingForwardService>();
        var lateFake = (PendingForwardService)lateService;
        using var lateVm = new PortForwardingViewModel(lateService, RelaxKonOS.Client.Localization.LocalizedText.Get) { TargetAddress = "localhost:80" };
        var closeCalls = 0;
        lateVm.CloseForwardEditorAsync = () => { closeCalls++; return Task.CompletedTask; };
        var latePending = lateVm.StartCommand.ExecuteAsync(null);
        var beforeLateReads = lateFake.Reads;
        lateVm.Dispose();
        lateFake.Pending.SetResult(original);
        latePending.GetAwaiter().GetResult();
        if (closeCalls != 0 || lateVm.SelectedForward is not null || lateFake.Reads != beforeLateReads)
            throw new Exception("Late forwarding result changed or closed a disposed window.");
        var failedService = DispatchProxy.Create<IPortForwardingService, PendingForwardService>();
        var failedFake = (PendingForwardService)failedService;
        using var failedVm = new PortForwardingViewModel(failedService, RelaxKonOS.Client.Localization.LocalizedText.Get) { TargetAddress = "localhost:80" };
        var failedPending = failedVm.StartCommand.ExecuteAsync(null);
        var beforeFailedStatus = failedVm.StatusText;
        failedVm.Dispose();
        failedFake.Pending.SetException(new IOException("late test failure"));
        failedPending.GetAwaiter().GetResult();
        if (failedVm.StatusText != beforeFailedStatus) throw new Exception("Late failure replaced a disposed window's status.");
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var probePort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        using var probeVm = new PortForwardingViewModel(failedService, RelaxKonOS.Client.Localization.LocalizedText.Get) { SelectedForward = original with { LocalPort = probePort } };
        var beforeProbeStatus = probeVm.StatusText;
        var probe = probeVm.TestSelectedCommand.ExecuteAsync(null);
        using var accepted = listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        probeVm.Dispose();
        Pump(() => probe.IsCompleted);
        probe.GetAwaiter().GetResult();
        if (probeVm.StatusText != beforeProbeStatus) throw new Exception("Closed probe changed the disposed window's status.");
    }
    private static void CheckEditor(ISystemLanguage language)
    {
        var service = DispatchProxy.Create<IPortForwardingService, PendingForwardService>();
        var fake = (PendingForwardService)service;
        var row = new PortForwardInfo(Guid.NewGuid(), "localhost", 80, 7300, "http", "/", DateTimeOffset.UtcNow, "Running");
        fake.Items = [row];
        using var model = new PortForwardingViewModel(service, key => PortForwardingLocalization.Resolve(language, key, key))
            { SelectedForward = row, SshUser = "test" };
        model.SaveConnectionSettingsCommand.Execute(null);
        model.SshPassword = "temporary";
        model.ShowForwardEditorAsync = selected =>
        {
            var manager = new RelaxKonOS.WindowManager.WindowManager();
            manager.Attach(new Canvas { Width = 960, Height = 640 });
            var owner = manager.Create(new WindowCreateOptions(new("test.editor"), "Owner", new TextBlock(),
                new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 600)));
            ModalDialog<bool>? handle = null;
            var result = manager.ShowDialogAsync<bool>(owner, "Editor", dialog => { handle = dialog; return new Border(); });
            var view = new PortForwardingEditorDialogView(model, handle!, selected != null, RelaxKonOS.Client.Services.Dialogs.DraftDialogGuard.Attach);
            var window = new Window { Width = 320, Height = 260, Content = view };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var target = view.FindControl<TextBox>("TargetInput")!;
                var save = view.FindControl<Button>("SaveButton")!;
                if (!target.IsFocused || target.SelectedText != model.TargetAddress || model.HasStatus)
                    throw new Exception("The editor must select its target and clear unrelated status.");
                target.Text = "invalid";
                window.KeyPress(Key.Enter, default, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, default, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
                if (!model.HasStatus || fake.UpdatedId != null || fake.Saves != 1 || model.SshPassword.Length == 0)
                    throw new Exception("Invalid Enter submission must retain the draft without writing.");
                target.Text = "http://localhost:7000";
                if (model.HasStatus) throw new Exception("Correcting a target did not clear validation.");
                fake.Items = [row with { StartedAt = row.StartedAt.AddSeconds(1) }];
                model.RefreshCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                if (!model.EditorTargetChanged || save.IsEffectivelyEnabled || !model.HasStatus ||
                    save.TranslatePoint(default, view)!.Value.Y + save.Bounds.Height > 260)
                    throw new Exception("A replaced forward must invalidate the editor and keep the action row visible.");
                var output = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "port-forwarding");
                using var bitmap = new RenderTargetBitmap(new PixelSize(320, 260));
                bitmap.Render(window);
                bitmap.Save(Path.Combine(output, $"editor-{language.CurrentLanguage}.png"), PngBitmapEncoderOptions.Default);
            }
            finally
            {
                window.Close();
                handle!.Close(false);
                Pump(() => result.IsCompleted);
                manager.Close(owner);
            }
            return Task.CompletedTask;
        };
        model.OpenEditForwardCommand.ExecuteAsync(row).GetAwaiter().GetResult();
        if (model.SshPassword.Length != 0 || model.EditorTargetChanged)
            throw new Exception("Editor close must release temporary credentials and conflict state.");
        model.ShowForwardEditorAsync = _ => Task.CompletedTask;
        model.OpenCreateForwardCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        if (model.SelectedForward?.Id != row.Id) throw new Exception("Cancelling creation lost the prior selection.");
        Console.WriteLine($"PASS: {language.CurrentLanguage} compact forward editor, Enter, replacement detection and credential cleanup.");
    }

    private static void CheckWorkspace(ISystemLanguage language)
    {
        var service = DispatchProxy.Create<IPortForwardingService, PendingForwardService>();
        var fake = (PendingForwardService)service;
        using var model = new PortForwardingViewModel(service, key => PortForwardingLocalization.Resolve(language, key, key));
        var view = new PortForwardingMainView { DataContext = model };
        var window = new Window { Width = 320, Height = 460, Content = view };
        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        void Click(string name)
        {
            view.FindControl<Button>(name)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Layout();
        }
        try
        {
            window.Show();
            Layout();
            var page = view.GetVisualDescendants().OfType<PortForwardingForwardsView>().Single();
            var list = page.FindControl<ListBox>("ForwardList")!;
            var actions = page.FindControl<WrapPanel>("SelectionActions")!;
            if (!model.ShowEmptyList || actions.IsVisible)
                throw new Exception($"Empty={model.ShowEmptyList}, actions={actions.IsVisible}, bound={page.DataContext == model}, list={list.Items.Count}, selected={model.HasSelectedForward}");
            var first = new PortForwardInfo(Guid.NewGuid(), "localhost", 7000, 7300, "http",
                "/" + new string('a', 170) + "?page=2&mode=wide", DateTimeOffset.UtcNow, model.Labels("port_forwarding.status.running"));
            var other = first with { Id = Guid.NewGuid(), RemotePort = 81, LocalPort = 7301, PathAndQuery = "/" };
            fake.Items = [first, other];
            model.RefreshCommand.Execute(null);
            Layout();
            list.SelectedIndex = 0;
            Layout();
            if (model.SelectedForward != first || !actions.IsVisible || actions.Bounds.Width > 296 ||
                list.Bounds.Width > 296 || list.Bounds.Height < 100)
                throw new Exception("Narrow selection actions or the forward list exceed the available space.");
            var output = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "port-forwarding");
            using var bitmap = new RenderTargetBitmap(new PixelSize(320, 460));
            bitmap.Render(window);
            bitmap.Save(Path.Combine(output, $"list-{language.CurrentLanguage}.png"), PngBitmapEncoderOptions.Default);
            var search = page.FindControl<TextBox>("ForwardSearch")!;
            window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            Layout();
            if (!search.IsFocused) throw new Exception("Ctrl+F did not focus forward search.");
            search.Text = "LOCALHOST　7301";
            Layout();
            if (list.ItemCount != 1 || !ReferenceEquals(list.Items[0], other) || actions.IsVisible || model.SelectedForward != null)
                throw new Exception("Filter retained actions for a hidden forward.");
            search.Text = "missing";
            Layout();
            if (!model.NoMatches || model.ShowEmptyList || model.RemoveSelectedCommand.CanExecute(null))
                throw new Exception("No match must be distinct from an empty service.");
            model.RefreshCommand.Execute(null);
            Layout();
            window.KeyPress(Key.Escape, default, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, default, PhysicalKey.Escape, null);
            Layout();
            if (model.HasFilter || !search.IsFocused || !ReferenceEquals(list.SelectedItem, first) || !actions.IsVisible)
                throw new Exception("Escape lost the original selection after refresh.");
            search.Text = "page=2";
            Layout();
            window.KeyPress(Key.Down, default, PhysicalKey.ArrowDown, null);
            window.KeyRelease(Key.Down, default, PhysicalKey.ArrowDown, null);
            Layout();
            if (!list.IsKeyboardFocusWithin || list.ItemCount != 1 || !ReferenceEquals(list.SelectedItem, first))
                throw new Exception("Down failed to enter the path match.");
            var clearFilter = page.FindControl<Button>("ClearFilter")!;
            if (clearFilter.Content is not Avalonia.Controls.Shapes.Path { Data: not null, Stroke: not null } ||
                !clearFilter.Focus() || search.Bounds.Width < 100)
                throw new Exception($"Forward filter action clipped: {search.Bounds}.");
            clearFilter.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Layout();
            if (!search.IsFocused || list.ItemCount != 2) throw new Exception("Clear failed to restore the forward list.");
            Console.WriteLine($"PASS: {language.CurrentLanguage} forward search and hidden selection guards.");
            var copy = page.FindControl<Button>("CopyAddress")!;
            var feedback = page.FindControl<TextBlock>("CopyFeedback")!;
            var copyPoint = copy.TranslatePoint(new Point(copy.Bounds.Width / 2, copy.Bounds.Height / 2), window)!.Value;
            window.MouseDown(copyPoint, MouseButton.Left);
            window.MouseUp(copyPoint, MouseButton.Left);
            Layout();
            if (window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() != first.LocalUri.AbsoluteUri ||
                !feedback.IsEffectivelyVisible || feedback.Text != model.Labels("port_forwarding.copied"))
                throw new Exception("Copy must preserve the full local URL and show feedback.");
            model.SshHost = "example.test";
            model.SaveConnectionSettingsCommand.Execute(null);
            window.Height = 260;
            Layout();
            using (var compact = new RenderTargetBitmap(new PixelSize(320, 260)))
            {
                compact.Render(window);
                compact.Save(Path.Combine(output, $"short-{language.CurrentLanguage}.png"), PngBitmapEncoderOptions.Default);
            }
            var rowHeight = list.ContainerFromIndex(0)?.Bounds.Height ?? 0;
            if (!model.HasStatus || !feedback.IsEffectivelyVisible || rowHeight < 40 || list.Bounds.Height < rowHeight)
                throw new Exception($"Short list clipped its first row: {list.Bounds.Height}/{rowHeight}.");
            fake.FailSave = true;
            fake.SaveError = new string('x', 240);
            model.SshHost = "second.test";
            model.SaveConnectionSettingsCommand.Execute(null);
            Layout();
            var statusArea = view.FindControl<ScrollViewer>("StatusArea")!;
            if (statusArea.Extent.Height <= statusArea.Viewport.Height || list.Bounds.Height < rowHeight)
                throw new Exception("Long status should scroll without hiding the selected forward.");
            fake.FailSave = false;
            list.ContainerFromIndex(0)!.Focus();
            window.KeyPress(Key.Down, default, PhysicalKey.ArrowDown, null);
            window.KeyRelease(Key.Down, default, PhysicalKey.ArrowDown, null);
            Layout();
            var last = list.ContainerFromIndex(1)!;
            var top = last.TranslatePoint(default, list)!.Value.Y;
            if (list.SelectedIndex != 1 || top < -1 || top + last.Bounds.Height > list.Bounds.Height + 1)
                throw new Exception($"Keyboard selection clipped: {top} + {last.Bounds.Height} / {list.Bounds.Height}.");
            window.Height = 460;
            Layout();
            list.SelectedIndex = 1;
            Layout();
            if (feedback.IsVisible) throw new Exception("Copy feedback followed another selection.");
            list.ContainerFromIndex(1)!.Focus();
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
            window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
            Layout();
            if (window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() != other.LocalUri.AbsoluteUri)
                throw new Exception("Ctrl+C did not copy the newly selected address.");
            list.SelectedIndex = 0;
            Layout();
            list.ContainerFromIndex(0)!.Focus();
            var replacement = first with { RemotePort = 7001 };
            fake.Items = [other, replacement];
            model.RefreshCommand.Execute(null);
            Layout();
            if (!ReferenceEquals(list.SelectedItem, replacement) || model.SelectedForward != replacement)
                throw new Exception("A refreshed forward should follow its ID, not its position.");
            PortForwardInfo? edited = null;
            model.ShowForwardEditorAsync = row => { edited = row; return Task.CompletedTask; };
            if (list.ContainerFromIndex(list.SelectedIndex)?.IsFocused != true)
                throw new Exception("Refresh lost keyboard focus on the selected forward.");
            window.KeyPress(Key.Enter, default, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, default, PhysicalKey.Enter, null);
            Layout();
            if (edited != replacement) throw new Exception("Enter did not edit the current forward.");
            list.ContainerFromIndex(list.SelectedIndex)!.Focus();
            model.RefreshCommand.Execute(null);
            search.Focus();
            Layout();
            if (!search.IsFocused) throw new Exception("A deferred refresh stole focus from search.");
            window.Width = 820;
            Layout();
            Click("ConnectionButton");
            Click("ForwardsButton");
            if (!ReferenceEquals(list.SelectedItem, replacement) || !list.IsKeyboardFocusWithin)
                throw new Exception("Returning from SSH settings lost the selected forward or keyboard focus.");
            fake.Items = [other];
            model.RefreshCommand.Execute(null);
            Layout();
            if (!search.IsFocused) throw new Exception("Removing the focused row must return to search.");
            if (actions.IsVisible || model.SelectedForward != null)
                throw new Exception("A removed forward must not transfer its actions to a different target.");
            search.Text = "no-match";
            Layout();
            Click("ConnectionButton");
            Click("ForwardsButton");
            if (!search.IsFocused || search.Text != "no-match")
                throw new Exception("Returning to an empty result should resume search.");
            Click("ConnectionButton");
            model.SshHost = "test";
            model.SaveConnectionSettingsCommand.Execute(null);
            model.SshPassword = "temporary";
            model.Filter = "7301";
            fake.Denied = true;
            model.RefreshCommand.Execute(null);
            Layout();
            if (model.HasFilter || model.VisibleForwards.Count != 0 || model.ShowEmptyList || !model.AccessDenied || model.Forwards.Count != 0 || model.SshPassword.Length != 0 ||
                model.HasStatus || !view.FindControl<TextBlock>("PermissionNotice")!.IsVisible ||
                view.FindControl<ContentControl>("ContentHost")!.IsVisible)
                throw new Exception("A refused refresh must clear confidential data and distinguish permission loss from an empty list.");
            fake.Denied = false;
            model.RefreshCommand.Execute(null);
            Layout();
            if (model.AccessDenied || model.Forwards.Count != 1 || !view.FindControl<ContentControl>("ContentHost")!.IsVisible)
                throw new Exception("Refresh after permission recovery failed to restore the current page.");
            Console.WriteLine($"PASS: {language.CurrentLanguage} compact forwards, keyboard editing, reordering, navigation and permission loss.");
        }
        finally { window.Close(); }
    }

    private static void CheckConnection(ISystemLanguage language)
    {
        var service = DispatchProxy.Create<IPortForwardingService, PendingForwardService>();
        var fake = (PendingForwardService)service;
        using var model = new PortForwardingViewModel(service, key => PortForwardingLocalization.Resolve(language, key, key));
        var view = new PortForwardingConnectionView { DataContext = model };
        var window = new Window { Content = new ScrollViewer { Content = view, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }, Width = 280, Height = 540 };
        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        void Enter()
        {
            window.KeyPress(Key.Enter, default, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, default, PhysicalKey.Enter, null);
            Layout();
        }
        try
        {
            window.Show();
            Layout();
            var host = view.FindControl<TextBox>("HostInput")!;
            var port = view.FindControl<TextBox>("PortInput")!;
            var grid = view.FindControl<Grid>("UserPortGrid")!;
            var save = view.FindControl<Button>("SaveButton")!;
            if (!host.IsFocused || save.IsEffectivelyEnabled || grid.ColumnDefinitions.Count != 1 || host.Bounds.Width < 180)
                throw new Exception($"Narrow SSH page: focus={host.IsFocused}, save={save.IsEffectivelyEnabled}, columns={grid.ColumnDefinitions.Count}, host={host.Bounds}.");
            host.Text = "  example.test  ";
            model.SshPassword = "temporary";
            port.Text = "65536";
            Enter();
            if (!port.IsFocused || !view.FindControl<TextBlock>("PortError")!.IsVisible ||
                save.IsEffectivelyEnabled || fake.Saves != 0 || model.SshPassword.Length != 0)
                throw new Exception("Invalid SSH ports must not save or carry a password to another target.");
            port.Text = "65535";
            model.SshPassword = "temporary";
            Enter();
            if (fake.Saves != 1 || model.HasConnectionChanges || model.SshHost != "example.test" ||
                model.SshPassword != "temporary" || save.IsEffectivelyEnabled)
                throw new Exception("Enter must save and normalize the connection without consuming the password.");
            model.SshUser = "other";
            if (model.SshPassword.Length != 0) throw new Exception("Changing the account must release the temporary password.");
            port.Text = "0";
            model.ResetConnectionCommand.Execute(null);
            if (port.Text != "65535" || model.SshUser != "" || model.HasConnectionChanges || fake.Saves != 1)
                throw new Exception("Undo must restore the last successful save without writing.");
            var output = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "port-forwarding");
            Directory.CreateDirectory(output);
            foreach (var width in new[] { 280, 720 })
            {
                window.Width = width;
                Layout();
                if (grid.ColumnDefinitions.Count != (width == 280 ? 1 : 2) || save.Content?.ToString()?.StartsWith("port_forwarding.") != false)
                    throw new Exception("The connection page must adapt its columns and resolve action labels.");
                using var bitmap = new RenderTargetBitmap(new PixelSize(width, 540));
                bitmap.Render(window);
                bitmap.Save(Path.Combine(output, $"connection-{language.CurrentLanguage}-{width}.png"), PngBitmapEncoderOptions.Default);
            }
            Console.WriteLine($"PASS: {language.CurrentLanguage} SSH connection layout, focus, validation, save, undo and password scope.");
        }
        finally { window.Close(); }
    }

    private static void Pump(Func<bool> done)
    {
        if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return done(); }, 2000)) throw new Exception("Forward modal transition timed out.");
    }
}
public class PendingForwardService : DispatchProxy
{
    public int Saves, Starts, Reads;
    public bool FailSave, Denied;
    public string SaveError = "test settings refusal";
    public IReadOnlyList<PortForwardInfo> Items = [];
    public Guid? UpdatedId;
    public TaskCompletionSource<PortForwardInfo> Pending = new();
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        "GetSettings" => new PortForwardingSettings(),
        "List" => Read(),
        "add_ForwardsChanged" or "remove_ForwardsChanged" => null,
        "SaveSettings" => Save(),
        "StartAsync" => Start(),
        "UpdateAsync" => Update((Guid)args![0]!),
        _ => throw new NotSupportedException(method.Name)
    };
    private object? Save() { Saves++; if (FailSave) throw new IOException(SaveError); return null; }
    private IReadOnlyList<PortForwardInfo> Read() { Reads++; if (Denied) throw new UnauthorizedAccessException(); return Items; }
    private Task<PortForwardInfo> Start() { Starts++; return Pending.Task; }
    private Task<PortForwardInfo> Update(Guid id) { UpdatedId = id; return Task.FromResult(Items.Single(item => item.Id == id)); }
}
