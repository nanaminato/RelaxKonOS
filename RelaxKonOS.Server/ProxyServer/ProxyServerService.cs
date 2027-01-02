using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Proxy;

namespace RelaxKonOS.Server.ProxyServer;

public sealed class ProxyServerException(string code) : Exception(code);

/// <summary>
/// Domain service for the Proxy Server application. It owns drafts, principals, credentials,
/// subscription tokens and the publication transaction; the platform adapter (Helper) owns the
/// managed kernel, its service identity and its files.
/// </summary>
public sealed class ProxyServerService(
    ProxyServerStore store,
    IPrivilegedOperationTransport helper,
    IServerModeResolver mode,
    IProxyEngineRegistry engines,
    IProxyServerCertificateSource? certificates = null,
    TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ProxyServerPublicationService _publication = new(store, helper, mode, clock);
    private static readonly TimeSpan ReceiptLifetime = TimeSpan.FromDays(7);

    public ProxyServerCapabilities Capabilities()
    {
        var supported = mode.Mode == RelaxKonOS.Protocol.Common.ServerMode.System
            && mode.Supports(ServerHostFeature.Proxy) && SingBoxManifest.Current is not null;
        return new ProxyServerCapabilities(supported, SingBoxManifest.PlatformName, SingBoxManifest.ArchitectureName, SingBoxManifest.Version,
            supported ? SingBoxManifest.ProtocolCapabilities : [],
            Statistics: false, Logs: false, ServiceControl: supported, BootAutostart: supported,
            Uninstall: supported, SubscriptionHosting: supported);
    }

    public async Task<ProxyServerSnapshot> ReadAsync(CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            var status = await StatusAsync(ct);
            var hash = state.Published is null ? null : Hash(SingBoxConfiguration.Render(state.Published, false));
            var applied = state.Published != null && status.Applied && status.ConfigurationHash == hash;
            var now = _clock.GetUtcNow();
            var subscriptionsByCredential = state.Subscriptions.ToLookup(s => s.CredentialId);
            var duplicateIds = state.Credentials.GroupBy(c => c.Id).Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet();
            var credentials = state.Credentials.Select(c => new ProxyServerCredential(c.Id, c.PrincipalId, c.Name,
                c.InboundIds, c.Enabled, c.ExpiresAt, applied && !duplicateIds.Contains(c.Id) && c.IsActiveAt(now)
                    && state.Published!.Credentials.Any(p => p.Id == c.Id && p.Value == c.Value
                        && p.InboundIds.Order().SequenceEqual(c.InboundIds.Order())),
                duplicateIds.Contains(c.Id) ? "" : RemovalRevision(state, c, subscriptionsByCredential[c.Id]),
                subscriptionsByCredential[c.Id].Count(s => !s.Revoked))).ToArray();
            var ambiguous = state.Principals.GroupBy(p => p.Id).Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet();
            var owned = state.Credentials.ToLookup(c => c.PrincipalId);
            var principals = state.Principals.Select(p => new ProxyServerPrincipal(p.Id, p.DisplayName, p.RelaxKonOSUserId,
                owned[p.Id].Count(), p.Id == Guid.Empty || ambiguous.Contains(p.Id)
                    ? "" : PrincipalRevision(p, owned[p.Id]))).ToArray();
            var subscriptions = SubscriptionRows(state);
            return new ProxyServerSnapshot(state.Configuration, principals, credentials, subscriptions,
                status with { Applied = applied }, Capabilities(), state.Published?.Configuration.Revision,
                state.PreviousPublished?.Configuration.Revision);
        }
        finally { store.Gate.Release(); }
    }

    public Task<ProxyServerStatus> StatusAsync(CancellationToken ct) => _publication.StatusAsync(ct);

    public async Task<IReadOnlyList<ProxyServerRuntimeRelease>> ReleasesAsync(CancellationToken ct)
    {
        var status = await StatusAsync(ct);
        return SingBoxManifest.Releases.Select(release => new ProxyServerRuntimeRelease(
                SingBoxManifest.Version, release.Platform, release.Architecture, release.Sha256,
                status.Installed && status.Version == SingBoxManifest.Version
                    && release.Platform == SingBoxManifest.PlatformName && release.Architecture == SingBoxManifest.ArchitectureName,
                SingBoxManifest.VerifiedProtocols))
            .ToArray();
    }

    public async Task<string?> SaveAsync(SaveProxyServerConfiguration request, CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            if (request.ExpectedRevision != state.Configuration.Revision) return "proxy_server.revision_conflict";
            var next = new ProxyServerConfiguration(checked(state.Configuration.Revision + 1), request.Inbounds ?? [], request.SubscriptionBaseUrl);
            var validation = SingBoxConfiguration.Validate(next);
            if (!validation.Valid) return validation.Problems[0];
            foreach (var credential in state.Credentials)
            {
                // A credential outlives the draft only while every inbound it names still exists with the same secret shape.
                if (credential.InboundIds.Any(id => next.Inbounds.All(i => i.Id != id))) return "proxy_server.inbound_has_credentials";
                var protocols = credential.InboundIds.Select(id => next.Inbounds.Single(i => i.Id == id).Protocol).ToArray();
                if (!ProxyServerPresets.Shareable(protocols)
                    || ProxyServerPresets.CredentialKind(protocols[0]) != SecretKind(credential.Value))
                    return "proxy_server.inbound_has_credentials";
            }
            var keys = state.Keys.Where(k => next.Inbounds.Any(i => i.Id == k.InboundId)).ToList();
            foreach (var inbound in next.Inbounds.Where(i => i.Protocol == ProxyServerProtocol.VlessReality && !keys.Any(k => k.InboundId == i.Id)))
                keys.Add((await CallAsync<ProxyServerRealityKey>(PrivilegedOperationKind.ProxyServerGenerateKeys, null, ct)) with { InboundId = inbound.Id });
            await store.WriteAsync(state with { Configuration = next, Keys = keys.ToArray() }, ct);
            return null;
        }
        finally { store.Gate.Release(); }
    }

    public async Task<string?> SavePrincipalAsync(SaveProxyServerPrincipal request, CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var name = request.DisplayName?.Trim() ?? "";
            if (name.Length == 0 || name.Length > 128 || request.RelaxKonOSUserId is { Length: > 256 }) return "proxy_server.principal_invalid";
            var state = await _publication.ReadStateAsync(ct);
            var id = request.Id ?? Guid.NewGuid();
            if (request.Id is not null && state.Principals.All(p => p.Id != id)) return "proxy_server.principal_not_found";
            var principal = new StoredPrincipal(id, name, string.IsNullOrWhiteSpace(request.RelaxKonOSUserId) ? null : request.RelaxKonOSUserId.Trim());
            await store.WriteAsync(state with { Principals = state.Principals.Where(p => p.Id != id).Append(principal).ToArray() }, ct);
            return null;
        }
        finally { store.Gate.Release(); }
    }

    internal static string PrincipalRevision(StoredPrincipal principal, IEnumerable<StoredCredential> owned)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { principal, credentialIds = owned.Select(c => c.Id).Order() });
        try { return Convert.ToHexString(HMACSHA256.HashData(RemovalKey, bytes)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public async Task<string?> DeletePrincipalAsync(Guid id, DeleteProxyServerRecord request, CancellationToken ct)
    {
        if (id == Guid.Empty || !request.Valid()) return "proxy_server.request_invalid";
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            var matches = state.Principals.Where(p => p.Id == id).ToArray();
            if (matches.Length == 0) return "proxy_server.principal_not_found";
            if (matches.Length != 1) return "proxy_server.principal_changed";
            if (state.Credentials.Any(c => c.PrincipalId == id)) return "proxy_server.principal_has_credentials";
            if (request.ExpectedRevision != PrincipalRevision(matches[0], [])) return "proxy_server.principal_changed";
            await store.WriteAsync(state with { Principals = state.Principals.Where(p => p.Id != id).ToArray() }, ct);
            return null;
        }
        finally { store.Gate.Release(); }
    }

    public async Task<string?> SaveCredentialAsync(ProxyServerCredentialRequest request, CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            var name = request.Name?.Trim() ?? "";
            if (name.Length == 0 || name.Length > 128 || state.Credentials.Length >= 1024 && request.Id is null)
                return "proxy_server.credential_invalid";
            if (state.Principals.All(p => p.Id != request.PrincipalId)) return "proxy_server.principal_not_found";
            var inboundIds = (request.InboundIds ?? []).Distinct().ToArray();
            if (inboundIds.Length == 0 || inboundIds.Any(id => state.Configuration.Inbounds.All(i => i.Id != id)))
                return "proxy_server.credential_invalid";
            var protocols = inboundIds.Select(id => state.Configuration.Inbounds.Single(i => i.Id == id).Protocol).ToArray();
            if (!ProxyServerPresets.Shareable(protocols)) return "proxy_server.credential_invalid";

            var prior = request.Id is null ? null : state.Credentials.SingleOrDefault(c => c.Id == request.Id);
            if (request.Id is not null && prior is null) return "proxy_server.credential_not_found";
            var value = prior is not null && prior.InboundIds.Order().SequenceEqual(inboundIds.Order())
                && ProxyServerPresets.CredentialKind(protocols[0]) == SecretKind(prior.Value)
                ? prior.Value
                : Generate(ProxyServerPresets.CredentialKind(protocols[0]));
            var credential = new StoredCredential(prior?.Id ?? Guid.NewGuid(), request.PrincipalId, name, inboundIds,
                value, request.Enabled, request.ExpiresAt?.ToUniversalTime());
            await store.WriteAsync(state with { Credentials = state.Credentials.Where(c => c.Id != credential.Id).Append(credential).ToArray() }, ct);
            return null;
        }
        finally { store.Gate.Release(); }
    }

    public async Task<string?> RotateCredentialAsync(Guid id, ProxyServerCredentialRotation? rotation, CancellationToken ct)
    {
        rotation ??= new ProxyServerCredentialRotation();
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            var prior = state.Credentials.SingleOrDefault(c => c.Id == id);
            if (prior is null) return "proxy_server.credential_not_found";
            var protocols = prior.InboundIds.Select(inboundId => state.Configuration.Inbounds.Single(i => i.Id == inboundId).Protocol).ToArray();
            var rotated = prior with
            {
                Value = Generate(ProxyServerPresets.CredentialKind(protocols[0])),
                Enabled = rotation.Enabled ?? prior.Enabled,
                ExpiresAt = rotation.ClearExpiry ? null : rotation.ExpiresAt?.ToUniversalTime() ?? prior.ExpiresAt
            };
            await store.WriteAsync(state with { Credentials = state.Credentials.Where(c => c.Id != id).Append(rotated).ToArray() }, ct);
            return null;
        }
        finally { store.Gate.Release(); }
    }

    // Scope the review to this host process. No secret or reusable secret digest leaves the service.
    private static readonly byte[] RemovalKey = RandomNumberGenerator.GetBytes(32);

    internal static string RemovalRevision(ProxyServerState state, StoredCredential credential,
        IEnumerable<StoredSubscription> subscriptions)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            credential,
            principal = state.Principals.Where(p => p.Id == credential.PrincipalId),
            inbounds = state.Configuration.Inbounds.Where(i => credential.InboundIds.Contains(i.Id)),
            subscriptions = subscriptions.OrderBy(s => s.Id),
            published = state.Published?.Credentials.Where(c => c.Id == credential.Id),
            rollback = state.PreviousPublished?.Credentials.Where(c => c.Id == credential.Id),
            pending = state.PendingPublication?.Credentials.Where(c => c.Id == credential.Id)
        });
        try { return Convert.ToHexString(HMACSHA256.HashData(RemovalKey, bytes)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public async Task<string?> DeleteCredentialAsync(Guid id, DeleteProxyServerRecord request, CancellationToken ct)
    {
        if (!request.Valid()) return "proxy_server.request_invalid";
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            var matches = state.Credentials.Where(c => c.Id == id).ToArray();
            if (matches.Length == 0) return "proxy_server.credential_not_found";
            if (matches.Length != 1 || id == Guid.Empty || request.ExpectedRevision !=
                RemovalRevision(state, matches[0], state.Subscriptions.Where(s => s.CredentialId == id)))
                return "proxy_server.credential_changed";
            await store.WriteAsync(state with
            {
                Credentials = state.Credentials.Where(c => c.Id != id).ToArray(),
                // Deleting a credential revokes every subscription that handed it out.
                Subscriptions = state.Subscriptions.Select(s => s.CredentialId == id ? s with { Revoked = true } : s).ToArray()
            }, ct);
            return null;
        }
        finally { store.Gate.Release(); }
    }

    public async Task<ProxyServerValidation> ValidateAsync(CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            var problems = SingBoxConfiguration.Validate(state.Configuration).Problems.ToList();
            ProxyServerMaterial? material = null;
            string preview;
            try
            {
                material = await MaterialAsync(state, ct);
                preview = SingBoxConfiguration.Projection(material);
            }
            catch (ProxyServerException ex)
            {
                problems.Add(ex.Message);
                preview = SingBoxConfiguration.Projection(state.Configuration);
            }
            if (problems.Count > 0) return new ProxyServerValidation(false, problems.Distinct().ToArray(), preview);
            if (!(await StatusAsync(ct)).Installed) return new ProxyServerValidation(true, [], preview);
            try
            {
                var native = await CallAsync<ProxyServerValidation>(PrivilegedOperationKind.ProxyServerValidate, new ProxyServerHelperRequest(Material: material), ct);
                return native with { Preview = preview };
            }
            catch (ProxyServerException ex) { return new ProxyServerValidation(false, [ex.Message], preview); }
        }
        finally { store.Gate.Release(); }
    }

    public async Task<string?> ApplyAsync(CancellationToken ct, Guid? queuedOperationId = null)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            await CheckNetworkAsync(ct);
            return await _publication.PublishAsync(state, await MaterialAsync(state, ct), ct, queuedOperationId: queuedOperationId);
        }
        finally { store.Gate.Release(); }
    }

    public async Task<string?> RollbackAsync(CancellationToken ct, Guid? queuedOperationId = null)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            if (state.Published is null || state.PreviousPublished is null) return "proxy_server.rollback_unavailable";
            // A rollback must not briefly restore a revoked, rotated or expired grant.
            if (!_publication.IsAuthorized(state, state.PreviousPublished))
                return "proxy_server.credential_unavailable";
            await CheckNetworkAsync(ct);
            return await _publication.PublishAsync(state, state.PreviousPublished, ct, rollback: true, queuedOperationId: queuedOperationId);
        }
        finally { store.Gate.Release(); }
    }

    public async Task<string?> RecoverAsync(CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            if ((await store.ReadAsync(ct)).PendingPublication is not null)
            {
                await _publication.ReadStateAsync(ct, recoverPublication: true);
                return null;
            }
            var status = await CallAsync<ProxyServerStatus>(PrivilegedOperationKind.ProxyServerAction,
                new ProxyServerHelperRequest(Action: ProxyServerAction.Recover), ct);
            if (!status.RecoveryRequired) await _publication.ReadStateAsync(ct);
            return status.RecoveryRequired ? "proxy_server.recovery_required" : null;
        }
        finally { store.Gate.Release(); }
    }

    internal async Task<string?> RecoverQueuedPublicationAsync(Guid id, CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await store.ReadAsync(ct);
            if (state.PendingQueuedPublication && state.PendingPublicationOperationId == id)
                state = await _publication.ReadStateAsync(ct, recoverPublication: true);
            if (!state.QueuedPublicationCompletions.TryGetValue(id, out var outcome))
                return ProxyProblemCodes.OperationInterrupted;
            return outcome switch
            {
                ProxyServerPublicationOutcome.Committed => null,
                ProxyServerPublicationOutcome.Compensated or ProxyServerPublicationOutcome.Rejected => "proxy_server.config_apply_failed",
                _ => ProxyProblemCodes.OperationInterrupted
            };
        }
        catch (ProxyServerException) { return ProxyProblemCodes.OperationInterrupted; }
        finally { store.Gate.Release(); }
    }

    public async Task<string?> ActionAsync(ProxyServerAction action, CancellationToken ct)
    {
        if (!Enum.IsDefined(action)) return "proxy_server.action_invalid";
        if (action is ProxyServerAction.Install or ProxyServerAction.Uninstall or ProxyServerAction.Upgrade or ProxyServerAction.Rollback)
            return "proxy_server.action_invalid";
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = action == ProxyServerAction.Stop ? await store.ReadAsync(ct) : await _publication.ReadStateAsync(ct);
            if (action is ProxyServerAction.Start or ProxyServerAction.Restart)
            {
                if (state.Published is null) return "proxy_server.configuration_not_applied";
                if (!_publication.IsAuthorized(state, state.Published))
                {
                    var problem = await _publication.ReconcilePublishedAsync(state, ct);
                    if (problem is not null) return problem;
                    state = await _publication.ReadStateAsync(ct);
                }
                await CheckNetworkAsync(ct);
                // A stopped instance cannot report Applied. Bind its bytes to the protected publication
                // and check the deadline after both the TUN probe and the Helper status request.
                var status = await StatusAsync(ct);
                if (status.RecoveryRequired) return "proxy_server.recovery_required";
                if (status.ProblemCode is not null) return status.ProblemCode;
                if (!status.Installed) return "proxy_server.runtime_unavailable";
                if (state.Published is not { } published ||
                    status.ConfigurationHash != Hash(SingBoxConfiguration.Render(published, false)))
                    return "proxy_server.configuration_not_applied";
                if (!_publication.IsAuthorized(state, published)) return "proxy_server.credential_unavailable";
            }
            await CallAsync<ProxyServerStatus>(PrivilegedOperationKind.ProxyServerAction, new ProxyServerHelperRequest(Action: action), ct);
            return null;
        }
        finally { store.Gate.Release(); }
    }

    public Task<string?> InstallAsync(CancellationToken ct) => InstallCoreAsync(ProxyServerAction.Install, ct);

    public async Task<string?> UpgradeAsync(string version, CancellationToken ct)
    {
        if (version != SingBoxManifest.Version) return "proxy_server.release_unsupported";
        var problem = await InstallCoreAsync(ProxyServerAction.Upgrade, ct);
        if (problem is not null) return problem;
        // A version change must be re-validated against the current draft before it is trusted.
        await store.Gate.WaitAsync(ct);
        try { return SingBoxConfiguration.Validate((await store.ReadAsync(ct)).Configuration).Valid ? null : "proxy_server.config_invalid"; }
        finally { store.Gate.Release(); }
    }

    public async Task<string?> UninstallAsync(bool keepData, CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            var status = await CallAsync<ProxyServerStatus>(PrivilegedOperationKind.ProxyServerAction,
                new ProxyServerHelperRequest(Action: ProxyServerAction.Uninstall, KeepData: keepData), ct);
            if (!status.Supported || status.Installed || status.Running || status.Applied || status.RecoveryRequired ||
                status.ProblemCode is not null || status.ConfigurationHash is not null || status.Version is not null)
                return "proxy_server.uninstall_failed";
            // KeepData governs the Helper's runtime files. The inbound ledger,
            // including the receipt of this operation, has its own deletion authority.
            if (state.Published is not null || state.PreviousPublished is not null)
                await store.WriteAsync(state with { Published = null, PreviousPublished = null }, CancellationToken.None);
            return null;
        }
        finally { store.Gate.Release(); }
    }

    private async Task<string?> InstallCoreAsync(ProxyServerAction action, CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var status = await CallAsync<ProxyServerStatus>(PrivilegedOperationKind.ProxyServerAction, new ProxyServerHelperRequest(Action: action), ct);
            return status.Installed && status.Version == SingBoxManifest.Version ? null : "proxy_server.runtime_unavailable";
        }
        finally { store.Gate.Release(); }
    }

    public async Task<IReadOnlyList<ProxyServerExportFormatOption>> ExportFormatsAsync(Guid credentialId, CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            var material = state.Published ?? throw new ProxyServerException("proxy_server.configuration_not_applied");
            var secret = PublishedSecret(state, material, credentialId);
            return ProxyServerClientExport.Formats(material, secret);
        }
        finally { store.Gate.Release(); }
    }

    public async Task<ProxyServerExport> ExportAsync(ProxyServerExportRequest request, CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            var material = state.Published ?? throw new ProxyServerException("proxy_server.configuration_not_applied");
            _ = PublishedSecret(state, material, request.CredentialId);
            await EnsureAppliedAsync(material, ct);
            var secret = PublishedSecret(state, material, request.CredentialId);
            var name = state.Credentials.Single(c => c.Id == request.CredentialId).Name;
            return ProxyServerClientExport.Create(material, secret, name, request.Format);
        }
        finally { store.Gate.Release(); }
    }

    public async Task<IReadOnlyList<ProxyServerSubscription>> SubscriptionsAsync(CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            return SubscriptionRows(state);
        }
        finally { store.Gate.Release(); }
    }

    public async Task<ProxyServerSubscriptionIssued> IssueSubscriptionAsync(IssueProxyServerSubscription request, string actor, string key, Func<Task<bool>> canCommit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128) throw new ProxyServerException("proxy_server.idempotency_key_required");
        var scope = Hash(actor + "\n" + key);
        var fingerprint = Hash("subscription.issue\n" + JsonSerializer.Serialize(request));
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            if (state.Receipts.TryGetValue(scope, out var receipt))
            {
                if (_clock.GetUtcNow() - receipt.IssuedAt > ReceiptLifetime || receipt.Fingerprint != fingerprint)
                    throw new ProxyServerException("proxy_server.idempotency_conflict");
                var prior = state.Subscriptions.SingleOrDefault(s => s.Id == receipt.ResourceId)
                    ?? throw new ProxyServerException("proxy_server.subscription_not_found");
                return new ProxyServerSubscriptionIssued(SubscriptionRow(prior, ""), "", []);
            }
            if (state.Receipts.Count >= 10000) throw new ProxyServerException("proxy_server.operation_limit");
            if (!SingBoxConfiguration.BaseUrl(state.Configuration.SubscriptionBaseUrl) || state.Configuration.SubscriptionBaseUrl is null)
                throw new ProxyServerException("proxy_server.subscription_base_invalid");
            var credential = state.Credentials.SingleOrDefault(c => c.Id == request.CredentialId)
                ?? throw new ProxyServerException("proxy_server.credential_not_found");
            var formats = (request.Formats ?? []).Distinct().ToArray();
            if (formats.Length == 0 || formats.Any(f => !ProxyServerExportFormats.IsKnown(f)))
                throw new ProxyServerException("proxy_server.export_unsupported");
            var now = _clock.GetUtcNow();
            if (request.ExpiresAt is { } expires && expires <= now) throw new ProxyServerException("proxy_server.subscription_expiry_invalid");
            var token = Token();
            var subscription = new StoredSubscription(Guid.NewGuid(), credential.Id, Hash(token), formats, now,
                request.ExpiresAt?.ToUniversalTime(), false);
            if (state.Subscriptions.Length >= 1024) throw new ProxyServerException("proxy_server.subscription_limit");
            state.Receipts.Add(scope, new ProxyServerReceipt(fingerprint, Guid.Empty, now, subscription.Id));
            await store.WriteAsync(state with { Subscriptions = state.Subscriptions.Append(subscription).ToArray() }, ct, canCommit);
            var baseUrl = state.Configuration.SubscriptionBaseUrl.TrimEnd('/');
            var urls = formats.Select(format => $"{baseUrl}{ProxyServerRoutes.PublicSubscriptionRoot}/{token}/{format}").ToArray();
            return new ProxyServerSubscriptionIssued(SubscriptionRow(subscription, ""), token, urls);
        }
        finally { store.Gate.Release(); }
    }

    private static ProxyServerSubscription SubscriptionRow(StoredSubscription row, string revision) =>
        new(row.Id, row.CredentialId, row.Formats, row.CreatedAt, row.ExpiresAt, row.Revoked, revision);

    private static ProxyServerSubscription[] SubscriptionRows(ProxyServerState state)
    {
        var ids = state.Subscriptions.ToLookup(s => s.Id);
        var hashes = state.Subscriptions.ToLookup(s => s.TokenHash, StringComparer.Ordinal);
        return state.Subscriptions.Select(row => SubscriptionRow(row,
            row.Revoked && row.Id != Guid.Empty && ids[row.Id].Count() == 1 && hashes[row.TokenHash].Count() == 1 &&
            InboundRecordTransition.Settled(state) ? SubscriptionRevision(row) : "")).ToArray();
    }

    internal static string SubscriptionRevision(StoredSubscription row)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(row);
        try { return Convert.ToHexString(HMACSHA256.HashData(RemovalKey, bytes)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal async Task<string?> DeleteSubscriptionAsync(Guid id, DeleteProxyServerRecord request, CancellationToken ct)
    {
        if (id == Guid.Empty || !request.Valid()) return "proxy_server.request_invalid";
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            if (state.Subscriptions.All(s => s.Id != id)) return "proxy_server.subscription_not_found";
            if (InboundRecordTransition.EligibleSubscription(state, id) is not { } row ||
                SubscriptionRevision(row) != request.ExpectedRevision) return "proxy_server.subscription_changed";
            // Retain the issue receipt so a retry of the original key cannot create another URL.
            await store.WriteAsync(state with { Subscriptions = state.Subscriptions.Where(s => s.Id != id).ToArray() }, ct);
            return null;
        }
        finally { store.Gate.Release(); }
    }

    public async Task<string?> RevokeSubscriptionAsync(Guid id, CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            if (state.Subscriptions.All(s => s.Id != id)) return "proxy_server.subscription_not_found";
            await store.WriteAsync(state with
            {
                Subscriptions = state.Subscriptions.Select(s => s.Id == id ? s with { Revoked = true } : s).ToArray()
            }, ct);
            return null;
        }
        finally { store.Gate.Release(); }
    }

    /// <summary>Anonymous read. Every failure is the same problem code so a token cannot be probed.</summary>
    public async Task<ProxyServerExport> SubscriptionContentAsync(string token, string format, CancellationToken ct)
    {
        if (!ProxyServerExportFormats.IsKnown(format) || token.Length is < 40 or > 64)
            throw new ProxyServerException("proxy_server.subscription_invalid");
        var hash = Hash(token);
        await store.Gate.WaitAsync(ct);
        try
        {
            var state = await _publication.ReadStateAsync(ct);
            var now = _clock.GetUtcNow();
            var subscription = state.Subscriptions.SingleOrDefault(s => s.TokenHash == hash && !s.Revoked)
                ?? throw new ProxyServerException("proxy_server.subscription_invalid");
            if (subscription.ExpiresAt is { } expires && expires <= now) throw new ProxyServerException("proxy_server.subscription_invalid");
            if (!subscription.Formats.Contains(format)) throw new ProxyServerException("proxy_server.subscription_invalid");
            var credential = state.Credentials.SingleOrDefault(c => c.Id == subscription.CredentialId)
                ?? throw new ProxyServerException("proxy_server.subscription_invalid");
            if (!credential.IsActiveAt(now))
                throw new ProxyServerException("proxy_server.credential_unavailable");
            var material = state.Published ?? throw new ProxyServerException("proxy_server.subscription_invalid");
            _ = PublishedSecret(state, material, credential.Id);
            await EnsureAppliedAsync(material, ct);
            // The gate excludes mutations, but neither expiry clock stops during Helper I/O.
            if (subscription.ExpiresAt <= _clock.GetUtcNow()) throw new ProxyServerException("proxy_server.subscription_invalid");
            var secret = PublishedSecret(state, material, credential.Id);
            return ProxyServerClientExport.Create(material, secret, credential.Name, format);
        }
        finally { store.Gate.Release(); }
    }

    private async Task EnsureAppliedAsync(ProxyServerMaterial material, CancellationToken ct)
    {
        var status = await StatusAsync(ct);
        if (!status.Applied || status.ConfigurationHash != Hash(SingBoxConfiguration.Render(material, false)))
            throw new ProxyServerException("proxy_server.configuration_not_applied");
    }

    private ProxyServerSecret PublishedSecret(ProxyServerState state, ProxyServerMaterial material, Guid credentialId)
    {
        var credential = state.Credentials.SingleOrDefault(c => c.Id == credentialId)
            ?? throw new ProxyServerException("proxy_server.credential_not_found");
        var now = _clock.GetUtcNow();
        if (!credential.IsActiveAt(now))
            throw new ProxyServerException("proxy_server.credential_unavailable");
        // The applied grant set wins: editing a draft must not widen what a client can download.
        var grant = material.Credentials.SingleOrDefault(s => s.Id == credentialId);
        if (grant is null || ProxyServerStore.FindEnabledCredential(state, grant) is null)
            throw new ProxyServerException("proxy_server.configuration_not_applied");
        return grant;
    }

    private async Task<ProxyServerMaterial> MaterialAsync(ProxyServerState state, CancellationToken ct)
    {
        var tls = new List<ProxyServerTlsMaterial>();
        foreach (var inbound in state.Configuration.Inbounds.Where(i => i.Enabled && ProxyServerPresets.RequiresCertificate(i.Protocol)))
            tls.Add(await (certificates ?? throw new ProxyServerException("proxy_server.certificate_invalid")).ReadAsync(inbound, ct));
        var now = _clock.GetUtcNow();
        return new ProxyServerMaterial(state.Configuration, state.Credentials
            .Where(c => c.IsActiveAt(now))
            .Select(c => new ProxyServerSecret(c.Id, c.InboundIds, c.Value)).ToArray(), state.Keys, tls);
    }

    private async Task CheckNetworkAsync(CancellationToken ct)
    {
        var engine = engines.Find("mihomo");
        if (engine is not null && (await engine.GetHealthAsync(ct)).TunState != ProxyTunState.Disabled)
            throw new ProxyServerException("proxy_server.network_conflict");
    }

    private static ProxyServerCredentialKind SecretKind(string value) =>
        Guid.TryParseExact(value, "D", out _) ? ProxyServerCredentialKind.Uuid : ProxyServerCredentialKind.Password;

    private static string Generate(ProxyServerCredentialKind kind) => kind == ProxyServerCredentialKind.Uuid
        ? Guid.NewGuid().ToString("D")
        : Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    private static string Token() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private async Task<T> CallAsync<T>(PrivilegedOperationKind operation, ProxyServerHelperRequest? request, CancellationToken ct)
    {
        if (mode.Mode != RelaxKonOS.Protocol.Common.ServerMode.System || !mode.Supports(ServerHostFeature.Proxy))
            throw new ProxyServerException("proxy_server.platform_unsupported");
        var result = await helper.ExecuteAsync(new PrivilegedOperationRequest(operation, ProxyServer: request), ct);
        if (!result.Success || result.OutputBase64 is null) throw new ProxyServerException(result.Error?.StartsWith("proxy_server.", StringComparison.Ordinal) == true
            ? result.Error : "proxy_server.helper_unavailable");
        try { return JsonSerializer.Deserialize<T>(Convert.FromBase64String(result.OutputBase64), RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default)
                ?? throw new ProxyServerException("proxy_server.helper_invalid_response"); }
        catch (Exception ex) when (ex is JsonException or FormatException) { throw new ProxyServerException("proxy_server.helper_invalid_response"); }
    }

    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
