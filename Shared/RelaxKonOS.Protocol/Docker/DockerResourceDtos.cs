namespace RelaxKonOS.Protocol.Docker;

/// <summary>Display rows from one complete, authorized local Engine observation.</summary>
public sealed record DockerResourceCatalog(
    [property: System.Text.Json.Serialization.JsonRequired] IReadOnlyList<DockerContainerDto> Containers,
    [property: System.Text.Json.Serialization.JsonRequired] IReadOnlyList<DockerImageDto> Images,
    [property: System.Text.Json.Serialization.JsonRequired] IReadOnlyList<DockerNetworkDto> Networks,
    [property: System.Text.Json.Serialization.JsonRequired] IReadOnlyList<DockerVolumeDto> Volumes)
    : System.Text.Json.Serialization.IJsonOnDeserialized
{
    public static bool IsFullId(string? id) => id is { Length: 64 } && id.All(char.IsAsciiHexDigitLower);

    public void OnDeserialized()
    {
        Common.ObservationGuard.Require(
            Containers != null && Containers.All(c => c != null && IsFullId(c.Id) && !string.IsNullOrWhiteSpace(c.Names) &&
                c.Image != null && c.State != null && c.Status != null) &&
            Containers.DistinctBy(c => c.Id).Count() == Containers.Count &&
            Images != null && Images.All(i => i?.Id?.StartsWith("sha256:", StringComparison.Ordinal) == true &&
                IsFullId(i.Id[7..]) && i.Repository != null && i.Tag != null && i.Size != null && i.CreatedSince != null) &&
            Images.DistinctBy(i => (i.Id, i.Repository, i.Tag)).Count() == Images.Count &&
            Networks != null && Networks.All(n => n != null && IsFullId(n.Id) && !string.IsNullOrWhiteSpace(n.Name) &&
                n.Driver != null && n.Scope != null) && Networks.DistinctBy(n => n.Id).Count() == Networks.Count &&
            Volumes != null && Volumes.All(v => v != null && !string.IsNullOrWhiteSpace(v.Name) &&
                v.Driver != null && v.Mountpoint != null) && Volumes.DistinctBy(v => v.Name).Count() == Volumes.Count);
    }
}

public sealed record DockerContainerDto(string Id, string Names, string Image, string State, string Status);
/// <summary>Safe, bounded container inspection data shown in the Docker Manager details window.</summary>
public sealed record DockerContainerDetailsDto(
    string Id,
    string Name,
    string Image,
    string Created,
    string State,
    string Status,
    string Command,
    string WorkingDirectory,
    string RestartPolicy,
    IReadOnlyList<string> Ports,
    IReadOnlyList<string> Mounts,
    IReadOnlyList<string> Networks,
    IReadOnlyList<string> Environment,
    IReadOnlyDictionary<string, string> Labels,
    string? ImageId = null);
public sealed record DockerContainerChange(string ContainerId, string Name, string State, string Action,
    string? NewName = null, bool Force = false);
public sealed record DockerChangeReview<TChange>(Guid OperationId, TChange Change, string Revision,
    long ExpiresAt, string ReviewId);
public sealed record DockerChangeCommit<TChange>(DockerChangeReview<TChange> Review, bool Confirmed);
public sealed record DockerResolutionTarget(string Resource, Guid OperationId);
public sealed record DockerResolution(DockerResolutionTarget Target, string Action, string Identity,
    string ObservedState, string? ObservedId, string? ObservedName, string BeforeRevision, string CurrentRevision,
    [property: System.Text.Json.Serialization.JsonRequired] string Effect);
public sealed record DockerChangeReceipt(Guid OperationId, string Phase, bool Success, string ProblemCode);

public sealed record DockerImageDto(string Id, string Repository, string Tag, string Size, string CreatedSince);
public sealed record DockerNetworkRemoval(string NetworkId, string Name, string Driver, string Scope);
public sealed record DockerNetworkDto(string Id, string Name, string Driver, string Scope);
public sealed record DockerVolumeDto(string Name, string Driver, string Mountpoint);
public sealed record DockerNetworkDetailsDto(string Id, string Name, string Driver, string Scope, IReadOnlyList<string> Containers, IReadOnlyDictionary<string, string> Labels);
/// <param name="UsedBy">Containers — running or stopped — that still reference this volume. Deleting an
/// in-use volume is refused, so the impact is shown before the operator confirms anything.</param>
public sealed record DockerVolumeDetailsDto(string Name, string Driver, string Mountpoint, IReadOnlyDictionary<string, string> Labels, IReadOnlyList<string> UsedBy);

