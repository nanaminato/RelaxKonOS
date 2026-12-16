using System.Security.Cryptography;

namespace RelaxKonOS.Server.WebServer.Native;

// The platform session owns the physical locks, immutable launch evidence and the exact
// target. The caller persists the verified post-exchange evidence before
// acknowledging the switch. A preflight check alone cannot authorize a path-based write.
internal interface INginxPlatformSession
{
    Task<bool> ValidateIsolatedAsync(NginxRecoveryImage snapshot, NginxPlannedChange plan, CancellationToken ct);
    Task<SiteExchange> ExchangeIfUnchangedAsync(NginxRecoveryImage snapshot, NginxFileImage expected,
        ReadOnlyMemory<byte> replacement, bool restore, CancellationToken ct);
    Task<bool> ValidateEntryAsync(Guid id, bool original, CancellationToken ct);
    Task<SiteReload> ReloadAsync(Guid id, bool original, CancellationToken ct);
    Task<bool> OwnsListenersAsync(Guid id, IReadOnlyList<NginxRouteCheck> checks, CancellationToken ct);
}

internal sealed class NginxLocalSiteExecution(Guid operation, NginxDirectorySource source, NginxRecoveryVault vault,
    INginxPlatformSession platform, TimeProvider clock) : INativeSiteExecution
{
    private NginxPlannedChange? _plan;
    private NginxFileImage? _written;
    private bool _dispatched, _restoring;

    public async Task<bool> PrepareAsync(NginxPlannedChange plan, CancellationToken ct)
    {
        if (_plan != null || plan.Preview.ExpiresAtUtc <= clock.GetUtcNow()) return false;
        var snapshot = await vault.SaveAsync(operation, source, plan, ct);
        if (!await platform.ValidateIsolatedAsync(snapshot, plan, ct)) return false;
        if (plan.Preview.RequiresReload && !await VerifyRoutesAsync(plan, true, ct)) return false;
        _plan = plan;
        return true;
    }

    private static bool Same(NginxFileImage left, NginxFileImage right) =>
        left.Identity == right.Identity && left.PathStamp == right.PathStamp && left.Security == right.Security
        && left.Bytes.AsSpan().SequenceEqual(right.Bytes);

    private bool DirectoriesCurrent(NginxPlannedChange plan)
    {
        foreach (var directory in plan.Directories)
        {
            if (directory.ExpiresAtUtc <= clock.GetUtcNow()
                || new NginxDirectorySource([directory.Path]).IdentifyDirectory(directory.Path) != directory.Stamp)
                return false;
        }
        return true;
    }

    public async Task<SiteExchange> ExchangeAsync(bool restore, CancellationToken ct)
    {
        if (_plan is not { } plan || _restoring || restore != _dispatched || restore && _written == null)
            throw new InvalidOperationException("nginx.exchange_order");
        NginxRecoveryImage snapshot;
        NginxFileImage current;
        try
        {
            if (!restore && !DirectoriesCurrent(plan)) return SiteExchange.Conflict;
            snapshot = await vault.ReadAsync(operation, NativeSiteProof.From(plan), ct);
            if (restore && !await vault.MatchesExchangeAsync(operation, source, plan, false, ct))
                return SiteExchange.Conflict;
            current = await source.CaptureAsync(snapshot.Path, ct);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or CryptographicException or NotSupportedException)
        {
            return SiteExchange.Conflict;
        }
        if (!Same(current, restore ? _written! : snapshot.Original)
            || !restore && plan.Preview.ExpiresAtUtc <= clock.GetUtcNow()) return SiteExchange.Conflict;
        _dispatched = true;
        _restoring = restore;
        ReadOnlyMemory<byte> replacement = restore ? snapshot.Original.Bytes : plan.Patch.Candidate;
        var result = await platform.ExchangeIfUnchangedAsync(snapshot, current, replacement, restore, ct);
        if (result != SiteExchange.Applied) return result;
        var actual = await source.CaptureAsync(snapshot.Path, ct);
        if (actual.Security != snapshot.Original.Security || !actual.Bytes.AsSpan().SequenceEqual(replacement.Span))
            return SiteExchange.Unknown;
        if (!await vault.RecordExchangeAsync(snapshot, source, actual, restore, ct)) return SiteExchange.Unknown;
        _written = actual;
        return SiteExchange.Applied;
    }

    private async Task<bool> StableAsync(bool original, CancellationToken ct) =>
        _written != null && _restoring == original
        && (original || DirectoriesCurrent(_plan!))
        && Same(await source.CaptureAsync(_plan!.Patch.Origin.Path, ct), _written)
        && await vault.MatchesExchangeAsync(operation, source, _plan, original, ct);

    public async Task<bool> ValidateAsync(bool original, CancellationToken ct) =>
        await StableAsync(original, ct) && await platform.ValidateEntryAsync(operation, original, ct)
        && await StableAsync(original, ct);

    public async Task<SiteReload> ReloadAsync(bool original, CancellationToken ct) =>
        _plan?.Preview.RequiresReload == true && await StableAsync(original, ct)
            ? await platform.ReloadAsync(operation, original, ct) : SiteReload.Unknown;

    private async Task<bool> VerifyRoutesAsync(NginxPlannedChange plan, bool original, CancellationToken ct) =>
        await platform.OwnsListenersAsync(operation, plan.Checks, ct)
        && await NginxRouteChecks.VerifyAsync(plan.Checks, original, ct)
        && await platform.OwnsListenersAsync(operation, plan.Checks, ct);

    public async Task<bool> ProbeAsync(bool original, CancellationToken ct) =>
        _plan?.Preview.RequiresReload == true && await StableAsync(original, ct)
        && await VerifyRoutesAsync(_plan, original, ct) && await StableAsync(original, ct);
}
