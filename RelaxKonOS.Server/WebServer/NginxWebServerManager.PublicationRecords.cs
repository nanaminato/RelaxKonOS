using static RelaxKonOS.Server.WebServer.Native.NginxFieldValidation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer.Native;
using RelaxKonOS.Server.Certificate;

namespace RelaxKonOS.Server.WebServer;

internal sealed partial class NginxWebServerManager
{
    internal sealed record PublicationFence(string Revision, Func<CancellationToken, Task<bool>> Authorized, Func<CancellationToken, Task> Begin, Guid? PublicationId = null);

    // Hold the same gate as site publication until the application catalog has committed.
    internal async Task<bool> WithDeploymentSiteAsync(string instanceId, string siteId, Func<WebServerSiteDto, bool> matches,
        Func<WebServerSiteDto, string, Task> accept, CancellationToken ct)
    {
        await IntegrationGate.WaitAsync(ct);
        try
        {
            string? revision;
            WebServerSiteDto? site;
            try
            {
                var layout = GetManagedLayout();
                var managed = InstanceId(layout.ExecutablePath) == instanceId && IsManagedInstallation(layout);
                var executable = managed ? layout.ExecutablePath
                    : FindNginxExecutables().SingleOrDefault(path => InstanceId(path) == instanceId);
                if (executable is null) return false;
                var instance = await DetectAsync(executable, managed ? WebServerManagementMode.Managed : null, ct, observeOnly: true);
                if (instance?.ManagementMode is not (WebServerManagementMode.Managed or WebServerManagementMode.Integrated))
                    return false;
                var records = await ReadSiteMetadataAsync(instance, ct);
                if (records.Any(s => s.Bindings.Any(b => b is null) || s.Routes.Any(r => r is null))) return false;
                site = records.SingleOrDefault(s => s.Id == siteId);
                if (site is null || !matches(site)
                    || FindRoutingConflict(records, site) != null) return false;
                revision = await PublicationRevisionAsync(instance, records, ct, observeOnly: true);
                if (revision is null) return false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                ct.ThrowIfCancellationRequested();
                return false;
            }
            ct.ThrowIfCancellationRequested();
            await accept(site, revision);
            return true;
        }
        finally { IntegrationGate.Release(); }
    }

    internal async Task<NginxPublicationRecords?> PublicationsAsync(string id, string actor, CancellationToken ct)
    {
        var instance = (await DiscoverAsync(ct)).SingleOrDefault(i => i.Id == id);
        if (instance?.ManagementMode is not (WebServerManagementMode.Managed or WebServerManagementMode.Integrated))
            return null;
        await IntegrationGate.WaitAsync(ct);
        try
        {
            var records = await ReadSiteMetadataAsync(instance, ct);
            var revision = await PublicationRevisionAsync(instance, records, ct, observeOnly: true);
            return new(records, revision) { PendingOperationId = await operations.PendingPublicationAsync(id, actor, ct) };
        }
        finally { IntegrationGate.Release(); }
    }

    internal async Task<NginxPublicationReceipt?> AcknowledgePublicationAsync(string id, Guid operationId,
        string actor, string revision, Func<CancellationToken, Task<bool>> authorized, CancellationToken ct)
    {
        var instance = (await DiscoverAsync(ct)).SingleOrDefault(i => i.Id == id);
        if (instance?.ManagementMode is not (WebServerManagementMode.Managed or WebServerManagementMode.Integrated))
            return null;
        await IntegrationGate.WaitAsync(ct);
        try
        {
            async Task RequireCurrentAsync(CancellationToken token)
            {
                var records = await ReadSiteMetadataAsync(instance, token);
                if (revision != await PublicationRevisionAsync(instance, records, token, observeOnly: true))
                    throw new WebServerSiteConflictException("webserver.site_changed");
                if (!await authorized(token)) throw new UnauthorizedAccessException();
            }
            await RequireCurrentAsync(ct);
            return await operations.AcknowledgePublicationAsync(id, operationId, actor, RequireCurrentAsync, ct);
        }
        finally { IntegrationGate.Release(); }
    }

