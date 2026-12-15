using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Git;

/// <summary>Private navigation preference. Neither identifier nor path grants worktree access.</summary>
public sealed record GitFavoriteDto(
    [property: JsonPropertyName("favoriteId")] string FavoriteId,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("pathHint")] string PathHint,
    [property: JsonPropertyName("revision")] string Revision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AddGitFavoriteRequest(
    [property: JsonPropertyName("worktreeRef")] string WorktreeRef,
    [property: JsonPropertyName("displayName")] string DisplayName);
