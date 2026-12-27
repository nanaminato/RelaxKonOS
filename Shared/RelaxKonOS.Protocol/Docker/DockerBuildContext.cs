using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Docker;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DockerImageBuild(string ContextDigest, string ContentBase64)
{
    [JsonIgnore] public string Reference => "rk-build:" + ContextDigest;
    public override string ToString() => Reference;
}

public sealed record DockerImageBuildReview(Guid OperationId, string ContextDigest, string Reference,
    IReadOnlyList<string> StageBases, int FileCount, bool RunsCommands, string Revision, long ExpiresAt, string ReviewId)
{
    public DockerChangeReview<DockerImageBuild> Bind(DockerImageBuild draft) =>
        new(OperationId, draft, Revision, ExpiresAt, ReviewId);
}

// Never forward the uploaded archive verbatim. The only filesystem the builder can
// copy from is the canonical set of regular files below. No links or remote sources.
public sealed record DockerBuildContext(string Digest, IReadOnlyList<string> StageBases, int FileCount, bool RunsCommands, byte[] Payload)
{
    public const string Label = "io.relaxkonos.build-context";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static DockerBuildContext? Read(byte[] bytes)
    {
        if (bytes.Length is < 1536 or > DockerImportArchive.MaxBytes ||
            bytes.Length % 512 != 0 || !DockerImportArchive.PlainArchive(bytes)) return null;
        try
        {
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            using var input = new MemoryStream(bytes, writable: false);
            using var reader = new TarReader(input);
            using var output = new MemoryStream();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var bases = new List<string>();
            var runs = false;
            var files = 0;
            using (var writer = new TarWriter(output, TarEntryFormat.Ustar, leaveOpen: true))
            {
                while (reader.GetNextEntry() is { } entry)
                {
                    var name = entry.Name;
                    if (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
                    var directory = entry.EntryType == TarEntryType.Directory;
                    if (directory && name.Length == 0) continue;
                    if (directory) name = name.TrimEnd('/');
                    if (name.Length is 0 or > 100 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('/' or '.' or '-' or '_'))
                        || name.Split('/').Any(p => p is "" or "." or ".." or ".git" or ".dockerignore")
                        || !names.Add(name) || names.Count > 1024) return null;
                    if (directory && entry.Length == 0) continue;
                    if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                        || entry.Length is < 0 or > DockerImportArchive.MaxBytes) return null;
                    files++;
                    var data = new byte[entry.Length];
                    if (data.Length != 0) (entry.DataStream ?? throw new InvalidDataException()).ReadExactly(data);
                    if (name == "Dockerfile")
                    {
                        if (data.Length is 0 or > 65536) return null;
                        var source = Utf8.GetString(data).Replace("\r\n", "\n");
                        if (!Validate(source, bases, out runs)) return null;
                        data = Utf8.GetBytes(source + "\nLABEL " + Label + "=" + digest + "\n");
                    }
                    writer.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, name)
                    {
                        Mode = entry.Mode & (UnixFileMode)0x1ff,
                        ModificationTime = DateTimeOffset.UnixEpoch,
                        DataStream = new MemoryStream(data, writable: false)
                    });
                }
            }
            return bases.Count == 0 || output.Length > DockerImportArchive.MaxBytes ? null :
                new(digest, bases.ToArray(), files, runs, output.ToArray());
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or FormatException or OverflowException)
        { return null; }
    }

    public const int MaxStages = 32;

    private static bool StageName(string name) =>
        name.Length is > 0 and <= 63 && name[0] is >= 'a' and <= 'z' && name != "scratch" &&
        name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');

    private static bool Validate(string source, List<string> bases, out bool runs)
    {
        runs = false;
        if (source.Any(c => char.IsControl(c) && c is not ('\n' or '\t'))) return false;
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var raw in source.Split('\n'))
        {
            var line = raw.Trim(' ', '\t');
            if (line.Length == 0 || line.StartsWith('#') && !line.Contains('=')) continue;
            if (line.EndsWith('\\') || line.Contains("<<", StringComparison.Ordinal)) return false;
            var space = line.IndexOfAny([' ', '\t']);
            if (space < 1) return false;
            var verb = line[..space].ToUpperInvariant();
            var value = line[(space + 1)..].TrimStart(' ', '\t');
            if (value.Length == 0) return false;
            if (verb == "FROM")
            {
                var parts = value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (bases.Count >= MaxStages || parts.Length is not (1 or 3)) return false;
                var basis = parts[0];
                if (names.TryGetValue(basis, out var sourceIndex)) basis = bases[sourceIndex];
                if (basis != "scratch" && !DockerImageRemoval.FullId(basis)) return false;
                if (parts.Length == 3 && (!parts[1].Equals("AS", StringComparison.OrdinalIgnoreCase) ||
                    !StageName(parts[2]) || !names.TryAdd(parts[2], bases.Count))) return false;
                bases.Add(basis);
                continue;
            }
            if (bases.Count == 0) return false;
            if (verb == "COPY" && value.StartsWith("--from=", StringComparison.Ordinal))
            {
                // Docker treats unknown stage names as image references. Only a completed
                // stage in this exact context may supply files. No second flag is allowed.
                var end = value.IndexOfAny([' ', '\t']);
                if (end <= 7) return false;
                var selector = value[7..end];
                if (!names.TryGetValue(selector, out var index) &&
                    (!selector.All(char.IsAsciiDigit) || !int.TryParse(selector, out index) ||
                     index.ToString(System.Globalization.CultureInfo.InvariantCulture) != selector)) return false;
                if (index < 0 || index >= bases.Count - 1) return false;
                value = value[end..].TrimStart(' ', '\t');
                if (value.Length == 0) return false;
            }
            if (value.TrimStart().StartsWith("--", StringComparison.Ordinal)) return false;
            if (verb == "RUN") runs = true;
            else if (verb is not ("COPY" or "WORKDIR" or "ENV" or "EXPOSE" or "USER" or "CMD" or "ENTRYPOINT" or "STOPSIGNAL"))
                return false;
        }
        return bases.Count > 0;
    }
}
