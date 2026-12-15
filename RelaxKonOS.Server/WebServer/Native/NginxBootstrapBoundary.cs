using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.Server.WebServer.Native;

// Additional guard for the existing, explicitly authorized first-site operation. No grant is
// inferred from the configuration. The caller still verifies the anchor, content and operation receipt.
internal static class NginxBootstrapBoundary
{
    internal static async Task<string?> RevisionAsync(WebServerDto instance, string directory,
        string? expectedTemporarySite, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (instance.ConfigurationPath is not { } entry || Path.GetDirectoryName(entry) is not { } root
            || Path.GetDirectoryName(instance.ExecutablePath) is not { } bin) return null;
        try
        {
            var binary = new NginxDirectorySource([bin]);
            var exe = binary.Identify(instance.ExecutablePath);
            var source = new NginxDirectorySource([root]);
            var graph = await new NginxConfigurationReader(source, TimeProvider.System)
                .ReadGraphAsync(instance.Id + "." + exe, entry, ct);
            if (exe != binary.Identify(instance.ExecutablePath)) return null;
            return Verify(graph, directory, expectedTemporarySite, ct);
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    internal static string? Verify(NginxGraph graph, string directory, string? expectedTemporarySite, CancellationToken ct)
    {
        if (graph.Outcome != ObservationOutcome.Complete || graph.Revision == null) return null;
        var projection = NginxSiteProjection.From(graph, ct);
        if (projection.Outcome != ObservationOutcome.Complete) return null;
        var pattern = Path.Combine(directory, "*.conf");
        var targets = graph.Edges.Where(e => e.Pattern == pattern).ToArray();
        if (targets is not [{ InHttp: true } target]) return null;
        if (expectedTemporarySite == null)
            return projection.Sites.Count == 0 && target.Matches.Count == 0 ? graph.Revision : null;
        return target.Matches is [var matched] && matched == expectedTemporarySite
            && projection.Sites is [var only] && only.Block.Origin.Path == expectedTemporarySite
            ? graph.Revision : null;
    }
}
