using RelaxKonOS.Protocol.Proxy;
if (args is ["--linux-nginx-removal-checks", var removalStorage] && OperatingSystem.IsLinux())
{
    LinuxNginxRetentionChecks.Remove(removalStorage);
    return;
}
if (args is ["--linux-nginx-retention-checks", var nginxStorage] && OperatingSystem.IsLinux())
{
    await LinuxNginxRetentionChecks.RunAsync(nginxStorage);
    return;
}
if (args is ["--frpc-external-isolated"] && OperatingSystem.IsLinux())
{
    await FrpcExternalLiveChecks.RunAsync();
    return;
}
if (args is ["--frpc-linux-live", var targetService, var controlPort, var localPort, var remotePort])
{
    await FrpcLinuxLiveChecks.RunAsync(targetService, int.Parse(controlPort), int.Parse(localPort), int.Parse(remotePort));
    return;
}
if (args is ["-c", var fixtureConfig] && Path.GetFileName(fixtureConfig) == "frpc.toml" &&
    Environment.GetEnvironmentVariable("RK_TEST_FRPC_CHILD") == "1")
{
    Console.WriteLine("fixture ready");
    await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
    return;
}
if (args is ["--squid-traffic-isolated", "plain" or "challenge"])
{
    await SquidIsolatedChecks.TrafficAsync(args[1] == "challenge");
    return;
}
if (args is ["--squid-reload-isolated", var squidPid, "normal" or "receipt" or "pending" or "verify"] && int.TryParse(squidPid, out var isolatedPid))
{
    await SquidIsolatedChecks.ReloadAsync(isolatedPid,args[2]);
    return;
}
if (args is ["--squid-linux-isolated"])
{
    await SquidIsolatedChecks.RunAsync();
    return;
}
if (args is ["--squid-linux-validate-only"])
{
    await SquidNativeGraphChecks.ValidateLinuxAsync();
    return;
}
if (args is ["--squid-linux-source-only"])
{
    await SquidNativeGraphChecks.RunLinuxAsync();
    return;
}
if (args is ["--smb-testparm-only"])
{
    if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Requires Linux and /usr/bin/testparm.");
    await SmbNativeSamples.CheckTestparmAsync();
    return;
}
if (args is ["--smb-windows-inventory", var inventoryHelper] && OperatingSystem.IsWindows())
{
    await SmbReadChecks.ReadWindowsAsync(inventoryHelper);
    return;
}
if (args is ["--smb-windows-access", var accessHelper, var accessName, var accessPath] && OperatingSystem.IsWindows())
{
    await WindowsShareAccessLiveChecks.RunAsync(accessHelper, accessName, accessPath);
    return;
}
if (args is ["--smb-windows-remark", var remarkHelper, var remarkName, var remarkPath])
{
    await WindowsRemarkLiveChecks.RunAsync(remarkHelper, remarkName, remarkPath);
    return;
}
if (args is ["--smb-samples-only"])
{
    await SmbReadChecks.RunAsync();
    SmbNativeSamples.Check();
    return;
}
if (args is ["--database-control-only"] && OperatingSystem.IsLinux())
{
    await DatabaseControlRecoveryChecks.RunAsync();
    return;
}
if (args is ["--database-linux-external-mysql"] && OperatingSystem.IsLinux())
{
    await DatabaseMaintenanceEvidenceChecks.RunAsync();
    await DatabaseObservationChecks.CheckExternalMySqlAsync();
    return;
}
if (args is ["--installation-upload-child", var uploadRoot, var uploadPhase])
{
    await InstallationUploadChecks.ChildAsync(uploadRoot, uploadPhase);
    return;
}
if (args is ["--installation-upload-only"])
{
    await InstallationUploadChecks.RunAsync();
    return;
}
if (args is ["--observations-only"])
{
    ObservationContractChecks.Run();
    ServerCoreChecks.VerifyAppPermissionEvaluator();
    Console.WriteLine("PASS: Permission identity, scope, explicit denial and temporary grant expiration.");
    ReadOnlyControlGateChecks.Run();
    await ObservationAuthorizationChecks.RunAsync();
    return;
}
if (args is ["--backup-recovery-only"])
{
    var backupRoot = Directory.CreateTempSubdirectory("rk-backup-tests-");
    try
    {
        await BackupRecoveryKeyProviderChecks.RunAsync(backupRoot.FullName);
        Console.WriteLine("PASS backup recovery, retention and orphan preservation");
    }
    finally { backupRoot.Delete(recursive: true); }
    return;
}
if (args is ["--personal-browser-stop-fixture", "success" or "failure" or "backups" or "replacement" or "recover"] && OperatingSystem.IsWindows())
{
    BookmarkUninstallChecks.Run(personalCase: args[1]);
    if (args[1] == "failure") Environment.ExitCode = 7;
    return;
}
if (args is ["--inbound-checkpoint-fixture"] && OperatingSystem.IsLinux())
{
    await InboundCheckpointChecks.WriteFixtureAsync();
    return;
}
if (args is ["--p5-uninstall-only"])
{
    await P5UninstallDecouplingChecks.RunAsync();
    BookmarkUninstallChecks.Run();
    await CertificateUninstallChecks.RunAsync();
    await InboundCredentialUninstallChecks.RunAsync();
    if (OperatingSystem.IsWindows()) NginxRetentionChecks.Run();
    WebServerChecks.VerifyUninstallCapabilities();
    await WebServerChecks.VerifyNginxPackageScopeAsync();
    return;
}
if (args is ["--logs-timeline-only"])
{
    await LogsTimelineChecks.RunAsync();
    return;
}
if (args is ["--deployment-emulator-review", "system" or "user", var emulatorImageId])
{
    await DeploymentRuntimeLiveChecks.RunAsync(emulatorImageId, device: new DeploymentDeviceReview(), mountedMode: args[1]);
    return;
}
if (args is ["--deployment-device-review", "system" or "user", var deviceImageId, var linuxAddress, var tabletAddress])
{
    await DeploymentRuntimeLiveChecks.RunAsync(deviceImageId, device: new(linuxAddress, tabletAddress), mountedMode: args[1]);
    return;
}
if (args is ["--deployment-cli-worker", var cliPhase, var cliProject])
{
    await DeploymentRuntimeLiveChecks.VerifyCliWritesAsync(cliPhase, cliProject);
    return;
}
if (args is ["--deployment-volume-live"])
{
    await DeploymentRuntimeLiveChecks.VerifyVolumeAsync();
    return;
}
if (args is [var mountedCase, var mountedImageId, var mountedMode] &&
    mountedCase is "--deployment-mounted-live" or "--deployment-retain-live" or "--deployment-compensation-live" && mountedMode is "system" or "user")
{
    await DeploymentRuntimeLiveChecks.RunAsync(mountedImageId, mountedMode: mountedMode,
        retainVolume: mountedCase == "--deployment-retain-live", compensation: mountedCase == "--deployment-compensation-live");
    return;
}
if (args is ["--deployment-runtime-live", var busyBoxImageId])
{
    await DeploymentRuntimeLiveChecks.RunAsync(busyBoxImageId);
    return;
}
if (args is ["--deployment-runtime-live", var desktopImageId, var deploymentRunner, var deploymentPackage])
{
    await DeploymentRuntimeLiveChecks.RunAsync(desktopImageId, deploymentRunner, deploymentPackage);
    return;
}
if (args is ["--postgresql-claim-worker"])
{
    await PostgreSqlBackupProcessChecks.WorkerAsync();
    return;
}
if (args is ["--postgresql-process-only"])
{
    await PostgreSqlBackupProcessChecks.RunAsync();
    return;
}
if (args is ["--postgresql-only"]) { PostgreSqlTransferChecks.Run(); await PostgreSqlChecks.RunAsync(); await PostgreSqlBackupAutomationChecks.RunAsync(); return; }
if (args is ["--firewall-boundary-only"])
{
    await FirewallBoundaryChecks.RunAsync();
    await FirewallBoundaryChecks.CheckInstalledPackageAsync();
    return;
}
if (args is ["--module-domain-boundaries-only"])
{
    await FirewallBoundaryChecks.RunAsync();
    await TailscaleBoundaryChecks.RunAsync();
    await FirewallReadChecks.RunAsync();
    if (OperatingSystem.IsWindows()) await WindowsFirewallChecks.RunAsync();
    return;
}
if (args is ["--windows-personal-tailscale-live"])
{
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    await TailscaleNodeProbeChecks.PersonalAsync();
    return;
}
if (args is ["--tailscale-node-live-only"])
{
    await TailscaleNodeProbeChecks.LiveNodeAsync();
    return;
}
if (args is ["--tailscale-service-sample-only"])
{
    await TailscaleNodeProbeChecks.SampleServiceAsync();
    return;
}
if (args is ["--tailscale-dispatch-only"])
{
    await TailscaleDispatchChecks.RunAsync();
    return;
}
if (args is ["--tailscale-observation-only"])
{
    await TailscaleNodeProbeChecks.RunAsync();
    await TailscaleControlReviewChecks.RunAsync();
    return;
}
if (args is ["--tailscale-boundary-only"])
{
    await TailscaleBoundaryChecks.RunAsync();
    return;
}
if (args is ["--terminal-control-input-only"])
{
    await TerminalControlInputChecks.RunAsync();
    return;
}
if (args is ["--terminal-control-input-worker", var controlInputMode])
{
    if (controlInputMode is not ("empty" or "partial")) throw new ArgumentException("Unknown input fixture mode.");
    await TerminalControlInputChecks.RunWorkerAsync(controlInputMode == "partial");
    return;
}
if (args is ["--terminal-helper-tree-only", var treeHelperPath, var treeUid, var treeAccount, var treeHome])
{
    if (!uint.TryParse(treeUid, out var parsedTreeUid) || parsedTreeUid == 0
        || !Path.IsPathFullyQualified(treeHelperPath) || !Path.IsPathFullyQualified(treeHome))
        throw new ArgumentException("Expected current Helper path and canonical nonroot identity.");
    await TerminalTreeChecks.RunAsync(new RelaxKonOS.Server.UserExecution.UserExecutionContext(Guid.NewGuid(),
        new(RelaxKonOS.Protocol.Common.HostPlatformKind.Linux, treeUid, treeAccount, treeHome)), treeHelperPath);
    return;
}
if (args is ["--terminal-tree-privilege-checks"])
{
    await TerminalTreePrivilegeChecks.RunAsync();
    return;
}
if (args is ["--terminal-tree-privilege-worker"])
{
    await TerminalTreePrivilegeChecks.RunWorkerAsync();
    return;
}
if (args.Contains("--terminal-tree-only"))
{
    await TerminalTreeChecks.RunAsync();
    return;
}
if (args is ["--terminal-crash-only"])
{
    await TerminalTreeChecks.RunCrashAsync();
    return;
}
if (args is ["--terminal-crash-worker", var terminalCrashDirectory])
{
    await TerminalTreeChecks.RunCrashWorkerAsync(terminalCrashDirectory);
    return;
}
if (args is [var acmeMode, var acmeFixtureRoot] && acmeMode is "--acme-live-only" or "--acme-live-crash-worker" or "--acme-live-response-worker")
{
    await AcmeLiveChecks.RunAsync(acmeFixtureRoot, acmeMode);
    return;
}
if (args is ["--acme-order-key-proof", var keyFixtureRoot, var keyOperationId])
{
    AcmeLiveChecks.VerifyOrderKey(keyFixtureRoot, Guid.Parse(keyOperationId));
    return;
}
if (args is ["--acme-live-renewal-worker", var renewalFixtureRoot, var renewalCertificateId])
{
    await AcmeLiveChecks.RunAsync(renewalFixtureRoot, "--acme-live-renewal-worker", Guid.Parse(renewalCertificateId));
    return;
}
if (args is ["--nginx-recovery-worker", var nginxWorkerExecutable, var nginxWorkerRoot])
{
    await NginxProcessRecoveryChecks.RunWorkerAsync(nginxWorkerExecutable, nginxWorkerRoot);
    return;
}
if (args is ["--nginx-publication-worker", var publicationRoot, var publicationNginxPid, var publicationConfiguring])
{
    await NginxProcessRecoveryChecks.RunPublicationWorkerAsync(publicationRoot, int.Parse(publicationNginxPid), bool.Parse(publicationConfiguring));
    return;
}
if (args is ["--nginx-live-site-only", var nginxSiteRoot, var nginxSiteStage])
{
    await NginxProcessRecoveryChecks.RunSiteAsync(nginxSiteRoot, nginxSiteStage == "configuring");
    return;
}
if (args is ["--nginx-live-recovery-only", var nginxExecutable])
{
    await NginxProcessRecoveryChecks.RunAsync(nginxExecutable);
    return;
}
if (args is ["--isolated-pam-helper", var pamHelperConfiguration] && OperatingSystem.IsLinux())
{
    await IsolatedPamHelper.RunAsync(pamHelperConfiguration);
    return;
}
if (args is ["--isolated-certificate-pam-helper", var certificatePamConfiguration] && OperatingSystem.IsLinux())
{
    await IsolatedPamHelper.RunAsync(certificatePamConfiguration, allowAdministratorCheck: true);
    return;
}
if (args is ["--docker-live-http-disconnect", var httpLedger, var httpCompose, var httpProject, var httpContainer])
{
    await DockerChecks.VerifyLiveHttpDisconnectAsync(httpLedger, httpCompose, httpProject, httpContainer);
    return;
}
if (args is ["--docker-daemon-recovery-only", var daemonLedger, var daemonCompose, var daemonProject, var daemonOperation])
{
    await DockerChecks.RecoverAfterDaemonRestartAsync(daemonLedger, daemonCompose, daemonProject, Guid.Parse(daemonOperation));
    return;
}
if (args is ["--docker-live-crash-worker", var crashLedger, var crashCompose, var crashProject])
{
    await DockerChecks.RunLiveCrashWorkerAsync(crashLedger, crashCompose, crashProject);
    return;
}
if (OperatingSystem.IsWindows() && args is ["--docker-peer-witness", var peerId])
{
    await DockerWindowsPeerChecks.ServeAsync(Guid.ParseExact(peerId, "N"));
    return;
}
if (args is ["--docker-recovery-worker", var recoveryRoot, var recoveryPhase])
{
    await DockerProcessRecoveryChecks.RunWorkerAsync(recoveryRoot, recoveryPhase);
    return;
}
if (args is ["--firewall-reviewed-worker", var fwRoot, var fwPhase, var fwId])
{
    await FirewallCrashChecks.WorkerAsync(fwRoot, fwPhase, Guid.ParseExact(fwId, "N"));
    return;
}
if (args is ["--firewall-reviewed-recovery-only"])
{
    await FirewallCrashChecks.RunAsync();
    return;
}
if (args is ["--docker-reviewed-worker", var reviewedRoot, var reviewedPhase, var reviewedId])
{
    await ComposeCrashChecks.WorkerAsync(reviewedRoot, reviewedPhase, Guid.ParseExact(reviewedId, "N"));
    return;
}
if (args is ["--docker-reviewed-recovery-only"])
{
    await ComposeCrashChecks.RunAsync();
    return;
}
if (args is ["--docker-process-recovery-only"])
{
    await DockerProcessRecoveryChecks.RunAsync();
    return;
}
if (args is ["--offline-renewal-only"])
{
    await OfflineRenewalChecks.RunAsync();
    return;
}
if (args.Contains("--acme-code-only"))
{
    await AcmeExecutionChecks.RunAsync();
    return;
}
if (args is ["--compose-windows-uninstall-live"] && OperatingSystem.IsWindows())
{
    try { await WindowsComposeUninstallChecks.RunLocalEngineAsync(); }
    catch (RelaxKonOS.Server.Docker.DockerReadException error)
    {
        Console.Error.WriteLine("BLOCKED Windows Compose local inventory: " + error.ProblemCode);
        Environment.ExitCode = 2;
    }
    return;
}
if (args.Contains("--docker-compose-code-only"))
{
    DockerChecks.VerifyComposeSubsetValidation();
    await DockerComposeHttpChecks.RunAsync();
    await DockerComposeExecutionChecks.RunAsync();
    return;
}
if (args is ["--compose-write-worker", var phase, var projectName, var composeData])
{
    await DockerComposeExecutionChecks.VerifyWriteAsync(phase, projectName, composeData);
    return;
}
if (args is ["--docker-draft-live", var draftProject, var draftDirectory])
{
    await DockerComposeExecutionChecks.VerifyDraftAsync(draftProject, draftDirectory);
    return;
}
if (args.Contains("--docker-compose-config-only"))
{
    await DockerComposeExecutionChecks.VerifyRealParserAsync();
    return;
}
if (args.Contains("--module-boundary-milestones-only"))
{
    var milestoneRoot = Path.Combine(Path.GetTempPath(), "relaxkonos-module-milestones-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(milestoneRoot);
    try
    {
        await ResidentModuleCatalogChecks.RunAsync();
        await DirectHttpChallengeLifetimeChecks.RunAsync();
        await ProxyObservationLeaseChecks.RunAsync();
        await DockerComposeHttpChecks.RunAsync();
        await DockerComposeExecutionChecks.RunAsync();
        await AcmeExecutionChecks.RunAsync();
        await ModuleBackgroundOwnershipChecks.RunAsync(milestoneRoot);
        await TerminalStreamFramesChecks.RunAsync();
        if (OperatingSystem.IsLinux()) await TerminalControlInputChecks.RunAsync();
        await TerminalResidencyChecks.RunAsync();
        TerminalHubContractChecks.Run();
        await TerminalAdministratorAuthorizationChecks.RunAsync();
        var docker = Path.Combine(milestoneRoot, "docker-regression"); Directory.CreateDirectory(docker);
        var tls = Path.Combine(milestoneRoot, "tls-regression"); Directory.CreateDirectory(tls);
        await DockerChecks.VerifyStackOperationsAsync(docker);
        await DockerProcessRecoveryChecks.RunAsync();
        await WebServerChecks.VerifyOperationCancellationDrainAsync(Path.Combine(milestoneRoot, "webserver-drain"));
        await CertificateChecks.VerifyCertificateStoreAndSniAsync(tls);
        var replay = Path.Combine(milestoneRoot, "certificate-replay"); Directory.CreateDirectory(replay);
        var binding = Path.Combine(milestoneRoot, "certificate-binding"); Directory.CreateDirectory(binding);
        await CertificateOperationReplayChecks.RunAsync(replay);
        await CertificateBindingChecks.RunAsync(binding);
        Console.WriteLine("Module boundary milestone checks passed.");
    }
    finally
    {
        var parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(milestoneRoot).StartsWith(parent, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unexpected milestone test directory.");
        Directory.Delete(milestoneRoot, recursive: true);
    }
    return;
}
if (args.Contains("--terminal-lifecycle-only"))
{
    await TerminalStreamFramesChecks.RunAsync();
    await TerminalResidencyChecks.RunAsync();
    TerminalHubContractChecks.Run();
    await TerminalAdministratorAuthorizationChecks.RunAsync();
    return;
}
if (args.Contains("--resident-module-catalog-only"))
{
    await ResidentModuleCatalogChecks.RunAsync();
    await DirectHttpChallengeLifetimeChecks.RunAsync();
    return;
}
if (args.Contains("--proxy-residency-only"))
{
    await ProxyResidencyChecks.RunAsync();
    return;
}
if (args is ["--component-sources-live", var catalogHostAddress])
{
    await RemoteComponentCatalogLiveChecks.RunAsync(catalogHostAddress);
    return;
}
if (args is ["--component-sources-http-child", var catalogPolicyPath, var catalogTestRoot])
{
    await RemoteComponentCatalogLiveChecks.RunChildAsync(catalogPolicyPath, catalogTestRoot);
    return;
}
if (args.Contains("--component-sources-only"))
{
    await RemoteComponentCatalogChecks.RunAsync();
    return;
}
if (args.Contains("--component-catalog-only"))
{
    await ComponentCatalogChecks.RunAsync();
    return;
}
if (args.Length is 2 or 3 && args[0] == "--download-frp-archive")
{
    var destination = args[1];
    var pin = RelaxKonOS.ManagedRuntimes.ComponentPackages.PinnedArchives.Frp(
        RelaxKonOS.ManagedRuntimes.ComponentPackages.PinnedArchives.LinuxFrp(false));
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
    await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
    var proxy = args.Length == 3 ? RelaxKonOS.ManagedRuntimes.RuntimeDownloadPolicy.Create(args[2], null) : null;
    await new RelaxKonOS.ManagedRuntimes.RuntimePinnedArchiveTransfer().CopyAsync(pin, output, proxy, timeout.Token);
    output.Position = 0;
    var hash = Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(output, timeout.Token));
    if (hash != pin.Sha256) throw new IOException("FRP official archive checksum mismatch.");
    Console.WriteLine($"FRP official HTTPS/CDN transfer verified: {output.Length} bytes; SHA256 {hash}");
    return;
}
if (args.Contains("--path-safety-only"))
{
    PathSafetyChecks.Run();
    return;
}
if (args.Contains("--problem-mapping-only"))
{
    await ProblemMappingChecks.RunAsync();
    return;
}
if (args.Contains("--session-valid-only"))
{
    var sessionValidRoot = Path.Combine(Environment.CurrentDirectory, ".tmp", "relaxkonos-session-valid-" + Guid.NewGuid().ToString("N"));
    try
    {
        await SessionValidChecks.RunAsync(sessionValidRoot);
        await HostElevationWireChecks.RunAsync();
    }
    finally
    {
        var cleanupPath = Path.GetFullPath(sessionValidRoot);
        var testParent = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, ".tmp")) + Path.DirectorySeparatorChar;
        if (!cleanupPath.StartsWith(testParent, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Invalid test cleanup path.");
        if (Directory.Exists(cleanupPath)) Directory.Delete(cleanupPath, recursive: true);
    }
    return;
}
if (args.Contains("--official-component-releases-only"))
{
    await OfficialComponentReleaseChecks.RunAsync(args.Contains("--live"));
    return;
}
if (args.Contains("--windows-component-versions-only"))
{
    ComponentLifecycleChecks.VerifyWindowsObservation();
    return;
}
if (args.Contains("--squid-only"))
{
    await SquidGatewayChecks.RunAsync();
    return;
}
if (args is ["--upload-recovery-reader", var recoveryRun] && Guid.TryParseExact(recoveryRun, "N", out var uploadRun))
{
    await UploadSessionChecks.ResumeInChildAsync(uploadRun);
    return;
}
if (args.Contains("--archives-only"))
{
    var archiveRoot = Path.Combine(Environment.CurrentDirectory, ".tmp", "relaxkonos-archive-tests-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(archiveRoot);
    try { await FileArchiveChecks.RunAsync(archiveRoot); }
    finally { Directory.Delete(archiveRoot, true); }
    return;
}
if (args.Contains("--components-only"))
{
    PackageOwnershipChecks.Run();
    TailscaleInstallerPlanningChecks.Run();
    await ComponentLifecycleChecks.RunAsync();
    await ComponentInstallationChecks.RunAsync();
    return;
}
if (args.Contains("--quiet-settings-only"))
{
    var quietRoot = Path.Combine(Path.GetTempPath(), "relaxkon-quiet-settings-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(quietRoot);
    try { await QuietSettingsVerification.RunAsync(quietRoot); }
    finally { Directory.Delete(quietRoot, recursive: true); }
    return;
}
if (args.Contains("--optimization-only") || args.Contains("--event-benchmark-only"))
{
    var optimizationRoot = Path.Combine(Path.GetTempPath(), "relaxkonos-optimization-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(optimizationRoot);
    try
    {
        if (args.Contains("--event-benchmark-only")) await OptimizationChecks.BenchmarkEventsAsync(optimizationRoot);
        else await OptimizationChecks.RunAsync(optimizationRoot);
    }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(optimizationRoot, recursive: true);
    }
    return;
}
if (args.Contains("--independent-component-services-only"))
{
    var serviceRoot = Path.Combine(Path.GetTempPath(), "relaxkonos-service-scope-" + Guid.NewGuid().ToString("N"));
    IndependentComponentServiceChecks.Run(serviceRoot);
    Console.WriteLine("Independent component scope, protocol, and applied proof checks passed.");
    return;
}
if (args.Contains("--managed-component-cleanup-only"))
{
    var cleanupRoot = Path.Combine(Path.GetTempPath(), "relaxkonos-cleanup-" + Guid.NewGuid().ToString("N"));
    try { await ManagedComponentCleanupChecks.RunAsync(cleanupRoot); }
    finally { if (Directory.Exists(cleanupRoot)) Directory.Delete(cleanupRoot, recursive: true); }
    Console.WriteLine("Managed component cleanup failure/receipt checks passed.");
    return;
}
if (args.Contains("--certificate-renewal-records-only"))
{
    var renewalRoot = Path.Combine(Path.GetTempPath(), "relaxkonos-renewal-tests-" + Guid.NewGuid().ToString("N"));
    await CertificateOperationReplayChecks.RunAsync(renewalRoot);
    Console.WriteLine("Certificate renewal record checks passed.");
    return;
}

if (args is ["--windows-personal-firewall-live"])
{
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    try { await WindowsFirewallChecks.ReadPersonalAsync(); }
    catch (RelaxKonOS.ServerModule.Firewall.Contracts.FirewallRulesUnavailableException error)
    {
        Console.Error.WriteLine($"FAIL WindowsUser installed Helper observation: {error.ProblemCode}");
        Environment.ExitCode = 1;
    }
    return;
}
if (args.Contains("--windows-firewall-only"))
{
    if (OperatingSystem.IsWindows()) await WindowsFirewallChecks.RunAsync();
    return;
}
if (args.Contains("--windows-personal-mode-only"))
{
    WindowsPersonalAuthorizationChecks.Run();
    WindowsPersonalModeChecks.Run();
    return;
}
if (args.Contains("--windows-owner-bootstrap-only"))
{
    WindowsOwnerBootstrapChecks.Run();
    return;
}
if (args.Length == 3 && args[0] is "--installed-windows-terminal" or "--installed-windows-terminal-crash" or "--installed-windows-terminal-helper-crash")
{
    await WindowsInstalledTerminalChecks.RunAsync(args[1], args[2], WindowsInstalledTerminalChecks.ReadPassword(),
        args[0] switch
        {
            "--installed-windows-terminal-crash" => WindowsInstalledTerminalChecks.CrashMode.Core,
            "--installed-windows-terminal-helper-crash" => WindowsInstalledTerminalChecks.CrashMode.Helper,
            _ => WindowsInstalledTerminalChecks.CrashMode.None,
        });
    return;
}
if (args.Contains("--terminal-contract-only"))
{
    TerminalHubContractChecks.Run();
    return;
}
if (args.Contains("--terminal-windows-only"))
{
    TerminalHubContractChecks.Run();
    await TerminalAdministratorAuthorizationChecks.RunAsync();
    await WindowsTerminalChecks.RunAsync();
    return;
}
if (args.Contains("--registry-access-only"))
{
    if (args is ["--registry-access-only", var registryDesktop, var registryArchive])
        await RegistryAccessChecks.RunAsync(registryDesktop, registryArchive);
    else
        await RegistryAccessChecks.RunAsync();
    return;
}
if (args.Contains("--host-data-protection-only"))
{
    var protectionRoot = Path.Combine(Path.GetTempPath(), "relaxkon-protection-" + Guid.NewGuid().ToString("N"));
    try
    {
        await HostDataProtectionChecks.RunAsync(protectionRoot);
        Console.WriteLine("Host Data Protection upgrade checks passed.");
    }
    finally { if (Directory.Exists(protectionRoot)) Directory.Delete(protectionRoot, recursive: true); }
    return;
}
if (args.Contains("--system-proxy-only"))
{
    try { await SystemProxyChecks.RunAsync(); }
    catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }
    return;
}
if (args.Contains("--proxy-tun-boundary-only"))
{
    await ProxyTunBoundaryChecks.RunAsync();
    return;
}
if (args.Contains("--proxy-subscription-boundary-only"))
{
    await ProxyOperationResponsibilityChecks.RunAsync();
    await ProxySubscriptionBoundaryChecks.RunAsync();
    return;
}
if (args is ["--proxy-tun-live-only", var hostNetworkNamespace])
{
    await ProxyTunLiveChecks.RunAsync(hostNetworkNamespace);
    return;
}
if (args is ["--proxy-mihomo-tun-live-only", var mihomoHostNamespace, var mihomoExecutable])
{
    await ProxyTunLiveChecks.RunAsync(mihomoHostNamespace, mihomoExecutable);
    return;
}
if (args is ["--proxy-tun-live-worker", var workerNetworkNamespace, var tunRoot, var controllerPort])
{
    await ProxyTunLiveChecks.RunWorkerAsync(workerNetworkNamespace, tunRoot, int.Parse(controllerPort, System.Globalization.CultureInfo.InvariantCulture));
    return;
}
if (args is ["--proxy-expiry-crash-worker", var proxyExpiryCrashRoot])
{
    await ProxyExpiryLiveChecks.RunCrashWorkerAsync(proxyExpiryCrashRoot);
    return;
}
if (args is ["--proxy-expiry-host-live-only", var isolatedSingBox, var expiryHost])
{
    await ProxyExpiryLiveChecks.RunAsync(isolatedSingBox, expiryHost);
    return;
}
if (args is ["--proxy-expiry-live-only", var singBoxExecutable])
{
    await ProxyExpiryLiveChecks.RunAsync(singBoxExecutable);
    return;
}
if (args is ["--windows-machine-policy-live"] && OperatingSystem.IsWindows())
{
    InboundCheckpointChecks.CheckRegistryReader();
    return;
}
if (args.Contains("--proxy-core-safety-only"))
{
    await ProxyCoreSafetyChecks.RunAsync();
    await ProxyResidencyChecks.RunAsync();
    await ProxyLifecycleScopeChecks.RunAsync();
    return;
}
if (args.Contains("--proxy-controller-only"))
{
    await NetworkProxyTunnelChecks.VerifyMihomoControllerSafetyAsync();
    await NetworkProxyTunnelChecks.VerifyMihomoLiveStreamsAsync();
    Console.WriteLine("Mihomo controller stream and connection checks passed.");
    return;
}
if (args.Contains("--mihomo-runtime-only"))
{
    if (MihomoRuntimeManifest.CurrentRid() != "linux-x64")
        throw new PlatformNotSupportedException("Mihomo runtime checks require Linux x64.");
    var runtimeRoot = Path.Combine(Path.GetTempPath(), "relaxkon-mihomo-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(runtimeRoot);
    try
    {
        var references = new RelaxKonOS.Server.Installations.InstallationFileReferenceStore(new TestHostEnvironment(runtimeRoot),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<RelaxKonOS.Server.Installations.InstallationFileReferenceStore>.Instance);
        var package = Enumerable.Range(0, 81921).Select(index => (byte)(index % 251)).ToArray();
        var reference = await references.StageUploadAsync(RelaxKonOS.Protocol.Installations.InstallationServiceId.Mihomo, "test",
            "fixture.gz", new MemoryStream(package), package.Length, CancellationToken.None);
        TestAssert.Assert(reference.Length == package.Length, "An uploaded package reference omitted buffered bytes.");
        using var source = references.Open(RelaxKonOS.Protocol.Installations.InstallationServiceId.Mihomo, "test", reference.Id);
        using var received = new MemoryStream();
        await source.Stream.CopyToAsync(received);
        TestAssert.Assert(received.ToArray().SequenceEqual(package), "The uploaded package could not be reopened intact.");
    }
    finally { Directory.Delete(runtimeRoot, recursive: true); }
    Console.WriteLine("Mihomo runtime checks passed.");
    return;
}
if (args.Contains("--current-nginx-only"))
{
    var nginxSelectionRoot = Path.Combine(Path.GetTempPath(), "relaxkon-current-nginx-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(nginxSelectionRoot);
    try { await WebServerChecks.VerifyCurrentNginxAsync(nginxSelectionRoot); }
    finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(nginxSelectionRoot, true); }
    return;
}
if (args is ["--nginx-windows-reload-only", var reloadArchive])
{
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    await NginxNativeChecks.WindowsReloadAsync(reloadArchive);
    return;
}
if (args is ["--nginx-ntfs-validation-only", var pinnedNginxArchive])
{
    await NginxNativeChecks.SessionAsync(pinnedNginxArchive);
    return;
}
if (args is ["--host-journal-only"])
{
    NginxNativeChecks.Journal();
    return;
}
if (args is ["--nginx-journal-exit", var journalRun] && Guid.TryParseExact(journalRun, "N", out var journalId))
{
    NginxNativeChecks.InterruptReceipt(journalId);
    return;
}
if (args.Contains("--nginx-native-only"))
{
    NginxNativeChecks.Syntax();
    NginxNativeChecks.StaticPolicy();
    await NginxNativeChecks.ManagedReloadInputsAsync();
    NginxNativeChecks.Journal();
    await NginxNativeChecks.GraphAsync();
    await NginxNativeChecks.ManagementRoutesAsync();
    await NginxNativeChecks.PublicationRecordsAsync();
    await NginxNativeChecks.SitesAsync();
    await NginxNativeChecks.FilesAsync();
    await NginxNativeChecks.LaunchAsync();
    await NginxNativeChecks.ServiceAsync();
    NginxNativeChecks.LinuxMaster();
    await NginxNativeChecks.CertificateAsync();
    await NginxNativeChecks.ObservationAsync();
    await NginxNativeChecks.SessionAsync();
    await NginxNativeChecks.PatchAsync();
    await NginxNativeChecks.ReviewAsync();
    await NginxNativeChecks.RoutesAsync();
    Console.WriteLine("Native Nginx graph, file identity, launch, TLS and scoped observation checks passed.");
    return;
}
if (args is ["--module-background-ownership-only"])
{
    var fixture = Directory.CreateTempSubdirectory("module-ownership-");
    try { await ModuleBackgroundOwnershipChecks.RunAsync(fixture.FullName); }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        fixture.Delete(true);
    }
    return;
}

if (args.Contains("--nginx-management-only"))
{
    var fixture = Directory.CreateTempSubdirectory("management-");
    try
    {
        await NginxNativeChecks.ManagementRoutesAsync();
        await WebServerChecks.VerifyOperationCancellationDrainAsync(Path.Combine(fixture.FullName, "drain"));
        await new NginxManagementChecks().RunAsync(fixture.FullName);
        Console.WriteLine("PASS nginx management routes, cancellation drain, receipt ownership and live authorization");
    }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        fixture.Delete(true);
    }
    return;
}

if (args.Contains("--webserver-only"))
{
    WebServerChecks.VerifyStaticSiteRootValidation();
    WebServerChecks.VerifyUninstallCapabilities();
    await WebServerChecks.VerifyNginxPackageScopeAsync();
    WebServerChecks.VerifySiteConcurrency();
    await WebServerChecks.VerifyWebServerProviderRoutingAsync();
    var webRoot = Path.Combine(Path.GetTempPath(), "relaxkon-webserver-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(webRoot);
    try
    {
        await WebServerChecks.VerifyDeploymentAndNginxSnapshotsAsync(webRoot);
        await WebServerChecks.VerifyOperationIdempotencyAsync(webRoot);
    }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(webRoot, recursive: true);
    }
    Console.WriteLine("Web-server checks passed.");
    return;
}
if (args.Contains("--host-operation-authorization-only"))
{
    HostOperationAuthorizationChecks.Run();
    HostFileRoutingChecks.Run();
    await HostElevationWireChecks.RunAsync();
    return;
}
if (args.Contains("--host-settings-only"))
{
    var settingsRoot = Path.Combine(Path.GetTempPath(), "relaxkon-host-settings-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(settingsRoot);
    try
    {
        await HostNetworkChecks.RunAsync();
        await SettingsOperationVerification.RunAsync(settingsRoot);
        await SettingsIdentityVerification.RunAsync(settingsRoot);
        await HostSettingsWireChecks.RunAsync(settingsRoot);
    }
    catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }
    finally { Directory.Delete(settingsRoot, recursive: true); }
    return;
}
if (args.Contains("--process-termination-worker"))
{
    Console.WriteLine("READY");
    await Task.Delay(Timeout.Infinite);
    return;
}
if (args.Contains("--installed-personal-processes-only"))
{
    var configArgument = Array.IndexOf(args, "--host-config");
    if (configArgument < 0 || configArgument + 1 >= args.Length) throw new ArgumentException("--host-config is required");
    await ProcessTerminationChecks.VerifyInstalledSnapshotsAsync(args[configArgument + 1]);
    return;
}
if (args.Contains("--process-termination-only"))
{
    await ProcessPrivilegedIconBudgetChecks.RunAsync();
    await ProcessRequestResidencyChecks.RunAsync();
    await ProcessIconResidencyChecks.RunAsync();
    await ProcessIconWorkChecks.RunAsync();
    ProcessDesktopIndexChecks.Run();
    ProcessIconInputChecks.Run();
    await ProcessIconCacheChecks.RunAsync();
    await ProcessTerminationChecks.RunAsync();
    return;
}
if (args is ["--task-manager-package-http", var taskManagerDesktop, var taskManagerArchive])
{
    var taskManagerRoot = Directory.CreateTempSubdirectory("relaxkonos-task-manager-");
    try { await PerformanceHttpResidencyChecks.RunDesktopAsync(taskManagerRoot.FullName, taskManagerDesktop, taskManagerArchive); }
    finally { taskManagerRoot.Delete(recursive: true); }
    return;
}
if (args is ["--performance-handoff-only"])
{
    await PerformanceHttpResidencyChecks.VerifyHandoffAsync();
    return;
}
if (args.Contains("--performance-only"))
{
    await ProcessPrivilegedIconBudgetChecks.RunAsync();
    await PerformanceHttpResidencyChecks.RunAsync();
    await PerformanceHubBudgetChecks.RunAsync();
    await PerformanceHubConnectionChecks.RunAsync();
    await PerformanceBroadcastResidencyChecks.RunAsync();
    await PerformanceResidencyChecks.RunAsync();
    await ProcessRequestResidencyChecks.RunAsync();
    await ProcessIconResidencyChecks.RunAsync();
    await ProcessIconWorkChecks.RunAsync();
    ProcessDesktopIndexChecks.Run();
    ProcessIconInputChecks.Run();
    await ProcessIconCacheChecks.RunAsync();
    await ServerCoreChecks.VerifyPerformanceSamplerAsync();
    Console.WriteLine("Performance sampler checks passed.");
    return;
}
if (args is ["--catalog-handoff-crash", var crashRoot, var crashPhase]
    && crashPhase is "child" or "recover" or "recover-missing")
{
    await CatalogComposeCrashChecks.RunAsync(crashRoot, crashPhase);
    return;
}
if (args is ["--catalog-fixtures-only", var fixtureCatalog])
{
    CatalogUpdateChecks.VerifyGeneratedFixtures(fixtureCatalog);
    return;
}
if (args is ["--export-retained-deployment", var retainedFixture])
{
    await CatalogUpdateChecks.RunAsync(retainedFixture);
    return;
}
if (args.Contains("--catalog-update-only") || args is ["--catalog-removal-live"])
{
    try { await CatalogUpdateChecks.RunAsync(liveRemoval: args is ["--catalog-removal-live"]); }
    catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }
    return;
}
if (args.Contains("--deployment-definition-only"))
{
    try
    {
        if (args is ["--deployment-definition-only", var deploymentDesktop, var deploymentArchive])
            await DeploymentDefinitionChecks.RunAsync(deploymentDesktop, deploymentArchive);
        else
            await DeploymentDefinitionChecks.RunAsync();
    }
    catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }
    return;
}
if (args is ["--guardian-monitor-live"])
{
    await EventAlertChecks.VerifyMonitorAsync();
    return;
}
if (args is ["--guardian-agent-live", var guardianExecutable, .. var guardianDesktopArgs])
{
    await GuardianReadChecks.RunAgentAsync(guardianExecutable, guardianDesktopArgs);
    return;
}
if (args.Contains("--guardian-read-only"))
{
    await GuardianAccessChecks.RunAsync();
    await GuardianReadChecks.RunAsync();
    return;
}
if (args.Contains("--media-leases-only"))
{
    await FileCapabilityChecks.RunAsync();
    await MediaLeaseChecks.RunAsync();
    await MediaLeaseChecks.CheckHttpAsync();
    return;
}
if (args is ["--installed-editor-loopback", var editorPackages])
{
    await EditorHttpChecks.RunAsync(Path.GetFullPath(editorPackages));
    return;
}
if (args.Contains("--text-editor-only"))
{
    await TextEditorChecks.RunAsync();
    await EditorHttpChecks.RunAsync();
    return;
}
if (args.Length == 3 && args[0] == "--user-execution-copy-worker")
{
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Copy(args[1], args[2], overwrite: true);
    return;
}
if (args.Length == 5 && args[0] == "--installed-windows-user-execution")
{
    await ServerCoreChecks.VerifyInstalledWindowsUserExecutionAsync(args[1],
        new UserExecutionIdentity(HostPlatformKind.Windows, args[2], args[3], args[4]));
    Console.WriteLine("Installed Windows user-execution check passed.");
    return;
}

