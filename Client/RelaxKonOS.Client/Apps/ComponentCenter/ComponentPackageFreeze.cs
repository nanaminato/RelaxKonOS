using RelaxKonOS.AppSDK;
using System.Net.Http.Headers;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Client.Services.Installation;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

/// <summary>
/// Reads one component's normalized state and freezes one change through the shared component route.
/// It never executes: the plan it receives names the exact candidate and whether this host can
/// install it at all.
/// </summary>
public interface IComponentLifecycleClient
{
    Task<ComponentStateView> StateAsync(string componentId, CancellationToken ct);
    Task<ComponentPlanResult> PlanAsync(ComponentPlanRequest request, CancellationToken ct);
}

public sealed class ComponentLifecycleClient(HttpClient http, IAuthSession session) : IComponentLifecycleClient, IComponentReleaseClient
{
    private readonly object? _login = session.CurrentSession;
    private readonly Guid? _actor = session.CurrentUser?.Id;
    private readonly string? _server = session.ServiceId;
    private readonly string? _baseUrl = session.EffectiveBaseUrl;
    private readonly DeviceRole _role = session.AssignedRole;

    public async Task<ComponentStateView> StateAsync(string componentId, CancellationToken ct)
    {
        var view = await SendAsync<ComponentStateView>(HttpMethod.Get, ComponentRoutes.State(componentId), null, ct);
        if (view.ComponentId != componentId) throw new InvalidDataException("component.response_invalid");
        return view;
    }

    public async Task<ComponentPlanResult> PlanAsync(ComponentPlanRequest request, CancellationToken ct) =>
        await SendAsync<ComponentPlanResult>(HttpMethod.Post, ComponentRoutes.Plan(request.ComponentId), request, ct);
    public async Task<ComponentDownloadRelease[]> ReleasesAsync(string componentId, bool refresh, CancellationToken ct)
    {
        // Authorization and target identity come from the connected host, never the desktop RID.
        var view = await StateAsync(componentId, ct);
        if (view.ComponentId != componentId || view.State is not { } state || view.Problems.Count != 0)
            throw new InvalidDataException("component.state_unavailable");
        // System-package targets use package-manager architecture names; release assets use .NET RIDs.
        var architecture = state.Mode == ComponentSourceMode.SystemPackage && state.Target.Architecture == "amd64"
            ? "x64" : state.Target.Architecture;
        var rid = (state.Target.Os == "windows" ? "win" : state.Target.Os) + "-" + architecture;
        if (rid is not ("win-x64" or "win-arm64" or "linux-x64" or "linux-arm64"))
            throw new InvalidOperationException("component.platform_unsupported");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromSeconds(95));
        var pending = new List<Task<ComponentDownloadRelease[]>>
        {
            SendAsync<ComponentDownloadRelease[]>(HttpMethod.Get, ComponentRoutes.Releases(componentId)
                + "?refresh=" + refresh.ToString().ToLowerInvariant(), null, lifetime.Token, ComponentProblemCodes.PackageIndexUnavailable),
            new RelaxKonOS.ManagedRuntimes.ComponentPackages.OfficialComponentReleases()
                .ListAsync(componentId, rid, refresh, lifetime.Token)
        };
        Exception? failure = null;
        try
        {
            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending);
                pending.Remove(completed);
                ComponentDownloadRelease[] releases;
                try { releases = await completed; }
                catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException
                    or System.Text.Json.JsonException) { failure = ex; continue; }
                catch (InvalidOperationException ex) when (ex.Message is "component.state_unavailable" or "component.package_index_unavailable") { failure ??= ex; continue; }
                if (releases.Length == 0 || releases.Any(release => release.Rid != rid)) continue;
                Verify();
                ct.ThrowIfCancellationRequested();
                return releases;
            }
            ct.ThrowIfCancellationRequested();
            Verify();
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            throw new InvalidOperationException("component.package_index_unavailable");
        }
        finally
        {
            lifetime.Cancel();
            // Observe the losing request even after the successful result has been returned.
            foreach (var task in pending)
                _ = task.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string route, object? body, CancellationToken ct,
        string unavailableCode = ComponentProblemCodes.StateUnavailable) where T : class
    {
        Verify();
        var token = await session.GetAccessTokenAsync(TimeSpan.FromMinutes(1), ct: ct);
        Verify();
        using var request = new HttpRequestMessage(method, new Uri(new Uri(_baseUrl!), route.TrimStart('/')));
        if (body is not null)
            request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, RelaxKonOsJsonOptions.Default))
            { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        Verify();
        if (!response.IsSuccessStatusCode)
        {
            // The status is the only thing a client may act on; server text is never surfaced.
            var code = response.StatusCode is System.Net.HttpStatusCode.NotFound ? "component.unknown"
                : response.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized
                    ? "component.permission_denied"
                : response.StatusCode is System.Net.HttpStatusCode.Conflict ? "component.platform_unsupported"
                : response.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable ? unavailableCode
                : ComponentProblemCodes.StateUnavailable;
            throw new InvalidOperationException(code);
        }
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct);
            if (read == 0) break;
            if (buffer.Length + read > 262144) throw new InvalidDataException("component.response_invalid");
            buffer.Write(chunk, 0, read);
        }
        Verify();
        try
        {
            return JsonSerializer.Deserialize<T>(buffer.ToArray(), RelaxKonOsJsonOptions.Default)
                ?? throw new InvalidDataException("component.response_invalid");
        }
        catch (JsonException) { throw new InvalidDataException("component.response_invalid"); }
    }

    private void Verify()
    {
        if (_login is null || _actor is null || string.IsNullOrWhiteSpace(_server) || string.IsNullOrWhiteSpace(_baseUrl)
            || !ReferenceEquals(session.CurrentSession, _login) || session.CurrentUser?.Id != _actor
            || session.ServiceId != _server || session.EffectiveBaseUrl != _baseUrl || session.AssignedRole != _role)
            throw new InvalidOperationException("component.session_changed");
    }
}

