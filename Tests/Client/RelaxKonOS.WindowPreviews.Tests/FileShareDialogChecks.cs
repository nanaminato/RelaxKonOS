using RelaxKonOS.Protocol.Common;
using RelaxKonOS.App.FileServices;
using RelaxKonOS.AppSDK;
using System.Reflection;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.App.FileServices.Views;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Apps.FileServices;
using RelaxKonOS.Client.Apps.FileServices.Views;
using RelaxKonOS.Client.Services.Dialogs;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.WindowManager;
using WindowManagerService = RelaxKonOS.WindowManager.WindowManager;

internal static class FileShareDialogChecks
{
    private static void CheckConfirmations(ShellSettings settings)
    {
        var original = settings.Language;
        var host = new Window { Width = 320, Height = 180 };
        try
        {
            host.Show();
            foreach (var language in new[] { "en-US", "zh-CN", "ja-JP" })
            foreach (var patch in new[] { true, false })
            foreach (var accept in new[] { false, true })
            {
                settings.Language = language;
                var manager = new WindowManagerService();
                manager.Attach(new Canvas { Width = 800, Height = 600 });
                var target = "/share/" + new string('W', 240);
                ModalDialog<bool>? handle = null;
                string Label(string key) => RelaxKonOS.Client.Localization.LocalizedText.Get(key);
                manager.ShowShellDialogAsync<bool>("Share", dialog =>
                {
                    handle = dialog;
                    return new TextBlock();
                }, new RelaxKonOS.Core.Primitives.Size(440, 220));
                var view = patch ? FileServicesConfirmationView.ApplyPatch(target, handle!, Label)
                    : FileServicesConfirmationView.ShareOutsideRoot(target, handle!, Label);
                host.Content = view;
                Dispatcher.UIThread.RunJobs();
                var scroll = view.FindControl<ScrollViewer>("Body")!;
                var confirm = view.FindControl<Button>("Confirm")!;
                var cancel = view.FindControl<Button>("Cancel")!;
                Check(cancel.IsFocused && scroll.Extent.Height > scroll.Viewport.Height &&
                      view.FindControl<SelectableTextBlock>("Target")!.Text == target, "Long share targets scroll with cancel focused.");
                foreach (var button in new[] { confirm, cancel })
                {
                    var point = button.TranslatePoint(default, view)!.Value;
                    Check(point.X >= 0 && point.Y >= 0 && point.X + button.Bounds.Width <= view.Bounds.Width + 1 &&
                          point.Y + button.Bounds.Height <= view.Bounds.Height + 1, "Share actions stay in the viewport.");
                }
                if (accept) confirm.Focus();
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                PumpUntil(() => handle!.Result.IsCompleted);
                Check(handle!.Result.Result == accept, "Confirming a share decision requires explicit focus.");
            }
        }
        finally { host.Close(); settings.Language = original; }
    }