if (args.Contains("--webserver-sites-only"))
{
    WebServerChecks.VerifyStaticSiteRootValidation();
    WebServerChecks.VerifyUninstallCapabilities();
    await WebServerChecks.VerifyNginxPackageScopeAsync();
    WebServerChecks.VerifySiteConcurrency();
    Console.WriteLine("Web site concurrency and contract checks passed.");
    return;
}
if (args.Contains("--certificate-binding-only"))
{
    var bindingRoot = Path.Combine(Path.GetTempPath(), $"relaxkonos-certificate-binding-{Guid.NewGuid():N}");
    Directory.CreateDirectory(bindingRoot);
    try { await CertificateBindingChecks.RunAsync(bindingRoot); }
    finally { Directory.Delete(bindingRoot, recursive: true); }
    Console.WriteLine("Certificate binding, live facts, and deployment replay checks passed.");
    return;
}
if (args.Contains("--certificate-replay-only"))
{
    var replayRoot = Path.Combine(Path.GetTempPath(), $"relaxkonos-certificate-replay-{Guid.NewGuid():N}");
    Directory.CreateDirectory(replayRoot);
    try { await CertificateOperationReplayChecks.RunAsync(replayRoot); }
    finally { Directory.Delete(replayRoot, recursive: true); }
    Console.WriteLine("Certificate creation replay checks passed.");
    return;
}
if (args.Contains("--frpc-state-only"))
{
    await FrpcAppliedStateChecks.RunAsync();
    NetworkProxyTunnelChecks.VerifyTunnelProtocolContract();
    NetworkProxyTunnelChecks.VerifyFrpTomlSafety();
    Console.WriteLine("FRP applied-state, protocol, and TOML safety checks passed.");
    return;
}
if (args.Contains("--file-read-elevation-only"))
{
    FileReadElevationChecks.Run(Path.Combine(Path.GetTempPath(), "relaxkon-read-" + Guid.NewGuid().ToString("N")));
    Console.WriteLine("Folder read elevation checks passed.");
    return;
}
if (args.Contains("--file-download-only"))
{
    var downloadRoot = Path.Combine(Path.GetTempPath(), $"relaxkonos-file-download-{Guid.NewGuid():N}");
    Directory.CreateDirectory(downloadRoot);
    try { await FileDownloadChecks.RunAsync(downloadRoot); }
    finally { Directory.Delete(downloadRoot, recursive: true); }
    Console.WriteLine("Large file download, range, cancellation, and chunk-bound checks passed.");
    return;
}
Batteries_V2.Init();
if (args is ["--terminal-alert-fixture", var terminalFixture])
{
    TerminalOperationAlertChecks.Seed(terminalFixture);
    return;
}
if (args is ["--docker-alert-observer", var observerId] && Guid.TryParseExact(observerId, "N", out var alertInstance))
{
    await DockerAlertHandoffChecks.ObserveAsync(alertInstance);
    return;
}
if (args is ["--alert-expiry-only"])
{
    var expiryRoot = Directory.CreateTempSubdirectory("rk-alert-expiry-");
    try { await AlertSuppressionExpiryChecks.RunAsync(expiryRoot.FullName, waitForTick: true); }
    finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); expiryRoot.Delete(true); }
    return;
}
if (args.Contains("--event-alerts-only"))
{
    var eventRoot = Path.Combine(Path.GetTempPath(), $"relaxkonos-event-alerts-{Guid.NewGuid():N}");
    Directory.CreateDirectory(eventRoot);
    try
    {
        await AlertSuppressionExpiryChecks.RunAsync(eventRoot);
        await EventAlertChecks.VerifyAppendProjectionAndRecoveryAsync(eventRoot);
        await DockerAlertHandoffChecks.VerifyAsync(eventRoot);
        if (args is ["--event-alerts-only", var runner, var archive, "--phone"])
            await EventAlertChecks.VerifyReadEndpointsAsync(eventRoot, runner, archive, phone: true);
        else if (args is ["--event-alerts-only", var desktopRunner, var alertArchive])
            await EventAlertChecks.VerifyReadEndpointsAsync(eventRoot, desktopRunner, alertArchive);
        else
            await EventAlertChecks.VerifyReadEndpointsAsync(eventRoot);
    }
    finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(eventRoot, recursive: true); }
    Console.WriteLine("Event projection, recovery, and authenticated alert HTTP read checks passed.");
    return;
}
if (OperatingSystem.IsWindows() && args is ["--database-containers-live", var pgName, var mysqlName])
{
    await DatabaseHttpChecks.LiveContainersAsync(pgName, mysqlName);
    return;
}
if (args is ["--docker-bindings-live", var bindingContainer, var bindingPort])
{
    await DockerObservationChecks.CheckBindingsAsync(bindingContainer, int.Parse(bindingPort));
    return;
}
if (args is ["--reviewed-compose-live", var projectToken, var originalMember, var binary, var digest])
{
    await ReviewedComposeLiveChecks.RunAsync(Guid.ParseExact(projectToken, "N"), originalMember, binary, digest);
    return;
}
if (args is ["--docker-inventory-live", var liveRenderer, var rendererDigest])
{
    await DockerObservationChecks.LiveAsync(liveRenderer, rendererDigest);
    return;
}
if (args is ["--isolated-publish-worker", var publishProject, var publishBinary, var publishPin])
{
    await IsolatedComposeRendererChecks.PublishAsync(publishProject, publishBinary, publishPin);
    return;
}
if (OperatingSystem.IsWindows() && args is ["--windows-compose-stage-worker", var stageRoot, var stageBinary])
{
    await WindowsComposeInputChecks.StageWorkerAsync(stageRoot, stageBinary);
    return;
}
if (OperatingSystem.IsWindows() && args is ["--windows-compose-read-worker", var pipeName])
{
    await WindowsComposeInputChecks.ReadWorkerAsync(pipeName);
    return;
}
if (args is ["--docker-isolated-render-only", var composeBinary])
{
    await IsolatedComposeRendererChecks.RunAsync(composeBinary);
    return;
}
if (args is ["--engine-write-worker", var engineWriter])
{
    await LocalEngineWriteChecks.WorkerAsync(engineWriter);
    return;
}
if (args is ["--engine-write-process-only"])
{
    await LocalEngineWriteChecks.CrossProcessAsync();
    return;
}
if (args is ["--docker-observation-only"])
{
    await LocalEngineWriteChecks.RunAsync();
    await LocalEngineWriteChecks.CrossProcessAsync();
    await DockerObservationChecks.RunAsync();
    return;
}
if (args.Contains("--docker-resources-only"))
{
    await DockerResourceChecks.RunAsync();
    return;
}
if (args.Contains("--docker-control-only"))
{
    await DockerChecks.VerifyDockerEngineControlAsync(Path.GetTempPath());
    await DockerMirrorChecks.RunAsync();
    return;
}
if (args is ["--docker-proxy-only"])
{
    var proxyTestRoot = Directory.CreateTempSubdirectory("rk-docker-proxy-");
    try { await DockerChecks.VerifyDockerProxyAsync(proxyTestRoot.FullName); }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        proxyTestRoot.Delete(recursive: true);
    }
    return;
}
if (args is ["--file-services-live", var smbHelper, var smbDesktop, var smbPackage])
{
    await FileServicesLiveChecks.RunAsync(smbHelper, smbDesktop, smbPackage);
    return;
}
if (args is ["--file-services-live-pipe", var smbHelperConfig, var smbPipeDesktop, var smbPipePackage])
{
    await FileServicesLiveChecks.RunPipeAsync(smbHelperConfig, smbPipeDesktop, smbPipePackage);
    return;
}
if (args is ["--file-services-live-socket", var smbSocket, var smbSocketDesktop, var smbSocketPackage, var smbShare])
{
    await FileServicesLiveChecks.RunSocketAsync(smbSocket, smbSocketDesktop, smbSocketPackage, smbShare);
    return;
}
if (args is ["--file-services-live-socket-manager", var managerSocket, var managerDesktop, var managerPackage, var managerShare])
{
    await FileServicesLiveChecks.RunSocketAsync(managerSocket, managerDesktop, managerPackage, managerShare, manage: true);
    return;
}
if (args.Contains("--file-services-only"))
{
    ServerCoreChecks.VerifySmbProtocolAndElevationContract();
    await FileServiceChecks.RunAsync();
    return;
}
if (args.Contains("--firewall-read-only"))
{
    await FirewallReadChecks.RunAsync();
    return;
}
if (args is ["--proxy-observation-lease-only"])
{
    await ProxyObservationLeaseChecks.RunAsync();
    return;
}
if (args.Contains("--proxy-settings-boundary-only"))
{
    await ProxySettingsBoundaryChecks.RunAsync();
    await SystemProxyChecks.RunAsync();
    return;
}
if (args.Contains("--managed-outbound-proxy-only"))
{
    var proxyRoot = Path.Combine(Path.GetTempPath(), $"relaxkonos-managed-outbound-{Guid.NewGuid():N}");
    Directory.CreateDirectory(proxyRoot);
    try { await ManagedOutboundProxyChecks.RunAsync(proxyRoot); }
    finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(proxyRoot, recursive: true); }
    return;
}
if (args is ["--guardian-recovery-review", var agentPath, .. var addresses])
{
    await GuardianDeviceRecoveryChecks.RunAsync(agentPath, addresses);
    return;
}
if (args is ["--subscription-picker-review"])
{
    await SubscriptionRecoveryChecks.RunPickerAsync();
    return;
}
if (args is ["--subscription-device-review", var reviewServer, var reviewDevice])
{
    await SubscriptionRecoveryChecks.RunDeviceAsync(reviewServer, reviewDevice);
    return;
}
if (args is ["--send-subscription", var feedHost, var feedSubject])
{
    await SubscriptionRecoveryChecks.SendAsync(Guid.Parse(feedHost), Guid.Parse(feedSubject));
    return;
}
if (args is ["--send-bookmarks", var transferHost, var transferSubject])
{
    var source = Directory.CreateTempSubdirectory("rk-transfer-");
    try { await OptimizationChecks.VerifyBrowserHttpAsync(source.FullName, Guid.Parse(transferHost), Guid.Parse(transferSubject)); }
    finally { source.Delete(recursive: true); }
    return;
}
if (args is ["--mysql-cluster-only"])
{
    MySqlClusterChecks.Run();
    return;
}
if (args is ["--postgresql-transfer-only"])
{
    PostgreSqlTransferChecks.Run();
    return;
}
if (args is ["--browser-desktop-sync", var browserPeer])
{
    await BrowserDesktopSyncChecks.RunAsync(browserPeer);
    return;
}
if (args is ["--business-transfer-only"])
{
    await BusinessTransferChecks.RunAsync();
    await SubscriptionRecoveryChecks.RunAsync(crossHost: true);
    return;
}
if (args is ["--subscription-recovery-only"])
{
    await SubscriptionRecoveryChecks.RunAsync();
    return;
}
if (args is ["--purge-ledger-cli-only"])
{
    await HostStorageChecks.VerifyPurgeCliAsync();
    Console.WriteLine("PASS isolated purge CLI, certificate scans, deployment handoff and web receipts.");
    return;
}
if (args.Contains("--host-storage-only"))
{
    var storageRoot = Path.Combine(Path.GetTempPath(), $"relaxkonos-host-storage-{Guid.NewGuid():N}");
    Directory.CreateDirectory(storageRoot);
    try
    {
        await HostStorageChecks.VerifyHostGlobalMigrationAsync(storageRoot);
        await HostStorageChecks.VerifyProxyHostProfileRepositoryAsync(storageRoot);
        await HostStorageChecks.VerifyProxySubscriptionRepositoryAsync(storageRoot);
    }
    finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(storageRoot, recursive: true); }
    Console.WriteLine("Host storage migrations, profile repository and subscription receipts passed.");
    return;
}
if (args.Contains("--proxy-configuration-only"))
{
    var proxyRoot = Path.Combine(Path.GetTempPath(), $"relaxkonos-proxy-configuration-{Guid.NewGuid():N}");
    Directory.CreateDirectory(proxyRoot);
    try { await ProxyConfigurationChecks.VerifyProxyConfigurationTransactionAsync(proxyRoot); }
    finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(proxyRoot, recursive: true); }
    Console.WriteLine("Proxy configuration activation and rollback checks passed.");
    return;
}
if (args.Contains("--configuration-values-only"))
{
    var valuesRoot = Path.Combine(Path.GetTempPath(), $"relaxkonos-values-{Guid.NewGuid():N}");
    Directory.CreateDirectory(valuesRoot);
    try
    {
        NetworkProxyTunnelChecks.VerifyTunnelProtocolContract();
        await NetworkProxyTunnelChecks.VerifyTunnelSecretLifecycleAsync(valuesRoot);
        await ManagedFrpsChecks.VerifyConfigurationValuesAsync(valuesRoot);
    }
    finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(valuesRoot, recursive: true); }
    Console.WriteLine("FRP saved credential reads, refresh, reopening, retention and encrypted persistence checks passed.");
    return;
}
if (args.Contains("--frps-only"))
{
    var frpsRoot = Path.Combine(Path.GetTempPath(), $"relaxkonos-frps-{Guid.NewGuid():N}");
    Directory.CreateDirectory(frpsRoot);
    try { await ManagedFrpsChecks.RunAsync(frpsRoot); }
    catch (Exception exception) { Console.Error.WriteLine(exception); Environment.ExitCode = 1; }
    finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(frpsRoot, recursive: true); }
    Console.WriteLine("Managed frps revision, secret, process, and audit checks passed.");
    return;
}
if (args.Contains("--frpc-lifecycle-only"))
{
    var frpRoot = Path.Combine(Path.GetTempPath(), $"relaxkonos-frpc-{Guid.NewGuid():N}");
    Directory.CreateDirectory(frpRoot);
    try
    {
        await FrpcAppliedStateChecks.RunAsync();
        await FrpcAccessChecks.RunAsync(frpRoot);
        await FrpcPublicationChecks.RunAsync(frpRoot);
        await FrpcPublicationTransactionChecks.RunAsync(frpRoot);
        if (OperatingSystem.IsWindows()) IndependentComponentServiceChecks.RunWindowsHost(frpRoot);
        await NetworkProxyTunnelChecks.VerifyFrpRuntimeInstallAndRollbackAsync(frpRoot);
        await NetworkProxyTunnelChecks.VerifyTunnelSecretLifecycleAsync(frpRoot);
    }
    finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(frpRoot, recursive: true); }
    Console.WriteLine("FRP fixture runtime, applied revision, and secret lifecycle checks passed.");
    return;
}


