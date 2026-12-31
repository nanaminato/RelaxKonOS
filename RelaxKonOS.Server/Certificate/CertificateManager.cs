using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.ServerModule.Certificates.Contracts;

namespace RelaxKonOS.Server.Certificate;

internal interface ICertificateManager
{
    Task<IReadOnlyList<CertificateDto>> ListAsync(CancellationToken cancellationToken);
    Task<CertificateDto?> GetAsync(Guid certificateId, CancellationToken cancellationToken);
    Task<CertificatePreflightResultDto> PreflightAsync(CertificatePreflightRequest request, CancellationToken cancellationToken);
    Task<CertificateOperationDto> RequestAsync(string idempotencyKey, RequestCertificateRequest request, string? actor,
        CancellationToken cancellationToken, Guid? websitePublicationId = null);
    Task<CertificateOperationDto> CreateSelfSignedAsync(string idempotencyKey, CreateSelfSignedCertificateRequest request, string? actor, CancellationToken cancellationToken);
    Task<CertificateOperationDto> RenewAsync(Guid certificateId, string idempotencyKey, string? actor, CancellationToken cancellationToken,
        StoredCertificate? scheduled = null);
    Task<KestrelCertificateDeploymentDto> GetKestrelDeploymentAsync(Guid certificateId, CancellationToken cancellationToken);
    Task<CertificateOperationDto> DeployKestrelAsync(Guid certificateId, string idempotencyKey, string? actor, CancellationToken cancellationToken);
    Task<CertificateOperationDto> DeleteAsync(Guid certificateId, string idempotencyKey, DeleteCertificateRequest request, string? actor, CancellationToken cancellationToken);
    Task<CertificateOperationDto> RevokeAsync(Guid certificateId, string idempotencyKey, RevokeCertificateRequest request, string? actor, CancellationToken cancellationToken);
}

