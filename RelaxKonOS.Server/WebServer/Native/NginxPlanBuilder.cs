using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.Server.WebServer.Native;

// Rebuild this grant from the current authorization, full reverse index and execution plan on
// every call. The client cannot supply a filename, ownership claim, validation plan or byte span.
internal sealed record NginxEditGrant(string Stamp, NginxFileCoverage Coverage, bool RequiresReload,
    IReadOnlyList<NginxRouteCheck> Checks,
    IReadOnlyDictionary<string, NginxDirectoryBinding> Directories, Func<string, bool> AllowsUpstream, Func<NginxHttpSite, bool> MayDelete)
{
    internal string? AuthorizedAddress { get; init; }
    internal string? VerifiedTlsRevision { get; init; }
    internal NginxCertificateSwitch? Certificate { get; init; }
}
internal sealed record NginxCertificateSwitch(string SiteRef, string Before, string After,
    string OriginalChain, string OriginalKey, string ReplacementChain, string ReplacementKey);

internal sealed record NginxGraphBinding(string InstanceStamp, string Entry, string CandidateRevision);
internal sealed record NginxPlannedChange(NginxDocumentPatch Patch, SiteChangePreview Preview, string GraphRevision,
    IReadOnlyList<NginxRouteCheck> Checks, IReadOnlyList<NginxDirectoryBinding> Directories, NginxGraphBinding Graph);

internal sealed record NginxDirectoryBinding(string Path, string Stamp, DateTimeOffset ExpiresAtUtc);

internal sealed class NginxPlanBuilder(NginxSiteWriter presenter, TimeProvider clock, byte[] key)
{
    internal async Task<NginxPlannedChange> PlanAsync(NginxInstance instance,
        INginxSource source, NginxEditGrant grant, SiteChangeIntent intent, string? reviewId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!intent.IsValid()) throw new ArgumentException("nginx.intent");
        if (instance.Diverged || instance.Prefix == null || string.IsNullOrEmpty(grant.Stamp)
            || instance.ProcessState == WebServerProcessState.Unknown
            || grant.RequiresReload != (instance.ProcessState == WebServerProcessState.Running))
            throw new UnauthorizedAccessException();
        var checks = grant.Checks.ToArray();
        if (grant.RequiresReload ? !NginxRouteChecks.Valid(checks) : checks.Length != 0)
            throw new UnauthorizedAccessException();
        var instanceRef = presenter.InstanceRef(instance);
        var reader = new NginxConfigurationReader(source, clock);
        var graph = await reader.ReadGraphAsync(instance.Stamp, instance.Entry, ct);
        if (graph.Outcome != ObservationOutcome.Complete || graph.Revision == null ||
            presenter.Revision(instance, graph.Revision) != intent.ExpectedRevision)
            throw new InvalidOperationException("nginx.changed");
        if (grant.AuthorizedAddress is { } address && (!intent.IsStaticUpdate() || !NginxListener.IsLocal(address)
            || checks.Any(check => check.Address != address))) throw new UnauthorizedAccessException();
        var tls = grant.VerifiedTlsRevision != null;
        if (tls && (grant.VerifiedTlsRevision != graph.Revision || !intent.IsStaticUpdate()))
            throw new UnauthorizedAccessException();
        var projection = NginxSiteProjection.From(graph, ct, allowStaticTls: tls, authorizedAddress: grant.AuthorizedAddress);
        if (projection.Outcome != ObservationOutcome.Complete) throw new InvalidOperationException("nginx.incomplete");
        var rows = presenter.Project(instance, graph, ct).Items;
        var directories = new List<NginxDirectoryBinding>();
        string Resolve(string reference)
        {
            if (!grant.Directories.TryGetValue(reference, out var binding) || binding.ExpiresAtUtc <= clock.GetUtcNow())
                throw new UnauthorizedAccessException();
            directories.Add(binding);
            return binding.Path;
        }
        void RequireExclusive(NginxOrigin file)
        {
            if (grant.Coverage.InstanceStamp != instance.Stamp || grant.Coverage.GraphRevision != graph.Revision
                || !grant.Coverage.ExclusiveFiles.Contains(file.Identity)) throw new UnauthorizedAccessException();
        }

