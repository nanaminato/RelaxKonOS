using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Deployment;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.WindowManager;
using AppContext = RelaxKonOS.AppSDK.AppContext;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

/// <summary>
/// The one answer a launch check may act on. <see cref="NotRequired"/> exists because a component the
/// connected host cannot provide (a Linux-only distribution package on Windows) is not a missing
/// dependency: refusing to open the application would invent a prerequisite nobody can satisfy.
/// </summary>
public enum ComponentAvailabilityKind { Unknown, Missing, Installed, External, Recovery, Busy, NoPermission, NotRequired }

public sealed record ApplicationAvailability(AppId ApplicationId, string? ServerIdentity, string ComponentId,
    ComponentAvailabilityKind State, string? ActualHostId = null, Guid? InstallationId = null,
    DeploymentPackageKind? PackageKind = null)
{
    internal long PermissionRevision { get; init; }

    /// <summary>An installed service being stopped or unhealthy is still a reason to open its business console.</summary>
    public bool CanOpen => State is ComponentAvailabilityKind.Installed or ComponentAvailabilityKind.NotRequired
        // An external copy is usable only where the application itself resolves the executable; the
        // catalog owns that closed set so no dependency is waived by accident.
        || PackageKind is null && (ComponentId == "postgresql" && State is ComponentAvailabilityKind.Recovery or ComponentAvailabilityKind.Busy
        || State is ComponentAvailabilityKind.External && ComponentCatalog.AllowsExternalLaunch(ComponentId));
}

public interface IApplicationAvailabilityUi
{
    Task<bool> ShowAsync(ApplicationAvailability availability);
}

/// <summary>Read-only application-list observations; refresh cannot launch or authorize anything.</summary>
public interface IApplicationAvailabilityProvider
{
    event EventHandler? Changed;
    bool RequiresCheck(ApplicationManifest manifest);
    ApplicationAvailability? GetCached(AppId app);
    Task<ApplicationAvailability?> RefreshAsync(ApplicationManifest manifest);
}

/// <summary>One component's contribution to a launch decision, before the alternatives are combined.</summary>
public sealed record ComponentAvailabilityReading(string ComponentId, ComponentAvailabilityKind State,
    string? ActualHostId = null, Guid? InstallationId = null);

/// <summary>Fresh, permission-gated observation on every launch, including existing-window reuse.</summary>
public sealed partial class ApplicationAvailabilityService : IApplicationLaunchGuard, IApplicationAvailabilityProvider, IDisposable
{
    private readonly IAuthSession _session;
    private readonly IServiceProvider _services;
    private readonly IApplicationAvailabilityUi _ui;
    public ApplicationAvailabilityService(IAuthSession session, IServiceProvider services, IApplicationAvailabilityUi ui)
    {
        this._session = session; this._services = services; this._ui = ui;
        session.StateChanged += SessionChanged;
    }
    private void SessionChanged(object? sender, AuthSessionStateChangedEventArgs e) => Clear();
    private long _generation;
    private readonly Dictionary<string, object> _componentRequests = [];
    private readonly object _cacheLock = new();
    private readonly Dictionary<(string Server, Guid User, string Application), ApplicationAvailability> _observations = [];
    public event EventHandler? Changed;
    /// <summary>Every component-backed application is checked through the same generic state route.</summary>
    public bool RequiresCheck(ApplicationManifest manifest) => ComponentCatalog.LaunchGate(manifest.Id.Value) is not null
        || InstalledRequiredDependencies(manifest.Id).Count > 0;
    public ApplicationAvailability? GetCached(AppId app)
    {
        if (_session.State != AuthSessionState.Authenticated
            || _session.ServiceId is not { } server || _session.CurrentUser is not { } user)
            return ReadOfflinePackageAvailability(app);
        var key = (server, user.Id, app.Value);
        ApplicationAvailability? cached;
        lock (_cacheLock) cached = _observations.GetValueOrDefault(key);
        if (cached is { PackageKind: null, ServerIdentity: not null }
            && (!CanRead(app) || cached.PermissionRevision != ReadRevision(app))) return null;
        lock (_cacheLock) return ReferenceEquals(cached, _observations.GetValueOrDefault(key)) ? cached : null;
    }

