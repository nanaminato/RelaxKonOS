using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using RelaxKonOS.Protocol.ManagedRuntimes;

namespace RelaxKonOS.AppSDK;

public enum ComponentRuntimeSection { Details, Updates, Sources, Tasks }

public interface IComponentRuntimeContext : INotifyPropertyChanged
{
    IComponentRuntimePanel? DetailRuntime { get; }
    ComponentRuntimeSection RuntimeSection { get; }
    bool ShowTaskDomainProgress { get; }
}

/// <summary>Runtime state and host-authorized commands for the Component Center presentation.</summary>
public interface IComponentRuntimePanel
{
    ISystemLanguage Language { get; }
    Func<string, string> Labels { get; }
    IEnumerable<IComponentRuntimeRelease> Updates { get; }
    ICommand ActCommand { get; }
    string ActionText { get; }
    string ActiveRevisionText { get; }
    bool CanAct { get; }
    bool CanCancelDownload { get; }
    bool CanCloseRecovery { get; }
    bool CanCompensateRecovery { get; }
    bool CanEmergencyStop { get; }
    bool CanManage { get; }
    bool CanRefreshCatalog { get; }
    bool CanRefreshSources { get; }
    bool CanRetryRecovery { get; }
    bool CanUninstall { get; }
    ICommand CancelDownloadCommand { get; }
    string CatalogProblem { get; }
    string CatalogText { get; }
    ICommand CloseRecoveryCommand { get; }
    ICommand CompensateRecoveryCommand { get; }
    string DependencyText { get; }
    ICommand EmergencyStopCommand { get; }
    string EnvironmentDiskSpaceText { get; }
    string EnvironmentFileSystemText { get; }
    string EnvironmentKernelText { get; }
    string EnvironmentPlatformText { get; }
    string EnvironmentServiceHostText { get; }
    string EnvironmentWarning { get; }
    bool HasActiveOperation { get; }
    bool HasCatalogProblem { get; }
    bool HasDependencyBlock { get; }
    bool HasEnvironment { get; }
    bool HasEnvironmentWarning { get; }
    bool HasPlanText { get; }
    bool HasRecoveryServiceProblem { get; }
    bool HasReleases { get; }
    bool HasRuntimeProblem { get; }
    bool HasSources { get; }
    bool IncludePrerelease { get; set; }
    string InstallModeText { get; }
    string InstalledReleasesText { get; }
    bool IsBusy { get; }
    bool IsOperationIndeterminate { get; }
    string MeasuredVersionText { get; }
    bool NeedsRecovery { get; }
    int OperationProgress { get; }
    string OperationText { get; }
    string OutcomeText { get; }
    string OwnershipText { get; }
    string PendingText { get; }
    string PlanText { get; }
    string PublishedConfigurationText { get; }
    string RecoveryChangeText { get; }
    string RecoveryOperationText { get; }
    string RecoveryOriginalProblem { get; }
    string RecoveryProblem { get; }
    string RecoveryServiceText { get; }
    string RecoveryStageText { get; }
    string RecoveryText { get; }
    ICommand RefreshCatalogCommand { get; }
    ICommand RefreshSourcesCommand { get; }
    string ReleaseCountText { get; }
    IEnumerable<IComponentRuntimeRelease> Releases { get; }
    ICommand RetryRecoveryCommand { get; }
    string RuntimeProblemText { get; }
    IComponentRuntimeRelease? SelectedRelease { get; set; }
    RuntimeSourceView? SelectedSource { get; set; }
    string SourceSummary { get; }
    ObservableCollection<RuntimeSourceView> Sources { get; }
    string TargetText { get; }
    ICommand UninstallDeleteDataCommand { get; }
    ICommand UninstallKeepDataCommand { get; }
}

public interface IComponentRuntimeRelease
{
    string Version { get; }
    string Published { get; }
    bool IsInstalled { get; }
    bool HasBlocked { get; }
    string ChannelLabel { get; }
    string TrustLabel { get; }
    string SupportLabel { get; }
    string EvidenceLabel { get; }
    string Blocked { get; }
}
