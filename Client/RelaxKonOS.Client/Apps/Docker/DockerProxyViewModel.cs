using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Docker;

/// <summary>
/// Host-wide outbound proxy settings editor. The preference configures the
/// machine's Docker daemon and the Server's own docker child processes, so it is not tied to the
/// signed-in user. Both layers are reported separately because they use unrelated host mechanisms.
/// </summary>
public sealed partial class DockerProxyViewModel(IRemoteDockerClient client) : ObservableObject, IOutboundProxyEditor
{
    /// <summary>
    /// Asked before a change that restarts the Docker daemon, which interrupts running containers.
    /// The page has no window of its own, so the host supplies the dialog.
    /// </summary>
    string IOutboundProxyEditor.StatusText => StatusText.Resolve();
    string IOutboundProxyEditor.ProblemText => ProblemText.Resolve();
    void IOutboundProxyEditor.RefreshLanguage()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ProblemText));
    }
    ICommand IOutboundProxyEditor.SaveCommand => SaveCommand;
    ICommand IOutboundProxyEditor.RefreshCommand => RefreshCommand;

    public Func<string, Task<bool>> RequestConfirmationAsync { get; set; } = _ => Task.FromResult(false);

    [ObservableProperty] private bool _isEnabled;
    [ObservableProperty] private bool _useManagedProxy;
    [ObservableProperty] private string _httpProxy = string.Empty;
    [ObservableProperty] private string _httpsProxy = string.Empty;
    [ObservableProperty] private string _noProxy = string.Empty;
    [ObservableProperty] private bool _applyToEngine = true;
    [ObservableProperty] private bool _applyToBuild = true;
    [ObservableProperty] private bool _applyToImageTags;
    [ObservableProperty] private bool _applyToRuntimeDownloads;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private string _managedProxyEndpoint = string.Empty;
    [ObservableProperty] private bool _isManagedProxyAvailable;
    [ObservableProperty] private string _platform = string.Empty;
    [ObservableProperty] private LocalizedStatus _engineLayerText;
    [ObservableProperty] private LocalizedStatus _buildLayerText;
    [ObservableProperty] private LocalizedStatus _effectiveText;
    [ObservableProperty] private LocalizedStatus _statusText;
    [ObservableProperty] private LocalizedStatus _problemText;

    /// <summary>Daemon layer state from the last status read, used to decide whether a write restarts Docker.</summary>
    private DockerProxyLayerState _engineLayerState = DockerProxyLayerState.Disabled;

    /// <summary>True when the managed proxy is the source, so the URL fields are not the operator's to edit.</summary>
    public bool UseCustomProxy
    {
        get => !UseManagedProxy;
        set => UseManagedProxy = !value;
    }
    /// <summary>Custom URLs are only meaningful while the proxy is on and not supplied by the runtime.</summary>
    public bool CanEditProxyUrls => IsEnabled && UseCustomProxy;
    /// <summary>True when a write will touch the daemon and therefore restart Docker.</summary>
    public bool RestartsDocker => (IsEnabled && ApplyToEngine) || IsEngineLayerInstalled;

    private bool IsEngineLayerInstalled => _engineLayerState is DockerProxyLayerState.Applied or DockerProxyLayerState.RestartRequired;

    private string _owner = "", _revision = "";
    private Guid? _pending;
    private DockerProxySettingsDto? _baseline;
    private DockerProxySettingsDto Draft => new(IsEnabled,
        UseManagedProxy ? DockerProxySource.ManagedProxy : DockerProxySource.Custom,
        HttpProxy, HttpsProxy, NoProxy, ApplyToEngine, ApplyToBuild, ApplyToImageTags, ApplyToRuntimeDownloads);
    private bool Idle => !IsLoading && !IsSaving;
    public bool CanEdit => Idle && _baseline is not null && _pending == null && _owner == client.ProxySession;
    private bool CanSave => CanEdit && Draft != _baseline && (!IsEnabled || !UseManagedProxy || IsManagedProxyAvailable);

    private void UpdateActions()
    {
        OnPropertyChanged(nameof(CanEdit));
        SaveCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
        ImportDesktopProxyCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
    }

    private void DraftChanged()
    {
        if (Idle) { StatusText = default; ProblemText = default; }
        SaveCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsLoadingChanged(bool value) => UpdateActions();
    partial void OnIsSavingChanged(bool value) => UpdateActions();
    partial void OnHttpProxyChanged(string value) => DraftChanged();
    partial void OnHttpsProxyChanged(string value) => DraftChanged();
    partial void OnNoProxyChanged(string value) => DraftChanged();
    partial void OnApplyToBuildChanged(bool value) => DraftChanged();
    partial void OnApplyToImageTagsChanged(bool value) => DraftChanged();
    partial void OnApplyToRuntimeDownloadsChanged(bool value) => DraftChanged();

    /// <summary>Reads the current preference. Called every time the page is opened.</summary>
    public async Task LoadAsync()
    {
        if (!Idle) return;
        IsLoading = true;
        try
        {
            if (_baseline is not null && Draft != _baseline &&
                !await RequestConfirmationAsync(LocalizedText.Get("settings.outbound_proxy.discard"))) return;
            StatusText = default;
            var owner = client.ProxySession;
            if (owner != _owner) _pending = null;
            if (_pending is Guid id)
            {
                var receipt = await client.GetProxyOperationAsync(id, owner);
                if (receipt.Phase is not ("verified" or "refused"))
                    throw new DockerProxyRequestException("docker.proxy.problem.request_failed");
                _pending = null;
            }
            var current = await client.GetProxyStatusAsync();
            if (owner != client.ProxySession || string.IsNullOrEmpty(owner)) return;
            _owner = owner;
            Apply(current);
            ProblemText = default;
        }
        catch (Exception)
        {
            _baseline = null;
            ProblemText = _pending == null ? LocalizedText.Ref("docker.proxy.status.load_failed",
                LocalizedText.Get("docker.proxy.problem.request_failed")) : LocalizedText.Ref("docker.proxy.problem.unknown_result");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task SaveAsync() => CanSave ? SubmitAsync(false) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task ClearAsync() => CanEdit ? SubmitAsync(true) : Task.CompletedTask;

    private async Task SubmitAsync(bool clear)
    {
        var captured = Draft;
        var change = new DockerProxyChange(clear ? "clear" : "save", _revision, clear ? null : captured);
        IsSaving = true;
        ProblemText = default;
        StatusText = default;
        try
        {
            var review = await client.ReviewProxyAsync(change, _owner);
            if (_owner != client.ProxySession || captured != Draft) return;
            if (!await RequestConfirmationAsync(LocalizedText.Get(clear ? "docker.proxy.confirm.clear" : "docker.proxy.confirm.restart")))
            {
                StatusText = LocalizedText.Ref("docker.proxy.status.cancelled");
                return;
            }
            if (_owner != client.ProxySession || captured != Draft || review.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                throw new DockerProxyRequestException("docker.proxy.problem.request_failed");
            StatusText = LocalizedText.Ref(clear ? "docker.proxy.status.clearing" : "docker.proxy.status.saving");
            _pending = review.OperationId;
            var receipt = await client.ApplyProxyAsync(new(review.Bind(change), true), _owner);
            if (receipt.Phase == "refused") _pending = null;
            if (!receipt.Success || receipt.Phase != "verified")
                throw new InvalidOperationException(LocalizedText.Get("docker.proxy.problem.request_failed"));
            var status = await client.GetProxyStatusAsync();
            if (_owner != client.ProxySession) return;
            Apply(status);
            _pending = null;
            StatusText = LocalizedText.Ref(clear ? "docker.proxy.status.cleared" : "docker.proxy.status.saved");
        }
        catch (DockerProxyRequestException exception)
        {
            _pending = null;
            StatusText = default;
            ProblemText = LocalizedText.Ref(exception.ProblemCode);
        }
        catch (Exception)
        {
            StatusText = default;
            ProblemText = LocalizedText.Ref(_pending == null ? "docker.proxy.problem.request_failed" : "docker.proxy.problem.unknown_result");
        }
        finally { IsSaving = false; }
    }

    [ObservableProperty] private bool _hasDesktopProxy;
    [ObservableProperty] private bool _isDesktopProxyManual;
    [ObservableProperty] private string _desktopProxyHttp = string.Empty;
    [ObservableProperty] private string _desktopProxyHttps = string.Empty;
    [ObservableProperty] private string _desktopProxyNoProxy = string.Empty;
    [ObservableProperty] private string _desktopSettingsPath = string.Empty;
    [ObservableProperty] private LocalizedStatus _desktopProxyModeText;

    /// <summary>
    /// Copies the upstream Docker Desktop itself is forwarding to into the form. This is the only
    /// place that value is visible: the daemon's own report always names Docker Desktop's internal
    /// relay, so it cannot show which proxy image pulls actually leave through.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void ImportDesktopProxy()
    {
        UseManagedProxy = false;
        IsEnabled = true;
        HttpProxy = DesktopProxyHttp;
        HttpsProxy = DesktopProxyHttps;
        if (DesktopProxyNoProxy.Length > 0) NoProxy = DesktopProxyNoProxy;
        StatusText = LocalizedText.Ref("docker.proxy.desktop.imported");
    }

    /// <summary>Copies a server status into the form. Credentials are shown, because this form is the operator's own.</summary>
    private void Apply(DockerProxyStatusDto status)
    {
        if (status.Revision is not { Length: 64 }) throw new DockerProxyRequestException("docker.proxy.problem.request_failed");
        _revision = status.Revision;
        IsEnabled = status.Settings.Enabled;
        UseManagedProxy = status.Settings.Source == DockerProxySource.ManagedProxy;
        HttpProxy = status.Settings.HttpProxy;
        HttpsProxy = status.Settings.HttpsProxy;
        NoProxy = status.Settings.NoProxy;

        // A host that never saved a preference reports an all-default record, where an unchecked
        // scope would look like a deliberate choice the operator never made.
        var hasPreference = status.Settings.Enabled || status.Settings.ApplyToEngine || status.Settings.ApplyToBuild
            || status.Settings.ApplyToImageTags || status.Settings.ApplyToRuntimeDownloads;
        ApplyToEngine = !hasPreference || status.Settings.ApplyToEngine;
        ApplyToBuild = !hasPreference || status.Settings.ApplyToBuild;
        ApplyToImageTags = status.Settings.ApplyToImageTags;
        ApplyToRuntimeDownloads = status.Settings.ApplyToRuntimeDownloads;

        _baseline = Draft;
        ManagedProxyEndpoint = status.ManagedProxyEndpoint;
        IsManagedProxyAvailable = status.ManagedProxyAvailable;
        Platform = status.Platform;

        // Docker Desktop stores the upstream itself, and the daemon can only ever report its internal
        // relay, so these two views answer different questions and are both shown.
        HasDesktopProxy = status.DesktopProxy is not null;
        IsDesktopProxyManual = status.DesktopProxy?.IsManual ?? false;
        DesktopProxyHttp = status.DesktopProxy?.HttpProxy ?? string.Empty;
        DesktopProxyHttps = status.DesktopProxy?.HttpsProxy ?? string.Empty;
        DesktopProxyNoProxy = status.DesktopProxy?.NoProxy ?? string.Empty;
        DesktopSettingsPath = status.DesktopProxy?.SettingsPath ?? string.Empty;
        DesktopProxyModeText = HasDesktopProxy
            ? LocalizedText.Ref(IsDesktopProxyManual ? "docker.proxy.desktop.mode.manual" : "docker.proxy.desktop.mode.system")
            : default;

        _engineLayerState = status.Layers.FirstOrDefault(layer => layer.Target == DockerProxyTarget.Engine)?.State
            ?? DockerProxyLayerState.Disabled;
        EngineLayerText = DescribeLayer(status, DockerProxyTarget.Engine);
        BuildLayerText = DescribeLayer(status, DockerProxyTarget.Build);
        OnPropertyChanged(nameof(RestartsDocker));

        // The daemon's own read-back, not the saved file: Docker Desktop relays a manual proxy
        // through an internal address, so the reported value can legitimately differ from the input.
        var reported = status.EffectiveHttpProxy.Length > 0 ? status.EffectiveHttpProxy : status.EffectiveHttpsProxy;
        EffectiveText = reported.Length > 0 ? LocalizedStatus.Literal(reported) : LocalizedText.Ref("docker.proxy.effective.empty");
    }

    private static LocalizedStatus DescribeLayer(DockerProxyStatusDto status, DockerProxyTarget target)
    {
        var layer = status.Layers.FirstOrDefault(candidate => candidate.Target == target);
        if (layer is null) return LocalizedText.Ref("docker.proxy.layer.state.unknown");

        var stateKey = layer.State switch
        {
            DockerProxyLayerState.Disabled => "docker.proxy.layer.state.disabled",
            DockerProxyLayerState.Applied => "docker.proxy.layer.state.applied",
            DockerProxyLayerState.RestartRequired => "docker.proxy.layer.state.restart_required",
            DockerProxyLayerState.Unsupported => "docker.proxy.layer.state.unsupported",
            _ => "docker.proxy.layer.state.failed",
        };
        var parts = new List<LocalizedStatus> { LocalizedText.Ref(stateKey) };
        if (layer.ProblemCode.Length > 0) parts.Add(LocalizedText.Ref(layer.ProblemCode));
        if (layer.Detail.Length > 0) parts.Add(LocalizedText.Ref(layer.Detail));
        return parts.Count == 1 ? parts[0] : LocalizedStatus.Join(" · ", parts);
    }

    partial void OnUseManagedProxyChanged(bool value)
    {
        if (value)
        {
            HttpProxy = "";
            HttpsProxy = "";
        }
        DraftChanged();
        OnPropertyChanged(nameof(UseCustomProxy));
        OnPropertyChanged(nameof(CanEditProxyUrls));
    }

    partial void OnIsEnabledChanged(bool value)
    {
        DraftChanged();
        OnPropertyChanged(nameof(CanEditProxyUrls));
        OnPropertyChanged(nameof(RestartsDocker));
    }

    partial void OnApplyToEngineChanged(bool value)
    {
        DraftChanged();
        OnPropertyChanged(nameof(RestartsDocker));
    }
}
