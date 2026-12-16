using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.ViewModels.Login;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Views.Login;

internal static class LoginReviewChecks
{
    private sealed class AddressProbe : HttpMessageHandler
    {
        public int Count { get; private set; }
        public bool Hold { get; set; }
        private static async Task<HttpResponseMessage> WaitForCancel(CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.Method == HttpMethod.Options && request.RequestUri?.Host == "demo.example",
                "Leaving the address only probes the preview endpoint.");
            if (Hold) return WaitForCancel(cancellationToken);
            Count++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.MethodNotAllowed));
        }
    }

    internal static void Run()
    {
        VerifyLayout();
        var owner = new Window { Width = 600, Height = 480 };
        owner.Show();
        try
        {
            var tls = new string('A', 64);
            var ssh = "SHA256:" + new string('B', 43);
            foreach (var mode in new[] { "escape", "close", "confirm", "empty" })
            {
                var changed = mode == "escape";
                var dialog = new SshHostKeyDialog("Verify", "example.test:22 · ssh-ed25519" + new string('x', 240),
                    "Current", mode == "empty" ? "" : changed ? ssh : tls, "Previous", changed ? tls : "",
                    "2026-12-01", "Replace key and connect", "Cancel")
                { Width = 320, MaxHeight = 360 };
                var result = dialog.ShowDialog<bool>(owner);
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
                var cancel = dialog.FindControl<Button>("CancelButton")!;
                var confirm = dialog.FindControl<Button>("ConfirmButton")!;
                var scroll = dialog.FindControl<ScrollViewer>("ReviewScroll")!;
                Check(cancel.IsFocused && confirm.IsEnabled == (mode != "empty"), "Cancel receives focus and blank keys cannot be accepted.");
                Check(dialog.FindControl<Border>("PinnedPanel")!.IsVisible == changed, "Only changes show the prior key.");
                Check((!changed || scroll.Extent.Height > scroll.Viewport.Height) && confirm.Bounds.Width <= 288 && confirm.Bounds.Height >= 36, "Review scrolls independently of the actions.");
                if (changed)
                {
                    Check(dialog.FindControl<SelectableTextBlock>("FingerprintText")!.Text == ssh, "SSH fingerprint is intact.");
                    var old = dialog.FindControl<SelectableTextBlock>("PinnedFingerprintText")!.Text!;
                    Check(string.Concat(old.Where(char.IsAsciiHexDigit)) == tls, "Grouped TLS fingerprint retains all digits.");
                    dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                }
                else if (mode == "close") dialog.Close();
                else
                {
                    if (mode == "confirm") confirm.Focus();
                    dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                }
                Dispatcher.UIThread.RunJobs();
                Check(result.IsCompletedSuccessfully && result.Result == (mode == "confirm"), mode + " returns the expected trust decision.");
            }
        }
        finally { owner.Close(); }
    }

    private static void VerifyLayout()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "preview-qa", "login");
        Directory.CreateDirectory(directory);
        var store = new LocalLanguageStore();
        typeof(LocalLanguageStore).GetField("_path", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(store, Path.Combine(directory, "language.json"));
        var localization = new LoginLocalizationService(store);
        var probe = new AddressProbe();
        using var http = new HttpClient(probe);
        var keys = new SshHostKeyTrustStore(directory);
        var targets = new HostTargetStore(directory);
        var vm = new LoginViewModel(DispatchProxy.Create<IAuthSession, LoginHistorySession>(), localization,
            new ServerEndpointResolver(http, new ServerCertificateTrust(directory)), new SshDesktopSession(null!, new ShellSettings(null!)),
            targets, keys, new SshCredentialStore(directory),
            new ServerCenterConnectionResolver(keys, targets, new SshNetServerCenterTransportFactory()),
            new LoginTunnelStore(directory));
        var view = new LoginView { DataContext = vm };
        var window = new Window { Width = 680, Height = 740, Content = view };
        window.Show();
        try
        {
            var picker = view.FindControl<ComboBox>("SavedServerPicker")!;
            var loading = vm.LoadSavedProfilesAsync();
            for (var i = 0; i < 500 && !loading.IsCompleted; i++)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(5);
            }
            Check(loading.IsCompletedSuccessfully && vm.SavedProfiles.Count == 0 && !picker.IsEffectivelyVisible,
                "Empty server history does not create a blank connection.");
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                localization.SetLanguage(language);
                var key = new ServerCenterHostKeyObservation("2001:db8::5", 2200, "ssh-ed25519", [1, 2, 3]);
                var endpoint = "[2001:db8::5]:2200 · ssh-ed25519\n";
                var trust = vm.ConfirmHostKeyText;
                Check(vm.DescribeHostKey(key) == endpoint + localization.Get("server_center.host_key_review", ""),
                    language + " SSH review identifies the IPv6 endpoint and algorithm before trust.");
                vm.HostKeyReplacesPinnedKey = true;
                Check(vm.DescribeHostKey(key) == endpoint + localization.Get("server_center.host_key_replace_message", "") &&
                    vm.ConfirmHostKeyText != trust && vm.PinnedFingerprintLabel != vm.ObservedFingerprintLabel,
                    language + " SSH replacement explains the effect and distinguishes both fingerprints.");
                vm.HostKeyReplacesPinnedKey = false;
                foreach (var width in new[] { 320, 680 })
                foreach (var ssh in new[] { false, true })
                {
                    window.Width = width;
                    window.Height = width == 320 ? 540 : 740;
                    vm.UseSshLogin = ssh;
                    vm.Identifier = "preview";
                    vm.ServerUrl = ssh ? "demo.example:22" : "https://demo.example:5000";
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    var languages = view.FindControl<ComboBox>("LanguagePicker")!;
                    var title = view.FindControl<TextBlock>("BrandTitle")!;
                    Check(languages.IsEffectivelyVisible && languages.IsEffectivelyEnabled &&
                        languages.SelectedItem == vm.SelectedLanguage &&
                        Avalonia.Automation.AutomationProperties.GetName(languages) == vm.DisplayLanguageText &&
                        title.Bounds.Right <= languages.Bounds.Left && title.TextLayout.Width <= title.Bounds.Width + 1 &&
                        languages.Bounds.Right <= view.FindControl<Grid>("Brand")!.Bounds.Width + 1,
                        $"{language} {width} SSH={ssh} language selection fits beside the product title.");
                    var input = view.FindControl<TextBox>("AccountInput")!;
                    var target = ssh ? (Control)view.FindControl<ComboBox>("SshAddress")! : view.FindControl<TextBox>("ServerAddressInput")!;
                    Check(input.Bounds.Width >= 245 && target.Bounds.Width >= 245 && target.IsEffectivelyVisible,
                        $"{language} {width} SSH={ssh} address and account use available space.");
                    using var frame = window.CaptureRenderedFrame();
                    frame?.Save(Path.Combine(directory, $"{language}-{width}-{ssh}.png"));
                }
            }
            var languagePicker = view.FindControl<ComboBox>("LanguagePicker")!;
            vm.Password = "fixture-draft";
            var draft = (vm.ServerUrl, vm.Identifier, vm.Password);
            var languageBefore = localization.CurrentLanguage;
            Check(languagePicker.Focus(), "Language selection is keyboard accessible.");
            var firstLanguage = languagePicker.SelectedIndex == 0;
            window.KeyPress(firstLanguage ? Key.Down : Key.Up, default,
                firstLanguage ? PhysicalKey.ArrowDown : PhysicalKey.ArrowUp, null);
            window.KeyRelease(firstLanguage ? Key.Down : Key.Up, default,
                firstLanguage ? PhysicalKey.ArrowDown : PhysicalKey.ArrowUp, null);
            Dispatcher.UIThread.RunJobs();
            Check(localization.CurrentLanguage != languageBefore && draft == (vm.ServerUrl, vm.Identifier, vm.Password) &&
                languagePicker.IsFocused && !vm.IsConnecting, "Keyboard language change preserves the SSH draft.");
            localization.SetLanguage(languageBefore);
            foreach (var ssh in new[] { false, true })
            {
                vm.UseSshLogin = ssh;
                vm.ShowOptions = true;
                vm.ServerUrl = ssh ? "demo.example:22" : "https://demo.example:5000";
                vm.Password = "example-value";
                Dispatcher.UIThread.RunJobs();
                var password = view.FindControl<TextBox>("PasswordInput")!;
                var account = view.FindControl<TextBox>("AccountInput")!;
                Control addressInput = ssh ? view.FindControl<ComboBox>("SshAddress")! : view.FindControl<TextBox>("ServerAddressInput")!;
                window.UpdateLayout();
                var editor = addressInput as TextBox ?? addressInput.GetVisualDescendants().OfType<TextBox>().First(box => box.IsEffectivelyVisible);
                editor.Focus();
                Check(editor.IsFocused, "Address accepts keyboard focus.");
                if (addressInput is ComboBox hosts)
                {
                    hosts.IsDropDownOpen = true;
                    Dispatcher.UIThread.RunJobs();
                    Check(hosts.IsDropDownOpen, "SSH host chooser opened.");
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Dispatcher.UIThread.RunJobs();
                    Check(!account.IsFocused, "Enter in the open host chooser stays with the chooser.");
                    hosts.IsDropDownOpen = false;
                    editor.Focus();
                }
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
                Check(probe.Count == 1, "Only the direct address triggers endpoint discovery.");
                Check(account.IsFocused && !vm.IsConnecting, $"Enter moves from address to account without submitting SSH={ssh}.");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
                Check(password.IsFocused && !password.RevealPassword, "Enter moves from account to a masked password.");
                password.CaretIndex = 3;
                vm.TogglePasswordVisibilityCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                Check(password.IsFocused && password.RevealPassword && password.CaretIndex == 3,
                    "Revealing the password preserves the editing position.");
                if (!ssh)
                {
                    window.Width = 320;
                    window.Height = 400;
                    localization.SetLanguage("en-US");
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    probe.Hold = true;
                    void Press(Key key, PhysicalKey physical)
                    {
                        window.KeyPress(key, RawInputModifiers.None, physical, null);
                        window.KeyRelease(key, RawInputModifiers.None, physical, null);
                        Dispatcher.UIThread.RunJobs();
                    }
                    var cancel = view.FindControl<Button>("CancelConnection")!;
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Dispatcher.UIThread.RunJobs();
                    Check(cancel.IsFocused, "Cancel takes focus while Enter is still down.");
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Dispatcher.UIThread.RunJobs();
                    Check(!vm.ConnectCommand.IsCancellationRequested, "Holding Enter cannot cancel a new connection.");
                    Check(vm.IsConnecting && cancel.IsFocused && !password.RevealPassword && !languagePicker.IsEffectivelyEnabled,
                        "Submitting from the password focuses Cancel and masks the password.");
                    window.UpdateLayout();
                    var footer = view.FindControl<Border>("Footer")!;
                    Check(footer.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible)
                        .SequenceEqual(new[] { cancel }), "Only Cancel occupies the action row during connection.");
                    Check(footer.Bounds.Height <= 100 && cancel.Bounds.Height >= 32,
                        "Compact connection feedback leaves space for the form.");
                    Press(Key.Escape, PhysicalKey.Escape);
                    void WaitForCompletion()
                    {
                        var deadline = Environment.TickCount64 + 3000;
                        while ((vm.ConnectCommand.IsRunning || vm.ConnectOwnerDeviceCommand.IsRunning) && Environment.TickCount64 < deadline)
                        {
                            Dispatcher.UIThread.RunJobs();
                            Thread.Sleep(5);
                        }
                        Dispatcher.UIThread.RunJobs();
                    }
                    WaitForCompletion();
                    Check(!vm.IsConnecting && !vm.HasError && !cancel.IsVisible && password.IsFocused &&
                        password.CaretIndex == 3 && !password.RevealPassword && vm.Password == "example-value",
                        "Escape during endpoint discovery restores masked password editing without an error.");
                    var connect = view.FindControl<Button>("ConnectButton")!;
                    foreach (var language in new[] { "en-US", "zh-CN", "ja-JP" })
                    {
                        localization.SetLanguage(language);
                        Dispatcher.UIThread.RunJobs();
                        connect.Focus();
                        Press(Key.Enter, PhysicalKey.Enter);
                        window.UpdateLayout();
                        Check(cancel.IsFocused && vm.IsConnecting && footer.Bounds.Height <= 100,
                            language + " compact connection keeps Cancel focused and in view.");
                        window.CaptureRenderedFrame()?.Save(Path.Combine(directory, $"{language}-connecting-320.png"));
                        Press(Key.Space, PhysicalKey.Space);
                        WaitForCompletion();
                        Check(!vm.IsConnecting && !vm.HasError && connect.IsFocused,
                            "Activating Cancel restores the Connect button.");
                    }
                    vm.ToggleOwnerDeviceOptionsCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    var device = view.FindControl<Button>("DeviceSignIn")!;
                    var cancelDevice = view.FindControl<Button>("CancelDeviceSignIn")!;
                    foreach (var escape in new[] { true, false })
                    {
                        Check(device.Focus(), "Device sign-in accepts keyboard focus.");
                        Press(Key.Enter, PhysicalKey.Enter);
                        Check(vm.ConnectOwnerDeviceCommand.IsRunning && cancelDevice.IsFocused &&
                            !cancel.IsVisible && !connect.IsEffectivelyVisible, "Device sign-in exposes its own cancel action.");
                        if (escape) Press(Key.Escape, PhysicalKey.Escape);
                        else Press(Key.Space, PhysicalKey.Space);
                        WaitForCompletion();
                        Check(device.IsFocused && !cancelDevice.IsVisible && !vm.IsConnecting && !vm.HasError,
                            "Canceling device discovery returns to device sign-in without a failure.");
                        window.UpdateLayout();
                        var formScroll = device.FindAncestorOfType<ScrollViewer>()!;
                        Check(device.TranslatePoint(default, formScroll) is { } point && point.Y >= 0 &&
                            point.Y + device.Bounds.Height <= formScroll.Viewport.Height + 1,
                            "Restored device sign-in stays in view at 320 by 400.");
                    }
                    var pairing = view.FindControl<TextBox>("PairingCodeInput")!;
                    var accept = view.FindControl<Button>("PairDevice")!;
                    var sample = string.Concat(Enumerable.Repeat("0123456789ABCDEF", 100));
                    foreach (var language in new[] { "en-US", "zh-CN", "ja-JP" })
                    {
                        localization.SetLanguage(language);
                        Dispatcher.UIThread.RunJobs();
                        pairing.Focus(NavigationMethod.Tab);
                        pairing.Text = sample;
                        pairing.CaretIndex = sample.Length;
                        Dispatcher.UIThread.RunJobs();
                        window.UpdateLayout();
                        var inner = pairing.GetVisualDescendants().OfType<ScrollViewer>().First();
                        Check(pairing.Bounds.Height <= 120 && inner.Extent.Height > inner.Viewport.Height &&
                            vm.OwnerDevicePairingCode == sample && accept.IsEffectivelyEnabled &&
                            Avalonia.Automation.AutomationProperties.GetName(pairing) == vm.OwnerDevicePairingCodeText,
                            language + " long pairing code scrolls inside a named field without truncation.");
                        Press(Key.Tab, PhysicalKey.Tab);
                        var viewport = accept.FindAncestorOfType<ScrollViewer>()!;
                        Check(accept.IsFocused && accept.TranslatePoint(default, viewport) is { } pos &&
                            pos.Y >= 0 && pos.Y + accept.Bounds.Height <= viewport.Viewport.Height + 1 && !vm.IsConnecting,
                            "Tab reveals the pairing action without submitting.");
                        window.CaptureRenderedFrame()?.Save(Path.Combine(directory, $"{language}-pairing-320.png"));
                        if (language == "ja-JP")
                        {
                            Press(Key.Enter, PhysicalKey.Enter);
                            Check(vm.HasError && vm.ErrorMessage == "Pairing rejected" && pairing.IsFocused &&
                                pairing.Text == sample && accept.IsEffectivelyEnabled,
                                "Rejected pairing retains the code and returns focus for correction.");
                            vm.HasError = false;
                            vm.ErrorMessage = "";
                        }
                        pairing.Text = "";
                        Dispatcher.UIThread.RunJobs();
                        Check(!accept.IsEffectivelyEnabled, "Clearing the code disables pairing.");
                    }
                    vm.ToggleOwnerDeviceOptionsCommand.Execute(null);
                    probe.Hold = false;
                    window.Height = 740;
                    Dispatcher.UIThread.RunJobs();
                }
                vm.ShowOptions = false;
                vm.ShowOptions = true;
                Dispatcher.UIThread.RunJobs();
                Check(!password.RevealPassword && vm.Password == "example-value",
                    "Reopening credentials masks the existing password.");
                vm.TogglePasswordVisibilityCommand.Execute(null);
                vm.IsConnecting = true;
                Dispatcher.UIThread.RunJobs();
                Check(!password.RevealPassword, "Starting a connection masks the password.");
                vm.IsConnecting = false;
                if (!ssh)
                {
                    vm.TogglePasswordVisibilityCommand.Execute(null);
                    vm.ToggleOwnerDeviceOptionsCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    Check(!password.IsEffectivelyVisible && !password.RevealPassword,
                        "Device sign-in hides and remasks the password.");
                    vm.ToggleOwnerDeviceOptionsCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    Check(password.IsEffectivelyVisible && !password.RevealPassword,
                        "Returning from device sign-in keeps credentials masked.");
                }
                vm.Password = "";
            }
            window.Width = 320;
            vm.UseSshLogin = false;
            var server = "https://preview." + new string('a', 42) + ".example:5000";
            var first = new SavedLoginProfile(server, "operator", "test-only-value", DateTimeOffset.UtcNow);
            var second = first with { Identifier = "reviewer", Password = null };
            vm.SavedProfiles.Add(first);
            vm.SavedProfiles.Add(second);
            foreach (var profile in vm.SavedProfiles)
            {
                picker.SelectedItem = profile;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var expected = profile.Identifier + " · " + server;
                var label = picker.GetVisualDescendants().OfType<TextBlock>()
                    .FirstOrDefault(t => t.IsEffectivelyVisible && t.Text == expected);
                Check(label is not null && Equals(ToolTip.GetTip(label), expected) &&
                    Avalonia.Automation.AutomationProperties.GetName(label) == expected &&
                    vm.Identifier == profile.Identifier && vm.ServerUrl == server && !vm.IsPasswordVisible,
                    "Accounts sharing one server have distinct, complete labels without passwords.");
            }
            Check(vm.Password.Length == 0 && vm.ShowOptions, "Switching to an unsaved password clears the previous one.");
            window.CaptureRenderedFrame()?.Save(Path.Combine(directory, "saved-account-320.png"));
            var find = view.FindControl<Button>("FindProfile")!;
            Check(!find.IsEffectivelyVisible, "Short histories keep the direct picker.");
            foreach (var name in new[] { "alpha", "beta", "gamma" })
                vm.SavedProfiles.Add(second with { Identifier = name });
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            void SearchKey(Key key, PhysicalKey code, RawInputModifiers modifiers = default)
            {
                window.KeyPress(key, modifiers, code, null);
                window.KeyRelease(key, modifiers, code, null);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
            picker.Focus();
            SearchKey(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            var search = view.FindControl<TextBox>("ProfileSearch")!;
            var results = view.FindControl<StackPanel>("ProfileResults")!;
            Check(search.IsFocused && results.Children.Count == 5 && search.PlaceholderText == vm.SearchProfilesText,
                "Ctrl+F opens a localized saved connection search.");
            var clearSearch = view.FindControl<Button>("ClearProfileSearch")!;
            Check(!clearSearch.IsVisible, "Empty saved history search has no redundant clear action.");
            var historyScroll = view.FindControl<ScrollViewer>("ProfileScroll")!;
            SearchKey(Key.Up, PhysicalKey.ArrowUp);
            Check(results.Children[^1].IsFocused && historyScroll.Offset.Y > 0,
                "Up from search reveals the last saved connection.");
            SearchKey(Key.Down, PhysicalKey.ArrowDown);
            Check(search.IsFocused, "Down from the last connection returns to the field.");
            SearchKey(Key.Down, PhysicalKey.ArrowDown);
            SearchKey(Key.End, PhysicalKey.End);
            Check(results.Children[^1].IsFocused && historyScroll.Offset.Y > 0 &&
                results.Children[^1].TranslatePoint(default, historyScroll) is { } end &&
                end.Y + results.Children[^1].Bounds.Height <= historyScroll.Viewport.Height + 1,
                "End reveals the final saved connection without applying it.");
            SearchKey(Key.Home, PhysicalKey.Home);
            Check(results.Children[0].IsFocused && historyScroll.Offset.Y <= 1 &&
                vm.SelectedProfile == second && vm.Password == "", "Home restores the first result without replacing the draft.");
            SearchKey(Key.Up, PhysicalKey.ArrowUp);
            search.Text = "preview";
            Dispatcher.UIThread.RunJobs();
            SearchKey(Key.Home, PhysicalKey.Home);
            Check(search.IsFocused && search.CaretIndex == 0, "Home inside the query still moves the caret.");
            window.UpdateLayout();
            Check(clearSearch.IsEffectivelyVisible && clearSearch.Bounds.Width >= 30 &&
                Avalonia.Automation.AutomationProperties.GetName(clearSearch) == vm.ClearProfileSearchText &&
                clearSearch.TranslatePoint(new Point(clearSearch.Bounds.Width, 0), search) is { } corner &&
                corner.X <= search.Bounds.Width && clearSearch.Focus(NavigationMethod.Tab),
                "The named clear button fits inside narrow saved history search.");
            SearchKey(Key.Enter, PhysicalKey.Enter);
            Check(search.IsFocused && string.IsNullOrEmpty(search.Text) && !clearSearch.IsVisible &&
                results.Children.Count == 5 && find.Flyout!.IsOpen && vm.SelectedProfile == second && vm.Password == "",
                "Clearing restores all connections without applying a record or dismissing search.");
            search.Text = "not-found-7842";
            Dispatcher.UIThread.RunJobs();
            var popupHost = TopLevel.GetTopLevel(clearSearch)!;
            popupHost.UpdateLayout();
            var clearPoint = clearSearch.TranslatePoint(new Point(clearSearch.Bounds.Width / 2, clearSearch.Bounds.Height / 2), popupHost)!.Value;
            popupHost.MouseDown(clearPoint, MouseButton.Left);
            popupHost.MouseUp(clearPoint, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Check(find.Flyout!.IsOpen && search.IsFocused && results.Children.Count == 5 && !clearSearch.IsVisible &&
                vm.SelectedProfile == second, "Pointer clear restores the catalog without dismissing the popup.");
            search.Text = "test-only-value";
            Dispatcher.UIThread.RunJobs();
            Check(results.Children.Count == 0 && view.FindControl<TextBlock>("ProfileSearchEmpty")!.IsEffectivelyVisible,
                "Passwords are excluded from saved connection search.");
            SearchKey(Key.Enter, PhysicalKey.Enter);
            Check(search.IsFocused && search.SelectedText == "test-only-value" && vm.SelectedProfile == second,
                "An empty result selects the failed query without applying an account.");
            window.KeyTextInput("ｐｒｅｖｉｅｗ　ＯＰＥＲ");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var panel = search.GetVisualAncestors().OfType<FlyoutPresenter>().Single();
            using (var shot = new Avalonia.Media.Imaging.RenderTargetBitmap(PixelSize.FromSize(panel.Bounds.Size, 1)))
            {
                shot.Render(panel);
                shot.Save(Path.Combine(directory, "saved-search-320.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            SearchKey(Key.Down, PhysicalKey.ArrowDown);
            Check(results.Children.Count == 1 && results.Children[0].IsFocused && vm.SelectedProfile == second && vm.Password == "",
                "Browsing cross-field matches keeps the original login draft.");
            var result = (Button)results.Children[0];
            var lines = ((StackPanel)result.Content!).Children.OfType<TextBlock>().ToArray();
            Check(lines.Length == 2 && lines[0].Text == first.Identifier && lines[1].Text == server &&
                lines[1].TextLayout.TextLines.Count > 1 && lines[1].TextLayout.TextLines.All(line => !line.HasCollapsed) &&
                lines[1].Bounds.Width <= result.Bounds.Width && Equals(ToolTip.GetTip(result), first.PickerLabel),
                "Long saved endpoints wrap below the account and expose the complete port.");
            foreach (var modifier in new[] { RawInputModifiers.Control, RawInputModifiers.Meta })
            {
                SearchKey(Key.F, PhysicalKey.F, modifier);
                Check(search.IsFocused && search.SelectedText == search.Text && vm.SelectedProfile == second &&
                    vm.Password == "", "Find reselects the query without applying a saved connection.");
                SearchKey(Key.Down, PhysicalKey.ArrowDown);
            }
            SearchKey(Key.Escape, PhysicalKey.Escape);
            Check(!find.Flyout!.IsOpen && vm.SelectedProfile == second && vm.Password == "" && find.IsFocused,
                "Cancelling a search preserves the login and returns focus.");
            SearchKey(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            search.Text = "operator";
            Dispatcher.UIThread.RunJobs();
            SearchKey(Key.Down, PhysicalKey.ArrowDown);
            SearchKey(Key.Enter, PhysicalKey.Enter);
            Check(!find.Flyout.IsOpen && vm.SelectedProfile == first && vm.Identifier == "operator" && !vm.IsConnecting,
                "Selecting a result fills the login without connecting.");
            picker.SelectedItem = second;
            var addressDraft = view.FindControl<TextBox>("ServerAddressInput")!;
            addressDraft.Focus();
            addressDraft.Text = "draft.invalid:5000";
            var beforeSearch = probe.Count;
            SearchKey(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            Check(search.IsFocused && probe.Count == beforeSearch && vm.ServerUrl == "draft.invalid:5000",
                "Opening profile search does not probe or replace a draft server.");
            void HoldEnter()
            {
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
            }
            HoldEnter();
            Check(find.Flyout.IsOpen && results.Children[0].IsFocused && !vm.IsConnecting &&
                vm.ServerUrl == "draft.invalid:5000", "Held Enter only focuses the first connection.");
            SearchKey(Key.Escape, PhysicalKey.Escape);
            Check(vm.ServerUrl == "draft.invalid:5000" && probe.Count == beforeSearch, "Esc kept the address draft.");
            picker.SelectedItem = second;
            vm.UseSshLogin = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Check(!find.IsEffectivelyVisible && !picker.IsEffectivelyVisible, "SSH excludes direct login history.");
            foreach (var name in new[] { "alice", "bob", "charlie", "delta", "echo" })
                vm.SavedSshHosts.Add(new SavedSshLoginProfile("team.invalid", 2222, name, DateTimeOffset.UtcNow));
            vm.ServerUrl = "draft.invalid:22";
            vm.Identifier = "draft";
            vm.Password = "draft-only";
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var sshPicker = view.FindControl<ComboBox>("SshAddress")!;
            Check(sshPicker.IsEffectivelyVisible && find.IsEffectivelyVisible && sshPicker.Bounds.Width >= 120,
                "Compact SSH history leaves room to enter a host.");
            find.Focus();
            SearchKey(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            search.Text = "ＥＣＨＯ　team 2222";
            HoldEnter();
            Check(results.Children.Count == 1 && results.Children[0].IsFocused &&
                Equals(ToolTip.GetTip(results.Children[0]), "echo@team.invalid:2222") &&
                vm.Identifier == "draft" && vm.ServerUrl == "draft.invalid:22" && vm.Password == "draft-only",
                "Searching SSH hosts preserves the draft until explicit selection.");
            var sshLines = ((StackPanel)((Button)results.Children[0]).Content!).Children.OfType<TextBlock>();
            Check(sshLines.Select(line => line.Text).SequenceEqual(["echo", "team.invalid:2222"]),
                "SSH results separate the account from the host and port.");
            SearchKey(Key.Enter, PhysicalKey.Enter);
            Check(vm.ServerUrl == "team.invalid:2222" && vm.Identifier == "echo",
                $"SSH result uses requested endpoint and user (address={vm.ServerUrl}, user={vm.Identifier}).");
            Check(vm.SelectedSshHost == vm.SavedSshHosts.Last(), $"SSH selection follows the chosen user ({vm.SelectedSshHost?.UserName}).");
            Check(vm.Password.Length == 0 && !vm.IsConnecting && !find.Flyout.IsOpen,
                "SSH selection discards the draft password without connecting.");
            vm.Identifier = "manual-user";
            find.Focus();
            SearchKey(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            search.Text = "echo";
            Dispatcher.UIThread.RunJobs();
            SearchKey(Key.Down, PhysicalKey.ArrowDown);
            SearchKey(Key.Enter, PhysicalKey.Enter);
            Check(vm.Identifier == "echo", "Reselecting a saved SSH user restores the edited account.");
            find.Focus();
            SearchKey(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            vm.UseSshLogin = false;
            Dispatcher.UIThread.RunJobs();
            Check(!find.Flyout.IsOpen && results.Children.Count == 0, "Changing login mode dismisses SSH search.");
            vm.UseSshLogin = true;
            Dispatcher.UIThread.RunJobs();
            Check(vm.SelectedSshHost == vm.SavedSshHosts.Last() && vm.Identifier == "echo" &&
                ReferenceEquals(sshPicker.SelectedItem, vm.SelectedSshHost), "Returning to SSH preserves the exact account on a shared host.");
            vm.UseSshLogin = false;
            window.Height = 400;
            var error = view.FindControl<SelectableTextBlock>("LoginError")!;
            var mark = view.FindControl<PathIcon>("ErrorMark")!;
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                localization.SetLanguage(culture);
                vm.ErrorMessage = localization.Get("login.error.connection_refused", "");
                vm.HasError = true;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Check(!string.IsNullOrEmpty(error.Text) && !error.Text.Contains("localhost") && !error.Text.Contains("](") &&
                    mark.IsEffectivelyVisible && mark.Bounds.Width > 0 && error.Foreground != null &&
                    Equals(error.Foreground, mark.Foreground) &&
                    Avalonia.Automation.AutomationProperties.GetLiveSetting(error) == Avalonia.Automation.AutomationLiveSetting.Assertive,
                    $"{culture} refused connections show actionable feedback with a persistent error icon.");
                window.CaptureRenderedFrame()?.Save(Path.Combine(directory, $"refused-{culture}-320.png"));
            }
            vm.ErrorMessage = new string('X', 800);
            vm.HasError = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Save(Path.Combine(directory, "error-320.png"));
            var feedback = view.FindControl<ScrollViewer>("Feedback")!;
            Check(feedback.Extent.Height > feedback.Viewport.Height && view.FindControl<Button>("ConnectButton")!.Bounds.Height >= 32,
                "Long login errors scroll without displacing the connect action.");
        }
        finally { window.Close(); vm.CancelWindowOperations(); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
}

public class LoginHistorySession : SettingsWindowSession
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) =>
        method?.Name switch
        {
            nameof(IAuthSession.GetSavedProfilesAsync) => Task.FromResult<IReadOnlyList<SavedLoginProfile>>([]),
            nameof(IAuthSession.AcceptOwnerDevicePairingAsync) => throw new InvalidOperationException("Pairing rejected"),
            _ => base.Invoke(method, args)
        };
}
