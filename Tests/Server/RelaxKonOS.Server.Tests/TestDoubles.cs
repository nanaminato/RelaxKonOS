using RelaxKonOS.ServerModule.Docker.Contracts;
using RelaxKonOS.ServerModule.SystemPerformance.Contracts;

sealed class CapturingPrivilegedTransport : IPrivilegedOperationTransport
{
    public PrivilegedOperationRequest? LastRequest { get; private set; }
    public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
    {
        LastRequest = request;
        return Task.FromResult(new PrivilegedOperationResult(true));
    }
}

sealed class SystemAuthenticationTransport(PrivilegedOperationResult result) : IPrivilegedOperationTransport
{
    public PrivilegedOperationRequest? LastRequest { get; private set; }
    public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
    {
        LastRequest = request;
        return Task.FromResult(result);
    }
}

sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Entries { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Entries.Add(formatter(state, exception));
}

sealed class FixtureHttpClientFactory(byte[] payload, string? redirect = null, IReadOnlyDictionary<string, byte[]>? pinnedPayloads = null) : IHttpClientFactory, IOutboundProxyHttpClientFactory, RelaxKonOS.ManagedRuntimes.IPinnedArchiveTransfer
{
    public string? LastClientName { get; private set; }
    public string? LastUserAgent { get; private set; }

    public HttpClient CreateClient(string name)
    {
        LastClientName = name;
        return new(new FixtureHandler(payload, request => LastUserAgent = request.Headers.UserAgent.ToString(), redirect));
    }

    public Task<HttpClient> CreateAsync(OutboundProxyTarget target, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var client = CreateClient(target.ToString());
        client.Timeout = timeout;
        return Task.FromResult(client);
    }

    public async Task CopyAsync(RelaxKonOS.Protocol.ManagedRuntimes.ComponentPinnedArchive pin, Stream destination,
        RelaxKonOS.Protocol.ManagedRuntimes.RuntimeDownloadProxy? proxy, CancellationToken ct)
    {
        if (redirect is not null) throw new RelaxKonOS.ManagedRuntimes.RuntimePolicyException("runtime.redirect_forbidden");
        var bytes = pinnedPayloads?.GetValueOrDefault(pin.Version) ?? payload;
        if (bytes.Length > pin.MaximumBytes) throw new RelaxKonOS.ManagedRuntimes.RuntimePolicyException("runtime.archive_too_large");
        await destination.WriteAsync(bytes, ct);
    }
    private sealed class FixtureHandler(byte[] payload, Action<HttpRequestMessage> inspect, string? redirect) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            inspect(request);
            if (redirect is not null && request.RequestUri!.Host == "github.com")
            {
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = new Uri(redirect);
                return Task.FromResult(response);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
        }
    }
}

sealed class StaticProxySettingsService : IProxySettingsReader
{
    public Task<ProxySettingsDto> GetAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ProxySettingsDto(false, false, true, true, false, "warning", 7890));


}

/// <summary>Proxy settings whose mixed port is chosen by the test, so listener probing is deterministic.</summary>
sealed class TestProxySettingsService(int mixedPort) : IProxySettingsReader
{
    public Task<ProxySettingsDto> GetAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ProxySettingsDto(false, false, true, true, false, "warning", mixedPort));


}

sealed class StaticProxySecretStore : IProxyControllerSecretStore
{
    public Task<string> GetOrCreateAsync(CancellationToken cancellationToken) => Task.FromResult("controller-secret");
    public Task<string?> ReadExistingAsync(CancellationToken cancellationToken) => Task.FromResult<string?>("controller-secret");
}

sealed class TestProxyPaths(string root, Func<string>? state = null) : IProxyPlatformPaths
{
    public string GetEngineVersionsDirectory(string engineId) => Path.Combine(root, "engines", engineId, "versions");
    public string GetEngineDataDirectory(string engineId) => Path.Combine(root, "engines", engineId, "data");
    public string GetProtectedConfigurationDirectory() => Path.Combine(root, "config");
    public string GetStateDirectory() => state?.Invoke() ?? Path.Combine(root, "state");
    public string GetSanitizedLogDirectory() => Path.Combine(root, "logs");
}