    private static void CheckNavigation(ShellSettings settings, FileServicesViewModel vm)
    {
        var original = settings.Language;
        var workspace = new FileServicesWorkspace(vm, () => new TextBlock());
        var host = new Window { Width = 900, Height = 520, Content = workspace };
        var output = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "file-services");
        Directory.CreateDirectory(output);
        try
        {
            host.Show();
            var content = workspace.FindControl<ContentControl>("ContentHost")!;
            var overview = (UserControl)content.Content!;
            foreach (var language in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = language;
                vm.RefreshLocalization();
                host.Width = 320;
                Dispatcher.UIThread.RunJobs();
                var menu = workspace.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CompactWorkspaceMenu");
                Check(vm.PlatformText == "SMB" && !workspace.FindControl<Border>("StatusBar")!.IsVisible,
                      "Generic SMB support does not imply an unsupported platform or duplicate the runtime.");
                Check(menu.IsEffectivelyVisible && content.Bounds.Width >= 285 && overview.FindControl<TextBlock>("Runtime")!.Text ==
                      vm.Labels("file_services.state.Running"), "Narrow overview keeps the localized runtime visible.");
                Check(overview.FindControl<SelectableTextBlock>("WindowsAddress")!.Text == @"\\test\" &&
                      overview.FindControl<SelectableTextBlock>("SmbAddress")!.Text == "smb://test/",
                      "Connection addresses can be selected independently.");
                var flyout = (MenuFlyout)menu.Flyout!;
                flyout.ShowAt(menu);
                Dispatcher.UIThread.RunJobs();
                var pages = flyout.Items.OfType<MenuItem>().Where(i => i.IsVisible).ToArray();
                Check(pages.Length == 3 && Equals(pages[1].Header, vm.Labels("file_services.shares")),
                      "Navigation updates labels and hides unavailable Samba users.");
                pages[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Check(ReferenceEquals(overview, content.Content), "Reselecting the overview preserves the active view.");
                using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(320, 520));
                image.Render(host);
                image.Save(Path.Combine(output, language + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                host.Width = 900;
                Dispatcher.UIThread.RunJobs();
                Check(!menu.IsVisible && workspace.FindControl<Button>("SharesButton")!.IsEffectivelyVisible &&
                      content.Bounds.Width >= 600, "Resizing restores the navigation rail.");
            }
        }
        finally { host.Close(); settings.Language = original; vm.RefreshLocalization(); }
    }

    private static void CheckLists(ShellSettings settings)
    {
        var client = DispatchProxy.Create<IServerFileServices, ShareDialogClient>();
        var fake = (ShareDialogClient)(object)client;
        fake.Samba = true;
        var vm = new FileServicesViewModel(client, new FirewallTestPermissions(), () => true, RelaxKonOS.Client.Localization.LocalizedText.Get);
        vm.StartAsync().GetAwaiter().GetResult();
        var workspace = new FileServicesWorkspace(vm);
        var host = new Window { Width = 320, Height = 400, Content = workspace };
        var original = settings.Language;
        try
        {
            host.Show();
            foreach (var lang in new[] { "zh-CN", "ja-JP", "en-US" })
            {
                settings.Language = lang;
                vm.RefreshLocalization();
                foreach (var users in new[] { false, true })
                {
                    workspace.FindControl<Button>(users ? "UsersButton" : "SharesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();
                    var page = (UserControl)workspace.FindControl<ContentControl>("ContentHost")!.Content!;
                    var notice = page.FindControl<TextBlock>("ListNotice")!;
                    var grid = page.GetVisualDescendants().OfType<DataGrid>().Single();
                    Check(notice.IsEffectivelyVisible && !grid.IsVisible &&
                          !string.IsNullOrWhiteSpace(notice.Text) && !notice.Text.Contains("file_services.") &&
                          notice.Text == vm.Labels(users ? "file_services.users_empty" : "file_services.shares_empty"),
                          "A successful empty read shows the relevant localized notice.");
                    if (users) vm.Users.Add(new("sample", false, false));
                    else vm.Shares.Add(new("sample", "共享 #1%", "/data/" + new string('x', 180) + "/共享 folder", null, false, true, false, [], false));
                    grid.SelectedIndex = 0;
                    Dispatcher.UIThread.RunJobs();
                    Check(!notice.IsVisible && grid.IsEffectivelyVisible && grid.Bounds.Height > 80 &&
                          (users ? vm.IneligibleSelection && !vm.ToggleUserCommand.CanExecute(null)
                                 : vm.UnmanagedSelection),
                          "Selection explains disabled actions and the table fits a narrow window.");
                    if (!users)
                    {
                        var path = page.FindControl<TextBox>("SelectedPath")!;
                        Check(path.IsEffectivelyVisible && path.IsReadOnly && path.Bounds.Width <= host.ClientSize.Width &&
                            path.Text == vm.Shares[0].Path, "The selected share exposes its entire path without enabling edits.");
                        grid.Focus();
                        host.KeyPress(Key.L, RawInputModifiers.Control, PhysicalKey.L, null);
                        host.KeyRelease(Key.L, RawInputModifiers.Control, PhysicalKey.L, null);
                        Dispatcher.UIThread.RunJobs();
                        Check(path.IsFocused && path.SelectedText == vm.Shares[0].Path, "Ctrl+L selects the full share path.");
                        host.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
                        host.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
                        Dispatcher.UIThread.RunJobs();
                        Check(host.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == vm.Shares[0].Path,
                            "Copy keeps all path segments, spaces and Unicode characters.");
                        host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                        host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                        Dispatcher.UIThread.RunJobs();
                        Check(grid.IsKeyboardFocusWithin && grid.SelectedIndex == 0, "Escape returns to the selected share.");
                        using var frame = host.CaptureRenderedFrame() ?? throw new Exception("Missing share list frame.");
                        var directory = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "file-services");
                        Directory.CreateDirectory(directory);
                        frame.Save(Path.Combine(directory, $"selected-{lang}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                        var format = page.FindControl<ComboBox>("AddressFormat")!;
                        format.SelectedIndex = 1;
                        Dispatcher.UIThread.RunJobs();
                        Check(path.Text == @"\\test\共享 #1%", "Windows keeps the literal share name.");
                        format.SelectedIndex = 2;
                        Dispatcher.UIThread.RunJobs();
                        Check(path.Text == "smb://test/%E5%85%B1%E4%BA%AB%20%231%25" && path.Bounds.Width > 90,
                            "SMB encodes the share name as one URI segment in a narrow window.");
                        format.Focus();
                        host.KeyPress(Key.L, RawInputModifiers.Control, PhysicalKey.L, null);
                        host.KeyRelease(Key.L, RawInputModifiers.Control, PhysicalKey.L, null);
                        host.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
                        host.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
                        Dispatcher.UIThread.RunJobs();
                        Check(host.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == path.Text,
                            "Copy after switching formats uses the entire encoded SMB address.");
                        vm.Shares.Add(new("next", "Next", "/other/path", null, false, true, false, [], true));
                        grid.SelectedIndex = 1;
                        Dispatcher.UIThread.RunJobs();
                        Check(path.Text == "smb://test/Next", "Switching shares keeps the chosen address format.");
                        format.SelectedIndex = 0;
                        Dispatcher.UIThread.RunJobs();
                        Check(path.Text == "/other/path" && path.SelectedText != vm.Shares[0].Path,
                            "Changing the selected share replaces the previous path.");
                        grid.SelectedIndex = -1;
                        Dispatcher.UIThread.RunJobs();
                        Check(!path.IsEffectivelyVisible, "Clearing selection hides the previous path.");
                    }
                    vm.Users.Clear();
                    vm.Shares.Clear();
                }
            }
            fake.Samba = false;
            vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            Check(workspace.FindControl<Button>("OverviewButton")!.Classes.Contains("nav-selected"),
                  "Losing Samba support returns to the overview.");
        }
        finally { host.Close(); settings.Language = original; }
    }

    private static void CheckAdministratorInput(ShellSettings settings)
    {
        var original = settings.Language;
        var host = new Window { Width = 320, Height = 190 };
        try
        {
            host.Show();
            foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
            foreach (var prefill in new[] { "", "fixture" })
            {
                settings.Language = culture;
                var manager = new WindowManagerService();
                manager.Attach(new Canvas { Width = 800, Height = 600 });
                ModalDialog<HostAdministratorCredentials?>? handle = null;
                manager.ShowShellDialogAsync<HostAdministratorCredentials?>("Administrator", dialog =>
                {
                    handle = dialog;
                    return new TextBlock();
                }, new RelaxKonOS.Core.Primitives.Size(460, 320));
                var view = new HostAdministratorCredentialsDialogView(handle!, new string('W', 180),
                    RelaxKonOS.Client.Localization.LocalizedText.Get("file_services.host_password_invalid"), prefill);
                host.Content = view;
                Dispatcher.UIThread.RunJobs();
                var account = view.FindControl<TextBox>("AccountBox")!;
                var password = view.FindControl<TextBox>("PasswordBox")!;
                var confirm = view.FindControl<Button>("Confirm")!;
                var cancel = view.FindControl<Button>("Cancel")!;
                Check((prefill.Length == 0 ? account : password).IsFocused && !confirm.IsEnabled &&
                      password.PasswordChar != default && cancel.TranslatePoint(default, view)!.Value.Y +
                      cancel.Bounds.Height <= view.Bounds.Height + 1, "Administrator prompt focus, masking and fixed footer.");
                void Enter()
                {
                    host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                }
                password.Text = " fixture ";
                account.Text = "  ";
                password.Focus();
                Enter();
                Check(!confirm.IsEnabled && !handle!.Result.IsCompleted, "Clearing an account never restores a default silently.");
                account.Text = " user ";
                account.Focus();
                Enter();
                Check(password.IsFocused && confirm.IsEnabled && !handle!.Result.IsCompleted, "Account Enter advances to the password.");
                Enter();
                Check(handle!.Result.IsCompletedSuccessfully && handle.Result.Result is { Username: "user", Password: " fixture " }
                      && string.IsNullOrEmpty(password.Text), "Trim only the account and clear the submitted password.");
            }
        }
        finally { host.Close(); settings.Language = original; }
    }

    private static void CheckShareEditor(ShellSettings settings)
    {
        var original = settings.Language;
        var host = new Window { Width = 320, Height = 320 };
        var output = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "file-services");
        Directory.CreateDirectory(output);
        try
        {
            host.Show();
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
                var client = DispatchProxy.Create<IServerFileServices, ShareDialogClient>();
                ((ShareDialogClient)(object)client).Windows = true;
                var vm = new FileServicesViewModel(client, new FirewallTestPermissions(), () => true,
                    RelaxKonOS.Client.Localization.LocalizedText.Get);
                vm.StartAsync().GetAwaiter().GetResult();
                var manager = new WindowManagerService();
                manager.Attach(new Canvas { Width = 800, Height = 600 });
                ModalDialog<bool>? handle = null;
                manager.ShowShellDialogAsync<bool>("Share", dialog =>
                {
                    handle = dialog;
                    return new TextBlock();
                }, new RelaxKonOS.Core.Primitives.Size(720, 500));
                var view = new FileServicesShareDialogView(vm, handle!, false, DraftDialogGuard.Attach);
                host.Content = view;
                Dispatcher.UIThread.RunJobs();
                var save = view.FindControl<Button>("SaveButton")!;
                var scroll = view.FindControl<ScrollViewer>("EditorScroll")!;
                vm.ShareName = "fixture";
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Check(view.FindControl<TextBox>("PathBox")!.IsFocused && !handle!.Result.IsCompleted,
                      "An incomplete draft stays open and focuses the missing path.");
                vm.SharePath = @"D:\RelaxKonOSShares\fixture";
                view.FindControl<Button>("AddPermission")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                var input = view.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PrincipalBox");
                Check(input.IsFocused && scroll.Offset.Y > 0, "New permission receives focus and scrolls into view.");
                input.Text = "invalid";
                save.Focus();
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Check(input.IsFocused && vm.StatusText == vm.Labels("file_services.windows_sid_required") &&
                      view.FindControl<TextBlock>("DraftStatus")!.IsEffectivelyVisible,
                      "Invalid SID returns focus to the offending permission.");
                foreach (var width in new[] { 320, 720, 320 })
                {
                    host.Width = width;
                    Dispatcher.UIThread.RunJobs();
                    var row = input.GetVisualAncestors().OfType<Grid>().First();
                    Check(input.Bounds.Width > 180 && Grid.GetRow(row.Children[1]) == (width == 320 ? 1 : 0) &&
                          save.TranslatePoint(default, view)!.Value.Y + save.Bounds.Height <= view.Bounds.Height + 1 &&
                          scroll.Extent.Width <= scroll.Viewport.Width + 1, "Permission rows adapt without clipping Save.");
                }
                using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(320, 320));
                image.Render(host);
                image.Save(Path.Combine(output, "editor-" + culture + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                var remove = view.GetVisualDescendants().OfType<Button>().Single(button => button.Tag == vm.SharePermissions[0]);
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Check(vm.SharePermissions.Count == 0 && view.FindControl<Button>("AddPermission")!.IsFocused,
                      "Removing the final permission returns focus to Add.");
                handle!.Close(false);
            }
        }
        finally { host.Close(); settings.Language = original; }
    }

    public static void Run(ShellSettings settings)
    {
        CheckShareEditor(settings);
        CheckAdministratorInput(settings);
        CheckConfirmations(settings);
        CheckLists(settings);
        CheckCapabilityAsync().GetAwaiter().GetResult();
        var vm = new FileServicesViewModel(DispatchProxy.Create<IServerFileServices, ShareDialogClient>(), new FirewallTestPermissions(), () => true, RelaxKonOS.Client.Localization.LocalizedText.Get);
        vm.StartAsync().GetAwaiter().GetResult();
        CheckNavigation(settings, vm);
        vm.ShareName = "test-share";
        vm.SharePath = "/test/share";
        vm.AddSharePermission("test-user", FileShareAccess.Read);
        var workspace = new FileServicesWorkspace(vm);
        vm.Shares.Add(new("fixture", "Fixture", "/test/share", null, false, true, false,
            [new("test-user", FileShareAccess.Read)], true));
        var preview = new Window { Width = 1760, Height = 600, Content = workspace };
        preview.Show();
        workspace.FindControl<Button>("SharesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        preview.UpdateLayout();
        var shares = workspace.GetVisualDescendants().OfType<DataGrid>().Single();
        Check(Equals(shares.Columns[^1].Header, RelaxKonOS.Client.Localization.LocalizedText.Get("file_services.column.Permissions")),
            "The application shares page binds its localized permissions column.");
        Check(shares.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "test-user: "
            + RelaxKonOS.Client.Localization.LocalizedText.Get("file_services.access.Read")),
            "The shares page formats row permissions using the application's labels.");
        preview.Close();
        Check(vm.CanManage, "Current SMB capabilities allow editing before a prompt starts.");
        var manager = new WindowManagerService();
        manager.Attach(new Canvas { Width = 1000, Height = 700 });
        var owner = manager.Create(new WindowCreateOptions(new("test.smb"), "Owner", new TextBlock(),
            new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 600)));
        ModalDialog<bool>? handle = null;
        var result = manager.ShowDialogAsync<bool>(owner, "Share", dialog =>
        {
            handle = dialog;
            return new FileServicesShareDialogView(vm, dialog, false, DraftDialogGuard.Attach);
        });
        vm.SharePermissions[0].SelectedAccess = vm.SharePermissions[0].AccessOptions.Single(option => option.Value == FileShareAccess.ReadWrite);
        handle!.Cancel();
        Check(manager.Windows.Count == 3, "Editing an SMB permission row requires discard confirmation.");
        Confirmation(manager).NoCommand.Execute(null);
        PumpUntil(() => manager.Windows.Count == 2);
        Check(!result.IsCompleted && vm.SharePermissions[0].SelectedAccess.Value == FileShareAccess.ReadWrite,
            "Keeping changes preserves SMB permission input.");
        vm.IsAwaitingInput = true;
        manager.Close(handle.Window!);
        Check(!vm.CanEditShareDraft && !vm.CanManage && !result.IsCompleted,
            "Path or elevation confirmation locks fields and window close without showing a host operation.");
        Check(!vm.SaveShareAsync(false).GetAwaiter().GetResult(), "Direct save cannot bypass a pending input prompt.");
        vm.IsBusy = true;
        vm.IsAwaitingInput = false;
        manager.Close(handle.Window!);
        Check(!vm.CanEditShareDraft && !result.IsCompleted, "Host mutation keeps SMB draft and close locked.");
        vm.IsBusy = false;
        Check(vm.CanEditShareDraft, "Completing work restores SMB editor interaction.");
        handle.Cancel();
        Confirmation(manager).YesCommand.Execute(null);
        PumpUntil(() => manager.Windows.Count == 1);
        Check(result.IsCompleted, "Confirmed SMB discard closes the editor.");
        CheckPasswordPrompt(manager, owner);
        manager.Close(owner);
        Console.WriteLine("SMB share dialog checks passed.");
    }

    private static void CheckPasswordPrompt(WindowManagerService manager, ManagedWindow owner)
    {
        foreach (var enter in new[] { false, true })
        {
            var host = new Window { Width = 320, Height = 180 };
            try
            {
                ModalDialog<string?>? handle = null;
                var result = manager.ShowDialogAsync<string?>(owner, "Password", dialog =>
                {
                    handle = dialog;
                    return new TextBlock();
                });
                var view = new FileServicesPasswordDialogView(handle!, RelaxKonOS.Client.Localization.LocalizedText.Get,
                    "Password", "Prompt", new string('W', 300));
                host.Content = view;
                host.Show();
                Dispatcher.UIThread.RunJobs();
                var password = view.FindControl<TextBox>("PasswordBox")!;
                var scroll = view.FindControl<ScrollViewer>("Instructions")!;
                var cancel = view.FindControl<Button>("CancelButton")!;
                Check(password.IsFocused && scroll.Extent.Height > scroll.Viewport.Height &&
                      cancel.TranslatePoint(default, view)!.Value.Y + cancel.Bounds.Height <= view.Bounds.Height + 1,
                      "Long errors leave the password focused and actions visible.");
                password.Text = "test";
                if (enter)
                {
                    host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                }
                else manager.Close(handle!.Window!);
                PumpUntil(() => result.IsCompleted && manager.Windows.Count == 1);
                host.Content = null;
                Check(result.Result == (enter ? "test" : null) && string.IsNullOrEmpty(password.Text),
                      "Enter submits the administrator password and dismissal clears it.");
            }
            finally { host.Close(); }
        }
        foreach (var confirm in new[] { true, false })
        {
            FileServicesPasswordDialogView? view = null;
            var result = manager.ShowDialogAsync<string?>(owner, "Password", dialog =>
                view = new FileServicesPasswordDialogView(dialog, key => key, "Password", "Prompt", confirm ? "Retry" : null,
                    confirm ? FileServicesViewModel.ValidSambaPassword : null));
            var password = view!.FindControl<TextBox>("PasswordBox")!;
            var error = view.FindControl<TextBlock>("ErrorText")!;
            Check(password.PasswordChar != default && error.IsVisible == confirm,
                "The shared password prompt masks input and only displays supplied errors.");
            var submit = view.FindControl<Button>("ConfirmButton")!;
            Check(!submit.IsEnabled, "Empty passwords cannot be submitted.");
            password.Text = "short";
            Check(submit.IsEnabled == !confirm, "Only Samba applies new password rules.");
            if (confirm)
            {
                foreach (var invalid in new[] { new string('a', 11), new string('a', 1025), "password\u0001test" })
                {
                    password.Text = invalid;
                    submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(!result.IsCompleted && !submit.IsEnabled, "Invalid Samba input stays editable.");
                }
                foreach (var length in new[] { 12, 1024 })
                {
                    password.Text = new string('a', length);
                    Check(submit.IsEnabled, "Samba password length boundaries are accepted.");
                }
            }
            password.Text = "fixture-password";
            view.FindControl<Button>(confirm ? "ConfirmButton" : "CancelButton")!
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => result.IsCompleted && manager.Windows.Count == 1);
            Check(result.GetAwaiter().GetResult() == (confirm ? "fixture-password" : null)
                && string.IsNullOrEmpty(password.Text), "The prompt returns only confirmed input and clears the field.");
        }
    }

