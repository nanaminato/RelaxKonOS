using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Identity;

namespace RelaxKonOS.Server.Files;

internal sealed record MediaLeaseOwner(Guid UserId, Guid WorkspaceId, Guid DeviceId, Guid SessionId,
    string Method, long SecurityVersion);

/// <summary>Only the issuing login may manage the bearer capability. No raw access token is retained.</summary>
public sealed class MediaLeaseStore(IOptions<JwtOptions> options, SessionValidityService validity, TimeProvider? clock = null)
{
    private readonly ConcurrentDictionary<string, MediaLease> _leases = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly TimeSpan _ttl = options.Value.MediaLeaseTtl;
    private readonly TimeSpan _maximumLifetime = options.Value.MediaLeaseMaximumLifetime;

    private bool IsCurrent(MediaLeaseOwner owner) => validity.IsActiveSession(owner.UserId, owner.SessionId,
        owner.WorkspaceId, owner.DeviceId, owner.Method, owner.SecurityVersion);

    internal MediaLease Create(MediaLeaseOwner owner, string appId, string path,
        UserExecutionIdentity executionIdentity, DateTimeOffset? lastModified)
    {
        if (!IsCurrent(owner)) throw new UnauthorizedAccessException();
        var now = _clock.GetUtcNow();
        foreach (var pair in _leases)
            if (pair.Value.ExpiresAt <= now) _leases.TryRemove(pair);
        var maximum = now.Add(_maximumLifetime);
        var lease = new MediaLease(
            Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant(),
            owner, appId, path, now, _ttl < _maximumLifetime ? now.Add(_ttl) : maximum,
            maximum, executionIdentity, lastModified);
        if (lease.ExpiresAt <= now || !_leases.TryAdd(lease.Id, lease))
            throw new InvalidOperationException("Media lease unavailable.");
        return lease;
    }

    internal bool TryGetActive(string leaseId, out MediaLease lease)
    {
        while (_leases.TryGetValue(leaseId, out var current))
        {
            if (current.ExpiresAt > _clock.GetUtcNow() && IsCurrent(current.Owner))
            {
                if (!_leases.TryGetValue(leaseId, out var latest) || !ReferenceEquals(current, latest)) continue;
                if (current.ExpiresAt > _clock.GetUtcNow())
                {
                    lease = current;
                    return true;
                }
            }
            if (_leases.TryRemove(new(leaseId, current))) break;
        }
        lease = default!;
        return false;
    }

    internal bool TryRenew(string leaseId, MediaLeaseOwner owner, out MediaLease lease)
    {
        while (TryGetActive(leaseId, out var existing) && existing.Owner == owner)
        {
            var until = _clock.GetUtcNow().Add(_ttl);
            lease = existing with { ExpiresAt = until < existing.MaximumExpiresAt ? until : existing.MaximumExpiresAt };
            // Revocation or cleanup wins over an outstanding renewal.
            if (_leases.TryUpdate(leaseId, lease, existing)) return true;
        }
        lease = default!;
        return false;
    }

    internal void Revoke(string leaseId, MediaLeaseOwner owner)
    {
        if (_leases.TryGetValue(leaseId, out var lease) && lease.Owner == owner)
            _leases.TryRemove(leaseId, out _);
    }
}

internal sealed record MediaLease(string Id, MediaLeaseOwner Owner, string AppId, string Path,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset MaximumExpiresAt,
    UserExecutionIdentity ExecutionIdentity, DateTimeOffset? LastModified);