sealed class TestMihomoRuntimeProbe : IMihomoRuntimeProbe
{
    public Task<string?> GetVersionAsync(string executablePath, CancellationToken cancellationToken) => Task.FromResult(File.Exists(executablePath) ? "Mihomo v1.19.30" : null);
}

sealed class HealthyMihomoController : IMihomoControllerClient
{
    public Task<ControllerResult<bool>> IsReachableAsync(CancellationToken cancellationToken) => Task.FromResult(ControllerResult<bool>.Success(true));
    public Task<ControllerResult<IReadOnlyList<ProxyGroupDto>>> GetGroupsAsync(CancellationToken cancellationToken) => Task.FromResult(ControllerResult<IReadOnlyList<ProxyGroupDto>>.Success([]));
    public Task<string?> SelectGroupAsync(string groupName, string proxyName, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    public Task<ProxyControllerConfigurationDto> GetControllerConfigurationAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ProxyControllerConfigurationDto(new(ProxyRoutingMode.Rule), new(false, false, null)));
    public Task<string?> SetRoutingModeAsync(ProxyRoutingMode mode, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    public Task<ProxyDelayDto> TestProxyDelayAsync(string proxyName, string url, int timeoutMilliseconds, CancellationToken cancellationToken) => Task.FromResult(new ProxyDelayDto(proxyName, 42, false));
    public Task<ControllerResult<IReadOnlyList<ProxyConnectionDto>>> GetConnectionsAsync(CancellationToken cancellationToken) => Task.FromResult(ControllerResult<IReadOnlyList<ProxyConnectionDto>>.Success([]));
    public Task<ControllerResult<int>> GetConnectionCountAsync(CancellationToken cancellationToken) => Task.FromResult(ControllerResult<int>.Success(0));
    public Task<ProxyTrafficDto> GetTrafficAsync(CancellationToken cancellationToken) => Task.FromResult(new ProxyTrafficDto(0, 0, 0, 0, 0));
    public Task<string?> CloseConnectionAsync(string connectionId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    public Task<ControllerResult<IReadOnlyList<ProxyLogEntryDto>>> GetLogsAsync(int limit, CancellationToken cancellationToken) => Task.FromResult(ControllerResult<IReadOnlyList<ProxyLogEntryDto>>.Success([]));
    public Task<ControllerResult<bool>> GetTunEnabledAsync(CancellationToken cancellationToken) => Task.FromResult(ControllerResult<bool>.Success(false));
    public Task<ControllerResult<MihomoListenerState>> GetListenerStateAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ControllerResult<MihomoListenerState>.Success(new(7890, "info", false)));
    public Task<string?> ReloadAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
}

sealed class StaticGroupMihomoController(IReadOnlyList<ProxyGroupDto> groups) : IMihomoControllerClient
{
    public Task<ControllerResult<bool>> IsReachableAsync(CancellationToken cancellationToken) => Task.FromResult(ControllerResult<bool>.Success(true));
    public Task<ControllerResult<IReadOnlyList<ProxyGroupDto>>> GetGroupsAsync(CancellationToken cancellationToken) => Task.FromResult(ControllerResult<IReadOnlyList<ProxyGroupDto>>.Success(groups));
    public Task<string?> SelectGroupAsync(string groupName, string proxyName, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    public Task<ProxyControllerConfigurationDto> GetControllerConfigurationAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ProxyControllerConfigurationDto(new(ProxyRoutingMode.Rule), new(false, false, null)));
    public Task<string?> SetRoutingModeAsync(ProxyRoutingMode mode, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    public Task<ProxyDelayDto> TestProxyDelayAsync(string proxyName, string url, int timeoutMilliseconds, CancellationToken cancellationToken) => Task.FromResult(new ProxyDelayDto(proxyName, null, false));
    public Task<ControllerResult<IReadOnlyList<ProxyConnectionDto>>> GetConnectionsAsync(CancellationToken cancellationToken) => Task.FromResult(ControllerResult<IReadOnlyList<ProxyConnectionDto>>.Success([]));
    public Task<ControllerResult<int>> GetConnectionCountAsync(CancellationToken cancellationToken) => Task.FromResult(ControllerResult<int>.Success(0));
    public Task<ProxyTrafficDto> GetTrafficAsync(CancellationToken cancellationToken) => Task.FromResult(new ProxyTrafficDto(0, 0, 0, 0, 0));
    public Task<string?> CloseConnectionAsync(string connectionId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    public Task<ControllerResult<IReadOnlyList<ProxyLogEntryDto>>> GetLogsAsync(int limit, CancellationToken cancellationToken) => Task.FromResult(ControllerResult<IReadOnlyList<ProxyLogEntryDto>>.Success([]));
    public Task<ControllerResult<bool>> GetTunEnabledAsync(CancellationToken cancellationToken) => Task.FromResult(ControllerResult<bool>.Success(false));
    public Task<ControllerResult<MihomoListenerState>> GetListenerStateAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ControllerResult<MihomoListenerState>.Success(new(7890, "info", false)));
    public Task<string?> ReloadAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
}

sealed class DelayedHealthyMihomoController(int unavailableResponses) : IMihomoControllerClient
{
    private readonly HealthyMihomoController _healthy = new();
    private int _remainingUnavailableResponses = unavailableResponses;
    public int HealthChecks { get; private set; }

