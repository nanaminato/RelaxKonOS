using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Server.Files;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

internal sealed record ComposeRemovalGate(Func<bool> Safe, Func<bool> StillApproved, Action Starting);

internal static class ComposeSourceRemoval
{
    private sealed record Entry(string Name, string Stamp, string Digest, int Limit);
    private static DockerStackException Drift() => new(DockerStackProblem.DefinitionChanged);

    // The durable project's exclusive operation spans this entire apply. Never
    // derive a host path from a label, a returned file name or a client path.
    internal static async Task<DockerProjectImpact> ReviewAsync(string root, string project,
        Func<CancellationToken, Task<DockerProjectImpact>> inspect, CancellationToken ct, string? approval = null,
        ComposeRemovalGate? gate = null)
    {
        if (!DockerStackValidation.CanDiscardSource(project)) throw Drift();
        ct.ThrowIfCancellationRequested();
        var removing = false;
        try
        {
            var files = new PinnedDirectoryReader([root]);
            var folder = Path.Combine(root, project);
            var folderStamp = files.IdentifyDirectory(folder);
            var before = Snapshot(files, folder, project);
            var impact = await inspect(ct);
            if (!DockerStackValidation.IsValidReference(impact.Revision) ||
                impact.Containers != 0 || impact.Networks != 0 || impact.Volumes != 0 ||
                !before.SequenceEqual(Snapshot(files, folder, project))) throw Drift();
            var revision = DockerStackValidation.Reference(JsonSerializer.Serialize(new { project, impact.Revision, before }));
            ct.ThrowIfCancellationRequested();
            if (approval is not null)
            {
                if (approval != revision || files.IdentifyDirectory(folder) != folderStamp) throw Drift();
                // No recursive delete. Any interruption leaves an incomplete
                // set that fails the next ownership check, never a fresh grant.
                if (gate != null)
                {
                    // Offline preflight can scan the entire installation. Project
                    // references may reappear while it runs, even with unchanged files.
                    if (!gate.Safe()) throw Drift();
                    ct.ThrowIfCancellationRequested();
                    if (await inspect(ct) != impact) throw Drift();
                    ct.ThrowIfCancellationRequested();
                    if (!before.SequenceEqual(Snapshot(files, folder, project)) ||
                        files.IdentifyDirectory(folder) != folderStamp || !gate.StillApproved()) throw Drift();
                }
                ct.ThrowIfCancellationRequested();
                gate?.Starting();
                removing = true;
                foreach (var item in before)
                    if (!files.UnlinkVerified(Path.Combine(folder, item.Name), item.Stamp, item.Digest, item.Limit))
                        throw new IOException();
                if (!files.RemoveEmptyChild(folder, folderStamp)) throw new IOException();
            }
            return impact with { Revision = revision };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            if (removing) throw new DockerStackException(DockerStackProblem.PartialFailure);
            throw Drift();
        }
    }

    internal static string FileRevision(PinnedDirectoryReader files, string folder, string project) =>
        DockerStackValidation.Reference(JsonSerializer.Serialize(Snapshot(files, folder, project)));

    private static Entry[] Snapshot(PinnedDirectoryReader files, string folder, string project)
    {
        var stamp = files.IdentifyDirectory(folder);
        if (Directory.EnumerateFileSystemEntries(folder).Take(4).Count() != 3) throw Drift();
        var entries = new List<Entry>();
        string Load(string name, int limit)
        {
            var file = files.ReadPinned(Path.Combine(folder, name), limit);
            if (file.Bytes.IsEmpty) throw Drift();
            entries.Add(new(name, file.PathStamp, Convert.ToHexString(SHA256.HashData(file.Bytes.Span)), limit));
            return new UTF8Encoding(false, true).GetString(file.Bytes.Span);
        }
        var yaml = Load("compose.source.yaml", 1024 * 1024);
        var resolved = Load("compose.resolved.yaml", 8 * 1024 * 1024);
        if (Load("compose.receipt", 64) != DockerStackValidation.SourceReceipt(project, yaml, resolved)
            || files.IdentifyDirectory(folder) != stamp) throw Drift();
        return entries.ToArray();
    }
}
