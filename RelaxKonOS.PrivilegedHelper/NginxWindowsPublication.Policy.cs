using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.PrivilegedHelper;

[SupportedOSPlatform("windows")]
internal static partial class NginxWindowsPublication
{
    private sealed record Grant(string Stamp, string Binary, NginxStaticSitePolicy Policy,
        NginxStaticSitePolicy.Selection Offer, NginxFileImage Original,
        uint? Master, NginxStaticSitePolicy.Probes? Probes, string? TlsDirectory, string? TlsStamp);
    private sealed record Plan(Grant Grant, NginxPlannedChange Change, NginxDirectorySource Source,
        string? Worker);
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<Grant> AuthorizeAsync(NginxNativeInventory.WindowsCandidate candidate,
        NginxGraph graph, WindowsManagedRuntimePolicy runtimes, CancellationToken ct)
    {
        var (instance, configs) = candidate;
        var online = candidate.IndependentMaster != null;
        if (instance is not { Prefix: { } root, Diverged: false }
            || root.Equals(Path.TrimEndingDirectorySeparator(runtimes.NginxRoot), StringComparison.OrdinalIgnoreCase)
            || (online ? instance.Evidence is not [{ Kind: NginxEvidenceKind.MasterProcess }]
                : instance.Evidence is not [{ Kind: NginxEvidenceKind.Service }, { Kind: NginxEvidenceKind.StoppedService }]))
            throw new UnauthorizedAccessException();
        var definition = instance.Evidence[0];
        if (definition.Arguments is not ["-p", _, "-c", "conf/nginx.conf"]
            || instance.Entry != Path.Combine(root, "conf", "nginx.conf")
            || definition.Executable != Path.Combine(root, "nginx.exe")
            || graph is not { Outcome: ObservationOutcome.Complete, Revision: not null, Edges.Count: 0, FileIdentities.Count: 1 })
            throw new UnauthorizedAccessException();
        using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\nginx");
        if (online ? service != null : service?.GetValue("Start") is not 4) throw new UnauthorizedAccessException();
        var file = Path.Combine(root, "conf", "relaxkonos-publish.json");
        var policyFile = await configs.ReadAsync(file, 8192, ct);
        WindowsModuleHostSecurity.RequireProtected(file);
        WindowsModuleHostSecurity.RequireProtected(instance.Entry);
        WindowsModuleHostSecurity.RequireProtected(definition.Executable);
        VerifyPrivate(Recovery, true);
        var policy = NginxStaticSitePolicy.Read(policyFile.Bytes.Span);
        if (!NginxListener.IsLocal(policy.ListenAddress)) throw new UnauthorizedAccessException();
        var original = await configs.CaptureAsync(instance.Entry, ct);
        if (original.Bytes.Length > 256 * 1024 || graph.Nodes.Count == 0 ||
            original.Identity != graph.FileIdentities.Single() ||
            !original.Bytes.AsSpan().SequenceEqual(graph.Nodes[0].Origin.Syntax.Source.Span))
            throw new InvalidOperationException();
        using var binary = File.OpenRead(definition.Executable);
        if (binary.Length is <= 0 or > 64 * 1024 * 1024 ||
            Convert.ToHexStringLower(await SHA256.HashDataAsync(binary, ct)) != policy.ExecutableSha256)
            throw new UnauthorizedAccessException();
        var stamp = Hash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            // Live process identity is separately bound by the snapshot and preview.
            // Retain the verified executable identity, arguments and prefix across restarts.
            Stamp = online ? Hash(JsonSerializer.SerializeToUtf8Bytes(new
            {
                Environment.MachineName, definition.Origin, definition.Executable, definition.Arguments,
                instance.Prefix, instance.Entry
            })) : instance.Stamp,
            policyFile.PathStamp, Policy = Hash(policyFile.Bytes.Span),
            original.Identity, original.Security, Target = original.PathStamp
        }));
        NginxStaticSitePolicy.Probes? probes = null;
        if (online)
        {
            var reloadFile = Path.Combine(root, "conf", "relaxkonos-reload.json");
            var consent = await configs.ReadAsync(reloadFile, 1024, ct);
            WindowsModuleHostSecurity.RequireProtected(reloadFile);
            probes = NginxStaticSitePolicy.ReadProbes(consent.Bytes.Span);
            stamp = Hash(JsonSerializer.SerializeToUtf8Bytes(new { stamp, consent.PathStamp, Reload = Hash(consent.Bytes.Span) }));
        }
        var tlsDirectory = probes?.Tls == null ? null : Path.Combine(root, "conf", "tls").Replace('\\', '/');
        var offer = policy.Inspect(original.Bytes, ct, tlsDirectory, probes?.Tls?.AlternateSha256 != null);
        using var tls = probes?.Tls is { } leaves ? TlsFiles.OpenPairSet(tlsDirectory!, leaves, policy, offer, ct) : null;
        if (tls != null) stamp = NginxStaticSitePolicy.BindTls(stamp, tls.Stamp);
        return new(stamp, definition.Executable, policy, offer, original, candidate.IndependentMaster, probes,
            tlsDirectory, tls?.Stamp);
    }

    internal static async Task<WebServerSiteObservation> OfferAsync(NginxNativeInventory.WindowsCandidate candidate,
        NginxGraph graph, WindowsManagedRuntimePolicy runtimes, WebServerSiteObservation view, NginxSiteWriter writer, CancellationToken ct)
    {
        if (view.Revision == null || view.Items.Count != 2) return view;
        try
        {
            var grant = await AuthorizeAsync(candidate, graph, runtimes, ct);
            if (grant.Master != null && !NginxWindowsWorker.CanReload(grant.Offer.WorkerCount)) return view;
            var items = view.Items.ToArray();
            var actions = items[1].Actions.ToList();
            if (grant.Probes is { } probes)
            {
                using var live = new Live(grant, probes.Checks(grant.Policy, grant.Offer, NginxStaticEdit.ServerName), ct);
                if (grant.Offer.NextSlot != null)
                {
                    var field = writer.CertificateRef(items[1].SiteRef, grant.Stamp + live.Generation);
                    items[1] = items[1] with { Certificate = new(field, grant.Offer.Slot, false, false) };
                    actions.Add(new("previewCertificate", ActionAvailability.Allowed, null));
                }
            }
            actions.Add(new("previewName", ActionAvailability.Allowed, null));
            if (grant.Offer.NextPort != null) actions.Add(new("previewPort", ActionAvailability.Allowed, null));
            if (grant.Policy.AllowNamePort) actions.Add(new("previewNamePort", ActionAvailability.Allowed, null));
            items[1] = items[1] with { Actions = actions };
            return view with { Items = items };
        }
        catch (Exception e) when (!ct.IsCancellationRequested && (NginxNativeInventory.Unavailable(e) || e is JsonException))
        { return view; }
    }

    private static async Task<Plan> EvaluateAsync(WindowsManagedRuntimePolicy runtimes, NginxNativeCommand command,
        string scope, CancellationToken ct)
    {
        var issues = new HashSet<string>();
        var candidates = await NginxNativeInventory.WindowsCandidatesAsync(runtimes, issues, ct);
        if (candidates.Count != 1 || issues.Count != 0) throw new InvalidOperationException();
        var (instance, configs) = candidates[0];
        var key = Convert.FromHexString(scope);
        var writer = new NginxSiteWriter(key, TimeProvider.System);
        if (writer.InstanceRef(instance) != command.InstanceRef) throw new InvalidOperationException();
        var graph = await new NginxConfigurationReader(configs, TimeProvider.System)
            .ReadGraphAsync(instance.Stamp, instance.Entry, ct);
        var intent = command.Intent!;
        if (graph.Revision == null || writer.Revision(instance, graph.Revision) != intent.ExpectedRevision)
            throw new InvalidOperationException();
        var grant = await AuthorizeAsync(candidates[0], graph, runtimes, ct);
        if (grant.Master != null && !NginxWindowsWorker.CanReload(grant.Offer.WorkerCount))
            throw new UnauthorizedAccessException();
        var target = writer.Project(instance, graph, ct).Items[1];
        var kind = NginxStaticSitePolicy.EditFor(intent);
        if (intent.SiteRef != target.SiteRef || kind == NginxStaticEdit.NameAndPort && !grant.Policy.AllowNamePort ||
            !intent.Changes!.All(edit => edit.Kind switch
            {
                SiteFieldKind.ServerName => edit.FieldRef == target.Names.Single().FieldRef && edit.Name == grant.Offer.NextName,
                SiteFieldKind.Certificate => grant.Offer.NextSlot != null && edit.CertificateSlot == grant.Offer.NextSlot,
                SiteFieldKind.ListenPort => edit.FieldRef == target.Listeners.Single().FieldRef && edit.Port == grant.Offer.NextPort,
                _ => false
            })) throw new UnauthorizedAccessException();
        var summary = ObservationSummary.Create(DateTimeOffset.UtcNow, [new("nginx.instances", ObservationSourceStatus.Succeeded, [])]);
        var coverage = NginxFileCoverage.Build(new(summary, [instance]), new Dictionary<string, NginxGraph>
            { [instance.Stamp] = graph }, instance, ct) ?? throw new InvalidOperationException();
        var checks = grant.Probes?.Checks(grant.Policy, grant.Offer, kind) ?? [];
        using var live = grant.Master == null ? null : new Live(grant, checks, ct);
        var generation = live?.Generation;
        if (live != null && !await live.VerifyAsync(true, ct)) throw new InvalidOperationException();
        var permission = new NginxEditGrant(grant.Stamp + generation, coverage, live != null, checks,
            new Dictionary<string, NginxDirectoryBinding>(), _ => false, _ => false)
        {
            AuthorizedAddress = grant.Policy.ListenAddress,
            VerifiedTlsRevision = grant.TlsStamp != null ? graph.Revision : null,
            Certificate = kind == NginxStaticEdit.Certificate
                ? grant.Offer.Switch(target.SiteRef, grant.TlsDirectory!) : null
        };
        var plan = await new NginxPlanBuilder(writer, TimeProvider.System,
            HMACSHA256.HashData(key, "nginx.site.review.v1"u8))
            .PlanAsync(instance, configs, permission, intent, command.ReviewId, ct);
        var candidate = grant.Policy.Inspect(plan.Patch.Candidate, ct, grant.TlsDirectory, grant.Offer.NextSlot != null);
        if (candidate.WorkerCount != grant.Offer.WorkerCount ||
            candidate.Name != (kind is NginxStaticEdit.ServerName or NginxStaticEdit.NameAndPort ? grant.Offer.NextName : grant.Offer.Name) ||
            candidate.Port != (kind is NginxStaticEdit.ListenPort or NginxStaticEdit.NameAndPort ? grant.Offer.NextPort : grant.Offer.Port) ||
            candidate.Slot != (kind == NginxStaticEdit.Certificate ? grant.Offer.NextSlot : grant.Offer.Slot))
            throw new InvalidOperationException();
        return new(grant, plan, configs, generation);
    }
}
