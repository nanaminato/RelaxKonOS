using System.Security.Cryptography;

namespace RelaxKonOS.PrivilegedHelper;

// The validator gets a private copy of the observed tree, never a path or document from a client.
internal sealed class SquidValidationTree : ISquidSource
{
    private const string Root = "/etc/squid/";
    private readonly Dictionary<string, SquidSourceFile> files;
    internal string Entry { get; }
    internal string CandidateHash { get; private set; } = "";
    internal string BinaryStamp { get; }

    private SquidValidationTree(SquidNativeGraph graph, string entry, string binaryStamp)
    {
        Entry = entry;
        BinaryStamp = binaryStamp;
        files = graph.Sources.ToDictionary(pair => pair.Key, pair =>
            pair.Value with { Bytes = pair.Value.Bytes.ToArray() }, StringComparer.Ordinal);
    }

    public override string ToString() => "Squid isolated validation tree";

    Task<SquidSourceFile> ISquidSource.ReadAsync(string path, int remainingBytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!files.TryGetValue(path, out var file)) throw new FileNotFoundException();
        return Task.FromResult(file with { Bytes = file.Bytes.ToArray() });
    }

    Task<IReadOnlyList<string>> ISquidSource.MatchAsync(string pattern, int remainingFiles, CancellationToken ct)
    {
        var slash = pattern.LastIndexOf('/');
        var prefix = pattern[..(slash + 1)];
        // Include directory entries too. A wildcard that would add a directory is not equivalent.
        var entries = files.Keys.Where(path => path.StartsWith(prefix, StringComparison.Ordinal))
            .Select(path => path[prefix.Length..].Split('/')[0]).Distinct(StringComparer.Ordinal);
        var names = SquidLinuxSource.SelectMatches(entries, pattern[(slash + 1)..], remainingFiles, ct);
        return Task.FromResult<IReadOnlyList<string>>(names.Select(name => prefix + name).ToArray());
    }

    internal static SquidValidationTree? Capture(SquidObservation observed) =>
        observed is { Problem: null, Instance: { Entry: { } entry, BinaryStamp: { Length: > 0 } binary },
            Graph: { Revision: not null } graph } && graph.Sources.ContainsKey(entry) &&
            graph.Sources.Keys.All(path => SquidNativeGraph.Safe(path))
            ? new SquidValidationTree(graph, entry, binary) : null;

    internal static async Task<SquidValidationTree?> BuildAsync(SquidObservation observed,
        string instance, string revision, int order, int desiredPort, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (observed.Instance.Identity != instance || observed.Instance.Entry is not { } entry ||
            observed.Graph?.Revision != revision || Capture(observed) is not { } tree) return null;
        var baseline = await SquidNativeGraph.ObserveAsync(tree, entry, ct);
        if (baseline.Revision != revision || baseline.Sources.Count != tree.files.Count) return null;
        var patch = await SquidListenerPatch.PrepareAsync(observed with { Graph = baseline }, instance,
            revision, order, desiredPort, ct);
        if (patch == null) return null;
        tree.files[entry] = tree.files[entry] with { Bytes = patch.Candidate };
        tree.CandidateHash = Convert.ToHexString(SHA256.HashData(patch.Candidate));
        return tree;
    }

    internal async Task MaterializeAsync(string emptyDirectory, CancellationToken ct)
    {
        if (Directory.EnumerateFileSystemEntries(emptyDirectory).Any()) throw new IOException();
        foreach (var (path, file) in files)
        {
            ct.ThrowIfCancellationRequested();
            var destination = Path.Combine(emptyDirectory, path[Root.Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using var output = new FileStream(destination, options);
            await output.WriteAsync(file.Bytes, ct);
        }
    }
}