    public Task<ControllerResult<bool>> IsReachableAsync(CancellationToken cancellationToken)
    {
        HealthChecks++;
        return Task.FromResult(_remainingUnavailableResponses-- > 0
            ? ControllerResult<bool>.Failure(ProxyProblemCodes.ControllerUnavailable)
            : ControllerResult<bool>.Success(true));
    }
    public Task<ControllerResult<IReadOnlyList<ProxyGroupDto>>> GetGroupsAsync(CancellationToken cancellationToken) => _healthy.GetGroupsAsync(cancellationToken);
    public Task<string?> SelectGroupAsync(string groupName, string proxyName, CancellationToken cancellationToken) => _healthy.SelectGroupAsync(groupName, proxyName, cancellationToken);
    public Task<ProxyControllerConfigurationDto> GetControllerConfigurationAsync(CancellationToken cancellationToken) =>
        _healthy.GetControllerConfigurationAsync(cancellationToken);
    public Task<string?> SetRoutingModeAsync(ProxyRoutingMode mode, CancellationToken cancellationToken) => _healthy.SetRoutingModeAsync(mode, cancellationToken);
    public Task<ProxyDelayDto> TestProxyDelayAsync(string proxyName, string url, int timeoutMilliseconds, CancellationToken cancellationToken) => _healthy.TestProxyDelayAsync(proxyName, url, timeoutMilliseconds, cancellationToken);
    public Task<ControllerResult<IReadOnlyList<ProxyConnectionDto>>> GetConnectionsAsync(CancellationToken cancellationToken) => _healthy.GetConnectionsAsync(cancellationToken);
    public Task<ControllerResult<int>> GetConnectionCountAsync(CancellationToken cancellationToken) => _healthy.GetConnectionCountAsync(cancellationToken);
    public Task<ProxyTrafficDto> GetTrafficAsync(CancellationToken cancellationToken) => _healthy.GetTrafficAsync(cancellationToken);
    public Task<string?> CloseConnectionAsync(string connectionId, CancellationToken cancellationToken) => _healthy.CloseConnectionAsync(connectionId, cancellationToken);
    public Task<ControllerResult<IReadOnlyList<ProxyLogEntryDto>>> GetLogsAsync(int limit, CancellationToken cancellationToken) => _healthy.GetLogsAsync(limit, cancellationToken);
    public Task<ControllerResult<bool>> GetTunEnabledAsync(CancellationToken cancellationToken) => _healthy.GetTunEnabledAsync(cancellationToken);
    public Task<ControllerResult<MihomoListenerState>> GetListenerStateAsync(CancellationToken cancellationToken) => _healthy.GetListenerStateAsync(cancellationToken);
    public Task<string?> ReloadAsync(CancellationToken cancellationToken) => _healthy.ReloadAsync(cancellationToken);
}

sealed class TestProxyPrivilegedOperations : IProxyPrivilegedOperations
{
    public bool FailReplacement { get; set; }
    public bool FailServiceInstallation { get; set; }
    public bool FailUninstalledServiceRemoval { get; set; }
    public bool InstalledService { get; private set; }
    public int RestartCount { get; private set; }
    private ProxyPrivilegedResult Result(bool replacement = false) => replacement && FailReplacement ? new(false, ProxyProblemCodes.PrivilegedOperationUnavailable) : new(true);
    public Task<ProxyPrivilegedResult> InstallRuntimeAsync(InstallProxyRuntimeOperation request, CancellationToken cancellationToken) => Task.FromResult(Result());
    public Task<ProxyPrivilegedResult> RemoveRuntimeAsync(RemoveProxyRuntimeOperation request, CancellationToken cancellationToken) => Task.FromResult(Result());
    public Task<ProxyPrivilegedResult> ReplaceRuntimeAsync(ReplaceProxyRuntimeOperation request, CancellationToken cancellationToken) => Task.FromResult(Result(replacement: true));
    public Task<ProxyPrivilegedResult> InstallServiceAsync(InstallProxyServiceOperation request, CancellationToken cancellationToken)
    {
        if (FailServiceInstallation) return Task.FromResult(new ProxyPrivilegedResult(false, ProxyProblemCodes.PrivilegedOperationUnavailable));
        InstalledService = true; return Task.FromResult(Result());
    }
    public Task<ProxyPrivilegedResult> RemoveServiceAsync(RemoveProxyServiceOperation request, CancellationToken cancellationToken)
    {
        if (!InstalledService && FailUninstalledServiceRemoval) return Task.FromResult(new ProxyPrivilegedResult(false, ProxyProblemCodes.PrivilegedOperationUnavailable));
        InstalledService = false; return Task.FromResult(Result());
    }
    public Task<ProxyPrivilegedResult> SetServiceStartupAsync(SetProxyServiceStartupOperation request, CancellationToken cancellationToken) => Task.FromResult(Result());
    public Task<ProxyPrivilegedResult> StartServiceAsync(ProxyServiceOperation request, CancellationToken cancellationToken) => Task.FromResult(Result());
    public Task<ProxyPrivilegedResult> StopServiceAsync(ProxyServiceOperation request, CancellationToken cancellationToken) => Task.FromResult(Result());
    public Task<ProxyPrivilegedResult> RestartServiceAsync(ProxyServiceOperation request, CancellationToken cancellationToken) { RestartCount++; return Task.FromResult(Result()); }
    public Task<ProxyPrivilegedResult> WriteProtectedConfigurationAsync(WriteProxyConfigurationOperation request, CancellationToken cancellationToken) => Task.FromResult(Result());
    public Task<ProxyPrivilegedResult> RestoreNetworkConfigurationAsync(RestoreProxyNetworkOperation request, CancellationToken cancellationToken) => Task.FromResult(Result());
    public Task<ProxyPrivilegedResult> RepairServiceAsync(ProxyServiceOperation request, CancellationToken cancellationToken) => Task.FromResult(Result());
}

sealed class TransactionTestEngine : IProxyEngine
{
    public string EngineId => MihomoEngine.Id;
    public bool FailNextReload { get; set; }
    public string? NextReloadProblem { get; set; }
    public Action? BeforeNextReload { get; set; }
    public int ReloadCalls { get; private set; }
    public string? LastValidatedConfiguration { get; private set; }
    public List<string> ValidatedConfigurations { get; } = [];
    public Task<ProxyEngineCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken) => Task.FromResult(new ProxyEngineCapabilities(true, true, false, false, false, false));
    public Task<ProxyHealthDto> GetHealthAsync(CancellationToken cancellationToken) => Task.FromResult(new ProxyHealthDto(ProxyRuntimeState.Running, ProxyTunState.Disabled, ProxyHealthState.Healthy, true, true, true));
    public async Task<string?> ValidateConfigurationAsync(string configurationPath, CancellationToken cancellationToken)
    {
        LastValidatedConfiguration = await File.ReadAllTextAsync(configurationPath, cancellationToken);
        ValidatedConfigurations.Add(LastValidatedConfiguration);
        return null;
    }
    public Task<string?> ReloadAsync(CancellationToken cancellationToken)
    {
        ReloadCalls++;
        var before = BeforeNextReload; BeforeNextReload = null; before?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        var failed = FailNextReload; FailNextReload = false;
        var problem = NextReloadProblem; NextReloadProblem = null;
        return Task.FromResult(problem ?? (failed ? ProxyProblemCodes.ControllerUnavailable : null));
    }
    public Task<IReadOnlyList<ProxyGroupDto>> GetGroupsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ProxyGroupDto>>([]);
    public Task<string?> SelectGroupAsync(string groupName, string proxyName, CancellationToken cancellationToken) => Task.FromResult<string?>(ProxyProblemCodes.NotSupported);
    public Task<string?> SetRoutingModeAsync(ProxyRoutingMode mode, CancellationToken cancellationToken) => Task.FromResult<string?>(ProxyProblemCodes.NotSupported);
    public Task<ProxyDelayDto> TestProxyDelayAsync(string proxyName, string url, int timeoutMilliseconds, CancellationToken cancellationToken) => Task.FromResult(new ProxyDelayDto(proxyName, null, false, ProxyProblemCodes.NotSupported));
    public Task<string?> CloseConnectionAsync(string connectionId, CancellationToken cancellationToken) => Task.FromResult<string?>(ProxyProblemCodes.NotSupported);
}

sealed class TestProxyNetworkSafetyPlatform : IProxyNetworkSafetyPlatform
{
    public bool RestoreSucceeds { get; set; } = true;
    public bool SnapshotSafe { get; set; }
    public bool ApplySucceeds { get; set; } = true;
    public bool ManagementRouteVerifies { get; set; } = true;
    public int ApplyCount { get; private set; }
    public int RestoreCount { get; private set; }
    public Task<ProxyManagementRouteSnapshot?> CaptureManagementRouteAsync(IPAddress? managementAddress, CancellationToken cancellationToken) => Task.FromResult<ProxyManagementRouteSnapshot?>(new("test", DateTimeOffset.UtcNow, SnapshotSafe, "eth0", "192.0.2.1", ["loopback", "relaxkonos-listeners"], managementAddress is null ? [] : [managementAddress.ToString()]));
    public Task<bool> ApplyTunAsync(ProxyManagementRouteSnapshot snapshot, CancellationToken cancellationToken) { ApplyCount++; return Task.FromResult(ApplySucceeds); }
    public Task<bool> VerifyManagementRouteAsync(ProxyManagementRouteSnapshot snapshot, CancellationToken cancellationToken) => Task.FromResult(ManagementRouteVerifies);
    public Task<bool> RestoreAsync(ProxyManagementRouteSnapshot snapshot, CancellationToken cancellationToken) { RestoreCount++; return Task.FromResult(RestoreSucceeds); }
}

sealed class TestProxyTunRuntimeController : IProxyTunRuntimeController
{
    public int EnableCount { get; private set; }
    public int DisableCount { get; private set; }
    public ProxyManagementRouteSnapshot? LastSnapshot { get; private set; }
    public Guid LastOperationId { get; private set; }
    public bool EngineReportsEnabled { get; set; }
    public bool ObservationFails { get; set; }

