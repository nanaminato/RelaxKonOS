using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.App.Docker;

public sealed partial class DockerProxyStatusViewModel(IServerDockerResources resources, DockerText text) : ObservableObject
{
    private DockerProxyStatusDto? _status;
    private string? _loadError;
    [ObservableProperty] private bool _isLoading;
    public bool HasStatus => _status is not null;
    public string EffectiveHttp => DisplayAddress(_status?.EffectiveHttpProxy);
    public string EffectiveHttps => DisplayAddress(_status?.EffectiveHttpsProxy);
    public string EffectiveBypass => _status?.EffectiveNoProxy ?? string.Empty;
    public string DesktopBypass => _status?.DesktopProxy?.NoProxy ?? string.Empty;
    public bool HasEffectiveProxy => EffectiveHttp.Length > 0 || EffectiveHttps.Length > 0;
    public bool HasEffectiveBypass => !string.IsNullOrWhiteSpace(EffectiveBypass);
    public bool HasDesktopBypass => !string.IsNullOrWhiteSpace(DesktopBypass);

    private static string DisplayAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return string.Empty;
        if (!address.Contains('@')) return address;
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Host.Length > 0)
            return uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
        return "•••";
    }

    public DockerText Labels => new(text.Get);
    public bool HasDesktopProxy => _status?.DesktopProxy is not null;
    public string DesktopProxyHttp => DisplayAddress(_status?.DesktopProxy?.HttpProxy);
    public string DesktopProxyHttps => DisplayAddress(_status?.DesktopProxy?.HttpsProxy);
    public string DesktopSettingsPath => _status?.DesktopProxy?.SettingsPath ?? string.Empty;
    public string DesktopProxyModeText => _status?.DesktopProxy is { } desktop
        ? text.Get(desktop.IsManual ? "docker.proxy.desktop.mode.manual" : "docker.proxy.desktop.mode.system")
        : string.Empty;
    public string EngineLayerText => DescribeLayer(DockerProxyTarget.Engine);
    public string BuildLayerText => DescribeLayer(DockerProxyTarget.Build);
    public string ProblemText => _loadError is null
        ? string.Empty
        : text.Format("docker.proxy.status.load_failed", _loadError);
    public bool HasProblem => _loadError is not null;

    public void RefreshLocalization() => OnPropertyChanged(string.Empty);

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        _loadError = null;
        OnPropertyChanged(nameof(HasProblem));
        try
        {
            _status = await resources.GetProxyStatusAsync();
            _loadError = null;
        }
        catch (Exception exception)
        {
            _status = null;
            _loadError = text.Error(exception);
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(string.Empty);
        }
    }

    private string DescribeLayer(DockerProxyTarget target)
    {
        if (_status is null) return string.Empty;
        var layer = _status.Layers.FirstOrDefault(candidate => candidate.Target == target);
        if (layer is null) return text.Get("docker.proxy.layer.state.unknown");
        var parts = new List<string> { text.Get(DockerProxyLayerLabels.StateKey(layer.State)) };
        if (layer.ProblemCode.Length > 0) parts.Add(text.Get(layer.ProblemCode));
        if (layer.Detail.Length > 0) parts.Add(text.Get(layer.Detail));
        return string.Join(" · ", parts);
    }
}

public static class DockerProxyLayerLabels
{
    public static string StateKey(DockerProxyLayerState state) => state switch
    {
        DockerProxyLayerState.Disabled => "docker.proxy.layer.state.disabled",
        DockerProxyLayerState.Applied => "docker.proxy.layer.state.applied",
        DockerProxyLayerState.RestartRequired => "docker.proxy.layer.state.restart_required",
        DockerProxyLayerState.Unsupported => "docker.proxy.layer.state.unsupported",
        _ => "docker.proxy.layer.state.failed",
    };
}
