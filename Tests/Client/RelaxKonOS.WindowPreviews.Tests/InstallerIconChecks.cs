using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Core.Applications;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Apps.AppInstaller.ViewModels;
using RelaxKonOS.Client.Apps.AppInstaller.Views;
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
                    var sources = view.FindControl<WrapPanel>("Sources")!;
                    var body = view.FindControl<ScrollViewer>("Body")!;
                    var install = view.FindControl<Button>("Install")!;
                    var skip = view.FindControl<Button>("Skip")!;
                    Check(sources.IsEffectivelyVisible && !install.IsEffectivelyVisible, "Package sources should appear before review.");
                    vm.Status = "previous";
                    vm.RequestServerPackagesAsync = () => Task.FromResult<IReadOnlyList<string>>([]);
                    vm.ChooseServerCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                    Check(vm.Status.ToString() == "previous" && !vm.IsBusy, "Cancelling source selection cannot start a download.");
                    vm.Status = default;
                    var manifest = new DeveloperPackageManifest("test.preview", "Studio", "2.1.0", "lib/sample.dll",
                        "Sample.App", IconGlyph: "S", RequestedPermissions: [AppPermissions.ServerGitRead, AppPermissions.ServerFilesRead]);
                    vm.CurrentPackage = new AppPackageCandidate("sample.roapp", "Studio.roapp", manifest, "2.1.0", false);
                    Layout();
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
                    vm.CurrentPackage = vm.CurrentPackage with { InstalledVersion = "1.0.0", SourceName = "different.roapp" };
                    Layout();
                    Check(body.Offset.Y == 0 && !install.IsFocused && vm.ActionLabel == LocalizedText.Get("common.update"),
                        "A new package resets scroll and focus before the next decision.");
                    vm.IsBusy = true;
                    Check(!install.IsEffectivelyEnabled && !skip.IsEffectivelyEnabled, "Busy review must block both actions.");
                    vm.IsBusy = false;
                    vm.CurrentPackage = null;
                    Layout();
                    Check(sources.IsEffectivelyVisible && !install.IsEffectivelyVisible, "Leaving review returns to package sources.");
                    Console.WriteLine("PASS installer review and narrow footer " + language);
                }
                finally { vm.CurrentPackage = null; host.Close(); }
            }
        }
        finally { settings.Language = original; }
    }
}