    private static async Task CheckCapabilityAsync()
    {
        var id = new AppId("relaxkonos.file-services");
        var permissions = new CertificateCapabilityChecks.Permission(id.Value);
        var auth = DispatchProxy.Create<IAuthSession, EventAlertsAuthFixture>();
        var session = (EventAlertsAuthFixture)(object)auth;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "smb-memory.json"));
        using var lifetime = new CancellationTokenSource();
        var capability = new ServerFileServicesCapability(id, permissions, new ExternalServerConnection(memory.Capture(auth)),
            DispatchProxy.Create<IServerFileServices, ShareDialogClient>(), lifetime.Token);

        await RejectAsync<UnauthorizedAccessException>(() => capability.GetStatusAsync(default));
        permissions.Granted.Add(AppPermissions.ServerFileServicesRead);
        Check((await capability.GetStatusAsync(default)).State == FileServiceRuntimeState.Running,
            "The SMB SDK forwards reads with a valid app grant and connection.");
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyShareChangeAsync(
            new(Guid.NewGuid(), "review", new(ShareChangeKind.RemoveDefinition, "ref", "rev")), default));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ListPendingShareOperationsAsync(null, default));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetShareOperationAsync(Guid.NewGuid(), default));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplySharePermissionsAsync(
            "ref", new(Guid.NewGuid(), "review", new("rev", "acl", [new("S-1-5-32-544", null, FileShareAccess.Read)])), default));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetShareCreationContextAsync(
            new("example", "/private"), default));
        await RejectAsync<UnauthorizedAccessException>(() => capability.PreviewSharePermissionsAsync(
            "ref", new("rev", "acl", [new("S-1-5-32-544", null, FileShareAccess.Read)]), default));
        await RejectAsync<UnauthorizedAccessException>(() => capability.PreviewShareChangeAsync(
            new(ShareChangeKind.RemoveDefinition, "ref", "rev"), default));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ElevateAsync(new("fixture", "unused"), default));
        session.ServiceId = "http://replacement.invalid";
        await RejectAsync<InvalidOperationException>(() => capability.GetStatusAsync(default));
        lifetime.Cancel();
        await RejectAsync<OperationCanceledException>(() => capability.GetStatusAsync(default));
        Console.WriteLine("SMB SDK withheld ungranted, stale and cancelled operations.");

        session.ServiceId = "http://fixture.invalid";
        var windows = new WindowManagerService();
        windows.Attach(new Canvas { Width = 1280, Height = 900 });
        using var http = new HttpClient();
        var settings = new ShellSettings(null!);
        var language = (ISystemLanguage)RelaxKonOS.Client.App.Services.GetService(typeof(LocalizationService))!;
        var ssh = new SshDesktopSession(null!, settings);
        var navigation = new PackageNavigationProbe(permissions) { Accept = true };
        var factory = new ExternalAppContextFactory(permissions, permissions, language, settings, null!, auth, null!,
            windows, null!, new ExplorerClient(http, auth, memory), ssh, new SshExplorerClient(ssh),
            null!, null!, null!, navigation, memory, null!, null!, null!, null!,
            fileServices: DispatchProxy.Create<IServerFileServices, ShareDialogClient>());
        var entry = new FileServicesPackageApp();
        await entry.ActivateAsync(factory.Create(entry.Manifest));
        var window = windows.Windows.Single();
        Check(window.View.Content is FileServicesWorkspace { DataContext: FileServicesViewModel { FactsAvailable: true } },
            "The external File Services entry loads SMB facts into its application workspace.");
        windows.ForceClose(window);

        var stale = factory.Create(entry.Manifest);
        session.State = AuthSessionState.Unauthenticated;
        foreach (var expired in new[] { false, true })
        {
            await entry.ActivateAsync(expired ? stale : factory.Create(entry.Manifest));
            var notice = windows.Windows.Single();
            var panel = (Grid)notice.View.Content!;
            var message = (TextBlock)panel.Children.OfType<ScrollViewer>().Single().Content!;
            var reason = expired ? "file_services.session_changed" : "file_services.login_required";
            Check(message.Text == RelaxKonOS.Client.Localization.LocalizedText.Get(reason),
                "The entry distinguishes an expired connection from a missing sign-in.");
            var actions = panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
            var reopen = actions.Single(button => button.Name == "ReopenButton");
            Check(reopen.IsVisible && Equals(reopen.Content, RelaxKonOS.Client.Localization.LocalizedText.Get("file_services.reopen")),
                "A disconnected server offers a localized fresh activation.");
            var action = expired ? reopen : actions.Single(button => button.Name == "CloseButton");
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => windows.Windows.Count == 0);
            Check(expired ? navigation.Request?.Uri == RelaxKonOsActivationUris.LaunchApplication(entry.Manifest.Id)
                : navigation.Request == null, "Only Reopen requests a new File Services context.");
            navigation.Request = null;
            reopen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(navigation.Request == null, "A stale notice cannot issue a second activation.");
        }
        session.State = AuthSessionState.Authenticated;
        var endpoint = typeof(SshDesktopSession).GetProperty(nameof(SshDesktopSession.Endpoint))!;
        endpoint.SetValue(ssh, ServerCenterSshEndpoint.Create("fixture.invalid", 22, "fixture"));
        await entry.ActivateAsync(factory.Create(entry.Manifest));
        var sshNotice = (Grid)windows.Windows.Single().View.Content!;
        var sshActions = sshNotice.Children.OfType<StackPanel>().Single().Children.OfType<Button>();
        Check(sshActions.Single(button => button.IsVisible).Name == "CloseButton",
            "SSH cannot reopen SMB management against the same unsupported session.");
        sshNotice.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        PumpUntil(() => windows.Windows.Count == 0);
        Check(navigation.Request == null, "Escape closes the SSH notice without a new activation.");
        endpoint.SetValue(ssh, null);
        var context = factory.Create(entry.Manifest);
        var owner = context.Windows.ShowWindow("Fixture", new TextBlock());
        Check(await context.FileServicesAdministratorPrompt!.RequestAsync(owner, null) is null && windows.Windows.Count == 1,
            "Read-only access cannot open the system administrator prompt.");
        permissions.Granted.Add(AppPermissions.ServerFileServicesManage);
        var pending = context.FileServicesAdministratorPrompt.RequestAsync(owner, null);
        Check(windows.Windows.Count == 2 && !pending.IsCompleted, "Granted requests open the system prompt.");
        session.ServiceId = "http://replacement.invalid";
        session.NotifyStateChanged();
        PumpUntil(() => pending.IsCompleted && windows.Windows.Count == 1);
        Check(pending.Result is null, "A server change dismisses the prior administrator prompt.");
        windows.ForceClose(owner.Window);
        context = factory.Create(entry.Manifest);
        owner = context.Windows.ShowWindow("Fixture", new TextBlock());
        pending = context.FileServicesAdministratorPrompt!.RequestAsync(owner, null);
        Check(windows.Windows.Count == 2 && !pending.IsCompleted, "A new workspace can request its own prompt.");
        windows.ForceClose(owner.Window);
        PumpUntil(() => pending.IsCompleted && windows.Windows.Count == 0);
        Check(pending.Result is null, "Closing the requesting workspace dismisses its administrator prompt.");

        static async Task RejectAsync<T>(Func<Task> operation) where T : Exception
        {
            try { await operation(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Expected {typeof(T).Name}.");
        }
    }
    private static ConfirmDialogViewModel Confirmation(WindowManagerService manager)
        => (ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!;
    private static void PumpUntil(Func<bool> condition)
    {
        if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return condition(); }, 2000))
            throw new Exception("SMB editor transition did not complete.");
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
}

public class ShareDialogClient : DispatchProxy
{
    public bool Samba { get; set; }
    public bool Windows { get; set; }
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        "GetCapabilitiesAsync" => Task.FromResult(new FileServiceCapabilitiesDto(true, false, Samba, Windows, true, true, true, true, true, true, true, null)),
        "GetStatusAsync" => Task.FromResult(new FileServiceStatusDto(FileServiceProtocol.Smb, FileServiceRuntimeState.Running, "test", true, true)),
        "ListUsersAsync" => Task.FromResult<IReadOnlyList<FileServiceUserDto>>([]),
        "ObserveSharesAsync" => Task.FromResult(new Observation<FileShareItem>(
            ObservationSummary.Create(DateTimeOffset.UtcNow, [new("fixture", ObservationSourceStatus.Succeeded, [])]), [])),
        "GetConnectionAsync" => Task.FromResult(new FileServiceConnectionInfoDto("test", 445, @"\\test\", "smb://test/")),
        _ => throw new NotSupportedException(method.Name)
    };
}
