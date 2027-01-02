using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Protocol.Privileged;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Registry;

namespace RelaxKonOS.Client.Apps.Registry;

public sealed class RegistryClient(HttpClient http, IAuthSession session, IHostElevationBroker elevations, RelaxKonOS.Client.Services.PresentationSettingsChanges changes) : IServerRegistry
{
    private Guid? TargetUserId { get; init; }
    private RegistrySessionBinding? Bound { get; init; }

    private RegistrySessionBinding Capture()
    {
        var binding = Bound ?? new RegistrySessionBinding(session);
        binding.Check();
        return binding;
    }

    public IServerRegistry ForUser(Guid targetUserId) => new RegistryClient(http, session, elevations, changes)
    { TargetUserId = targetUserId, Bound = Capture() };

    public IServerRegistry ForServer(Guid instanceId)
    {
        var binding = Capture();
        var server = new ServerRuntimeRegistryClient(http, session, elevations, instanceId);
        binding.Check();
        return server;
    }

    public Task<bool> CheckElevationAsync(RegistryElevationQuery query, CancellationToken cancellationToken = default) =>
        SendCoreAsync<bool>(http, session, Capture(), HttpMethod.Post, RegistryApiRoutes.CheckElevation, query, cancellationToken);

    public Task<RegistryContextDto> GetContextAsync(CancellationToken cancellationToken = default) =>
        GetCoreAsync<RegistryContextDto>(Capture(), RegistryApiRoutes.Context, cancellationToken);

    public Task<IReadOnlyList<RegistryUserDto>> ListUsersAsync(CancellationToken cancellationToken = default)
    {
        var binding = Capture();
        return elevations.ExecuteAsync(HostElevationCapability.RegistryManage, "registry/users",
            () => GetCoreAsync<IReadOnlyList<RegistryUserDto>>(binding, RegistryApiRoutes.Users, cancellationToken), cancellationToken);
    }

