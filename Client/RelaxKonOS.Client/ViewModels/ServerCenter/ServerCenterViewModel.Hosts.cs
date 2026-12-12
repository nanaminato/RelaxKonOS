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
    public Func<string, string, string, Task<bool>>? ConfirmRemoveHostAsync { get; set; }
    private bool CanAddHost => !IsBusy && !string.IsNullOrWhiteSpace(Host) &&
        !string.IsNullOrWhiteSpace(Port) && !string.IsNullOrWhiteSpace(UserName);

    [RelayCommand(CanExecute = nameof(CanAddHost))]
    private async Task AddHostAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy) return;
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
        if (!int.TryParse(Port, out var port) || !ServerHostTargetRules.IsValidEndpoint(Host, port, UserName))
        {
            ErrorMessage = T("server_center.invalid_host", "Enter a valid SSH host, port, and user.");
            return;
        }

        IsBusy = true;
        try
        {
            var target = ServerHostTargetRules.Create(Host, port, UserName, DisplayName, DateTimeOffset.UtcNow);
            var password = SaveNewHostPassword ? NewHostPassword : null;
            var saved = await _targets.UpsertAsync(target, cancellationToken).ConfigureAwait(true);
            var passwordWasSaved = false;
            var passwordSaveFailed = false;
            if (!string.IsNullOrEmpty(password))
            {
                // The host store already committed. A vault failure must not hide that record.
                try
                {
                    var endpoint = ServerCenterSshEndpoint.Create(saved.SshHost, saved.SshPort, saved.SshUserName);
                    passwordWasSaved = await _sshCredentials.SaveAsync(
                        SshCredentialRecord.From(endpoint, new ServerCenterSshCredential.Password(password), DateTimeOffset.UtcNow),
                        cancellationToken).ConfigureAwait(true) == SshCredentialSaveResult.Saved;
                }
                catch (Exception) { passwordWasSaved = false; }
                passwordSaveFailed = !passwordWasSaved;
            }
            var incumbent = Hosts.FirstOrDefault(item => item.HostId == saved.HostId);
            if (incumbent is not null) Hosts.Remove(incumbent);
            Hosts.Insert(0, saved);
            OnPropertyChanged(nameof(HasHosts));
            SelectedHost = saved;
            Host = string.Empty;
            Port = "22";
            UserName = string.Empty;
            DisplayName = string.Empty;
            NewHostPassword = string.Empty;
            SaveNewHostPassword = true;
            StatusMessage = passwordWasSaved
                ? T("server_center.host_added_with_password", "Host and password were saved securely. Verify its SSH host key before deployment.")
                : passwordSaveFailed
                    ? T("server_center.host_added_password_not_saved", "Host record was saved, but the password could not be saved securely.")
                : T("server_center.host_added", "Host record saved. Add a password to use it for deployment.");
        }
        catch (Exception)
        {
            ErrorMessage = T("server_center.save_failed", "Unable to save the local host record.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRemoveHost))]
    private async Task RemoveHostAsync(CancellationToken cancellationToken = default)
    {
        var target = SelectedHost;
        if (target is null || !CanRemoveHost() || ConfirmRemoveHostAsync is null) return;
        var endpoint = ServerHostTargetRules.EndpointIdentity(target.SshHost, target.SshPort);
        var message = T("server_center.remove_confirm", "Only the local record will be removed. The server and saved credentials will remain.");
        if (!await ConfirmRemoveHostAsync(RemoveText, $"{target.DisplayName}\n{target.SshUserName}@{endpoint}\n\n{message}", RemoveText)
            || !ReferenceEquals(SelectedHost, target) || !CanRemoveHost() || cancellationToken.IsCancellationRequested) return;

        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            if (await _targets.RemoveAsync(target.HostId, cancellationToken).ConfigureAwait(true))
            {
                Hosts.Remove(target);
                OnPropertyChanged(nameof(HasHosts));
                if (ReferenceEquals(SelectedHost, target)) SelectedHost = null;
                StatusMessage = T("server_center.host_removed", "The local host record was removed. No server, data, login, or SSH credential was changed.");
            }
            else ErrorMessage = T("server_center.remove_failed", "Unable to remove the local host record.");
        }
        catch (Exception)
        {
            ErrorMessage = T("server_center.remove_failed", "Unable to remove the local host record.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanProbeHost))]
    private async Task ProbeHostAsync(CancellationToken cancellationToken = default)
    {
        var target = SelectedHost;
        if (target is null || !CanProbeHost()) return;
        var platform = SelectedPlatform;
        IsBusy = true;
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
        LastProbeText = string.Empty;
        try
        {
            var tools = platform is null ? null : await _releaseSource.ResolveToolsAsync(platform.Platform, cancellationToken).ConfigureAwait(true);
            if (platform is not null && tools is null)
            {
                ErrorMessage = T("server_center.install_script_unavailable", "The bundled installation script is unavailable. Rebuild or reinstall this client.");
                return;
            }
            if (SelectedHost?.HostId != target.HostId) return;
            var credential = await ResolveCredentialAsync(target, cancellationToken).ConfigureAwait(true);
            if (credential is null || SelectedHost?.HostId != target.HostId) return;
            await using var session = await _connections.ConnectAsync(
                target.HostId,
                credential,
                DateTimeOffset.UtcNow,
                cancellationToken).ConfigureAwait(true);
            if (SelectedHost?.HostId != target.HostId) return;
            if (platform is null)
            {
                // Detect inside this session so preflight can use the same one-time password.
                DetectingPlatform = true;
                var detected = await DetectHostPlatformAsync(session, cancellationToken).ConfigureAwait(true);
                DetectingPlatform = false;
                if (SelectedHost?.HostId != target.HostId) return;
                if (detected is null)
                {
                    ErrorMessage = T("server_center.platform_detection_failed", "Unable to identify the host operating system.");
                    return;
                }
                platform = SelectedPlatform = Platforms.Single(option => option.Platform == detected.Value);
            }
            tools ??= await _releaseSource.ResolveToolsAsync(platform.Platform, cancellationToken).ConfigureAwait(true);
            if (tools is null)
            {
                ErrorMessage = T("server_center.install_script_unavailable", "The bundled installation script is unavailable. Rebuild or reinstall this client.");
                return;
            }

            var probe = await ExecuteReadOnlyAsync(session, tools, ServerDeploymentKind.Probe, null, cancellationToken).ConfigureAwait(true);
            var sudoPassword = platform.Platform == HostPlatformKind.Linux && probe.Probe?.Elevated == false && probe.Probe.PrivilegeElevationAvailable && probe.Probe.ExistingMode != ServerInstallMode.LinuxUser
                ? (!string.IsNullOrEmpty(MaintenanceSudoPassword) ? MaintenanceSudoPassword : (credential as ServerCenterSshCredential.Password)?.Secret ?? "") : null;
            if (sudoPassword is not null)
                probe = await ExecuteReadOnlyAsync(session, tools, ServerDeploymentKind.Probe, null, cancellationToken, sudoPassword).ConfigureAwait(true);
            if (probe.Probe is null) { ErrorMessage = probe.SafeMessage ?? T("server_center.sudo_failed", "sudo authentication failed."); return; }

            // Status is separate from reachability/preflight.  Query it in the same trusted session
            // so a host with a stopped API is not incorrectly offered a reinstall.
            var probeFacts = probe.Probe;
            var statusMode = probeFacts is null ? null : sudoPassword is not null && probeFacts.ExistingMode is null
                ? ServerInstallMode.LinuxSystem : StatusMode(platform.Platform, probeFacts);
            if (statusMode is null)
            {
                ErrorMessage = T("server_center.status_mode_missing", "The host did not report an installation mode that can be checked safely.");
                return;
            }
            var status = await ExecuteReadOnlyAsync(
                session, tools, ServerDeploymentKind.Status, StatusOptions(statusMode.Value), cancellationToken, sudoPassword).ConfigureAwait(true);
            if (SelectedHost?.HostId != target.HostId) return;
            HasPreviousVersion = !string.IsNullOrWhiteSpace(status.Snapshot?.PreviousVersion);
            HasIncompleteInstallation = status.Snapshot?.Installed != true && platform.Platform == HostPlatformKind.Linux &&
                (await session.Transport.RunAsync("systemctl is-active --quiet relaxkonos-server.service", cancellationToken).ConfigureAwait(true)).Succeeded;
            if (status.Snapshot is not null)
            {
                await ApplySnapshotAsync(target, status.Snapshot, cancellationToken).ConfigureAwait(true);
            }
            if (probe.Probe is not null)
                LastProbeText = FormatProbe(probe.Probe);
            StatusMessage = T("server_center.probe_succeeded", "Host preflight and SSH-side status check completed.");
        }
        catch (ServerCenterHostKeyRejectedException rejected)
        {
            if (SelectedHost?.HostId == target.HostId) await ApplyHostKeyRejectionAsync(rejected, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = string.Empty;
        }
        catch (Exception)
        {
            ErrorMessage = T("server_center.probe_failed", "Host preflight could not be completed. Check SSH access and retry host detection.");
        }
        finally
        {
            DetectingPlatform = false;
            if (SelectedHost?.HostId == target.HostId) SshPassword = string.Empty;
            IsBusy = false;
        }
    }

    /// <summary>Detects the selected SSH host's OS when the installation page becomes active.</summary>
    public async Task EnsureSelectedHostPlatformAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || SelectedHost is null || SelectedPlatform is not null || HostKeyChanged) return;

        var target = SelectedHost;
        DetectingPlatform = true;
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            var credential = await ResolveCredentialAsync(target, cancellationToken).ConfigureAwait(true);
            if (credential is null || SelectedHost?.HostId != target.HostId) return;
            await using var session = await _connections.ConnectAsync(
                target.HostId, credential, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(true);
            var platform = await DetectHostPlatformAsync(session, cancellationToken).ConfigureAwait(true);
            if (SelectedHost?.HostId != target.HostId) return;
            if (platform is null)
            {
                ErrorMessage = T("server_center.platform_detection_failed", "The SSH host did not identify itself as a supported Linux or Windows host.");
                return;
            }
            SelectedPlatform = Platforms.Single(option => option.Platform == platform.Value);
            StatusMessage = string.Format(T("server_center.platform_detected", "Detected host platform: {0}."), SelectedPlatform.DisplayName);
        }
        catch (ServerCenterHostKeyRejectedException rejected)
        {
            if (SelectedHost?.HostId == target.HostId) await ApplyHostKeyRejectionAsync(rejected, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = string.Empty;
        }
        catch (Exception)
        {
            if (SelectedHost?.HostId == target.HostId) ErrorMessage = T("server_center.platform_detection_failed", "The SSH host did not identify itself as a supported Linux or Windows host.");
        }
        finally
        {
            DetectingPlatform = false;
            if (SelectedHost?.HostId == target.HostId) SshPassword = string.Empty;
            IsBusy = false;
        }
    }

    /// <summary>Returns only parsed IP addresses from the selected, trusted SSH host.</summary>
    public async Task<IReadOnlyList<string>?> GetHostIpAddressesAsync(CancellationToken cancellationToken = default)
    {
        var target = SelectedHost;
        if (target is null || IsBusy) return null;

        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            var credential = await ResolveCredentialAsync(target, cancellationToken).ConfigureAwait(true);
            if (credential is null) return null;
            await using var session = await _connections.ConnectAsync(
                target.HostId, credential, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(true);
            var platform = SelectedPlatform?.Platform ?? await DetectHostPlatformAsync(session, cancellationToken).ConfigureAwait(true);
            if (platform is null)
            {
                ErrorMessage = T("server_center.platform_detection_failed", "The SSH host did not identify itself as a supported Linux or Windows host.");
                return null;
            }
            SelectedPlatform ??= Platforms.Single(option => option.Platform == platform.Value);
            var command = platform == HostPlatformKind.Windows
                ? "powershell.exe -NoProfile -NonInteractive -Command \"Get-NetIPAddress -AddressFamily IPv4,IPv6 | ForEach-Object { $_.IPAddress }\""
                : "hostname -I";
            var result = await session.Transport.RunAsync(command, cancellationToken).ConfigureAwait(true);
            if (!result.Succeeded)
            {
                ErrorMessage = T("server_center.host_addresses_failed", "Unable to read IP addresses from this SSH host.");
                return null;
            }
            return result.StandardOutput.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Where(address => IPAddress.TryParse(address, out _))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(address => address, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (ServerCenterHostKeyRejectedException rejected)
        {
            await ApplyHostKeyRejectionAsync(rejected, cancellationToken).ConfigureAwait(true);
            return null;
        }
        catch (Exception)
        {
            ErrorMessage = T("server_center.host_addresses_failed", "Unable to read IP addresses from this SSH host.");
            return null;
        }
        finally
        {
            SshPassword = string.Empty;
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanConfirmHostKey))]
    private async Task ConfirmHostKeyAsync(CancellationToken cancellationToken = default)
    {
        var target = SelectedHost;
        var observation = _pendingHostKey;
        if (target is null || observation is null || !NeedsHostKeyConfirmation) return;

        var endpoint = ServerCenterSshEndpoint.Create(target.SshHost, target.SshPort, target.SshUserName);
        if (!string.Equals(endpoint.Host, ServerHostTrustRules.NormalizeHost(observation.Host), StringComparison.Ordinal) ||
            endpoint.Port != observation.Port)
        {
            ErrorMessage = T("server_center.host_key_mismatch", "The observed host key does not belong to the selected host.");
            return;
        }

        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            // 首次固定与替换已固定的密钥在这里是同一个动作：用户已经看过（替换时还包括旧指纹）
            // 并显式按下确认，Replace 语义由信任仓库保证同端点同算法只留一条。
            await _hostKeys.TrustAsync(endpoint, observation, cancellationToken).ConfigureAwait(true);
            ClearPendingHostKey();
            StatusMessage = T("server_center.host_key_trusted", "Host key saved. Retry the deployment action.");
        }
        catch (Exception)
        {
            ErrorMessage = T("server_center.host_key_save_failed", "Unable to save the SSH host key.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 把一次被拒绝的握手翻译成「还差哪一步」，并在密钥变更时把被取代的那条固定记录一并取出。
    /// 旧指纹必须与新指纹同时交给用户：只看新指纹无法区分「重装/重建过的同一台机器」和
    /// 「这个地址被另一台机器接管」（判定见 <see cref="SshHostKeyReviewRules"/>）。
    /// </summary>
    private async Task ApplyHostKeyRejectionAsync(
        ServerCenterHostKeyRejectedException rejected, CancellationToken cancellationToken)
    {
        var observation = rejected.Observation;
        ServerHostKeyRecord? previous = null;
        if (rejected.Trust == ServerHostKeyTrust.Changed)
        {
            var known = await _hostKeys.LoadAsync(cancellationToken).ConfigureAwait(true);
            previous = ServerHostTrustRules.Find(known, observation.Host, observation.Port, observation.Algorithm);
        }

        var review = SshHostKeyReviewRules.Plan(rejected.Trust, observation, previous);
        _pendingHostKey = observation;
        NeedsHostKeyConfirmation = review is not null;
        HostKeyReplacesPinnedKey = review?.ReplacesPinnedKey == true;
        HostKeyChanged = review?.ReplacesPinnedKey == true;
        HostKeyFingerprint = review is null ? string.Empty : observation.GroupedFingerprint;
        PreviousHostKeyFingerprint = review?.Previous is { } pinned
            ? ServerHostTrustRules.GroupedFingerprint(pinned.Fingerprint)
            : string.Empty;
        PreviousHostKeyConfirmedText = review?.Previous is { } recorded
            ? string.Format(
                T("server_center.pinned_fingerprint_confirmed_at", "Confirmed {0}"),
                recorded.ConfirmedAtUtc.LocalDateTime.ToString("g"))
            : string.Empty;
    }

    /// <summary>丢掉一次待核对的主机密钥，同时解除由它造成的写操作阻断。</summary>
}
