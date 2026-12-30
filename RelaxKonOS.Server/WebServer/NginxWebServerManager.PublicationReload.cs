using System.Text;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.Server.WebServer;

internal sealed partial class NginxWebServerManager
{
    private sealed record PublicationDraft(Guid Id, string Directory, string SiteId, bool UpdateBinding,
        WebServerSiteDto[] Sites, string? Previous, string? PreviousConfig)
    {
        public PublicationCheckpoint? Before { get; set; }
        public PublicationCheckpoint? Prepared { get; set; }
    }

    private bool WindowsManagedPublication(WebServerDto instance)
    {
        if (!OperatingSystem.IsWindows() || instance.ManagementMode != WebServerManagementMode.Managed) return false;
        var layout = GetManagedLayout();
        return instance.Id == layout.InstanceId && instance.ExecutablePath == layout.ExecutablePath &&
            instance.ConfigurationPath == layout.ConfigurationPath;
    }

    private bool ProtectsPublication(WebServerDto instance) =>
        UsesSystemPackageNginx(instance) || WindowsManagedPublication(instance);

    private async Task<PublicationDraft?> PublicationDraftAsync(Guid? operation, WebServerDto instance,
        string directory, string siteId, bool updateBinding, IReadOnlyList<WebServerSiteDto> sites,
        WebServerSiteDto? original, string? previous, CancellationToken ct)
    {
        if (operation is not { } id) return null;
        string? previousConfig = null;
        if (original != null && ProtectsPublication(instance))
        {
            var config = Path.Combine(directory, siteId + ".conf");
            var source = new NginxDirectorySource([directory]);
            previousConfig = Fingerprint(await source.CaptureAsync(config, ct));
            if (!await MatchesRecordAsync(directory, original, ct) ||
                !await MatchesMetadataAsync(source, config, previousConfig, ct))
                throw new WebServerSiteConflictException("webserver.site_changed");
        }
        return new(id, directory, siteId, updateBinding,
            sites.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToArray(), previous, previousConfig);
    }

    // The old config may still be parked while systemd processes the reload.
    // Only allow the exact original file through the ordinary graph check.
    private async Task<string?> PublicationGraphAsync(WebServerDto instance, IReadOnlyList<WebServerSiteDto> sites,
        string directory, string siteId, string? original, CancellationToken ct)
    {
        var config = Path.Combine(directory, siteId + ".conf");
        var backup = config + ".rollback";
        Dictionary<string, string>? allowed = null;
        if (original != null)
        {
            var image = await new NginxDirectorySource([directory]).CaptureAsync(backup, ct);
            if (Fingerprint(image) != original) return null;
            allowed = new(StringComparer.Ordinal) { [config] = Encoding.UTF8.GetString(image.Bytes) };
        }
        else if (!IsAbsent(backup)) return null;
        return await PublicationRevisionAsync(instance, sites, ct, observeOnly: true, routeBackups: allowed);
    }

    private async Task<string?> ReloadPublicationAsync(WebServerDto instance, PublicationDraft draft, CancellationToken ct)
    {
        var checkpoint = await StagePublicationAsync(instance, draft, true, ct);
        if (checkpoint == null) return "webserver.site_save_failed";
        draft.Prepared = checkpoint;
        var reply = await RunTrackedReloadAsync(draft.Id, ct);
        if (reply.NginxReloadReceipt is not { } receipt || receipt.OperationId != draft.Id ||
            reply.Success != receipt.Succeeded) return UnverifiedSiteReload;
        return receipt.Succeeded ? null : "webserver.site_reload_failed";
    }

    private async Task<bool> FinalizePublicationGraphAsync(WebServerDto instance,
        IReadOnlyList<WebServerSiteDto> sites, string directory, PublicationCheckpoint checkpoint, CancellationToken ct)
    {
        if (checkpoint.WindowsReloadPending || checkpoint.TrackedReload && !UsesSystemPackageNginx(instance)) return false;
        var backup = Path.Combine(directory, checkpoint.SiteId + ".conf.rollback");
        if (!IsAbsent(backup))
        {
            if (!ProtectsPublication(instance) || checkpoint.PreviousConfig == null ||
                checkpoint.Revision != await PublicationGraphAsync(instance, sites, directory, checkpoint.SiteId,
                    checkpoint.PreviousConfig, ct) ||
                !await MatchesMetadataAsync(new NginxDirectorySource([directory]), backup, checkpoint.PreviousConfig, ct) ||
                !await DeleteNginxFileAsync(backup, ct)) return false;
        }
        return IsAbsent(backup) && checkpoint.Revision == await PublicationRevisionAsync(instance, sites, ct, observeOnly: true);
    }
}
