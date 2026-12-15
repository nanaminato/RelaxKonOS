using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.Server.FileServices;

internal static class SambaNativeObservation
{
    private const string Source = "samba.disk";

    internal static async Task<Observation<FileShareItem>> ReadAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux()) return ShareObservations.Missing(Source, unsupported: true);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var token = deadline.Token;
            var entry = await SambaServiceEntry.ReadAsync(token);
            var graph = SambaSourceGraph.Read(new SambaDiskSource(), entry.Configuration, token);
            if (entry != await SambaServiceEntry.ReadAsync(token)) return ShareObservations.Missing(Source);
            return Project(graph, token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return ShareObservations.Missing(Source); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
            or System.ComponentModel.Win32Exception or DecoderFallbackException or EntryPointNotFoundException)
        {
            ct.ThrowIfCancellationRequested();
            return ShareObservations.Missing(Source);
        }
    }

    internal static Observation<FileShareItem> Project(SambaSourceGraph graph, CancellationToken ct)
    {
        if (graph.Files.Count == 0 || graph.Gaps.Overlaps(["changed", "timeout", "unreadable", "syntax"]))
            return ShareObservations.Missing(Source);

        // Only project explicit static disk paths. Never publish arbitrary parameters, ACL lists,
        // source file paths or a management marker inferred from an adjacent file.
        var items = new List<FileShareItem>();
        var fields = new SambaFields(graph);
        var gaps = new HashSet<string>(graph.Gaps, StringComparer.Ordinal) { "effective_access_unverified" };
        var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            graph.Files.Select(x => new { x.Input.Identity, x.Input.Revision, x.Parent, Start = x.Include?.Start }))));
        var remaining = 4 * 1024 * 1024;
        foreach (var group in graph.Sections.GroupBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var name = group.Key;
            if (group.Count() != 1 || name.EndsWith('$') || name.Contains('%') || name.Any(char.IsControl)
                || name.Length > 80 || name.Equals("homes", StringComparison.OrdinalIgnoreCase)
                || name.Equals("printers", StringComparison.OrdinalIgnoreCase)) continue;
            var browse = fields.Get(name, SambaField.Browseable);
            if ((browse.Local.Count != 0 || browse.Global.Count != 0) && browse.ConfiguredFlag != true) continue;
            var paths = fields.Get(name, SambaField.Path).Local;
            if (paths.Count != 1 || paths[0].Line.Continued || !paths[0].Line.Value.StartsWith('/') ||
                !StaticText(paths[0].Line.Value, 4096))
            {
                gaps.Add("path_unresolved");
                continue;
            }
            var comment = fields.Get(name, SambaField.Comment).Resolved?.Line.Value;
            var flags = new SambaDiskFlags(fields.Get(name, SambaField.ReadOnly).ConfiguredFlag,
                fields.Get(name, SambaField.Available).ConfiguredFlag, fields.Get(name, SambaField.Guest).ConfiguredFlag);
            var share = new FileShareDto("disk-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name))),
                name, paths[0].Line.Value, comment != null && StaticText(comment, 1024) ? comment : null,
                flags.ReadOnly ?? true, flags.Available ?? false, flags.GuestAllowed ?? false, [], false, DiskFlags: flags);
            var item = ShareObservations.Item(Source, share, ShareOwnershipEvidence.Unknown, revision, false, false);
            remaining -= JsonSerializer.SerializeToUtf8Bytes(item).Length + 1;
            if (remaining < 0 || items.Count >= 4096) { gaps.Add("limit"); break; }
            items.Add(item);
        }
        var summary = ObservationSummary.Create(DateTimeOffset.UtcNow,
            [new(Source, ObservationSourceStatus.Succeeded, gaps.Select(x => new ObservationIssue(Source, x, false)).ToArray())]);
        return new(summary, items);
    }

    private static bool StaticText(string value, int limit) => value.Length <= limit && !value.Contains('%')
        && !value.Any(char.IsControl);
}
