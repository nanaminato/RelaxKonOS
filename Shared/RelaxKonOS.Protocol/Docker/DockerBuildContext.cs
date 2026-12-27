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
    string BaseImage, int FileCount, bool RunsCommands, string Revision, long ExpiresAt, string ReviewId)
{
    public DockerChangeReview<DockerImageBuild> Bind(DockerImageBuild draft) =>
        new(OperationId, draft, Revision, ExpiresAt, ReviewId);
}

// Never forward the uploaded archive verbatim. The only filesystem the builder can
// copy from is the canonical set of regular files below. No links or remote sources.
public sealed record DockerBuildContext(string Digest, string BaseImage, int FileCount, bool RunsCommands, byte[] Payload)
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
            string? basis = null;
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
                        if (!Validate(source, out basis, out runs)) return null;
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
            return basis == null || output.Length > DockerImportArchive.MaxBytes ? null :
                new(digest, basis, files, runs, output.ToArray());
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or FormatException or OverflowException)
        { return null; }
    }

    private static bool Validate(string source, out string? basis, out bool runs)
    {
        basis = null;
        runs = false;
        if (source.Any(c => char.IsControl(c) && c is not ('\n' or '\t'))) return false;
        foreach (var raw in source.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') && !line.Contains('=')) continue;
            if (line.EndsWith('\\') || line.Contains("<<", StringComparison.Ordinal)) return false;
            var space = line.IndexOf(' ');
            if (space < 1) return false;
            var verb = line[..space].ToUpperInvariant();
            var value = line[(space + 1)..].TrimStart();
            if (value.Length == 0 || value.StartsWith("--", StringComparison.Ordinal)) return false;
            if (basis == null)
            {
                if (verb != "FROM" || value != "scratch" && !DockerImageRemoval.FullId(value)) return false;
                basis = value;
                continue;
            }
            // No additional stages, ARG, parser directives, ADD, ONBUILD or caller-supplied labels.
            if (verb == "RUN") runs = true;
            else if (verb is not ("COPY" or "WORKDIR" or "ENV" or "EXPOSE" or "USER" or "CMD" or "ENTRYPOINT" or "STOPSIGNAL"))
                return false;
        }
        return basis != null;
    }
}
