using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.App.WebServers;

public sealed partial class WebServerManagerViewModel
{
    [RelayCommand(CanExecute = nameof(CanOpenSiteEditor))]
    private async Task NewSiteAsync()
    {
        if (!CanOpenSiteEditor) return;
        ResetSiteEditor();
        var targetVersion = _siteTargetVersion;
        var selectionVersion = _siteSelectionVersion;
        await LoadCertificatesAsync();
        if (!CanOpenSiteEditor || targetVersion != _siteTargetVersion || selectionVersion != _siteSelectionVersion) return;
        SiteStatusText = Status("webservers.site.new_status");
        if (ShowSiteEditorAsync is not null) await ShowSiteEditorAsync(false);
    }

    public IAppActivation? TimelineActivation { get; set; }

    private bool HasCurrentSite => SiteFactsAvailable && SelectedSite is { } site
        && site.ServerId == SelectedServer?.Id && Sites.Contains(site);
    private bool CanOpenSiteTimeline => HasReadPermission && HasCurrentSite && !IsLoading && TimelineActivation is not null;

    [RelayCommand(CanExecute = nameof(CanOpenSiteTimeline))]
    private void OpenSiteTimeline()
    {
        if (CanOpenSiteTimeline && SelectedSite is { } site)
            TimelineActivation?.OpenLogsTimeline(RelaxKonOS.Protocol.Observability.LogsTimelineSource.WebsiteSite, site.Id);
    }

    [RelayCommand(CanExecute = nameof(CanEditSite))]
    private async Task EditSiteAsync()
    {
        if (!CanEditSite) return;
        if (SelectedSite is null) return;
        var targetVersion = _siteTargetVersion;
        var selectionVersion = _siteSelectionVersion;
        await LoadCertificatesAsync();
        if (!CanEditSite || targetVersion != _siteTargetVersion || selectionVersion != _siteSelectionVersion) return;
        if (ShowSiteEditorAsync is not null) await ShowSiteEditorAsync(true);
    }

    [RelayCommand(CanExecute = nameof(CanSaveSite))]
    private async Task SaveSiteAsync()
    {
        if (!CanSaveSite) return;
        using var cancellation = new CancellationTokenSource();
        _siteSaveCancellation = cancellation;
        IsSavingSite = true;
        try { await SaveSiteCoreAsync(cancellation.Token); }
        finally
        {
            _siteSaveCancellation = null;
            IsSavingSite = false;
        }
    }

