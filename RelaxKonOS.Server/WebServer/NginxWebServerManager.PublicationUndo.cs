using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.Server.WebServer;

internal sealed partial class NginxWebServerManager
{
    private static string PublicationConfigStage(string directory, Guid id) =>
        Path.Combine(directory, OperatingSystem.IsWindows()
            ? $"relaxkonos.{id:N}.conf.stage" // Helper validates .conf content, *.conf excludes the stage.
            : $"relaxkonos.{id:N}.stage");

    // Keep the candidate out of *.conf until both file identities and the
    // old graph are durable. This checkpoint cannot authorize a reload.
    private async Task<bool> ProtectConfigurationAsync(WebServerDto instance, PublicationDraft draft,
        string? configuration, CancellationToken ct)
    {
        var directory = draft.Directory;
        var source = new NginxDirectorySource([directory]);
        var config = Path.Combine(directory, draft.SiteId + ".conf");
        var stage = PublicationConfigStage(directory, draft.Id);
        var metadataStage = MetadataStage(directory, draft.Id);
        var previous = await ReadSiteMetadataAsync(instance, ct);
        var revision = await PublicationRevisionAsync(instance, previous, ct, observeOnly: true);
        if (revision == null || !IsAbsent(config + ".rollback") || !IsAbsent(metadataStage) ||
            !await MatchesMetadataAsync(source, config, draft.PreviousConfig, ct) ||
            draft.Previous != await PreviousMetadataAsync(directory, previous, ct)) return false;

        int? originalIndex = null;
        if (WindowsManagedPublication(instance) && draft.PreviousConfig != null)
        {
            var files = await source.MatchAsync(Path.Combine(directory, "*.conf"), 16384, ct);
            originalIndex = files.Paths.ToList().IndexOf(config);
            if (originalIndex < 0) return false;
        }

        string? candidate = null;
        if (configuration != null)
        {
            var image = await source.CaptureAsync(stage, ct);
            if (!image.Bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(configuration))) return false;
            candidate = Fingerprint(image);
        }
        else if (!IsAbsent(stage) || draft.PreviousConfig == null) return false;

