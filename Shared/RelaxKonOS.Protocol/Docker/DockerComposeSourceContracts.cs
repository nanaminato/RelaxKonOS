using System.Text.Json;
using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Docker;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ComposeSourceTarget(
    [property: JsonRequired] string ProjectRef,
    string? ExpectedRevision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ComposeSourceSelection(
    [property: JsonRequired] string Root,
    [property: JsonRequired] string[] Files,
    [property: JsonRequired] string[] EnvironmentFiles,
    [property: JsonRequired] string[] Profiles);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SelectComposeSource(
    [property: JsonRequired] ComposeSourceTarget Target,
    [property: JsonRequired] ComposeSourceSelection Selection);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReviewComposeSource(
    [property: JsonRequired] ComposeSourceTarget Target,
    [property: JsonRequired] string SourceRef);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ComposeSourceReference(
    [property: JsonRequired] string SourceRef,
    [property: JsonRequired] string SourceRevision,
    [property: JsonRequired] DateTimeOffset ExpiresAt) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        if (SourceRef is not { Length: > 0 and <= 131072 } || SourceRevision is not { Length: 64 } ||
            !SourceRevision.All(char.IsAsciiHexDigitUpper) || ExpiresAt == default || ExpiresAt.Offset != TimeSpan.Zero)
            throw new JsonException("Invalid Compose source reference.");
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ComposeServiceImpact(
    [property: JsonRequired] string Service,
    [property: JsonRequired] string Change,
    [property: JsonRequired] int ExistingContainers,
    [property: JsonRequired] int NamedMounts,
    [property: JsonRequired] int PublishedPorts);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ComposePreview(
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ReviewId,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? ExpiresAt,
    [property: JsonRequired] string SourceRevision,
    [property: JsonRequired] IReadOnlyList<ComposeServiceImpact> Services,
    [property: JsonRequired] IReadOnlyList<string> Issues) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        if (SourceRevision is not { Length: 64 } || !SourceRevision.All(char.IsAsciiHexDigitUpper) ||
            Services == null || Issues == null || Issues.Any(string.IsNullOrWhiteSpace) ||
            Services.Any(s => s == null || string.IsNullOrWhiteSpace(s.Service) ||
                s.Change is not ("create" or "possible_replacement" or "retain_orphan") ||
                s.ExistingContainers < 0 || s.NamedMounts < 0 || s.PublishedPorts < 0) ||
            Services.DistinctBy(s => s.Service).Count() != Services.Count ||
            (Issues.Count > 0
                ? ReviewId != null || ExpiresAt != null || Services.Count != 0
                : ReviewId is not { Length: > 0 and <= 4096 } || ExpiresAt is not { } expiry ||
                  expiry == default || expiry.Offset != TimeSpan.Zero || Services.Count == 0))
            throw new JsonException("Invalid Compose review.");
    }
}
