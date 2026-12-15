using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.Protocol.Privileged;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WindowsGrantChange(
    [property: JsonRequired] string Sid,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] FileShareAccess? Before,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] FileShareAccess? After);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SmbWindowsPermissionsQuery(
    [property: JsonRequired] string Name,
    [property: JsonRequired] string ExpectedRevision,
    [property: JsonRequired] IReadOnlyList<WindowsGrantChange> Changes)
{
    public bool IsValid() => Name is { Length: > 0 and <= 80 } && !Name.EndsWith('$') && Name.Trim() == Name &&
        !Name.Any(c => char.IsControl(c) || c is '\\' or '/' or '[' or ']' or '=') &&
        ExpectedRevision is { Length: 64 } && ExpectedRevision.All(Uri.IsHexDigit) && ValidChanges(Changes);

    public static bool ValidChanges(IReadOnlyList<WindowsGrantChange>? changes)
    {
        if (changes is not { Count: > 0 and <= 128 }) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            if (change?.Sid is not { Length: > 4 and <= 256 } sid || !sid.StartsWith("S-1-", StringComparison.Ordinal) ||
                sid[4..].Split('-').Any(part => part.Length == 0 || part.Length > 1 && part[0] == '0' ||
                    !part.All(char.IsAsciiDigit)) || !seen.Add(sid) ||
                change.Before == change.After || change.Before is { } before && !Enum.IsDefined(before) ||
                change.After is { } after && !Enum.IsDefined(after)) return false;
        }
        return true;
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SmbWindowsPermissionsEvidence(
    [property: JsonRequired] string Before,
    [property: JsonRequired] string After,
    [property: JsonRequired] string Proof);

public enum PermissionOutcome { Conflict = 1, Committed, Compensated, ReconciliationRequired, Unknown }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SmbWindowsPermissionWrite(
    [property: JsonRequired] SmbWindowsPermissionsQuery Query,
    [property: JsonRequired] SmbWindowsPermissionsEvidence Evidence)
{
    public bool IsValid() => Query != null && Query.IsValid() && Evidence != null &&
        Evidence.Before == Query.ExpectedRevision && Evidence.Before != Evidence.After &&
        Evidence.After is { Length: 64 } && Evidence.After.All(Uri.IsHexDigit) &&
        Evidence.Proof is { Length: 64 } && Evidence.Proof.All(Uri.IsHexDigit);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SmbWindowsPermissionReceipt(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] string Proof,
    [property: JsonRequired] PermissionOutcome Outcome);
