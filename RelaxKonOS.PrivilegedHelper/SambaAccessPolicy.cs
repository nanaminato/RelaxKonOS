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

    internal static string? RemovalTarget(CancellationToken ct) => ReadRemovalGrant(ct)?.Grant.Share;

    // A digest of the include alone cannot distinguish two targets in the same file.
    internal static string? RemovalRevision(SambaCandidateTree plan, CancellationToken ct)
    {
        if (plan.Service.Pid <= 1 || plan.Patch.Expansion < 1 ||
            plan.Original.Files is not [{ Location: "/etc/samba/smb.conf" } entry, ..] ||
            plan.Original.Files[plan.Patch.Expansion] is not { Parent: 0, Dedicated: false } target ||
            ReadRemovalGrant(ct) is not { } policy) return null;
        var grant = policy.Grant;
        if (!plan.Original.Sections.Contains(grant.Share) || plan.Candidate.Sections.Contains(grant.Share) ||
            grant.EntrySha256 != Convert.ToHexString(SHA256.HashData(entry.Document.Original.Span)) ||
            grant.DefinitionSha256 != plan.Patch.BeforeHash ||
            grant.Revision != SambaNativeObservation.Revision(plan.Original, plan.Service) ||
            !Matches(plan.Original, grant.Share, grant.Path, grant.User, target.Location, null)) return null;
        return policy.Revision;
    }

    private static (RemovalGrant Grant, string Revision)? ReadRemovalGrant(CancellationToken ct)
    {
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
                !Identifier(grant.Path[5..])) return null;
            Recheck(RemovalFile, file, false, info.Stamp, ct);
            return (grant, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { info.Stamp, bytes }))));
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
        var includes = new List<string>();
        var definitions = new Dictionary<string, Dictionary<string, string>>();
        foreach (var (index, section, line) in graph.Assignments)
        {
            if (line.Continued) return false;
            var key = line.Parameter;
            if (index == 0 && section == "global" && key is "security" or "serverrole" or "workgroup"
                or "netbiosname" or "interfaces" or "bindinterfacesonly" or "smbports" or "include")
            {
                if (key == "include") includes.Add(line.Value);
                else if (!global.TryAdd(key, line.Value)) return false;
            }
            else if (index > 0 && Identifier(section) && (section == name
                ? graph.Files[index].Location == include : readOnly == null) && key is "comment" or "path" or "readonly"
                or "validusers" or "guestok" or "browseable" or "available" or "createmask")
            {
                if (!definitions.TryGetValue(section, out var share)) definitions[section] = share = new();
                if (!share.TryAdd(key, line.Value)) return false;
            }
            else return false;
        }
        if (global.GetValueOrDefault("security") != "user" ||
            global.GetValueOrDefault("serverrole") != "standalone server" ||
            !includes.SequenceEqual(graph.Files.Skip(1).Select(f => f.Location)) ||
            definitions.Count != graph.Sections.Count ||
            !definitions.TryGetValue(name, out var target) || target.GetValueOrDefault("path") != path ||
            target.GetValueOrDefault("validusers") != user) return false;

        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var share in definitions.Values)
        {
            var location = share.GetValueOrDefault("path");
            var account = share.GetValueOrDefault("validusers");
            if (location == null || !location.StartsWith("/srv/", StringComparison.Ordinal) ||
                !Identifier(location[5..]) || !paths.Add(location) || !Identifier(account) ||
                string.Equals(account, "root", StringComparison.OrdinalIgnoreCase) ||
                share.GetValueOrDefault("guestok") != "no" || share.GetValueOrDefault("available") != "yes" ||
                share.GetValueOrDefault("readonly") is not ("yes" or "no") ||
                readOnly == null && share.GetValueOrDefault("browseable") is not (null or "yes")) return false;
        }
        return readOnly == null || target["readonly"] == (readOnly.Value ? "yes" : "no");
    }
}
