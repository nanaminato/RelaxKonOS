using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Git;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GitResolveWorktreeRequest([property: JsonRequired] string Path);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GitInitRequest([property: JsonRequired] string Path, string? ExpectedDirectoryRevision);

public enum GitResolveKind { Worktree = 1, PlainDirectory, BareRepository, Unavailable }
public enum GitHeadKind { Branch = 1, Detached, Unborn }

public sealed record GitWorktreeSnapshot(
    [property: JsonRequired] string WorktreeRef,
    [property: JsonRequired] string RootPath,
    [property: JsonRequired] string DisplayName,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<GitHeadKind>))] GitHeadKind HeadKind,
    string? Branch, string? HeadObjectId, string? Upstream,
    [property: JsonRequired] string ConfigVersion,
    [property: JsonRequired] string Revision,
    [property: JsonRequired] IReadOnlyList<ActionDecision> Actions) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(WorktreeRef is { Length: 51 } && WorktreeRef.StartsWith("wt_", StringComparison.Ordinal)
            && WorktreeRef.AsSpan(3).IndexOfAnyExcept("0123456789abcdef") < 0
            && !string.IsNullOrWhiteSpace(RootPath) && !string.IsNullOrWhiteSpace(DisplayName)
            && ConfigVersion is { Length: 64 } && ConfigVersion.All(char.IsAsciiHexDigit)
            && Revision is { Length: 64 } && Revision.All(char.IsAsciiHexDigit)
            && Enum.IsDefined(HeadKind)
            && (HeadKind == GitHeadKind.Detached ? Branch is null : !string.IsNullOrWhiteSpace(Branch))
            && (HeadKind == GitHeadKind.Unborn ? HeadObjectId is null :
                HeadObjectId is { Length: 40 or 64 } && HeadObjectId.All(char.IsAsciiHexDigit))
            && Actions is not null && Actions.All(a => a is not null)
            && Actions.DistinctBy(a => a.Action).Count() == Actions.Count);
    }
}

public sealed record GitResolveResult(
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<GitResolveKind>))] GitResolveKind Kind,
    [property: JsonRequired] ObservationSummary Observation,
    GitWorktreeSnapshot? Worktree = null, string? Problem = null, string? DirectoryRevision = null) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Enum.IsDefined(Kind) && Observation is not null
            && (Kind == GitResolveKind.PlainDirectory
                ? DirectoryRevision is { Length: 64 } && DirectoryRevision.All(char.IsAsciiHexDigit)
                : DirectoryRevision is null)
            && (Kind == GitResolveKind.Worktree) == (Worktree is not null)
            && (Kind == GitResolveKind.Unavailable ? Observation.Outcome == ObservationOutcome.Unavailable :
                Observation.Outcome == ObservationOutcome.Complete)
            && (Kind is GitResolveKind.Unavailable or GitResolveKind.BareRepository
                ? ObservationGuard.Identifier(Problem) : Problem is null));
    }
}