    private long ReadRevision(AppId app) => _services.GetRequiredService<IAppPermissionManager>()
        .GetRevision(app, AppPermissions.ServerComponentsRead);

    private bool CanRead(AppId app)
    {
        if (_services.GetService<IAppPermissionRequestService>()?.GetStatus(app, AppPermissions.ServerComponentsRead)
            == AppPermissionStatus.Granted) return true;
        if (_session.ServiceId is { } server && _session.CurrentUser is { } user)
        {
            var key = (server, user.Id, app.Value);
            lock (_cacheLock)
            {
                _componentRequests.Remove(app.Value);
                if (_observations.GetValueOrDefault(key) is { PackageKind: null })
                    _observations.Remove(key);
            }
        }
        return false;
    }

    public async Task<bool> CheckAsync(AppContext context, ManagedWindow? existingWindow)
    {
        var login = _session.CurrentSession;
        var server = _session.ServiceId;
        var user = _session.CurrentUser?.Id;
        bool Current() => ReferenceEquals(login, _session.CurrentSession) && _session.State == AuthSessionState.Authenticated
            && _session.ServiceId == server && _session.CurrentUser?.Id == user;
        var required = InstalledRequiredDependencies(context.AppId);
        if (required.Count > 0)
        {
            var dependency = await ObservePackageDependenciesAsync(context.AppId, required);
            if (dependency is null || dependency.ServerIdentity is not null && !Current()) return false;
            if (!dependency.CanOpen)
            {
                if (await _ui.ShowAsync(dependency) && (Current() || dependency.ServerIdentity is null))
                {
                    if (dependency.PackageKind == DeploymentPackageKind.ServerModule)
                    {
                        if (server is not null)
                            ComponentCenterEntry.OpenManagement(ComponentCenterNavigation.ServerModules(server, dependency.ComponentId),
                                uri => context.Activations.Activate(uri));
                    }
                    else
                        _services.GetService<RelaxKonOS.Runtime.ApplicationManager>()?.Launch(new AppId("relaxkonos.appinstaller"));
                }
                return false;
            }
            if (ComponentCatalog.LaunchGate(context.AppId.Value) is null) return true;
        }
        var result = await ObserveAsync(context, requestPermission: true);
        if (result is null || !Current() || !ReferenceEquals(result, GetCached(context.AppId))) return false;
        if (result.CanOpen) return true;
        var openCenter = await _ui.ShowAsync(result);
        if (openCenter && Current() && ReferenceEquals(result, GetCached(context.AppId))
            && result.State is ComponentAvailabilityKind.Missing or ComponentAvailabilityKind.External
            or ComponentAvailabilityKind.Recovery or ComponentAvailabilityKind.Busy)
            ComponentCenterEntry.OpenManagement(ComponentCenterNavigation.Component(server!, context.AppId.Value, result.ComponentId,
                result.State is ComponentAvailabilityKind.Recovery or ComponentAvailabilityKind.Busy ? ComponentCenterPage.Tasks : ComponentCenterPage.All),
                uri => context.Activations.Activate(uri));
        return false;
    }

    /// <summary>Passive display refresh never prompts for permissions, opens an app, or redirects to installation.</summary>
    public async Task<ApplicationAvailability?> RefreshAsync(ApplicationManifest manifest)
    {
        var required = InstalledRequiredDependencies(manifest.Id);
        var hasComponent = ComponentCatalog.LaunchGate(manifest.Id.Value) is not null;
        if (required.Count > 0)
        {
            var result = await ObservePackageDependenciesAsync(manifest.Id, required);
            if (result is not { CanOpen: true } || !hasComponent) return result;
        }
        return hasComponent ? await ObserveAsync(new AppContext(manifest.Id, _services.GetRequiredService<IWindowManager>(),
            _services, manifest), requestPermission: false) : null;
    }

