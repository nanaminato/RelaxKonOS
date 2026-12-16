using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.Server.WebServer;

internal sealed partial class NginxWebServerManager
{
    internal async Task<string[]> GetCertificateReloadTargetsAsync(Guid certificateId, CancellationToken ct) =>
        (await metadata.BindingsAsync(certificateId, ct)).Select(binding => binding.InstanceId)
            .Distinct(StringComparer.Ordinal).ToArray();

    private async Task RecordCertificateBindingAsync(WebServerDto instance, WebServerSiteDto site, string directory, CancellationToken ct)
    {
        if (!site.HttpsEnabled || site.CertificateId is not { } certificateId)
        {
            await metadata.SetBindingAsync(instance.Id, site.Id, null, ct);
            return;
        }
        var paths = await certificates.GetNginxPathsAsync(certificateId, ct);
        if (paths == null || instance.ConfigurationPath is not { } entry)
            throw new WebServerSiteApplyException("webserver.site_certificate_not_usable");
        var challenge = site.AcmeHttp01 || IsAcmeHttp01Enabled(directory) ? webRootChallenges.RootPath : null;
        var stamp = await new NginxCertificateEvidence(instance.ExecutablePath, entry).CaptureAsync(
            Path.Combine(directory, site.Id + ".conf"), RenderSiteConfiguration(site, paths, challenge), ct);
        if (stamp == null) throw new WebServerSiteApplyException("webserver.configuration_changed");
        await metadata.SetBindingAsync(instance.Id, site.Id, new(instance.Id, site.Id, certificateId, stamp), ct);
    }

    internal async Task<WebServerOperationDto> StartCertificateReloadAsync(PendingNginxRenewal renewal, string instanceId,
        CertificateOperationStore certificateOperations, CancellationToken ct)
    {
        var key = $"certificate-renew:{renewal.CertificateId:D}:{renewal.Version}";
        const string actor = CertificateOperationStore.AutomaticRenewalActor;
        ct.ThrowIfCancellationRequested();
        return await operations.FindRequestAsync(key, instanceId, "reload", actor, ct)
            ?? await operations.StartScopedAsync<DirectExecution>(key, instanceId, "reload", actor, scopes,
                (execution, progress, token) => execution.ReloadRenewedCertificateAsync(renewal, instanceId, certificateOperations, progress, token),
                lifetime.ApplicationStopping);
    }

    private async Task<string?> ValidateCertificateReloadAsync(PendingNginxRenewal renewal, WebServerDto? instance, CancellationToken ct)
    {
        var certificate = await certificates.GetAsync(renewal.CertificateId, ct);
        if (certificate?.Version != renewal.Version || certificate.Status == CertificateStatus.Revoked
            || CertificateUsagePolicy.Problem(certificate, DateTimeOffset.UtcNow) is not null)
            return "webserver.site_certificate_not_usable";
        if (instance is null || !instance.Capabilities.CanReload || GetSitesDirectory(instance) is not { } directory)
            return "webserver.reload_not_permitted";
        var paths = await certificates.GetNginxPathsAsync(renewal.CertificateId, ct);
        if (paths is null) return "webserver.site_certificate_not_usable";
        if (instance.ConfigurationPath is not { } entry) return "webserver.reload_not_permitted";
        var bindings = (await metadata.BindingsAsync(renewal.CertificateId, ct))
            .Where(binding => binding.InstanceId == instance.Id).ToArray();
        if (bindings.Length == 0 || bindings.Any(binding => !SiteIdPattern().IsMatch(binding.SiteId)))
            return "webserver.reload_not_permitted";
        var expected = bindings.ToDictionary(binding => Path.Combine(directory, binding.SiteId + ".conf"),
            binding => binding.DeploymentStamp, StringComparer.Ordinal);
        var evidence = new NginxCertificateEvidence(instance.ExecutablePath, entry);
        Task<string?> VerifyAsync() => evidence.VerifyAsync(expected, NginxConfigPath(paths.Value.FullChainPath),
            NginxConfigPath(paths.Value.PrivateKeyPath), domain => CertificateUsagePolicy.Covers(certificate.Domains, domain), ct);
        var reviewed = await VerifyAsync();
        if (reviewed == null) return "webserver.configuration_changed";
        var running = UsesSystemPackageNginx(instance) ? await IsSystemdNginxActiveAsync(ct)
            : instance.ManagementMode == WebServerManagementMode.Managed
                ? IsManagedNginxRunning(GetManagedLayout()) : IsNginxRunning(instance.ExecutablePath);
        if (!running) return "webserver.reload_not_permitted";
        var problem = await TestConfigurationAsync(instance, ct);
        if (problem != null) return problem;
        if ((await certificates.GetAsync(renewal.CertificateId, ct))?.Version != renewal.Version
            || !(await metadata.BindingsAsync(renewal.CertificateId, ct)).Where(b => b.InstanceId == instance.Id).SequenceEqual(bindings)
            || await VerifyAsync() != reviewed) return "webserver.configuration_changed";
        return null;
    }
}