    internal async Task<(string Id, string Name)?> ValidatePublicationAsync(string id, NginxPublicationIntent intent,
        CancellationToken ct)
    {
        var instance = (await DiscoverAsync(ct)).SingleOrDefault(i => i.Id == id);
        if (instance?.ManagementMode is not (WebServerManagementMode.Managed or WebServerManagementMode.Integrated))
            return null;
        await IntegrationGate.WaitAsync(ct);
        try
        {
            var records = await ReadSiteMetadataAsync(instance, ct);
            if (intent.ExpectedRevision == null || intent.ExpectedRevision != await PublicationRevisionAsync(instance, records, ct))
                throw new WebServerSiteConflictException("webserver.site_changed");
            if (intent.Definition is { } definition)
            {
                if (!TryNormalizeSite(instance, definition, out var candidate, out var problem))
                    throw new WebServerSiteValidationException(problem);
                WebServerSiteConcurrency.RequireCurrent(records.SingleOrDefault(s => s.Id == candidate.Id), definition.ExpectedUpdatedAt);
                if (FindRoutingConflict(records, candidate) != null)
                    throw new WebServerSiteConflictException("webserver.site_binding_conflict");
                return (candidate.Id, candidate.Name);
            }
            var found = records.SingleOrDefault(s => s.Id == intent.WithdrawId);
            WebServerSiteConcurrency.RequireCurrent(found, intent.WithdrawUpdatedAt);
            return (found!.Id, found.Name);
        }
        finally { IntegrationGate.Release(); }
    }

    private async Task RequirePublicationAsync(WebServerDto instance, IReadOnlyList<WebServerSiteDto> records,
        PublicationFence fence, CancellationToken ct)
    {
        if (await PublicationRevisionAsync(instance, records, ct) != fence.Revision)
            throw new WebServerSiteConflictException("webserver.site_changed");
        if (!await fence.Authorized(ct)) throw new UnauthorizedAccessException();
    }

    private async Task<bool> MatchesRecordAsync(string directory, WebServerSiteDto record, CancellationToken ct)
    {
        var paths = await ResolveSiteCertificatePathsAsync(record, ct);
        if (record.HttpsEnabled && paths == null) return false;
        var challenge = record.AcmeHttp01 || IsAcmeHttp01Enabled(directory) ? webRootChallenges.RootPath : null;
        return await MatchesSiteConfigAsync(Path.Combine(directory, record.Id + ".conf"),
            RenderSiteConfiguration(record, paths, challenge), ct);
    }

