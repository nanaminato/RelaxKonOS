using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.Server.WebServer;

// Ordered after the operation ledger has converted interrupted admissions to
// unconfirmed receipts. No discovery, key access or helper call on a clean boot.
internal sealed class NginxPublicationRecovery(WebServerOperationStore operations,
    NginxWebServerManager manager) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) =>
        operations.RecoverPublicationsAsync(manager.RecoverPublicationAsync, cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed partial class NginxWebServerManager
{
    // The path stamp covers every parent and the file identity. Moving the
    // same inode between names in this directory preserves this evidence.
    private static string Fingerprint(NginxFileImage image) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            image.PathStamp, image.Security, Content = SHA256.HashData(image.Bytes)
        })));

    private static async Task<string?> PreviousMetadataAsync(string directory, IReadOnlyList<WebServerSiteDto> sites,
        CancellationToken ct)
    {
        var file = Path.Combine(directory, "sites.json");
        if (IsAbsent(file) && sites.Count == 0) return null;
        var image = await new NginxDirectorySource([directory]).CaptureAsync(file, ct);
        var actual = JsonSerializer.Deserialize<List<WebServerSiteDto>>(image.Bytes, SiteJson);
        if (JsonSerializer.Serialize(actual, SiteJson) != JsonSerializer.Serialize(sites, SiteJson))
            throw new WebServerSiteConflictException("webserver.site_changed");
        return Fingerprint(image);
    }

    private static string MetadataStage(string directory, Guid id) => Path.Combine(directory, $"sites.{id:N}.stage");

    private async Task<PublicationCheckpoint?> StagePublicationAsync(WebServerDto instance,
        PublicationDraft draft, bool tracked, CancellationToken ct, bool windowsReloadPending = false)
    {
        var directory = draft.Directory;
        var stage = MetadataStage(directory, draft.Id);
        var content = JsonSerializer.Serialize(draft.Sites, SiteJson);
        var source = new NginxDirectorySource([directory]);
        if (draft.Before == null && (!IsAbsent(stage) || !await WriteNginxFileAsync(stage, content, ct))) return null;
        var image = await source.CaptureAsync(stage, ct);
        if (!image.Bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(content))) return null;
        if (draft.Before is { } pending && (Fingerprint(image) != pending.Candidate ||
            !await MatchesMetadataAsync(source, Path.Combine(directory, draft.SiteId + ".conf"),
                pending.Undo!.CandidateConfig, ct))) return null;
        var revision = await PublicationGraphAsync(instance, draft.Sites, directory, draft.SiteId,
            draft.PreviousConfig, ct);
        if (revision == null || !await MatchesMetadataAsync(source, Path.Combine(directory, "sites.json"), draft.Previous, ct))
            return null;
        var checkpoint = new PublicationCheckpoint(draft.SiteId, draft.UpdateBinding, draft.Previous,
            Fingerprint(image), revision, tracked, draft.PreviousConfig, WindowsReloadPending: windowsReloadPending);
        await operations.PreparePublicationAsync(draft.Id, checkpoint, ct);
        return checkpoint;
    }

    private async Task<bool> CommitSiteRecordsAsync(WebServerDto instance, string directory,
        IReadOnlyList<WebServerSiteDto> sites, PublicationDraft? draft, CancellationToken ct)
    {
        if (draft == null) return await WriteSiteMetadataAsync(directory, sites, ct);
        var checkpoint = draft.Prepared ?? await StagePublicationAsync(instance, draft, false, ct);
        if (checkpoint == null) return false;
        var stage = MetadataStage(directory, draft.Id);
        var path = Path.Combine(directory, "sites.json");
        var source = new NginxDirectorySource([directory]);
        if (!await MatchesMetadataAsync(source, path, checkpoint.Previous, ct) ||
            !await MatchesMetadataAsync(source, stage, checkpoint.Candidate, ct) ||
            !await FinalizePublicationGraphAsync(instance, draft.Sites, directory, checkpoint, ct) ||
            !await MatchesMetadataAsync(source, path, checkpoint.Previous, ct) ||
            !await MatchesMetadataAsync(source, stage, checkpoint.Candidate, ct) ||
            !await MoveNginxFileAsync(stage, path, overwrite: checkpoint.Previous != null, ct)) return false;
        return await MatchesMetadataAsync(source, path, checkpoint.Candidate, ct);
    }

    private static async Task<bool> MatchesMetadataAsync(NginxDirectorySource source, string file,
        string? expected, CancellationToken ct) =>
        expected == null ? IsAbsent(file) : !IsAbsent(file) && Fingerprint(await source.CaptureAsync(file, ct)) == expected;

    internal async Task<NginxPublicationResult?> RecoverPublicationAsync(string instanceId, Guid id, bool withdrawn,
        PublicationCheckpoint checkpoint, CancellationToken ct)
    {
        if (checkpoint.WindowsReloadPending || id == Guid.Empty || !SiteIdPattern().IsMatch(checkpoint.SiteId)) return null;
        var instance = (await DiscoverAsync(ct)).SingleOrDefault(i => i.Id == instanceId);
        if (instance?.ManagementMode is not (WebServerManagementMode.Managed or WebServerManagementMode.Integrated)
            || GetSitesDirectory(instance) is not { } directory) return null;
        await IntegrationGate.WaitAsync(ct);
        try
        {
            var source = new NginxDirectorySource([directory]);
            var path = Path.Combine(directory, "sites.json");
            var stage = MetadataStage(directory, id);
            if (checkpoint.Undo != null)
            {
                if (!checkpoint.TrackedReload && ProtectsPublication(instance) &&
                    withdrawn == (checkpoint.Undo.CandidateConfig == null))
                    await RestoreUnsentPublicationAsync(instance, directory, id, checkpoint, ct);
                return null; // Never commit a change which did not reach reload.
            }
            var backup = Path.Combine(directory, $"sites.{id:N}.rollback");
            var staged = !IsAbsent(stage);
            var image = await source.CaptureAsync(staged ? stage : path, ct);
            if (Fingerprint(image) != checkpoint.Candidate) return null;
            var sites = JsonSerializer.Deserialize<List<WebServerSiteDto>>(image.Bytes, SiteJson);
            if (sites == null || sites.Any(s => s.ServerId != instanceId)) return null;
            var record = sites.SingleOrDefault(s => s.Id == checkpoint.SiteId);
            if (withdrawn != (record == null)) return null;
            async Task<bool> GraphMatchesAsync() =>
                checkpoint.Revision == await PublicationRevisionAsync(instance, sites, ct, observeOnly: true);

            if (staged)
            {
                if (!await MatchesMetadataAsync(source, backup, IsAbsent(backup) ? null : checkpoint.Previous, ct) ||
                    !await MatchesMetadataAsync(source, path, IsAbsent(backup) ? checkpoint.Previous : null, ct)) return null;
            }
            if (!await FinalizePublicationGraphAsync(instance, sites, directory, checkpoint, ct)) return null;
            if (staged)
            {
                // Never replace an unexpected destination during recovery. Keep
                // the previous file until the new metadata and graph agree.
                if (checkpoint.Previous != null && IsAbsent(backup))
                {
                    if (!await MatchesMetadataAsync(source, path, checkpoint.Previous, ct) ||
                        !await MoveNginxFileAsync(path, backup, false, ct)) return null;
                }
                if (!await MatchesMetadataAsync(source, backup, checkpoint.Previous, ct) || !IsAbsent(path)
                    || !await MatchesMetadataAsync(source, stage, checkpoint.Candidate, ct)
                    || !await MoveNginxFileAsync(stage, path, false, ct)) return null;
            }

            if (!IsAbsent(stage) || !await MatchesMetadataAsync(source, path, checkpoint.Candidate, ct)
                || !await GraphMatchesAsync()) return null;
            if (!IsAbsent(backup) && (!await MatchesMetadataAsync(source, backup, checkpoint.Previous, ct)
                || !await DeleteNginxFileAsync(backup, ct))) return null;
            if (checkpoint.UpdateBinding)
            {
                if (record == null) await metadata.SetBindingAsync(instanceId, checkpoint.SiteId, null, ct);
                else await RecordCertificateBindingAsync(instance, record, directory, ct);
            }
            if (!await MatchesMetadataAsync(source, path, checkpoint.Candidate, ct) || !await GraphMatchesAsync()) return null;
            return new(id, checkpoint.SiteId, record, withdrawn);
        }
        finally { IntegrationGate.Release(); }
    }
}