public partial class ComponentCenterViewModel
{
    private readonly IComponentLifecycleClient? _lifecycle;
    [ObservableProperty] private ComponentPinnedArchive? _selectedPinnedArchive;
    public IReadOnlyList<ComponentPinnedArchive> PinnedArchiveCandidates =>
        SelectedComponentState?.PinnedArchives ?? Array.Empty<ComponentPinnedArchive>();
    public bool HasPinnedArchiveCandidates => PinnedArchiveCandidates.Count > 0;
    partial void OnSelectedPinnedArchiveChanged(ComponentPinnedArchive? value)
    {
        if (SelectedDefinition is { } definition) _componentFreezes.Remove(definition.ComponentId);
        NotifyPackage();
        if (!_selectingPin && value is not null && CanResolvePackage) _ = ResolvePackageChangeAsync(null);
    }
    private bool _selectingPin;
    private readonly Dictionary<string, InstallationTaskViewModel> _packageInstallations = new(StringComparer.Ordinal);
    public InstallationTaskViewModel? PackageInstallation => SelectedDefinition?.ComponentId is { } id
        ? _packageInstallations.GetValueOrDefault(id) : null;
    public Func<ComponentPlanResult, Task<bool>>? ConfirmPackageInstallAsync { get; set; }
    public void AttachPackageInstallation(string componentId, InstallationTaskViewModel installation)
    {
        _packageInstallations.Add(componentId, installation);
        installation.PropertyChanged += PackageInstallationChanged;
        NotifyPackage();
    }
    private void PackageInstallationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args) { NotifyPackage(); NotifyGit(); NotifyOfficialDownloads(); }
    public bool CanApplyPackagePlan => CanResolvePackage && Runtime.CanManage && PackageInstallation is not null
        && !_packageInstallations.Values.Any(task => task.IsActive) && SelectedComponentFreeze is { Allowed: true } freeze
        && freeze.Request?.Change is RuntimeChange.Install or RuntimeChange.Update or RuntimeChange.Uninstall
        && SelectedComponentState is { State: { } measured } current
        && current.CanEnter(ActionName(freeze.Request.Change), freeze.Request.Mode)
        && freeze.Request.HostId == measured.HostId && freeze.Request.ExpectedRevision == measured.Revision
        && freeze.State?.Target.Os == HostPlatform
        && (freeze.Target?.Package is not null
                && (SelectedPackageManager is null || PackageManagers.Contains(SelectedPackageManager))
            || freeze.Target?.Pin is not null || freeze.Target?.Installer is not null
            || freeze.Request.Change == RuntimeChange.Uninstall && IsSystemPackage && freeze.Target?.InstalledPackage is not null
            || freeze.Request is { ComponentId: "frpc" or "frps", Change: RuntimeChange.Uninstall });
    public bool ShowPackageInstall => IsSystemPackage || IsNativeInstaller || CanInstallPackage;
    public bool CanInstallPackage => CanApplyPackagePlan && SelectedComponentFreeze?.Request?.Change == RuntimeChange.Install;
    private static string ActionName(RuntimeChange change) => change switch
    {
        RuntimeChange.Install => "install",
        RuntimeChange.Update => "update",
        RuntimeChange.Uninstall => "uninstall",
        _ => throw new ArgumentOutOfRangeException(nameof(change))
    };
    private bool MayEnter(string action) => SelectedComponentState is { State: { } state } view
        && view.CanEnter(action, state.Mode);
    public bool CanUpdatePackage => CanChangeInstalledPackage && MayEnter("update");
    public bool CanUninstallPackage => CanChangeInstalledPackage && MayEnter("uninstall");
    private bool CanChangeInstalledPackage => CanResolvePackage && Runtime.CanManage && PackageInstallation is not null
        && !_packageInstallations.Values.Any(task => task.IsActive)
        && SelectedComponentState?.State is { RecoveryRequired: false } installed
        && (installed.Mode == ComponentSourceMode.SystemPackage
            ? SelectedComponentState.InstalledPackage is not null && installed.Ownership is RuntimeOwnership.Managed or RuntimeOwnership.External
            : installed.Ownership == RuntimeOwnership.Managed && (installed.Mode == ComponentSourceMode.NativeInstaller || installed.ComponentId is "frpc" or "frps"));
    /// <summary>This host installs the component from its distribution's own package manager.</summary>
    public bool IsNativeInstaller => DeclaresSourceOnHost(ComponentSourceKind.NativeInstaller);
    public bool IsSystemPackage => HostPlatform == "linux" && DeclaresSourceOnHost(ComponentSourceKind.SystemPackage);
    /// <summary>This host installs the component by downloading one pinned, verified archive.</summary>
    public bool IsDirectDownload => DeclaresSourceOnHost(ComponentSourceKind.ManagedArchive) && !IsSystemPackage;
    private bool DeclaresSourceOnHost(ComponentSourceKind kind) => SelectedDefinition?.Sources.Any(source =>
        source.Kind == kind && source.Platforms.Contains(HostPlatform)) == true;
    /// <summary>
    /// Stable instance per (component, platform, contents): the combo box rebinds its source on every
    /// notification, and a fresh array each time would make the control write its selection back in
    /// the middle of its own update.
    /// </summary>
    public IReadOnlyList<string> PackageManagers
    {
        get
        {
            // The mode list is the host's own declaration for this platform, so it stays true even
            // when the state behind it could not be read. Requiring a problem-free state here made a
            // failed package query look like a form nobody had touched yet.
            var managers = SelectedComponentState is { } view
                ? view.Modes.Where(mode => mode.Available && mode.Platform == HostPlatform && mode.PackageManager is not null)
                    .Select(mode => mode.PackageManager!).Distinct().ToArray()
                : [];
            var stamp = (SelectedDefinition?.ComponentId ?? "") + "|" + HostPlatform + "|" + string.Join(',', managers);
            if (_packageManagers is not null && _packageManagersStamp == stamp) return _packageManagers;
            _packageManagersStamp = stamp; _packageManagers = managers;
            return managers;
        }
    }
    private IReadOnlyList<string>? _packageManagers;
    private string? _packageManagersStamp;
    /// <summary>Only a host that reports more than one connected manager needs a selector.</summary>
    public bool HasPackageManagerChoice => PackageManagers.Count > 1;
    public LocalizedStatus SelectedPackageManagerText => LocalizedStatus.Literal(
        SelectedPackageManager ?? LocalizedText.Get("component_center.package.unresolved"));
    [ObservableProperty] private string? _selectedPackageManager;
    partial void OnSelectedPackageManagerChanged(string? value)
    {
        // The control clears its own selection while its source is being replaced; that is not a user
        // choice and must not discard a frozen plan.
        if (_retargetingPackageManager || value is null) return;
        if (SelectedDefinition is { } definition) _componentFreezes.Remove(definition.ComponentId);
        NotifyPackage();
    }
    private bool _retargetingPackageManager;
    public LocalizedStatus PackageMethodTitle => LocalizedStatus.Key(IsNativeInstaller ? "component_center.native.msi_title" : IsSystemPackage ? "component_center.native.package_title" : "component_center.native.download_title");
    /// <summary>The method is platform-specific, so its explanation must be too.</summary>
    public LocalizedStatus PackageMethodHint => LocalizedStatus.Key(IsNativeInstaller ? "component_center.native.msi_hint" : IsSystemPackage
        ? "component_center.native.hint.package" : "component_center.native.hint.download");
    /// <summary>Names this host's own method once, instead of describing both platforms at once.</summary>
    public LocalizedStatus PlatformMethodText => !HostPlatformKnown
        ? LocalizedStatus.Key("component_center.native.platform_unknown")
        : IsNativeInstaller ? LocalizedStatus.Literal("Windows Installer (MSI)") : IsSystemPackage
            ? LocalizedStatus.Format("component_center.native.platform_method.package",
                LocalizedStatus.Literal(SelectedPackageManager ?? LocalizedText.Get("component_center.package.unresolved")))
            : IsDirectDownload
                ? LocalizedStatus.Key("component_center.native.platform_method.download")
                : LocalizedStatus.Key("component_center.native.platform_method.none");
    /// <summary>Update and uninstall are only frozen for distribution packages in this build.</summary>
    public bool ShowPackageChangeActions => SelectedDefinition?.ComponentId != "postgresql" && (IsSystemPackage || IsNativeInstaller || SelectedDefinition?.ComponentId is "frpc" or "frps");
    /// <summary>A direct download can only be installed here; saying so is part of the answer.</summary>
    public bool ShowInstallOnlyNote => IsDirectDownload && !ShowPackageChangeActions;
    [RelayCommand] private async Task UpdatePackageAsync() => await PreparePackageChangeAsync(RuntimeChange.Update);
    [RelayCommand] private async Task UninstallPackageAsync() => await PreparePackageChangeAsync(RuntimeChange.Uninstall);
    private async Task PreparePackageChangeAsync(RuntimeChange change)
    {
        if (!CanChangeInstalledPackage || !MayEnter(ActionName(change)) || SelectedDefinition is not { } component) return;
        await ResolvePackageChangeAsync(change);
        if (SelectedDefinition?.ComponentId == component.ComponentId && SelectedComponentFreeze?.Request?.Change == change)
            await ApplyPackagePlanAsync();
    }
    public async Task RefreshPackageInstallationAsync(string componentId)
    {
        _componentFreezes.Clear(); // A completed host mutation can change dependencies of another frozen component.
        if (_lifecycle is not null && Runtime.CanRead && !Runtime.IsInvalidated && !_taskDisposed)
        {
            var affected = componentId is "frpc" or "frps" ? new[] { "frpc", "frps" } : new[] { componentId };
            foreach (var id in affected)
            {
                using var ticket = _stateReads.Begin(id, _inspectionLifetime.Token);
                var view = await _lifecycle.StateAsync(id, ticket.Token);
                if (!ticket.IsCurrent || !Runtime.CanRead || Runtime.IsInvalidated) return;
                if (view.ComponentId != id) throw new InvalidDataException("component.response_invalid");
                _componentStates[id] = view;
            }
        }
        if (!Runtime.CanRead || Runtime.IsInvalidated || _taskDisposed) return;
        switch (componentId)
        {
            case "nginx" when NginxSelection is not null:
                await NginxSelection.RefreshCommand.ExecuteAsync(null);
                break;
            case "git" when GitEngine is not null:
                await GitEngine.RefreshEngineStatusCommand.ExecuteAsync(null);
                break;
        }

        // A fresh host reading can be the first time the target platform is known, and that answer
        // decides which components and which install method apply at all.
        RefreshTree();
    }
    [RelayCommand] private async Task InstallPackageAsync()
    {
        if (CanInstallPackage) await ApplyPackagePlanAsync();
    }
    private async Task ApplyPackagePlanAsync()
    {
        Runtime.SynchronizeAccess();
        if (!CanApplyPackagePlan || SelectedComponentFreeze is not { } freeze || ConfirmPackageInstallAsync is null) return;
        if (!await ConfirmPackageInstallAsync(freeze)) return;
        Runtime.SynchronizeAccess();
        if (!CanApplyPackagePlan || !ReferenceEquals(freeze, SelectedComponentFreeze)) return;
        var execution = new ComponentExecuteRequest(freeze.Request!.ComponentId, freeze.Request, freeze.Target);
        object request = execution.ComponentId switch
        {
            "sing-box" => new ManagedRuntimeInstallationRequest(true, FrozenPackage: execution),
            "mihomo" => new MihomoInstallationRequest(true, FrozenPackage: execution),
            "nginx" => new NginxInstallationRequest(true, FrozenPackage: execution),
            "squid" => new SquidInstallationRequest(true, execution),
            "postgresql" => new RelaxKonOS.Protocol.Databases.PostgreSqlInstallationRequest(true, execution),
            "samba" => new SmbInstallationRequest(true, execution),
            "docker" => new DockerInstallationRequest(true, execution),
            "git" => new GitInstallationRequest(true, execution),
            "tailscale" => new TailscaleInstallationRequest(true, execution),
            "frpc" or "frps" => new FrpInstallationRequest(true, FrozenArchive: execution),
            _ => throw new InvalidOperationException("component.unknown")
        };
        await PackageInstallation!.SubmitAsync(freeze.Request!.Change switch { RuntimeChange.Update => InstallationOperationKind.Upgrade, RuntimeChange.Uninstall => InstallationOperationKind.Uninstall, _ => InstallationOperationKind.Install }, request);
        NotifyPackage();
    }

    public Func<ComponentInstalledPackage, Task<bool>>? ConfirmPackageRegistrationAsync { get; set; }
    public bool ShowRegisterPackage => IsSystemPackage && SelectedComponentState?.InstalledPackage is not null
        && (SelectedComponentState.State?.Ownership == RuntimeOwnership.External || SelectedComponentState.ExternalPackageChange);
    public bool CanRegisterPackage => ShowRegisterPackage && CanChangeInstalledPackage && MayEnter("register") && ConfirmPackageRegistrationAsync is not null;
    public bool HasExternalPackageChange => IsSystemPackage && SelectedComponentState?.ExternalPackageChange == true;
    public LocalizedStatus ExternalPackageChangeText => HasExternalPackageChange
        ? LocalizedStatus.Format("component_center.package.external_change", SelectedComponentState?.RecordedPackageVersion ?? "—", SelectedComponentState?.State?.ActiveVersion ?? "—")
        : LocalizedStatus.Literal("");
    public LocalizedStatus RegisterPackageText => LocalizedStatus.Key(HasExternalPackageChange ? "component_center.package.acknowledge" : "component_center.package.register");
    [RelayCommand] private async Task RegisterPackageAsync()
    {
        if (!CanRegisterPackage || SelectedComponentState?.InstalledPackage is not { } identity || SelectedDefinition is not { } definition) return;
        if (!await ConfirmPackageRegistrationAsync!(identity) || !CanRegisterPackage
            || SelectedDefinition?.ComponentId != definition.ComponentId || SelectedComponentState?.InstalledPackage != identity) return;
        var request = new ComponentRecoveryRequest(definition.ComponentId, Guid.Empty, ComponentRecoveryAction.RegisterPackage, identity);
        object body = definition.ComponentId switch {
            "sing-box" => new ManagedRuntimeInstallationRequest(true, Recovery: request),
            "mihomo" => new MihomoInstallationRequest(true, Recovery: request),
            "nginx" => new NginxInstallationRequest(true, Recovery: request),
            "squid" => new SquidInstallationRequest(true, Recovery: request),
            "samba" => new SmbInstallationRequest(true, Recovery: request),
            "docker" => new DockerInstallationRequest(true, Recovery: request),
            "git" => new GitInstallationRequest(true, null, request),
            "tailscale" => new TailscaleInstallationRequest(true, Recovery: request),
            _ => throw new InvalidOperationException("component.unknown") };
        await PackageInstallation!.SubmitAsync(InstallationOperationKind.Repair, body);
    }

    public bool CanRefreshPackageSources => SelectedDefinition?.ComponentId is "nginx" or "squid" or "samba" or "docker" or "git" or "tailscale" or "sing-box" or "mihomo"
        && SelectedComponentState?.Modes.Any(mode => mode.Platform == "linux" && mode.Mode == ComponentSourceMode.SystemPackage && mode.Available) == true
        && MayEnter("repair") && !SelectedComponentState.Problems.Contains(ComponentProblemCodes.PlatformUnsupported) && Runtime.CanManage && !Runtime.IsInvalidated
        && PackageInstallation is not null && !_packageInstallations.Values.Any(task => task.IsActive);
    public LocalizedStatus PackageSourceActionText => LocalizedStatus.Key(SelectedDefinition?.ComponentId is "tailscale" or "sing-box"
        && SelectedComponentState?.Problems.Contains(ComponentProblemCodes.HostPolicyRequired) == true
        ? "component_center.package.recovery.ConfigureOfficialSource" : "component_center.package.recovery.RefreshSources");
    [RelayCommand] private async Task RefreshPackageSourcesAsync()
    {
        var sourceAction = SelectedDefinition?.ComponentId is "tailscale" or "sing-box"
            && SelectedComponentState?.Problems.Contains(ComponentProblemCodes.HostPolicyRequired) == true
            ? ComponentRecoveryAction.ConfigureOfficialSource : ComponentRecoveryAction.RefreshSources;
        if (!CanRefreshPackageSources || SelectedDefinition is not { } component || ConfirmPackageRecoveryAsync is null
            || !await ConfirmPackageRecoveryAsync(component.ComponentId, Guid.Empty, sourceAction)) return;
        if (!CanRefreshPackageSources || SelectedDefinition.ComponentId != component.ComponentId) return;
        var maintenance = new ComponentRecoveryRequest(component.ComponentId, Guid.Empty, sourceAction);
        object request = component.ComponentId switch {
            "sing-box" => new ManagedRuntimeInstallationRequest(true, Recovery: maintenance),
            "mihomo" => new MihomoInstallationRequest(true, Recovery: maintenance),
            "nginx" => new NginxInstallationRequest(true, Recovery: maintenance),
            "squid" => new SquidInstallationRequest(true, Recovery: maintenance),
            "samba" => new SmbInstallationRequest(true, Recovery: maintenance),
            "docker" => new DockerInstallationRequest(true, Recovery: maintenance),
            "git" => new GitInstallationRequest(true, null, maintenance),
            "tailscale" => new TailscaleInstallationRequest(true, Recovery: maintenance),
            _ => throw new InvalidOperationException("component.unknown") };
        await PackageInstallation!.SubmitAsync(InstallationOperationKind.Repair, request);
    }

    public bool CanRecoverPostgreSql => SelectedDefinition?.ComponentId == "postgresql" && Runtime.CanManage && !Runtime.IsInvalidated && MayEnter("recover")
        && PackageInstallation is not null && !_packageInstallations.Values.Any(task => task.IsActive)
        && SelectedComponentState is { State.RecoveryRequired: true, PendingOperationId: not null };
    public Func<Task<bool>>? ConfirmPostgreSqlRecoveryAsync { get; set; }
    [RelayCommand] private async Task RecoverPostgreSqlAsync()
    {
        if (!CanRecoverPostgreSql || SelectedComponentState?.PendingOperationId is not { } original
            || ConfirmPostgreSqlRecoveryAsync is null || !await ConfirmPostgreSqlRecoveryAsync()) return;
        if (!CanRecoverPostgreSql || SelectedComponentState?.PendingOperationId != original) return;
        await PackageInstallation!.SubmitAsync(InstallationOperationKind.Repair,
            new RelaxKonOS.Protocol.Databases.PostgreSqlInstallationRequest(true, RecoverOperationId: original));
    }

    public bool CanRecoverPackage => SelectedDefinition?.ComponentId is "nginx" or "squid" or "samba" or "docker" or "git" or "tailscale" or "sing-box" or "mihomo"
        && MayEnter("recover")
        && Runtime.CanManage && !Runtime.IsInvalidated && PackageInstallation is not null
        && !_packageInstallations.Values.Any(task => task.IsActive)
        && SelectedComponentState is { State.RecoveryRequired: true, PendingOperationId: not null };
    public LocalizedStatus PackageRecoveryText => SelectedComponentState?.PendingOperationId is { } id
        ? LocalizedStatus.Format("component_center.package.recovery_target", id) : LocalizedStatus.Literal("");
    public Func<string, Guid, ComponentRecoveryAction, Task<bool>>? ConfirmPackageRecoveryAsync { get; set; }
    [RelayCommand] private Task StopPackageRecoveryAsync() => RecoverPackageAsync(ComponentRecoveryAction.Stop);
    [RelayCommand] private Task ClosePackageRecoveryAsync() => RecoverPackageAsync(ComponentRecoveryAction.Close);
    private async Task RecoverPackageAsync(ComponentRecoveryAction action)
    {
        if (!CanRecoverPackage || SelectedDefinition is not { } component || SelectedComponentState?.PendingOperationId is not { } original
            || ConfirmPackageRecoveryAsync is null || !await ConfirmPackageRecoveryAsync(component.ComponentId, original, action)) return;
        if (!CanRecoverPackage || SelectedDefinition.ComponentId != component.ComponentId || SelectedComponentState?.PendingOperationId != original) return;
        var recovery = new ComponentRecoveryRequest(component.ComponentId, original, action);
        object request = component.ComponentId switch {
            "sing-box" => new ManagedRuntimeInstallationRequest(true, Recovery: recovery),
            "mihomo" => new MihomoInstallationRequest(true, Recovery: recovery),
            "nginx" => new NginxInstallationRequest(true, Recovery: recovery),
            "squid" => new SquidInstallationRequest(true, Recovery: recovery),
            "samba" => new SmbInstallationRequest(true, Recovery: recovery),
            "docker" => new DockerInstallationRequest(true, Recovery: recovery),
            "git" => new GitInstallationRequest(true, null, recovery),
            "tailscale" => new TailscaleInstallationRequest(true, Recovery: recovery),
            _ => throw new InvalidOperationException("component.unknown") };
        await PackageInstallation!.SubmitAsync(InstallationOperationKind.Repair, request);
    }

    private readonly Dictionary<string, ComponentStateView> _componentStates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ComponentPlanResult> _componentFreezes = new(StringComparer.Ordinal);
    [ObservableProperty] private bool _isResolvingPackage;
    [ObservableProperty] private LocalizedStatus _packageFreezeNotice = LocalizedStatus.Literal("");

    private ComponentStateView? SelectedComponentState => SelectedDefinition?.ComponentId is { } id
        ? _componentStates.GetValueOrDefault(id) : null;
    private ComponentPlanResult? SelectedComponentFreeze => SelectedDefinition?.ComponentId is { } id
        ? _componentFreezes.GetValueOrDefault(id) : null;

    /// <summary>
    /// Package-backed installation uses the host's resolved candidate and the durable installation
    /// worker, rather than treating a distribution package as a managed archive release.
    /// </summary>
    public bool ShowPackageFreeze => !ShowOfficialDownloads && _lifecycle is not null && HostPlatformKnown
        && (DeclaresSourceOnHost(ComponentSourceKind.SystemPackage) || DeclaresSourceOnHost(ComponentSourceKind.ManagedArchive) || IsNativeInstaller)
        && (SelectedDefinition?.ComponentId != "git" || IsSystemPackage)
        && SelectedDefinition?.ComponentId is "postgresql" or "nginx" or "squid" or "samba" or "docker" or "git" or "tailscale" or "frpc" or "frps" or "sing-box" or "mihomo";
    public bool CanResolvePackage => ShowPackageFreeze && Runtime.CanRead && !IsRefreshingComponents && !IsResolvingPackage && PackageInstallation?.IsActive != true && !Runtime.IsInvalidated;
    public bool HasPackageFreeze => SelectedComponentFreeze is not null;
    public LocalizedStatus PackageInstalledText => LocalizedStatus.Format("component_center.package.installed",
        LocalizedStatus.Literal(SelectedComponentState?.State?.ActiveVersion ?? "—"));
    public LocalizedStatus PackageCandidateText => LocalizedStatus.Format("component_center.package.candidate",
        LocalizedStatus.Literal(SelectedComponentFreeze?.Target?.Package?.Version ?? SelectedComponentFreeze?.Target?.Installer?.Version ?? SelectedComponentFreeze?.Target?.Pin?.Version
            ?? PinnedArchiveCandidates.FirstOrDefault(pin => pin.ReleaseId == SelectedPinnedArchive?.ReleaseId)?.Version ?? "—"));
    public LocalizedStatus PackageRepositoryText => LocalizedStatus.Format("component_center.package.repository",
        LocalizedStatus.Literal(SelectedComponentFreeze?.Target?.Package is { } package
            ? package.BaseUri + " " + package.Suite + "/" + package.Area + " " + package.Architecture : SelectedComponentFreeze?.Target?.Installer?.DownloadUrl ?? "—"));
    public LocalizedStatus PackageDigestText => LocalizedStatus.Format("component_center.package.digest",
        LocalizedStatus.Literal(SelectedComponentFreeze?.Target?.Package is { } package
            ? ComponentDigestText.Of(package.Sha256, package.Md5)
            : SelectedComponentFreeze?.Target?.Installer?.Sha256 ?? SelectedComponentFreeze?.Target?.Pin?.Sha256 ?? "—"));
    public LocalizedStatus PackageAlsoInstallsText => LocalizedStatus.Format("component_center.package.also",
        LocalizedStatus.Literal(SelectedComponentFreeze?.Target?.Package is { AlsoInstalls.Count: > 0 } package
            ? string.Join(", ", package.AlsoInstalls.Select(item => item.FileName)) : "—"));
    /// <summary>The refusal is part of the answer: a frozen candidate nobody can install must say so.</summary>
    public LocalizedStatus PackageVerdictText => SelectedComponentFreeze is not { } freeze || freeze.Problems.Count == 0
        ? LocalizedStatus.Literal("")
        : LocalizedStatus.Format("component_center.package.blocked",
            LocalizedStatus.Join(" · ", freeze.Problems.Select(code => IsSystemPackage && code == ComponentProblemCodes.PackageUnresolved
                ? LocalizedStatus.Key("component_center.package.no_configured_candidate") : ProblemText(code))));
    /// <summary>
    /// A host that answers with a problem instead of a state is not "not checked yet". Naming the
    /// problem here keeps an unreadable package index from looking like a form nobody has touched,
    /// which is exactly how a host-side refusal used to become invisible.
    /// </summary>
    public LocalizedStatus PackageStateText
    {
        get
        {
            if (SelectedComponentState is not { } view) return LocalizedStatus.Literal("");
            var messages = view.Problems.Distinct().Select(ProblemText).ToList();
            if (view.Observation.Outcome == ObservationOutcome.Partial)
                messages.Add(LocalizedStatus.Key("component_center.observation.partial"));
            if (view.OperationStatus == ComponentOperationStatus.ReviewRequired)
                messages.Add(LocalizedStatus.Key("component_center.observation.pending"));
            if (view.Actions.Any(a => a.Decision.ReasonCode == "observation.denied"))
                messages.Add(LocalizedStatus.Key("component_center.observation.denied"));
            return messages.Count == 0 ? LocalizedStatus.Literal("") :
                LocalizedStatus.Format("component_center.package.blocked", LocalizedStatus.Join(" · ", messages));
        }
    }
    public bool HasPackageStateProblem => !PackageStateText.IsEmpty;

    private static LocalizedStatus ProblemText(string code) => LocalizedStatus.Key(code switch
    {
        ComponentProblemCodes.HostPolicyRequired => "component_center.package.problem.host_policy_required",
        ComponentProblemCodes.ExecutionUnavailable => "component_center.package.problem.execution_unavailable",
        ComponentProblemCodes.PackageUnresolved => "component_center.package.problem.unresolved",
        ComponentProblemCodes.PackageIndexUnavailable => "component_center.package.problem.index_unavailable",
        ComponentProblemCodes.PackageVersionMismatch => "component_center.package.problem.version_mismatch",
        ComponentProblemCodes.PackageAlreadyInstalled => "component_center.package.problem.already_installed",
        ComponentProblemCodes.PackageNoUpdate => "component_center.native.no_update",
        ComponentProblemCodes.PackageIdentityUnverified => "component_center.package.identity_unverified",
        ComponentProblemCodes.PackageOwnershipRequired => "component_center.native.ownership_required",
        ComponentProblemCodes.PackageAbsent => "component_center.package.problem.absent",
        ComponentProblemCodes.StateRevisionConflict => "component_center.package.problem.revision_conflict",
        ComponentProblemCodes.PlatformUnsupported => "component_center.package.problem.platform_unsupported",
        ComponentProblemCodes.SourceModeUnsupported => "component_center.package.problem.source_mode_unsupported",
        ComponentProblemCodes.StateUnavailable => "component_center.package.problem.state_unavailable",
        ComponentProblemCodes.RequestInvalid => "component_center.package.problem.request_invalid",
        ComponentProblemCodes.RecoveryRequired => "component_center.package.problem.recovery_required",
        _ => "component_center.package.problem.unknown"
    }, code);

    /// <summary>Reads the host's own resolution. It freezes a candidate; it never installs one.</summary>
    [RelayCommand] private Task ResolvePackageAsync() => ResolvePackageChangeAsync(null);
    private async Task ResolvePackageChangeAsync(RuntimeChange? change)
    {
        if (!CanResolvePackage || SelectedDefinition is not { } definition) return;
        var componentId = definition.ComponentId;
        _componentFreezes.Remove(componentId);
        using var ticket = _stateReads.Begin(componentId, _inspectionLifetime.Token);
        var accessRevision = _taskAccessRevision;
        bool Current() => ticket.IsCurrent && accessRevision == _taskAccessRevision && Runtime.CanRead
            && !Runtime.IsInvalidated && SelectedDefinition?.ComponentId == componentId;
        IsResolvingPackage = true;
        PackageFreezeNotice = LocalizedStatus.Key("component_center.package.running");
        NotifyPackage();
        try
        {
            var view = await _lifecycle!.StateAsync(componentId, ticket.Token);
            Runtime.SynchronizeAccess();
            if (!Current()) return;
            if (view.ComponentId != componentId) throw new InvalidDataException("component.response_invalid");
            _componentStates[componentId] = view;
            if (SelectedDefinition?.ComponentId != componentId) return;
            if (SelectedDefinition?.ComponentId == componentId)
            {
                // Fixing the manager for this component is part of preparing the plan, so it must not
                // discard the freeze this same method is about to store.
                _retargetingPackageManager = true;
                try { SelectedPackageManager = PackageManagers.FirstOrDefault(); }
                finally { _retargetingPackageManager = false; }
            }
            if (view.State is { } state)
            {
                var pins = view.PinnedArchives ?? [];
                var pin = pins.FirstOrDefault(item => item.ReleaseId == SelectedPinnedArchive?.ReleaseId) ?? pins.FirstOrDefault();
                _selectingPin = true;
                try { SelectedPinnedArchive = pin; }
                finally { _selectingPin = false; }
                if (state.Mode == ComponentSourceMode.ManagedArchive && state.Ownership != RuntimeOwnership.Absent && change is null)
                {
                    _componentFreezes.Remove(componentId);
                    PackageFreezeNotice = LocalizedStatus.Literal("");
                    return;
                }
                var request = new ComponentPlanRequest(componentId, state.HostId,
                    change ?? (state.Ownership == RuntimeOwnership.Absent ? RuntimeChange.Install : RuntimeChange.Update),
                    state.Revision, state.Mode, change == RuntimeChange.Uninstall || pin is null ? null : "host-pins", view.PinRevision,
                    0, change == RuntimeChange.Uninstall ? null : pin?.ReleaseId, change == RuntimeChange.Uninstall ? null : pin?.Version, KeepData: true, Guid.NewGuid().ToString("N"));
                if (!Runtime.CanManage || !view.CanEnter(ActionName(request.Change), request.Mode))
                {
                    PackageFreezeNotice = LocalizedStatus.Key("component_center.package.denied");
                    return;
                }
                var plan = await _lifecycle.PlanAsync(request, ticket.Token);
                Runtime.SynchronizeAccess();
                if (!Current()) return;
                _componentFreezes[componentId] = plan;
                PackageFreezeNotice = LocalizedStatus.Literal("");
            }
            else
            {
                _componentFreezes.Remove(componentId);
                // A state-less answer keeps its problem on the panel itself (PackageStateText), so the
                // notice only speaks for a host that answered with neither a state nor a problem.
                PackageFreezeNotice = view.Problems.Count == 0
                    ? LocalizedStatus.Key("component_center.package.failed") : LocalizedStatus.Literal("");
            }
        }
        catch (OperationCanceledException) when (_inspectionLifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or InvalidDataException or OperationCanceledException)
        {
            if (!Current()) return;
            PackageFreezeNotice = LocalizedStatus.Key(ex.Message switch
            {
                "component.permission_denied" => "component_center.package.denied",
                "component.unknown" => "component_center.package.unsupported",
                _ => "component_center.package.failed"
            });
        }
        finally { IsResolvingPackage = false; RefreshTree(); }
    }

    private void NotifyPackage()
    {
        OnPropertyChanged(nameof(CanUpdatePackage));
        OnPropertyChanged(nameof(CanUninstallPackage));
        foreach (var property in new[] { nameof(ShowRegisterPackage), nameof(CanRegisterPackage), nameof(HasExternalPackageChange), nameof(ExternalPackageChangeText), nameof(RegisterPackageText), nameof(PackageSourceActionText), nameof(ShowPackageInstall), nameof(CanApplyPackagePlan), nameof(CanChangeInstalledPackage), nameof(IsSystemPackage), nameof(IsNativeInstaller), nameof(IsDirectDownload), nameof(PackageManagers), nameof(HasPackageManagerChoice), nameof(SelectedPackageManagerText), nameof(PackageMethodTitle), nameof(PackageMethodHint), nameof(PlatformMethodText), nameof(ShowPackageChangeActions), nameof(ShowInstallOnlyNote), nameof(CanRefreshPackageSources), nameof(CanRecoverPackage), nameof(CanRecoverPostgreSql), nameof(PackageRecoveryText), nameof(PinnedArchiveCandidates), nameof(HasPinnedArchiveCandidates), nameof(PackageInstallation), nameof(CanInstallPackage), nameof(ShowPackageFreeze), nameof(CanResolvePackage), nameof(HasPackageFreeze),
            nameof(PackageInstalledText), nameof(PackageCandidateText), nameof(PackageRepositoryText),
            nameof(PackageDigestText), nameof(PackageAlsoInstallsText), nameof(PackageVerdictText), nameof(PackageStateText), nameof(HasPackageStateProblem) })
            OnPropertyChanged(property);
        InstallPackageCommand.NotifyCanExecuteChanged();
        foreach (var property in new[] { nameof(ShowNotIntegrated), nameof(ShowHeaderOpenApplication), nameof(SelectedStatusText), nameof(SelectedVersionText),
            nameof(HasSelectedVersion), nameof(SelectedHostSources), nameof(SelectedOtherSources) })
            OnPropertyChanged(property);
    }
}

/// <summary>
/// A frozen package names exactly one digest algorithm. Debian-style repositories publish SHA-256;
/// a flat vendor root may publish only MD5, so the label states which digest the host actually froze
/// instead of leaving the reader to infer it from the string length.
/// </summary>
internal static class ComponentDigestText
{
    internal static string Of(string? sha256, string? md5) => sha256 is { Length: 64 }
        ? "SHA-256 " + sha256
        : md5 is { Length: 32 } ? "MD5 " + md5 : "—";
}
