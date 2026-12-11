using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Localization;

namespace RelaxKonOS.Client.Apps.ProxyServer;

public partial class ProxyServerRuntimeViewModel : IComponentRuntimePanel
{
    public ISystemLanguage Language => App.Services.GetRequiredService<Services.LocalizationService>();
    public Func<string, string> Labels => key => LocalizedText.Get(key, $"[missing: {key}]");
    IEnumerable<IComponentRuntimeRelease> IComponentRuntimePanel.Releases => Releases;
    IEnumerable<IComponentRuntimeRelease> IComponentRuntimePanel.Updates => Updates;
    IComponentRuntimeRelease? IComponentRuntimePanel.SelectedRelease
    {
        get => SelectedRelease;
        set => SelectedRelease = value as RuntimeReleaseOption;
    }

    ICommand IComponentRuntimePanel.ActCommand => ActCommand;
    string IComponentRuntimePanel.ActionText => ActionText.Resolve();
    string IComponentRuntimePanel.ActiveRevisionText => ActiveRevisionText.Resolve();
    ICommand IComponentRuntimePanel.CancelDownloadCommand => CancelDownloadCommand;
    string IComponentRuntimePanel.CatalogProblem => CatalogProblem.Resolve();
    string IComponentRuntimePanel.CatalogText => CatalogText.Resolve();
    ICommand IComponentRuntimePanel.CloseRecoveryCommand => CloseRecoveryCommand;
    ICommand IComponentRuntimePanel.CompensateRecoveryCommand => CompensateRecoveryCommand;
    string IComponentRuntimePanel.DependencyText => DependencyText.Resolve();
    ICommand IComponentRuntimePanel.EmergencyStopCommand => EmergencyStopCommand;
    string IComponentRuntimePanel.EnvironmentDiskSpaceText => EnvironmentDiskSpaceText.Resolve();
    string IComponentRuntimePanel.EnvironmentFileSystemText => EnvironmentFileSystemText.Resolve();
    string IComponentRuntimePanel.EnvironmentKernelText => EnvironmentKernelText.Resolve();
    string IComponentRuntimePanel.EnvironmentPlatformText => EnvironmentPlatformText.Resolve();
    string IComponentRuntimePanel.EnvironmentServiceHostText => EnvironmentServiceHostText.Resolve();
    string IComponentRuntimePanel.EnvironmentWarning => EnvironmentWarning.Resolve();
    string IComponentRuntimePanel.InstallModeText => InstallModeText.Resolve();
    string IComponentRuntimePanel.InstalledReleasesText => InstalledReleasesText.Resolve();
    string IComponentRuntimePanel.MeasuredVersionText => MeasuredVersionText.Resolve();
    string IComponentRuntimePanel.OperationText => OperationText.Resolve();
    string IComponentRuntimePanel.OutcomeText => OutcomeText.Resolve();
    string IComponentRuntimePanel.OwnershipText => OwnershipText.Resolve();
    string IComponentRuntimePanel.PendingText => PendingText.Resolve();
    string IComponentRuntimePanel.PlanText => PlanText.Resolve();
    string IComponentRuntimePanel.PublishedConfigurationText => PublishedConfigurationText.Resolve();
    string IComponentRuntimePanel.RecoveryChangeText => RecoveryChangeText.Resolve();
    string IComponentRuntimePanel.RecoveryOperationText => RecoveryOperationText.Resolve();
    string IComponentRuntimePanel.RecoveryOriginalProblem => RecoveryOriginalProblem.Resolve();
    string IComponentRuntimePanel.RecoveryProblem => RecoveryProblem.Resolve();
    string IComponentRuntimePanel.RecoveryServiceText => RecoveryServiceText.Resolve();
    string IComponentRuntimePanel.RecoveryStageText => RecoveryStageText.Resolve();
    string IComponentRuntimePanel.RecoveryText => RecoveryText.Resolve();
    ICommand IComponentRuntimePanel.RefreshCatalogCommand => RefreshCatalogCommand;
    ICommand IComponentRuntimePanel.RefreshSourcesCommand => RefreshSourcesCommand;
    string IComponentRuntimePanel.ReleaseCountText => ReleaseCountText.Resolve();
    ICommand IComponentRuntimePanel.RetryRecoveryCommand => RetryRecoveryCommand;
    string IComponentRuntimePanel.RuntimeProblemText => RuntimeProblemText.Resolve();
    string IComponentRuntimePanel.SourceSummary => SourceSummary.Resolve();
    string IComponentRuntimePanel.TargetText => TargetText.Resolve();
    ICommand IComponentRuntimePanel.UninstallDeleteDataCommand => UninstallDeleteDataCommand;
    ICommand IComponentRuntimePanel.UninstallKeepDataCommand => UninstallKeepDataCommand;
}