internal sealed class CertificateManager(ICertificateStore certificates, IAcmeService acme, IAcmeRenewalInfoProvider renewalInfo, CertificateOperationStore operations,
    KestrelCertificateRegistry kestrel, CertificateDeploymentRepository deployments, IServer server, IHostPrivilegeService privileges, IHostApplicationLifetime lifetime,
    ILogger<CertificateManager> logger, CertificateInboundGuard inbound, CertificateOptions options) : ICertificateManager
{
    public async Task<IReadOnlyList<CertificateDto>> ListAsync(CancellationToken cancellationToken)
    {
        var result = new List<CertificateDto>();
        foreach (var certificate in await certificates.ListAsync(cancellationToken)) result.Add(await ToDtoAsync(certificate, cancellationToken));
        return result;
    }

    public async Task<CertificateDto?> GetAsync(Guid certificateId, CancellationToken cancellationToken)
    {
        if (await certificates.GetAsync(certificateId, cancellationToken) is not { } item || item.Id != certificateId) return null;
        var detail = await ToDtoAsync(item, cancellationToken);
        using var lease = await inbound.AcquireAsync(certificateId, reviewOnly: true, cancellationToken);
        if (lease == null) return detail;
        return detail with
        {
            DeletionReview = await certificates.ReviewDeletionAsync(item, kestrel.Snapshot(certificateId), cancellationToken)
        };
    }

    private async Task<CertificateDto> ToDtoAsync(StoredCertificate item, CancellationToken cancellationToken)
    {
        using var material = await certificates.LoadRenewalMaterialAsync(item, cancellationToken);
        return ToDto(item) with
        {
            Renewal = await operations.GetRenewalInfoAsync(item.Id, material != null, cancellationToken)
        };
    }

    public async Task<CertificatePreflightResultDto> PreflightAsync(CertificatePreflightRequest request, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(request.ChallengeType))
            return new CertificatePreflightResultDto(false, null, false, [], "certificate.challenge_mode_invalid");
        if (!TryNormalizeDomains(request.Domains, request.ChallengeType, out var domains, out var problem))
            return new CertificatePreflightResultDto(false, null, request.ChallengeType == CertificateChallengeType.DirectHttp01, [], problem);
        if (request.ChallengeType == CertificateChallengeType.Dns01)
            return new CertificatePreflightResultDto(false, null, false, [], "certificate.challenge_mode_not_available");

        var domainResults = new List<CertificateDomainPreflightDto>();
        foreach (var domain in domains)
        {
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(domain, cancellationToken);
                var ipv4 = addresses.Where(address => address.AddressFamily == AddressFamily.InterNetwork).Select(address => address.ToString()).Distinct().ToArray();
                var ipv6 = addresses.Where(address => address.AddressFamily == AddressFamily.InterNetworkV6).Select(address => address.ToString()).Distinct().ToArray();
                domainResults.Add(new CertificateDomainPreflightDto(domain, ipv4, ipv6, addresses.Length == 0 ? "certificate.dns_no_records" : ""));
            }
            catch (SocketException) { domainResults.Add(new CertificateDomainPreflightDto(domain, [], [], "certificate.dns_lookup_failed")); }
        }

        bool? port80Available = request.ChallengeType == CertificateChallengeType.DirectHttp01
            ? privileges.IsAdministrator ? CanBindPort80() : null
            : null;
        var domainIssue = domainResults.FirstOrDefault(item => !string.IsNullOrEmpty(item.ProblemCode))?.ProblemCode;
        var issue = domainIssue ?? (request.ChallengeType == CertificateChallengeType.DirectHttp01 && !privileges.IsAdministrator ? "certificate.port80_elevation_required"
            : request.ChallengeType == CertificateChallengeType.DirectHttp01 && port80Available is false ? "certificate.port80_unavailable"
            : "");
        return new CertificatePreflightResultDto(string.IsNullOrEmpty(issue), port80Available, request.ChallengeType == CertificateChallengeType.DirectHttp01,
            domainResults, issue);
    }

    public async Task<CertificateOperationDto> RequestAsync(string idempotencyKey, RequestCertificateRequest request, string? actor,
        CancellationToken cancellationToken, Guid? websitePublicationId = null)
    {
        logger.LogInformation("Certificate issuance requested. Actor={Actor} ChallengeType={ChallengeType} KeyAlgorithm={KeyAlgorithm} DomainCount={DomainCount}",
            actor, request?.ChallengeType, request?.KeyAlgorithm, request?.Domains?.Count ?? 0);
        if (request is null)
            return Failure("issue", "certificate.request_invalid");
        if (await operations.FindRequestAsync(idempotencyKey, Guid.Empty, "issue", actor, cancellationToken, websitePublicationId: websitePublicationId) is { } replay) return replay;
        if (!request.AcceptedTerms)
            return Failure("issue", "certificate.terms_not_accepted");
        if (!Enum.IsDefined(request.ChallengeType))
            return Failure("issue", "certificate.challenge_mode_invalid");
        if (!Enum.IsDefined(request.KeyAlgorithm))
            return Failure("issue", "certificate.key_algorithm_invalid");
        if (!TryNormalizeDomains(request.Domains, request.ChallengeType, out var domains, out var problem))
            return Failure("issue", problem);
        if (!IsValidEmail(request.ContactEmail))
            return Failure("issue", "certificate.contact_invalid");
        var preflight = await PreflightAsync(new CertificatePreflightRequest(domains, request.ChallengeType), cancellationToken);
        if (!preflight.CanProceed)
        {
            logger.LogWarning("Certificate issuance preflight failed. ChallengeType={ChallengeType} Domains={Domains} ProblemCode={ProblemCode}",
                request.ChallengeType, string.Join(',', domains), preflight.ProblemCode);
            return Failure("issue", preflight.ProblemCode);
        }
        if (preflight.RequiresPublicReachabilityConfirmation && !request.PublicReachabilityConfirmed)
            return Failure("issue", "certificate.public_reachability_confirmation_required");

        var certificateId = Guid.NewGuid();
        logger.LogInformation("Certificate issuance accepted. CertificateId={CertificateId} ChallengeType={ChallengeType} KeyAlgorithm={KeyAlgorithm} Domains={Domains}",
            certificateId, request.ChallengeType, request.KeyAlgorithm, string.Join(',', domains));
        return await operations.StartOrderAsync(idempotencyKey, certificateId, "issue", actor, async (recordOrder, recordChallenge, recordKey, ct) =>
        {
            logger.LogInformation("Certificate issuance ACME step started. CertificateId={CertificateId}", certificateId);
            var material = await acme.IssueAsync(AcmeAccountAccess.AllowRegistration, certificateId, domains, request.ChallengeType, request.KeyAlgorithm, request.ContactEmail,
                ct, recordOrder, recordChallenge, recordKey);
            await certificates.SaveAsync(material, ct);
            logger.LogInformation("Certificate issuance material saved. CertificateId={CertificateId}", certificateId);
            return "";
        }, lifetime.ApplicationStopping, cancellationToken, websitePublicationId: websitePublicationId);
    }

    public async Task<CertificateOperationDto> CreateSelfSignedAsync(string idempotencyKey, CreateSelfSignedCertificateRequest request, string? actor, CancellationToken cancellationToken)
    {
        if (request is null) return Failure("create-self-signed", "certificate.request_invalid");
        if (await operations.FindRequestAsync(idempotencyKey, Guid.Empty, "create-self-signed", actor, cancellationToken) is { } replay) return replay;
        if (!Enum.IsDefined(request.KeyAlgorithm)) return Failure("create-self-signed", "certificate.key_algorithm_invalid");
        if (request.ValidityDays is < 1 or > 825) return Failure("create-self-signed", "certificate.validity_days_invalid");
        if (!TryNormalizeSelfSignedIdentifiers(request.Domains, out var domains, out var problem))
            return Failure("create-self-signed", problem);

        var certificateId = Guid.NewGuid();
        return await operations.StartAsync(idempotencyKey, certificateId, "create-self-signed", actor, async ct =>
        {
            var material = CreateSelfSignedMaterial(certificateId, domains, request.KeyAlgorithm, request.ValidityDays);
            await certificates.SaveAsync(material, ct);
            return "";
        }, lifetime.ApplicationStopping, cancellationToken);
    }

    public async Task<KestrelCertificateDeploymentDto> GetKestrelDeploymentAsync(Guid certificateId, CancellationToken cancellationToken)
    {
        var exists = await certificates.GetAsync(certificateId, cancellationToken) is not null;
        var selector = kestrel.Snapshot(certificateId);
        return new KestrelCertificateDeploymentDto(certificateId, exists, HasHttpsBinding(), selector.Registered, selector.IsDefault, selector.HostNames,
            selector.FingerprintSha256, selector.NotBefore, selector.NotAfter, DateTimeOffset.UtcNow);
    }

    public async Task<CertificateOperationDto> DeployKestrelAsync(Guid certificateId, string idempotencyKey, string? actor, CancellationToken cancellationToken)
    {
        if (await operations.FindRequestAsync(idempotencyKey, certificateId, "deploy-kestrel", actor, cancellationToken) is { } replay) return replay;
        var record = await certificates.GetAsync(certificateId, cancellationToken);
        if (CertificateUsagePolicy.Problem(record, DateTimeOffset.UtcNow) is { } problem) return Failure("deploy-kestrel", problem);
        if (!HasHttpsBinding()) return Failure("deploy-kestrel", "certificate.kestrel_https_not_configured");
        return await operations.StartAsync(idempotencyKey, certificateId, "deploy-kestrel", actor, async ct =>
        {
            // Re-read under the per-certificate operation gate; the metadata may have changed since submission.
            var current = await certificates.GetAsync(certificateId, ct);
            if (CertificateUsagePolicy.Problem(current, DateTimeOffset.UtcNow) is { } currentProblem) return currentProblem;
            var certificate = await certificates.LoadKestrelVersionAsync(certificateId, current!.Version, ct);
            if (certificate is null)
            {
                await deployments.RecordKestrelAsync(current!, false, "certificate.material_unavailable", ct);
                return "certificate.material_unavailable";
            }
            if (!kestrel.Activate(certificateId, certificate, current!.Domains, makeDefault: true))
            {
                certificate.TargetCertificate.Dispose();
                await deployments.RecordKestrelAsync(current!, false, "certificate.kestrel_activation_failed", ct);
                return "certificate.kestrel_activation_failed";
            }
            await deployments.RecordKestrelAsync(current!, true, null, ct, makeDefault: true);
            return "";
        }, lifetime.ApplicationStopping, cancellationToken);
    }

    public async Task<CertificateOperationDto> RenewAsync(Guid certificateId, string idempotencyKey, string? actor, CancellationToken cancellationToken,
        StoredCertificate? scheduled = null)
    {
        var automatic = scheduled != null;
        if (await operations.FindRequestAsync(idempotencyKey, certificateId, "renew", actor, cancellationToken, automatic) is { } replay) return replay;
        var existing = await certificates.GetAsync(certificateId, cancellationToken);
        if (existing is null) return Failure("renew", "certificate.not_found");
        if (scheduled != null && !existing.MatchesScan(scheduled))
            return Failure("renew", "certificate.renewal_version_changed");
        if (existing.Kind == CertificateKind.SelfSigned) return Failure("renew", "certificate.self_signed_not_renewable");
        if (existing.Kind != CertificateKind.Acme) return Failure("renew", "certificate.imported_unmanaged");
        if (existing.Status == CertificateStatus.Revoked) return Failure("renew", "certificate.revoked");
        if (string.IsNullOrWhiteSpace(existing.ContactEmail)) return Failure("renew", "certificate.contact_unavailable");
        using (var proof = await certificates.LoadRenewalMaterialAsync(existing, cancellationToken))
            if (proof == null) return Failure("renew", "certificate.material_unavailable");
        return await operations.StartRenewalAsync(idempotencyKey, certificateId, actor, async (recordOrder, recordChallenge, recordKey, ct) =>
        {
            var current = await certificates.GetAsync(certificateId, ct);
            if (current is null) return ("certificate.not_found", null);
            if (current.Status == CertificateStatus.Revoked) return ("certificate.revoked", null);
            if (current.Version != existing.Version) return ("certificate.renewal_version_changed", null);
            using var oldMaterial = await certificates.LoadRenewalMaterialAsync(existing, ct);
            if (oldMaterial == null) return ("certificate.material_unavailable", null);
            var baseline = recordKey is null ? null : await operations.ReadRenewalBaselineAsync(current, ct);
            var material = await acme.IssueAsync(AcmeAccountAccess.ExistingOnly, certificateId, existing.Domains, existing.ChallengeType, existing.KeyAlgorithm, existing.ContactEmail,
                ct, recordOrder, recordChallenge, recordKey is null ? null : key => recordKey(key, baseline));
            await certificates.SaveAsync(material with { CreatedAt = current.CreatedAt, LastRenewalAt = DateTimeOffset.UtcNow }, ct);
            await renewalInfo.MarkReplacedAsync(oldMaterial, existing.ContactEmail, ct);
            var replacementRecord = await certificates.GetAsync(certificateId, ct);
            if (replacementRecord is null) return ("certificate.material_unavailable", null);
            if (kestrel.IsActive(certificateId))
            {
                var replacement = await certificates.LoadKestrelVersionAsync(certificateId, replacementRecord.Version, ct);
                if (replacement is null || !kestrel.Activate(certificateId, replacement, replacementRecord.Domains))
                {
                    replacement?.TargetCertificate.Dispose();
                    await deployments.RecordKestrelAsync(replacementRecord, false, "certificate.kestrel_activation_failed", ct);
                    return ("certificate.kestrel_activation_failed", null);
                }
                await deployments.RecordKestrelAsync(replacementRecord, true, null, ct);
            }
            return ("", replacementRecord.Version);
        }, lifetime.ApplicationStopping, cancellationToken, automatic);
    }

    public async Task<CertificateOperationDto> DeleteAsync(Guid certificateId, string idempotencyKey, DeleteCertificateRequest request, string? actor, CancellationToken cancellationToken)
    {
        if (!request.Confirmed) return Failure("delete", "certificate.confirmation_required");
        if (request.ExpectedRevision is not { Length: 64 } revision || !revision.All(char.IsAsciiHexDigitUpper))
            return Failure("delete", "certificate.removal_changed");
        if (await operations.FindRequestAsync(idempotencyKey, certificateId, "delete", actor, cancellationToken,
            deletionRevision: revision) is { } replay) return replay;
        var expected = await certificates.GetAsync(certificateId, cancellationToken);
        if (expected == null || expected.Id != certificateId) return Failure("delete", "certificate.not_found");
        return await operations.StartAsync(idempotencyKey, certificateId, "delete", actor, async ct =>
        {
            // Rejected or stale removal must not detach a working HTTPS binding.
            using var lease = await inbound.AcquireAsync(certificateId, reviewOnly: false, ct);
            if (lease == null) throw new CertificateOperationException("certificate.material_unavailable");
            await certificates.DeleteAsync(expected, revision, () => kestrel.Snapshot(certificateId), ct);
            kestrel.Deactivate(certificateId);
            return "";
        }, lifetime.ApplicationStopping, cancellationToken, deletionRevision: revision);
    }

    public async Task<CertificateOperationDto> RevokeAsync(Guid certificateId, string idempotencyKey, RevokeCertificateRequest request, string? actor, CancellationToken cancellationToken)
    {
        if (await operations.FindRequestAsync(idempotencyKey, certificateId, "revoke", actor, cancellationToken) is { } replay) return replay;
        if (!request.Confirmed) return Failure("revoke", "certificate.confirmation_required");
        var existing = await certificates.GetAsync(certificateId, cancellationToken);
        if (existing is null) return Failure("revoke", "certificate.not_found");
        if (existing.Kind == CertificateKind.SelfSigned) return Failure("revoke", "certificate.self_signed_not_revocable");
        if (existing.Kind != CertificateKind.Acme) return Failure("revoke", "certificate.imported_unmanaged");
        if (string.IsNullOrWhiteSpace(existing.ContactEmail)) return Failure("revoke", "certificate.contact_unavailable");
        return await operations.StartRevocationAsync(idempotencyKey, certificateId, actor, acme.RevokeAsync,
            lifetime.ApplicationStopping, cancellationToken);
    }

    private static CertificateOperationDto Failure(string kind, string problem)
        => new(Guid.Empty, null, kind, CertificateOperationState.Failed, "validation", problem, null, DateTimeOffset.UtcNow);

    private CertificateDto ToDto(StoredCertificate item)
    {
        var now = DateTimeOffset.UtcNow;
        var status = item.NotAfter <= now ? CertificateStatus.Expired : item.Status == CertificateStatus.Pending ? CertificateStatus.Active : item.Status;
        var managed = item.Kind == CertificateKind.Acme && item.Status != CertificateStatus.Revoked;
        var suggested = item.RenewalWindowStart is { } start && item.RenewalWindowEnd is { } end &&
            end >= start && now <= end;
        var windowStart = suggested ? item.RenewalWindowStart : item.NotAfter.AddDays(-options.EffectiveFallbackDays);
        var windowEnd = suggested ? item.RenewalWindowEnd : item.NotAfter;
        return new CertificateDto(item.Id, item.PrimaryDomain, item.Domains, item.Issuer, item.SerialNumber, item.Thumbprint,
            item.NotBefore, item.NotAfter, status, item.ChallengeType, item.KeyAlgorithm,
            managed ? windowStart : null, managed ? windowEnd : null, item.LastRenewalAt,
            item.LastRenewalProblemCode, item.CreatedAt, item.UpdatedAt, item.Kind, item.FingerprintSha256);
    }

    private static CertificateMaterial CreateSelfSignedMaterial(Guid certificateId, IReadOnlyList<string> domains, CertificateKeyAlgorithm keyAlgorithm, int validityDays)
    {
        var now = DateTimeOffset.UtcNow;
        var subject = new X500DistinguishedName($"CN={domains[0]}");
        using AsymmetricAlgorithm key = keyAlgorithm == CertificateKeyAlgorithm.Rsa2048
            ? RSA.Create(2048)
            : ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = CreateRequest(subject, key, keyAlgorithm);
        var san = new SubjectAlternativeNameBuilder();
        foreach (var domain in domains)
        {
            if (IPAddress.TryParse(domain, out var address)) san.AddIpAddress(address);
            else san.AddDnsName(domain);
        }
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(keyAlgorithm == CertificateKeyAlgorithm.Rsa2048
            ? X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment : X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var certificate = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(validityDays));
        var privateKeyPem = keyAlgorithm == CertificateKeyAlgorithm.Rsa2048
            ? certificate.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem()
            : certificate.GetECDsaPrivateKey()!.ExportPkcs8PrivateKeyPem();
        return new CertificateMaterial(certificateId, domains, CertificateChallengeType.Dns01, keyAlgorithm, null,
            certificate.ExportCertificatePem(), privateKeyPem, now, Kind: CertificateKind.SelfSigned);
    }

    private static CertificateRequest CreateRequest(X500DistinguishedName subject, AsymmetricAlgorithm key, CertificateKeyAlgorithm algorithm)
        => algorithm == CertificateKeyAlgorithm.Rsa2048
            ? new CertificateRequest(subject, (RSA)key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            : new CertificateRequest(subject, (ECDsa)key, HashAlgorithmName.SHA256);

    /// <summary>Self-signed certificates are useful on private networks, where an IP address is
    /// often the connection identity. IP literals are valid SAN values but must not be submitted
    /// to the DNS-only ACME validation path.</summary>
    private static bool TryNormalizeSelfSignedIdentifiers(IReadOnlyList<string>? requested, out string[] identifiers, out string problemCode)
    {
        if (requested is null || requested.Count is < 1 or > 100)
        {
            identifiers = [];
            problemCode = "certificate.domains_invalid";
            return false;
        }

        var ipAddresses = new List<string>();
        var names = new List<string>();
        foreach (var raw in requested)
        {
            var candidate = raw?.Trim();
            if (string.IsNullOrWhiteSpace(candidate) || candidate.Length > 253 || candidate.Any(char.IsControl))
            {
                identifiers = [];
                problemCode = "certificate.domains_invalid";
                return false;
            }
            if (IPAddress.TryParse(candidate, out var address))
            {
                ipAddresses.Add(address.ToString());
                continue;
            }
            if (!TryNormalizeDomains([candidate], CertificateChallengeType.Dns01, out var normalized, out problemCode))
            {
                identifiers = [];
                return false;
            }
            names.Add(normalized[0]);
        }
        identifiers = names.Concat(ipAddresses).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        problemCode = "";
        return true;
    }

    private static bool TryNormalizeDomains(IReadOnlyList<string>? requested, CertificateChallengeType challengeType,
        out string[] domains, out string problemCode)
    {
        domains = [];
        problemCode = "";
        if (requested is null || requested.Count is < 1 or > 100) { problemCode = "certificate.domains_invalid"; return false; }
        var mapping = new IdnMapping();
        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in requested)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > 253 || raw.Any(char.IsControl)) { problemCode = "certificate.domains_invalid"; return false; }
            var wildcard = raw.StartsWith("*.", StringComparison.Ordinal);
            if (wildcard && challengeType != CertificateChallengeType.Dns01) { problemCode = "certificate.wildcard_requires_dns01"; return false; }
            var candidate = wildcard ? raw[2..] : raw;
            try { candidate = mapping.GetAscii(candidate.Trim().TrimEnd('.')).ToLowerInvariant(); }
            catch (ArgumentException) { problemCode = "certificate.domains_invalid"; return false; }
            if (Uri.CheckHostName(candidate) != UriHostNameType.Dns || candidate.Length > 253) { problemCode = "certificate.domains_invalid"; return false; }
            normalized.Add(wildcard ? $"*.{candidate}" : candidate);
        }
        domains = normalized.OrderBy(item => item, StringComparer.Ordinal).ToArray();
        return true;
    }

    private static bool IsValidEmail(string value)
    {
        try { return new System.Net.Mail.MailAddress(value).Address.Equals(value, StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private static bool CanBindPort80()
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Any, 80);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private bool HasHttpsBinding()
        => server.Features.Get<IServerAddressesFeature>()?.Addresses.Any(address =>
            Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps) == true;
}