    public async Task<string?> SetEnabledAsync(Guid operationId, ProxyManagementRouteSnapshot snapshot, bool enabled,
        Func<CancellationToken, Task>? beforeActivation, CancellationToken cancellationToken)
    {
        if (enabled) await beforeActivation!(cancellationToken);
        LastSnapshot = snapshot;
        LastOperationId = operationId;
        if (enabled) EnableCount++; else DisableCount++;
        EngineReportsEnabled = enabled;
        return null;
    }

    public Task<ProxyTunRuntimeObservation> IsEnabledAsync(CancellationToken cancellationToken) => Task.FromResult(
        ObservationFails
            ? new ProxyTunRuntimeObservation(false, false, ProxyProblemCodes.ControllerUnavailable)
            : new ProxyTunRuntimeObservation(true, EngineReportsEnabled));
}

sealed class DelegateHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handler(request);
}

sealed class TestHostEnvironment(string contentRoot) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = Environments.Development;
    public string ApplicationName { get; set; } = "RelaxKonOS.Server.Tests";
    public string ContentRootPath { get; set; } = contentRoot;
    public IFileProvider ContentRootFileProvider { get; set; } = new PhysicalFileProvider(contentRoot);
}

sealed class SilentInstallationProgress : IInstallationProgress
{
    public Guid OperationId { get; } = Guid.NewGuid();
    public Task ReportAsync(InstallationProgress progress, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

sealed class FakeWebServerProvider : IWebServerProvider
{
    public string ProviderId => "fake";
    public WebServerDto Instance { get; } = new("fake-instance", "fake", WebServerType.Nginx, WebServerManagementMode.Integrated,
        "/fake/nginx", null, "test", DateTimeOffset.UtcNow, new WebServerCapabilities(true, true, true));
    public WebServerIntegrationCandidateDto Candidate { get; } = new("fake-candidate", "fake", WebServerType.Nginx,
        "/fake/candidate-nginx", "/fake/nginx.conf", "test", DateTimeOffset.UtcNow);
    public string? IntegratedCandidateId { get; private set; }
    public bool CandidateVisible { get; set; } = true;

    internal Action? DuringDiscovery { get; set; }
    public Task<IReadOnlyList<WebServerDto>> DiscoverAsync(CancellationToken cancellationToken)
    {
        DuringDiscovery?.Invoke();
        return Task.FromResult<IReadOnlyList<WebServerDto>>([Instance]);
    }
    public Task<IReadOnlyList<WebServerIntegrationCandidateDto>> ListIntegrationCandidatesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<WebServerIntegrationCandidateDto>>(CandidateVisible ? [Candidate] : []);
    public Task<WebServerStatusDto?> GetStatusAsync(string instanceId, CancellationToken cancellationToken) => Task.FromResult<WebServerStatusDto?>(instanceId == Instance.Id ? new WebServerStatusDto(instanceId, WebServerRuntimeState.Running) : null);
    public Task<WebServerConfigTestResultDto?> TestConfigurationAsync(string instanceId, Func<Task<bool>> current, CancellationToken cancellationToken)
    {
        ConfigurationTests++;
        return Task.FromResult<WebServerConfigTestResultDto?>(new(true, ""));
    }
    internal int ConfigurationTests { get; private set; }
    public Task<WebServerOperationDto?> IntegrateCandidateAsync(string candidateId, string idempotencyKey, IntegrateWebServerRequest request, WebServerAdmission admission, CancellationToken cancellationToken)
    {
        if (candidateId != Candidate.Id) return Task.FromResult<WebServerOperationDto?>(null);
        IntegratedCandidateId = candidateId;
        return Task.FromResult<WebServerOperationDto?>(new(Guid.NewGuid(), candidateId, "integrate", WebServerOperationState.Succeeded,
            "completed", string.Empty, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
    }
    public Task<WebServerOperationDto?> ApplyLifecycleAsync(string instanceId, WebServerLifecycleAction action, string idempotencyKey, WebServerAdmission admission, CancellationToken cancellationToken) => Task.FromResult<WebServerOperationDto?>(null);
    public Task<WebServerOperationDto?> ReloadAsync(string instanceId, string idempotencyKey, WebServerAdmission admission, CancellationToken cancellationToken) => Task.FromResult<WebServerOperationDto?>(null);
    public Task<IReadOnlyList<WebServerSiteDto>?> ListSitesAsync(string instanceId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>([]);
    public Task<WebServerSiteDto?> UpsertSiteAsync(string instanceId, UpsertWebServerSiteRequest request, CancellationToken cancellationToken) => Task.FromResult<WebServerSiteDto?>(null);
    public Task<bool?> DeleteSiteAsync(string instanceId, string siteId, DeleteWebServerSiteRequest request, CancellationToken cancellationToken) => Task.FromResult<bool?>(false);
}

sealed class FakePerformanceSource : ISystemPerformanceSource
{
    private int _sample;
    public int SampleCount => Volatile.Read(ref _sample);

    public ValueTask<RelaxKonOS.Protocol.SystemMonitor.PerformanceInfoDto> GetInfoAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromResult(new RelaxKonOS.Protocol.SystemMonitor.PerformanceInfoDto(
            new("test", 1, 1, null, null), new(1000, 0), [new("fs:test", "test", "/test")],
            [new("disk:test", "test", null, [])], [new("net:test", "test", null, [])], new(true, false, false, true, false, true, true, false)));

    public ValueTask<RawPerformanceSample> ReadAsync(CancellationToken cancellationToken = default)
    {
        var index = Interlocked.Increment(ref _sample);
        return ValueTask.FromResult(new RawPerformanceSample(DateTimeOffset.UtcNow, index * System.Diagnostics.Stopwatch.Frequency,
            new RawCpuTimes(index * 100, index * 70, index * 20, index * 10, null, [new(index * 100, index * 70, index * 20, index * 10, null, [], null)], null),
            new RawMemory(1000, 600, null, null, 0, 0), [new("fs:test", 1000, 600)],
            [new("disk:test", index * 10, index * 5, index * 10, index * 5, index * 100, index * 100, index * 10, index * 5, 512)],
            [new("net:test", index * 500, index * 100, index * 5, index, 0, 0, 0, 0)], index));
    }
}

sealed class MemoryPermissionStore : IAppPermissionStore
{
    private readonly Dictionary<(AppId AppId, string Capability), IReadOnlyList<PermissionGrant>> _values = [];
    public IReadOnlyList<PermissionGrant> Get(AppId appId, string capability) =>
        _values.TryGetValue((appId, capability), out var values) ? values : Array.Empty<PermissionGrant>();
    public void Replace(AppId appId, string capability, IReadOnlyList<PermissionGrant> grants) => _values[(appId, capability)] = grants;
    public void Clear(AppId appId) { foreach (var key in _values.Keys.Where(key => key.AppId == appId).ToArray()) _values.Remove(key); }
}

sealed class TestPolicyProvider : IAppPolicyProvider
{
    public PermissionDecision GetDefaultDecision(AppIdentity identity, string capability, PermissionScope scope) =>
        identity.TrustLevel == AppTrustLevel.BuiltIn && capability == AppPermissions.ServerFilesRead && scope == PermissionScope.None
            ? PermissionDecision.Allow : PermissionDecision.Prompt;
}

/// <summary>
/// Pairs a proxy service with the recording configurator it was built around, so a test can prove
/// that the host was not touched without needing a real daemon-side mechanism.
/// </summary>
sealed class DockerProxyServiceFixture
{
    public DockerProxyServiceFixture(IDockerProxySettingsRepository settings, IDockerProxyResolver resolver,
        IDockerEngineService engine, bool supported, IDockerDesktopProxyReader? desktopProxy)
    {
        Configurator = new RecordingDockerEngineProxyConfigurator { IsSupported = supported };
        DesktopProxy = desktopProxy ?? new StaticDockerDesktopProxyReader(null);
        Service = new DockerProxyService(settings, resolver, Configurator, engine, DesktopProxy, NullLogger<DockerProxyService>.Instance);
    }

    public DockerProxyService Service { get; }
    public RecordingDockerEngineProxyConfigurator Configurator { get; }
    public IDockerDesktopProxyReader DesktopProxy { get; }
}

/// <summary>Stand-in for Docker Desktop's settings file, so a test controls what that app stores.</summary>
sealed class StaticDockerDesktopProxyReader(DockerDesktopProxyDto? snapshot) : IDockerDesktopProxyReader
{
    public DockerDesktopProxyDto? Snapshot { get; set; } = snapshot;

    public DockerDesktopProxyDto? Read() => Snapshot;
}

/// <summary>Stand-in for the host mechanism: records the lifecycle commands a caller asked for.</summary>
sealed class RecordingDockerEngineHostController : IDockerEngineHostController
{
    public List<DockerEngineAction> Requests { get; } = [];

    public string Platform => "test-mechanism";
    public bool IsSupported { get; set; } = true;
    public bool Succeed { get; set; } = true;

    public DockerDaemonObservation Sample { get; set; } = new(false, true, new string('a', 64));
    public Task<DockerDaemonObservation?> ObserveAsync(CancellationToken cancellationToken) =>
        Task.FromResult<DockerDaemonObservation?>(Sample);

    public Task<DockerEngineHostCommandResult> ApplyAsync(DockerEngineAction action, DockerDaemonObservation expected, CancellationToken cancellationToken = default)
    {
        TestAssert.Assert(expected == Sample, "Host received a different service instance.");
        Requests.Add(action);
        if (Succeed) Sample = new(action != DockerEngineAction.Stop, true, new string('b', 64));
        return Task.FromResult(Succeed
            ? new DockerEngineHostCommandResult(true, string.Empty, Sample)
            : new DockerEngineHostCommandResult(false, DockerEngineProblem.ActionFailed));
    }
}

/// <summary>Stand-in for the daemon-side writer: records which host changes were requested.</summary>
sealed class RecordingDockerEngineProxyConfigurator : IDockerEngineProxyConfigurator
{
    public List<bool> Requests { get; } = [];

    public string Platform { get; set; } = "test-mechanism";
    public bool IsSupported { get; set; } = true;
    public bool Succeed { get; set; } = true;

    private bool _configured;
    private string Revision => new((char)('A' + Requests.Count), 64);
    public Task<DockerProxyObservation?> ObserveAsync(CancellationToken cancellationToken) =>
        Task.FromResult<DockerProxyObservation?>(new(Revision, _configured));

    public Task<DockerEngineProxyApplyResult> ApplyAsync(bool enabled, DockerProxyResolution resolution, string revision, CancellationToken cancellationToken = default)
    {
        TestAssert.Assert(revision == Revision, "Missing native Docker proxy revision.");
        Requests.Add(enabled);
        if (Succeed) _configured = enabled;
        return Task.FromResult(Succeed
            ? new DockerEngineProxyApplyResult(true, string.Empty, DockerProxyDetail.RestartPending)
            : new DockerEngineProxyApplyResult(false, DockerProxyProblem.EngineApplyFailed));
    }
}

/// <summary>
/// Docker engine stub. Only <c>GetProxyStateAsync</c> and <c>GetStatusAsync</c> are exercised by the
/// proxy and engine-control services; every other member throws, so a future call through this stub
/// fails loudly rather than silently.
/// </summary>
class StubDockerEngine : DispatchProxy
{
    public DockerEngineProxyState? State { get; set; }
    public DockerStatusDto? Status { get; set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
    {
        nameof(IDockerEngineService.GetProxyStateAsync) => Task.FromResult(State),
        nameof(IDockerEngineService.GetStatusAsync) => Task.FromResult(Status ?? new DockerStatusDto(true, string.Empty, "29.8.0", "linux", "x64")),
        _ => throw new NotSupportedException(targetMethod?.Name),
    };
}

sealed class TestRuntimeDownloadProxyProvider : RelaxKonOS.Server.ManagedRuntimes.IRuntimeDownloadProxyProvider
{
    public Task<RelaxKonOS.Protocol.ManagedRuntimes.RuntimeDownloadProxy?> ResolveAsync(CancellationToken ct) =>
        Task.FromResult<RelaxKonOS.Protocol.ManagedRuntimes.RuntimeDownloadProxy?>(null);
}