    private async Task<ApplicationAvailability?> ObserveAsync(AppContext context, bool requestPermission)
    {
        if (ComponentCatalog.LaunchGate(context.AppId.Value) is not { } gate) return null;
        var login = _session.CurrentSession;
        var server = _session.ServiceId;
        var user = _session.CurrentUser?.Id;
        if (_session.State != AuthSessionState.Authenticated || login is null || server is null || user is null) return null;
        bool Current() => ReferenceEquals(login, _session.CurrentSession) && _session.State == AuthSessionState.Authenticated
            && _session.ServiceId == server && _session.CurrentUser?.Id == user;
        var request = new object();
        lock (_cacheLock) _componentRequests[context.AppId.Value] = request;
        bool Latest()
        {
            lock (_cacheLock) return _componentRequests.GetValueOrDefault(context.AppId.Value) == request;
        }
        using var lifetime = new CancellationTokenSource();
        EventHandler<AuthSessionStateChangedEventArgs> changed = (_, _) => { if (!Current()) lifetime.Cancel(); };
        _session.StateChanged += changed;
        ApplicationAvailability result;
        long revision = -1;
        try
        {
            // Reading component state is the only capability this check needs, so it asks for exactly
            // that permission on the application's own scope and for nothing else.
            var permission = context.Permissions.GetStatus(AppPermissions.ServerComponentsRead);
            if (requestPermission && permission == AppPermissionStatus.Undecided)
                permission = await context.Permissions.RequestAsync(AppPermissions.ServerComponentsRead, lifetime.Token);
            if (!Current() || !Latest()) return null;
            if (permission != AppPermissionStatus.Granted
                || context.Permissions.GetStatus(AppPermissions.ServerComponentsRead) != AppPermissionStatus.Granted)
                result = new ApplicationAvailability(context.AppId, null, gate.ComponentIds[0], ComponentAvailabilityKind.NoPermission);
            else
            {
                // Resolve the typed client after authentication, so it binds this login rather than process startup.
                revision = ReadRevision(context.AppId);
                lifetime.CancelAfter(TimeSpan.FromSeconds(15));
                var lifecycle = _services.GetRequiredService<IComponentLifecycleClient>();
                var readings = await Task.WhenAll(gate.ComponentIds.Select(componentId =>
                {
                    if (!Current() || !Latest() || lifetime.IsCancellationRequested || !CanRead(context.AppId) || revision != ReadRevision(context.AppId))
                        return Task.FromResult(new ComponentAvailabilityReading(componentId, ComponentAvailabilityKind.Unknown));
                    return ComponentAvailabilityProbe.ReadAsync(lifecycle, componentId, lifetime.Token);
                }));
                if (!Current() || lifetime.IsCancellationRequested) return null;
                result = Combine(context.AppId, server, readings);
            }
        }
        catch (OperationCanceledException)
        {
            return null; // A cancelled observation says nothing about the dependency, so it is not recorded.
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or FormatException
            or HttpRequestException or System.Text.Json.JsonException)
        {
            result = new ApplicationAvailability(context.AppId, server, gate.ComponentIds[0], ComponentAvailabilityKind.Unknown);
        }
        finally { _session.StateChanged -= changed; }
        if (!Current() || !Latest()) return null;
        if (result.ServerIdentity is not null)
        {
            if (revision < 0 || !CanRead(context.AppId) || revision != ReadRevision(context.AppId)) return null;
            result = result with { PermissionRevision = revision };
        }
        bool didChange;
        lock (_cacheLock)
        {
            if (_componentRequests.GetValueOrDefault(context.AppId.Value) != request) return null;
            var key = (server, user.Value, context.AppId.Value);
            didChange = !_observations.TryGetValue(key, out var previous) || previous != result;
            _observations[key] = result;
        }
        if (didChange) Changed?.Invoke(this, EventArgs.Empty);
        return result;
    }

