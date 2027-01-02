using RelaxKonOS.ServerModule.Tunnels;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.ServerModule.Tunnels.Contracts;

namespace RelaxKonOS.Server.Tunnels;

/// <summary>Each SQLite write takes the writer reservation before validating related rows.
/// The profile, definitions, protected secrets and audit use the same scoped context.</summary>
public sealed class TunnelService(RelaxKonOsDbContext db, ISecretStore secrets, ITunnelAudit audit, ITunnelExecution execution) : ITunnelService
{
    public async Task<IReadOnlyList<TunnelServerProfileDto>> ListProfilesAsync(string userId, bool includeCredentials, CancellationToken ct)
    {
        var profiles = await db.TunnelServerProfiles.AsNoTracking().Where(x => x.UserId == userId).OrderBy(x => x.Name).ToListAsync(ct);
        var result = new List<TunnelServerProfileDto>();
        foreach (var profile in profiles) result.Add(await DescribeAsync(profile, includeCredentials, ct));
        return result;
    }

    public Task<TunnelRuntimeMode?> GetRuntimeModeAsync(Guid id, string userId, CancellationToken ct) =>
        db.TunnelServerProfiles.Where(x => x.Id == id && x.UserId == userId)
            .Select(x => (TunnelRuntimeMode?)x.RuntimeMode).SingleOrDefaultAsync(ct);

    public async Task<TunnelServerProfileDto?> GetProfileAsync(Guid id, string userId, CancellationToken ct)
    {
        var profile = await db.TunnelServerProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct);
        if (profile is null) return null;

