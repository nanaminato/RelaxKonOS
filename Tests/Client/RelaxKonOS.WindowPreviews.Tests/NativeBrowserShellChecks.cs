using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using RelaxKonOS.App.Browser.ViewModels;
using RelaxKonOS.App.Browser.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Example.Windows11DesktopShell.ViewModels;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.WindowManager;

internal static class NativeBrowserShellChecks
{
    public static void Run(Uri page, string mode)
    {
        if (!page.IsLoopback || page.Scheme != Uri.UriSchemeHttp)
            throw new ArgumentException("This check requires a loopback HTTP page.");
        var theme = mode switch
        {
            "light" => ThemeKind.Light,
            "dark" => ThemeKind.Dark,
            _ => throw new ArgumentException("Expected light or dark.")
        };
        NativeShellScaleChecks.RunNative(() => NativeShellScaleChecks.VerifyAsync(false, theme,
            async (host, windows, coordinator, vm, shell) =>
            {
                var model = new BrowserViewModel(DispatchProxy.Create<IBrowserData, HeaderPreviewPermissions>());
                var view = new BrowserMainView { DataContext = model };
                var owner = windows.Create(new WindowCreateOptions(new AppId("test.native"), "Browser", view,
                    new RelaxKonOS.Core.Primitives.Rect(8, 8, 680, 400)));
                try
                {
                    await Task.Delay(250);
                    model.NavigateCommand.Execute(page.AbsoluteUri);
                    var destination = new Uri(page, "/complete");
                    for (var i = 0; i < 100 && (model.SelectedTab?.Source != destination || model.SelectedTab.IsLoading); i++)
                        await Task.Delay(80);
                    var tab = model.SelectedTab;
                    if (tab?.Source != destination || tab.IsLoading) throw new Exception("Browser did not finish navigation.");
                    var layer = view.GetVisualDescendants().OfType<RelaxKonOS.UI.NativeSurfaceLayer>().Single();
                    var probe = layer.PointToScreen(new Point(layer.Bounds.Width / 2, layer.Bounds.Height * 0.2));
                    model.AddressText = "unsubmitted address";
                    async Task CheckPage(string stage, bool covered)
                    {
                        await Task.Delay(200);
                        for (var attempt = 0; attempt < 30; attempt++)
                        {
                            var pixel = NativeWindowPixel.SampleWindow(host, probe);
                            if (pixel is not null && (pixel == 0x00ff00) != covered && layer.IsEffectivelyVisible != covered)
                            {
                                if (tab != model.SelectedTab || tab.IsLoading || tab.Source != destination ||
                                    model.AddressText != "unsubmitted address")
                                    throw new Exception($"{stage} replaced the page or address draft.");
                                Console.WriteLine($"PASS {theme} {shell.Descriptor.Id} {stage}");
                                return;
                            }
                            await Task.Delay(60);
                        }
                        throw new Exception($"{shell.Descriptor.Id} {stage} visibility mismatch at {probe}");
                    }

                    await CheckPage("page", false);
                    await NativeShellScaleChecks.CheckConnectionPanelAsync(host, probe, CheckPage);
                    var launcher = shell.View.GetVisualDescendants().OfType<Button>().Last(button =>
                        button.Name == "StartButton" || ReferenceEquals(button.Command, vm.ToggleStartCommand));
                    if (shell is RelaxKonOS.Client.Views.Shell.WindowsLikeDesktopShell)
                    {
                        probe = layer.PointToScreen(new Point(110, layer.Bounds.Height - 30));
                        await NativeShellScaleChecks.CheckNativePreviewAsync(host, shell, vm, owner, probe, CheckPage);
                    }
                    await NativeShellScaleChecks.ClickAsync(host, launcher);
                    var external = shell.View.DataContext as Windows11ShellViewModel;
                    if (!(external?.IsStartOpen ?? vm.IsStartOpen)) throw new Exception("Launcher did not open.");
                    await CheckPage("launcher", true);
                    if (external != null) external.CloseFlyoutsCommand.Execute(null);
                    else vm.CloseStartCommand.Execute(null);
                    await CheckPage("launcher dismissed", false);
                    if (external != null)
                    {
                        probe = layer.PointToScreen(new Point(layer.Bounds.Width * 0.8, layer.Bounds.Height * 0.8));
                        await CheckPage("before quick settings", false);
                        await NativeShellScaleChecks.ClickAsync(host, shell.View.FindControl<Button>("QuickSettingsButton")!);
                        var panel = shell.View.FindControl<Border>("QuickPanel")!;
                        if (!external.IsQuickSettingsOpen || !new Rect(panel.Bounds.Size).Contains(panel.PointToClient(probe)))
                            throw new Exception("Quick settings did not cover the probe.");
                        await CheckPage("quick settings", true);
                        external.CloseFlyoutsCommand.Execute(null);
                        await CheckPage("quick settings dismissed", false);
                    }
                    if (!coordinator.ShowOverview()) throw new Exception("Overview unavailable.");
                    await CheckPage("overview", true);
                    coordinator.HideOverview();
                    await CheckPage("overview dismissed", false);
                    await NativeShellScaleChecks.CheckFullScreenSwitchAsync(windows, coordinator, owner, layer, point => probe = point, CheckPage);
                }
                finally
                {
                    view.ClosePlatformBrowser();
                    windows.ForceClose(owner);
                }
            }));
    }
}
