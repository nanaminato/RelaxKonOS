using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Runtime;
using CoreAppPermissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

/// <summary>
/// Only durable user decisions belong on disk. An unreadable store disables implicit grants.
/// </summary>
public sealed class JsonAppPermissionManager : IAppPermissionManager, IAppPermissionStore, IDisposable
{
    private const int ModelVersion = 2;
    private readonly ApplicationManager _applications;
    private readonly string _path;
    private readonly bool _useEncryption;
    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private ITimer? _expiry;
    private volatile bool _disposed;
    private readonly Dictionary<string, List<BoundGrant>> _grants;
    private readonly Dictionary<string, List<BoundGrant>> _temporary = new(StringComparer.Ordinal);
    private readonly IAppPolicyProvider _policies;
    private readonly IPermissionEvaluator _evaluator;

    private readonly Dictionary<(string App, string Capability), long> _revisions = [];

    public long GetRevision(AppId appId, string permissionId)
    {
        lock (_gate)
        {
            if (_disposed) return -1;
            if (_temporary.Count > 0) ScheduleExpiry();
            _revisions.TryAdd((appId.Value, permissionId), 0);
            return _revisions[(appId.Value, permissionId)];
        }
    }

    private void Invalidate(string app, string capability)
    {
        var key = (app, capability);
        _revisions[key] = _revisions.GetValueOrDefault(key) + 1;
    }

    private void InvalidateAll(AppId appId)
    {
        foreach (var key in _revisions.Keys.Where(k => k.App == appId.Value).ToArray())
            Invalidate(key.App, key.Capability);
    }

    internal bool StoreUnavailable { get; }

    public JsonAppPermissionManager(ApplicationManager applications) : this(applications, ClientDataPaths.Root) { }

    internal JsonAppPermissionManager(ApplicationManager applications, string root, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _applications = applications;
        _useEncryption = OperatingSystem.IsWindows();
        _path = Path.Combine(root, _useEncryption ? "app-permissions-v2.dat" : "app-permissions-v2.json");
        try { _grants = Load(_path, _useEncryption); }
        catch (Exception error) when (error is JsonException or CryptographicException or IOException
            or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            StoreUnavailable = true;
            _grants = new(StringComparer.Ordinal);
        }
        _policies = new BuiltInAppPolicyRegistry(applications);
        _evaluator = new AppPermissionEvaluator(_policies, this, _clock);
    }

    public bool IsGranted(AppId appId, string permissionId) =>
        GetDecision(appId, permissionId) == PermissionDecision.Allow;

    public AppPermissionStatus GetUserDecision(AppId appId, string permissionId)
    {
        if (StoreUnavailable) return AppPermissionStatus.Denied;
        var grants = Get(appId, permissionId).Where(grant => grant.Scope.Matches(PermissionScope.None));
        if (grants.Any(grant => grant.Source == GrantSource.ExplicitDeny)) return AppPermissionStatus.Denied;
        return grants.Any(grant => grant.Source == GrantSource.User)
            ? AppPermissionStatus.Granted : AppPermissionStatus.Undecided;
    }

    public AppPermissionStatus GetStatus(AppId appId, string permissionId) => GetDecision(appId, permissionId) switch
    {
        PermissionDecision.Allow => AppPermissionStatus.Granted,
        PermissionDecision.Deny => AppPermissionStatus.Denied,
        _ => AppPermissionStatus.Undecided,
    };

    public void SetGranted(AppId appId, string permissionId, bool granted) =>
        SetStatus(appId, permissionId, granted ? AppPermissionStatus.Granted : AppPermissionStatus.Denied);

    public void SetStatus(AppId appId, string permissionId, AppPermissionStatus status)
    {
        _ = RequireDeclared(appId, permissionId);
        var source = status switch
        {
            AppPermissionStatus.Granted => GrantSource.User,
            AppPermissionStatus.Denied => GrantSource.ExplicitDeny,
            AppPermissionStatus.Undecided => (GrantSource?)null,
            _ => throw new ArgumentOutOfRangeException(nameof(status)),
        };
        Replace(appId, permissionId, source is null
            ? Array.Empty<PermissionGrant>()
            : [new PermissionGrant(appId, permissionId, PermissionScope.None, source.Value)]);
    }

