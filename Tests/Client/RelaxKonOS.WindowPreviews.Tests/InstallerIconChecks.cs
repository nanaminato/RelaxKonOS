using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using Avalonia.Input;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Core.Applications;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Apps.AppInstaller.ViewModels;
using RelaxKonOS.Client.Apps.AppInstaller.Views;
using RelaxKonOS.Client.Apps.AppInstaller;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.Client.Services.Developer;

internal static class InstallerIconChecks
{
    public static void Run()
    {
        void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: Installer: " + message); }
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Packages.props"))) directory = directory.Parent;
        var icon = File.ReadAllBytes(Path.Combine(directory!.FullName, "examples", "Windows11DesktopShell", "assets", "icon.png"));
        var manifest = new DeveloperPackageManifest("test.preview", "Icon preview", "1.0.0", "lib/sample.dll", "Sample.App", IconPath: "assets/icon.png");
        using var vm = new AppInstallerViewModel(null!);
        vm.CurrentPackage = new AppPackageCandidate("sample.roapp", "Local sample", manifest, null, false, icon);
        var view = new AppInstallerView { DataContext = vm };
        var host = new Window { Width = 800, Height = 600, Content = view };
        host.Show(); host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Check(vm.HasPackageIcon && view.GetVisualDescendants().OfType<Image>().Any(image => image.IsEffectivelyVisible && ReferenceEquals(image.Source, vm.PackageIcon)), "package artwork renders even when IconGlyph is absent.");
        vm.CurrentPackage = vm.CurrentPackage with { IconData = [1, 2, 3] };
        Check(!vm.HasPackageIcon && !string.IsNullOrWhiteSpace(vm.PackageIconGlyph), "corrupt artwork retains a visible package fallback.");
        vm.CurrentPackage = vm.CurrentPackage with { IconData = null, Manifest = manifest with { IconGlyph = "T" } };
        Check(!vm.HasPackageIcon && vm.PackageIconGlyph == "T", "glyph-only packages keep their declared icon.");
        vm.CurrentPackage = null;
        Check(vm.PackageIcon is null, "clearing the preview releases its image.");
        host.Close();
    }

