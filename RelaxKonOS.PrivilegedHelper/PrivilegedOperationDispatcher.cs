using System.Text.Json;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.SystemMonitor;

namespace RelaxKonOS.PrivilegedHelper;

/// <summary>
/// Validates and dispatches the closed privileged-operation protocol. Domain implementations live
/// in focused partial files so this boundary remains the single visible routing table.
/// </summary>
public static partial class PrivilegedOperationExecutor
{
    // Helper has its own bounded process-lifetime owner, separate from the Server's ordinary cache.
    private static readonly ProcessIconProvider ProcessIcons = new();
    private static readonly AsyncLocal<Func<PrivilegedOperationFrame, Task>?> Progress = new();

    public static async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, PrivilegedOperationPolicy policy,
        Func<PrivilegedOperationFrame, Task>? progress = null)
    {
        Progress.Value = progress;
        if (request.Version != PrivilegedOperationProtocol.Version)
            return Fail(64, PrivilegedProblemCode.InvalidProtocol, "unsupported protocol version");
        if (request.OperationId is not { } operationId || operationId == Guid.Empty)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "operation id is required");
        if (request.Correlation is not { } correlation || !correlation.IsValid())
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "valid correlation metadata is required");
        if (request.Operation == PrivilegedOperationKind.NginxPackageUninstall || request.NginxManagedStorage != null)
        {
            if (request.NginxManagedStorage == null || request != new PrivilegedOperationRequest(
                    PrivilegedOperationKind.NginxPackageUninstall, OperationId: operationId,
                    Version: request.Version, Correlation: correlation, NginxManagedStorage: request.NginxManagedStorage))
                return Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid Nginx package storage scope");
        }
        if (request.Operation is PrivilegedOperationKind.FirewallUfwGuard or PrivilegedOperationKind.FirewallWindowsGuard || request.FirewallGuard != null)
            return await ExecuteFirewallGuardAsync(request);
        if (request.Operation is PrivilegedOperationKind.SquidPublishListener or PrivilegedOperationKind.SquidListenerReceipt)
            return await SquidListenerPublication.ExecuteAsync(request);
        if (request.SquidPublication != null) return Fail(64, PrivilegedProblemCode.InvalidRequest, "Unexpected Squid publication");
        if (request.Operation is PrivilegedOperationKind.FrpcPublishService or PrivilegedOperationKind.FrpcPreviewService or
            PrivilegedOperationKind.FrpcPublicationStatus)
            return await LinuxFrpServiceManager.PublishAsync(request);
        if (request.FrpcPublication != null) return Fail(64, PrivilegedProblemCode.InvalidRequest, "Unexpected frpc publication");
        if (request.Operation == PrivilegedOperationKind.FrpcObserveService)
            return await FrpcObservationOperation.DispatchAsync(request, policy.WindowsRuntimes);
        if (request.FrpcQuery != null) return Fail(64, PrivilegedProblemCode.InvalidRequest, "Unexpected frpc query");
        if (request.Operation == PrivilegedOperationKind.SquidValidateListener)
            return await SquidListenerValidation.ExecuteAsync(request, SquidListenerValidation.ValidateAsync);
        if (request.SquidListener != null) return Fail(64, PrivilegedProblemCode.InvalidRequest, "Unexpected Squid listener");
        if (request.Operation is PrivilegedOperationKind.MySqlQuery or PrivilegedOperationKind.MySqlExecute)
            return await ExecuteMySqlAsync(request);
        if (request.MySql is not null || request.MySqlSecrets is not null || request.MySqlTls is not null) return Fail(64, PrivilegedProblemCode.InvalidRequest, "MySQL fields require a dedicated operation");
        if (request.Operation is PrivilegedOperationKind.PostgreSqlMigrationPlan or PrivilegedOperationKind.PostgreSqlBackupScheduleQuery or PrivilegedOperationKind.PostgreSqlMaintenancePlan or PrivilegedOperationKind.PostgreSqlQuery or PrivilegedOperationKind.PostgreSqlInstallPlan or PrivilegedOperationKind.PostgreSqlExecute or PrivilegedOperationKind.PostgreSqlRecover)
            return await ExecutePostgreSqlAsync(request);
        if (request.PostgreSqlInstance is not null || request.PostgreSql is not null || (request.PostgreSqlSecrets is not null || request.PostgreSqlTls is not null)) return Fail(64, PrivilegedProblemCode.InvalidRequest, "PostgreSQL fields require a dedicated operation");
        if (request.Operation is PrivilegedOperationKind.MihomoProbeWitnessRegister or PrivilegedOperationKind.MihomoProbeWitnessRead
            or PrivilegedOperationKind.MihomoProbeHostStart or PrivilegedOperationKind.MihomoProbeHostComplete
            or PrivilegedOperationKind.MihomoProbeHostConfirmUndispatched)
            return Fail(77, PrivilegedProblemCode.AccessDenied, "authenticated Linux peer credentials are required");
        if (request.RuntimeLifecycle?.MihomoTunPublicationId is not null
            && request.Operation is not (PrivilegedOperationKind.MihomoRuntimeTunStart or PrivilegedOperationKind.MihomoRuntimeTunRestart
                or PrivilegedOperationKind.MihomoRuntimeTunStop or PrivilegedOperationKind.MihomoRuntimeRecover))
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "TUN publication identity requires a dedicated operation");
        if (request.Operation != PrivilegedOperationKind.FileSetUnixOwnership
            && (request.UnixOwner is not null || request.UnixGroup is not null))
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "ownership fields require an ownership operation");
        switch (request.Operation)
        {
            case PrivilegedOperationKind.FileSetUnixOwnership
                when (request.DestinationPath is not null || request.NewName is not null || request.FileName is not null
                      || request.ContentBase64 is not null || request.UnixMode is not null || request.Overwrite
                      || request.Offset is not null || request.ReadCount is not null):
                return Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid ownership operation shape");
            case PrivilegedOperationKind.SingBoxComponentObservation or PrivilegedOperationKind.SingBoxRuntimeQuery or PrivilegedOperationKind.SingBoxRuntimePlan
                or PrivilegedOperationKind.SingBoxRuntimeExecute or PrivilegedOperationKind.SingBoxRuntimeRecover
                or PrivilegedOperationKind.SingBoxRuntimeCancel
                or PrivilegedOperationKind.SingBoxRuntimeRecoveryQuery or PrivilegedOperationKind.SingBoxRuntimeRecoveryStop
                or PrivilegedOperationKind.SingBoxRuntimeRecoveryClose:
                return await SingBoxRuntimeOperations.ExecuteAsync(request, report: progress);
            case PrivilegedOperationKind.MihomoComponentObservation or PrivilegedOperationKind.MihomoRuntimeQuery or PrivilegedOperationKind.MihomoRuntimeInventoryQuery
                or PrivilegedOperationKind.MihomoRuntimeResponsibilityQuery
                or PrivilegedOperationKind.MihomoRuntimePlan
                or PrivilegedOperationKind.MihomoRuntimeExecute or PrivilegedOperationKind.MihomoRuntimeRecover
                or PrivilegedOperationKind.MihomoRuntimeCancel or PrivilegedOperationKind.MihomoRuntimeRecoveryQuery
                or PrivilegedOperationKind.MihomoRuntimeRecoveryStop or PrivilegedOperationKind.MihomoRuntimeRecoveryClose
                or PrivilegedOperationKind.MihomoRuntimeConfigure or PrivilegedOperationKind.MihomoRuntimeResources
                or PrivilegedOperationKind.MihomoRuntimeResourceQuery or PrivilegedOperationKind.MihomoRuntimeTunStop
                or PrivilegedOperationKind.MihomoRuntimeTunStart or PrivilegedOperationKind.MihomoRuntimeTunRestart:
                return await MihomoRuntimeOperations.ExecuteAsync(request, report: progress);
        }

        if (request.RuntimeLifecycle is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "runtime lifecycle fields require a dedicated operation");
        if (request.Operation is PrivilegedOperationKind.RuntimeSources or PrivilegedOperationKind.RuntimeCatalogGet or PrivilegedOperationKind.RuntimeCatalogRefresh)
            return await RuntimeSourceOperations.ExecuteAsync(request);
        if (request.RuntimeSourceId is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "runtime source fields require a dedicated operation");
        if (request.Operation is PrivilegedOperationKind.ProxyServerStatus or PrivilegedOperationKind.ProxyServerAction or PrivilegedOperationKind.ProxyServerValidate or PrivilegedOperationKind.ProxyServerApply or PrivilegedOperationKind.ProxyServerGenerateKeys
            or PrivilegedOperationKind.ProxyServerPublicationReceipt or PrivilegedOperationKind.ProxyServerRecoverPublication)
            return await SingBoxOperations.ExecuteAsync(request);
        if (request.ProxyServer is not null) return Fail(64, PrivilegedProblemCode.InvalidRequest, "ProxyServer fields require a dedicated operation");
        if (request.Operation is PrivilegedOperationKind.ComponentPackageQuery or PrivilegedOperationKind.ComponentPackageInstall or PrivilegedOperationKind.ComponentPackageChange or PrivilegedOperationKind.ComponentPackageRecover)
        {
            var clean = new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId,
                Correlation: request.Correlation, Version: request.Version,
                ComponentId: request.Operation == PrivilegedOperationKind.ComponentPackageRecover ? null : request.ComponentId,
                PackageExpectation: request.Operation is PrivilegedOperationKind.ComponentPackageInstall or PrivilegedOperationKind.ComponentPackageChange ? request.PackageExpectation : null,
                PackageChange: request.Operation == PrivilegedOperationKind.ComponentPackageChange ? request.PackageChange : null,
                PackageRecovery: request.Operation == PrivilegedOperationKind.ComponentPackageRecover ? request.PackageRecovery : null);
            if (request != clean) return Fail(64, PrivilegedProblemCode.InvalidRequest, "unexpected package request fields");
        }
        if (request.PackageChange is not null && request.Operation != PrivilegedOperationKind.ComponentPackageChange)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "package change requires its dedicated operation");
        if (request.Operation == PrivilegedOperationKind.ModulePackageQuery)
        {
            var clean = new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId,
                Correlation: request.Correlation, Version: request.Version, ModulePackageQuery: request.ModulePackageQuery);
            if (request != clean) return Fail(64, PrivilegedProblemCode.InvalidRequest, "unexpected module package query fields");
            return await QueryModulePackageAsync(request.ModulePackageQuery);
        }
        if (request.ModulePackageQuery is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "module package query requires its dedicated operation");
        if (request.Operation == PrivilegedOperationKind.ModulePackageApply)
        {
            var clean = new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId,
                Correlation: request.Correlation, Version: request.Version, ModulePackageApply: request.ModulePackageApply);
            if (request != clean) return Fail(64, PrivilegedProblemCode.InvalidRequest, "unexpected module package transaction fields");
            return await ApplyModulePackageTransactionAsync(request.ModulePackageApply, operationId);
        }
        if (request.ModulePackageApply is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "module package transaction requires its dedicated operation");
        if (request.Operation == PrivilegedOperationKind.ModuleFileQuery)
        {
            var clean = new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId,
                Correlation: request.Correlation, Version: request.Version, ModuleFileQuery: request.ModuleFileQuery);
            if (request != clean) return Fail(64, PrivilegedProblemCode.InvalidRequest, "unexpected module file query fields");
            return await QueryModuleFileAsync(request.ModuleFileQuery);
        }
        if (request.ModuleFileQuery is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "module file query requires its dedicated operation");
        if (request.Operation == PrivilegedOperationKind.ModuleFileApply)
        {
            var clean = new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId,
                Correlation: request.Correlation, Version: request.Version, ModuleFileApply: request.ModuleFileApply);
            if (request != clean) return Fail(64, PrivilegedProblemCode.InvalidRequest, "unexpected module file transaction fields");
            return await ApplyModuleFileTransactionAsync(request.ModuleFileApply, operationId);
        }
        if (request.ModuleFileApply is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "module file transaction requires its dedicated operation");
        if (request.Operation == PrivilegedOperationKind.ModuleDataQuery)
        {
            var clean = new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId,
                Correlation: request.Correlation, Version: request.Version, ModuleDataQuery: request.ModuleDataQuery);
            if (request != clean) return Fail(64, PrivilegedProblemCode.InvalidRequest, "unexpected module data query fields");
            return await QueryModuleDataAsync(request.ModuleDataQuery);
        }
        if (request.ModuleDataQuery is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "module data query requires its dedicated operation");
        if (request.Operation == PrivilegedOperationKind.ModuleDataApply)
        {
            var clean = new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId,
                Correlation: request.Correlation, Version: request.Version, ModuleDataApply: request.ModuleDataApply);
            if (request != clean) return Fail(64, PrivilegedProblemCode.InvalidRequest, "unexpected module data transaction fields");
            return await ApplyModuleDataTransactionAsync(request.ModuleDataApply, operationId);
        }
        if (request.ModuleDataApply is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "module data transaction requires its dedicated operation");
        if (request.Operation == PrivilegedOperationKind.ModuleApplicationQuery)
        {
            var clean = new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId,
                Correlation: request.Correlation, Version: request.Version, ModuleApplicationQuery: request.ModuleApplicationQuery);
            if (request != clean) return Fail(64, PrivilegedProblemCode.InvalidRequest, "unexpected module application query fields");
            return await QueryModuleApplicationAsync(request.ModuleApplicationQuery);
        }
        if (request.ModuleApplicationQuery is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "module application query requires its dedicated operation");
        if (request.Operation == PrivilegedOperationKind.ModuleApplicationApply)
        {
            var clean = new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId,
                Correlation: request.Correlation, Version: request.Version, ModuleApplicationApply: request.ModuleApplicationApply);
            if (request != clean) return Fail(64, PrivilegedProblemCode.InvalidRequest, "unexpected module application transaction fields");
            return await ApplyModuleApplicationTransactionAsync(request.ModuleApplicationApply, operationId);
        }
        if (request.ModuleApplicationApply is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "module application transaction requires its dedicated operation");
        switch (request.Operation)
        {
            case PrivilegedOperationKind.FrpArchiveCatalog:
            {
                var clean = new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId,
                    Correlation: request.Correlation, Version: request.Version);
                if (request != clean) return Fail(64, PrivilegedProblemCode.InvalidRequest, "unexpected FRP catalog fields");
                var architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture;
                if (architecture is not (System.Runtime.InteropServices.Architecture.X64 or System.Runtime.InteropServices.Architecture.Arm64))
                    return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "FRP platform unsupported");
                var releases = OperatingSystem.IsWindows() && policy.WindowsRuntimes is { } windows
                    ? windows.FrpReleases.Where(pin => pin.Rid == WindowsManagedRuntimePolicy.Rid).ToArray()
                    : OperatingSystem.IsLinux() ? [RelaxKonOS.ManagedRuntimes.ComponentPackages.PinnedArchives.LinuxFrp(architecture == System.Runtime.InteropServices.Architecture.Arm64)] : [];
                return new PrivilegedOperationResult(true, PinnedArchives: releases.Select(pin => RelaxKonOS.ManagedRuntimes.ComponentPackages.PinnedArchives.Frp(pin)).ToArray());
            }
            case PrivilegedOperationKind.NginxArchiveQuery or PrivilegedOperationKind.NginxArchiveInstall:
                return OperatingSystem.IsWindows()
                    ? await WindowsManagedRuntimeHost.PinnedNginxAsync(request, policy.WindowsRuntimes)
                    : Fail(64, PrivilegedProblemCode.UnsupportedOperation, "nginx archive host unsupported");
            case PrivilegedOperationKind.NginxReviewSite or PrivilegedOperationKind.NginxPublishSite
                or PrivilegedOperationKind.NginxSiteReceipt:
                if (OperatingSystem.IsWindows() && policy.WindowsRuntimes is { NativeNginxPublication: true } publicationPolicy)
                    return await NginxWindowsPublication.ExecuteAsync(request, publicationPolicy);
                return OperatingSystem.IsLinux() ? await NginxNativePublication.ExecuteAsync(request)
                    : Fail(64, PrivilegedProblemCode.UnsupportedOperation, "nginx system publishing unavailable");
            case PrivilegedOperationKind.NginxObserveSites:
                return await NginxNativeInventory.ReadAsync(request, policy.WindowsRuntimes);
            case PrivilegedOperationKind.SquidObserveRuntime:
                return await SquidObservationOperation.RuntimeAsync(request, SquidLinuxSource.InspectInstanceAsync,
                    new SquidLinuxSource(), SquidLinuxSource.ListenerMarker, HasPendingSquidPackage);
            case PrivilegedOperationKind.SquidObserveConfiguration:
                return await SquidObservationOperation.ExecuteAsync(request, SquidLinuxSource.ObserveInstanceAsync);
            case PrivilegedOperationKind.SquidStatus
                or PrivilegedOperationKind.SquidConfigurationReceipt or PrivilegedOperationKind.SquidLifecycleReceipt or PrivilegedOperationKind.SquidTrackedLifecycle
                or PrivilegedOperationKind.SquidAccountReceipt
                or PrivilegedOperationKind.SquidValidateConfiguration or PrivilegedOperationKind.SquidAccountsRead or PrivilegedOperationKind.SquidAccountMutate:
                return await SquidOperations.ExecuteAsync(request);
        }

        if (request.SquidConfiguration is not null || request.SquidServiceAction is not null || request.SquidAccount is not null || request.SquidAccountRequestIdentity is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "Squid fields require a dedicated operation");
        if (request.Operation is PrivilegedOperationKind.ProcessSnapshot or PrivilegedOperationKind.ProcessTerminate or PrivilegedOperationKind.ProcessIcon)
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
                return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "process operations are unavailable on this platform");
            var clean = request.Operation == PrivilegedOperationKind.ProcessSnapshot
                ? new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId, Correlation: request.Correlation, Version: request.Version)
                : new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId, Correlation: request.Correlation,
                    Version: request.Version, ProcessId: request.ProcessId, ProcessExpectedStartTime: request.ProcessExpectedStartTime);
            if (request != clean)
                return Fail(64, PrivilegedProblemCode.InvalidRequest, "unexpected process operation fields");
            try
            {
                if (request.Operation == PrivilegedOperationKind.ProcessSnapshot)
                    return new PrivilegedOperationResult(true, ProcessSnapshot: HostProcessSnapshotCollector.Capture());
                if (request.ProcessId is not > 0 || request.ProcessExpectedStartTime is not { } expectedStartTime || expectedStartTime == default)
                    return Fail(64, PrivilegedProblemCode.InvalidRequest, "process id and expected start time are required");
                if (request.Operation == PrivilegedOperationKind.ProcessIcon)
                {
                    var icon = await ProcessIcons.GetIconAsync(
                        request.ProcessId.Value, expectedStartTime, CancellationToken.None);
                    return new PrivilegedOperationResult(true, OutputBase64: icon is null ? null : Convert.ToBase64String(icon.Data),
                        ProcessIconContentType: icon?.ContentType);
                }
                if (request.ProcessId.Value == Environment.ProcessId)
                    return new PrivilegedOperationResult(false, 1, ProcessTermination: new KillProcessResultDto(false, false, "process.helper_self_protected", null));
                var termination = ProcessInstanceTermination.Terminate(
                    request.ProcessId.Value, expectedStartTime, CancellationToken.None);
                return new PrivilegedOperationResult(termination.Success, ExitCode: termination.Success ? 0 : 1, ProcessTermination: termination);
            }
            catch (InvalidDataException)
            { return Fail(1, PrivilegedProblemCode.ContentTooLarge, "host process snapshot exceeds the Helper response limit"); }
            catch
            { return Fail(1, PrivilegedProblemCode.InternalError, "process operation failed"); }
        }
        if (request.ProcessId is not null || request.ProcessExpectedStartTime is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "process fields require a dedicated operation");
        if (request.Operation != PrivilegedOperationKind.ManagedRuntime && request.ManagedRuntime is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "runtime fields require a dedicated operation");
        if (request.Operation is PrivilegedOperationKind.TailscaleInstallerQuery or PrivilegedOperationKind.TailscaleInstallerExecute or PrivilegedOperationKind.TailscaleInstallerRecover)
            return await TailscaleInstallerOperations.ExecuteAsync(request);
        if (request.TailscaleInstaller is not null) return Fail(64, PrivilegedProblemCode.InvalidRequest, "Installer fields require a dedicated operation");
        if (request.Operation is PrivilegedOperationKind.TailscaleControlRead or PrivilegedOperationKind.TailscaleControlExecute or PrivilegedOperationKind.TailscaleControlReceipt
            or PrivilegedOperationKind.TailscaleRecoveryRead or PrivilegedOperationKind.TailscaleRecoveryClose or PrivilegedOperationKind.TailscaleRecoveryReceipt
            or PrivilegedOperationKind.TailscaleLoginBegin or PrivilegedOperationKind.TailscaleLoginObserve or PrivilegedOperationKind.TailscaleLoginReceipt or PrivilegedOperationKind.TailscaleLoginChallenge
            or PrivilegedOperationKind.TailscaleLoginRecoveryRead or PrivilegedOperationKind.TailscaleLoginClose or PrivilegedOperationKind.TailscaleLoginRecoveryReceipt)
            return await TailscaleControlOperations.ExecuteAsync(request);
        if (request.TailscaleChange is not null || request.TailscaleRecovery is not null
                                                || request.TailscaleLogin is not null || request.TailscaleLoginIdentity is not null || request.TailscaleLoginClose is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "Tailscale fields require a dedicated operation");
        switch (request.Operation)
        {
            case PrivilegedOperationKind.TailscaleObserveNode:
                return await TailscaleServiceProbe.ExecuteAsync(request, new TailscaleOperations.ProtectedStatusCommand(),
                    TailscaleServiceProbe.ReadAsync);
            case PrivilegedOperationKind.TailscaleStatus:
                return await TailscaleOperations.ExecuteAsync(request);
            case PrivilegedOperationKind.HostNetworkRead or PrivilegedOperationKind.HostNetworkApply or PrivilegedOperationKind.HostNetworkConfirm:
                return await RelaxKonOS.PrivilegedHelper.HostNetworkOperations.ExecuteAsync(request);
        }

        if (request.NetworkChange is not null || request.NetworkCheckpoint is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "network fields require a dedicated operation");
        if (request.Operation == PrivilegedOperationKind.ManagedRuntime)
        {
            // No general-purpose fields may ride along with a runtime request.
            var clean = new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId,
                Correlation: request.Correlation, Version: request.Version, ManagedRuntime: request.ManagedRuntime);
            if (request != clean) return Fail(64, PrivilegedProblemCode.InvalidRequest, "unexpected runtime request fields");
            try
            {
                return OperatingSystem.IsWindows()
                    ? await WindowsManagedRuntimeHost.ExecuteAsync(request.ManagedRuntime, policy.WindowsRuntimes)
                    : OperatingSystem.IsLinux() ? await LinuxFrpServiceManager.ExecuteAsync(request.ManagedRuntime)
                        : Fail(64, PrivilegedProblemCode.UnsupportedOperation, "Managed service operation is unavailable");
            }
            catch (UnauthorizedAccessException) { return Fail(77, PrivilegedProblemCode.ResourceNotAllowed, "Managed service ownership validation failed"); }
            catch (Exception exception) when (exception is TimeoutException or System.ServiceProcess.TimeoutException or OperationCanceledException)
            { return Fail(70, PrivilegedProblemCode.TimedOut, "Managed service operation timed out"); }
            catch (Exception exception) when (exception is IOException or System.Net.Http.HttpRequestException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { return Fail(70, PrivilegedProblemCode.InternalError, "Managed service operation failed"); }
        }
        if (OperatingSystem.IsWindows() && request.Operation is PrivilegedOperationKind.NginxWriteManagedFile
                or PrivilegedOperationKind.NginxMoveManagedFile or PrivilegedOperationKind.NginxDeleteManagedFile)
            return await WindowsManagedRuntimeHost.FileAsync(request, policy.WindowsRuntimes);
        if (OperatingSystem.IsWindows() && request.Operation is (>= PrivilegedOperationKind.SmbDetect
            and <= PrivilegedOperationKind.SmbSetUserPassword) or PrivilegedOperationKind.SmbObserveWindowsShares
            or PrivilegedOperationKind.SmbPreviewWindowsRemark or PrivilegedOperationKind.SmbApplyWindowsRemark
            or PrivilegedOperationKind.SmbPreviewWindowsPermissions
            or PrivilegedOperationKind.SmbApplyWindowsPermissions or PrivilegedOperationKind.SmbCreateWindowsShare
            or PrivilegedOperationKind.SmbPreviewWindowsCreation)
        {
            if (request.Operation == PrivilegedOperationKind.SmbPackageInstall && progress is not null)
                await progress(PrivilegedOperationFrame.Report(InstallationStage.Installing));
            var windowsResult = await WindowsSmbNativeOperations.ExecuteAsync(request);
            return request.Operation == PrivilegedOperationKind.SmbPackageInstall ? windowsResult with { Error = null, OutputBase64 = null } : windowsResult;
        }

        if (request.Operation is not (PrivilegedOperationKind.HostEnvironmentRead or PrivilegedOperationKind.HostEnvironmentApply)
            && (request.EnvironmentTarget is not null || request.EnvironmentChange is not null))
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "environment fields require a dedicated operation");

        if (request.Operation is not (PrivilegedOperationKind.HostIdentityRead or PrivilegedOperationKind.HostIdentityApply)
            && request.HostName is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "host name requires a dedicated operation");

        if (request.Operation != PrivilegedOperationKind.AuthenticateSystemUser
            && (request.SystemAuthenticationUsername is not null || request.SystemAuthenticationPassword is not null))
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "system authentication fields require their dedicated operation");
        if (request.Operation != PrivilegedOperationKind.CheckHostAdministrator
            && (request.HostAdministratorUsername is not null || request.HostAdministratorUid is not null))
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "administrator policy fields require their dedicated operation");

        if (request.Operation != PrivilegedOperationKind.DockerEngineConfigureProxy && request.DockerProxy is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "docker proxy fields require their dedicated operation");

        if (request.Operation is not (PrivilegedOperationKind.LinuxSystemProxyRead or PrivilegedOperationKind.LinuxSystemProxyApply
                or PrivilegedOperationKind.LinuxSystemProxyApplyTracked or PrivilegedOperationKind.LinuxSystemProxyReceipt)
            && request.LinuxSystemProxy is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "Linux system proxy fields require their dedicated operation");

        if (request.Operation != PrivilegedOperationKind.DockerEngineServiceAction && request.DockerServiceAction is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "docker service action fields require their dedicated operation");

        if (request.Operation is not (PrivilegedOperationKind.FileUploadChunk or PrivilegedOperationKind.FileRead) && request.Offset is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "an offset requires the upload chunk operation");

        if (request.Operation == PrivilegedOperationKind.FileRead
                ? request.Offset is not >= 0 || request.ReadCount is not (>= 0 and <= RelaxKonOS.Protocol.UserExecution.UserExecutionFileReads.MaximumChunkBytes)
                : request.ReadCount is not null)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid file read range");

        if (request.Operation == PrivilegedOperationKind.FirewallObserveWindowsRules)
            return OperatingSystem.IsWindows() ? WindowsFirewallOperations.Execute(request)
                : Fail(64, PrivilegedProblemCode.UnsupportedOperation, "Windows firewall is unavailable");

        var isFileOperation = request.Operation is >= PrivilegedOperationKind.FileRead and <= PrivilegedOperationKind.FileCreateDirectory
            or >= PrivilegedOperationKind.FileGetSpecialLocations and <= PrivilegedOperationKind.FileCreateStaging;
        if (isFileOperation != (request.FileAuthorizationSource is not null)
            || request.FileAuthorizationSource is { } fileSource && !Enum.IsDefined(fileSource)
            || request.UnixMode is not null && request.Operation != PrivilegedOperationKind.FileSetUnixPermissions
            || request.Recursive && request.Operation is not (PrivilegedOperationKind.FileSetUnixPermissions or PrivilegedOperationKind.FileSetUnixOwnership)
            || request.Operation == PrivilegedOperationKind.FileSetUnixOwnership
            && (string.IsNullOrWhiteSpace(request.UnixOwner) || string.IsNullOrWhiteSpace(request.UnixGroup)
                                                             || request.UnixOwner.Length > 256 || request.UnixGroup.Length > 256)
            || request.Operation != PrivilegedOperationKind.FileSetUnixOwnership
            && (request.UnixOwner is not null || request.UnixGroup is not null))
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "file authorization shape is invalid");
        var fileRoots = isFileOperation ? policy.FileRoots(request.FileAuthorizationSource!.Value) : Array.Empty<string>();
        try
        {
            // Generic elevated file grants cannot mutate the Helper's executable/configuration store.
            if (OperatingSystem.IsWindows() && policy.WindowsRuntimes is { } runtimes
                                            && isFileOperation && new[] { request.Path, request.DestinationPath }.Any(path => path is not null
                                                && (WindowsManagedRuntimePolicy.Contains(runtimes.PrivateRoot, path)
                                                    || request.Operation is not (PrivilegedOperationKind.FileRead or PrivilegedOperationKind.FileListDirectory
                                                        or PrivilegedOperationKind.FileGetInfo or PrivilegedOperationKind.FileGetProperties or PrivilegedOperationKind.FileGetSpecialLocations)
                                                    && WindowsManagedRuntimePolicy.Contains(runtimes.NginxRoot, path)
                                                    && !WindowsManagedRuntimePolicy.Contains(Path.Combine(runtimes.NginxRoot, "sites"), path))))
                return Fail(64, PrivilegedProblemCode.ResourceNotAllowed, "runtime files require dedicated operations");
            // File roots are a privilege boundary, not merely an input filter. Keep their directory
            // descriptors open throughout the operation so a path component replaced after validation
            // cannot redirect root-owned I/O through a symlink. Construction is inside this guarded
            // boundary: a missing or unreadable policy must be a stable AccessDenied result, never a
            // Helper process crash.
            using var fileRootAnchors = isFileOperation && OperatingSystem.IsLinux()
                ? RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.AnchorAllowedRoots(fileRoots)
                : null;
            return request.Operation switch
            {
                PrivilegedOperationKind.LinuxSystemProxyRead or PrivilegedOperationKind.LinuxSystemProxyApply
                    or PrivilegedOperationKind.LinuxSystemProxyApplyTracked or PrivilegedOperationKind.LinuxSystemProxyReceipt => OperatingSystem.IsLinux()
                        ? LinuxSystemProxyOperations.Execute(request)
                        : Fail(69, PrivilegedProblemCode.UnsupportedOperation, "Linux system proxy is unavailable on this platform"),
                PrivilegedOperationKind.HostEnvironmentRead or PrivilegedOperationKind.HostEnvironmentApply => OperatingSystem.IsWindows()
                    ? RelaxKonOS.PrivilegedHelper.WindowsEnvironmentOperations.Execute(request)
                    : OperatingSystem.IsLinux()
                        ? RelaxKonOS.PrivilegedHelper.LinuxEnvironmentOperations.Execute(request)
                        : Fail(69, PrivilegedProblemCode.UnsupportedOperation, "environment provider is unavailable on this platform"),
                PrivilegedOperationKind.HostTimeRead or PrivilegedOperationKind.HostTimeApply => await RelaxKonOS.PrivilegedHelper.HostTimeOperations.ExecuteAsync(request),
                PrivilegedOperationKind.HostIdentityRead or PrivilegedOperationKind.HostIdentityApply => await RelaxKonOS.PrivilegedHelper.HostIdentityOperations.ExecuteAsync(request),
                PrivilegedOperationKind.FileRead => await ReadFileAsync(request.Path, fileRoots, request.Offset!.Value, request.ReadCount!.Value),
                PrivilegedOperationKind.FileListDirectory => ListDirectory(request.Path, fileRoots),
                PrivilegedOperationKind.FileWrite => await WriteFileAsync(request.Path, request.ContentBase64, fileRoots),
                PrivilegedOperationKind.FileDelete => Delete(request.Path, fileRoots),
                PrivilegedOperationKind.FileRename => Rename(request.Path, request.NewName, fileRoots),
                PrivilegedOperationKind.FileMove => Move(request.Path, request.DestinationPath, request.Overwrite, fileRoots),
                PrivilegedOperationKind.FileCopy => Copy(request.Path, request.DestinationPath, request.Overwrite, fileRoots),
                PrivilegedOperationKind.FileUpload => await UploadAsync(request.Path, request.FileName, request.ContentBase64, fileRoots),
                PrivilegedOperationKind.FileUploadChunk => await AppendUploadChunkAsync(request.Path, request.Offset, request.ContentBase64, fileRoots),
                PrivilegedOperationKind.FileUploadCommit => CommitUpload(request.Path, request.FileName, fileRoots),
                PrivilegedOperationKind.FileCreateDirectory => CreateDirectory(request.Path, fileRoots),
                PrivilegedOperationKind.FileGetSpecialLocations => GetSpecialLocations(request.Path, fileRoots),
                PrivilegedOperationKind.FileGetInfo => GetInfo(request.Path, fileRoots),
                PrivilegedOperationKind.FileGetProperties => GetProperties(request.Path, fileRoots),
                PrivilegedOperationKind.FileSetUnixOwnership => SetUnixOwnership(request.Path, request.UnixOwner!, request.UnixGroup!, request.Recursive, fileRoots),
                PrivilegedOperationKind.FileSetUnixPermissions => SetUnixPermissions(request.Path, request.UnixMode, request.Recursive, fileRoots),
                PrivilegedOperationKind.FileGetStagingLength => GetStagingLength(request.Path, fileRoots),
                PrivilegedOperationKind.FileDeleteStaging => DeleteStaging(request.Path, fileRoots),
                PrivilegedOperationKind.FileCreateStaging => CreateStaging(request.Path, fileRoots),
                PrivilegedOperationKind.NativeServiceAction => await ApplyNativeServiceActionAsync(request.ServiceId, request.ServiceAction, policy.AllowedServiceIds),
                PrivilegedOperationKind.NginxSystemServiceAction => await ApplyNginxSystemServiceActionAsync(request.NginxServiceAction),
                PrivilegedOperationKind.NginxTrackedReload => await RunTrackedNginxServiceAsync(request.OperationId),
                PrivilegedOperationKind.NginxTrackedLifecycle => await RunTrackedNginxLifecycleAsync(request.OperationId, request.NginxServiceAction),
                PrivilegedOperationKind.NginxReloadReceipt => QueryNginxServiceReceipt(request.OperationId, request.NginxServiceAction),
                PrivilegedOperationKind.NginxRetireReloadReceipt => RetireNginxReloadReceipt(request.OperationId),
                PrivilegedOperationKind.NginxSealPublicationReload => await SealNginxPublicationReloadAsync(request),
                PrivilegedOperationKind.NginxServiceIdle => await ConfirmNginxServiceIdleAsync(),
                PrivilegedOperationKind.NginxFirstWebsiteCheck => await CheckNginxFirstWebsiteAsync(),
                PrivilegedOperationKind.NginxPackageInstall => await InstallNginxPackageAsync(request.PackageVersion),
                PrivilegedOperationKind.NginxPackageUninstall => await UninstallNginxPackageAsync(request.NginxManagedStorage == true),
                PrivilegedOperationKind.ComponentPackageQuery => await QueryComponentPackageAsync(request.ComponentId, request.OperationId),
                PrivilegedOperationKind.ComponentPackageRecover => await RecoverComponentPackageAsync(request.PackageRecovery, request.OperationId),
                PrivilegedOperationKind.ComponentPackageChange => await ChangeComponentPackageAsync(request.ComponentId, request.PackageExpectation, request.PackageChange, request.OperationId),
                PrivilegedOperationKind.ComponentPackageInstall => await InstallComponentPackageAsync(request.ComponentId, request.PackageExpectation, request.OperationId),
                PrivilegedOperationKind.NginxConfigurationTest => await TestNginxConfigurationAsync(),
                PrivilegedOperationKind.NginxRuntimeStatus => await GetNginxRuntimeStatusAsync(),
                PrivilegedOperationKind.NginxWriteManagedFile => await WriteNginxManagedFileAsync(request.Path, request.ContentBase64),
                PrivilegedOperationKind.NginxMoveManagedFile => MoveNginxManagedFile(request.Path, request.DestinationPath, request.Overwrite),
                PrivilegedOperationKind.NginxDeleteManagedFile => DeleteNginxManagedFile(request.Path),
                PrivilegedOperationKind.NginxGrantStaticSiteReadAccess => OperatingSystem.IsWindows()
                    ? GrantWindowsNginxStaticSiteReadAccess(request.Path, policy.WindowsRuntimes)
                    : await GrantNginxStaticSiteReadAccessAsync(request.Path),
                PrivilegedOperationKind.ProxyMihomoServiceAction => await ApplyProxyMihomoServiceActionAsync(request.ProxyMihomoServiceAction),
                PrivilegedOperationKind.ProxyMihomoInstallSystemService => await InstallProxyMihomoSystemServiceAsync(),
                PrivilegedOperationKind.ProxyMihomoRemoveSystemService => await RemoveProxyMihomoSystemServiceAsync(),
                PrivilegedOperationKind.GitPackageInstall => await InstallGitPackageAsync(),
                PrivilegedOperationKind.DockerEngineInstall => await InstallDockerEngineAsync(),
                PrivilegedOperationKind.DockerEngineProxyObservation => await ObserveDockerEngineProxyAsync(),
                PrivilegedOperationKind.DockerEngineConfigureProxy => await ConfigureDockerEngineProxyAsync(request.DockerProxy),
                PrivilegedOperationKind.DockerEngineAvailability => request == new PrivilegedOperationRequest(
                    request.Operation, OperationId: request.OperationId, Correlation: request.Correlation, Version: request.Version)
                    ? await ObserveDockerAvailabilityAsync()
                    : DockerFailure(PrivilegedProblemCode.InvalidRequest),
                PrivilegedOperationKind.DockerEngineServiceObservation => await DockerLifecycleAsync(null),
                PrivilegedOperationKind.DockerEngineServiceAction => await ApplyDockerEngineServiceActionAsync(request.DockerServiceAction),
                PrivilegedOperationKind.FirewallUfwStatus => request == new PrivilegedOperationRequest(request.Operation,
                    OperationId: request.OperationId, Correlation: request.Correlation, Version: request.Version,
                    FirewallNumberedStatus: request.FirewallNumberedStatus)
                    ? await ReadFirewallStatusAsync(request.FirewallNumberedStatus == true)
                    : Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid UFW observation"),
                PrivilegedOperationKind.SmbDetect => await DetectSmbAsync(),
                PrivilegedOperationKind.SmbPackageInstall => await InstallSambaPackageAsync(),
                PrivilegedOperationKind.SmbServiceAction => await ApplySmbServiceActionAsync(request.SmbServiceAction),
                PrivilegedOperationKind.SmbPublishLinuxPatch when OperatingSystem.IsLinux() =>
                    await PublishSambaPatchAsync(request),
                PrivilegedOperationKind.SmbPreviewLinuxPatch when OperatingSystem.IsLinux() => request.OperationId is { } previewId &&
                    previewId != Guid.Empty && request.SmbLinuxPatch is { } patch && patch.IsValid() &&
                    request == new PrivilegedOperationRequest(request.Operation, OperationId: previewId,
                        Correlation: request.Correlation, Version: request.Version, SmbLinuxPatch: patch)
                    ? await ReviewSambaAsync(patch)
                    : Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid Samba preview request"),
                PrivilegedOperationKind.SmbObserveLinuxShares => await ObserveSambaSharesAsync(),
                PrivilegedOperationKind.SmbReadUsers => await ReadSambaUsersAsync(),
                PrivilegedOperationKind.SmbSetUserEnabled => await SetSambaUserEnabledAsync(request.SmbUsername, request.SmbUserEnabled),
                PrivilegedOperationKind.SmbSetUserPassword => await SetSambaUserPasswordAsync(request.SmbUsername, request.SmbPassword),
                PrivilegedOperationKind.AuthenticateSystemUser => LinuxPamAuthentication.Execute(request),
                PrivilegedOperationKind.CheckHostAdministrator => await LinuxHostAdministratorPolicy.CheckAsync(
                    request.HostAdministratorUsername, request.HostAdministratorUid),
                // Windows SMB operations are intentionally rejected by this cross-platform executor.
                // The LocalSystem implementation must use compiled Windows APIs, never a command string.
                PrivilegedOperationKind.SmbCreateWindowsShare
                    => Fail(64, PrivilegedProblemCode.UnsupportedOperation, "windows SMB API operation is unavailable"),
                _ => Fail(64, PrivilegedProblemCode.UnsupportedOperation, "unsupported operation"),
            };
        }
        catch (UnauthorizedAccessException) { return Fail(77, PrivilegedProblemCode.AccessDenied, "access denied"); }
        catch (DirectoryNotFoundException) { return Fail(2, PrivilegedProblemCode.NotFound, "target directory does not exist"); }
        catch (FileNotFoundException) { return Fail(2, PrivilegedProblemCode.NotFound, "path does not exist"); }
        catch (IOException) { return Fail(1, PrivilegedProblemCode.Conflict, "file operation failed"); }
        catch (ArgumentException) { return Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid request"); }
        catch { return Fail(1, PrivilegedProblemCode.InternalError, "helper operation failed"); }
    }
}
