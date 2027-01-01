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
    private bool _cancelRequested;
    private bool _cancelFailed;

    [RelayCommand(CanExecute = nameof(CanCancelOperation))]
    private async Task CancelOperationAsync()
    {
        if (!CanCancelOperation || _currentOperationId is not { } id || _operationCts is null) return;
        var token = _operationCts.Token;
        try
        {
            var result = await _client.CancelOperationAsync(id, token);
            if (!IsConnected || _currentOperationId != id) return;
            _cancelRequested = result?.OperationId == id;
        }
        catch (Exception)
        {
            if (!IsConnected || _currentOperationId != id) return;
            _cancelRequested = false;
        }
        _cancelFailed = !_cancelRequested;
        OperationText = Status(_cancelRequested ? "webservers.operation.cancelling" : "webservers.operation.cancel_failed");
        CancelOperationCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedServerChanged(WebServerDto? value)
    {
        _siteSaveCancellation?.Cancel();
        _siteTargetVersion++;
        OnPropertyChanged(nameof(SiteEditorTargetChanged));
        OnPropertyChanged(nameof(SiteEditorTargetChangeText));
        SiteFactsAvailable = false;
        _siteReadVersion++;
        SelectedStatusText = string.Empty;
        SelectedRuntimeState = WebServerRuntimeState.Unknown;
        TestResultText = string.Empty;
        SelectedSite = null;
        Sites.Clear();
        if (value is not null)
        {
            _ = RefreshStatusAsync();
            _ = LoadSitesAsync();
        }
    }

    partial void OnSelectedSiteChanged(WebServerSiteDto? value)
    {
        FailedDirectorySite = null;
        if (_siteEditorOpen && value?.Id != _siteEditorSiteId)
            _siteSaveCancellation?.Cancel();
        _siteSelectionVersion++;
        OnPropertyChanged(nameof(SiteEditorTargetChanged));
        OnPropertyChanged(nameof(SiteEditorTargetChangeText));
        if (_siteEditorOpen && !IsSavingSite) return;
        if (value is null) return;
        SiteName = value.Name;
        SiteBindingsBatch = string.Empty;
        SiteBindings.Clear();
        foreach (var binding in value.Bindings)
            SiteBindings.Add(new WebServerSiteBindingEditor(binding.Domain, binding.Port));
        SiteRootPath = value.RootPath ?? string.Empty;
        SiteGrantNginxReadAccess = false;
        SiteSpaFallback = value.SpaFallback;
        SiteRoutes.Clear();
        foreach (var route in value.Routes)
            SiteRoutes.Add(new WebServerProxyRouteEditor(route.Path, route.Upstream, route.DisableBuffering));
        SiteHttpsEnabled = value.HttpsEnabled;
        SiteRedirectHttpToHttps = value.RedirectHttpToHttps;
        SiteIpv6Enabled = value.Ipv6Enabled;
        SelectedSiteCertificate = Certificates.FirstOrDefault(certificate => certificate.Id == value.CertificateId);
        SiteCertificatePath = value.CertificatePath ?? string.Empty;
        SitePrivateKeyPath = value.PrivateKeyPath ?? string.Empty;
        SelectedSiteCertificateSource = SiteCertificateSources[value.CertificatePath is null ? 0 : 1];
    }

    partial void OnSelectedSiteCertificateChanged(CertificateDto? value)
    {
        if (value is not null)
            SelectedSiteCertificateSource = SiteCertificateSources[0];
    }

    private async Task RunOperationAsync(string kindKey, Func<CancellationToken, Task<WebServerOperationDto?>> start)
    {
        if (!HasManagePermission)
        {
            StatusText = Status("webservers.permission.manage_required");
            return;
        }

        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        var token = _operationCts.Token;
        var target = _siteTargetVersion;
        OperationLog = string.Empty;
        _lastOperationLogText = string.Empty;
        IsOperationRunning = true;
        OperationText = Status("webservers.operation.starting", OperationName(kindKey));
        try
        {
            var operation = await start(token);
            if (!HasReadPermission || target != _siteTargetVersion) return;
            if (operation is null)
            {
                OperationText = Status("webservers.operation.not_found");
                return;
            }
            if (operation.OperationId == Guid.Empty)
            {
                OperationText = Status("webservers.operation.rejected", ProblemText(operation.ProblemCode));
                await ShowPrivilegedHelperUnavailableAsyncIfNeeded(operation.ProblemCode);
                return;
            }
            _currentOperationId = operation.OperationId;
            CancelOperationCommand.NotifyCanExecuteChanged();
            operation = await PollOperationAsync(operation, token);
            if (!HasReadPermission || target != _siteTargetVersion) return;
            switch (operation.State)
            {
                case WebServerOperationState.Succeeded:
                {
                    OperationText = Status("webservers.operation.succeeded", OperationName(kindKey));
                    break;
                }
                case WebServerOperationState.Cancelled:
                    OperationText = Status("webservers.operation.cancelled");
                    break;
                default:
                    OperationText = Status("webservers.operation.failed", OperationName(kindKey), ProblemText(operation.ProblemCode));
                    await ShowPrivilegedHelperUnavailableAsyncIfNeeded(operation.ProblemCode);
                    break;
            }
        }
        catch (ServiceStateChangedException)
        {
            if (HasReadPermission && target == _siteTargetVersion)
                OperationText = Status("webservers.operation.state_changed");
        }
        catch (OperationCanceledException)
        {
            if (IsConnected) OperationText = Status(_currentOperationId.HasValue
                ? "webservers.operation.unverified" : "webservers.operation.cancelled");
        }
        catch (WebServerApiException exception)
        {
            if (!IsConnected) return;
            OperationText = Status("webservers.operation.failed", OperationName(kindKey), ProblemText(exception.ProblemCode));
            await ShowPrivilegedHelperUnavailableAsyncIfNeeded(exception.ProblemCode);
        }
        catch (Exception)
        {
            if (IsConnected) OperationText = _currentOperationId.HasValue
                ? Status("webservers.operation.unverified")
                : Status("webservers.operation.exception", OperationName(kindKey), Text("webservers.error.request_failed"));
        }
        finally
        {
            _currentOperationId = null;
            _cancelRequested = _cancelFailed = false;
            IsOperationRunning = false;
            _operationCts?.Dispose();
            _operationCts = null;
            if (target == _siteTargetVersion && HasReadPermission) await RefreshStatusAsync();
        }
    }

    private async Task<WebServerOperationDto> PollOperationAsync(WebServerOperationDto operation, CancellationToken cancellationToken)
    {
        while (operation.State is WebServerOperationState.Queued or WebServerOperationState.Running)
        {
            if (!_cancelRequested && !_cancelFailed)
                OperationText = Status("webservers.operation.progress", OperationName(operation.Kind), OperationStage(operation.Kind, operation.Stage));
            await Task.Delay(PollInterval, cancellationToken);
            var updated = await _client.GetOperationAsync(operation.OperationId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (updated is null || updated.OperationId != operation.OperationId || updated.InstanceId != operation.InstanceId)
                throw new InvalidOperationException("Cannot verify the web server operation.");
            operation = updated;
        }
        return operation;
    }

    private bool HasReadPermission => !_disposed && _windowConnection.IsCurrent && _permissions.IsGranted(AppPermissions.ServerWebServersRead);
    private bool HasManagePermission => HasReadPermission && _windowConnection.IsController && _permissions.IsGranted(AppPermissions.ServerWebServersManage);
    private bool CanRefresh => HasReadPermission && !IsSavingSite && !IsLoading && !IsOperationRunning;
    private bool CanRefreshSites => HasReadPermission && !IsSavingSite && !IsLoading && !IsOperationRunning && SelectedServer is not null;
    // A server from an older deployment can omit the capabilities object. Treat that response as
    // read-only instead of letting command re-evaluation crash while the DataGrid selects it.
    private bool CanRefreshStatus => HasReadPermission && !IsLoading && !IsOperationRunning && SelectedServer?.Capabilities?.CanRead == true;
    private bool CanTestConfiguration => HasManagePermission && !IsLoading && !IsOperationRunning && SelectedServer?.Capabilities?.CanTestConfiguration == true;
    private bool CanEnableAcmeHttp01 => CanManageSites;
    private bool CanStart => IsManagedServer && SelectedRuntimeState == WebServerRuntimeState.Stopped && HasManagePermission && !IsLoading && !IsOperationRunning && SelectedServer?.Capabilities?.CanStart == true;
    private bool CanStop => IsManagedServerRunning && HasManagePermission && !IsLoading && !IsOperationRunning && SelectedServer?.Capabilities?.CanStop == true;
    private bool CanToggleManaged => IsManagedServerRunning ? CanStop : CanStart;
    private bool CanRestart => IsManagedServerRunning && HasManagePermission && !IsLoading && !IsOperationRunning && SelectedServer?.Capabilities?.CanRestart == true;
    private bool CanReload => SelectedRuntimeState == WebServerRuntimeState.Running && HasManagePermission && !IsLoading && !IsOperationRunning && SelectedServer?.Capabilities?.CanReload == true;
    private bool CanManageSites => HasManagePermission && SiteFactsAvailable && !IsSavingSite && !IsLoading && !IsOperationRunning && SelectedServer?.ManagementMode is WebServerManagementMode.Integrated or WebServerManagementMode.Managed;
    private bool CanSaveSite => UnverifiedSiteName is null && CanManageSites && _siteEditorOpen && _siteEditorTargetVersion == _siteTargetVersion && SelectedSite?.Id == _siteEditorSiteId;
    private bool CanOpenSiteEditor => CanManageSites;
    private bool CanEditSite => CanManageSites && HasCurrentSite;
    private bool CanDeleteSite => CanEditSite && !_siteEditorOpen && ConfirmSiteDeletionAsync is not null;
    private bool CanCancelOperation => HasManagePermission && IsOperationRunning && _currentOperationId.HasValue && !_cancelRequested;

    private string OperationName(string kind) => kind switch
    {
        "install" => Text("webservers.operation.kind.install"),
        "integrate" => Text("webservers.operation.kind.integrate"),
        "uninstall" => Text("webservers.operation.kind.uninstall"),
        "start" => Text("webservers.operation.kind.start"),
        "stop" => Text("webservers.operation.kind.stop"),
        "restart" => Text("webservers.operation.kind.restart"),
        "reload" => Text("webservers.operation.kind.reload"),
        "enable-acme-http01" => Text("webservers.operation.kind.enable_acme_http01"),
        _ => Text("webservers.operation.kind.unknown"),
    };

    private string RuntimeStateText(WebServerRuntimeState state) => state switch
    {
        WebServerRuntimeState.Running => Text("webservers.enum.runtime.running"),
        WebServerRuntimeState.Stopped => Text("webservers.enum.runtime.stopped"),
        _ => Text("webservers.enum.runtime.unknown"),
    };

    private string OperationStage(string kind, string stage) => (kind, stage) switch
    {
        (_, "queued") => Text("webservers.operation.stage.queued"),
        (_, "running" or "native-reload-dispatch") => Text("webservers.operation.stage.running"),
        (_, "native-recovery-required") => ProblemText("webserver.native_recovery_required"),
        ("install", "installer_running") => Text("webservers.operation.stage.installer_running"),
        ("install", "installing_package") => Text("webservers.operation.stage.installing_package"),
        ("install", "downloading") => Text("webservers.operation.stage.downloading"),
        ("install", "extracting") => Text("webservers.operation.stage.extracting"),
        ("install", "removing_existing_installation") => Text("webservers.operation.stage.removing_existing_installation"),
        ("install", "verifying_layout") => Text("webservers.operation.stage.verifying_layout"),
        ("install", "validating_configuration") => Text("webservers.operation.stage.validating_configuration"),
        ("install", "finalizing") => Text("webservers.operation.stage.finalizing"),
        _ => Text("webservers.operation.stage.unknown"),
    };

    private string ProblemText(string? problemCode)
    {
        if (FormatHostProblem?.Invoke(problemCode) is { } helperMessage) return helperMessage;
        if (string.IsNullOrWhiteSpace(problemCode) || !problemCode.StartsWith("webserver.", StringComparison.Ordinal))
            return Text("webservers.problem.unknown");
        return Text($"webservers.problem.{problemCode["webserver.".Length..]}", Text("webservers.problem.unknown"));
    }

    private string SiteSaveProblemText(string problemCode) => ProblemText(problemCode);

    private Task ShowPrivilegedHelperUnavailableAsyncIfNeeded(string? problemCode) =>
        FormatHostProblem?.Invoke(problemCode) is not null
            ? ShowPrivilegedHelperUnavailableAsync?.Invoke(problemCode) ?? Task.CompletedTask
            : Task.CompletedTask;

}