if (args.Contains("--git-conflicts-only"))
{
    var gitRoot = Path.Combine(Path.GetTempPath(), $"relaxkonos-git-checks-{Guid.NewGuid():N}");
    Directory.CreateDirectory(gitRoot);
    try
    {
        await GitConflictChecks.RunAsync(gitRoot);
        await GitPushPreviewChecks.RunAsync(gitRoot, "git-push-preview.sqlite");
    }
    catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in Directory.EnumerateFiles(gitRoot, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
        Directory.Delete(gitRoot, recursive: true);
    }
    return;
}

if (args.Contains("--push-preview-only"))
{
    var previewRoot = Path.Combine(Path.GetTempPath(), $"relaxkonos-git-push-preview-{Guid.NewGuid():N}");
    Directory.CreateDirectory(previewRoot);
    try { await GitPushPreviewChecks.RunAsync(previewRoot, "git-push-preview.sqlite"); }
    catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in Directory.EnumerateFiles(previewRoot, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
        Directory.Delete(previewRoot, recursive: true);
    }
    return;
}

var root = Path.Combine(Path.GetTempPath(), $"relaxkonos-server-tests-{Guid.NewGuid():N}");
Directory.CreateDirectory(root);
try
{
    var fileOperationsOnly = args.Contains("--file-operations-only", StringComparer.Ordinal);
    if (fileOperationsOnly)
    {
        await FileOperationChecks.RunAsync(root);
        await FileArchiveChecks.RunAsync(root);
        return;
    }
    if (args.Contains("--deployment-progress-only"))
    {
        ApplicationDeploymentDiagnosticsVerification.Run(root);
        await ApplicationDeploymentProgressVerification.RunAsync(root);
        return;
    }
    if (args.Contains("--alias-only")) { await AliasLoginVerification.RunAsync(root); return; }
    if (args.Contains("--windows-privileges-only")) { await WindowsPrivilegeChecks.RunAsync(root); return; }
    if (args.Contains("--thumbnails-only")) { ImageThumbnailChecks.Run(root); Console.WriteLine("Thumbnail checks passed."); return; }
    // The focused settings suite must run before unrelated certificate/host checks.
    if (args.Contains("--settings-only", StringComparer.Ordinal))
    {
        await SettingsSystemVerification.RunAsync(root);
        return;
    }
    if (args.Contains("--stack-operations-only")) { await DockerChecks.VerifyStackOperationsAsync(root); return; }
    // The only check that needs a Docker host. It is never part of the default sequence: a suite that
    // silently depends on a local Engine fails for reasons that are not about this repository.
    if (args.Contains("--stack-live-only")) { await DockerChecks.VerifyStackOperationsLiveAsync(root); return; }
    if (args.Contains("--uploads-only")) { await UploadSessionChecks.RunAsync(root); Console.WriteLine("File upload session checks passed."); return; }
    if (args.Contains("--user-execution-only"))
    {
        ServerCoreChecks.VerifyUserExecutionContextContract();
        ServerCoreChecks.VerifyUserExecutionEligibility();
        ServerCoreChecks.VerifyXdgUserDirectoryResolution(root);
        await ServerCoreChecks.VerifyUserExecutionTransportLifecycleAsync(root);
        ServerCoreChecks.VerifyLinuxUserFileOperationCommit(root);
        ServerCoreChecks.VerifyLinuxUserStagingOperations(root);
        await ServerCoreChecks.VerifyUserExecutionFailsClosedAsync();
        await ServerCoreChecks.VerifyUserExecutionBackendSelectionAsync();
        await FileDownloadChecks.RunAsync(root);
        await ServerCoreChecks.VerifyWindowsUserExecutionTransportAsync();
        Console.WriteLine("User-execution contract checks passed.");
        return;
    }
    if (args.Contains("--proxy-tun-only"))
    {
        await ProxyTunBoundaryChecks.RunAsync();
        await ProxyConfigurationChecks.VerifyProxyConfigurationTransactionAsync(root);
        await ProxyConfigurationChecks.VerifyProxyTunSafetyAsync(root);
        await ProxyConfigurationChecks.VerifyMihomoTunActivationPreservationAsync(root);
        await NetworkProxyTunnelChecks.VerifyMihomoControllerSafetyAsync();
        await NetworkProxyTunnelChecks.VerifyMihomoLiveStreamsAsync();
        await NetworkProxyTunnelChecks.VerifyMihomoProxyGroupOrderingAsync(root);
        await NetworkProxyTunnelChecks.VerifyProxyDiagnosticLogsAsync(root);
        Console.WriteLine("Proxy TUN activation checks passed.");
        return;
    }
    await FirewallBoundaryChecks.RunAsync();
    await TailscaleBoundaryChecks.RunAsync();
    await ResidentModuleCatalogChecks.RunAsync();
    await ModuleBackgroundOwnershipChecks.RunAsync(Path.Combine(root, "module-background-ownership"));
    await TerminalStreamFramesChecks.RunAsync();
    await TerminalResidencyChecks.RunAsync();
    // TestHostEnvironment 会在构造时对 contentRoot 立刻建立 PhysicalFileProvider，目录不存在就直接抛
    // DirectoryNotFoundException，因此这两个子目录必须先建出来（专用开关的分支各自建过，完整套件路径此前漏了）。
    var certificateReplayRoot = Path.Combine(root, "certificate-replay");
    var certificateBindingRoot = Path.Combine(root, "certificate-binding");
    Directory.CreateDirectory(certificateReplayRoot);
    Directory.CreateDirectory(certificateBindingRoot);
    await CertificateOperationReplayChecks.RunAsync(certificateReplayRoot);
    await CertificateBindingChecks.RunAsync(certificateBindingRoot);
    await FrpcAppliedStateChecks.RunAsync();
    ObservabilityChecks.VerifyProtocolAndSanitization();
    await BackupRecoveryKeyProviderChecks.RunAsync(root);
    await EventAlertChecks.VerifyAppendProjectionAndRecoveryAsync(root);
    if (args.Contains("--proxy-geodata-only"))
    {
        await ProxyConfigurationChecks.VerifyProxyConfigurationTransactionAsync(root);
        await NetworkProxyTunnelChecks.VerifyProxyDiagnosticLogsAsync(root);
        Console.WriteLine("Proxy GEO data and configuration checks passed.");
        return;
    }
    if (args.Contains("--helper-allowlist-only")) { await DeveloperUserSidAllowListVerification.RunAsync(); return; }
if (args.Contains("--privileged-helper-socket-only")) { await PrivilegedHelperSocketChecks.RunAsync(); return; }
    if (args.Contains("--host-os-only")) { HostOperatingSystemChecks.Run(); return; }
    // This verifies the in-memory authorization decision only. Keep it ahead of the Alias HTTP
    // suite so a routing regression can run in constrained environments where opening a loopback
    // listener is deliberately disallowed.
    if (args.Contains("--host-file-routing-only")) { HostFileRoutingChecks.Run(); return; }
    // Static contract checks first: they need no loopback listener, so a Hub rename regression is
    // reported even in environments where the alias HTTP suite cannot run.
    TerminalHubContractChecks.Run();
    await AliasLoginVerification.RunAsync(root);
    await SettingsSystemVerification.RunAsync(root);
    await FileOperationChecks.RunAsync(root);
    await FileArchiveChecks.RunAsync(root);
    await ServerCoreChecks.VerifyPrivilegedOperationProtocolAsync();
    await PrivilegedHelperSocketChecks.RunAsync();
    await WindowsPrivilegeChecks.RunAsync(root);
    await DeveloperUserSidAllowListVerification.RunAsync();
    ServerCoreChecks.VerifyLinuxSystemAuthenticationProvider();
    ServerCoreChecks.VerifySmbProtocolAndElevationContract();
    await FileServiceChecks.RunAsync();
    ImageThumbnailChecks.Run(root);
    await UploadSessionChecks.RunAsync(root);
    HostFileRoutingChecks.Run();
    HostOperationAuthorizationChecks.Run();
    await CertificateChecks.VerifyCertificateStoreAndSniAsync(root);
    CertificateChecks.VerifyCertificateApiRoutes();
    await HostStorageChecks.VerifyRenewalRetryAsync(root);
    await HostStorageChecks.VerifyHostGlobalMigrationAsync(root);
    await HostStorageChecks.VerifyProxyHostProfileRepositoryAsync(root);
    await HostStorageChecks.VerifyProxySubscriptionRepositoryAsync(root);
    DockerChecks.VerifyComposeSubsetValidation();
    await DockerChecks.VerifyDockerProxyAsync(root);
    await DockerChecks.VerifyDockerEngineControlAsync(root);
    await DockerChecks.VerifyStackOperationsAsync(root);
    await ProxyConfigurationChecks.VerifyProxyConfigurationTransactionAsync(root);
    await SquidGatewayChecks.RunAsync();
    await ProxyTunBoundaryChecks.RunAsync();
    await ProxyConfigurationChecks.VerifyProxyTunSafetyAsync(root);
    await ProxySubscriptionBoundaryChecks.RunAsync();
    await ProxyOperationResponsibilityChecks.RunAsync();
    await ProxyCoreSafetyChecks.RunAsync();
    await ProxyResidencyChecks.RunAsync();
    await ProxyLifecycleScopeChecks.RunAsync();
    await ProxyConfigurationChecks.VerifyMihomoTunActivationPreservationAsync(root);
    await ProxyConfigurationChecks.VerifyHostNetworkSafetyDiscoveryAsync();
    WebServerChecks.VerifyStaticSiteRootValidation();
    WebServerChecks.VerifySiteConcurrency();
    await WebServerChecks.VerifyDeploymentAndNginxSnapshotsAsync(root);
    await WebServerChecks.VerifyWebServerProviderRoutingAsync();
    await WebServerChecks.VerifyOperationIdempotencyAsync(root);
    ApplicationDeploymentDiagnosticsVerification.Run(root);
    await ApplicationDeploymentProgressVerification.RunAsync(root);
    NetworkProxyTunnelChecks.VerifyTunnelProtocolContract();
    NetworkProxyTunnelChecks.VerifyProxyProtocolContract();
    await HostDataProtectionChecks.RunAsync(Path.Combine(root, "host-data-protection"));
    await ProxySettingsBoundaryChecks.RunAsync();
    await SystemProxyChecks.RunAsync();
    await NetworkProxyTunnelChecks.VerifyMihomoControllerSafetyAsync();
    await NetworkProxyTunnelChecks.VerifyMihomoLiveStreamsAsync();
    await NetworkProxyTunnelChecks.VerifyMihomoProxyGroupOrderingAsync(root);
    await NetworkProxyTunnelChecks.VerifyProxyDiagnosticLogsAsync(root);
    await NetworkProxyTunnelChecks.VerifyLinuxMihomoRuntimeLinkActivationAsync(root);
    NetworkProxyTunnelChecks.VerifyFrpTomlSafety();
    await ManagedFrpsChecks.RunAsync(Path.Combine(root, "managed-frps"));
await NetworkProxyTunnelChecks.VerifyFrpRuntimeInstallAndRollbackAsync(root);
    await NetworkProxyTunnelChecks.VerifyTunnelSecretLifecycleAsync(root);
    ServerCoreChecks.VerifyWorkspacePreferencesJsonContract();
    ServerCoreChecks.VerifyThemePaletteContract();
    HostOperatingSystemChecks.Run();
    await ServerCoreChecks.VerifyTrackedWorkspaceWallpaperUpdateAsync(root);
    await ServerCoreChecks.VerifyRegistryRuntimeCacheAsync(root);
    await ProcessPrivilegedIconBudgetChecks.RunAsync();
    await PerformanceHttpResidencyChecks.RunAsync();
    await PerformanceHubBudgetChecks.RunAsync();
    await PerformanceHubConnectionChecks.RunAsync();
    await PerformanceBroadcastResidencyChecks.RunAsync();
    await PerformanceResidencyChecks.RunAsync();
    await ProcessRequestResidencyChecks.RunAsync();
    await ProcessIconResidencyChecks.RunAsync();
    await ProcessIconWorkChecks.RunAsync();
    ProcessDesktopIndexChecks.Run();
    ProcessIconInputChecks.Run();
    await ProcessIconCacheChecks.RunAsync();
    await ServerCoreChecks.VerifyPerformanceSamplerAsync();
    ServerCoreChecks.VerifyFileElevationSessionScope(root);
    FileReadElevationChecks.Run(root);
    ServerCoreChecks.VerifyUserExecutionContextContract();
    ServerCoreChecks.VerifyUserExecutionEligibility();
    ServerCoreChecks.VerifyXdgUserDirectoryResolution(root);
    await ServerCoreChecks.VerifyUserExecutionTransportLifecycleAsync(root);
    ServerCoreChecks.VerifyLinuxUserFileOperationCommit(root);
    ServerCoreChecks.VerifyLinuxUserStagingOperations(root);
    await ServerCoreChecks.VerifyUserExecutionFailsClosedAsync();
    await ServerCoreChecks.VerifyUserExecutionBackendSelectionAsync();
    await FileDownloadChecks.RunAsync(root);
    await ServerCoreChecks.VerifyWindowsUserExecutionTransportAsync();
    ServerCoreChecks.VerifyHostElevationCapabilityScope(root);
    ServerCoreChecks.VerifyAppPermissionEvaluator();
    Console.WriteLine("RelaxKonOS.Server backend verification passed.");
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    if (Directory.Exists(root))
    {
        if (args.Contains("--git-conflicts-only"))
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(root, recursive: true);
    }
}