    public async Task<IReadOnlyList<RegistryEntryDto>> ListValuesAsync(RegistryScope scope, string path, CancellationToken cancellationToken = default)
    {
        var rows = await GetAsync<IReadOnlyList<RegistryEntryDto>>($"{RegistryApiRoutes.Values}?scope={Uri.EscapeDataString(scope.ToString())}&path={Uri.EscapeDataString(path)}", cancellationToken);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row is null || !names.Add(row.Name)) throw new InvalidDataException("Invalid registry values.");
            VerifyEntry(row, scope, path, row.Name);
        }
        return rows;
    }

    public async Task<IReadOnlyList<RegistryKeyDto>> ListKeysAsync(RegistryScope scope, string parentPath, CancellationToken cancellationToken = default)
    {
        var rows = await GetAsync<IReadOnlyList<RegistryKeyDto>>($"{RegistryApiRoutes.Keys}?scope={Uri.EscapeDataString(scope.ToString())}&path={Uri.EscapeDataString(parentPath)}", cancellationToken);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var prefix = parentPath.Length == 0 ? "" : parentPath + "\\";
        foreach (var row in rows)
        {
            if (row is null || string.IsNullOrEmpty(row.Path) || !paths.Add(row.Path) ||
                !row.Path.StartsWith(prefix, StringComparison.Ordinal) || row.Path.Length == prefix.Length ||
                row.Path.AsSpan(prefix.Length).Contains('\\'))
                throw new InvalidDataException("Invalid registry child key.");
            VerifyAddress(row.Address, row.Scope, scope, row.Path);
        }
        return rows;
    }

    public async Task<RegistryKeyDto> CreateKeyAsync(CreateRegistryKeyRequest request, CancellationToken cancellationToken = default)
    {
        var saved = await SendAsync<RegistryKeyDto>(HttpMethod.Post, RegistryApiRoutes.Keys, request, cancellationToken);
        if (saved.Path != request.Path) throw new InvalidDataException("Unexpected registry key.");
        VerifyAddress(saved.Address, saved.Scope, request.Scope, saved.Path);
        return saved;
    }
    public Task DeleteKeyAsync(RegistryScope scope, string path, CancellationToken cancellationToken = default) =>
        SendAsync<object>(HttpMethod.Delete, $"{RegistryApiRoutes.Keys}?scope={Uri.EscapeDataString(scope.ToString())}&path={Uri.EscapeDataString(path)}", null, cancellationToken);
    public async Task<RegistryEntryDto> SaveAsync(PutRegistryEntryRequest request, CancellationToken cancellationToken = default)
    {
        var saved = await SendAsync<RegistryEntryDto>(HttpMethod.Put, RegistryApiRoutes.Values, request, cancellationToken);
        var binding = Capture();
        cancellationToken.ThrowIfCancellationRequested();
        VerifyEntry(saved, request.Scope, request.Path, request.Name);
        if (TargetUserId == binding.Actor) changes.Publish(saved);
        return saved;
    }
    public async Task<RegistryEntryDto> RenameAsync(RenameRegistryEntryRequest request, CancellationToken cancellationToken = default)
    {
        var saved = await SendAsync<RegistryEntryDto>(HttpMethod.Post, RegistryApiRoutes.RenameValue, request, cancellationToken);
        VerifyEntry(saved, request.Scope, request.Path, request.NewName);
        return saved;
    }

    private void VerifyEntry(RegistryEntryDto row, RegistryScope scope, string path, string name)
    {
        if (row.Path != path || string.IsNullOrEmpty(row.Name) || row.Name != name)
            throw new InvalidDataException("Unexpected registry entry.");
        VerifyAddress(row.Address, row.Scope, scope, path);
    }

    private void VerifyAddress(RegistryAddress? address, RegistryScope actual, RegistryScope expected, string path)
    {
        var owner = TargetUserId;
        var self = owner == session.CurrentUser?.Id;
        if (address is null || owner is null || address.OwnerUserId != owner || actual != expected ||
            address.Scope != expected || address.KeyPath != path || address.ScopeId == Guid.Empty ||
            !(expected switch
            {
                RegistryScope.User => address.ScopeId == owner,
                RegistryScope.Workspace => !self || address.ScopeId == session.CurrentWorkspace?.Id,
                RegistryScope.Device => self && address.ScopeId == session.CurrentDevice?.Id,
                _ => false
            }))
            throw new InvalidDataException("Unexpected registry address.");
    }

    public Task DeleteAsync(RegistryScope scope, string path, string name, CancellationToken cancellationToken = default) =>
        SendAsync<object>(HttpMethod.Delete, $"{RegistryApiRoutes.Values}?scope={Uri.EscapeDataString(scope.ToString())}&path={Uri.EscapeDataString(path)}&name={Uri.EscapeDataString(name)}", null, cancellationToken);

    private Task<T> GetAsync<T>(string route, CancellationToken cancellationToken) =>
        SendAsync<T>(HttpMethod.Get, route, null, cancellationToken);

    private async Task<T> SendAsync<T>(HttpMethod method, string route, object? body, CancellationToken cancellationToken)
    {
        var binding = Capture();
        var owner = TargetUserId ?? throw new InvalidOperationException("An explicit registry owner is required.");
        var ownedRoute = OwnedRoute(route, owner);
        Task<T> Send() => SendCoreAsync<T>(http, session, binding, method, ownedRoute, body, cancellationToken);
        var result = owner != binding.Actor
            ? await elevations.ExecuteAsync(HostElevationCapability.RegistryManage, "registry/users/" + owner.ToString("D"),
                Send, cancellationToken)
            : await Send();
        binding.Check(cancellationToken);
        return result;
    }
    private static string OwnedRoute(string route, Guid owner) => RegistryApiRoutes.ForUser(route, owner);
    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(RelaxKonOsJsonOptions.Default, cancellationToken);
        throw new RelaxKonOsAuthException(problem ?? new ProblemDetails("https://relaxkonos.app/problems/registry-failed", "Registry", (int)response.StatusCode, null, null));
    }

    private Task<T> GetCoreAsync<T>(RegistrySessionBinding binding, string route, CancellationToken ct) =>
        SendCoreAsync<T>(http, session, binding, HttpMethod.Get, route, null, ct);

    internal static async Task<T> SendCoreAsync<T>(HttpClient http, IAuthSession session, RegistrySessionBinding binding, HttpMethod method, string route, object? body, CancellationToken ct)
    {
        binding.Check(ct);
        if (session.Tokens is not { } tokens || binding.Origin is not { } origin)
            throw new InvalidOperationException(LocalizedText.Get("registry.error.sign_in", "Sign in to browse the configuration registry."));
        using var request = new HttpRequestMessage(method, new Uri(new Uri(origin), route.TrimStart('/')));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        binding.Bind(request);
        if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
        using var response = await http.SendAsync(request, ct);
        binding.Check(ct);
        try
        {
            await EnsureSuccessAsync(response, ct);
            if (typeof(T) == typeof(object)) return (T)(object)new object();
            return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, ct)
                ?? throw new InvalidOperationException(LocalizedText.Get("registry.error.empty_response", "The registry server returned an empty response."));
        }
        finally { binding.Check(ct); }
    }
}
