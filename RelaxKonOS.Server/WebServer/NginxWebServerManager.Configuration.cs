using static RelaxKonOS.Server.WebServer.Native.NginxFieldValidation;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Server.Installations;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.WebServer.Native;
using RelaxKonOS.Server.Docker;

namespace RelaxKonOS.Server.WebServer;


internal sealed partial class NginxWebServerManager
{
    internal const string UnverifiedSiteReload = "webserver.site_reload_unverified";

    private async Task<string?> WriteSiteConfigurationAsync(WebServerDto instance, WebServerSiteDto site, CancellationToken cancellationToken,
        WebServerSiteDto? previousSite = null, Func<WebServerSiteDto, string, Guid>? recordTrackedBinding = null,
        bool preserveUnverifiedReload = false, bool requireAbsent = false, PublicationDraft? publication = null)
    {
        var directory = GetSitesDirectory(instance);
        if (directory is null) return "webserver.site_save_failed";
        (string FullChainPath, string PrivateKeyPath)? certificatePaths = null;
        if (site.HttpsEnabled)
        {
            certificatePaths = await ResolveSiteCertificatePathsAsync(site, cancellationToken);
            if (certificatePaths is null)
            {
                logger.LogError("Nginx site save could not resolve the certificate material. InstanceId={InstanceId}, SiteId={SiteId}, CertificateId={CertificateId}", instance.Id, site.Id, site.CertificateId);
                return "webserver.site_certificate_required";
            }
        }
        if (site.RootPath is not null && (!Directory.Exists(site.RootPath) || IsSymbolicLink(site.RootPath)))
            return "webserver.site_root_invalid";
        var config = Path.Combine(directory, $"{site.Id}.conf");
        if (File.Exists(config) && !IsRelaxKonOsSiteConfig(config))
        {
            logger.LogWarning("Nginx site save rejected because an existing configuration is not owned by RelaxKonOS. InstanceId={InstanceId}, SiteId={SiteId}, Configuration={Configuration}", instance.Id, site.Id, config);
            return "webserver.site_save_failed";
        }
        var protect = publication != null && ProtectsPublication(instance);
        var stage = protect ? PublicationConfigStage(directory, publication!.Id)
            : Path.Combine(directory, $"relaxkonos.{Guid.NewGuid():N}.conf");
        if (!IsAbsent(stage)) return "webserver.site_save_failed";
        var backup = config + ".rollback";
        var acmeChallengeRoot = site.AcmeHttp01 || IsAcmeHttp01Enabled(directory) ? webRootChallenges.RootPath : null;
        var reuseBackup = File.Exists(backup);
        if (reuseBackup && !await CanReplaceWebRootBackupAsync(instance, previousSite, config, backup, acmeChallengeRoot, cancellationToken))
            return "webserver.site_save_failed";
        var configuration = RenderSiteConfiguration(site, certificatePaths, acmeChallengeRoot);
        var reloadId = recordTrackedBinding?.Invoke(site, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(configuration))));
        if (!await WriteNginxFileAsync(stage, configuration, cancellationToken))
            return "webserver.site_save_failed";
        var hadExisting = File.Exists(config);
        try
        {
            var testProblem = await TestConfigurationAsync(instance, cancellationToken);
            if (testProblem is not null) return testProblem;
            if (requireAbsent && (hadExisting || !IsAbsent(config)))
                throw new WebServerSiteConflictException("webserver.site_changed");
            if (previousSite != null && (!hadExisting || !IsRelaxKonOsSiteConfig(config)
                || !await MatchesRecordAsync(directory, previousSite, cancellationToken)))
                throw new WebServerSiteConflictException("webserver.site_changed");
            if (protect && !await ProtectConfigurationAsync(instance, publication!, configuration, cancellationToken))
                return "webserver.site_save_failed";
            if (hadExisting && !await MoveNginxFileAsync(config, backup, overwrite: reuseBackup, cancellationToken)) return "webserver.site_save_failed";
            if (!await MoveNginxFileAsync(stage, config, overwrite: false, cancellationToken)) return "webserver.site_save_failed";
            if (reloadId is { } tracked)
                return await ReloadTrackedWebsiteBindingAsync(instance, tracked, cancellationToken);
            var completionToken = preserveUnverifiedReload ? CancellationToken.None : cancellationToken;
            var reloadProblem = await ReloadAfterTestAsync(instance, completionToken, preserveUnverifiedReload, publication);
            switch (reloadProblem)
            {
                case null:
                {
                    if (publication?.Prepared == null && File.Exists(backup) && !await DeleteNginxFileAsync(backup, completionToken) && preserveUnverifiedReload)
                        throw new NginxWebRootCleanupException();
                    return null;
                }
                // A lost terminal frame is not a rejection. Preserve both files for the original operation.
                case UnverifiedSiteReload:
                    return reloadProblem;
            }

            if (publication?.Before is { } before && publication.Prepared == null)
            {
                await RestoreUnsentPublicationAsync(instance, directory, publication.Id, before, completionToken);
                return reloadProblem;
            }
            if (publication?.Before is { } sent)
            {
                var source = new NginxDirectorySource([directory]);
                if (!await MatchesMetadataAsync(source, config, sent.Undo!.CandidateConfig, completionToken) ||
                    !await MatchesMetadataAsync(source, backup, sent.PreviousConfig, completionToken))
                    return UnverifiedSiteReload;
            }
            if (!await DeleteNginxFileAsync(config, completionToken) && preserveUnverifiedReload)
                throw new NginxWebRootCleanupException();
            if (preserveUnverifiedReload)
            {
                // Keep the restore point until the compensation reload is confirmed too.
                if (!IsRelaxKonOsSiteConfig(backup)
                    || !await WriteNginxFileAsync(stage, await File.ReadAllTextAsync(backup, completionToken), completionToken)
                    || !await MoveNginxFileAsync(stage, config, overwrite: false, completionToken))
                    throw new NginxWebRootCleanupException();
            }
            else if (File.Exists(backup))
                _ = await MoveNginxFileAsync(backup, config, overwrite: false, completionToken);
            var compensation = await ReloadAfterTestAsync(instance, completionToken, preserveUnverifiedReload);
            if (compensation == UnverifiedSiteReload) return compensation;
            if (preserveUnverifiedReload && compensation is null && !await DeleteNginxFileAsync(backup, completionToken))
                throw new NginxWebRootCleanupException();
            return reloadProblem;
        }
        finally
        {
            if (publication?.Before == null && File.Exists(stage) && !await DeleteNginxFileAsync(stage, CancellationToken.None) && preserveUnverifiedReload)
                throw new NginxWebRootCleanupException();
            if (publication?.Before == null && reloadId is null && File.Exists(backup) && !File.Exists(config))
            {
                if (!await MoveNginxFileAsync(backup, config, overwrite: false, CancellationToken.None) && preserveUnverifiedReload)
                    throw new NginxWebRootCleanupException();
            }
        }
    }

    private async Task<string?> ReloadTrackedWebsiteBindingAsync(WebServerDto instance, Guid id, CancellationToken ct)
    {
        var problem = await TestConfigurationAsync(instance, ct);
        if (problem is not null) return problem;
        var result = await RunTrackedReloadAsync(id, ct);
        return result.Success && result.NginxReloadReceipt is { Succeeded: true } receipt && receipt.OperationId == id
            ? null : WebServerOperationStore.NativeRecoveryRequired;
    }

    private Task<(string FullChainPath, string PrivateKeyPath)?> ResolveSiteCertificatePathsAsync(WebServerSiteDto site, CancellationToken ct)
        => !site.HttpsEnabled ? Task.FromResult<(string, string)?>(null)
            : site.CertificateId is { } certificateId
                ? certificates.GetNginxPathsAsync(certificateId, ct)
                : Task.FromResult<(string, string)?>((site.CertificatePath!, site.PrivateKeyPath!));

    // Only an explicit update of the persisted site may replace this reconstructible restore point.
    // File evidence cannot settle the original operation or establish which config live workers loaded.
    private async Task<bool> CanReplaceWebRootBackupAsync(WebServerDto instance, WebServerSiteDto? previousSite,
        string config, string backup, string? challengeRoot, CancellationToken ct)
    {
        if (previousSite is null || string.IsNullOrWhiteSpace(challengeRoot) || !UsesSystemPackageNginx(instance)
            || !File.Exists(config) || IsSymbolicLink(config) || IsSymbolicLink(backup)) return false;
        var certificate = await ResolveSiteCertificatePathsAsync(previousSite, ct);
        if (previousSite.HttpsEnabled && certificate is null) return false;
        return await MatchesSiteConfigAsync(config, RenderSiteConfiguration(previousSite, certificate, challengeRoot), ct)
            && await MatchesSiteConfigAsync(backup, RenderSiteConfiguration(previousSite, certificate), ct)
            && (await privilegedNginx.ConfirmServiceIdleAsync(ct)).Success;
    }

    private static async Task<bool> MatchesSiteConfigAsync(string path, string expected, CancellationToken ct)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != expectedBytes.Length) return false;
        var actual = new byte[expectedBytes.Length];
        await file.ReadExactlyAsync(actual, ct);
        return actual.AsSpan().SequenceEqual(expectedBytes);
    }

    private async Task<string?> TestConfigurationAsync(WebServerDto instance, CancellationToken cancellationToken)
    {
        var arguments = instance.ManagementMode == WebServerManagementMode.Managed ? ManagedArguments(GetManagedLayout(), ["-t"]) : new[] { "-t" };
        var result = UsesSystemPackageNginx(instance)
            ? await RunSystemPackageConfigurationTestAsync(cancellationToken)
            : await RunNginxAsync(instance.ExecutablePath, arguments, cancellationToken);
        if (result.Success) return null;
        logger.LogWarning("Nginx site configuration test failed. InstanceId={InstanceId}, Output={Output}", instance.Id, CommandOutputForLog(result.Output));
        return ConfigurationTestProblem(result.Output);
    }

    private static string ConfigurationTestProblem(string output) =>
        output.Contains("host not found in upstream", StringComparison.OrdinalIgnoreCase)
            ? "webserver.site_upstream_unresolvable"
            : "webserver.site_config_test_failed";

    private async Task<string?> ReloadAfterTestAsync(WebServerDto instance, CancellationToken cancellationToken, bool preserveUnverifiedReload = false,
        PublicationDraft? publication = null)
    {
        var testProblem = await TestConfigurationAsync(instance, cancellationToken);
        if (testProblem is not null) return testProblem;
        var running = await RunningAsync(instance, cancellationToken);
        if (running is null) return "webserver.site_reload_failed";
        if (!running.Value)
        {
            if (publication?.Before == null) return null;
            publication.Prepared = await StagePublicationAsync(instance, publication, false, cancellationToken);
            return publication.Prepared != null ? null : "webserver.site_save_failed";
        }
        if (UsesSystemPackageNginx(instance))
        {
            if (publication != null) return await ReloadPublicationAsync(instance, publication, cancellationToken);
            var helper = await RunSystemdNginxOperationAsync("reload", cancellationToken);
            if (preserveUnverifiedReload && helper.ProblemCode == PrivilegedProblemCode.RecoveryRequired)
                return UnverifiedSiteReload;
            if (!helper.Success) return ToWebServerProblem(helper.ProblemCode, "webserver.site_reload_failed");
            return null;
        }
        if (publication?.Before != null && WindowsManagedPublication(instance))
        {
            var pending = await StagePublicationAsync(instance, publication, false, cancellationToken,
                windowsReloadPending: true);
            if (pending == null) return "webserver.site_save_failed";
            publication.Prepared = pending;
            var reply = await RunNginxAsync(instance.ExecutablePath,
                ManagedArguments(GetManagedLayout(), ["-s", "reload"]), cancellationToken);
            if (!reply.Success) return UnverifiedSiteReload;
            var sealedGraph = pending with { WindowsReloadPending = false };
            await operations.PreparePublicationAsync(publication.Id, sealedGraph, CancellationToken.None);
            publication.Prepared = sealedGraph;
            return null;
        }
        var reloaded = (await RunNginxAsync(instance.ExecutablePath,
            instance.ManagementMode == WebServerManagementMode.Managed ? ManagedArguments(GetManagedLayout(), ["-s", "reload"]) : ["-s", "reload"], cancellationToken)).Success;
        if (reloaded) return null;
        logger.LogWarning("Nginx site configuration reload failed. InstanceId={InstanceId}", instance.Id);
        return "webserver.site_reload_failed";
    }

    private const string SiteOwnershipMarker = "# Managed by RelaxKonOS. Site: ";

    private static string RenderSiteConfiguration(WebServerSiteDto site, (string FullChainPath, string PrivateKeyPath)? certificatePaths)
        => RenderSiteConfiguration(site, certificatePaths, null);

    private static string RenderSiteConfiguration(WebServerSiteDto site, (string FullChainPath, string PrivateKeyPath)? certificatePaths, string? acmeChallengeRoot)
    {
        var bindings = site.Bindings;
        var serverNames = string.Join(' ', bindings.Select(binding => binding.Domain).Distinct(StringComparer.OrdinalIgnoreCase));
        var acmeLocation = string.IsNullOrWhiteSpace(acmeChallengeRoot) ? "" : $"\n    location ^~ /.well-known/acme-challenge/ {{\n        alias {NginxConfigPath(acmeChallengeRoot)}/;\n        default_type text/plain;\n    }}";
        var httpListens = bindings.Select(binding => binding.Port).Distinct()
            .Where(port => certificatePaths is null || port != 443)
            .SelectMany(port => RenderListeners(port, "", site.Ipv6Enabled)).ToList();
        var tlsListener = certificatePaths is null ? "" : $"{string.Join("\n    ", RenderListeners(443, "ssl http2", site.Ipv6Enabled))}\n    ssl_certificate {NginxConfigPath(certificatePaths.Value.FullChainPath)};\n    ssl_certificate_key {NginxConfigPath(certificatePaths.Value.PrivateKeyPath)};";
        if (site.RedirectHttpToHttps)
        {
            var redirect = httpListens.Count == 0 ? "" : $"server {{\n    {string.Join("\n    ", httpListens)}\n    server_name {serverNames};{acmeLocation}\n    location / {{ return 301 https://$host$request_uri; }}\n}}\n\n";
            return $"{SiteOwnershipMarker}{site.Id}\n{redirect}server {{\n    {tlsListener}\n    server_name {serverNames};\n    {RenderSiteBody(site)}\n}}\n";
        }
        var listens = httpListens;
        if (!string.IsNullOrWhiteSpace(tlsListener)) listens.Add(tlsListener);
        return $"{SiteOwnershipMarker}{site.Id}\nserver {{\n    {string.Join("\n    ", listens)}\n    server_name {serverNames};{acmeLocation}\n    {RenderSiteBody(site)}\n}}\n";
    }

    private static string RenderSiteBody(WebServerSiteDto site)
    {
        var routes = site.Routes.Select(route =>
        {
            var buffering = route.DisableBuffering ? "\n        proxy_request_buffering off;\n        proxy_buffering off;" : "";
            return $"location ^~ {route.Path} {{\n        proxy_pass {route.Upstream};\n        proxy_http_version 1.1;\n        proxy_set_header Upgrade $http_upgrade;\n        proxy_set_header Connection \"upgrade\";\n        proxy_set_header Host $host;\n        proxy_set_header X-Real-IP $remote_addr;\n        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;\n        proxy_set_header X-Forwarded-Proto $scheme;{buffering}\n    }}";
        });
        var fallback = site.RootPath is not null
            ? $"root {NginxConfigPath(site.RootPath)};\n    index index.html;\n    location / {{ try_files $uri $uri/ {(site.SpaFallback ? "/index.html" : "=404")}; }}"
            : site.Routes.Any(route => route.Path == "/") ? "" : "location / { return 404; }";
        return string.Join("\n    ", routes.Append(fallback).Where(part => !string.IsNullOrEmpty(part)));
    }

    private static IEnumerable<string> RenderListeners(int port, string parameters, bool ipv6Enabled)
    {
        var suffix = string.IsNullOrEmpty(parameters) ? ";" : $" {parameters};";
        yield return $"listen {port}{suffix}";
        if (ipv6Enabled) yield return $"listen [::]:{port}{suffix}";
    }

    private static string? GetSitesDirectory(WebServerDto instance)
    {
        if (instance.ConfigurationPath is null) return null;
        var confd = instance.ManagementMode == WebServerManagementMode.Managed
            ? Path.Combine(Path.GetDirectoryName(instance.ConfigurationPath)!, "conf.d")
            : FindOwnedIncludeDirectory(instance.ConfigurationPath);
        return confd is null ? null : Path.Combine(confd, "relaxkonos.d");
    }

    private static bool IsAcmeHttp01Enabled(string sitesDirectory)
    {
        var marker = Path.Combine(sitesDirectory, AcmeEnabledFileName);
        try { return File.Exists(marker) && !IsSymbolicLink(marker) && File.ReadAllText(marker) == OwnershipMarker + "\nACME HTTP-01 enabled.\n"; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static bool HasAcmeWebRoot(WebServerDto instance) => GetSitesDirectory(instance) is { } directory
        && !IsSymbolicLink(directory) && IsAcmeHttp01Enabled(directory);

    private async Task<bool> WriteNginxFileAsync(string path, string content, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
            return (await privilegedNginx.WriteManagedFileAsync(path, Encoding.UTF8.GetBytes(content), cancellationToken)).Success;
        await File.WriteAllTextAsync(path, content, new UTF8Encoding(false), cancellationToken);
        return true;
    }

    private async Task<bool> MoveNginxFileAsync(string source, string destination, bool overwrite, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
            return (await privilegedNginx.MoveManagedFileAsync(source, destination, overwrite, cancellationToken)).Success;
        File.Move(source, destination, overwrite);
        return true;
    }

    private async Task<bool> DeleteNginxFileAsync(string path, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
            return (await privilegedNginx.DeleteManagedFileAsync(path, cancellationToken)).Success;
        File.Delete(path);
        return true;
    }

    private static string ToSiteId(string name)
    {
        var slug = Regex.Replace(name.Trim().ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return string.IsNullOrEmpty(slug) ? $"site-{Guid.NewGuid():N}"[..13] : slug[..Math.Min(slug.Length, 60)];
    }

    private static bool IsRelaxKonOsSiteConfig(string path)
    {
        try { return File.Exists(path) && !IsSymbolicLink(path) && File.ReadLines(path).FirstOrDefault()?.StartsWith(SiteOwnershipMarker, StringComparison.Ordinal) == true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

}