        NginxDocumentPatch patch;
        int first, last, selected = -1;
        var differences = new List<SiteChangeDifference>();
        if (intent.Kind == SiteChangeKind.Create)
        {
            if (intent.CreateTargetRef != presenter.CreateTarget(instance, graph.Revision)
                || graph.Nodes.Where(n => n.Directive.Name.Value == "http").ToArray() is not [var http]
                || http.Origin.Path != instance.Entry) throw new InvalidOperationException("nginx.invalid_target");
            RequireExclusive(http.Origin);
            var create = intent.NewSite!;
            patch = NginxDocumentPatch.Create(http, create.Name, create.Port, Resolve(create.RootRef), ct);
            first = last = http.Directive.End - 1;
            differences.Add(new("ServerName", null, create.Name, false));
            differences.Add(new("ListenPort", null, NginxDocumentPatch.Port(create.Port), false));
            differences.Add(new("Root", null, null, true));
        }
        else
        {
            for (var i = 0; i < rows.Count; i++)
                if (rows[i].SiteRef == intent.SiteRef) { selected = i; break; }
            if (selected < 0) throw new InvalidOperationException("nginx.changed");
            var site = projection.Sites[selected];
            RequireExclusive(site.Block.Origin);
            if (site.ReadOnlyReasons.Count != 0) throw new UnauthorizedAccessException();
            if (intent.Kind == SiteChangeKind.Delete)
            {
                if (!grant.MayDelete(site)) throw new UnauthorizedAccessException();
                patch = NginxDocumentPatch.Delete(site, ct);
                first = site.Block.Directive.Name.Start;
                last = site.Block.Directive.End;
                differences.Add(new("Delete", null, null, true));
            }
            else if (intent.Changes is [{ Kind: SiteFieldKind.Certificate } certificateChange])
            {
                if (!tls || grant.Certificate is not { } pair || pair.SiteRef != intent.SiteRef ||
                    certificateChange.FieldRef != presenter.CertificateRef(pair.SiteRef, grant.Stamp) ||
                    certificateChange.CertificateSlot != pair.After || (pair.Before, pair.After) is not (("primary", "alternate") or ("alternate", "primary")) ||
                    grant.RequiresReload && checks.Count(c => c.CertificateOnly) != 1)
                    throw new UnauthorizedAccessException();
                (patch, first, last) = NginxDocumentPatch.SwitchCertificate(site, pair, ct);
                differences.Add(new("Certificate", pair.Before, pair.After, false));
            }
            else
            {
                var row = rows[selected];
                var replacements = new List<NginxReplacement>();
                foreach (var change in intent.Changes!)
                {
                    int Find(IReadOnlyList<WebServerSiteField> fields)
                    {
                        for (var i = 0; i < fields.Count; i++)
                            if (fields[i].FieldRef == change.FieldRef && !fields[i].IsIncluded && !fields[i].IsInherited)
                                return i;
                        throw new InvalidOperationException("nginx.invalid_field");
                    }
                    replacements.Add(change.Kind switch
                    {
                        SiteFieldKind.ListenPort => NginxDocumentPatch.ChangePort(
                            site.Listeners[Find(row.Listeners)].Directive.Arguments[0], change.Port!.Value),
                        SiteFieldKind.ServerName => new(site.Names.SelectMany(n => n.Directive.Arguments).ElementAt(Find(row.Names)),
                            NginxDocumentPatch.Domain(change.Name!)),
                        SiteFieldKind.Root => new(site.Roots[Find(row.Roots)].Directive.Arguments.Single(),
                            NginxDocumentPatch.Root(Resolve(change.RootRef!))),
                        SiteFieldKind.ProxyPass when grant.AllowsUpstream(change.Upstream!) =>
                            new(site.Locations[Find(row.Locations)].Children!.Single().Directive.Arguments.Single(),
                                NginxDocumentPatch.Upstream(change.Upstream!)),
                        _ => throw new UnauthorizedAccessException()
                    });
                    var replacement = replacements[^1];
                    var visible = change.Kind == SiteFieldKind.ListenPort
                        || change.Kind == SiteFieldKind.ServerName && row.Names[Find(row.Names)].Value != null;
                    differences.Add(new(change.Kind.ToString(), visible ? replacement.Word.Value : null,
                        visible ? replacement.Value : null, !visible));
                }
                patch = NginxDocumentPatch.Update(site, replacements, ct);
                first = replacements.Min(r => r.Word.Start);
                last = replacements.Max(r => r.Word.End);
            }
        }

        var overlay = new Overlay(source, patch);
        var candidate = await new NginxConfigurationReader(overlay, clock).ReadGraphAsync(instance.Stamp, instance.Entry, ct);
        var projected = NginxSiteProjection.From(candidate, ct, allowStaticTls: tls, authorizedAddress: grant.AuthorizedAddress);
        var delta = intent.Kind switch { SiteChangeKind.Create => 1, SiteChangeKind.Delete => -1, _ => 0 };
        if (projected.Outcome != ObservationOutcome.Complete || candidate.Revision == null
            || tls && projected.Sites.Any(s => !s.ExplicitTls || s.ReadOnlyReasons.Count != 0)
            || projected.Sites.Count != projection.Sites.Count + delta)
            throw new InvalidOperationException("nginx.unexpected_diff");
        if (intent.Kind != SiteChangeKind.Delete)
            RejectCollision(projected.Sites, selected < 0 ? projected.Sites.Count - 1 : selected);
        if ((await reader.ReadGraphAsync(instance.Stamp, instance.Entry, ct)).Revision != graph.Revision)
            throw new InvalidOperationException("nginx.changed");