    private async Task<string?> PublicationRevisionAsync(WebServerDto instance, IReadOnlyList<WebServerSiteDto> records,
        CancellationToken ct, bool observeOnly = false, IReadOnlyDictionary<string, string>? routeBackups = null,
        OriginalConfiguration? original = null)
    {
        try
        {
            if (GetSitesDirectory(instance) is not { } directory || instance.ConfigurationPath is not { } entry
                || Path.GetDirectoryName(instance.ExecutablePath) is not { } bin
                || await operations.HasPendingConfigurationBarrierAsync(instance.Id, ct, observeOnly)) return null;
            var anchor = Path.Combine(Path.GetDirectoryName(directory)!, OwnedFileName);
            var binary = new NginxDirectorySource([bin]);
            var executable = binary.Identify(instance.ExecutablePath);
            var source = new NginxDirectorySource([Path.GetDirectoryName(entry)!]);
            var reader = new NginxConfigurationReader(original == null ? source : new OriginalSource(source, original),
                TimeProvider.System);
            var stamp = instance.Id + "." + executable;
            var graph = await reader.ReadGraphAsync(stamp, entry, ct);
            var enabled = IsAcmeHttp01Enabled(directory);
            var expected = new Dictionary<string, string>(StringComparer.Ordinal);
            var versions = new Dictionary<Guid, string>();
            foreach (var record in records)
            {
                if (record.HttpsEnabled && record.CertificateId is { } id)
                {
                    var certificate = await certificates.GetAsync(id, ct);
                    if (certificate is null || CertificateUsagePolicy.Problem(certificate, DateTimeOffset.UtcNow) is not null
                        || certificate.Domains is null || record.Bindings.Any(b => !CertificateUsagePolicy.Covers(certificate.Domains, b.Domain))
                        || !versions.TryAdd(id, certificate.Version) && versions[id] != certificate.Version) return null;
                }
                var paths = await ResolveSiteCertificatePathsAsync(record, ct);
                if (record.HttpsEnabled && paths == null) return null;
                var challenge = record.AcmeHttp01 || enabled ? webRootChallenges.RootPath : null;
                var file = Path.Combine(directory, record.Id + ".conf");
                if (!IsAbsent(file + ".cleanup.rollback")) return null;
                var backup = file + ".rollback";
                if (routeBackups != null && routeBackups.TryGetValue(file, out var before))
                {
                    if (IsSymbolicLink(backup) || !await MatchesSiteConfigAsync(backup, before, ct)) return null;
                }
                else if (!IsAbsent(backup)) return null;
                expected.Add(file, RenderSiteConfiguration(record, paths, challenge));
            }

            var initial = instance.ManagementMode == WebServerManagementMode.Managed && IsAbsent(anchor)
                && records.Count == 0 && (IsAbsent(directory) || (await source.MatchAsync(Path.Combine(directory, "*.conf"), 512, ct)).Paths.Count == 0);
            if (!initial)
            {
                var expectedAnchor = Encoding.UTF8.GetBytes(AnchorContent(directory));
                var file = await source.ReadAsync(anchor, expectedAnchor.Length, ct);
                if (!file.Bytes.Span.SequenceEqual(expectedAnchor)) return null;
            }
            if (!PublicationGraphMatches(graph, directory, anchor, expected, initial, ct)
                || (await reader.ReadGraphAsync(stamp, entry, ct)).Revision != graph.Revision
                || binary.Identify(instance.ExecutablePath) != executable) return null;
            foreach (var (id, version) in versions)
                if ((await certificates.GetAsync(id, ct))?.Version != version) return null;
            var revision = JsonSerializer.SerializeToUtf8Bytes(new { graph.Revision, instance.ManagementMode, enabled, records });
            if (versions.Count != 0)
                revision = JsonSerializer.SerializeToUtf8Bytes(new { revision, versions });
            return Convert.ToHexStringLower(SHA256.HashData(revision));
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    internal static bool PublicationGraphMatches(NginxGraph graph, string directory, string anchor,
        IReadOnlyDictionary<string, string> expected, bool initial, CancellationToken ct)
    {
        if (graph.Outcome != ObservationOutcome.Complete || graph.Revision == null) return false;
        var projection = NginxSiteProjection.From(graph, ct);
        if (projection.Outcome != ObservationOutcome.Complete) return false;
        var parent = Path.Combine(Path.GetDirectoryName(directory)!, "*.conf");
        var anchors = graph.Edges.Where(e => e.InHttp && e.Pattern == parent).ToArray();
        if (anchors is not [var outer]) return false;
        if (initial) return expected.Count == 0 && !outer.Matches.Contains(anchor);
        var edges = graph.Edges.Where(e => e.Pattern == Path.Combine(directory, "*.conf")).ToArray();
        if (!outer.Matches.Contains(anchor) || edges is not [{ InHttp: true } sites]
            || sites.Matches.Count != expected.Count || sites.Matches.Any(path => !expected.ContainsKey(path))) return false;
        var matched = new HashSet<string>(StringComparer.Ordinal);
        bool Inspect(IEnumerable<NginxNode> nodes)
        {
            foreach (var node in nodes)
            {
                ct.ThrowIfCancellationRequested();
                var origin = node.Origin;
                if (expected.TryGetValue(origin.Path, out var content) && matched.Add(origin.Path)
                    && !origin.Syntax.Source.Span.SequenceEqual(Encoding.UTF8.GetBytes(content))) return false;
                if (node.Children != null && !Inspect(node.Children)) return false;
            }
            return true;
        }
        return Inspect(graph.Nodes) && matched.Count == expected.Count;
    }
}