    /// <summary>
    /// Reads the host's normalized component state. Recovery and an active operation are measured
    /// facts and outrank every ownership answer; ownership then decides whether anything is installed.
    /// A host that declares the component unsupported on its platform has no dependency to satisfy.
    /// </summary>
    public static ComponentAvailabilityKind Classify(ComponentStateView view)
    {
        if (view.State is { } measured && measured.ComponentId != view.ComponentId) return ComponentAvailabilityKind.Unknown;
        if (view.OperationStatus == ComponentOperationStatus.Active) return ComponentAvailabilityKind.Busy;
        if (view.State is not { } state)
            return view.OperationStatus == ComponentOperationStatus.None
                && view.Observation.Outcome == RelaxKonOS.Protocol.Common.ObservationOutcome.Unsupported
                ? ComponentAvailabilityKind.NotRequired : ComponentAvailabilityKind.Unknown;
        if (view.OperationStatus == ComponentOperationStatus.RecoveryRequired) return ComponentAvailabilityKind.Recovery;
        if (view.OperationStatus == ComponentOperationStatus.ReviewRequired) return ComponentAvailabilityKind.Unknown;
        if (view.Observation.Outcome != RelaxKonOS.Protocol.Common.ObservationOutcome.Complete)
            return ComponentAvailabilityKind.Unknown;
        return state.Ownership switch
        {
            RuntimeOwnership.Unknown => ComponentAvailabilityKind.Unknown,
            RuntimeOwnership.External => ComponentAvailabilityKind.External,
            RuntimeOwnership.Absent => ComponentAvailabilityKind.Missing,
            _ => ComponentAvailabilityKind.Installed
        };
    }

    /// <summary>
    /// Combines alternatives into the one state a launch acts on. An installed alternative opens the
    /// application; otherwise the most decisive blocker is reported, in an order that never lets a
    /// known absence hide a pending recovery or an unknown answer.
    /// </summary>
    public static ApplicationAvailability Combine(AppId app, string server, IReadOnlyList<ComponentAvailabilityReading> readings)
    {
        var chosen = readings.FirstOrDefault(reading => reading.State == ComponentAvailabilityKind.Installed)
            ?? new[] { ComponentAvailabilityKind.Recovery, ComponentAvailabilityKind.Busy, ComponentAvailabilityKind.External,
                    ComponentAvailabilityKind.NoPermission, ComponentAvailabilityKind.Unknown, ComponentAvailabilityKind.Missing,
                    ComponentAvailabilityKind.NotRequired }
                .Select(kind => readings.FirstOrDefault(reading => reading.State == kind))
                .First(reading => reading is not null)!;
        if (chosen.State == ComponentAvailabilityKind.Missing && readings.Any(r => r.State != ComponentAvailabilityKind.Missing))
            return new ApplicationAvailability(app, server, chosen.ComponentId, ComponentAvailabilityKind.Unknown);
        return new ApplicationAvailability(app, server, chosen.ComponentId, chosen.State, chosen.ActualHostId, chosen.InstallationId);
    }

    public void Clear()
    {
        lock (_cacheLock) { _generation++; _componentRequests.Clear(); _observations.Clear(); }
        Changed?.Invoke(this, EventArgs.Empty);
    }
    public void Dispose() { _session.StateChanged -= SessionChanged; Clear(); }
}

/// <summary>
/// The one read every dependency surface uses. It never turns a transport or permission problem into
/// "not installed": an unreadable component is <see cref="ComponentAvailabilityKind.Unknown"/>, so a
/// settings page and a launch check can never disagree about what absence means.
/// </summary>
public static class ComponentAvailabilityProbe
{
    public static async Task<ComponentAvailabilityReading> ReadAsync(IComponentLifecycleClient lifecycle,
        string componentId, CancellationToken ct)
    {
        try
        {
            var view = await lifecycle.StateAsync(componentId, ct);
            return new ComponentAvailabilityReading(componentId, ApplicationAvailabilityService.Classify(view), view.State?.HostId, view.CommittedOperationId);
        }
        catch (HttpRequestException ex)
        {
            return new ComponentAvailabilityReading(componentId, ex.StatusCode is System.Net.HttpStatusCode.Forbidden
                or System.Net.HttpStatusCode.Unauthorized ? ComponentAvailabilityKind.NoPermission : ComponentAvailabilityKind.Unknown);
        }
        catch (InvalidOperationException ex) when (ex.Message == "component.permission_denied")
        {
            return new ComponentAvailabilityReading(componentId, ComponentAvailabilityKind.NoPermission);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException
            or InvalidDataException or FormatException or System.Text.Json.JsonException)
        {
            return new ComponentAvailabilityReading(componentId, ComponentAvailabilityKind.Unknown);
        }
    }
}
