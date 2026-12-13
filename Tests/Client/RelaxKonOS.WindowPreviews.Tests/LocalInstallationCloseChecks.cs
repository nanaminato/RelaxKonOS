using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.UI.SshFiles.Views;
using RelaxKonOS.UI.ServerInstallation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.ViewModels.ServerCenter;
using RelaxKonOS.Client.Views.Login;

internal static class LocalInstallationCloseChecks
{
    public static void Run()
    {
        var localization = new LoginLocalizationService(new LocalLanguageStore());
        var center = new ServerCenterViewModel(null!, null!, null!, null!, null!, null!, null!, localization);
        // Any accidental installation would fail instead of invoking a real launcher.
        var installer = new LocalWindowsServerInstaller(null!, null!, null!);
        var property = typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!;
        var previous = (IServiceProvider?)property.GetValue(null);
        var services = new ServiceCollection().AddSingleton(localization).AddSingleton(center).AddSingleton(installer);
        // The wizard's XAML resolves its labels through LocExtension, which asks the host service
        // provider for the client LocalizationService. This check swaps the host provider for a
        // minimal one, so the host's instance has to be carried over or the XAML fails to load.
        services.AddSingleton(previous?.GetService<LocalizationService>()
            ?? new LocalizationService(new ShellSettings(null!), new SshDesktopSession(null!, new ShellSettings(null!))));
        using var provider = services.BuildServiceProvider();
        property.SetValue(null, provider);
        try
        {
            if (OperatingSystem.IsWindows()) VerifyUninstallPreview(installer, localization);
            var window = new LocalServerInstallationWindow();
            window.Show();
            OpenWizard(window, localization);
            var wizard = (ServerInstallationWizardViewModel)((Control)window.Content!).DataContext!;
            Check(!wizard.HasDraftChanges, "Local mode selection establishes the initial draft baseline.");
            wizard.CertificatePassword = "temporary";
            var cancel = wizard.CancelCommand.ExecuteAsync(null);
            Confirmation(window).NoCommand.Execute(null);
            PumpUntil(() => cancel.IsCompleted);
            Check(window.Content is ServerInstallationWizardView && wizard.CertificatePassword == "temporary",
                "Local cancel confirmation preserves the original wizard and password.");
            cancel = wizard.CancelCommand.ExecuteAsync(null);
            Confirmation(window).YesCommand.Execute(null);
            PumpUntil(() => cancel.IsCompleted);
            Check(window.Content is not ServerInstallationWizardView && wizard.CertificatePassword.Length == 0,
                "Confirmed local discard returns to management and clears the password.");
            OpenWizard(window, localization);
            var fresh = (ServerInstallationWizardViewModel)((Control)window.Content!).DataContext!;
            Check(!ReferenceEquals(fresh, wizard) && !fresh.HasDraftChanges && fresh.CertificatePassword.Length == 0,
                "Reopening local installation creates a fresh draft.");
            fresh.ServerPortText = "invalid";
            fresh.IsBusy = true;
            window.Close();
            Check(window.IsVisible && !window.OwnedWindows.Any(), "Busy local installation blocks native title-bar close.");
            fresh.IsBusy = false;
            window.Close();
            Confirmation(window).NoCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Check(window.IsVisible && fresh.ServerPortText == "invalid", "Canceling native close retains invalid input.");
            fresh.CertificatePassword = "temporary";
            var veto = true;
            var closeAttempts = 0;
            window.Closing += (_, args) => { closeAttempts++; if (veto) args.Cancel = true; };
            window.Close();
            Confirmation(window).YesCommand.Execute(null);
            PumpUntil(() => closeAttempts >= 2);
            Check(window.IsVisible && fresh.CertificatePassword == "temporary",
                "Another close veto retains secrets when the native window remains open.");
            veto = false;
            window.Close();
            Check(window.OwnedWindows.Count == 1, "A previous approved close cannot bypass later draft protection.");
            Confirmation(window).YesCommand.Execute(null);
            PumpUntil(() => !window.IsVisible);
            Check(fresh.CertificatePassword.Length == 0, "Confirmed native close clears secrets and closes the owner.");
        }
        finally { property.SetValue(null, previous); }
        Console.WriteLine("Local installation close checks passed.");
    }
    private static void VerifyUninstallPreview(LocalWindowsServerInstaller installer, LoginLocalizationService localization)
    {
        var fixture = Directory.CreateTempSubdirectory("local-review-");
        var id = ServerInstallationId.NewId();
        var program = Directory.CreateDirectory(Path.Combine(fixture.FullName, "program")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(fixture.FullName, "data")).FullName;
        var snapshot = new ServerHostSnapshotDto(id, true, ServerInstallMode.WindowsSystem,
            "fixture", null, program, data, null, false, null, [], DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(data, "install-state.json"), System.Text.Json.JsonSerializer.Serialize(
            new { schemaVersion = 1, installed = true, mode = "windowsSystem", version = "fixture",
                installationId = id, installRoot = program, dataRoot = data }));
        var window = new LocalServerMaintenanceWindow(ServerDeploymentKind.Uninstall, snapshot, installer, localization);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            T Control<T>(string name) where T : Control =>
                window.GetVisualDescendants().OfType<T>().Single(element => element.Name == name);
            var check = Control<Button>("CheckUninstallImpact");
            var remove = Control<CheckBox>("RemoveServerData");
            var confirm = Control<CheckBox>("ConfirmDeleteServerData");
            var summary = Control<TextBlock>("UninstallPreviewSummary");
            string Text(string key) => localization.Get("uninstall_preview." + key, "missing");
            Check(Text("check") != "missing" && AutomationProperties.GetName(check) == Text("check")
                && summary.Text == Text("Idle") && !confirm.IsVisible, "Opening uninstall does not begin a check or confirm deletion.");
            void Read()
            {
                check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                PumpUntil(() => check.IsEnabled);
            }
            Read();
            Check(summary.Text!.Contains(Text("Retain")) && remove.IsChecked != true, "Read-only preview preserves local retention.");
            remove.IsChecked = true;
            Check(summary.Text == Text("Stale") && confirm.IsVisible && confirm.IsChecked != true,
                "Changing retention invalidates evidence and requires separate confirmation.");
            Read();
            Read();
            Check(summary.Text!.Contains(Text("implicit")) && summary.Text.Contains("smb,nginx,frp,mihomo")
                && !summary.Text.Contains(fixture.FullName) && confirm.IsChecked != true && installer.LastOperationId is null,
                "Two refreshes show implicit cleanup without recording an operation or confirming deletion.");
            for (var i = 0; i < 2; i++)
            {
                check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Control<Button>("CancelUninstallPreview").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Check(summary.Text == Text("Idle") && check.IsEnabled && confirm.IsChecked != true,
                    "Cancelling a preview never approves uninstall.");
            }
        }
        finally
        {
            window.Close();
            fixture.Delete(recursive: true);
        }
    }

    private static void OpenWizard(LocalServerInstallationWindow window, LoginLocalizationService localization)
    {
        Dispatcher.UIThread.RunJobs();
        var label = localization.Get("login.local_manage_install", "Install / update");
        window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == label)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
    private static ConfirmDialogViewModel Confirmation(Window owner)
        => (ConfirmDialogViewModel)((Control)owner.OwnedWindows.Single().Content!).DataContext!;
    private static void PumpUntil(Func<bool> condition)
    {
        if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return condition(); }, 2000))
            throw new Exception("Native draft transition did not complete.");
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
}
