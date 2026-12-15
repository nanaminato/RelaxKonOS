using System.Security.Claims;
using RelaxKonOS.ServerModule.Git.Contracts;
using System.Security.Cryptography;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Git;

internal sealed class GitWorktreeReferences : IDisposable
{
    private sealed record Entry(ObservationScope Scope, GitWorktreeTarget Target, long Created, long Used);
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;
    private readonly byte[] _directoryKey = RandomNumberGenerator.GetBytes(32);

    internal string DirectoryRevision(ObservationScope scope, string revision) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(_directoryKey, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId, scope.SessionId, scope.AppId,
            scope.Execution, Revision = revision
        })));
    private readonly SessionValidityService _sessions;
    private bool _disposed;
    private const int HostLimit = 4096;
    internal const int SessionLimit = 128;
    internal static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(30);
    internal static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);

    public GitWorktreeReferences(SessionValidityService sessions, TimeProvider clock)
    {
        _clock = clock;
        _sessions = sessions;
        sessions.LoginExpired += Revoke;
    }

    private bool Expired(Entry entry, long now) =>
        _clock.GetElapsedTime(entry.Used, now) >= IdleLimit || _clock.GetElapsedTime(entry.Created, now) >= Lifetime;

    private static bool Valid(ObservationScope scope) =>
        scope.Policy == ObservationPolicy.ReadFile && scope.SubjectId != Guid.Empty
        && scope.SessionId is Guid session && session != Guid.Empty
        && scope.DeviceId != Guid.Empty && scope.WorkspaceId != Guid.Empty
        && scope.Execution is { } user && user.RelaxKonOsUserId == scope.SubjectId
        && !string.IsNullOrWhiteSpace(user.Identity.StableIdentity);

    internal string? Issue(ObservationScope scope, GitWorktreeTarget target)
    {
        if (!Valid(scope) || scope.SubjectId != target.SubjectId || !Path.IsPathFullyQualified(target.Root)
            || string.IsNullOrWhiteSpace(target.RootId) || string.IsNullOrWhiteSpace(target.AdminId)
            || string.IsNullOrWhiteSpace(target.CommonId)) return null;
        lock (_entries)
        {
            if (_disposed) return null;
            var now = _clock.GetTimestamp();
            foreach (var key in _entries.Where(p => Expired(p.Value, now)).Select(p => p.Key).ToArray())
                _entries.Remove(key);
            // A busy session cannot evict another session's active windows.
            var own = _entries.Where(p => p.Value.Scope.SessionId == scope.SessionId).ToArray();
            if (own.Length >= SessionLimit)
                _entries.Remove(own.MinBy(p => p.Value.Used).Key);
            if (_entries.Count >= HostLimit) return null;
            string reference;
            do { reference = "wt_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24)); }
            while (!_entries.TryAdd(reference, new(scope, target, now, now)));
            return reference;
        }
    }

    // Recheck scope and entity after asynchronous native I/O. Only a successful check renews idle time.
    internal async Task<GitWorktreeTarget?> ResolveAsync(string reference,
        Func<CancellationToken, Task<ObservationScope?>> authorize,
        Func<ObservationScope, string, CancellationToken, Task<GitWorktreeTarget?>> inspect, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (reference is not { Length: 51 } || !reference.StartsWith("wt_", StringComparison.Ordinal)) return null;
        var scope = await authorize(ct);
        if (scope is null || !Valid(scope)) return null;
        Entry entry;
        lock (_entries)
        {
            if (!_entries.TryGetValue(reference, out entry!) || entry.Scope != scope) return null;
            if (Expired(entry, _clock.GetTimestamp()))
            {
                _entries.Remove(reference);
                return null;
            }
        }
        ct.ThrowIfCancellationRequested();
        var target = await inspect(scope, entry.Target.Root, ct);
        var current = await authorize(ct);
        ct.ThrowIfCancellationRequested();
        lock (_entries)
        {
            if (!_entries.TryGetValue(reference, out var latest) || latest.Scope != scope) return null;
            var now = _clock.GetTimestamp();
            if (current != scope || target != latest.Target || Expired(latest, now))
            {
                _entries.Remove(reference);
                return null;
            }
            _entries[reference] = latest with { Used = now };
            return target;
        }
    }

    private void Revoke(Guid session)
    {
        lock (_entries)
            foreach (var key in _entries.Where(p => p.Value.Scope.SessionId == session).Select(p => p.Key).ToArray())
                _entries.Remove(key);
    }

    public void Dispose()
    {
        _sessions.LoginExpired -= Revoke;
        lock (_entries)
        {
            _disposed = true;
            _entries.Clear();
        }
    }
}

internal sealed class GitWorktreeAuthorization(ObservationScopeFactory scopes, SessionValidityService sessions)
{
    internal async Task<ObservationScope?> CaptureSearchAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        var read = await CaptureAsync(principal, ct);
        if (read == null) return null;
        var list = await scopes.CreateAsync(principal, ObservationPolicy.ListFiles, ct);
        return list == (read with { Policy = ObservationPolicy.ListFiles }) ? read : null;
    }

    internal async Task<ObservationScope?> CaptureAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        if (principal.HasClaim(RelaxKonOsAuthSchemes.TokenTypeClaim, RelaxKonOsAuthSchemes.FileCapabilityTokenType))
            return null;
        var scope = await scopes.CreateAsync(principal, ObservationPolicy.ReadFile, ct);
        return scope is not null && sessions.IsLiveSession(principal) ? scope : null;
    }
}
