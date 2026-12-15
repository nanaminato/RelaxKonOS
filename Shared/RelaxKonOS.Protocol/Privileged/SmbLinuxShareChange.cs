using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.Protocol.Privileged;

[JsonConverter(typeof(JsonStringEnumConverter<SmbLinuxChangeKind>))]
public enum SmbLinuxChangeKind { Create = 1, Update, Delete }

// The privileged boundary accepts exactly one target. Never use a display projection as
// the replacement document. The helper checks the complete private baseline again.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SmbLinuxShareChange([property: JsonRequired] SmbLinuxChangeKind Kind,
    [property: JsonRequired] string Id, [property: JsonRequired] string ExpectedRevision,
    SmbManagedShareRequest? Replacement)
{
    public static string Revision(IReadOnlyList<FileShareDto> source) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(source)));

    public static SmbManagedShareRequest ToRequest(FileShareDto item) =>
        new(item.Id, item.Name, item.Path, item.Description, item.ReadOnly, item.Enabled, item.GuestAllowed,
            item.Permissions.Select(p => new SmbSharePermissionRequest(p.Principal, p.Access.ToString())).ToArray());

    public static bool ValidBaseline(IReadOnlyList<FileShareDto> shares) =>
        shares.Count <= 128 && shares.All(s => s is { Managed: true, Drifted: false, Id.Length: > 0 and <= 64,
            Name.Length: > 0, Path.Length: > 0, Permissions: not null } && s.Permissions.All(p => p != null))
        && shares.DistinctBy(s => s.Id, StringComparer.Ordinal).Count() == shares.Count
        && shares.DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Count() == shares.Count;

    public bool IsValid() => Id is { Length: > 0 and <= 64 } && ExpectedRevision is { Length: 64 }
        && ExpectedRevision.All(char.IsAsciiHexDigitLower) && Kind switch
        {
            SmbLinuxChangeKind.Delete => Replacement == null,
            SmbLinuxChangeKind.Create or SmbLinuxChangeKind.Update =>
                Replacement is { Name.Length: > 0, Path.Length: > 0, Permissions: not null }
                && Replacement.Id == Id && Replacement.Permissions.All(p => p is { Principal.Length: > 0 }),
            _ => false
        };
}
