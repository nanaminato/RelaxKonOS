using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.FileServices;

public enum ShareAclKind { Absent = 1, Empty, Present }

public sealed record ShareAclSummary(
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<ShareAclKind>))] ShareAclKind Kind,
    [property: JsonRequired] bool HasDeny,
    [property: JsonRequired] bool HasInherited);

public sealed record UnixDirectoryPermissions(
    [property: JsonRequired] int Mode,
    [property: JsonRequired] bool HasAccessAcl,
    [property: JsonRequired] bool HasDefaultAcl);

public sealed record SharePermissionDetails(
    [property: JsonRequired] string ShareRef,
    [property: JsonRequired] ObservationSummary Summary,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] ShareAclSummary? ShareAcl,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] ShareAclSummary? DirectoryAcl,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] SambaDiskFlags? Configuration,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? PermissionRevision,
    [property: JsonRequired] ActionDecision ChangePermissions,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] UnixDirectoryPermissions? UnixDirectory = null);