        var now = clock.GetUtcNow();
        var expiry = now.AddMinutes(5).ToUnixTimeSeconds();
        foreach (var directory in directories) expiry = Math.Min(expiry, directory.ExpiresAtUtc.ToUnixTimeSeconds());
        var maximumExpiry = expiry;
        if (expiry <= now.ToUnixTimeSeconds()) throw new InvalidOperationException("nginx.expired_directory");
        if (reviewId != null && (reviewId.Length != 83 || !reviewId.StartsWith("nr_", StringComparison.Ordinal)
            || !long.TryParse(reviewId.AsSpan(3, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out expiry)
            || expiry <= now.ToUnixTimeSeconds() || expiry > maximumExpiry))
            throw new InvalidOperationException("nginx.expired_review");
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            instanceRef, grant.Stamp, grant.Coverage.InventoryStamp, grant.RequiresReload, checks, directories, intent, expiry, graph.Revision, Candidate = candidate.Revision,
            patch.Origin.Identity, first, last
        });
        var token = $"nr_{expiry:x16}" + Convert.ToHexStringLower(HMACSHA256.HashData(key, payload));
        if (reviewId != null && !CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(token), System.Text.Encoding.UTF8.GetBytes(reviewId)))
            throw new InvalidOperationException("nginx.review_changed");
        int Line(int offset) => 1 + patch.Origin.Syntax.Source.Span[..offset].Count((byte)'\n');
        ct.ThrowIfCancellationRequested();
        return new(patch, new(token, DateTimeOffset.FromUnixTimeSeconds(expiry), intent.ExpectedRevision!,
            Line(first), Line(last), differences, grant.RequiresReload), graph.Revision, Array.AsReadOnly(checks), directories.AsReadOnly(),
            new(instance.Stamp, instance.Entry, candidate.Revision));
    }

    private static void RejectCollision(IReadOnlyList<NginxHttpSite> sites, int selected)
    {
        var target = sites[selected];
        string[] Names(NginxHttpSite site) => site.Names.SelectMany(n => n.Directive.Arguments)
            .Select(a => a.Value.TrimEnd('.')).DefaultIfEmpty("").ToArray();
        var names = Names(target);
        static int Port(NginxNode listener)
        {
            if (listener.Directive.Arguments.Count == 0) throw new InvalidOperationException("nginx.unknown_routing");
            var address = listener.Directive.Arguments[0].Value;
            if (!ushort.TryParse(address.AsSpan(address.LastIndexOf(':') + 1), NumberStyles.None,
                CultureInfo.InvariantCulture, out var port) || port == 0)
                throw new InvalidOperationException("nginx.unknown_routing");
            return port;
        }
        var ports = target.Listeners.Select(Port).DefaultIfEmpty(80).ToHashSet();
        if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            throw new InvalidOperationException("nginx.conflict");
        foreach (var other in sites)
        {
            if (ReferenceEquals(other, target)) continue;
            var otherNames = Names(other);
            if (otherNames.Any(n => n.Contains('*') || n.StartsWith('~') || n.Contains('$')))
                throw new InvalidOperationException("nginx.unknown_routing");
            if (!otherNames.Intersect(names, StringComparer.OrdinalIgnoreCase).Any()) continue;
            if (other.Listeners.Select(Port).DefaultIfEmpty(80).Any(ports.Contains))
                throw new InvalidOperationException("nginx.conflict");
        }
    }

    internal sealed class Overlay(INginxSource source, NginxDocumentPatch patch) : INginxSource
    {
        public async ValueTask<NginxFile> ReadAsync(string path, int remainingBytes, CancellationToken ct)
        {
            if (path != patch.Origin.Path) return await source.ReadAsync(path, remainingBytes, ct);
            if (patch.Candidate.Length > remainingBytes) throw new InvalidDataException();
            var actual = await source.ReadAsync(path, patch.Origin.Syntax.Source.Length, ct);
            if (actual.Identity != patch.Origin.Identity || !actual.Bytes.Span.SequenceEqual(patch.Origin.Syntax.Source.Span))
                throw new IOException("Configuration changed.");
            return actual with { Bytes = patch.Candidate };
        }

        public ValueTask<NginxMatches> MatchAsync(string pattern, int remainingEntries, CancellationToken ct) =>
            source.MatchAsync(pattern, remainingEntries, ct);
    }
}
