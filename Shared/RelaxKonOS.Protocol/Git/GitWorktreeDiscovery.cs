using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Git;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GitDiscoverRequest([property: JsonRequired] IReadOnlyList<string> Roots,
    [property: JsonRequired] int MaxDepth, string? Cursor = null);

public sealed record GitWorktreeCandidate([property: JsonRequired] string RootPath,
    [property: JsonRequired] string DisplayName);

public sealed record GitDiscoveryPage([property: JsonRequired] Observation<GitWorktreeCandidate> Observation,
    string? NextCursor) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Observation != null && Observation.Items.Count <= 50
            && Observation.Items.All(item => !string.IsNullOrWhiteSpace(item.RootPath)
                && !string.IsNullOrWhiteSpace(item.DisplayName))
            && (NextCursor is null || NextCursor is { Length: 53 } && NextCursor.StartsWith("scan_", StringComparison.Ordinal)
                && NextCursor.AsSpan(5).IndexOfAnyExcept("0123456789abcdef") < 0
                && Observation.Summary.Outcome == ObservationOutcome.Partial));
    }
}