/// <summary>
/// Stable result for a Docker operation. <see cref="LogLines"/> contains bounded, sanitized
/// command progress for operations whose output is safe to show in the Docker Manager; detailed
/// daemon diagnostics remain in the server logs.
/// </summary>
/// <param name="LogTruncated">True when the head of <see cref="LogLines"/> was dropped, so a reader
/// never mistakes a tail for the complete command output.</param>
public sealed record DockerOperationResult(bool Success, string ProblemCode, IReadOnlyList<string>? LogLines = null, bool LogTruncated = false);
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record DockerImageOperationRequest(string ImageReference);
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record DockerImageRemoval(string ImageId, string Reference)
{
    public static bool FullId(string? id) => id is { Length: 71 } && id.StartsWith("sha256:", StringComparison.Ordinal) &&
        id.AsSpan(7).IndexOfAnyExcept("0123456789abcdef") < 0;
}
/// <summary>
/// Bounded runtime constraints for a created container. A null member leaves the Docker default in
/// place; it is never translated into an "unlimited" flag.
/// </summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record DockerContainerResourceOptions(
    double? CpuCores = null,
    long? MemoryBytes = null,
    int? PidsLimit = null,
    string? LogDriver = null,
    IReadOnlyList<string>? LogOptions = null);

/// <summary>
/// Structured container creation input. Options are kept separate from the command arguments so
/// the server can compose a safe <c>docker create</c> invocation without the client building CLI
/// strings. Labels are how a managed resource declares its owner.
/// </summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record DockerContainerCreateRequest(
    string Name,
    string Image,
    IReadOnlyList<string> Arguments,
    IReadOnlyList<string>? Ports = null,
    IReadOnlyList<string>? Environment = null,
    IReadOnlyList<string>? Mounts = null,
    string? Network = null,
    string? RestartPolicy = null,
    IReadOnlyList<string>? Labels = null,
    DockerContainerResourceOptions? Resources = null);
/// <summary>Creation never echoes the command, environment, labels or other draft contents.</summary>
public sealed record DockerContainerCreationReview(Guid OperationId, string ImageId, string NetworkId, string Revision,
    long ExpiresAt, string ReviewId)
{
    public DockerChangeReview<DockerContainerCreateRequest> Bind(DockerContainerCreateRequest draft) =>
        new(OperationId, draft, Revision, ExpiresAt, ReviewId);
}
public sealed record DockerNetworkCreateRequest(string Name, string Driver);
/// <summary>Standalone volumes. Driver options and ownership labels are not accepted.</summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record DockerVolumeChange(string Name, string Driver, string Action, IReadOnlyList<string>? Labels = null)
{
    // An installed Engine plugin alias, optionally with a tag. Never a registry URL or a driver option.
    public static bool ValidDriver(string? value) =>
        value is { Length: > 0 and <= 128 } &&
        (value == "local" || !value.Split(':')[0].Equals("local", StringComparison.OrdinalIgnoreCase) &&
            System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[a-zA-Z0-9][a-zA-Z0-9_.-]*(?::[a-zA-Z0-9][a-zA-Z0-9_.-]*)?\z"));

    public bool Matches(DockerVolumeChange? other) =>
        other is not null && Name == other.Name && Driver == other.Driver && Action == other.Action &&
        (Labels ?? []).SequenceEqual(other.Labels ?? []);
}
public sealed record DockerContainerLogsDto(IReadOnlyList<string> Lines, bool Truncated);
public sealed record DockerContainerStatsDto(string ContainerId, string CpuPercent, string MemoryUsage, string NetworkIo, string BlockIo);
/// <summary>One local image and its untagged, importable archive.</summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record DockerImageImport(string ImageId, string ContentBase64);
/// <summary>Import is by immutable ID only. No caller-supplied tags are published.</summary>
public sealed record DockerImageImportReview(Guid OperationId, string ImageId, string ArchiveDigest, int LayerCount,
    string Revision, long ExpiresAt, string ReviewId)
{
    public DockerChangeReview<DockerImageImport> Bind(DockerImageImport draft) =>
        new(OperationId, draft, Revision, ExpiresAt, ReviewId);
}
