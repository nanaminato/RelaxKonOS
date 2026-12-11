using RelaxKonOS.Client.Apps.Docker;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

public sealed class NetworkPageViewModel : SettingsPageViewModel
{
    public NetworkPageViewModel(ShellSettings settings, ISettingsPageContentFactory pages,
        ISettingsSessionOverview source, LocalizationService localization,
        IRemoteDockerClient docker, HostNetworkEditorViewModel hostNetwork) : base(settings, null)
    {
        HostNetwork = hostNetwork;
        OutboundProxy = new DockerProxyViewModel(docker);
        Editor = pages.CreateNetwork(source, localization, localization.Get, hostNetwork, OutboundProxy);
    }

    public HostNetworkEditorViewModel HostNetwork { get; }
    public DockerProxyViewModel OutboundProxy { get; }
    public ISettingsNetworkEditor Editor { get; }
    public override string Route => "network";
    public override string DisplayNameKey => "settings.page.network";
    public override string DisplayName => "Network";
    public override object Presentation => Editor;
    public Task LoadOutboundProxyAsync() => OutboundProxy.LoadAsync();

    protected override void DisposeCore()
    {
        Editor.Dispose();
        HostNetwork.Dispose();
    }
}