        return await DescribeAsync(profile, true, ct);
    }

    public async Task<TunnelServerProfileDto> UpsertProfileAsync(Guid? id, UpsertTunnelServerProfileRequest request, string userId, Func<Task<bool>> canCommit, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var invalid = execution.ValidateProfile(request);
        if (invalid is not null) throw new TunnelValidationException(invalid);
        var now = DateTimeOffset.UtcNow;
        TunnelServerProfile entity;
        if (id is null)
        {
            if (request.ExpectedRevision is not null) throw new TunnelRevisionConflictException();
            if (await db.TunnelServerProfiles.CountAsync(x => x.UserId == userId, ct) >= 32) throw new TunnelValidationException("tunnel.profile_limit_exceeded");
            entity = new TunnelServerProfile { Id = Guid.NewGuid(), UserId = userId, CreatedAt = now, Revision = 1 };
            db.TunnelServerProfiles.Add(entity);
        }
        else
        {
            entity = await ProfileForWriteAsync(id.Value, userId, request.ExpectedRevision, ct);
            entity.Revision++;
        }
        entity.Name = request.Name.Trim(); entity.Host = request.Host.TrimEnd('.'); entity.Port = request.Port;
        entity.AuthKind = request.AuthKind; entity.TlsMode = request.TlsMode; entity.RuntimeMode = request.RuntimeMode;
        entity.ExternalExecutablePath = request.RuntimeMode == TunnelRuntimeMode.External ? Path.GetFullPath(request.ExternalExecutablePath!) : null;
        entity.UpdatedAt = now;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { throw new TunnelValidationException("tunnel.profile_conflict"); }
        if (entity.AuthKind != TunnelAuthKind.Token)
            await secrets.DeleteProfileSecretsAsync(entity.Id, ct);
        await audit.RecordAsync(userId, id is null ? "profile.create" : "profile.update", entity.Id, "succeeded", null, ct);
        var response = await DescribeAsync(entity, true, ct);
        if (!await canCommit()) throw new TunnelAccessDeniedException();
        await transaction.CommitAsync(ct);
        return response;
    }

    // Both writes hold the SQLite writer reservation. A reused context may
    // still track the version from an earlier transaction.
    private async Task<TunnelServerProfile> ProfileForWriteAsync(Guid id, string userId, long? expected, CancellationToken ct)
    {
        if (db.TunnelServerProfiles.Local.FirstOrDefault(p => p.Id == id) is { } cached)
            await db.Entry(cached).ReloadAsync(ct);
        var profile = await db.TunnelServerProfiles.SingleOrDefaultAsync(p => p.Id == id && p.UserId == userId, ct)
            ?? throw new TunnelNotFoundException();
        EnsureRevision(expected, profile.Revision);
        return profile;
    }

    public async Task SetProfileTokenAsync(Guid id, SetTunnelProfileTokenRequest request, string userId, Func<Task<bool>> canCommit, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var profile = await ProfileForWriteAsync(id, userId, request.ExpectedRevision, ct);
        if (profile.AuthKind != TunnelAuthKind.Token) throw new TunnelValidationException("tunnel.token_not_applicable");
        await secrets.SetProfileTokenAsync(id, request.Token, ct);
        profile.Revision++;
        profile.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(userId, "profile.token.write", id, "succeeded", null, ct);
        if (!await canCommit()) throw new TunnelAccessDeniedException();
        await transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<TunnelDefinitionDto>> ListTunnelsAsync(string userId, CancellationToken ct) =>
        (await db.TunnelDefinitions.AsNoTracking().Where(x => x.UserId == userId).OrderBy(x => x.Name).ToListAsync(ct)).Select(ToDto).ToArray();

    public async Task<TunnelDefinitionDto?> GetTunnelAsync(Guid id, string userId, CancellationToken ct) =>
        (await db.TunnelDefinitions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct)) is { } entity ? ToDto(entity) : null;

    public async Task<TunnelDefinitionDto> UpsertTunnelAsync(Guid? id, UpsertTunnelDefinitionRequest request, string userId, Func<Task<bool>> canCommit, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var invalid = execution.ValidateDefinition(request);
        if (invalid is not null) throw new TunnelValidationException(invalid);
        if (!await db.TunnelServerProfiles.AnyAsync(x => x.Id == request.ServerProfileId && x.UserId == userId, ct)) throw new TunnelValidationException("tunnel.profile_not_found");
        var now = DateTimeOffset.UtcNow;
        TunnelDefinition entity;
        if (id is null)
        {
            if (request.ExpectedRevision is not null) throw new TunnelRevisionConflictException();
            if (await db.TunnelDefinitions.CountAsync(x => x.ServerProfileId == request.ServerProfileId && x.UserId == userId, ct) >= 128) throw new TunnelValidationException("tunnel.definition_limit_exceeded");
            entity = new TunnelDefinition { Id = Guid.NewGuid(), UserId = userId, CreatedAt = now, Revision = 1 };
            db.TunnelDefinitions.Add(entity);
        }
        else
        {
            if (db.TunnelDefinitions.Local.FirstOrDefault(x => x.Id == id) is { } cached)
                await db.Entry(cached).ReloadAsync(ct);
            entity = await db.TunnelDefinitions.SingleOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct) ?? throw new TunnelNotFoundException();
            EnsureRevision(request.ExpectedRevision, entity.Revision);
            entity.Revision++;
        }
        entity.ServerProfileId = request.ServerProfileId; entity.Name = request.Name.Trim(); entity.Protocol = request.Protocol;
        entity.LocalHost = request.LocalHost.TrimEnd('.'); entity.LocalPort = request.LocalPort; entity.RemotePort = request.RemotePort;
        entity.Domain = string.IsNullOrWhiteSpace(request.Domain) ? null : request.Domain.TrimEnd('.').ToLowerInvariant();
        entity.Enabled = request.Enabled; entity.Encryption = request.Encryption; entity.Compression = request.Compression; entity.UpdatedAt = now;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { throw new TunnelValidationException("tunnel.endpoint_conflict"); }
        await audit.RecordAsync(userId, id is null ? "tunnel.create" : "tunnel.update", entity.Id, "succeeded", null, ct);
        if (!await canCommit()) throw new TunnelAccessDeniedException();
        await transaction.CommitAsync(ct);
        return ToDto(entity);
    }

    private static void EnsureRevision(long? expected, long actual)
    {
        if (actual is < 1 or long.MaxValue || expected != actual) throw new TunnelRevisionConflictException();
    }
    private async Task<TunnelServerProfileDto> DescribeAsync(TunnelServerProfile x, bool includeCredentials, CancellationToken ct)
    {
        var usesToken = x.AuthKind == TunnelAuthKind.Token;
        var token = usesToken && includeCredentials ? await secrets.GetProfileTokenAsync(x.Id, ct) : null;
        var configured = includeCredentials ? !string.IsNullOrEmpty(token) : usesToken && await secrets.HasProfileTokenAsync(x.Id, ct);
        return new TunnelServerProfileDto(x.Id, x.Name, x.Host, x.Port, x.AuthKind, configured, x.TlsMode, x.RuntimeMode, x.ExternalExecutablePath, x.Revision, x.CreatedAt, x.UpdatedAt, token);
    }
    private static TunnelDefinitionDto ToDto(TunnelDefinition x) => new(x.Id, x.ServerProfileId, x.Name, x.ProviderId, x.Protocol, x.LocalHost, x.LocalPort, x.RemotePort, x.Domain, x.Enabled, x.Encryption, x.Compression, x.Revision, x.CreatedAt, x.UpdatedAt);
}

public sealed class TunnelRevisionConflictException() : Exception("tunnel.revision_conflict");
public sealed class TunnelNotFoundException() : Exception("tunnel.not_found");

public sealed class TunnelAccessDeniedException() : Exception("tunnel.access_denied");
