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
    [RelayCommand(CanExecute = nameof(CanOpenInstallationWizard))]
    private async Task OpenInstallationWizardAsync()
    {
        InstallationWizardOpen = true;
        try { if (ShowInstallationWizardAsync is not null) await ShowInstallationWizardAsync(); }
        finally { InstallationWizardOpen = false; }
    }
    partial void OnInstallationWizardOpenChanged(bool value) => OnPropertyChanged(nameof(ShowWorkspaceProgress));
    [RelayCommand(CanExecute = nameof(CanMaintain))]
    private Task UpdateAsync() => OpenInstallationWizardAsync();
    partial void OnOperationDiagnosticsChanged(string value) => OnPropertyChanged(nameof(OperationDetailsText));

    public async Task<bool> DeployAsync(
        ServerInstallationOptions installation, CancellationToken cancellationToken = default)
    {
        var target = SelectedHost;
        var platform = SelectedPlatform;
        if (target is null || platform is null) return false;

        IsBusy = true;
        ErrorMessage = string.Empty;
        StatusMessage = T("server_center.progress.connecting", "Connecting to the server…");
        string? convertedCertificate = null;
        var deploymentStage = "SSH";
        IsDeploymentTransferActive = false;
        try
        {
            var tools = await _releaseSource.ResolveToolsAsync(platform.Platform, cancellationToken).ConfigureAwait(true);
            if (tools is null)
            {
                ErrorMessage = T("server_center.install_script_unavailable", "The bundled installation script is unavailable. Rebuild or reinstall this client.");
                return false;
            }

            var credential = await ResolveCredentialAsync(target, cancellationToken).ConfigureAwait(true);
            if (credential is null) return false;
            await using var session = await _connections.ConnectAsync(
                target.HostId,
                credential,
                DateTimeOffset.UtcNow,
                cancellationToken).ConfigureAwait(true);
            StatusMessage = T("server_center.progress.checking", "Checking the installation environment…");
            var probeReceipt = await ExecuteReadOnlyAsync(session, tools, ServerDeploymentKind.Probe, null, cancellationToken).ConfigureAwait(true);
            var probe = probeReceipt.Probe;
            await _operationJournal.RecordAsync(ServerCenterOperationRecord.From(target.HostId, probeReceipt), cancellationToken)
                .ConfigureAwait(true);
            if (probe is null)
            {
                ErrorMessage = probeReceipt.SafeMessage ?? T("server_center.probe_missing", "The host preflight returned no system information. Check the operation record.");
                return false;
            }
            LastProbeText = FormatProbe(probe);
            if (!PlatformMatches(platform.Platform, probe.HostPlatform))
            {
                ErrorMessage = string.Format(T("server_center.platform_mismatch", "Previously detected platform: {0}; SSH host now reports {1}. Run host detection again."), platform.Platform, probe.HostPlatform);
                return false;
            }
            if (probe.RuntimeIdentifier is null)
            {
                ErrorMessage = string.Format(T("server_center.architecture_unsupported", "The host CPU architecture {0} is unsupported. Supported architectures: x86_64 and arm64."), probe.Architecture);
                return false;
            }
            if (!probe.OsSupported && !installation.AllowUnsupportedSystem)
            {
                ErrorMessage = string.Format(T("server_center.os_unsupported", "The host reports {0} {1} ({2}). Supported Linux systems: Debian 12, Ubuntu 22.04/24.04/26.04."),
                    probe.OsId ?? "?", probe.OsVersion ?? "?", probe.RuntimeIdentifier);
                return false;
            }

            var runtime = probe.RuntimeIdentifier.Value;
            var mode = installation.Mode ?? RecommendedMode(platform.Platform, probe);
            if (mode is null)
            {
                ErrorMessage = T("server_center.elevation_required", "The selected installation mode requires an elevated SSH session or approved sudo access.");
                return false;
            }
            if (!CanUseInstallationMode(platform.Platform, probe, mode.Value))
            {
                ErrorMessage = T("server_center.install_mode_unavailable", "The selected installation mode is not available for this SSH session.");
                return false;
            }
            var sudoPassword = platform.Platform == HostPlatformKind.Linux && mode == ServerInstallMode.LinuxSystem && !probe.Elevated
                ? (!string.IsNullOrEmpty(installation.SudoPassword) ? installation.SudoPassword
                    : (credential as ServerCenterSshCredential.Password)?.Secret ?? string.Empty)
                : null;
            if (sudoPassword is not null)
            {
                deploymentStage = "sudo";
                probeReceipt = await ExecuteReadOnlyAsync(session, tools, ServerDeploymentKind.Probe, null,
                    cancellationToken, sudoPassword).ConfigureAwait(true);
                if (probeReceipt.State != ServerDeploymentState.Succeeded || probeReceipt.Probe is null ||
                    probeReceipt.Probe.RuntimeIdentifier != runtime || (!probeReceipt.Probe.OsSupported && !installation.AllowUnsupportedSystem))
                {
                    ErrorMessage = probeReceipt.SafeMessage ?? T("server_center.sudo_failed", "Privilege elevation failed. Check the sudo user password and permissions, or the root password for su.");
                    return false;
                }
                probe = probeReceipt.Probe;
            }
            if (installation.CertificateMode == ServerCertificateMode.Custom && mode == ServerInstallMode.LinuxUser)
            {
                ErrorMessage = T("server_center.certificate_mode_unavailable", "A custom TLS certificate requires a system-service installation.");
                return false;
            }

            var kind = probe.ExistingInstalled ? ServerDeploymentKind.Upgrade : ServerDeploymentKind.Install;
            if (kind == ServerDeploymentKind.Upgrade && !ServerInstallationId.IsValid(probe.ExistingInstallationId))
            {
                ErrorMessage = T("server_center.installation_identity_missing", "The existing installation did not report a valid managed installation identity. Update is blocked.");
                return false;
            }

            StatusMessage = T("server_center.progress.preparing", "Preparing and uploading installation files…");
            ServerCenterReleaseAssets? release = null;
            switch (installation.Source)
            {
                case ServerPackageSourceKind.LocalBundle:
                {
                    if (!string.IsNullOrWhiteSpace(installation.LocalBundlePath))
                        release = await _releaseSource.ResolveLocalBundleAsync(platform.Platform,
                            runtime, mode.Value, installation.LocalBundlePath, cancellationToken).ConfigureAwait(true);
                    if (release is null)
                    {
                        ErrorMessage = T("server_center.local_bundle_unavailable", "Choose an available ZIP release bundle.");
                        return false;
                    }

                    break;
                }
                case ServerPackageSourceKind.RemoteBundle when
                    (string.IsNullOrWhiteSpace(installation.RemoteBundlePath) ||
                     !installation.RemoteBundlePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)):
                    ErrorMessage = T("server_center.remote_bundle_unavailable", "Choose a ZIP release bundle from this SSH server.");
                    return false;
            }

            if (!HasUsableCertificate(installation))
            {
                ErrorMessage = T("server_center.certificate_unavailable", "The selected certificate files are unavailable.");
                return false;
            }

            if (installation.CertificateMode == ServerCertificateMode.Custom &&
                installation.CertificateFormat == ServerCertificateFormat.Pem)
                convertedCertificate = await ConvertPemCertificateAsync(installation, cancellationToken).ConfigureAwait(true);

            var request = new ServerDeploymentRequest(
                ServerDeploymentProtocol.Version,
                Guid.NewGuid(),
                kind,
                new ServerDeploymentOptions(
                    installation.Source,
                    installation.Network,
                    ServerDataRetention.Retain,
                    mode,
                    null,
                    installation.PackageUri,
                    release?.StagedPackageName,
                    installation.PackageDigest,
                    kind == ServerDeploymentKind.Upgrade ? probe.ExistingInstallationId : null,
                    installation.ServerPort,
                    mode == ServerInstallMode.LinuxUser ? ServerFileAccessScope.Restricted : installation.FileAccess,
                    installation.CertificateMode,
                    installation.SelfSignedIdentities,
                    Confirmed: true, RemotePackagePath: installation.RemoteBundlePath,
                    Language: _localization.CurrentLanguage, ReleaseCatalogBaseUri: installation.ReleaseCatalogBaseUri,
                    InstallRoot: mode == ServerInstallMode.LinuxUser ? null : installation.InstallRoot, DataRoot: installation.DataRoot,
                    ConfigRoot: mode == ServerInstallMode.LinuxUser ? installation.ConfigRoot : null,
                    StateRoot: mode == ServerInstallMode.LinuxUser ? installation.StateRoot : null,
                    CacheRoot: mode == ServerInstallMode.LinuxUser ? installation.CacheRoot : null,
                    FileRoots: mode == ServerInstallMode.LinuxUser ? null : installation.FileRoots,
                    AdministratorFileAccess: mode == ServerInstallMode.LinuxSystem ? installation.AdministratorFileAccess : null,
                    AdministratorFileRoots: mode == ServerInstallMode.LinuxSystem ? installation.AdministratorFileRoots : null,
                    RootFileAccess: mode == ServerInstallMode.LinuxSystem ? installation.RootFileAccess : null,
                    RootFileRoots: mode == ServerInstallMode.LinuxSystem ? installation.RootFileRoots : null,
                    DockerAccess: mode == ServerInstallMode.LinuxSystem && installation.DockerAccess,
                    AllowUnsupportedSystem: platform.Platform == HostPlatformKind.Linux && installation.AllowUnsupportedSystem,
                    AddFirewallRule: mode != ServerInstallMode.LinuxUser && installation.AddFirewallRule,
                    GuardianEnabled: kind == ServerDeploymentKind.Install ? installation.GuardianEnabled && mode != ServerInstallMode.WindowsUser : null));
            await using var launcher = tools.OpenLauncher();

            await using var archive = release?.OpenArchive();
            var client = new ServerCenterDeploymentClient(session.Transport);
            await using var certificate = installation.CertificateMode == ServerCertificateMode.Custom
                ? File.OpenRead(convertedCertificate ?? installation.CertificatePath!) : null;
            deploymentStage = "SFTP";
            var staged = await client.StageAsync(
                request, platform.Platform, launcher, archive, runtime,
                certificate, installation.CertificatePassword, cancellationToken,
                new Progress<double>(fraction => {
                    if (deploymentStage != "SFTP") return;
                    IsDeploymentTransferActive = true;
                    DeploymentTransferProgress = fraction * 100;
                    StatusMessage =
                    T("server_center.progress.preparing", "Preparing and uploading installation files…") +
                    $" {fraction:P0} · {(long)(fraction * (archive?.Length ?? 0)):N0} / {archive?.Length ?? 0:N0} B"; })).ConfigureAwait(true);
            deploymentStage = "install";
            IsDeploymentTransferActive = false;
            StatusMessage = kind == ServerDeploymentKind.Upgrade
                ? T("server_center.progress.upgrading", "Updating, please wait…")
                : T("server_center.progress.installing", "Installing, please wait…");
            var receipt = await client.ExecuteAsync(staged, cancellationToken, sudoPassword,
                new Progress<ServerDeploymentTransfer?>(transfer => {
                    if (deploymentStage != "install") return;
                    IsDeploymentTransferActive = transfer?.Total is > 0;
                    DeploymentTransferProgress = transfer?.Total is > 0 ? Math.Clamp(transfer.Bytes * 100d / transfer.Total.Value, 0, 100) : 0;
                    StatusMessage = transfer is null
                        ? kind == ServerDeploymentKind.Upgrade ? T("server_center.progress.upgrading", "Updating, please wait…")
                            : T("server_center.progress.installing", "Installing, please wait…")
                        : T("server_center.progress.downloading", "Downloading the installation package…") +
                            (transfer.Total is > 0 ? $" {(double)transfer.Bytes / transfer.Total.Value:P0} · {transfer.Bytes:N0} / {transfer.Total:N0} B" : $" {transfer.Bytes:N0} B");
                })).ConfigureAwait(true);
            await _operationJournal.RecordAsync(ServerCenterOperationRecord.From(target.HostId, receipt), cancellationToken)
                .ConfigureAwait(true);

            if (receipt.State != ServerDeploymentState.Succeeded)
            {
                ErrorMessage = receipt.SafeMessage ?? T("server_center.install_failed", "Installation failed. Check the operation record.");
                return false;
            }

            // A successful launcher process is only a transport result.  Read a separate SSH-side
            // status receipt before declaring success or refreshing the local cached state.
            deploymentStage = "status";
            IsDeploymentTransferActive = false;
            StatusMessage = T("server_center.progress.verifying", "Verifying the operation result…");
            var status = await ExecuteReadOnlyAsync(
                session, tools, ServerDeploymentKind.Status, StatusOptions(mode.Value), cancellationToken, sudoPassword).ConfigureAwait(true);
            if (status.Snapshot is null)
            {
                ErrorMessage = T("server_center.status_missing", "The deployment finished, but no authoritative SSH-side status receipt was returned.");
                return false;
            }
            await ApplySnapshotAsync(target, status.Snapshot, cancellationToken).ConfigureAwait(true);
            LastProbeText = FormatProbe(probe);
            StatusMessage = kind == ServerDeploymentKind.Install
                ? T("server_center.install_succeeded", "RelaxKonOS was installed and verified through SSH. Return to the login window to sign in.")
                : T("server_center.update_succeeded", "RelaxKonOS was updated and verified through SSH. Sign in again if the existing session was interrupted.");
            switch (receipt.Result?.FirewallStatus)
            {
                case "disabled":
                    StatusMessage += " " + T("server_center.firewall_disabled", "The host firewall is disabled; no firewall rule was added.");
                    break;
                case "ruleAdded":
                    StatusMessage += " " + T("server_center.firewall_added", "The server TCP port was allowed through the firewall.");
                    break;
            }
            return true;
        }
        catch (ServerCenterHostKeyRejectedException rejected)
        {
            await ApplyHostKeyRejectionAsync(rejected, cancellationToken).ConfigureAwait(true);
            return false;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = string.Empty;
            return false;
        }
        catch (Exception error)
        {
            // Never surface arbitrary exception messages: transport errors can contain credentials.
            ErrorMessage = string.Format(T("server_center.deploy_failed_detail", "Server operation failed at {0} ({1}). Check the operation record."),
                deploymentStage, error.GetType().Name);
            return false;
        }
        finally
        {
            if (convertedCertificate is not null)
            {
                try { File.Delete(convertedCertificate); }
                catch (IOException) { }
            }
            SshPassword = string.Empty;
            deploymentStage = "done";
            IsDeploymentTransferActive = false;
            if (HasError) StatusMessage = string.Empty;
            IsBusy = false;
        }
    }

    private static async Task<string> ConvertPemCertificateAsync(
        ServerInstallationOptions installation, CancellationToken cancellationToken)
    {
        var output = Path.Combine(Path.GetTempPath(), "relaxkonos-certificate-" + Guid.NewGuid().ToString("N") + ".pfx");
        try
        {
            var certificates = new X509Certificate2Collection();
            certificates.ImportFromPemFile(installation.CertificatePath!);
            using var leaf = X509Certificate2.CreateFromPemFile(
                installation.CertificatePath!, installation.CertificatePrivateKeyPath!);
            foreach (var existing in certificates.Cast<X509Certificate2>()
                         .Where(certificate => string.Equals(certificate.Thumbprint, leaf.Thumbprint, StringComparison.OrdinalIgnoreCase))
                         .ToArray())
                certificates.Remove(existing);
            certificates.Add(leaf);
            var bytes = certificates.Export(X509ContentType.Pkcs12, installation.CertificatePassword)
                        ?? throw new InvalidOperationException("Exporting the certificate collection produced no PFX data.");
            await File.WriteAllBytesAsync(output, bytes, cancellationToken).ConfigureAwait(true);
            return output;
        }
        catch
        {
            try { File.Delete(output); }
            catch (IOException) { }
            throw;
        }
    }

    private static ServerInstallMode? RecommendedMode(HostPlatformKind platform, ServerHostProbeDto probe) =>
        platform switch
        {
            HostPlatformKind.Windows when probe.Elevated => ServerInstallMode.WindowsSystem,
            HostPlatformKind.Windows => null,
            // Automatic mode stays unprivileged for non-root accounts; explicit System Mode can authenticate sudo.
            HostPlatformKind.Linux when probe.Elevated => ServerInstallMode.LinuxSystem,
            HostPlatformKind.Linux => ServerInstallMode.LinuxUser,
            _ => null
        };

    private static bool CanUseInstallationMode(
        HostPlatformKind platform, ServerHostProbeDto probe, ServerInstallMode mode) =>
        (platform, mode) switch
        {
            (HostPlatformKind.Windows, ServerInstallMode.WindowsSystem) => probe.Elevated,
            (HostPlatformKind.Linux, ServerInstallMode.LinuxSystem) => probe.Elevated || probe.PrivilegeElevationAvailable,
            (HostPlatformKind.Linux, ServerInstallMode.LinuxUser) => true,
            _ => false
        };
}
