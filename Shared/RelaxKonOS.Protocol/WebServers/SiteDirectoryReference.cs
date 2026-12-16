using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.WebServers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SiteDirectorySelection([property: JsonRequired] string Path);

public sealed record SiteDirectoryReference([property: JsonRequired] string RootRef,
    [property: JsonRequired] DateTimeOffset ExpiresAtUtc) : IJsonOnDeserialized
{
    public static bool Valid(string? value) => value is { Length: >= 64 and <= 32768 }
        && value.StartsWith("nd_", StringComparison.Ordinal)
        && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-');

    public void OnDeserialized() => ObservationGuard.Require(Valid(RootRef)
        && ExpiresAtUtc != default && ExpiresAtUtc.Offset == TimeSpan.Zero);
}