    private static void CheckDialogLayout(string language)
    {
        var host = new Window { Width = 320, Height = 190 };
        try
        {
            host.Show();
            var installed = new DeveloperAppInfo("test.local.editor", "Local Editor", "2.3.4", "/private/path");
            bool? uninstall = null;
            var review = AppInstallerApp.CreateUninstallReview(installed, () => uninstall = true, () => uninstall = false);
            host.Content = review;
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            var labels = review.GetVisualDescendants().OfType<TextBlock>().Select(label => label.Text).ToArray();
            if (!labels.Contains(LocalizedText.Format("app_installer.store.confirm_uninstall", installed.DisplayName)) ||
                !labels.Contains(installed.Id) || !labels.Contains(LocalizedText.Format("app_installer.current_version", installed.Version)) ||
                !review.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, LocalizedText.Get("common.cancel"))).IsFocused)
                throw new Exception($"{language} uninstall review lost installed identity or cancel focus.");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            if (uninstall != false) throw new Exception($"{language} Enter did not cancel uninstall.");
            foreach (var key in new[] { "common.ok", "common.install", "app_installer.store.uninstall" })
            {
                bool? decision = null;
                var dialog = AppInstallerApp.DeploymentDialog(new TextBlock {
                    Text = key == "common.ok" ? new string('W', 2048) : string.Join("\n", Enumerable.Repeat("org.example.dependency", 80)),
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap }, key, () => decision = true, () => decision = false);
                host.Content = dialog;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var body = dialog.GetVisualDescendants().OfType<ScrollViewer>().Single();
                var buttons = dialog.GetVisualDescendants().OfType<WrapPanel>().Single().Children.OfType<Button>().ToArray();
                if (body.Viewport.Height <= 0 || body.Extent.Height <= body.Viewport.Height ||
                    body.Extent.Width > body.Viewport.Width + 1 || buttons.Length != 2)
                    throw new Exception($"{language} {key} viewport={body.Viewport} extent={body.Extent} actions={buttons.Length} host={host.Bounds}.");
                body.ScrollToEnd();
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                if (body.Offset.Y <= 0) throw new Exception($"{language} {key} review did not scroll.");
                foreach (var button in buttons)
                {
                    var origin = button.TranslatePoint(default, host)!.Value;
                    if (origin.Y < body.TranslatePoint(default, host)!.Value.Y + body.Bounds.Height ||
                        origin.Y + button.Bounds.Height > host.Bounds.Height || origin.X < 0 ||
                        origin.X + button.Bounds.Width > host.Bounds.Width)
                        throw new Exception($"{language} {key} action clipped or covering the review.");
                }
                buttons.Single(b => Equals(b.Content, LocalizedText.Get("common.cancel")))
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                if (decision != false) throw new Exception($"{language} {key} cancel did not decline.");
            }
        }
        finally { host.Close(); }
    }

    public static void CheckReview(ShellSettings settings)
    {
        var original = settings.Language;
        var folder = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "installer");
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var language in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = language;
                using var vm = new AppInstallerViewModel(null!);
                var view = new AppInstallerView { DataContext = vm };
                CheckDialogLayout(language);
                var host = new Window { Width = 320, Height = 460, Content = view };
                void Layout() { Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
                void Check(bool condition, string reason)
                {
                    if (!condition) throw new InvalidOperationException(language + " " + reason);
                }
                try
                {
                    host.Show();
                    Layout();
                    var sources = view.FindControl<Grid>("Sources")!;
                    var body = view.FindControl<ScrollViewer>("Body")!;
                    var install = view.FindControl<Button>("Install")!;
                    var skip = view.FindControl<Button>("Skip")!;
                    Check(sources.IsEffectivelyVisible && !install.IsEffectivelyVisible, "Package sources should appear before review.");
                    var open = view.FindControl<Button>("OpenPackage")!;
                    var wide = view.FindControl<WrapPanel>("WideSources")!;
                    Check(open.IsEffectivelyVisible && !wide.IsVisible, "Compact package selection has one entry.");
                    var menu = (MenuFlyout)open.Flyout!;
                    menu.ShowAt(open);
                    Layout();
                    var items = menu.Items.OfType<MenuItem>().ToArray();
                    Check(items.Length == 3 && items[0].Command == vm.ChooseLocalCommand &&
                        items[1].Command == vm.ChooseServerCommand && items[2].Command == vm.ChooseOfflineCommand,
                        "All three source commands are bound inside the compact flyout.");
                    host.Width = 780;
                    Layout();
                    Check(wide.IsEffectivelyVisible && !open.IsVisible && !menu.IsOpen, "Wide mode closes the menu and exposes inline source actions.");
                    host.Width = 320;
                    Layout();
                    OfficialAppListing Row(string id, string name) => new(id,
                        new OfficialDesktopRelease(id, "1.0.0", name, null, new string('a', 64), 100, null), null);
                    var first = Row("test.alpha", "Alpha");
                    var second = Row("test.studio", "Design Editor");
                    vm.StoreStatus = default;
                    vm.OfficialApps = [first, second];
                    Layout();
                    var search = view.FindControl<TextBox>("OfficialSearch")!;
                    var list = view.FindControl<ListBox>("OfficialList")!;
                    search.Focus();
                    vm.OfficialApps = [first, .. Enumerable.Range(1, 35).Select(index => Row($"test.item{index}", $"Application {index}")), second];
                    Layout();
                    search.Text = "studio";
                    Layout();
                    search.Text = "studio unknown";
                    Layout();
                    search.Clear();
                    Layout();
                    var restored = list.ContainerFromIndex(list.ItemCount - 1);
                    Check(search.IsFocused && list.SelectedItem == second && restored != null &&
                        restored.TranslatePoint(default, list) is { } top && top.Y >= -1 &&
                        top.Y + restored.Bounds.Height <= list.Bounds.Height + 1,
                        $"After clearing an empty search the selected row is in view. Index={list.SelectedIndex}, bounds={restored?.Bounds}.");
                    host.Height = 240;
                    Layout();
                    body.Offset = new Vector(0, body.Extent.Height);
                    Layout();
                    Check(search.TranslatePoint(default, body)!.Value.Y < 0, "Manual scroll moves the focused search off screen.");
                    Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
                    Check(search.IsFocused && search.TranslatePoint(default, body) is { } searchTop &&
                        searchTop.Y >= -1 && searchTop.Y + search.Bounds.Height <= body.Viewport.Height + 1,
                        "Find reveals a focused search after manual scrolling.");
                    Press(Key.Enter, PhysicalKey.Enter);
                    Check(list.IsKeyboardFocusWithin && list.SelectedItem == second && !vm.IsBusy && !vm.HasPackage &&
                        restored!.TranslatePoint(default, body) is { } selectedTop && selectedTop.Y >= -1 &&
                        selectedTop.Y + restored.Bounds.Height <= body.Viewport.Height + 1,
                        "Enter reveals the selected application without opening a package.");
                    Press(Key.F, PhysicalKey.F, RawInputModifiers.Meta);
                    host.Height = 460;
                    vm.OfficialApps = [first, second];
                    Layout();
                    search.Text = "  STUDIO ";
                    Layout();
                    Check(vm.SelectedOfficialApp == second && list.SelectedItem == second && list.ItemCount == 1,
                        "Filtering by ID selects only the visible application.");
                    search.Text = "no-such-app";
                    Layout();
                    Check(vm.NoOfficialMatches && vm.SelectedOfficialApp == null && !list.IsVisible &&
                        !vm.DownloadOfficialCommand.CanExecute(null) && !vm.UninstallOfficialCommand.CanExecute(null),
                        "No matches clears the hidden target and disables its commands.");
                    var clear = view.FindControl<Button>("ClearOfficialSearch")!;
                    Check(clear.IsEffectivelyVisible, "No matches still offers a clear action.");
                    clear.Focus();
                    clear.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Layout();
                    Check(search.IsFocused && !clear.IsVisible && list.ItemCount == 2, "Clear restores typing and the full catalog.");
                    Check(vm.SelectedOfficialApp == second && list.SelectedItem == second,
                        "Clearing an empty result restores the last visible application.");
                    void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
                    {
                        host.KeyPress(key, modifiers, physical, null);
                        host.KeyRelease(key, modifiers, physical, null);
                        Layout();
                    }
                    search.Text = "STUDIO　editor";
                    Layout();
                    Press(Key.Down, PhysicalKey.ArrowDown);
                    Check(list.IsKeyboardFocusWithin && list.SelectedItem == second, "Terms span name and ID.");
                    Press(Key.Up, PhysicalKey.ArrowUp);
                    Check(search.IsFocused && search.SelectedText == "STUDIO　editor", "Up selects the query from the first result.");
                    Press(Key.Down, PhysicalKey.ArrowDown);
                    Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
                    Check(search.IsFocused && search.SelectedText == "STUDIO　editor", "Find resumes the visible catalog.");
                    Press(Key.Down, PhysicalKey.ArrowDown);
                    Press(Key.Escape, PhysicalKey.Escape);
                    Check(search.IsFocused && !clear.IsVisible && list.SelectedItem == second,
                        "Escape in results clears the query and retains selection.");
                    search.Text = "editor";
                    var refreshed = Row("test.studio", "Design Editor 2");
                    vm.OfficialApps = [first, refreshed];
                    Layout();
                    Check(vm.SelectedOfficialApp == refreshed && list.SelectedItem == refreshed && !vm.NoOfficialMatches,
                        "Refresh rebinds the selection to the matching release.");
                    host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    Layout();
                    Check(list.ItemCount == 2 && list.SelectedItem == refreshed, "Escape clears search without losing the selected app.");
                    host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                    host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                    Layout();
                    Check(list.IsKeyboardFocusWithin, "Down moves focus to the selected application.");
                    using (var catalog = new RenderTargetBitmap(new PixelSize(320, 460)))
                    {
                        catalog.Render(host);
                        catalog.Save(Path.Combine(folder, "catalog-" + language + ".png"), new PngBitmapEncoderOptions());
                    }
                    vm.OfflineApps = [new(new OfflineAppRelease("test.alpha", null, first.Release, null, null)),
                        new(new OfflineAppRelease("test.studio", null, refreshed.Release, null, null))];
                    vm.OfflineSearch = "AlPhA  test";
                    Check(vm.SelectedOfflineApp?.Id == "test.alpha" && vm.SelectedOfficialApp == refreshed &&
                        vm.VisibleOfflineApps.Count == 1, "Offline filtering leaves the online catalog untouched.");
                    vm.OfflineSearch = "missing";
                    Check(vm.NoOfflineMatches && vm.SelectedOfflineApp == null && !vm.ReviewOfflineCommand.CanExecute(null),
                        "Offline review cannot use a filtered-out item.");
                    vm.OfflineSearch = "studio";
                    vm.OfflineSearch = "missing";
                    vm.OfflineSearch = "still missing";
                    vm.OfflineSearch = "";
                    Check(vm.SelectedOfflineApp == vm.OfflineApps[1] && vm.SelectedOfficialApp == refreshed,
                        "Offline selection survives repeated empty results independently.");
                    vm.OfflineSearch = "missing";
                    var originalCatalog = vm.OfflineApps;
                    vm.OfflineApps = [originalCatalog[0]];
                    vm.OfflineApps = originalCatalog;
                    vm.OfflineSearch = "";
                    Check(vm.SelectedOfflineApp == originalCatalog[0], "Removed entries cannot reclaim an old selection.");
                    vm.OfficialSearch = "studio";
                    vm.Status = "previous";
                    vm.RequestServerPackagesAsync = () => Task.FromResult<IReadOnlyList<string>>([]);
                    vm.ChooseServerCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                    Check(vm.Status.ToString() == "previous" && !vm.IsBusy, "Cancelling source selection cannot start a download.");
                    vm.Status = default;
                    Layout();
                    search.Focus();
                    Press(Key.Down, PhysicalKey.ArrowDown);
                    Check(list.IsKeyboardFocusWithin, "The catalog owns focus before review.");
                    var manifest = new DeveloperPackageManifest("test.preview", "Studio", "2.1.0", "lib/sample.dll",
                        "Sample.App", IconGlyph: "S", RequestedPermissions: [AppPermissions.ServerGitRead, AppPermissions.ServerFilesRead]);
                    vm.IsBusy = true;
                    Layout();
                    vm.CurrentPackage = new AppPackageCandidate("sample.roapp", "Studio.roapp", manifest, "2.1.0", false);
                    vm.IsBusy = false;
                    Layout();
                    Check(view.FindControl<StackPanel>("Review")!.IsFocused, "Review takes focus off the hidden catalog.");
                    Check(!sources.IsEffectivelyVisible && view.FindControl<Border>("Warning")!.IsEffectivelyVisible &&
                        vm.RequestedPermissions.Count == 2 && vm.ActionLabel == LocalizedText.Get("app_installer.action.repair"),
                        "Review must expose the source warning, permissions and same-version action.");
                    using var image = new RenderTargetBitmap(new PixelSize(320, 460));
                    image.Render(host);
                    image.Save(Path.Combine(folder, "review-" + language + ".png"), new PngBitmapEncoderOptions());
                    host.Height = 240;
                    vm.CurrentPackage = vm.CurrentPackage with
                    {
                        SourceName = new string('w', 160) + ".roapp",
                        Manifest = manifest with { DisplayName = new string('W', 95), Id = "test." + new string('x', 90),
                            RequestedPermissions = AppPermissions.All.Select(item => item.Id).ToArray() }
                    };
                    Layout();
                    Check(body.Extent.Height > body.Viewport.Height && body.Extent.Width <= body.Viewport.Width + 1 &&
                        view.FindControl<TextBlock>("PackageName")!.Bounds.Height > 48 &&
                        view.FindControl<SelectableTextBlock>("Source")!.Bounds.Height > 40, "Long names and sources must wrap.");
                    var before = install.TranslatePoint(default, host)!.Value;
                    install.Focus();
                    body.Offset = new Vector(0, 800);
                    Layout();
                    Check(body.Offset.Y > 0 && before == install.TranslatePoint(default, host)!.Value && before.Y >= 0 &&
                        before.Y + install.Bounds.Height <= 240 && before.X + install.Bounds.Width <= 320, "The decision footer must stay reachable.");
                    var nextPackage = vm.CurrentPackage with { InstalledVersion = "1.0.0", SourceName = "different.roapp" };
                    vm.CurrentPackage = null;
                    vm.CurrentPackage = nextPackage;
                    Layout();
                    Check(body.Offset.Y == 0 && !install.IsFocused && vm.ActionLabel == LocalizedText.Get("common.update"),
                        "A new package resets scroll and focus before the next decision.");
                    vm.IsBusy = true;
                    Check(!install.IsEffectivelyEnabled && !skip.IsEffectivelyEnabled, "Busy review must block both actions.");
                    vm.IsBusy = false;
                    vm.CurrentPackage = null;
                    Layout();
                    Check(sources.IsEffectivelyVisible && !install.IsEffectivelyVisible && vm.OfficialSearch == "studio" &&
                        list.SelectedItem == refreshed, "Leaving review retains the catalog search and selection.");
                    var row = list.ContainerFromIndex(list.SelectedIndex)!;
                    Check(row.IsFocused && row.TranslatePoint(default, host) is { } position &&
                        position.Y >= 0 && position.Y + row.Bounds.Height <= host.Bounds.Height + 1,
                        "Returning from queued reviews reveals the selected catalog result after resizing.");
                    body.Offset = new Vector(0, 95);
                    Layout();
                    var catalogPosition = body.Offset.Y;
                    vm.CurrentPackage = nextPackage;
                    Layout();
                    vm.CurrentPackage = null;
                    Layout();
                    Check(catalogPosition > 0 && Math.Abs(body.Offset.Y - catalogPosition) < 1 && row.IsFocused,
                        "Returning to an unchanged catalog retains its scroll position.");
                    vm.CurrentPackage = nextPackage;
                    Layout();
                    vm.OfficialApps = [first];
                    vm.CurrentPackage = null;
                    Layout();
                    Check(search.IsFocused && vm.NoOfficialMatches && vm.SelectedOfficialApp is null,
                        "A vanished result returns focus to the retained query without selecting a hidden app.");
                    var outside = new Button { Content = "Other window" };
                    host.Content = null;
                    host.Content = new Grid { Children = { view, outside } };
                    Layout();
                    search.Focus();
                    vm.IsBusy = true;
                    outside.Focus();
                    vm.CurrentPackage = nextPackage;
                    vm.IsBusy = false;
                    Layout();
                    Check(outside.IsFocused, "A background review cannot take focus from another surface.");
                    vm.CurrentPackage = null;
                    Layout();
                    Check(outside.IsFocused, "Returning to a background catalog does not steal focus.");
                    Console.WriteLine("PASS installer review and narrow footer " + language);
                }
                finally { vm.CurrentPackage = null; host.Close(); }
            }
        }
        finally { settings.Language = original; }
    }
}