    /// <summary>Creates a non-persistent session approval; it expires automatically.</summary>
    public void AllowSession(AppId appId, string permissionId, TimeSpan lifetime)
    {
        _ = RequireDeclared(appId, permissionId);
        RequireAvailable();
        if (lifetime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lifetime));
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var subject = RequireSubject(appId);
            var retained = _temporary.TryGetValue(appId.Value, out var existing)
                ? existing.Where(item => item.Decision.Capability != permissionId).ToList()
                : [];
            var started = _clock.GetTimestamp();
            retained.Add(new BoundGrant(subject.Key, new PermissionGrant(appId, permissionId, PermissionScope.None,
                GrantSource.Temporary, _clock.GetUtcNow().Add(lifetime)))
                { Lifetime = subject.Lifetime, Started = started, Duration = lifetime });
            _temporary[appId.Value] = retained;
            Invalidate(appId.Value, permissionId);
            ScheduleExpiry();
        }
    }

    // Called under _gate. Use the earlier deadline so a wall-clock adjustment cannot extend a grant.
    private void ScheduleExpiry()
    {
        if (_disposed) return;
        var utc = _clock.GetUtcNow();
        var stamp = _clock.GetTimestamp();
        var next = TimeSpan.FromDays(1);
        foreach (var (id, items) in _temporary.ToArray())
        {
            items.RemoveAll(item =>
            {
                if (item.Lifetime.IsCancellationRequested || item.Decision.ExpiresAt is not { } expires)
                {
                    Invalidate(id, item.Decision.Capability);
                    return true;
                }
                var remaining = item.Duration - _clock.GetElapsedTime(item.Started, stamp);
                if (expires - utc < remaining) remaining = expires - utc;
                if (remaining <= TimeSpan.Zero) { Invalidate(id, item.Decision.Capability); return true; }
                if (remaining < next) next = remaining;
                return false;
            });
            if (items.Count == 0) _temporary.Remove(id);
        }
        if (_temporary.Count == 0)
        {
            _expiry?.Dispose();
            _expiry = null;
            return;
        }
        _expiry ??= _clock.CreateTimer(_ => { lock (_gate) ScheduleExpiry(); },
            null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _expiry.Change(next < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : next, Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _expiry?.Dispose();
            _expiry = null;
            _temporary.Clear();
        }
    }

    public void Clear(AppId appId)
    {
        lock (_gate)
        {
            RequireAvailable();
            if (_grants.TryGetValue(appId.Value, out var prior))
            {
                _grants.Remove(appId.Value);
                try { Save(_path, _grants, _useEncryption); }
                catch { _grants[appId.Value] = prior; throw; }
            }
            _temporary.Remove(appId.Value);
            InvalidateAll(appId);
            ScheduleExpiry();
        }
    }

    /// <summary>Resets the candidate's authorization and provides an undo for a failed package replacement.</summary>
    internal Action ResetForPackageUpdate(AppId appId)
    {
        lock (_gate)
        {
            _grants.TryGetValue(appId.Value, out var persisted);
            _temporary.TryGetValue(appId.Value, out var session);
            try { Clear(appId); }
            catch
            {
                RestoreInMemory();
                throw;
            }

            return () =>
            {
                lock (_gate)
                {
                    var candidateHadGrants = _grants.ContainsKey(appId.Value);
                    RestoreInMemory();
                    InvalidateAll(appId);
                    if (persisted is not null || candidateHadGrants) Save(_path, _grants, _useEncryption);
                }
            };

            void RestoreInMemory()
            {
                if (persisted is null) _grants.Remove(appId.Value);
                else _grants[appId.Value] = persisted;
                if (session is null) _temporary.Remove(appId.Value);
                else _temporary[appId.Value] = session;
                ScheduleExpiry();
            }
        }
    }

    public IReadOnlyList<PermissionGrant> Get(AppId appId, string capability)
    {
        lock (_gate)
        {
            if (_temporary.Count > 0) ScheduleExpiry();
            if (CurrentSubject(appId) is not { } subject) return [];
            return (_grants.TryGetValue(appId.Value, out var values) ? values : [])
                .Concat(_temporary.TryGetValue(appId.Value, out var temporary) ? temporary : [])
                .Where(item => item.Decision.Source == GrantSource.ExplicitDeny ||
                    item.Subject == subject.Key && !item.Lifetime.IsCancellationRequested)
                .Select(item => item.Decision)
                .Where(grant => grant.Capability == capability && grant.IsActive(_clock.GetUtcNow())).ToArray();
        }
    }

    public void Replace(AppId appId, string capability, IReadOnlyList<PermissionGrant> grants)
    {
        if (!CoreAppPermissions.IsKnown(capability)) throw new ArgumentOutOfRangeException(nameof(capability));
        if (grants.Any(grant => grant.AppId != appId || grant.Capability != capability))
            throw new ArgumentException("A grant must belong to the selected application and capability.", nameof(grants));
        RequireAvailable();
        if (grants.Any(grant => !IsDurable(grant)))
            throw new ArgumentException("Only durable user decisions can be persisted.", nameof(grants));
        lock (_gate)
        {
            var subject = RequireSubject(appId);
            var retained = _grants.TryGetValue(appId.Value, out var existing)
                ? existing.Where(item => item.Decision.Capability != capability).ToList()
                : [];
            retained.AddRange(grants.Select(grant => new BoundGrant(subject.Key, grant)));
            if (retained.Count == 0) _grants.Remove(appId.Value);
            else _grants[appId.Value] = retained;
            try { Save(_path, _grants, _useEncryption); }
            catch
            {
                if (existing is null) _grants.Remove(appId.Value);
                else _grants[appId.Value] = existing;
                throw;
            }
            if (_temporary.TryGetValue(appId.Value, out var temporary))
                temporary.RemoveAll(item => item.Decision.Capability == capability);
            Invalidate(appId.Value, capability);
            ScheduleExpiry();
        }
    }

    private readonly record struct Subject(string Key, CancellationToken Lifetime);

    private Subject? CurrentSubject(AppId id)
    {
        if (_applications.IsBuiltIn(id)) return new Subject("host:" + id.Value, default);
        if (_applications.Get(id) is not IPackageCapabilityLifetime package) return null;
        var lifetime = package.Capabilities;
        return lifetime.IsCancellationRequested ? null : new Subject(package.PermissionSubject, lifetime);
    }

    private Subject RequireSubject(AppId id) =>
        CurrentSubject(id) ?? throw new InvalidOperationException("app.permissions.subject.unavailable");

    private PermissionDecision GetDecision(AppId appId, string permissionId)
    {
        var manifest = _applications.GetManifest(appId);
        if (_disposed || StoreUnavailable || manifest is null) return PermissionDecision.Deny;
        var builtIn = _applications.IsBuiltIn(appId);
        var identity = new AppIdentity(appId, builtIn ? AppTrustLevel.BuiltIn : AppTrustLevel.Development,
            builtIn ? "RelaxKonOS built-in" : "Local development package (unverified)");
        return _evaluator.Evaluate(identity, manifest, permissionId);
    }

    private ApplicationManifest RequireDeclared(AppId appId, string permissionId)
    {
        if (!CoreAppPermissions.IsKnown(permissionId)) throw new ArgumentOutOfRangeException(nameof(permissionId));
        var manifest = _applications.GetManifest(appId);
        if (manifest is null || !manifest.Permissions.Contains(permissionId, StringComparer.Ordinal))
            throw new InvalidOperationException($"Application '{appId}' did not declare '{permissionId}'.");
        return manifest;
    }

    private void RequireAvailable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (StoreUnavailable) throw new InvalidOperationException("app.permissions.store.unavailable");
    }

    private static bool IsDurable(PermissionGrant grant) =>
        grant is { Source: GrantSource.User or GrantSource.ExplicitDeny, ExpiresAt: null, Scope: not null }
        && !string.IsNullOrWhiteSpace(grant.AppId.Value)
        && !string.IsNullOrWhiteSpace(grant.Capability) && CoreAppPermissions.IsKnown(grant.Capability)
        && (grant.Scope == PermissionScope.None || (grant.Scope.Kind == "path"
            && !string.IsNullOrWhiteSpace(grant.Scope.Value) && Path.IsPathFullyQualified(grant.Scope.Value)
            && grant.Scope == PermissionScope.Path(grant.Scope.Value)));

    private static Dictionary<string, List<BoundGrant>> Load(string path, bool encrypted)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return new(StringComparer.Ordinal); }
        catch (DirectoryNotFoundException) { return new(StringComparer.Ordinal); }
        if (encrypted && OperatingSystem.IsWindows()) bytes = UnprotectForCurrentUser(bytes);
        var document = JsonSerializer.Deserialize<GrantDocument>(bytes);
        if (document?.PermissionModelVersion != ModelVersion || document.Grants is null || document.Grants.Any(item =>
            item is null || string.IsNullOrWhiteSpace(item.Subject) || !IsDurable(item.Decision)))
            throw new InvalidDataException("Invalid permission store.");
        return document.Grants.GroupBy(item => item.Decision.AppId.Value, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
    }

    private static void Save(string path, Dictionary<string, List<BoundGrant>> grants, bool encrypted)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var document = new GrantDocument(ModelVersion, grants.Values.SelectMany(value => value)
            .OrderBy(item => item.Decision.AppId.Value, StringComparer.Ordinal).ThenBy(item => item.Decision.Capability, StringComparer.Ordinal).ToArray());
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true }));
        if (encrypted && OperatingSystem.IsWindows()) bytes = ProtectForCurrentUser(bytes);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                output.Write(bytes);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporaryPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [SupportedOSPlatform("windows")]
    private static byte[] ProtectForCurrentUser(byte[] bytes) => ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
    [SupportedOSPlatform("windows")]
    private static byte[] UnprotectForCurrentUser(byte[] bytes) => ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);

    private sealed record BoundGrant(string Subject, PermissionGrant Decision)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public CancellationToken Lifetime { get; init; }
        [System.Text.Json.Serialization.JsonIgnore]
        public long Started { get; init; }
        [System.Text.Json.Serialization.JsonIgnore]
        public TimeSpan Duration { get; init; }
    }

    private sealed record GrantDocument(int PermissionModelVersion, IReadOnlyList<BoundGrant> Grants);

    private sealed class BuiltInAppPolicyRegistry(ApplicationManager applications) : IAppPolicyProvider
    {
        public PermissionDecision GetDefaultDecision(AppIdentity identity, string capability, PermissionScope scope)
        {
            if (identity.TrustLevel != AppTrustLevel.BuiltIn || scope != PermissionScope.None)
                return identity.TrustLevel is AppTrustLevel.Development or AppTrustLevel.ThirdParty or AppTrustLevel.Trusted
                    ? PermissionDecision.Prompt : PermissionDecision.Deny;
            var manifest = applications.GetManifest(identity.AppId);
            return manifest?.Permissions.Contains(capability, StringComparer.Ordinal) == true
                ? PermissionDecision.Allow : PermissionDecision.Deny;
        }
    }
}
