using RelaxKonOS.UI.ServerInstallation;
using RelaxKonOS.UI;
using System.Collections.ObjectModel;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.AppSDK;
using System.Collections;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

namespace RelaxKonOS.Client.ViewModels.ServerCenter;

public partial class ServerCenterViewModel
{
    [RelayCommand(CanExecute = nameof(CanRecover))]
    private Task RecoverAsync(CancellationToken cancellationToken = default) =>
        PerformInstalledOperationAsync(ServerDeploymentKind.Repair, cancellationToken, recovering: true);

    private bool CanRecover() => CanProbeHost() && HasIncompleteInstallation && SelectedPlatform?.Platform == HostPlatformKind.Linux;

    private bool CanRemoveHost() => !IsBusy && SelectedHost is not null;

    [RelayCommand(CanExecute = nameof(CanMaintain))]
    private Task RepairAsync(CancellationToken cancellationToken = default) =>
        PerformInstalledOperationAsync(ServerDeploymentKind.Repair, cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRollback))]
    private Task RollbackAsync(CancellationToken cancellationToken = default) =>
        PerformInstalledOperationAsync(ServerDeploymentKind.Rollback, cancellationToken);

    [RelayCommand(CanExecute = nameof(CanUninstall))]
    private Task UninstallAsync(CancellationToken cancellationToken = default) =>
        PerformInstalledOperationAsync(
            ServerDeploymentKind.Uninstall,
            cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRefreshOperation))]
    private async Task RefreshOperationAsync(CancellationToken cancellationToken = default)
    {
        var target = SelectedHost;
        var platform = SelectedPlatform;
        var record = SelectedOperation;
        if (target is null || platform is null || record is null || !CanRefreshOperation()) return;
        var generation = _historyGeneration;
        bool Current() => generation == _historyGeneration && SelectedOperation?.OperationId == record.OperationId
            && SelectedHost?.HostId == target.HostId && SelectedPlatform == platform;

        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            var tools = await _releaseSource.ResolveToolsAsync(platform.Platform, cancellationToken).ConfigureAwait(true);
            if (!Current()) return;
            if (tools is null)
            {
                ErrorMessage = T("server_center.install_script_unavailable", "The bundled installation script is unavailable. Rebuild or reinstall this client.");
                return;
            }
            var credential = await ResolveCredentialAsync(target, cancellationToken).ConfigureAwait(true);
            if (credential is null || !Current()) return;
            await using var session = await _connections.ConnectAsync(
                target.HostId,
                credential,
                DateTimeOffset.UtcNow,
                cancellationToken).ConfigureAwait(true);
            await using var launcher = tools.OpenLauncher();

            var client = new ServerCenterDeploymentClient(session.Transport);
            var staged = await client.StageQueryAsync(record.OperationId, platform.Platform, launcher, cancellationToken)
                .ConfigureAwait(true);
            var receipt = await client.QueryAsync(staged, cancellationToken).ConfigureAwait(true);
            var diagnostics = await client.ReadDiagnosticsAsync(staged, cancellationToken).ConfigureAwait(true);
            if (credential is ServerCenterSshCredential.Password password && !string.IsNullOrEmpty(password.Secret))
                diagnostics = diagnostics.Replace(password.Secret, "[redacted]", StringComparison.Ordinal);
            await _operationJournal.RecordAsync(ServerCenterOperationRecord.From(target.HostId, receipt), cancellationToken)
                .ConfigureAwait(true);

            if (!Current()) return;
            if (receipt.Snapshot is not null)
                await ApplySnapshotAsync(target, receipt.Snapshot, cancellationToken).ConfigureAwait(true);
            if (!Current()) return;
            StatusMessage = T("server_center.operation_refreshed", "The selected operation receipt was refreshed from the host.");
            await ReloadOperationHistoryAsync(target.HostId, cancellationToken).ConfigureAwait(true);
            if (!Current()) return;
            OperationDiagnostics = string.IsNullOrWhiteSpace(diagnostics)
                ? T("server_center.diagnostics_empty", "The host returned no deployment log. This older operation may have no saved diagnostics; retry installation with the updated client.")
                : diagnostics;
        }
        catch (ServerCenterHostKeyRejectedException rejected)
        {
            if (Current()) await ApplyHostKeyRejectionAsync(rejected, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            if (Current()) StatusMessage = string.Empty;
        }
        catch (Exception)
        {
            if (!Current()) return;
            ErrorMessage = T("server_center.operation_refresh_failed", "The remote operation receipt could not be refreshed. Check SSH access and try again.");
            OperationDiagnostics = T("server_center.diagnostics_failed", "Could not read the host deployment log. Check SSH access and refresh this operation again.");
        }
        finally
        {
            if (generation == _historyGeneration) SshPassword = string.Empty;
            IsBusy = false;
        }
    }

    private async Task PerformInstalledOperationAsync(
        ServerDeploymentKind kind,
        CancellationToken cancellationToken, bool recovering = false, bool removeFirewallRules = true)
    {
        var target = SelectedHost;
        var platform = SelectedPlatform;
        if (target is null || platform is null) return;

        var selection = CaptureUninstallSelection();
        var selectionGeneration = _selectionGeneration;
        var retention = kind == ServerDeploymentKind.Uninstall ? selection.Retention : ServerDataRetention.Retain;
        string? rollbackVersion = null;
        IsBusy = true;
        ErrorMessage = string.Empty;
        StatusMessage = T("server_center.progress.connecting", "Connecting to the server…");
        try
        {
            var tools = await _releaseSource.ResolveToolsAsync(platform.Platform, cancellationToken).ConfigureAwait(true);
            if (tools is null)
            {
                ErrorMessage = T("server_center.install_script_unavailable", "The bundled installation script is unavailable. Rebuild or reinstall this client.");
                return;
            }

            var credential = await ResolveCredentialAsync(target, cancellationToken).ConfigureAwait(true);
            if (credential is null) return;
            await using var session = await _connections.ConnectAsync(
                target.HostId,
                credential,
                DateTimeOffset.UtcNow,
                cancellationToken).ConfigureAwait(true);
            StatusMessage = T("server_center.progress.checking", "Checking the installation environment…");
            var probeReceipt = await ExecuteReadOnlyAsync(session, tools, ServerDeploymentKind.Probe, null, cancellationToken).ConfigureAwait(true);
            var probe = probeReceipt.Probe;
            var sudoPassword = platform.Platform == HostPlatformKind.Linux && probe?.Elevated == false && probe.PrivilegeElevationAvailable && probe.ExistingMode != ServerInstallMode.LinuxUser
                ? (!string.IsNullOrEmpty(MaintenanceSudoPassword) ? MaintenanceSudoPassword : (credential as ServerCenterSshCredential.Password)?.Secret ?? "") : null;
            if (sudoPassword is not null)
            {
                probeReceipt = await ExecuteReadOnlyAsync(session, tools, ServerDeploymentKind.Probe, null, cancellationToken, sudoPassword).ConfigureAwait(true);
                probe = probeReceipt.Probe;
            }
            if (probe is null || probe.RuntimeIdentifier is null || recovering && !probe.OsSupported || !PlatformMatches(platform.Platform, probe.HostPlatform) ||
                (recovering ? probe.ExistingInstalled || platform.Platform != HostPlatformKind.Linux :
                !probe.ExistingInstalled || probe.ExistingMode is null || !ServerInstallationId.IsValid(probe.ExistingInstallationId)))
            {
                ErrorMessage = T("server_center.maintenance_preflight_failed", "The host no longer reports a supported managed installation. This operation is blocked.");
                return;
            }

            switch (kind)
            {
                case ServerDeploymentKind.Rollback:
                {
                    var before = await ExecuteReadOnlyAsync(session, tools, ServerDeploymentKind.Status, StatusOptions(probe.ExistingMode!.Value), cancellationToken, sudoPassword).ConfigureAwait(true);
                    if (before.State != ServerDeploymentState.Succeeded || before.Snapshot is not { Installed: true } reviewed ||
                        reviewed.InstallationId != probe.ExistingInstallationId || reviewed.Mode != probe.ExistingMode ||
                        string.IsNullOrWhiteSpace(reviewed.Version) || string.IsNullOrWhiteSpace(reviewed.PreviousVersion))
                    {
                        ErrorMessage = T("server_center.rollback_unavailable", "Current and previous versions could not be verified. Refresh the installation and try again.");
                        return;
                    }
                    var review = new ServerRollbackReview(target.DisplayName, reviewed.Version, reviewed.PreviousVersion);
                    if (ConfirmRollbackAsync is not { } confirm || !await confirm(review).ConfigureAwait(true))
                    {
                        StatusMessage = T("server_center.rollback_cancelled", "Version restore canceled. No changes were made.");
                        return;
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    var after = await ExecuteReadOnlyAsync(session, tools, ServerDeploymentKind.Status, StatusOptions(probe.ExistingMode.Value), cancellationToken, sudoPassword).ConfigureAwait(true);
                    if (after.State != ServerDeploymentState.Succeeded || SelectedHost?.HostId != target.HostId || after.Snapshot is not { Installed: true } current ||
                        current.InstallationId != reviewed.InstallationId || current.Mode != reviewed.Mode ||
                        current.Version != reviewed.Version || current.PreviousVersion != reviewed.PreviousVersion)
                    {
                        ErrorMessage = T("server_center.rollback_changed", "The installation or versions changed. Review the versions again before restoring.");
                        return;
                    }
                    rollbackVersion = reviewed.PreviousVersion;
                    break;
                }
                case ServerDeploymentKind.Uninstall when selection.KeepGuardian && probe.ExistingMode == ServerInstallMode.WindowsSystem:
                {
                    var fresh = await ExecuteReadOnlyAsync(session, tools, ServerDeploymentKind.Status,
                        StatusOptions(ServerInstallMode.WindowsSystem), cancellationToken, sudoPassword).ConfigureAwait(true);
                    if (fresh.State != ServerDeploymentState.Succeeded || fresh.Snapshot is not
                        { Installed: true, Mode: ServerInstallMode.WindowsSystem, GuardianEnabled: true, GuardianRunning: true, AutoStart: true } current ||
                        current.InstallationId != probe.ExistingInstallationId || current.InstallationId != target.LastVerified?.InstallationId ||
                        current.Version != target.LastVerified?.Version)
                    {
                        ErrorMessage = T("server_center.configuration_changed", "The installation changed. Refresh and review the settings again.");
                        return;
                    }
                    break;
                }
                case ServerDeploymentKind.Configure:
                {
                    var fresh = await ExecuteReadOnlyAsync(session, tools, ServerDeploymentKind.Status, StatusOptions(probe.ExistingMode!.Value), cancellationToken, sudoPassword).ConfigureAwait(true);
                    if (target.HostId != _reviewedConfigurationHostId || fresh.Snapshot is not { } current ||
                        _reviewedConfiguration is not { } reviewed || current.InstallationId != reviewed.InstallationId ||
                        current.Mode != reviewed.Mode || current.Version != reviewed.Version ||
                        current.FileAccess != reviewed.FileAccess || !(current.FileRoots ?? []).SequenceEqual(reviewed.FileRoots ?? []) || current.AutoStart != reviewed.AutoStart || current.ListenUrl != reviewed.ListenUrl || current.GuardianEnabled != reviewed.GuardianEnabled ||
                        current.InstallRoot != reviewed.InstallRoot || current.DataRoot != reviewed.DataRoot)
                    {
                        ErrorMessage = T("server_center.configuration_changed", "The installation changed. Refresh and review the settings again.");
                        return;
                    }

                    break;
                }
            }

            var operationMode = recovering ? ServerInstallMode.LinuxSystem : probe.ExistingMode!.Value;
            if (kind == ServerDeploymentKind.Uninstall &&
                (selectionGeneration != _selectionGeneration || selection.KeepGuardian && (operationMode is not (ServerInstallMode.LinuxUser or ServerInstallMode.LinuxSystem or ServerInstallMode.WindowsSystem) || selection.Checked != 0) ||
                 SelectedHost?.HostId != target.HostId || SelectedPlatform != platform))
            {
                ErrorMessage = T("server_center.configuration_changed", "The installation changed. Refresh and review the settings again.");
                return;
            }
            var rotateCertificate = kind == ServerDeploymentKind.Repair && !recovering && RepairLanCertificate;
            if (rotateCertificate && (operationMode == ServerInstallMode.LinuxUser ||
                string.IsNullOrWhiteSpace(RepairCertificateIdentities)))
            {
                ErrorMessage = T("server_center.repair_certificate_invalid", "Certificate repair requires a system-service installation and at least one IP or DNS name.");
                return;
            }
            var request = new ServerDeploymentRequest(
                ServerDeploymentProtocol.Version,
                Guid.NewGuid(),
                kind,
                new ServerDeploymentOptions(
                    kind == ServerDeploymentKind.Repair && !string.IsNullOrWhiteSpace(RepairPackagePath) ? ServerPackageSourceKind.RemoteBundle : ServerPackageSourceKind.OfficialStable,
                    kind == ServerDeploymentKind.Configure && ConfigurationLan ? ServerNetworkProfile.Lan : ServerNetworkProfile.Loopback,
                    retention,
                    operationMode,
                    null,
                    null,
                    null,
                    null,
                    probe.ExistingInstallationId,
                    kind == ServerDeploymentKind.Configure ? int.Parse(ConfigurationPort) : null,
                    FileAccess: kind == ServerDeploymentKind.Configure && CanConfigureFileAccess ? ConfigurationFileAccess?.Scope : null,
                    FileRoots: kind == ServerDeploymentKind.Configure && CanConfigureFileAccess ? ConfiguredRoots : null,
                    CertificateMode: rotateCertificate ? ServerCertificateMode.SelfSigned : null,
                    SelfSignedIdentities: rotateCertificate ? RepairCertificateIdentities.Trim() : null,
                    Confirmed: true,
                    Language: _localization.CurrentLanguage,
                    AllowUnsupportedSystem: operationMode == ServerInstallMode.LinuxSystem && !probe.OsSupported,
                    AddFirewallRule: kind == ServerDeploymentKind.Firewall ? !removeFirewallRules : kind == ServerDeploymentKind.Repair && !recovering && operationMode != ServerInstallMode.LinuxUser && MaintenanceAddFirewallRule,
                    RemoveComponents: kind == ServerDeploymentKind.Uninstall ? selection.RequestComponents(operationMode) : "",
                    GuardianEnabled: kind == ServerDeploymentKind.Configure ? ConfigurationGuardian :
                        kind == ServerDeploymentKind.Uninstall && selection.KeepGuardian ? true : null,
                    RemotePackagePath: kind == ServerDeploymentKind.Repair && !string.IsNullOrWhiteSpace(RepairPackagePath) ? RepairPackagePath.Trim() : null,
                    RemoveFirewallRules: kind == ServerDeploymentKind.Firewall && removeFirewallRules,
                    AutoStart: kind == ServerDeploymentKind.Configure && CanConfigureAutoStart ? ConfigurationAutoStart : null));
            var receipt = await ExecuteFixedOperationAsync(session, tools, request, cancellationToken, sudoPassword).ConfigureAwait(true);

            // Read the separate status receipt even after uninstall. The install identity is retained
            // locally only as a stable association for preserved data; it is never treated as live API health.
            StatusMessage = T("server_center.progress.verifying", "Verifying the operation result…");
            var status = await ExecuteReadOnlyAsync(
                session, tools, ServerDeploymentKind.Status, StatusOptions(operationMode), cancellationToken, sudoPassword).ConfigureAwait(true);
            if (status.Snapshot is null)
            {
                ErrorMessage = T("server_center.status_missing", "The deployment finished, but no authoritative SSH-side status receipt was returned.");
                return;
            }

            await ApplySnapshotAsync(target, status.Snapshot, cancellationToken).ConfigureAwait(true);
            HasIncompleteInstallation = false;
            LastProbeText = FormatProbe(probe);
            if (receipt.State != ServerDeploymentState.Succeeded)
            {
                ErrorMessage = string.Format(
                    T("server_center.maintenance_receipt_failed", "The operation did not succeed: {0}"),
                    receipt.SafeMessage ?? receipt.ProblemCode ?? receipt.State.ToString());
                return;
            }
            if (status.State != ServerDeploymentState.Succeeded ||
                (kind == ServerDeploymentKind.Uninstall ? status.Snapshot.Installed :
                    !status.Snapshot.Installed || kind != ServerDeploymentKind.Firewall && !status.Snapshot.Healthy))
            {
                ErrorMessage = T("server_center.maintenance_verification_failed", "The host state after the operation does not confirm success. Check the operation record.");
                return;
            }
            switch (kind)
            {
                case ServerDeploymentKind.Rollback when
                    (status.Snapshot.Version != rollbackVersion || status.Snapshot.InstallationId != request.Options!.ExpectedInstallationId):
                    ErrorMessage = T("server_center.maintenance_verification_failed", "The host state after the operation does not confirm success. Check the operation record.");
                    return;
                case ServerDeploymentKind.Configure when
                    (status.Snapshot.InstallationId != request.Options!.ExpectedInstallationId ||
                     status.Snapshot.GuardianEnabled != request.Options.GuardianEnabled ||
                     request.Options.AutoStart.HasValue && status.Snapshot.AutoStart != request.Options.AutoStart ||
                     request.Options.FileAccess.HasValue && status.Snapshot.FileAccess != request.Options.FileAccess ||
                     request.Options.FileAccess == ServerFileAccessScope.Whitelist &&
                     !(status.Snapshot.FileRoots ?? []).SequenceEqual(request.Options.FileRoots ?? []) ||
                     !Uri.TryCreate(status.Snapshot.ListenUrl, UriKind.Absolute, out var configuredEndpoint) ||
                     configuredEndpoint.Port != request.Options.ServerPort ||
                     configuredEndpoint.Host != (request.Options.Network == ServerNetworkProfile.Lan ? "0.0.0.0" : "127.0.0.1")):
                    ErrorMessage = T("server_center.maintenance_verification_failed", "The host state after the operation does not confirm success. Check the operation record.");
                    return;
                case ServerDeploymentKind.Configure:
                    ConfigurationApplied?.Invoke();
                    break;
            }

            StatusMessage = kind switch
            {
                ServerDeploymentKind.Firewall => T("server_center.firewall_completed", "Managed Server firewall operation completed; other host rules were retained."),
                ServerDeploymentKind.Configure => T("server_center.configuration_succeeded", "Installation settings applied and verified. Review the new connection address."),
                ServerDeploymentKind.Repair => T("server_center.repair_succeeded", "The current installation was repaired and verified through SSH."),
                ServerDeploymentKind.Rollback => T("server_center.rollback_succeeded", "The previous program version was restored and verified through SSH."),
                ServerDeploymentKind.Uninstall when retention == ServerDataRetention.Retain => T("server_center.uninstall_retained_succeeded", "The server was uninstalled. Managed data was retained on the host."),
                ServerDeploymentKind.Uninstall => T("server_center.uninstall_deleted_succeeded", "The server and managed data were uninstalled."),
                _ => receipt.SafeMessage ?? T("server_center.operation_succeeded", "The server operation completed.")
            };
            switch (receipt.Result?.FirewallStatus)
            {
                case "disabled":
                    StatusMessage += " " + T("server_center.firewall_disabled", "The host firewall is disabled; no rule was added.");
                    break;
                case "ruleAdded":
                    StatusMessage += " " + T("server_center.firewall_added", "The server TCP port firewall rule was added.");
                    break;
            }
        }
        catch (ServerCenterHostKeyRejectedException rejected)
        {
            await ApplyHostKeyRejectionAsync(rejected, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = string.Empty;
        }
        catch (Exception)
        {
            ErrorMessage = T("server_center.maintenance_failed", "The server operation could not be completed. Its SSH-side receipt can be checked from this host later.");
        }
        finally
        {
            SshPassword = string.Empty;
            MaintenanceAddFirewallRule = false;
        KeepGuardian = false;
        DeleteServerData = false;
        RemoveSmb = RemoveNginx = RemoveFrp = RemoveMihomo = false;
            if (HasError) StatusMessage = string.Empty;
            IsBusy = false;
        }
    }

    private async Task<ServerDeploymentOperationDto> ExecuteReadOnlyAsync(
        ServerCenterHostSession session,
        ServerCenterDeploymentTools tools,
        ServerDeploymentKind kind,
        ServerDeploymentOptions? options,
        CancellationToken cancellationToken,
        string? sudoPassword = null)
    {
        var request = new ServerDeploymentRequest(ServerDeploymentProtocol.Version, Guid.NewGuid(), kind, options);
        await using var launcher = tools.OpenLauncher();

        var client = new ServerCenterDeploymentClient(session.Transport);
        var staged = await client.StageAsync(
            request, tools.Platform, launcher, null, null, null, null, cancellationToken).ConfigureAwait(true);
        var receipt = await client.ExecuteAsync(staged, cancellationToken, sudoPassword).ConfigureAwait(true);
        await _operationJournal.RecordAsync(ServerCenterOperationRecord.From(session.Target.HostId, receipt), cancellationToken)
            .ConfigureAwait(true);
        return receipt;
    }

    private async Task<ServerDeploymentOperationDto> ExecuteFixedOperationAsync(
        ServerCenterHostSession session,
        ServerCenterDeploymentTools tools,
        ServerDeploymentRequest request,
        CancellationToken cancellationToken,
        string? sudoPassword = null)
    {
        StatusMessage = T("server_center.progress.preparing", "Preparing and uploading installation files…");
        await using var launcher = tools.OpenLauncher();

        var client = new ServerCenterDeploymentClient(session.Transport);
        var staged = await client.StageAsync(
            request, tools.Platform, launcher, null, null, null, null, cancellationToken).ConfigureAwait(true);
        StatusMessage = request.Kind == ServerDeploymentKind.Uninstall
            ? T("server_center.progress.uninstalling", "Uninstalling, please wait…")
            : request.Kind == ServerDeploymentKind.Rollback ? RollbackText + "…"
            : T("server_center.progress.repairing", "Repairing, please wait…");
        var receipt = await client.ExecuteAsync(staged, cancellationToken, sudoPassword).ConfigureAwait(true);
        await _operationJournal.RecordAsync(ServerCenterOperationRecord.From(session.Target.HostId, receipt), cancellationToken)
            .ConfigureAwait(true);
        return receipt;
    }
}
