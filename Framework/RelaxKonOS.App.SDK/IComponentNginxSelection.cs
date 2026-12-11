using System.Collections.ObjectModel;
using System.Windows.Input;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.AppSDK;

/// <summary>Current Nginx selection and the operations authorized by the desktop workspace.</summary>
public interface IComponentNginxSelection
{
    ISystemLanguage Language { get; }
    Func<string, string> Labels { get; }
    ObservableCollection<WebServerDto> Servers { get; }
    ObservableCollection<WebServerIntegrationCandidateDto> IntegrationCandidates { get; }
    WebServerDto? SelectedServer { get; set; }
    WebServerIntegrationCandidateDto? SelectedIntegrationCandidate { get; set; }
    bool IsWindowsServer { get; }
    bool HasOperationActivity { get; }
    string OperationText { get; }
    string StatusText { get; }
    ICommand RefreshCommand { get; }
    ICommand DiscoverCommand { get; }
    ICommand SelectCurrentNginxCommand { get; }
    ICommand IntegrateCommand { get; }
    ICommand UninstallManagedCommand { get; }
}