    private async Task SaveSiteCoreAsync(CancellationToken cancellationToken)
    {
        var server = SelectedServer;
        var site = _siteEditorSnapshot;
        var siteId = site?.Id;
        var targetVersion = _siteTargetVersion;
        bool IsCurrentConnection() => IsConnected && _siteEditorOpen
            && targetVersion == _siteTargetVersion && SelectedServer?.Id == server?.Id;
        bool IsCurrent() => IsCurrentConnection() && SelectedSite?.Id == siteId;
        if (server is null || !HasManagePermission) return;
        var bindings = SiteBindings
            .Select(binding => new WebServerSiteBindingDto(binding.Domain.Trim(), binding.Port))
            .Where(binding => !string.IsNullOrWhiteSpace(binding.Domain))
            .ToArray();
        if (bindings.Any(binding => binding.Port is < 1 or > 65535))
        {
            await ReportSiteSaveErrorAsync(Status("webservers.site.invalid_port"));
            return;
        }
        var routes = SiteRoutes
            .Where(route => !string.IsNullOrWhiteSpace(route.Path) || !string.IsNullOrWhiteSpace(route.Upstream))
            .Select(route => new WebServerProxyRouteDto(route.Path.Trim(), route.Upstream.Trim(), route.DisableBuffering))
            .ToArray();
        if (routes.Any(route => string.IsNullOrWhiteSpace(route.Upstream) || string.IsNullOrWhiteSpace(route.Path))
            || bindings.Length == 0 || string.IsNullOrWhiteSpace(SiteName) || (string.IsNullOrWhiteSpace(SiteRootPath) && routes.Length == 0)
            || (SiteHttpsEnabled && (SelectedSiteCertificateSource?.Value == SiteCertificateSource.Managed
                ? SelectedSiteCertificate is null : string.IsNullOrWhiteSpace(SiteCertificatePath))))
        {
            await ReportSiteSaveErrorAsync(Status("webservers.site.validation_required"));
            return;
        }
        var dispatched = false;
        var submittedName = SiteName.Trim();
        async Task UnverifiedAsync()
        {
            UnverifiedSiteName = submittedName;
            SiteFactsAvailable = false;
            SaveNotice = Status("webservers.site.unverified", submittedName);
            await ReportSiteSaveErrorAsync(SaveNotice);
        }
        try
        {
            var request = new UpsertWebServerSiteRequest(site?.Id, SiteName.Trim(), bindings,
                string.IsNullOrWhiteSpace(SiteRootPath) ? null : SiteRootPath.Trim(), SiteGrantNginxReadAccess, SiteSpaFallback, routes,
                SelectedSiteCertificateSource?.Value == SiteCertificateSource.Managed ? SelectedSiteCertificate?.Id : null, SiteHttpsEnabled, SiteRedirectHttpToHttps, SiteIpv6Enabled,
                SelectedSiteCertificateSource?.Value == SiteCertificateSource.ServerFiles && !string.IsNullOrWhiteSpace(SiteCertificatePath) ? SiteCertificatePath : null,
                SelectedSiteCertificateSource?.Value == SiteCertificateSource.ServerFiles && !string.IsNullOrWhiteSpace(SitePrivateKeyPath) ? SitePrivateKeyPath : null, site?.UpdatedAt);
            var intent = new NginxPublicationIntent(_publicationRevision, request, null, null);
            var review = await _client.PreviewPublicationAsync(server.Id, intent, cancellationToken);
            if (!IsCurrent() || !HasManagePermission || cancellationToken.IsCancellationRequested) return;
            if (!ValidReview(review, intent) || review!.Name != submittedName || review.Withdraw
                || review.GrantReadAccess != request.GrantNginxReadAccess || siteId != null && review.SiteId != siteId)
            {
                await ReportSiteSaveErrorAsync(Status("webservers.site.publication_drift"));
                return;
            }
            var prompt = Status("webservers.site.publication_review", review.Name,
                string.Join(", ", bindings.Select(b => $"{b.Domain}:{b.Port}")), server.ExecutablePath,
                DateTimeOffset.FromUnixTimeSeconds(review.ExpiresAtUnixSeconds).ToLocalTime().ToString("T")).Resolve();
            if (review.GrantReadAccess) prompt += Environment.NewLine + Text("webservers.site.publication_acl");
            if (ConfirmPublicationAsync == null || !await ConfirmPublicationAsync(prompt)
                || !IsCurrent() || !HasManagePermission || !ValidReview(review, intent)) return;
            var saved = await _authorization.ExecuteAsync(HostElevationCapability.NginxConfigurationWrite, server.Id,
                async () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsCurrent() || !HasManagePermission) throw new OperationCanceledException();
                    var current = await _client.GetCurrentNginxAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsCurrent() || !HasManagePermission) throw new OperationCanceledException();
                    if (current?.ServerId != server.Id)
                    {
                        SelectedServer = null;
                        StatusText = Status("webservers.current.changed");
                        throw new OperationCanceledException();
                    }
                    dispatched = true;
                    var result = await CommitReviewedAsync(server.Id, intent, review, cancellationToken);
                    return result is { Withdrawn: false, Record: { } record } && result.SiteId == review.SiteId
                        && record.Id == review.SiteId ? record : null;
                }, cancellationToken);
            if (cancellationToken.IsCancellationRequested || !IsCurrent()) return;
            if (saved is null || saved.ServerId != server.Id || string.IsNullOrWhiteSpace(saved.Id) ||
                (siteId is not null && saved.Id != siteId))
            {
                await UnverifiedAsync();
                return;
            }
            dispatched = false;
            var refreshed = await LoadSitesAsync();
            if (!IsCurrentConnection()) return;
            if (!refreshed)
            {
                var previous = Sites.FirstOrDefault(site => site.Id == saved.Id);
                if (previous is not null) Sites.Remove(previous);
                Sites.Add(saved);
            }
            SelectedSite = Sites.FirstOrDefault(site => site.Id == saved.Id);
            SiteStatusText = Status(refreshed ? "webservers.site.save_succeeded" : "webservers.site.save_refresh_failed");
            if (CloseSiteEditorAsync is not null) await CloseSiteEditorAsync();
        }
        catch (WebServerApiException exception)
        {
            if (!IsCurrent()) return;
            if (dispatched && ((int?)exception.StatusCode >= 500 || exception.StatusCode == System.Net.HttpStatusCode.RequestTimeout))
            {
                await UnverifiedAsync();
                return;
            }
            var message = IsConfigurationElevationRequired(exception)
                ? Text("webservers.problem.site_elevation_required")
                : SiteSaveProblemText(exception.ProblemCode);
            await ReportSiteSaveErrorAsync(WebServerStatusText.Literal(message));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!IsCurrent()) return;
            if (dispatched) await UnverifiedAsync();
            else await ReportSiteSaveErrorAsync(Status("webservers.site.save_failed"));
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSite))]
    private async Task DeleteSiteAsync()
    {
        if (!CanDeleteSite || SelectedServer is not { } server || SelectedSite is not { } site
            || ConfirmSiteDeletionAsync is not { } confirm) return;
        var target = _siteTargetVersion;
        var selection = _siteSelectionVersion;
        bool SameServer() => target == _siteTargetVersion && HasManagePermission;
        bool Current() => SameServer() && selection == _siteSelectionVersion && HasCurrentSite
            && SelectedSite == site && !_siteEditorOpen;
        var dispatched = false;
        IsLoading = true;
        try
        {
            var intent = new NginxPublicationIntent(_publicationRevision, null, site.Id, site.UpdatedAt);
            var review = await _client.PreviewPublicationAsync(server.Id, intent);
            if (!Current()) return;
            if (!ValidReview(review, intent) || !review!.Withdraw || review.SiteId != site.Id || review.Name != site.Name)
            {
                SiteStatusText = Status("webservers.site.publication_drift");
                return;
            }
            if (!await confirm(Text("webservers.site.delete_title"),
                Status("webservers.site.delete_confirm", site.Name, site.DomainsDisplay, server.ExecutablePath).Resolve())
                || !Current()) return;
            var deleted = await _authorization.ExecuteAsync(HostElevationCapability.NginxConfigurationWrite, server.Id, async () =>
            {
                if (!Current()) return false;
                var current = await _client.GetCurrentNginxAsync();
                if (!Current()) return false;
                if (current?.ServerId != server.Id)
                {
                    SelectedServer = null;
                    StatusText = Status("webservers.current.changed");
                    return false;
                }
                dispatched = true;
                var result = await CommitReviewedAsync(server.Id, intent, review, CancellationToken.None);
                if (result is not { Withdrawn: true, Record: null } || result.SiteId != site.Id)
                    throw new IOException("Publication withdrawal unconfirmed.");
                return true;
            });
            if (!deleted || !SameServer()) return;
            SiteFactsAvailable = false;
            if (SelectedSite == site) ResetSiteEditor();
            Sites.Remove(site);
            var refreshed = await LoadSitesAsync();
            if (SameServer()) SiteStatusText = Status(refreshed
                ? "webservers.site.delete_succeeded" : "webservers.site.delete_refresh_failed");
        }
        catch (WebServerApiException exception)
        {
            if (SameServer()) SiteStatusText = IsConfigurationElevationRequired(exception)
                ? Status("webservers.problem.site_elevation_required")
                : WebServerStatusText.Literal(ProblemText(exception.ProblemCode));
        }
        catch (Exception)
        {
            if (!SameServer()) return;
            if (dispatched) SiteFactsAvailable = false;
            SiteStatusText = Status(dispatched ? "webservers.site.delete_unknown" : "webservers.site.delete_failed");
        }
        finally { IsLoading = false; }
    }

    private static bool IsConfigurationElevationRequired(WebServerApiException exception) =>
        exception.StatusCode == System.Net.HttpStatusCode.Forbidden
        && string.Equals(exception.ProblemCode, "webserver.elevation_required", StringComparison.Ordinal);

    private void ResetSiteEditor()
    {
        SelectedSite = null;
        SiteName = string.Empty;
        SiteBindingsBatch = string.Empty;
        SiteBindings.Clear();
        SiteBindings.Add(new WebServerSiteBindingEditor());
        SiteRootPath = string.Empty;
        SiteGrantNginxReadAccess = false;
        SiteSpaFallback = true;
        SiteRoutes.Clear();
        SiteHttpsEnabled = false;
        SiteRedirectHttpToHttps = false;
        SiteIpv6Enabled = false;
        SelectedSiteCertificate = null;
        SelectedSiteCertificateSource = SiteCertificateSources[0];
        SiteCertificatePath = string.Empty;
        SitePrivateKeyPath = string.Empty;
    }

    partial void OnSiteHttpsEnabledChanged(bool value) => SiteRedirectHttpToHttps = value;

    private async Task LoadCertificatesAsync()
    {
        if (!HasReadPermission) return;
        try
        {
            var certificates = await _certificates.ListAsync();
            if (!HasReadPermission) return;
            var selectedId = SelectedSiteCertificate?.Id ?? SelectedSite?.CertificateId;
            Certificates.Clear();
            foreach (var certificate in certificates.Where(certificate => certificate.Status is CertificateStatus.Active or CertificateStatus.Issued)) Certificates.Add(certificate);
            if (selectedId is { } id)
                SelectedSiteCertificate = Certificates.FirstOrDefault(certificate => certificate.Id == id);
        }
        catch { if (HasReadPermission) Certificates.Clear(); }
    }

    [RelayCommand]
    private Task RefreshCertificatesAsync() => LoadCertificatesAsync();

    [RelayCommand]
    private async Task ChooseSiteCertificateFileAsync()
    {
        var path = await (RequestServerCertificateFileAsync?.Invoke(false) ?? Task.FromResult<string?>(null));
        if (string.IsNullOrWhiteSpace(path)) return;
        SiteCertificatePath = path;
        SelectedSiteCertificateSource = SiteCertificateSources[1];
    }

    [RelayCommand]
    private async Task ChooseSitePrivateKeyFileAsync()
    {
        var path = await (RequestServerCertificateFileAsync?.Invoke(true) ?? Task.FromResult<string?>(null));
        if (!string.IsNullOrWhiteSpace(path))
        {
            SitePrivateKeyPath = path;
            SelectedSiteCertificateSource = SiteCertificateSources[1];
        }
    }

    [RelayCommand]
    private async Task ChooseSiteRootDirectoryAsync()
    {
        var path = await (RequestSiteRootDirectoryAsync?.Invoke() ?? Task.FromResult<string?>(null));
        if (!string.IsNullOrWhiteSpace(path))
        {
            SiteRootPath = path;
            SiteGrantNginxReadAccess = true;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshSites))]
    private async Task RefreshSitesAsync()
    {
        if (!CanRefreshSites) return;
        IsLoading = true;
        try
        {
            if (!await LoadSitesAsync())
            {
                if (_pendingPublication is { } pending && _publicationRevision is { Length: 64 } revision
                    && SelectedServer is { } server && HasManagePermission)
                    await ReviewPendingPublicationAsync(server.Id, pending, revision);
                return;
            }
            if (UnverifiedSiteName is not { } name || SiteEditorTargetChanged) return;
            var changed = _siteEditorSnapshot is { } original
                ? Sites.FirstOrDefault(item => item.Id == original.Id)?.UpdatedAt != original.UpdatedAt
                : Sites.Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            if (changed)
                SaveNotice = Status("webservers.site.review_remote", name);
            else
            {
                UnverifiedSiteName = null;
                SaveNotice = Status("webservers.site.retry_save");
            }
        }
        finally { IsLoading = false; }
    }

    private async Task<NginxPublicationResult?> CommitReviewedAsync(string instance, NginxPublicationIntent intent,
        NginxPublicationReview review, CancellationToken ct)
    {
        var id = review.OperationId;
        try
        {
            var result = await _client.CommitPublicationAsync(instance, new(intent, review, true), ct);
            if (result?.OperationId == id) return result;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is IOException or System.Text.Json.JsonException
            or OperationCanceledException or HttpRequestException { StatusCode: null } ||
            ex is HttpRequestException http && (int?)http.StatusCode >= 500))
        {
            // A lost response can only trigger reads. Never reissue the signed change.
        }
        if (!IsConnected || !HasReadPermission || SelectedServer?.Id != instance) return null;
        try
        {
            var receipt = await _client.GetPublicationReceiptAsync(instance, id, ct);
            if (receipt is not { Outcome: "committed" } || receipt.OperationId != id || receipt.Withdrawn != review.Withdraw) return null;
            var facts = await _client.ListPublicationsAsync(instance, ct);
            if (facts?.Revision == null || facts.PendingOperationId != null) return null;
            var current = facts.Records.SingleOrDefault(r => r.Id == review.SiteId);
            if (review.Withdraw) return current == null && receipt.UpdatedAt == null ? new(id, review.SiteId, null, true) : null;
            return current != null && current.ServerId == instance && current.UpdatedAt == receipt.UpdatedAt
                ? new(id, review.SiteId, current, false) : null;
        }
        catch (HttpRequestException)
        {
            // A failed receipt lookup cannot establish that the original command was refused.
            return null;
        }
    }

    private async Task ReviewPendingPublicationAsync(string instance, Guid id, string revision)
    {
        var version = _siteReadVersion;
        bool Current() => IsConnected && HasManagePermission && SelectedServer?.Id == instance
            && _siteReadVersion == version && _publicationRevision == revision && _pendingPublication == id;
        try
        {
            var proof = await _client.GetPublicationReceiptAsync(instance, id);
            if (!Current() || proof is not { Outcome: "unconfirmed" } || proof.OperationId != id) return;
            var message = Status("webservers.site.accept_facts_prompt", id).Resolve();
            var accepted = _siteEditorOpen
                ? ConfirmPublicationAsync != null && await ConfirmPublicationAsync(message)
                : ConfirmServiceActionAsync != null && await ConfirmServiceActionAsync(Text("webservers.site.accept_facts"), message);
            if (!accepted || !Current()) return;
            var result = await _authorization.ExecuteAsync(HostElevationCapability.NginxConfigurationWrite, instance,
                async () => Current() ? await _client.AcknowledgePublicationAsync(instance, id, new(revision, true)) : null);
            if (Current() && result is { Outcome: "acknowledged" } && result.OperationId == id) await LoadSitesAsync();
        }
        catch (Exception)
        {
            if (Current()) SiteStatusText = Status("webservers.site.publication_pending", id);
        }
    }

    private bool ValidReview(NginxPublicationReview? review, NginxPublicationIntent intent) =>
        SiteFactsAvailable && review is { ReviewId.Length: 64 } && review.OperationId != Guid.Empty && review.ReviewId.All(char.IsAsciiHexDigitLower)
        && review.ExpectedRevision == _publicationRevision && review.ExpectedRevision == intent.ExpectedRevision
        && !string.IsNullOrWhiteSpace(review.SiteId) && review.ExpiresAtUnixSeconds > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        && review.ExpiresAtUnixSeconds <= DateTimeOffset.UtcNow.AddMinutes(6).ToUnixTimeSeconds();

    private async Task<bool> LoadSitesAsync()
    {
        var server = SelectedServer;
        var version = ++_siteReadVersion;
        _pendingPublication = null;
        SiteFactsAvailable = false;
        if (server is null || !HasReadPermission) return false;
        try
        {
            var publications = await _client.ListPublicationsAsync(server.Id);
            var sites = publications?.Records;
            if (!HasReadPermission || version != _siteReadVersion || SelectedServer?.Id != server.Id) return false;
            if (sites is null || sites.Any(site => site.ServerId != server.Id))
            {
                SiteStatusText = Status("webservers.site.list_failed");
                return false;
            }
            var selectedId = SelectedSite?.Id;
            Sites.Clear();
            foreach (var site in sites) Sites.Add(site);
            if (selectedId is not null) SelectedSite = Sites.FirstOrDefault(site => site.Id == selectedId);
            _publicationRevision = publications?.Revision;
            _pendingPublication = publications?.PendingOperationId;
            if (_pendingPublication is { } pending)
            {
                SiteStatusText = Status("webservers.site.publication_pending", pending);
                return false;
            }
            SiteFactsAvailable = _publicationRevision is { Length: 64 } revision && revision.All(char.IsAsciiHexDigitLower);
            if (!SiteFactsAvailable)
            {
                SiteStatusText = Status("webservers.site.publication_drift");
                return false;
            }
            SiteStatusText = Sites.Count == 0
                ? Status("webservers.site.list_empty")
                : Status("webservers.site.list_ready", Sites.Count);
            return true;
        }
        catch (Exception)
        {
            if (HasReadPermission && version == _siteReadVersion && SelectedServer?.Id == server.Id)
                SiteStatusText = Status("webservers.site.list_failed");
            return false;
        }
    }

    private async Task ReportSiteSaveErrorAsync(WebServerStatusText message)
    {
        SiteStatusText = message;
        if (ShowSiteSaveErrorAsync is not null) await ShowSiteSaveErrorAsync(message.Resolve());
    }

    [RelayCommand]
    private void AddSiteBinding() => SiteBindings.Add(new WebServerSiteBindingEditor());

    [RelayCommand]
    private void RemoveSiteBinding(WebServerSiteBindingEditor? binding)
    {
        if (binding is not null) SiteBindings.Remove(binding);
    }

    [RelayCommand]
    private void AddSiteRoute() => SiteRoutes.Add(new WebServerProxyRouteEditor());

    [RelayCommand]
    private void RemoveSiteRoute(WebServerProxyRouteEditor? route)
    {
        if (route is not null) SiteRoutes.Remove(route);
    }

    /// <summary>Converts pasted <c>domain:port</c> rows into independently editable binding pairs.</summary>
    [RelayCommand]
    private void GenerateSiteBindings()
    {
        var generated = SiteBindingsBatch
            .Split(['\r', '\n', ',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ParseSiteBinding)
            .ToArray();
        if (generated.Length == 0) return;
        if (SiteBindings.Count == 1 && string.IsNullOrWhiteSpace(SiteBindings[0].Domain)) SiteBindings.Clear();
        foreach (var binding in generated)
            if (!SiteBindings.Any(item => item.PortText == binding.PortText &&
                string.Equals(item.Domain, binding.Domain, StringComparison.OrdinalIgnoreCase))) SiteBindings.Add(binding);
        SiteBindingsBatch = string.Empty;
    }

    private bool CanOpenSiteDirectory(WebServerSiteDto? site) =>
        HasReadPermission && SiteFactsAvailable && TryOpenFileBrowser is not null &&
        site is { HasRootPath: true } && site.ServerId == SelectedServer?.Id &&
        Sites.Any(current => ReferenceEquals(current, site));

    [RelayCommand(CanExecute = nameof(CanOpenSiteDirectory))]
    private void OpenSiteDirectory(WebServerSiteDto? site)
    {
        if (!CanOpenSiteDirectory(site)) return;
        var opened = TryOpenFileBrowser!(site!.RootPath!);
        FailedDirectorySite = !opened && CanOpenSiteDirectory(site) ? site : null;
    }

    private static WebServerSiteBindingEditor ParseSiteBinding(string value)
    {
        var separator = value.LastIndexOf(':');
        if (separator > 0 && (value.IndexOf(':') == separator || value.StartsWith('[') && value[separator - 1] == ']'))
            return new WebServerSiteBindingEditor(value[..separator].Trim('[', ']')) { PortText = value[(separator + 1)..] };
        return new WebServerSiteBindingEditor(value.Trim('[', ']'));
    }

}