        var content = JsonSerializer.Serialize(draft.Sites, SiteJson);
        if (!await WriteNginxFileAsync(metadataStage, content, ct)) return false;
        var metadataImage = await source.CaptureAsync(metadataStage, ct);
        if (!metadataImage.Bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(content))) return false;
        var checkpoint = new PublicationCheckpoint(draft.SiteId, draft.UpdateBinding, draft.Previous,
            Fingerprint(metadataImage), revision, false, draft.PreviousConfig, new(candidate, originalIndex));
        await operations.PreparePublicationAsync(draft.Id, checkpoint, ct);
        draft.Before = checkpoint;
        return await MatchesMetadataAsync(source, stage, candidate, ct)
            && await MatchesMetadataAsync(source, config, draft.PreviousConfig, ct)
            && await MatchesMetadataAsync(source, Path.Combine(directory, "sites.json"), draft.Previous, ct)
            && revision == await PublicationRevisionAsync(instance, previous, ct, observeOnly: true);
    }

    // Reconstruct only the original *.conf expansion for the reviewed site.
    // Every other include, binary, record and certificate is read from disk.
    private sealed record OriginalConfiguration(string Config, string? OriginalPath, int? OriginalIndex);

    private sealed class OriginalSource(INginxSource source, OriginalConfiguration view) : INginxSource
    {
        public ValueTask<NginxFile> ReadAsync(string path, int remainingBytes, CancellationToken ct) =>
            source.ReadAsync(path == view.Config ? view.OriginalPath ?? throw new InvalidDataException() : path,
                remainingBytes, ct);

        public async ValueTask<NginxMatches> MatchAsync(string pattern, int remainingEntries, CancellationToken ct)
        {
            var actual = await source.MatchAsync(pattern, remainingEntries, ct);
            if (pattern != Path.Combine(Path.GetDirectoryName(view.Config)!, "*.conf")) return actual;
            var paths = actual.Paths.Where(path => path != view.Config).ToList();
            if (view.OriginalPath != null)
            {
                if (OperatingSystem.IsWindows())
                {
                    // Keep native enumeration order for all other entries.
                    if (view.OriginalIndex is not int index || index < 0 || index > paths.Count)
                        throw new InvalidDataException();
                    paths.Insert(index, view.Config);
                }
                else paths.Add(view.Config);
            }
            if (OperatingSystem.IsLinux()) paths.Sort((a, b) => Encoding.UTF8.GetBytes(a).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(b)));
            return actual with { Paths = paths };
        }
    }

    private async Task RestoreUnsentPublicationAsync(WebServerDto instance, string directory, Guid id,
        PublicationCheckpoint checkpoint, CancellationToken ct)
    {
        var source = new NginxDirectorySource([directory]);
        var config = Path.Combine(directory, checkpoint.SiteId + ".conf");
        var backup = config + ".rollback";
        var stage = PublicationConfigStage(directory, id);
        var metadataStage = MetadataStage(directory, id);
        var metadataPath = Path.Combine(directory, "sites.json");
        var candidate = checkpoint.Undo!.CandidateConfig;
        var original = checkpoint.PreviousConfig;
        var parked = !IsAbsent(backup);
        var promoted = candidate != null && !IsAbsent(config) && (parked || original == null);
        var expected = promoted ? candidate : parked ? null : original;
        if (parked && original == null || !IsAbsent(config + ".cleanup.rollback") ||
            !await MatchesMetadataAsync(source, metadataPath, checkpoint.Previous, ct) ||
            !await MatchesMetadataAsync(source, metadataStage, checkpoint.Candidate, ct) ||
            !await MatchesMetadataAsync(source, config, expected, ct) ||
            !await MatchesMetadataAsync(source, backup, parked ? original : null, ct) ||
            (!IsAbsent(stage) && (promoted || candidate == null ||
                !await MatchesMetadataAsync(source, stage, candidate, ct)))) return;

        var records = await ReadSiteMetadataAsync(instance, ct);
        Dictionary<string, string>? allowed = null;
        if (parked)
        {
            var image = await source.CaptureAsync(backup, ct);
            if (Fingerprint(image) != original) return;
            allowed = new(StringComparer.Ordinal) { [config] = Encoding.UTF8.GetString(image.Bytes) };
        }
        var view = new OriginalConfiguration(config, original == null ? null : parked ? backup : config,
            checkpoint.Undo.OriginalIndex);
        if (checkpoint.Revision != await PublicationRevisionAsync(instance, records, ct, true, allowed, view) ||
            !(WindowsManagedPublication(instance)
                ? await WindowsRunningAsync(privilegedNginx, ct) == false
                : UsesSystemPackageNginx(instance) && (await privilegedNginx.ConfirmServiceIdleAsync(ct)).Success) ||
            !await MatchesMetadataAsync(source, metadataPath, checkpoint.Previous, ct)) return;

        // Never overwrite an external destination or discard a candidate
        // before confirming the real, restored graph. Each move is resumable.
        if (promoted && (!await MatchesMetadataAsync(source, config, candidate, ct) ||
            !await MoveNginxFileAsync(config, stage, false, ct))) return;
        if (parked && (!await MatchesMetadataAsync(source, backup, original, ct) ||
            !await MoveNginxFileAsync(backup, config, false, ct))) return;
        if (!await MatchesMetadataAsync(source, config, original, ct) ||
            !await MatchesMetadataAsync(source, metadataPath, checkpoint.Previous, ct) ||
            checkpoint.Revision != await PublicationRevisionAsync(instance, records, ct, observeOnly: true)) return;
        if (!IsAbsent(stage) && (!await MatchesMetadataAsync(source, stage, candidate, ct) ||
            !await DeleteNginxFileAsync(stage, ct))) return;
        if (await MatchesMetadataAsync(source, metadataStage, checkpoint.Candidate, ct))
            _ = await DeleteNginxFileAsync(metadataStage, ct);
    }
}
