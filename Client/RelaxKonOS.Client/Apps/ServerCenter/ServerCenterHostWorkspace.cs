using RelaxKonOS.UI.ServerInstallation;
using RelaxKonOS.UI.SshFiles;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Threading;
using RelaxKonOS.Client.Services.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.ViewModels.ServerCenter;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services;
using RelaxKonOS.WindowManager;
using RelaxKonOS.Core.Primitives;
using Size = RelaxKonOS.Core.Primitives.Size;
using SshFileBrowserView = RelaxKonOS.UI.SshFiles.Views.SshFileBrowserView;

namespace RelaxKonOS.Client.Apps.ServerCenter;

internal sealed class ServerCenterHostWorkspace(IServiceProvider services, IWindowManager windowManager)
    : IServerCenterPackageWorkspace
{
    public void Open(Func<IServerCenterWorkspacePresentation, ManagedWindow> showWindow,
        Func<ServerRollbackReview, ModalDialog<bool>, Func<string, Binding>, Control> createRollbackConfirmation,
        ServerCenterManagementViewFactory createManagementView,
        Func<string, string, Action, Control> createHostAddressesView)
    {
        var sshSession = services.GetRequiredService<SshDesktopSession>();
        var language = services.GetRequiredService<ISystemLanguage>();
        UsageMemoryScope CapturePickerMemory() => UsageMemoryStore.CaptureServices(services);
        var viewModel = services.GetRequiredService<ServerCenterViewModel>();
        var window = showWindow(viewModel);
        viewModel.ConfirmRollbackAsync = review => windowManager.ShowDialogAsync<bool>(window, viewModel.RollbackText,
            dialog => createRollbackConfirmation(review, dialog,
                key => (Binding)new RelaxKonOS.Client.Localization.LocExtension(key).ProvideValue(null!)),
            new Size(560, 420));
        viewModel.ShowManagementDialogAsync = async section =>
        {
            // Opening the dialog runs after the page probed the host over SSH, which takes a
            // network round trip. The user can close this workspace in the meantime (Alt+F4,
            // taskbar preview, window overview), so the captured window is re-checked here
            // instead of assuming the probe returned to a live desktop.
            if (!windowManager.Windows.Contains(window)) return;
            await windowManager.ShowDialogAsync<bool>(window,
                section switch { "components" => viewModel.ComponentsText, "settings" => viewModel.SettingsText, "repair" => viewModel.RepairText, "uninstall" => viewModel.UninstallText, _ => viewModel.InstallationInfoTitle },
                dialog => CreateManagementDialog(viewModel, section, dialog, language, CapturePickerMemory, createManagementView),
                new Size(640, 600));
        };
        viewModel.ShowInstallationWizardAsync = () => windowManager.ShowDialogAsync<bool>(window, viewModel.DeployText,
            dialog => CreateInstallationWizard(dialog,
                new ServerInstallationWizardViewModel(viewModel, () => dialog.Close(true),
                    async () => { await dialog.CancelAsync(); return dialog.Result.IsCompleted; },
                    () => dialog.ShowDialogAsync<string?>(
                        viewModel.Text("server_center.wizard.choose_server_bundle", "Browse server files"),
                        picker => new SshFileBrowserView(sshSession, language, new SshTransferPicker(CapturePickerMemory), selectPackage: path => picker.Close(path),
                            cancelPicker: picker.Cancel),
                        new Size(860, 580)),
                    async () =>
                    {
                        var addresses = await viewModel.GetHostIpAddressesAsync();
                        if (addresses is null) return;
                        await dialog.ShowDialogAsync<bool>(
                            viewModel.Text("server_center.host_addresses_title", "Host IP addresses"),
                            addressDialog => createHostAddressesView(
                                addresses.Count == 0
                                    ? viewModel.Text("server_center.host_addresses_empty", "No IP addresses were reported by this host.")
                                    : string.Join(Environment.NewLine, addresses),
                                viewModel.CloseText, () => addressDialog.Close(true)), new Size(440, 280));
                    }), (storage, options, purpose) => UsageFilePicker.OpenFilePickerAsync(storage, options, CapturePickerMemory(), purpose)),
            new Size(620, 480));
        _ = viewModel.LoadAsync();
    }

    internal static Control CreateManagementDialog(ServerCenterViewModel viewModel, string section, ModalDialog<bool> dialog,
        ISystemLanguage language, Func<UsageMemoryScope> capturePickerMemory, ServerCenterManagementViewFactory createView)
    {
        var view = createView(viewModel, section, dialog.Cancel,
            () => viewModel.BrowseRepairPackageAsync(session => dialog.ShowDialogAsync<string?>(
                viewModel.BrowseRepairPackageText,
                picker => new SshFileBrowserView(session, language, new SshTransferPicker(capturePickerMemory),
                    selectPackage: path => picker.Close(path), cancelPicker: picker.Cancel),
                new RelaxKonOS.Core.Primitives.Size(860, 580))));
        var hostId = viewModel.SelectedHost?.HostId;
        if (section == "uninstall")
            view.DetachedFromVisualTree += (_, _) => viewModel.CloseUninstallPreview();
        var configuration = CurrentConfiguration();
        var repair = CurrentRepair();
        var uninstall = CurrentUninstall();

        (string, bool, bool, bool, FileAccessOption?, string) CurrentConfiguration() =>
            (viewModel.ConfigurationPort, viewModel.ConfigurationLan, viewModel.ConfigurationGuardian,
                viewModel.ConfigurationAutoStart, viewModel.ConfigurationFileAccess, viewModel.ConfigurationFileRoots);
        (bool, bool, string, string) CurrentRepair() =>
            (viewModel.MaintenanceAddFirewallRule, viewModel.RepairLanCertificate,
                viewModel.RepairCertificateIdentities, viewModel.RepairPackagePath);
        (bool, bool, bool, bool, bool, bool) CurrentUninstall() =>
            (viewModel.RemoveSmb, viewModel.RemoveNginx, viewModel.RemoveFrp, viewModel.RemoveMihomo, viewModel.KeepGuardian, viewModel.DeleteServerData);

        void AcceptConfiguration() => configuration = CurrentConfiguration();
        if (section is "settings" or "components")
        {
            viewModel.ConfigurationApplied += AcceptConfiguration;
            view.DetachedFromVisualTree += (_, _) => viewModel.ConfigurationApplied -= AcceptConfiguration;
        }
        bool HasChanges() => section switch
        {
            "settings" or "components" => configuration != CurrentConfiguration(),
            "repair" => repair != CurrentRepair(),
            "uninstall" => uninstall != CurrentUninstall(),
            _ => false
        };
        void Discard()
        {
            if (viewModel.SelectedHost?.HostId != hostId) return;
            if (section is "settings" or "components")
                (viewModel.ConfigurationPort, viewModel.ConfigurationLan, viewModel.ConfigurationGuardian,
                    viewModel.ConfigurationAutoStart, viewModel.ConfigurationFileAccess, viewModel.ConfigurationFileRoots) = configuration;
            else if (section == "repair")
                (viewModel.MaintenanceAddFirewallRule, viewModel.RepairLanCertificate,
                    viewModel.RepairCertificateIdentities, viewModel.RepairPackagePath) = repair;
            else if (section == "uninstall")
                (viewModel.RemoveSmb, viewModel.RemoveNginx, viewModel.RemoveFrp, viewModel.RemoveMihomo, viewModel.KeepGuardian, viewModel.DeleteServerData) = uninstall;
        }
        dialog.CanCancelAsync = () => DraftDialogGuard.CanCancelAsync(dialog, () => viewModel.IsBusy, HasChanges, Discard);
        return view;
    }

    internal static ServerInstallationWizardView CreateInstallationWizard(ModalDialog<bool> dialog,
        ServerInstallationWizardViewModel model, ServerInstallationFilePicker pickFile)
    {
        DraftDialogGuard.Attach(dialog, () => model.IsBusy || model.Progress.IsBusy, () => model.HasDraftChanges);
        _ = ClearSecretsAfterCloseAsync(dialog, model);
        return new ServerInstallationWizardView(model, pickFile);
    }

    private static async Task ClearSecretsAfterCloseAsync(ModalDialog<bool> dialog, ServerInstallationWizardViewModel model)
    {
        await dialog.Result;
        await Dispatcher.UIThread.InvokeAsync(model.ClearSecrets);
    }

}
