using RelaxKonOS.App.Settings.Views;
using RelaxKonOS.AppSDK;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Apps.Settings.ViewModels;
using RelaxKonOS.Client.Apps.Settings.Views;
using RelaxKonOS.Client.Apps.Settings.Views.Pages;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.Diagnostics;
using RelaxKonOS.Client.Services.HostSettings;
using RelaxKonOS.Protocol.Settings;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Settings.Contracts;
using RelaxKonOS.Protocol.Browser;
using AppInfo = RelaxKonOS.Core.Applications.ApplicationInfo;
using CoreAppId = RelaxKonOS.Core.Applications.AppId;
using AppContext = System.AppContext;

internal static class SettingsInteractionChecks
{
    private static void CheckAliasDialog(string culture)
    {
        var config = new AliasConfigurationDto(Guid.NewGuid(), "demo", "before", true, 9, null, null, true, null);
        object? result = null;
        var calls = 0;
        void Close(object? request) { calls++; result = request; }
        var editor = new AliasOperationDialogViewModel("rename", config, Close);
        var view = new AliasOperationDialogView { DataContext = editor };
        var window = new Window { Content = view, Width = 320, Height = 360 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        bool ErrorVisible() => view.FindControl<ScrollViewer>("ErrorPanel")!.IsEffectivelyVisible;
        Check(!ErrorVisible(), "No alias validation space is reserved before submission.");
        void Reject(string field)
        {
            editor.SubmitCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Check(calls == 0 && ErrorVisible() && editor.Error.Length > 0 && !editor.Error.StartsWith("settings.") &&
                view.FindControl<TextBox>(field + "Input")!.IsFocused, $"{culture} {field} validation failed: {editor.Error}");
        }
        Reject("Alias");
        editor.Alias = "a b";
        Reject("Alias");
        editor.Alias = "after";
        editor.CurrentPassword = "test";
        editor.UseSystemPassword = true;
        Check(editor.CurrentPassword.Length == 0 && editor.Alias == "after", "Switching proof retained the previous password.");
        Reject("CurrentPassword");
        editor.CurrentPassword = "test";
        editor.SubmitCommand.Execute(null);
        Check(calls == 1 && result is RenameAliasRequest { Alias: "after", ExpectedRevision: 9, Reauthentication.Method: "system" }
            && editor.CurrentPassword.Length == 0, "Rename lost its proof or retained the password.");
        window.Close();
        calls = 0;
        editor = new AliasOperationDialogViewModel("create", config with { Alias = null }, Close) { Alias = "new.name" };
        view = new AliasOperationDialogView { DataContext = editor };
        window = new Window { Content = view, Width = 320, Height = 360 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Reject("NewPassword");
        var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings");
        Directory.CreateDirectory(output);
        using (var image = new RenderTargetBitmap(new PixelSize(320, 360)))
        {
            image.Render(window);
            image.Save(Path.Combine(output, $"alias-{culture}.png"), PngBitmapEncoderOptions.Default);
        }
        editor.NewPassword = "sample input";
        Check(editor.Error == "", "Editing the rejected field left a stale error.");
        Reject("Confirmation");
        editor.NewPassword = "updated sample";
        Dispatcher.UIThread.RunJobs();
        Check(editor.Error == "" && !ErrorVisible(), "Changing either password clears the stale mismatch.");
        Reject("Confirmation");
        editor.Confirmation = editor.NewPassword;
        Reject("CurrentPassword");
        view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Check(calls == 1 && result is null && editor.NewPassword == "" && editor.Confirmation == "", "Escape retained credentials.");
        window.Close();
        var disable = new AliasOperationDialogViewModel("toggle", config, Close);
        var enable = new AliasOperationDialogViewModel("toggle", config with { SystemLoginEnabled = false }, Close);
        Check(enable.ActionLabel != disable.ActionLabel && enable.CurrentPasswordLabel != disable.CurrentPasswordLabel &&
            !enable.Explanation.StartsWith("settings.") && !disable.Explanation.StartsWith("settings."), "Login actions are ambiguous.");
    }

    private static void CheckClearDialog(string culture, LocalizationService localization)
    {
        RelaxKonOS.Settings.Contracts.AppDataClearSelection? local = null;
        var restricted = new AppDataClearDialogViewModel("Local", false, key => localization.Get(key, key), result => local = result);
        var restrictedView = new AppDataClearDialogView { DataContext = restricted };
        var localWindow = new Window { Content = restrictedView, Width = 320, Height = 300 };
        localWindow.Show();
        Dispatcher.UIThread.RunJobs();
        Check(!restrictedView.FindControl<CheckBox>("ClearServerDataOption")!.IsEnabled, "Unavailable server option was enabled.");
        restricted.ClearServerData = true;
        restricted.ClearCommand.Execute(null);
        Check(local is { ClearServerData: false }, "Local-only dialog submitted a server clear.");
        localWindow.Close();
        foreach (var mode in new[] { -1, 0, 1, 2, 3 })
        {
            var calls = 0;
            RelaxKonOS.Settings.Contracts.AppDataClearSelection? result = null;
            var editor = new AppDataClearDialogViewModel(string.Format(localization.Get("settings.apps.clear_data_title", "{0}"), "Workspace Manager"),
                true, key => localization.Get(key, key), value => { result = value; calls++; });
            var view = new AppDataClearDialogView { DataContext = editor };
            var window = new Window { Content = view, Width = 320, Height = 300 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var cancel = view.FindControl<Button>("CancelButton")!;
            var scroll = view.FindControl<ScrollViewer>("Options")!;
            Check(cancel.IsFocused && !editor.ClearPermissionDecisions && !editor.ClearServerData,
                "Clear data must start with cancel focused and optional choices off.");
            view.FindControl<CheckBox>("ClearPermissionDecisionsOption")!.IsChecked = (mode & 1) != 0;
            view.FindControl<CheckBox>("ClearServerDataOption")!.IsChecked = (mode & 2) != 0;
            scroll.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            Check(cancel.TranslatePoint(default, window)!.Value.Y + cancel.Bounds.Height <= 300 &&
                scroll.Extent.Width <= scroll.Viewport.Width + 1, "Clear options overflow the dialog.");
            if (mode < 0)
            {
                using var image = new RenderTargetBitmap(new PixelSize(320, 300));
                image.Render(window);
                image.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings", $"clear-{culture}.png"), PngBitmapEncoderOptions.Default);
                view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Check(calls == 1 && result is null, "Escape confirmed clear data.");
            }
            else
            {
                editor.ClearCommand.Execute(null);
                Check(calls == 1 && result == new RelaxKonOS.Settings.Contracts.AppDataClearSelection((mode & 1) != 0, (mode & 2) != 0),
                    "Clear data changed the selection.");
            }
            window.Close();
        }
    }

    private static void CheckPermissionEditor(string culture, LocalizationService localization)
    {
        var writes = new List<AppPermissionStatus>();
        var results = new List<bool>();
        using var editor = new AppPermissionEditor("demo.app", () => "Workspace Manager", localization,
            key => localization.Get(key, key), [new SettingsPermissionGroup(() => "Files", [
                new SettingsPermissionChoice("read", AppPermissionStatus.Denied, () => "Read selected files",
                    () => "Read documents in the selected workspace.", writes.Add),
                new SettingsPermissionChoice("workspace.write", AppPermissionStatus.Undecided, () => "Save documents",
                    () => "Write to the selected workspace.", writes.Add)])], results.Add);
        var view = new AppPermissionDialogView { DataContext = editor };
        var window = new Window { Content = view, Width = 320, Height = 360 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var choices = view.GetVisualDescendants().OfType<ComboBox>().ToArray();
        Check(choices.Length == 2 && choices[0].SelectedIndex == 2 && choices[1].SelectedIndex == 0 &&
            !editor.SaveCommand.CanExecute(null), "Denied and undecided permissions must display distinct choices.");
        choices[0].SelectedIndex = 1;
        Check(editor.SaveCommand.CanExecute(null) && writes.Count == 0, "Permission draft saved early.");
        var search = view.FindControl<TextBox>("PermissionSearch")!;
        var reveal = view.FindControl<Button>("ShowAllPermissions")!;
        search.Focus();
        search.Text = " WORKSPACE.WRITE "; Dispatcher.UIThread.RunJobs();
        Check(!choices[0].IsEffectivelyVisible && choices[1].IsEffectivelyVisible && reveal.IsEffectivelyVisible &&
            editor.SaveCommand.CanExecute(null) && writes.Count == 0, "Filtering lost or concealed a permission draft.");
        var viewport = choices[1].GetVisualAncestors().OfType<Avalonia.Controls.Presenters.ScrollContentPresenter>().First();
        var top = choices[1].TranslatePoint(default, viewport)!.Value.Y;
        Check(top >= 0 && top + choices[1].Bounds.Height <= viewport.Bounds.Height + 1,
            $"Filtered permission selector is clipped for {culture}: {top} + {choices[1].Bounds.Height} in {viewport.Bounds.Height}.");
        using (var filtered = new RenderTargetBitmap(new PixelSize(320, 360)))
        {
            filtered.Render(window);
            filtered.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings", $"permission-filter-{culture}.png"), PngBitmapEncoderOptions.Default);
        }
        void PermissionKey(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
            Dispatcher.UIThread.RunJobs();
        }
        PermissionKey(Key.Enter, PhysicalKey.Enter);
        Check(choices[1].IsFocused && !choices[1].IsDropDownOpen && choices[1].SelectedIndex == 0,
            "Enter must reach the visible permission without changing or opening it.");
        choices[1].IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();
        PermissionKey(Key.Escape, PhysicalKey.Escape);
        Check(!choices[1].IsDropDownOpen && choices[1].IsFocused && editor.HasQuery,
            "Escape must close the open choice before leaving the row.");
        PermissionKey(Key.Escape, PhysicalKey.Escape);
        Check(search.IsFocused && search.SelectedText == " WORKSPACE.WRITE " && choices[1].SelectedIndex == 0,
            "Escape must return to the intact query.");
        search.Text = "missing"; Dispatcher.UIThread.RunJobs();
        PermissionKey(Key.Enter, PhysicalKey.Enter);
        Check(search.IsFocused && results.Count == 0 && writes.Count == 0, "Empty search triggered an action.");
        Check(editor.NoMatches && reveal.IsEffectivelyVisible && !choices.Any(choice => choice.IsEffectivelyVisible),
            "Empty permission results lost the hidden-change action.");
        reveal.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
        Check(search.IsFocused && !editor.HasQuery && choices.All(choice => choice.IsEffectivelyVisible) &&
            !reveal.IsEffectivelyVisible && choices[0].SelectedIndex == 1, "Showing all permissions lost the pending choice.");
        search.Text = "selected workspace"; Dispatcher.UIThread.RunJobs();
        Check(choices.All(choice => choice.IsEffectivelyVisible), "Permission descriptions are not searchable.");
        search.Text = "save documents"; Dispatcher.UIThread.RunJobs();
        Check(!choices[0].IsEffectivelyVisible && choices[1].IsEffectivelyVisible, "Permission name search failed.");
        search.Text = "Files"; Dispatcher.UIThread.RunJobs();
        Check(choices.All(choice => choice.IsEffectivelyVisible), "Category search must include every group member.");
        PermissionKey(Key.Up, PhysicalKey.ArrowUp);
        Check(choices[1].IsFocused, "Up should reach the last matching permission.");
        PermissionKey(Key.Escape, PhysicalKey.Escape);
        PermissionKey(Key.Down, PhysicalKey.ArrowDown);
        Check(choices[0].IsFocused && choices[0].SelectedIndex == 1, "Down should reach the first draft unchanged.");
        PermissionKey(Key.Escape, PhysicalKey.Escape);
        search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();
        Check(!editor.HasQuery && search.IsFocused && writes.Count == 0 && results.Count == 0,
            "Clearing the filter must not commit or cancel permission changes.");
        editor.PermissionGroups[0].RefreshLocalizedText();
        Dispatcher.UIThread.RunJobs();
        Check(choices[0].SelectedIndex == 1 && choices[1].SelectedIndex == 0, "Refreshing permission labels lost a draft.");
        choices[0].SelectedIndex = 2;
        Check(!editor.SaveCommand.CanExecute(null), "Reverting the permission draft did not disable save.");
        choices[0].SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        using var image = new RenderTargetBitmap(new PixelSize(320, 360));
        image.Render(window);
        image.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings", $"permission-{culture}.png"), PngBitmapEncoderOptions.Default);
        editor.SaveCommand.Execute(null);
        editor.SaveCommand.Execute(null);
        Check(writes.SequenceEqual([AppPermissionStatus.Undecided]) && results.SequenceEqual([true]),
            "Resetting one permission must write only that decision once.");
        window.Close();
    }

    private static void CheckPermissionPrompt(string culture, LocalizationService localization)
    {
        var app = new RelaxKonOS.Core.Applications.ApplicationInfo(new("demo.workspace"), "Workspace Manager");
        var permission = RelaxKonOS.Core.Applications.AppPermissions.Find("server.files.read")!;
        foreach (var action in new[] { "Escape", "Later", "Allow", "Deny", "Close" })
        {
            var decisions = new List<AppPermissionStatus?>();
            using var prompt = new AppPermissionRequestDialogViewModel(app, permission, localization, decisions.Add);
            var view = new AppPermissionRequestDialogView { DataContext = prompt };
            var window = new Window { Content = view, Width = 320, Height = 260 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Check(view.FindControl<Button>("LaterButton")!.IsFocused && prompt.AppId == "demo.workspace",
                "A permission prompt must identify its caller and focus the non-persistent action.");
            foreach (var button in view.GetVisualDescendants().OfType<Button>().Where(button => button.Name is "LaterButton" or "AllowButton" or "DenyButton"))
            {
                var pos = button.TranslatePoint(default, window)!.Value;
                Check(pos.X >= 0 && pos.X + button.Bounds.Width <= 320 && pos.Y + button.Bounds.Height <= 260,
                    $"{culture} permission action out of bounds.");
            }
            if (action == "Escape")
            {
                using var image = new RenderTargetBitmap(new PixelSize(320, 260));
                image.Render(window);
                image.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings", $"request-{culture}.png"), PngBitmapEncoderOptions.Default);
                view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            }
            else if (action == "Close") prompt.Dispose();
            else view.FindControl<Button>(action + "Button")!.Command!.Execute(null);
            prompt.AllowCommand.Execute(null);
            AppPermissionStatus? expected = action switch
            {
                "Allow" => AppPermissionStatus.Granted,
                "Deny" => AppPermissionStatus.Denied,
                _ => null
            };
            Check(action == "Close" ? decisions.Count == 0 : decisions.SequenceEqual([expected]),
                $"Unexpected permission decision for {action}.");
            window.Close();
        }
    }

    private static void CheckLegalText(string culture, LocalizationService localization)
    {
        var closed = false;
        var text = "License A\n" + string.Concat(Enumerable.Repeat("Document content with a long paragraph that wraps only in compact mode.\n", 50)) + "LICENSE B";
        var view = new SettingsPackagePresentation().CreateLegalText("Notices", text,
            key => localization.Get(key, key), () => closed = true);
        var window = new Window { Content = view, Width = 320, Height = 300 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var query = view.FindControl<TextBox>("Query")!;
        var document = view.FindControl<TextBox>("Document")!;
        void Press(Key key, KeyModifiers modifiers = KeyModifiers.None)
        {
            view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });
            Dispatcher.UIThread.RunJobs();
        }
        Press(Key.F, KeyModifiers.Control);
        Check(query.IsFocused, "Ctrl+F did not focus legal search.");
        var scroll = document.GetVisualDescendants().OfType<ScrollViewer>().Single();
        scroll.Offset = new Vector(0, 235);
        Dispatcher.UIThread.RunJobs();
        var reading = scroll.Offset.Y;
        query.Text = "license";
        Dispatcher.UIThread.RunJobs();
        var clear = view.FindControl<Button>("ClearQuery")!;
        foreach (var action in new[] { clear, view.FindControl<Button>("Previous")!, view.FindControl<Button>("Next")! })
        {
            var mark = (Avalonia.Controls.Shapes.Path)action.Content!;
            Check(mark.Data != null && mark.Stroke != null && mark.Bounds.Width == 16 &&
                mark.TranslatePoint(new Point(8, 8), action) is { } center &&
                Math.Abs(center.X - action.Bounds.Width / 2) <= 1 && Math.Abs(center.Y - action.Bounds.Height / 2) <= 1 &&
                !string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetName(action)),
                $"Missing, unnamed or off-center legal search icon: {action.Name}.");
        }
        Check(reading > 0 && clear.IsEffectivelyVisible && query.Bounds.Width >= 120 && scroll.Offset.Y < reading,
            "Legal search must reveal its first match and keep clear accessible.");
        clear.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(!clear.IsVisible && query.IsFocused && Math.Abs(scroll.Offset.Y - reading) < 1,
            $"Clearing legal search lost reading position: {scroll.Offset.Y} vs {reading}.");
        query.Text = "license";
        Dispatcher.UIThread.RunJobs();
        Check(document.IsReadOnly && document.SelectedText == "License", "Legal search missed the first occurrence.");
        Press(Key.Enter, KeyModifiers.Shift);
        Check(document.SelectedText == "LICENSE" && view.FindControl<TextBlock>("Result")!.Text == "2 / 2",
            "Backward legal search did not wrap.");
        using var image = new RenderTargetBitmap(new PixelSize(320, 300));
        image.Render(window);
        image.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings", $"legal-{culture}.png"), PngBitmapEncoderOptions.Default);
        Check(document.GetVisualDescendants().OfType<ScrollViewer>().Single().Offset.Y > 0,
            "Legal search did not scroll to the last result.");
        Press(Key.F3);
        Check(document.SelectedText == "License", "F3 did not wrap to the first match.");
        query.Text = "absent";
        Dispatcher.UIThread.RunJobs();
        Check(!view.FindControl<Button>("Next")!.IsEnabled && string.IsNullOrEmpty(document.SelectedText),
            "A missing term retained an old selection.");
        Press(Key.Escape);
        Check(!closed && string.IsNullOrEmpty(query.Text) && Math.Abs(scroll.Offset.Y - reading) < 1, "Escape must restore reading position first.");
        var presenter = document.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().Single();
        var anchor = presenter.TextLayout.HitTestPoint(new Point(0, reading)).TextPosition;
        var inset = reading - presenter.TextLayout.HitTestTextPosition(anchor).Y;
        query.Text = "Ｌｉｃｅｎｓｅ　Ｂ";
        Dispatcher.UIThread.RunJobs();
        Check(query.Text == "Ｌｉｃｅｎｓｅ　Ｂ" && document.SelectedText == "LICENSE B",
            "Full-width input must select the exact original legal text.");
        query.Text = "LICENSE B";
        Dispatcher.UIThread.RunJobs();
        window.Width = 760;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var expected = presenter.TextLayout.HitTestTextPosition(anchor).Y + inset;
        Press(Key.Escape);
        Check(expected < reading && Math.Abs(scroll.Offset.Y - expected) < 1,
            $"Wider legal view lost the reading line: {scroll.Offset.Y} vs {expected}, original {reading}.");
        Press(Key.Escape);
        Check(closed && document.Text == text, "Closing the legal view changed the document.");
        window.Close();
    }

    private static void CheckAbout(string culture, LocalizationService localization)
    {
        var model = new AboutPageContent(key => localization.Get(key, key));
        var view = new AboutPageView { DataContext = model };
        var scroll = new ScrollViewer { Content = view, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var window = new Window { Width = 320, Height = 480, Content = scroll };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var feedback = view.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.DataContext is AboutLink && AutomationProperties.GetLiveSetting(t) == Avalonia.Automation.AutomationLiveSetting.Polite)
            .ToArray();
        Check(feedback.Length == model.Links.Count() && feedback.All(t => !t.IsEffectivelyVisible),
            "About links should reserve no space for missing feedback.");
        string? copied = null;
        Uri? opened = null;
        model.RequestCopyTextAsync = text => { copied = text; return Task.CompletedTask; };
        model.RequestOpenUriAsync = uri => { opened = uri; return Task.CompletedTask; };
        foreach (var link in model.Links)
        {
            link.CopyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(copied == link.Address && link.Status == localization.Get("settings.about_page.copied", ""),
                "Copy action did not report the correct link.");
            link.OpenCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(opened?.AbsoluteUri == link.Address && link.Status == "", "Open action targeted another link.");
        }
        model.RequestOpenUriAsync = _ => throw new InvalidOperationException();
        model.Links[0].OpenCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        model.RequestCopyTextAsync = _ => Task.FromException(new IOException());
        model.Links[1].CopyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
        Check(model.Links[0].Status == localization.Get("settings.about_page.open_failed", "") &&
            model.Links[1].Status == localization.Get("settings.about_page.copy_failed", "") &&
            model.Links[2].Status == "", "About link failures were not isolated.");
        Check(feedback.Count(t => t.IsEffectivelyVisible) == 2 &&
            feedback.All(t => t.IsEffectivelyVisible == (((AboutLink)t.DataContext!).Status.Length > 0)),
            "Only affected links display feedback after a failed action.");
        var buttons = view.GetVisualDescendants().OfType<Button>().Where(b => b.IsVisible).ToArray();
        Check(buttons.Length >= 8 && buttons.All(b => b.TranslatePoint(default, window)!.Value.X + b.Bounds.Width <= 320),
            $"{culture} About actions exceed the narrow viewport.");
        using var image = new RenderTargetBitmap(new PixelSize(320, 480));
        image.Render(window);
        image.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings", $"about-{culture}.png"), PngBitmapEncoderOptions.Default);
        window.Close();
    }

    private static void CheckAccessibility(ShellSettings settings, string culture)
    {
        var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings");
        var preferences = new DesktopDevicePreferences(Path.Combine(output, Guid.NewGuid().ToString("N") + ".json"));
        using var page = new AccessibilityPageViewModel(settings, preferences, new SettingsPackagePresentation());
        var view = new AccessibilityPageView { DataContext = page.Content };
        var scroll = new ScrollViewer { Content = view, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var scaled = new LayoutTransformControl { Child = scroll, LayoutTransform = new Avalonia.Media.ScaleTransform(2, 2) };
        var window = new Window { Width = 640, Height = 1200, Content = scaled };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        foreach (var id in new[] { "client.interfaceScale", "client.reducedMotion", "client.highContrast" })
        {
            var target = SettingsSearchTarget.Find(view, id)!;
            Check(target.Focus() && target.TranslatePoint(default, scroll)!.Value.X + target.Bounds.Width <= 320 &&
                !string.IsNullOrWhiteSpace(AutomationProperties.GetName(target)), $"Inaccessible control {id} in {culture}.");
        }
        using var image = new RenderTargetBitmap(new PixelSize(640, 1200));
        image.Render(window);
        image.Save(Path.Combine(output, $"accessibility-{culture}.png"), PngBitmapEncoderOptions.Default);
        window.Close();
    }

    public class PairingSession : SettingsWindowSession
    {
        public TaskCompletionSource<string> Payload = new();
        public string? RequestedAddress;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == "get_CurrentSession")
                return ((RelaxKonOS.Protocol.Workspace.SessionDto)base.Invoke(method, args)!) with { AuthenticationMethod = "owner-device-key" };
            if (method.Name == "CreateOwnerDevicePairingPayloadAsync")
            {
                RequestedAddress = (string)args![0]!;
                return Payload.Task;
            }
            return base.Invoke(method, args);
        }
    }

    private sealed class PairingAddresses : IOwnerDevicePairingEndpointStore
    {
        public TaskCompletionSource<string?> Pending = new();
        public Task<string?> GetAsync(string serviceId, CancellationToken ct = default) => Pending.Task;
        public Task SaveAsync(string serviceId, string endpoint, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static void CheckAccount(ShellSettings settings, string culture)
    {
        var session = DispatchProxy.Create<IAuthSession, PairingSession>();
        var stub = (PairingSession)session;
        stub.State = AuthSessionState.Authenticated;
        var addresses = new PairingAddresses();
        using var http = new HttpClient();
        using var model = new AccountSecurityPageViewModel(settings, new AccountSecurityClient(http, session), session, null!, addresses);
        model.Configuration = new AliasConfigurationDto(Guid.NewGuid(), new string('x', 55), new string('a', 32), true, 3, null, null, true, null);
        var view = new AccountSecurityPageView { DataContext = model };
        var scroll = new ScrollViewer { Content = view, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var window = new Window { Content = scroll, Width = 320, Height = 600 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var address = view.FindControl<TextBox>("PairingAddress")!;
        address.Text = "https://new.example";
        addresses.Pending.SetResult("https://old.example");
        Dispatcher.UIThread.RunJobs();
        Check(model.PairingServerUrl == "https://new.example" && model.Method == model.Labels("settings.account.method_device"),
            "Delayed saved address replaced manual input or device sign-in was not recognized.");
        static string Payload(DateTimeOffset expires) => Convert.ToBase64String(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new OwnerDevicePairingPayload(1, "https://new.example", "offline-test", expires),
            RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default));
        stub.Payload.SetResult(Payload(DateTimeOffset.UtcNow.AddMinutes(-1)));
        model.CreateOwnerDevicePairingCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
        Check(!model.HasPairingQrCode && model.PairingCode == "", "Expired pairing payload was displayed.");
        stub.Payload = new();
        stub.Payload.SetResult(Payload(DateTimeOffset.UtcNow.AddMinutes(10)));
        var generate = model.CreateOwnerDevicePairingCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Check(generate.IsCompletedSuccessfully && model.HasPairingQrCode && stub.RequestedAddress == address.Text,
            "The pairing request did not use the current address.");
        scroll.ScrollToEnd();
        Dispatcher.UIThread.RunJobs();
        var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings");
        using var image = new RenderTargetBitmap(new PixelSize(320, 600));
        image.Render(window);
        image.Save(Path.Combine(output, $"account-{culture}.png"), PngBitmapEncoderOptions.Default);
        address.Text = "https://next.example";
        Dispatcher.UIThread.RunJobs();
        Check(!model.HasPairingQrCode && model.PairingCode == "", "Editing the address retained an obsolete code.");
        stub.Payload = new();
        var pending = model.CreateOwnerDevicePairingCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Check(model.Busy && !address.IsEnabled, "Pairing did not lock address edits.");
        stub.Logout();
        Dispatcher.UIThread.RunJobs();
        stub.Payload.SetResult("obsolete payload");
        Dispatcher.UIThread.RunJobs();
        Check(pending.IsCompletedSuccessfully && !model.HasPairingQrCode && model.PairingCode == "" &&
            model.PairingServerUrl == "" && !model.Busy && model.Configuration is null, "A delayed code survived sign-out.");
        window.Close();
    }

    private sealed class AppSource : ISettingsInstalledAppsSource
    {
        public IReadOnlyList<AppInfo> Registered { get; } = [
            new(new("relaxkonos.browser"), "Browser", RequestedPermissions: ["server.files.read"]),
            new(new("example.documents"), "Documents")];
        public event EventHandler? RegistryChanged { add { } remove { } }
        public bool Launch(CoreAppId id) => true;
        public bool CanUninstall(CoreAppId id) => false;
        public Task<bool> UninstallAsync(CoreAppId id) => throw new NotSupportedException();
        public BrowserSettingsDto Data = BrowserSettingsDto.Default;
        public bool FailRead = true;
        public int Writes;
        public TaskCompletionSource<BrowserSettingsDto>? Pending;
        public Task<BrowserSettingsDto> GetBrowserSettingsAsync() =>
            FailRead ? Task.FromException<BrowserSettingsDto>(new IOException("offline")) : Task.FromResult(Data);
        public Task<BrowserSettingsDto> SaveBrowserSettingsAsync(BrowserSettingsDto settings)
        {
            Writes++;
            return Pending?.Task ?? Task.FromResult(Data = settings);
        }
    }

    private static void CheckInstalledApps(LocalizationService labels, string culture)
    {
        var source = new AppSource();
        using var editor = new SettingsPackagePresentation().CreateInstalledApps(source, labels, labels.Get);
        editor.SelectApplication("relaxkonos.browser");
        var view = new AppsPageView { DataContext = editor };
        var scroll = new ScrollViewer { Content = view, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var window = new Window { Content = scroll, Width = 320, Height = 640 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Check(editor.BrowserRetryVisible && !editor.CanEditBrowserTarget && source.Writes == 0, "Failed load allowed editing.");
        source.FailRead = false;
        editor.RetryBrowserCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check(editor.CanEditBrowserTarget && editor.OpenBrowserLinksInBuiltInBrowser, "Retry failed to restore browser options.");
        source.Data = source.Data with { HomePage = "https://other.example/" };
        source.Pending = new();
        var host = view.GetVisualDescendants().OfType<RadioButton>().Last();
        host.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Check(!editor.CanEditBrowserTarget && source.Writes == 1, "Browser change did not lock during save.");
        source.Pending.SetException(new IOException("offline"));
        Dispatcher.UIThread.RunJobs();
        Check(editor.OpenBrowserLinksOnHost && editor.BrowserRetryVisible && editor.BrowserSettingsStatus.Contains("offline"),
            "A failed save lost the browser selection or retry.");
        using var image = new RenderTargetBitmap(new PixelSize(320, 640));
        image.Render(window);
        image.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings", $"apps-{culture}.png"), PngBitmapEncoderOptions.Default);
        source.Pending = null;
        editor.RetryBrowserCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check(source.Writes == 2 && source.Data.LinkOpenTarget == BrowserLinkOpenTarget.HostBrowser &&
            source.Data.HomePage == "https://other.example/" && !editor.BrowserRetryVisible, "Retry overwrote the browser home page.");
        var clear = new TaskCompletionSource<SettingsAppDataClearResult?>();
        Func<bool>? stillSelected = null;
        editor.RequestClearDataAsync = (_, current) => { stillSelected = current; return clear.Task; };
        editor.ClearSelectedAppDataCommand.Execute(null);
        Check(editor.IsClearingData && stillSelected?.Invoke() == true, "Clear command failed to bind its selection.");
        editor.SelectApplication("example.documents");
        Check(stillSelected?.Invoke() == false, "Changing application did not invalidate clear approval.");
        clear.SetResult(new(false, false));
        Dispatcher.UIThread.RunJobs();
        Check(!editor.IsClearingData && !editor.HasActionStatus && !editor.HasBrowserSettingsStatus,
            "Late data removal result appeared on another app.");
        window.Close();
    }

    private static void CheckDaily(ShellSettings settings, string culture)
    {
        var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings");
        DesktopDevicePreferences Preferences() => new(Path.Combine(output, Guid.NewGuid().ToString("N") + ".json"));
        foreach (var ssh in new[] { false, true })
        {
            using var page = new DailySettingsPageViewModel(settings, Preferences(), new SettingsPackagePresentation(), ssh ? Preferences() : null);
            var view = new DailySettingsPageView { DataContext = page.Content };
            var scroll = new ScrollViewer { Content = view, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
            var window = new Window { Width = 320, Height = 720, Content = scroll };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Check(SettingsSearchTarget.Find(view, ssh ? "client.restoreTerminals" : "client.sshTerminal") is null,
                "Daily settings exposed another desktop's launch preference.");
            foreach (var id in new[] { "client.notifications", "client.doNotDisturb", ssh ? "client.sshTerminal" : "client.restoreTerminals", "client.connectionBar" })
            {
                var target = SettingsSearchTarget.Find(view, id)!;
                Check(target.Focus() && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(target)) &&
                    target.TranslatePoint(default, window)!.Value.X + target.Bounds.Width <= 320, $"Daily settings target {id} inaccessible.");
            }
            using var image = new RenderTargetBitmap(new PixelSize(320, 720));
            image.Render(window);
            image.Save(Path.Combine(output, $"daily-{culture}-{ssh}.png"), PngBitmapEncoderOptions.Default);
            var daily = (DailySettingsPageContent)page.Content;
            var master = SettingsSearchTarget.Find(view, "client.notifications")!;
            var quiet = SettingsSearchTarget.Find(view, "client.doNotDisturb")!;
            daily.DoNotDisturb = true;
            Dispatcher.UIThread.RunJobs();
            Check(AutomationProperties.GetHelpText(master) == daily.Labels("settings.device.notifications_paused"),
                "The active pause is explained on the master switch.");
            daily.NotificationsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            using (SettingsSearchTarget.HighlightAndFocus(quiet))
            {
                Dispatcher.UIThread.RunJobs();
                Check(master is ToggleSwitch { IsChecked: false } && quiet is ToggleSwitch { IsChecked: true },
                    "The switches preserve the paused preference while banners are disabled.");
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Thread.Sleep(250);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                using var disabled = new RenderTargetBitmap(new PixelSize(320, 720));
                disabled.Render(window);
                disabled.Save(Path.Combine(output, $"daily-muted-{culture}-{ssh}.png"), PngBitmapEncoderOptions.Default);
                Check(master.IsFocused && !quiet.IsEffectivelyEnabled && !daily.NotificationsEnabled && daily.DoNotDisturb &&
                    AutomationProperties.GetHelpText(quiet) == daily.Labels("settings.device.dnd_requires_notifications"),
                    "Disabled quiet mode leads to the master switch without changing either preference.");
            }
            daily.NotificationsEnabled = true;
            Dispatcher.UIThread.RunJobs();
            using (SettingsSearchTarget.HighlightAndFocus(quiet))
                Check(quiet.IsFocused && daily.DoNotDisturb, "Re-enabling banners restores direct quiet mode navigation.");
            window.Close();
        }
    }

    private static void CheckDefaultApps(LocalizationService labels, string culture)
    {
        var saves = 0;
        var model = new DefaultAppsPageContent(() => saves++, key => labels.Get(key, key));
        model.SetApplications([
            new("image", "Image viewer", [".png"], [], false),
            new("editor", "Text editor", [".txt"], [], true),
            new("browser", "Browser", [], ["https"], false)]);
        model.SetMappings([new(".png", "image")]);
        var view = new DefaultAppsPageView { DataContext = model };
        var window = new Window { Width = 320, Height = 560, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var input = view.FindControl<AutoCompleteBox>("TypeInput")!;
        var choice = view.FindControl<ComboBox>("Choice")!;
        void Type(string text)
        {
            input.Text = text;
            Dispatcher.UIThread.RunJobs();
        }
        Type(".PNG");
        Check(!model.ApplyCommand.CanExecute(null) && model.Hint.Length > 0 && model.CompatibleApps.Single().Id == "image",
            "Duplicate extension was accepted or offered incompatible handlers.");
        var existing = view.FindControl<Button>("EditExisting")!;
        Check(existing.IsEffectivelyVisible && !choice.IsVisible && existing.Focus(),
            "A duplicate offers direct editing instead of a disabled application picker.");
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        Dispatcher.UIThread.RunJobs();
        Check(choice.IsFocused && !existing.IsVisible && model.SelectedApp?.Id == "image" &&
            !model.ApplyCommand.CanExecute(null) && saves == 0, "Editing a duplicate loads its handler without saving.");
        model.CancelCommand.Execute(null);
        Type("https");
        Check(model.CompatibleApps.Single().Id == "browser", "Protocol accepted an undeclared handler.");
        Type("not supported");
        Check(!model.ApplyCommand.CanExecute(null) && model.Hint.Length > 0, "Invalid scheme reached save.");
        Type(".custom");
        choice.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        Check(model.SelectedApp?.Id == "editor" && saves == 0 && model.ApplyCommand.CanExecute(null),
            "Custom extension draft did not require a text-capable app.");
        model.ApplyCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check(saves == 1 && model.ToMappings().Count == 2 && model.AvailableSchemes.Contains(".custom"),
            "Adding a mapping did not save exactly once.");
        model.EditCommand.Execute(model.Mappings.Last());
        Dispatcher.UIThread.RunJobs();
        Check(!model.ApplyCommand.CanExecute(null) && model.SelectedApp?.Id == "editor", "Unchanged edit was enabled.");
        Type(".png");
        model.EditExistingCommand.Execute(null);
        Check(!existing.IsVisible && !model.ApplyCommand.CanExecute(null) && saves == 1,
            "A duplicate typed during an edit must not switch the draft to a different association.");
        Type(".other");
        model.CancelCommand.Execute(null);
        Check(saves == 1 && model.ToMappings().Last().Scheme == ".custom", "Cancel persisted an edit.");
        model.RequestResetCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        using var image = new RenderTargetBitmap(new PixelSize(320, 560));
        image.Render(window);
        image.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings", $"defaults-{culture}.png"), PngBitmapEncoderOptions.Default);
        model.CancelResetCommand.Execute(null);
        Check(model.HasMappings && saves == 1, "Cancel cleared defaults.");
        model.EditCommand.Execute(model.Mappings.Last());
        Type(".other");
        choice.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        model.ApplyCommand.Execute(null);
        Check(saves == 2 && model.ToMappings().Count == 2 && model.ToMappings().Last().Scheme == ".other",
            "Editing created a duplicate mapping or saved an intermediate draft.");
        model.RemoveCommand.Execute(model.Mappings.Last());
        Check(saves == 3 && model.ToMappings().Single().Scheme == ".png", "Remove changed another association.");
        model.RequestResetCommand.Execute(null);
        model.ResetMappingsCommand.Execute(null);
        Check(!model.HasMappings && saves == 4, "Confirmed reset did not clear mappings once.");
        model.SetMappings(Enumerable.Range(1, 64).Select(i => new RelaxKonOS.Protocol.Workspace.DefaultAppMappingDto($".test{i}", "editor")));
        Type(".test64");
        Check(existing.IsVisible && !model.ApplyCommand.CanExecute(null), "A full catalog still allows editing existing entries.");
        model.EditExistingCommand.Execute(null);
        Check(model.SelectedApp?.Id == "editor" && !model.CanEditExisting && saves == 4,
            "An existing handler at the limit loads without saving.");
        Console.WriteLine($"PASS: {culture} default association shortcut, edit collision and 64-entry limit.");
        window.Close();
    }

    private static void CheckDeveloper(ShellSettings settings, LocalizationService localization, string culture)
    {
        var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings");
        var path = Path.Combine(output, Guid.NewGuid().ToString("N") + ".json");
        var service = new DeveloperModeService(path);
        var session = DispatchProxy.Create<IAuthSession, SettingsWindowSession>();
        var auth = (SettingsWindowSession)session;
        auth.State = AuthSessionState.Authenticated;
        using var diagnostics = new NetworkDiagnosticsService(service, () => session);
        using var inspector = new NetworkInspectorWindowService(new RelaxKonOS.WindowManager.WindowManager(), diagnostics, localization);
        using var page = new DeveloperPageViewModel(settings, service, inspector, localization, session, null);
        var view = new DeveloperPageView { DataContext = page };
        var window = new Window { Width = 320, Height = 640, Content = new ScrollViewer
            { Content = view, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } };
        window.Show();
        void Pump() => Dispatcher.UIThread.RunJobs();
        Pump();
        try
        {
            var mode = page.DeveloperMode;
            var token = view.FindControl<TextBox>("Token")!;
            var reveal = view.FindControl<CheckBox>("Reveal")!;
            var toggle = (ToggleSwitch)SettingsSearchTarget.Find(view, "client.developer")!;
            Check(!mode.IsEnabled && !page.NetworkInspector.OpenCommand.CanExecute(null) && string.IsNullOrEmpty(token.Text),
                "Disabled mode exposed diagnostics or the pairing value.");
            toggle.IsChecked = true;
            Pump();
            Check(service.IsEnabled && page.NetworkInspector.CanOpen && string.IsNullOrEmpty(token.Text), "Mode toggle did not refresh availability.");
            reveal.IsChecked = true;
            Pump();
            Check(token.Text == service.PairingToken && token.IsReadOnly, "Reveal did not present the read-only token.");
            var before = service.PairingToken;
            mode.RegeneratePairingTokenCommand.Execute(null);
            Check(service.PairingToken == before, "Unconfirmed token replacement.");
            var request = view.FindControl<Button>("RequestToken")!;
            request.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
            Check(mode.ConfirmRegenerate && string.IsNullOrEmpty(token.Text) && view.FindControl<Button>("CancelToken")!.IsFocused,
                "Replacement prompt did not conceal the token and focus cancellation.");
            using var image = new RenderTargetBitmap(new PixelSize(320, 640));
            image.Render(window);
            image.Save(Path.Combine(output, $"developer-{culture}.png"), PngBitmapEncoderOptions.Default);
            view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Pump();
            Check(!mode.ConfirmRegenerate && service.PairingToken == before, "Escape changed the token.");
            request.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            mode.RegeneratePairingTokenCommand.Execute(null);
            Pump();
            Check(!mode.ShowToken && !mode.ConfirmRegenerate && new DeveloperModeService(path).PairingToken != before,
                "Confirmed replacement did not persist.");
            auth.Logout();
            Pump();
            Check(!page.NetworkInspector.OpenCommand.CanExecute(null) &&
                page.NetworkInspector.Status == localization.Get("settings.network_inspector.sign_in", ""), "Inspector remained ready after logout.");
            service.SetEnabled(false);
            Pump();
            Check(toggle.IsChecked == false && !mode.IsEnabled, "External changes did not update developer mode.");
            using var failed = new DeveloperModeViewModel(new DeveloperModeService(Path.Combine(path, "blocked.json")));
            failed.IsEnabled = true;
            Pump();
            Check(!failed.IsEnabled && failed.Status == localization.Get("settings.developer_mode.failed", ""),
                "Failed write changed the effective mode.");
        }
        finally { window.Close(); File.Delete(path); }
    }

    public class EnvironmentFixture : DispatchProxy
    {
        public bool Linux;
        public bool Current = true;
        public bool WrongScope;
        public string NativeValue = "example";
        public int UnexpectedOperations;
        public int Previews;
        public List<SettingsScope> Reads = [];
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == "CaptureConnection") return new HostSettingsConnection("demo", Guid.Empty, Guid.Empty);
            if (method.Name == "IsCurrent") return Current;
            if (method.Name == "PreviewAsync")
            {
                Previews++;
                var request = (EnvironmentPreviewRequest)args![1]!;
                return Task.FromResult(new SettingsPlan(Guid.NewGuid(), new("demo", request.Scope), request.ExpectedRevision,
                    DateTimeOffset.UtcNow.AddMinutes(1), [], RelaxKonOS.Protocol.Privileged.HostElevationCapability.HostEnvironmentChange,
                    "foreign-target", SettingsEffectiveState.NewProcess, "test"));
            }
            if (method.Name != "ReadAsync") { UnexpectedOperations++; throw new InvalidOperationException(method.Name); }
            var scope = (SettingsScope)args![1]!;
            Reads.Add(scope);
            if (WrongScope && (Linux || scope == SettingsScope.HostUser))
                scope = Linux ? SettingsScope.HostUser : SettingsScope.HostMachine;
            return Task.FromResult(new HostEnvironmentSnapshot(new("demo", scope), "1", DateTimeOffset.UtcNow,
                new(SettingsCapabilityState.Available), Linux ? SettingsEffectiveState.NewLogin : SettingsEffectiveState.NewProcess,
                Linux ? "linux-pam-environment" : "windows", Linux, Linux ? ":" : ";",
                [new("APP_HOME", NativeValue, null, EnvironmentValueKind.String, scope, false, false, []),
                 new("LANG", "test", null, EnvironmentValueKind.String, scope, false, false, [])]));
        }
    }

    private static void CheckEnvironment(ShellSettings settings, string culture)
    {
        foreach (var linux in new[] { false, true })
        {
            var service = DispatchProxy.Create<IHostEnvironmentService, EnvironmentFixture>();
            var fixture = (EnvironmentFixture)service;
            fixture.Linux = linux;
            var changeRequests = 0;
            using var page = new EnvironmentPageViewModel(settings, service, DispatchProxy.Create<IAuthSession, SettingsWindowSession>())
            {
                RequestAuthorizationAsync = (_, _, capability) =>
                {
                    if (capability != RelaxKonOS.Protocol.Privileged.HostElevationCapability.HostEnvironmentRead) changeRequests++;
                    return Task.FromResult(true);
                }
            };
            page.InitializeAsync().GetAwaiter().GetResult();
            fixture.NativeValue = "changed";
            fixture.Reads.Clear();
            page.LoadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(fixture.Reads.SequenceEqual(linux ? [SettingsScope.HostMachine] : new[] { SettingsScope.HostMachine, SettingsScope.HostUser }) &&
                (linux ? page.Variables : page.SystemVariables.Concat(page.UserVariables)).Where(v => v.Name == "APP_HOME")
                    .Count(v => v.RawValue == "changed") == (linux ? 1 : 2), "Refresh must update all native environment stores.");
            fixture.WrongScope = true;
            page.LoadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(!page.HasLoadedEnvironment && !page.CanEdit && page.Variables.Count + page.UserVariables.Count + page.SystemVariables.Count == 0 &&
                page.ProblemCode == "settings.environment.identity_mismatch", "A partial or foreign refresh must clear all environment scopes.");
            fixture.WrongScope = false;
            page.LoadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(page.CanEdit && changeRequests == 0 && fixture.Previews == 0 && fixture.UnexpectedOperations == 0,
                "Opening and refreshing must not ask for a change or create a plan.");
            var view = new EnvironmentPageView { DataContext = page };
            var window = new Window { Width = 360, Height = 520, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var filter = view.FindControl<TextBox>(linux ? "HostFilter" : "WindowsFilter")!;
            view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F, KeyModifiers = KeyModifiers.Control });
            Dispatcher.UIThread.RunJobs();
            Check(filter.IsFocused && !page.EditUserVariableCommand.CanExecute(null) && !page.DeleteVariableCommand.CanExecute(null),
                "Environment actions enabled without a selection or filter focus was lost.");
            var details = view.FindControl<TextBlock>("SelectedDetailsPanel")!;
            if (linux)
            {
                Check(!details.IsEffectivelyVisible, "No variable details before selection.");
                page.SelectedVariable = page.Variables.First();
                Dispatcher.UIThread.RunJobs();
                Check(details.IsEffectivelyVisible && details.Text == page.SelectedDetails, "Selection shows the current variable details.");
            }
            else
            {
                page.SelectedUserVariable = page.UserVariables.First();
                page.SelectedSystemVariable = page.SystemVariables.Last();
            }
            filter.Text = " lang ";
            Dispatcher.UIThread.RunJobs();
            Check(linux ? page.Variables.Count == 1 && !details.IsEffectivelyVisible && !page.EditVariableCommand.CanExecute(null) :
                page.UserVariables.Count == 1 && page.SystemVariables.Count == 1 && !page.EditUserVariableCommand.CanExecute(null) &&
                page.DeleteSystemVariableCommand.CanExecute(null), "Filtered environment retained a hidden target or lost a visible one.");
            using var image = new RenderTargetBitmap(new PixelSize(360, 520));
            image.Render(window);
            image.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings", $"env-{culture}-{linux}.png"), PngBitmapEncoderOptions.Default);
            filter.Text = "unmatched";
            Dispatcher.UIThread.RunJobs();
            Check(page.NoFilterMatches && !page.DeleteSystemVariableCommand.CanExecute(null), "Empty filter result retained a delete target.");
            var clearFilter = view.FindControl<Button>(linux ? "ClearHostFilter" : "ClearWindowsFilter")!;
            window.UpdateLayout();
            Check(clearFilter.IsEffectivelyVisible && clearFilter.Bounds.Width >= 32 &&
                clearFilter.TranslatePoint(default, window) is { } origin && origin.X + clearFilter.Bounds.Width <= window.Bounds.Width &&
                clearFilter.Focus(), "Clear filter must remain reachable on a narrow host environment page.");
            clearFilter.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Check(filter.IsFocused && !clearFilter.IsVisible && !page.NoFilterMatches && page.Filter.Length == 0 &&
                !page.DeleteSystemVariableCommand.CanExecute(null) && !page.DeleteVariableCommand.CanExecute(null),
                "Clearing the filter must not select a newly visible variable.");
            filter.Text = "unmatched";
            Dispatcher.UIThread.RunJobs();
            filter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Dispatcher.UIThread.RunJobs();
            Check(page.Filter.Length == 0 && filter.IsFocused && (linux ? page.Variables.Count : page.UserVariables.Count) == 2,
                "Escape failed to restore environment rows.");
            window.Close();
            page.RequestEnvironmentMutationAsync = (_, _) => Task.FromResult<EnvironmentMutation?>(
                new("APP_HOME", EnvironmentMutationKind.Set, "draft"));
            if (linux)
            {
                page.NewVariableCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Check(page.CanApply && !page.CanLoad, "A staged environment draft must prevent reloading.");
                page.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            }
            else page.NewSystemVariableCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(page.ProblemCode == "settings.environment.identity_mismatch" && fixture.Previews == 1 &&
                fixture.UnexpectedOperations == 0, "A plan for a different authorization target must never reach Apply.");
            page.RequestEnvironmentMutationAsync = (_, _) =>
            {
                fixture.Current = false;
                return Task.FromResult<EnvironmentMutation?>(new("APP_HOME", EnvironmentMutationKind.Set, "stale"));
            };
            if (linux) page.NewVariableCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            else page.NewSystemVariableCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(!page.HasLoadedEnvironment && !page.CanApply && fixture.Previews == 1 && fixture.UnexpectedOperations == 0,
                "An editor returning after disconnection must clear the old session and never stage or preview.");
        }
    }

    private static void CheckWallpaper(ShellSettings settings, LocalizationService labels, string culture)
    {
        var original = settings.WallpaperIndex;
        using var source = new RelaxKonOS.Client.Apps.Settings.DesktopPersonalizationSource(settings,
            new SettingsWindowShellCatalog(), new RelaxKonOS.Client.Services.Theming.SystemStyleRegistry(),
            _ => Task.FromResult(false));
        int saves = 0;
        using var editor = new SettingsPackagePresentation().CreatePersonalization(source, labels, labels.Get, () => saves++);
        var view = new PersonalizationBackgroundView { DataContext = editor };
        var window = new Window { Content = new ScrollViewer { Content = view,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }, Width = 320, Height = 530 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var list = view.GetVisualDescendants().OfType<ListBox>().Single();
            list.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Check(ReferenceEquals(view.FindControl<Border>("CurrentPreview")!.Background, settings.CurrentWallpaper) &&
                view.FindControl<TextBlock>("CurrentName")!.Text == labels.Get("settings.wallpaper.ocean_waves", "") &&
                saves == 1, "Wallpaper choice did not update the preview once.");
            var picker = new TaskCompletionSource();
            editor.RequestCustomWallpaperAsync = () => picker.Task;
            editor.ChooseImageCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Check(!list.IsEnabled && !editor.ResetBackgroundCommand.CanExecute(null), "Image selection did not lock background edits.");
            picker.SetResult();
            Dispatcher.UIThread.RunJobs();
            Check(list.IsEnabled && saves == 1 && editor.WallpaperIndex == 1, "Cancelled image selection changed the background.");
            settings.SetCustomWallpaper(RelaxKonOS.Protocol.Workspace.WorkspacePreferencesDto.CustomWallpaperPrefix + "demo",
                new RenderTargetBitmap(new PixelSize(32, 32)));
            Dispatcher.UIThread.RunJobs();
            Check(list.SelectedIndex == -1 && editor.WallpaperName == labels.Get("settings.wallpaper.custom", "") &&
                ReferenceEquals(view.FindControl<Border>("CurrentPreview")!.Background, settings.CurrentWallpaper),
                "Custom image was replaced by a preset.");
            editor.ConfirmResetAsync = _ => Task.FromResult(false);
            editor.ResetBackgroundCommand.Execute(null);
            Check(saves == 1 && editor.WallpaperIndex == -1, "Cancelled reset discarded a custom wallpaper.");
            editor.ConfirmResetAsync = intent => Task.FromResult(intent.Group == PreferenceResetGroup.Background &&
                intent.Changes.Single().LabelKey == "settings.wallpaper" && intent.Changes.Single().Before == editor.WallpaperName);
            editor.ResetBackgroundCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Check(saves == 2 && !editor.ResetBackgroundCommand.CanExecute(null) && editor.WallpaperIndex == 0,
                "Reset did not return to the default image.");
            Check(view.GetVisualDescendants().OfType<Button>().Where(b => b.Command == editor.ChooseImageCommand ||
                b.Command == editor.ResetBackgroundCommand).All(b => b.TranslatePoint(default, window)!.Value.Y + b.Bounds.Height <= 530),
                "Wallpaper actions fell below the first viewport.");
            using var image = new RenderTargetBitmap(new PixelSize(320, 530));
            image.Render(window);
            image.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings", $"wallpaper-{culture}.png"), PngBitmapEncoderOptions.Default);
            ListBoxItem Tile(int index) => (ListBoxItem)list.ContainerFromIndex(index)!;
            void Move(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
            var last = list.ItemCount - 1;
            var lastName = labels.Get("settings.wallpaper.obsidian", "");
            Check(lastName.Length > 0 && AutomationProperties.GetName(Tile(last)) == lastName &&
                Tile(last).GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == lastName),
                "Missing localized wallpaper caption in " + culture);
            Check(Tile(0).Focus(), "Wallpaper grid must take focus.");
            Move(Key.Down, PhysicalKey.ArrowDown);
            Check(Tile(2).IsFocused && list.SelectedIndex == 2 && saves == 3, "Down must move one wallpaper row.");
            Move(Key.End, PhysicalKey.End);
            Check(Tile(last).IsFocused && list.SelectedIndex == last && saves == 4 &&
                Tile(last).TranslatePoint(default, window)!.Value.Y + Tile(last).Bounds.Height <= 531,
                "End must reveal the last wallpaper.");
            window.Width = 840;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Check(Tile(last).IsFocused && editor.WallpaperIndex == last && saves == 4, "Resizing changed wallpaper selection.");
            Move(Key.Home, PhysicalKey.Home);
            Check(Tile(0).IsFocused && saves == 5, "Home must return to the first wallpaper.");
            var columns = Enumerable.Range(0, list.ItemCount).TakeWhile(i => Tile(i).Bounds.Y == Tile(0).Bounds.Y).Count();
            Check(columns > 2 && columns < list.ItemCount, "The wide wallpaper layout did not reflow.");
            Move(Key.Right, PhysicalKey.ArrowRight);
            Move(Key.Down, PhysicalKey.ArrowDown);
            Check(Tile(columns + 1).IsFocused && editor.WallpaperIndex == columns + 1 && saves == 7,
                "Wide wallpaper navigation must keep the current column.");
            Move(Key.Up, PhysicalKey.ArrowUp);
            Move(Key.Left, PhysicalKey.ArrowLeft);
            Move(Key.Left, PhysicalKey.ArrowLeft);
            Check(Tile(0).IsFocused && editor.WallpaperIndex == 0 && saves == 9,
                "Wallpaper navigation at the left edge must not wrap or save again.");
            var previousAppearance = settings.Appearance;
            try
            {
                settings.Appearance = previousAppearance with { Mode = RelaxKonOS.Protocol.Desktop.ThemeKind.Dark };
                Move(Key.End, PhysicalKey.End);
                using var wide = new RenderTargetBitmap(new PixelSize(840, 530));
                wide.Render(window);
                wide.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings", $"wallpaper-dark-{culture}.png"), PngBitmapEncoderOptions.Default);
            }
            finally { settings.Appearance = previousAppearance; }
        }
        finally { window.Close(); settings.WallpaperIndex = original; }
    }

    private static void CheckHttpsDialog(LocalizationService labels, string culture)
    {
        var vm = new ServerHttpsViewModel(null!, new FirewallTestPermissions(), key => labels.Get(key, key));
        var now = DateTimeOffset.UtcNow;
        var domain = "server.example.test";
        vm.Certificates.Add(new(Guid.NewGuid(), domain, [domain, "second.example.test"], "test", "1", "1",
            now.AddDays(-1), now.AddDays(10), RelaxKonOS.Protocol.Certificates.CertificateStatus.Active,
            RelaxKonOS.Protocol.Certificates.CertificateChallengeType.Dns01,
            RelaxKonOS.Protocol.Certificates.CertificateKeyAlgorithm.EcdsaP256, null, null, null, null, now, now,
            FingerprintSha256: string.Join(':', Enumerable.Repeat("AB", 32))));
        var view = new ServerHttpsDialogView { DataContext = vm, Language = labels };
        var window = new Window { Content = view, Width = 320, Height = 410 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var picker = view.GetVisualDescendants().OfType<ComboBox>().Single();
            picker.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            var confirm = view.GetVisualDescendants().OfType<CheckBox>().Single();
            var deploy = view.GetVisualDescendants().OfType<Button>().Single(b => b.Command == vm.DeployCommand);
            Check(!view.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                block.Text?.Contains("settings.server_https.", StringComparison.Ordinal) == true ||
                block.Text?.Contains("[missing:", StringComparison.Ordinal) == true), $"Missing HTTPS labels in {culture}.");
            Check(confirm.IsEffectivelyEnabled && !deploy.IsEffectivelyEnabled, "Deployment did not wait for review.");
            confirm.BringIntoView();
            confirm.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            var point = deploy.TranslatePoint(default, window)!.Value;
            Check(deploy.IsEffectivelyEnabled && point.X >= 0 && point.Y >= 0
                && point.X + deploy.Bounds.Width <= 321 && point.Y + deploy.Bounds.Height <= 411, "HTTPS action clipped.");
            using var image = new RenderTargetBitmap(new PixelSize(320, 410));
            image.Render(view);
            image.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings", $"https-{culture}.png"), PngBitmapEncoderOptions.Default);
            picker.SelectedIndex = -1;
            Check(!vm.Confirmed && !vm.CanConfirm, "Picker retained a stale confirmation.");
        }
        finally { window.Close(); }
    }

    private static void CheckPerformanceOptions(LocalizationService labels, string culture)
    {
        var saved = new WindowEffects(true, true, true);
        var writes = 0;
        var closed = false;
        var vm = new PerformanceOptionsDialogViewModel(() => saved, value => { saved = value; writes++; },
            () => closed = true, key => labels.Get(key, key));
        var view = new PerformanceOptionsDialogView { DataContext = vm };
        var window = new Window { Content = view, Width = 320, Height = 340 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var boxes = view.GetVisualDescendants().OfType<CheckBox>().ToArray();
            var presets = view.GetVisualDescendants().OfType<RadioButton>().ToArray();
            Check(vm.BestAppearance && !vm.ApplyCommand.CanExecute(null) && boxes.Length == 3
                && boxes.All(box => box.IsEffectivelyEnabled), "Effects require an unnecessary custom step.");
            boxes[0].IsChecked = false;
            Check(vm.Custom && presets[2].IsChecked == true && vm.HasChanges, "Effect edit did not select Custom.");
            presets[1].IsChecked = true;
            Check(boxes.All(box => box.IsChecked == false), "Performance preset left effects enabled.");
            presets[2].IsChecked = true;
            Check(!vm.ShowWindowContents && vm.ShowShadows && vm.ShowThumbnails, "Preset switch lost custom effects.");
            vm.ApplyCommand.Execute(null);
            Check(writes == 1 && !closed && !vm.HasChanges && saved == new WindowEffects(true, false, true),
                "Apply did not set the new baseline.");
            presets[0].IsChecked = true;
            vm.CancelCommand.Execute(null);
            Check(closed && writes == 1 && !saved.ShowWindowContents, "Cancel changed previously applied settings.");
            foreach (var button in view.GetVisualDescendants().OfType<Button>().Where(b => b.Command != null))
            {
                var point = button.TranslatePoint(default, window)!.Value;
                Check(point.X >= 0 && point.X + button.Bounds.Width <= window.ClientSize.Width + 1
                    && point.Y + button.Bounds.Height <= window.ClientSize.Height + 1, $"Clipped performance actions in {culture}.");
            }
            var reopened = new PerformanceOptionsDialogViewModel(() => saved, value => { saved = value; writes++; },
                () => closed = true, key => labels.Get(key, key));
            closed = false;
            reopened.OkCommand.Execute(null);
            Check(closed && writes == 1, "OK rewrote unchanged effects.");
        }
        finally { window.Close(); }
    }

    private static void CheckColors(ShellSettings settings, LocalizationService labels, string culture)
    {
        var original = settings.Appearance;
        settings.Appearance = RelaxKonOS.Protocol.Workspace.AppearancePreferencesDto.Default;
        using var source = new RelaxKonOS.Client.Apps.Settings.DesktopPersonalizationSource(settings,
            new SettingsWindowShellCatalog(), new RelaxKonOS.Client.Services.Theming.SystemStyleRegistry(),
            _ => Task.FromResult(false));
        int saves = 0;
        using var editor = new SettingsPackagePresentation().CreatePersonalization(source, labels, labels.Get, () => saves++);
        var view = new PersonalizationColorsView { DataContext = editor };
        var scroll = new ScrollViewer { Content = view, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var window = new Window { Content = scroll, Width = 320, Height = 560 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var box = view.FindControl<TextBox>("AccentBox")!;
            box.Text = "#123456";
            box.Text = "#bad";
            Dispatcher.UIThread.RunJobs();
            Check(editor.HasAccentError && saves == 1 && settings.Appearance.AccentOverride == "#123456", "Invalid accent committed.");
            var undo = view.FindControl<Button>("UndoAccent")!;
            var reset = view.FindControl<Button>("ResetAccent")!;
            var hint = view.FindControl<TextBlock>("AccentHint")!;
            Check(undo.IsEffectivelyVisible && !reset.IsVisible && !hint.IsVisible &&
                Equals(undo.Content, labels.Get("settings.accent.undo", "")), "Invalid accent must offer undo instead of reset.");
            scroll.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Check(undo.Focus() && undo.TranslatePoint(default, window)!.Value.X + undo.Bounds.Width <= window.Width &&
                box.Bounds.Width >= 130, "Undo must fit beside the accent input.");
            using (var invalid = new RenderTargetBitmap(new PixelSize(320, 560)))
            {
                invalid.Render(window);
                invalid.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings", $"colors-invalid-{culture}.png"), PngBitmapEncoderOptions.Default);
            }
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Check(box.IsFocused && box.SelectedText == "#123456" && reset.IsEffectivelyVisible && hint.IsVisible &&
                !undo.IsVisible && saves == 1 && settings.Appearance.AccentOverride == "#123456",
                "Undo must restore and select the applied colour without a second save.");
            box.Text = "#bad";
            editor.PaletteId = "builtin:nord";
            Check(editor.AccentInput == "#bad" && editor.HasAccentError, "Changing palette erased the accent draft.");
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Dispatcher.UIThread.RunJobs();
            Check(!editor.HasAccentError && box.Text == "#123456" && saves == 2, $"Escape lost the applied accent: {editor.HasAccentError}, {box.Text}, {saves}, {editor.PaletteId}.");
            var decision = new TaskCompletionSource<bool>();
            editor.ConfirmResetAsync = _ => decision.Task;
            editor.ResetColorsCommand.Execute(null);
            editor.AccentInput = "#bad";
            editor.AccentInput = "#123456";
            decision.SetResult(true);
            Dispatcher.UIThread.RunJobs();
            Check(saves == 2 && editor.PaletteId == "builtin:nord", "An obsolete colour reset changed the latest edit.");
            editor.ConfirmResetAsync = intent => Task.FromResult(intent.Group == PreferenceResetGroup.Colors &&
                intent.Changes.Select(change => change.LabelKey).SequenceEqual(["settings.palette", "settings.accent"]));
            editor.ResetColorsCommand.Execute(null);
            Check(saves == 3 && !editor.ResetColorsCommand.CanExecute(null), "Reset did not restore color defaults.");
            box.Text = "not a colour";
            Dispatcher.UIThread.RunJobs();
            undo.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Check(!editor.HasAccentError && string.IsNullOrEmpty(box.Text) && !reset.IsEffectivelyEnabled &&
                settings.Appearance.AccentOverride is null && saves == 3, "Undo must preserve an inherited accent.");
            Check(!editor.TryImportCustomPalette(null, out var problem) && !string.IsNullOrEmpty(problem) && saves == 3,
                "Invalid theme changed the palette.");
            var palette = new RelaxKonOS.Protocol.Workspace.ThemePaletteDto
            {
                Id = "paired", Name = "Custom palette with a long descriptive name",
                LightColors = new() { ["Accent"] = "#0078D4" }, DarkColors = new() { ["Accent"] = "#89B4FA" }
            };
            Check(editor.TryImportCustomPalette(palette, out problem), "Valid theme import failed: " + problem);
            var selected = editor.PaletteId;
            string? exported = null;
            editor.RequestThemeExportAsync = value => { exported = value.Id; return Task.CompletedTask; };
            editor.ExportThemeCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Check("custom:" + exported == selected, $"Export selected the wrong palette. {selected} {exported} {editor.PaletteId}");
            var picker = view.GetVisualDescendants().OfType<ComboBox>().Single();
            Check(picker.SelectedItem is ThemePaletteChoice displayed && displayed.Id == selected,
                $"The palette picker did not show the newly imported theme. {picker.ItemCount} {picker.SelectedIndex} {selected} {editor.PaletteId}");
            scroll.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            using var image = new RenderTargetBitmap(new PixelSize(320, 560));
            image.Render(window);
            image.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings", $"colors-{culture}.png"), PngBitmapEncoderOptions.Default);
            var confirm = new TaskCompletionSource<bool>();
            editor.RequestThemeDeletionConfirmationAsync = _ => confirm.Task;
            editor.DeleteThemeCommand.Execute(null);
            Check(editor.TryImportCustomPalette(palette, out problem), "Second theme import failed.");
            confirm.SetResult(true);
            Dispatcher.UIThread.RunJobs();
            Check(settings.Appearance.CustomPalettes.Count == 2 && editor.PaletteId != selected, "Late confirmation removed another theme.");
            editor.DeleteThemeCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Check(settings.Appearance.CustomPalettes.Single().Id == exported, "Confirmed delete affected the wrong theme.");
            editor.PaletteId = selected;
            editor.ConfirmResetAsync = intent => Task.FromResult(intent.Group == PreferenceResetGroup.Colors);
            editor.ResetColorsCommand.Execute(null);
            Check(settings.Appearance.CustomPalettes.Single().Id == exported &&
                editor.PaletteId == RelaxKonOS.Protocol.Workspace.AppearancePreferencesDto.DefaultPaletteId,
                "Restoring default colours deleted an imported palette.");
        }
        finally { window.Close(); settings.Appearance = original; }
    }

    public static void Run(ShellSettings settings, LocalizationService localization)
    {
        var activation = new SettingsActivationProbe();
        var navigation = new SettingsNavigationService(activation);
        var missing = navigation.OpenApplicationsAsync();
        Dispatcher.UIThread.RunJobs();
        missing.GetAwaiter().GetResult();
        Check(activation.Routes.SequenceEqual([RelaxKonOsActivationUris.SettingsApplications,
            new Uri("relaxkonos://applications/relaxkonos.appinstaller")]),
            "A missing Settings route should open the built-in installer.");
        activation.Routes.Clear();
        activation.Result = AppActivationStatus.AvailabilityCheckPending;
        var pending = navigation.OpenEnvironmentAsync();
        Dispatcher.UIThread.RunJobs();
        pending.GetAwaiter().GetResult();
        Check(activation.Routes.SequenceEqual([RelaxKonOsActivationUris.SettingsEnvironment]),
            "An accepted Settings activation should not open the installer.");

        var original = settings.Language;
        var session = DispatchProxy.Create<IAuthSession, LanguageSessionStub>();
        using var model = new TimeLanguagePageViewModel(settings, localization, new SettingsPackagePresentation(), null,
            new HostTimeEditorViewModel(null!, session, localization));
        var view = new TimeLanguagePageView { DataContext = model.Editor };
        var scroll = new ScrollViewer { Content = view, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var window = new Window { Content = scroll, Width = 640, Height = 480 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        foreach (var id in new[] { "workspace.timeFormat", "workspace.dateFormat", "workspace.language", "workspace.region", "host.time.zone" })
            Check(SettingsSearchTarget.Find(view, id) is not null, $"No real control target for {id}.");
        Check(SettingsSearchTarget.Find(view, "remote.arbitrary-control") is null, "Remote metadata selected an unregistered control.");
        var timePicker = (ComboBox)SettingsSearchTarget.Find(view, "workspace.timeFormat")!;
        var datePicker = (ComboBox)SettingsSearchTarget.Find(view, "workspace.dateFormat")!;
        var resetFormats = model.Editor.ResetTimeFormatsCommand;
        var savedTime = timePicker.SelectedItem;
        var savedDate = datePicker.SelectedItem;
        resetFormats.Execute(null);
        var defaultTime = timePicker.SelectedItem;
        var defaultDate = datePicker.SelectedItem;
        Check(!resetFormats.CanExecute(null), "Default formats offered a redundant reset.");
        timePicker.SelectedItem = timePicker.Items.First(item => !Equals(item, defaultTime));
        datePicker.SelectedItem = datePicker.Items.First(item => !Equals(item, defaultDate));
        Check(resetFormats.CanExecute(null), "New formats did not enable reset.");
        resetFormats.Execute(null);
        Check(Equals(timePicker.SelectedItem, defaultTime) && Equals(datePicker.SelectedItem, defaultDate)
            && !resetFormats.CanExecute(null), "Format reset did not restore both controls.");
        timePicker.SelectedItem = savedTime;
        datePicker.SelectedItem = savedDate;
        var region = SettingsSearchTarget.Find(view, "workspace.region")!;
        var highlight = SettingsSearchTarget.HighlightAndFocus(region);
        Dispatcher.UIThread.RunJobs();
        Check(ReferenceEquals(window.FocusManager?.GetFocusedElement(), region), "Region search did not focus its input.");
        Check(scroll.Offset.Y > 0, "Region search did not scroll to the lower section.");
        Check(highlight.Target.Classes.Contains("settings-search-target"), "Search target has no highlight.");
        highlight.Dispose();
        var zone = SettingsSearchTarget.Find(view, "host.time.zone")!;
        Check(!zone.IsEnabled, "Unauthenticated host time input should be disabled.");
        highlight = SettingsSearchTarget.HighlightAndFocus(zone, "Host time zone");
        Dispatcher.UIThread.RunJobs();
        Check(!zone.IsEnabled && window.FocusManager?.GetFocusedElement() is Control { IsEffectivelyEnabled: true },
            "Search altered host permissions or stranded keyboard focus on a disabled control.");
        var section = highlight.Target;
        Check(AutomationProperties.GetName(section) == "Host time zone", "Read-only section has no accessible search title.");
        highlight.Dispose();
        Check(!section.Classes.Contains("settings-search-target") && !section.Focusable, "Reveal cleanup changed the normal tab order.");
        var hidden = new TextBox { IsVisible = false };
        SettingsSearchTarget.SetId(hidden, "hidden");
        ((StackPanel)view.Content!).Children.Add(hidden);
        Check(SettingsSearchTarget.Find(view, "hidden") is null, "Hidden setting was reported as located.");
        foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
        {
            settings.Language = culture;
            Dispatcher.UIThread.RunJobs();
            CheckAliasDialog(culture);
            CheckClearDialog(culture, localization);
            CheckPermissionEditor(culture, localization);
            CheckPermissionPrompt(culture, localization);
            CheckLegalText(culture, localization);
            CheckAbout(culture, localization);
            CheckAccessibility(settings, culture);
            CheckDaily(settings, culture);
            CheckWallpaper(settings, localization, culture);
            CheckHttpsDialog(localization, culture);
            CheckPerformanceOptions(localization, culture);
            CheckColors(settings, localization, culture);
            CheckDeveloper(settings, localization, culture);
            CheckEnvironment(settings, culture);
            CheckDefaultApps(localization, culture);
            CheckAccount(settings, culture);
            CheckInstalledApps(localization, culture);
            Check(!localization.Get("settings.search.location_unavailable", "missing").Equals("missing"), "Missing translated location status.");
            Check(ReferenceEquals(SettingsSearchTarget.Find(view, "workspace.region"), region), "Language change invalidated the setting target.");
        }
        var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings");
        Directory.CreateDirectory(output);
        foreach (var size in new[] { new PixelSize(640, 480), new PixelSize(1024, 768), new PixelSize(1440, 900) })
        {
            window.Width = size.Width; window.Height = size.Height;
            scroll.Offset = default;
            Dispatcher.UIThread.RunJobs();
            using var screenshot = new RenderTargetBitmap(size);
            screenshot.Render(scroll);
            screenshot.Save(Path.Combine(output, $"time-language-{size.Width}x{size.Height}.png"), PngBitmapEncoderOptions.Default);
        }
        // A 320x240 logical viewport at 2x density exercises the 640x480 magnified case.
        window.Width = 320; window.Height = 240;
        scroll.Offset = default;
        Dispatcher.UIThread.RunJobs();
        Check(scroll.Extent.Width <= scroll.Viewport.Width + 1, "Magnified time page requires horizontal scrolling.");
        foreach (var id in new[] { "workspace.timeFormat", "workspace.dateFormat", "workspace.language", "workspace.region" })
        {
            var control = SettingsSearchTarget.Find(view, id)!;
            var origin = control.TranslatePoint(default, scroll)!.Value;
            Check(origin.X >= 0 && origin.X + control.Bounds.Width <= scroll.Bounds.Width + 1,
                $"Magnified setting {id} clips horizontally.");
        }
        using (var screenshot = new RenderTargetBitmap(new PixelSize(640, 480), new Vector(192, 192)))
        {
            screenshot.Render(scroll);
            screenshot.Save(Path.Combine(output, "time-language-200-percent.png"), PngBitmapEncoderOptions.Default);
        }
        window.Close();
        settings.Language = original;
        Dispatcher.UIThread.RunJobs();
        CheckConfirmedHostTimeStaysOffPage(settings, localization, session, output);
        CheckConfirmedHostNameStaysOffPage(settings, localization, session, output);
        Console.WriteLine("PASS: Settings real targets, scrolling, keyboard focus, disabled/hidden controls and three languages. Headless page screenshots saved.");
    }

    /// <summary>A confirmed host time-zone write must not add a completion card or any success text to the page.</summary>
    private static void CheckConfirmedHostTimeStaysOffPage(ShellSettings settings, LocalizationService localization,
        IAuthSession session, string output)
    {
        var service = DispatchProxy.Create<IHostTimeService, TimeCompletionServiceStub>();
        var stub = (TimeCompletionServiceStub)service;
        var hostTime = new HostTimeEditorViewModel(service, session, localization);
        using var model = new TimeLanguagePageViewModel(settings, localization, new SettingsPackagePresentation(), null, hostTime);
        hostTime.RequestAuthorizationAsync = _ => Task.FromResult(true);
        hostTime.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        var pickerView = new TimeLanguagePageView { DataContext = model.Editor };
        var pickerWindow = new Window { Content = pickerView, Width = 800, Height = 720 };
        pickerWindow.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var picker = pickerView.FindControl<AutoCompleteBox>("ZonePicker")!;
            var selectionHint = pickerView.FindControl<TextBlock>("ZoneSelectionHint")!;
            Check(!selectionHint.IsEffectivelyVisible, "A loaded zone needs no selection instructions.");
            var matches = picker.ItemsSource!.Cast<string>().Where(label => picker.TextFilter!("new　 YORK", label)).ToArray();
            Check(matches.Length == 1 && matches[0].StartsWith("UTC-04:00") && matches[0].Contains("America/New_York") &&
                picker.TextFilter!("America/New_York", matches[0]) && !picker.TextFilter!("Asia/Unknown", matches[0]),
                "Time zone search must match spaced cities and exact server IDs.");
            picker.Focus();
            Check(picker.TextFilter!("York UTC-04:00", matches[0]) && !picker.TextFilter!("York UTC-05:00", matches[0]),
                "City and offset fragments must match the same time zone.");
            Check(picker.TextFilter!("－４　Ｙｏｒｋ", matches[0]) &&
                picker.TextFilter!("Kathmandu +5:45", "UTC+05:45 · Asia/Kathmandu") &&
                !picker.TextFilter!("+5:30", "UTC+05:45 · Asia/Kathmandu") &&
                !picker.TextFilter!("+8", "UTC-08:00 · Etc/GMT+8") &&
                picker.TextFilter!("Etc/GMT+8", "UTC-08:00 · Etc/GMT+8"),
                "Offset tokens must match the observed offset, not a number in the server ID.");
            picker.Text = "Ｙｏｒｋ　ＵＴＣ－４";
            picker.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            pickerWindow.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            pickerWindow.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            pickerWindow.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            pickerWindow.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Check(hostTime.SelectedZone == "America/New_York" && hostTime.CanApply,
                "Selecting a city must preserve the original host ID.");
            picker.SelectedItem = null;
            Dispatcher.UIThread.RunJobs();
            Check(!hostTime.CanApply && selectionHint.IsEffectivelyVisible, "An unselected time zone needs a hint and cannot be submitted.");
            hostTime.ResetDraftCommand.Execute(null);
        }
        finally { pickerWindow.Close(); }
        hostTime.SelectedZone = "UTC";
        Check(!hostTime.ReloadCommand.CanExecute(null), "Refresh could discard the zone draft.");
        hostTime.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(hostTime.SelectedZone == "UTC", "Programmatic refresh discarded the selected zone.");
        hostTime.ResetDraftCommand.Execute(null);
        Check(!hostTime.HasDraft && hostTime.CanReload, "Discard did not restore zone refresh.");
        hostTime.SelectedZone = "UTC";
        var applying = hostTime.ApplyCommand.ExecuteAsync(null);
        stub.Pending.SetResult(stub.Result(SettingsOperationState.Applied, "r2"));
        applying.GetAwaiter().GetResult();
        Check(hostTime.IsCompleted, "Host time-zone apply did not reach the confirmed state.");
        var page = new TimeLanguagePageView { DataContext = model.Editor };
        var scroll = new ScrollViewer { Content = page, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var completionWindow = new Window { Content = scroll, Width = 1024, Height = 768 };
        completionWindow.Show();
        Dispatcher.UIThread.RunJobs();
        var confirmed = localization.Get("settings.host_time.applied", "missing");
        Check(confirmed != "missing", "Missing translated host time completion text.");
        Check(!page.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsVisible && block.Text == confirmed),
            "Confirmed host time-zone success rendered completion text on the page.");
        Check(page.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsVisible && block.Text == hostTime.CurrentZoneLabel),
            "Confirmed host time-zone value is no longer visible on the page.");
        using (var screenshot = new RenderTargetBitmap(new PixelSize(1024, 768)))
        {
            screenshot.Render(scroll);
            screenshot.Save(Path.Combine(output, "time-language-confirmed-1024x768.png"), PngBitmapEncoderOptions.Default);
        }
        completionWindow.Close();
    }

    /// <summary>A confirmed host rename must not add a completion card; a staged rename keeps only its restart notice.</summary>
    private static void CheckConfirmedHostNameStaysOffPage(ShellSettings settings, LocalizationService localization,
        IAuthSession session, string output)
    {
        foreach (var effective in new[] { SettingsEffectiveState.Immediate, SettingsEffectiveState.HostRestart })
        {
            var service = DispatchProxy.Create<IHostIdentityService, IdentityCompletionServiceStub>();
            var stub = (IdentityCompletionServiceStub)service;
            stub.Effective = effective;
            var hostIdentity = new HostIdentityEditorViewModel(service, session, localization);
            using var connection = new RelaxKonOS.Client.Apps.Settings.SettingsSessionOverview(session, null, new EmptyModuleCatalog());
            using var model = new SystemPageViewModel(settings, new SettingsPackagePresentation(), connection, localization, hostIdentity);
            hostIdentity.RequestAuthorizationAsync = _ => Task.FromResult(true);
            hostIdentity.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            hostIdentity.DraftName = "draft-host";
            Check(!hostIdentity.ReloadCommand.CanExecute(null), "Reload could discard the hostname draft.");
            hostIdentity.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(hostIdentity.DraftName == "draft-host", "Programmatic reload overwrote a hostname draft.");
            hostIdentity.ResetDraftCommand.Execute(null);
            Check(hostIdentity.CanReload && !hostIdentity.HasDraft, "Discard did not restore hostname reload.");
            hostIdentity.DraftName = "new-host";
            var applying = hostIdentity.ApplyCommand.ExecuteAsync(null);
            stub.Pending.SetResult(stub.Result(SettingsOperationState.Applied, "r2"));
            applying.GetAwaiter().GetResult();
            Check(hostIdentity.IsCompleted, "Host name apply did not reach the confirmed state.");
            var page = new SystemPageView { DataContext = model.Editor };
            var scroll = new ScrollViewer { Content = page, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
            var window = new Window { Content = scroll, Width = 1024, Height = 900 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var staged = effective == SettingsEffectiveState.HostRestart;
            var confirmed = localization.Get(staged ? "settings.hostname.applied_pending" : "settings.hostname.applied", "missing");
            Check(confirmed != "missing", "Missing translated host name completion text.");
            var visible = page.GetVisualDescendants().OfType<TextBlock>()
                .Where(block => block.IsVisible).Select(block => block.Text).ToArray();
            Check(!visible.Contains(confirmed), "Confirmed host name success rendered completion text on the page.");
            Check(visible.Contains(hostIdentity.PendingHostName), "Confirmed host name value is no longer visible on the page.");
            Check(!staged || visible.Contains(localization.Get("settings.hostname.restart_pending", "missing")),
                "A staged rename must keep its restart notice on the page.");
            Check(page.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => block.Text == localization.Get("settings.hostname.pending", "missing")).IsEffectivelyVisible == staged,
                "Pending name must only appear for a staged rename.");
            if (staged)
            {
                using var screenshot = new RenderTargetBitmap(new PixelSize(1024, 900));
                screenshot.Render(scroll);
                screenshot.Save(Path.Combine(output, "system-hostname-confirmed-1024x900.png"), PngBitmapEncoderOptions.Default);
            }
            var field = page.FindControl<TextBox>("HostNameField")!;
            var error = page.FindControl<TextBlock>("HostNameError")!;
            var length = page.FindControl<TextBlock>("HostNameLength")!;
            var draft = page.FindControl<TextBlock>("HostNameDraftHint")!;
            var previousLanguage = settings.Language;
            try
            {
                foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
                {
                    settings.Language = language;
                    foreach (var (name, reason) in new[] { ("-host", "hyphen"), ("host-", "hyphen"),
                        ("123", "numeric"), ("host name", "invalid_name"), (" ", "required") })
                    {
                        field.SetCurrentValue(TextBox.TextProperty, name);
                        Dispatcher.UIThread.RunJobs();
                        var expected = localization.Get("settings.hostname." + reason, "missing");
                        Check(expected != "missing" && error.IsEffectivelyVisible && error.Text == expected &&
                            Avalonia.Automation.AutomationProperties.GetHelpText(field) == expected &&
                            field.Text == name && !hostIdentity.CanApply, $"Host name feedback for {reason} in {language}.");
                    }
                }
            }
            finally { settings.Language = previousLanguage; }
            foreach (var invalid in new[] { "", "host name", new string('x', stub.MaximumLength + 1) })
            {
                field.SetCurrentValue(TextBox.TextProperty, invalid);
                Dispatcher.UIThread.RunJobs();
                Check(error.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(error.Text) &&
                    !length.IsEffectivelyVisible && !draft.IsEffectivelyVisible && !hostIdentity.CanApply,
                    "Invalid host names show one correction without competing length and draft hints.");
            }
            field.SetCurrentValue(TextBox.TextProperty, "corrected-host");
            Dispatcher.UIThread.RunJobs();
            Check(!error.IsEffectivelyVisible && length.IsEffectivelyVisible && draft.IsEffectivelyVisible && hostIdentity.CanApply &&
                string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetHelpText(field)),
                "Correcting the host name restores the counter and unapplied draft notice.");
            window.Close();
        }
    }
    private sealed class SettingsActivationProbe : IAppActivationService
    {
        public List<Uri> Routes { get; } = [];
        public AppActivationStatus Result { get; set; } = AppActivationStatus.RouteNotFound;

        public AppActivationResult Activate(AppActivationRequest request)
        {
            Routes.Add(request.Uri);
            return new(Result);
        }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}

/// <summary>
/// Empty module inventory. This suite checks host-name completion on the System page; the module
/// card must render as "nothing reported" without reaching a server.
/// </summary>
internal sealed class EmptyModuleCatalog : RelaxKonOS.Client.Services.Modules.IServerModuleCatalog
{
    public IReadOnlyList<RelaxKonOS.Protocol.Common.ServerModuleDto>? Cached => [];
    public string? LastFailure => null;
    public Task<IReadOnlyList<RelaxKonOS.Protocol.Common.ServerModuleDto>?> GetAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<RelaxKonOS.Protocol.Common.ServerModuleDto>?>([]);
    public void EnsureLoaded() { }
    public void Invalidate() { }
}
