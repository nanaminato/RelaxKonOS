using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Server.FileServices;

namespace RelaxKonOS.PrivilegedHelper;

// Root authorizes two byte-exact states of one static share. Never interpret caller-supplied
// paths, account names or digests as a grant. Effective rights remain unknown to the Server.
[SupportedOSPlatform("linux")]
internal sealed class SambaAccessPolicy : LinuxTrustedFiles
{
    private const string FileName = "/etc/samba/relaxkonos-access.json";
    private sealed record Grant(string Share, string Path, string User, string EntrySha256,
        string ReadOnlySha256, string WritableSha256);
    private const string RemovalFile = "/etc/samba/relaxkonos-remove.json";
    private sealed record RemovalGrant(string Share, string Path, string User, string EntrySha256,
        string DefinitionSha256, string Revision);
    private static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static string? Revision(SambaCandidateTree plan, bool readOnly, CancellationToken ct)
    {
        if (plan.Service.Pid <= 1 || plan.Patch.Expansion != 1 ||
            plan.Original.Files is not [{ Location: "/etc/samba/smb.conf" } entry, { Parent: 0 } target])
            return null;
        try
        {
            using var file = Open(FileName, false, ct);
            var info = Inspect(file, false);
            if (info.Size is 0 or > 4096 || (info.Mode & 0xfff) != 0x180) return null;
            var bytes = File.ReadAllBytes(Pinned(file));
            var grant = JsonSerializer.Deserialize<Grant>(bytes, Json);
            if (grant == null || !Identifier(grant.Share) || !Identifier(grant.User) ||
                grant.User.Equals("root", StringComparison.OrdinalIgnoreCase) ||
                grant.Path == null || !grant.Path.StartsWith("/srv/", StringComparison.Ordinal) ||
                !Identifier(grant.Path[5..]) || plan.Original.Sections is not [var section] || section != grant.Share ||
                grant.EntrySha256 != Convert.ToHexString(SHA256.HashData(entry.Document.Original.Span)) ||
                plan.Patch.BeforeHash != (readOnly ? grant.WritableSha256 : grant.ReadOnlySha256) ||
                plan.Patch.AfterHash != (readOnly ? grant.ReadOnlySha256 : grant.WritableSha256) ||
                !Matches(plan.Original, grant.Share, grant.Path, grant.User, target.Location, !readOnly) ||
                !Matches(plan.Candidate, grant.Share, grant.Path, grant.User, target.Location, readOnly)) return null;
            Recheck(FileName, file, false, info.Stamp, ct);
            return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { info.Stamp, bytes })));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    // An explicit local authorization for this observed external definition. The revision
    // includes inode, ctime, contents, include topology and the current service instance.
    internal static string? RemovalRevision(SambaCandidateTree plan, CancellationToken ct)
    {
        if (plan.Service.Pid <= 1 || plan.Patch.Expansion != 1 ||
            plan.Original.Files is not [{ Location: "/etc/samba/smb.conf" } entry,
                { Parent: 0, Dedicated: false } target] || plan.Candidate.Sections.Count != 0) return null;
        try
        {
            using var file = Open(RemovalFile, false, ct);
            var info = Inspect(file, false);
            if (info.Size is 0 or > 4096 || (info.Mode & 0xfff) != 0x180) return null;
            var bytes = File.ReadAllBytes(Pinned(file));
            var grant = JsonSerializer.Deserialize<RemovalGrant>(bytes, Json);
            if (grant == null || !Identifier(grant.Share) || !Identifier(grant.User) ||
                grant.User.Equals("root", StringComparison.OrdinalIgnoreCase) ||
                grant.Path == null || !grant.Path.StartsWith("/srv/", StringComparison.Ordinal) ||
                !Identifier(grant.Path[5..]) || plan.Original.Sections is not [var section] || section != grant.Share ||
                grant.EntrySha256 != Convert.ToHexString(SHA256.HashData(entry.Document.Original.Span)) ||
                grant.DefinitionSha256 != plan.Patch.BeforeHash ||
                grant.Revision != SambaNativeObservation.Revision(plan.Original, plan.Service) ||
                !Matches(plan.Original, grant.Share, grant.Path, grant.User, target.Location, null)) return null;
            Recheck(RemovalFile, file, false, info.Stamp, ct);
            return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { info.Stamp, bytes })));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static bool Identifier(string? value) => value is { Length: > 0 and <= 64 }
        && char.IsAsciiLetter(value[0]) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private static bool Matches(SambaSourceGraph graph, string name, string path, string user, string include, bool? readOnly)
    {
        var global = new Dictionary<string, string>();
        var share = new Dictionary<string, string>();
        foreach (var (index, section, line) in graph.Assignments)
        {
            if (line.Continued) return false;
            var key = line.Parameter;
            if (index == 0 && section == "global" && key is "security" or "serverrole" or "workgroup"
                or "netbiosname" or "interfaces" or "bindinterfacesonly" or "smbports" or "include")
            {
                if (!global.TryAdd(key, line.Value)) return false;
            }
            else if (index == 1 && section == name && key is "comment" or "path" or "readonly"
                or "validusers" or "guestok" or "browseable" or "available" or "createmask")
            {
                if (!share.TryAdd(key, line.Value)) return false;
            }
            else return false;
        }
        return global.GetValueOrDefault("security") == "user"
            && global.GetValueOrDefault("serverrole") == "standalone server"
            && global.GetValueOrDefault("include") == include
            && share.GetValueOrDefault("path") == path
            && share.GetValueOrDefault("validusers") == user
            && share.GetValueOrDefault("guestok") == "no"
            && share.GetValueOrDefault("available") == "yes"
            && share.GetValueOrDefault("readonly") is "yes" or "no"
            && (readOnly == null || share["readonly"] == (readOnly.Value ? "yes" : "no"));
    }
}
