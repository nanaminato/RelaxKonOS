using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.ServerModule.Tunnels.Contracts;

namespace RelaxKonOS.Server.Tunnels;

internal sealed record FrpcPublishIntent(string InstanceRef, string Revision, Guid BindingId, long ProfileRevision);
internal sealed record FrpcPublishReview(FrpcPublishIntent Intent, Guid OperationId, DateTimeOffset ExpiresAt,
    int PreviousCount, int DesiredCount, string Proof);

// Never returned by an endpoint or written to an audit record.
internal sealed class FrpcPublishInput(FrpcPublishReview review, byte[] bytes, FrpcServiceChange? change) : IDisposable
{
    internal FrpcPublishReview Review => review;
    internal ReadOnlyMemory<byte> Content => bytes;
    internal FrpcServiceChange? Change => change;
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(bytes);
        if (change != null) CryptographicOperations.ZeroMemory(change.Query.Context);
    }
    public override string ToString() => "Private frpc candidate";
}

internal sealed partial class FrpcObserver
{
    internal byte[] PublicationKey(ObservationScope scope, FrpcTargetRow row)
    {
        var key = ReadKey(scope, row.Target, row.Generation);
        if (row.Target.Owner == FrpcOwner.ServerChild) return key;
        try { return FrpcServiceReader.ServiceKey(key); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}

internal sealed partial class FrpcAccessStore
{
    internal async Task<FrpcPublishReview?> PreviewPublishAsync(ObservationScope scope, FrpcPublishIntent intent,
        FrpcObserver observer, DataProtectionSecretStore secrets, ITunnelExecution module,
        Func<CancellationToken, Task<bool>> permitted, CancellationToken ct)
    {
        using var input = await PreparePublishAsync(scope, intent, null, observer, secrets, module, permitted, ct);
        if (input?.Change is { } change)
        {
            if (observer.Services == null ||
                await observer.Services.SendAsync(PrivilegedOperationKind.FrpcPreviewService, input.Review.OperationId,
                    new(change.Query.Target, FrpcPublicationTransaction.ScopeKey(scope), change), ct) != FrpcServiceOutcome.Ready ||
                !await permitted(ct) || await PublicationAsync(scope, input.Review, ct) == null) return null;
        }
        return input?.Review;
    }

    // Rebuild under the publisher's instance + draft lease. This is an input check,
    // never authority to switch without native validation and a conditional write.
    internal async Task<FrpcPublishInput?> PreparePublishAsync(ObservationScope scope, FrpcPublishIntent intent,
        FrpcPublishReview? expected, FrpcObserver observer, DataProtectionSecretStore secrets, ITunnelExecution module,
        Func<CancellationToken, Task<bool>> permitted, CancellationToken ct, FrpcPublicationEntry? serviceClaim = null)
    {
        var now = clock.GetUtcNow();
        if (intent.BindingId == Guid.Empty || intent.ProfileRevision <= 0 || !FrpcInstanceDto.ValidReference(intent.InstanceRef) ||
            intent.Revision is not { Length: 64 } || !intent.Revision.All(char.IsAsciiHexDigitUpper) ||
            expected != null && (expected.Intent != intent || expected.OperationId == Guid.Empty || expected.ExpiresAt <= now ||
                expected.ExpiresAt > now.AddMinutes(2)) || !await permitted(ct)) return null;
        var row = await observer.LocateAsync(this, scope, intent.InstanceRef, ct);
        if (row == null || (row.Rights & (int)FrpcAccess.Publish) == 0) return null;
        var target = row.Target;
        var link = await BindingAsync(scope, target, ct);
        if (link?.Id != intent.BindingId || link.Generation != row.Generation) return null;
        var current = await observer.ReadAsync(scope, target, AuthorizeAsync, intent.InstanceRef[64..], ct);
        if (current?.Configuration is not { WriterLayout: true } native || current.Instance.Revision != intent.Revision ||
            !await permitted(ct)) return null;

        var user = scope.SubjectId.ToString("D");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await BindingAsync(scope, target, ct) != link) return null;
        var p = await db.TunnelServerProfiles.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == link.ProfileId && x.UserId == user && x.Revision == intent.ProfileRevision, ct);
        if (p == null || !Enum.IsDefined(p.RuntimeMode) || !Enum.IsDefined(p.TlsMode) ||
            (target.Owner == FrpcOwner.ServerChild) != (p.RuntimeMode == TunnelRuntimeMode.External) ||
            native.ServerPort != p.Port || native.TokenDeclared && p.AuthKind != TunnelAuthKind.Token ||
            native.TlsMode != p.TlsMode ||
            module.ValidateProfile(new(p.Name, p.Host, p.Port, p.AuthKind, p.TlsMode, p.RuntimeMode, p.ExternalExecutablePath)) != null)
            return null;
        var definitions = await db.TunnelDefinitions.AsNoTracking().Where(d => d.ServerProfileId == p.Id)
            .OrderBy(d => d.Id).Take(257).ToListAsync(ct);
        if (definitions.Count > 256 || !definitions.Any(d => d.Enabled) ||
            definitions.Any(d => d.UserId != user || d.ProviderId != "frp" || d.Revision <= 0 ||
                module.ValidateDefinition(new(p.Id, d.Name, d.Protocol, d.LocalHost, d.LocalPort, d.RemotePort,
                    d.Domain, d.Enabled, d.Encryption, d.Compression)) != null)) return null;
        var tokenRow = await db.TunnelSecrets.AsNoTracking().SingleOrDefaultAsync(s =>
            s.ServerProfileId == p.Id && s.Purpose == "token", ct);
        if ((p.AuthKind == TunnelAuthKind.Token) != (tokenRow != null)) return null;
        var key = observer.PublicationKey(scope, row);
        byte[]? candidate = null;
        try
        {
            var server = FrpcConfigurationReader.ServerReference(key, p.Host);
            if (server != native.ServerRef) return null;
            var token = tokenRow == null ? null : secrets.UnprotectSnapshot(tokenRow.ProtectedValue);
            if (tokenRow != null && (string.IsNullOrWhiteSpace(token) || token.Length > 1024 ||
                token.Any(char.IsControl) || token.Contains("{{") || token.Contains("${"))) return null;
            var profile = new TunnelServerProfileDto(p.Id, p.Name, p.Host, p.Port, p.AuthKind, token != null,
                p.TlsMode, p.RuntimeMode, p.ExternalExecutablePath, p.Revision, p.CreatedAt, p.UpdatedAt);
            var proxies = definitions.Select(d => new TunnelDefinitionDto(d.Id, p.Id, d.Name, d.ProviderId, d.Protocol,
                d.LocalHost, d.LocalPort, d.RemotePort, d.Domain, d.Enabled, d.Encryption, d.Compression,
                d.Revision, d.CreatedAt, d.UpdatedAt)).ToArray();
            candidate = Encoding.UTF8.GetBytes(module.GenerateConfiguration(profile, proxies, token));
            if (FrpcConfigurationReader.Read(candidate, key) is not { WriterLayout: true } desired ||
                desired.ServerRef != native.ServerRef || desired.ServerPort != native.ServerPort ||
                desired.TokenDeclared != (token != null) || desired.TlsMode != p.TlsMode ||
                desired.Proxies.Count != definitions.Count(d => d.Enabled)) return null;

            var expires = expected?.ExpiresAt ?? now.AddMinutes(2);
            var system = target.Owner == FrpcOwner.LinuxSystemd;
            if (system && (!current.PublicationConfigured || desired.Proxies is not [{ Protocol: TunnelProtocol.Tcp }]
                || row.Expires <= expires.ToUnixTimeSeconds())) return null;
            var operation = expected?.OperationId ?? Guid.NewGuid();
            var proof = Convert.ToHexString(HMACSHA256.HashData(key, JsonSerializer.SerializeToUtf8Bytes(new
            {
                Domain = "frpc/publish/v1", operation, expires, intent, link, row.Generation, profile, proxies,
                SecretId = tokenRow?.Id, Version = FrpcAppliedState.Fingerprint(p, definitions, tokenRow?.ProtectedValue),
                Candidate = Convert.ToHexString(SHA256.HashData(candidate))
            })));
            var review = new FrpcPublishReview(intent, operation, expires, native.Proxies.Count, desired.Proxies.Count, proof);
            if (expected != null && expected != review || !await permitted(ct) || expires <= clock.GetUtcNow() ||
                await GrantAsync(scope, target, ct) is not { } grant || grant.Generation != row.Generation ||
                (grant.Rights & (int)FrpcAccess.Publish) == 0) return null;
            if (expected == null)
            {
                await ReserveAsync(scope, row, link, review, ct);
                await AuditAsync(scope, "frpc.preview", operation, ct);
            }
            // Commit the frozen draft, token version and claim under one SQLite writer transaction.
            if (serviceClaim != null && (expected == null || !system ||
                !await ClaimUnderTransactionAsync(scope, review, serviceClaim, ct))) return null;
            await tx.CommitAsync(ct);
            var change = system ? new FrpcServiceChange(
                new(Guid.ParseExact(target.Service, "N"), FrpcServiceOwner.LinuxSystemd, key.ToArray(), intent.InstanceRef[64..]),
                intent.Revision, Convert.ToHexString(SHA256.HashData(candidate)),
                FrpcAppliedState.Fingerprint(p, definitions, tokenRow?.ProtectedValue), desired.Proxies[0].LocalPort, expires) : null;
            var result = new FrpcPublishInput(review, candidate, change);
            candidate = null;
            return result;
        }
        catch (SecretValidationException) { return null; }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            if (candidate != null) CryptographicOperations.ZeroMemory(candidate);
        }
    }
}
