using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Server.FileServices;

public static partial class FileServiceChecks
{
    public static async Task RunAsync()
    {
        await SmbReadChecks.RunAsync();
        await SharePreviewHttpChecks.RunAsync();
        await CheckConditionalApplyAsync();
        var reads = new FakeProvider();
        await ShareReadSessionChecks.RunAsync(reads, callback => reads.OnObserve = callback);
        var replayTransport = new ReplayCheckingSmbTransport();
        var wireAdapter = new WindowsSmbPlatformAdapter(new PrivilegedSmbOperations(replayTransport));
        var publicOperation = Guid.NewGuid();
        var shareStep = await wireAdapter.ApplyShareAsync(new("共享", "共享", @"E:\Test", null, false, true, true, [], true), null, publicOperation, CancellationToken.None);
        Check(shareStep.Operation.Succeeded && replayTransport.RequestIds.SetEquals([publicOperation]),
            "Share creation sends a single Helper operation");
        replayTransport.WrongOperation = true;
        Check(!(await wireAdapter.ApplyShareAsync(new("team", "team", @"E:\Test", null, false, true, false, [], true),
            null, Guid.NewGuid(), default)).Operation.Succeeded, "A receipt from another operation authorized ownership");
        var directory = Directory.CreateTempSubdirectory("smb-validation-");
        try
        {
            var request = new UpsertFileShareRequest("第一个文件夹共享", directory.FullName, "SMB share", false, true, false, []);
            Check(SmbValidators.ValidateShare(request, OperatingSystem.IsWindows()) is null, "Existing directory outside former share root and Chinese name accepted");
            Check(SmbValidators.ValidateShare(request with { GuestAllowed = true }, OperatingSystem.IsWindows()) is null, "Guest read-only access does not force authenticated users read-only");
            Check(SmbValidators.ValidateShare(request with { GuestAllowed = true, ReadOnly = true }, OperatingSystem.IsWindows()) is null, "Read-only guest accepted");
            Check(SmbValidators.ValidateShare(request with { Path = Path.Combine(directory.FullName, "missing") }, OperatingSystem.IsWindows()) is not null, "Missing directory rejected");
            if (OperatingSystem.IsWindows())
                Check(SmbValidators.ValidateShare(request with { Path = Path.GetPathRoot(directory.FullName)! }, true) is null, "Drive root accepted");
        }
        finally { directory.Delete(); }
        var mixed = new RelaxKonOS.Protocol.Privileged.SmbManagedShareRequest("test", "中文共享", "/tmp", null, false, true, true,
            [new("alice", "ReadWrite"), new("bob", "Read")]);
        var config = RelaxKonOS.PrivilegedHelper.SambaShareConfiguration.Serialize([mixed, mixed with { Id = "second", Name = "另一个共享" }]);
        Check(config.Contains("read only = yes") && config.Contains("write list = alice") && config.Contains("guest ok = yes"), "Samba guest defaults read-only while alice can write");
        var parsed = RelaxKonOS.PrivilegedHelper.SambaShareConfiguration.Parse(config.Split('\n'), _ => true);
        Check(parsed.Count == 2 && !parsed[0].ReadOnly && parsed[0].GuestAllowed && parsed[0].Permissions.Any(p => p.Principal == "alice" && p.Access == FileShareAccess.ReadWrite), "Multiple Samba shares round-trip guest mode and authenticated write permissions");
        var allReadOnly = RelaxKonOS.PrivilegedHelper.SambaShareConfiguration.Serialize([mixed with { ReadOnly = true }]);
        Check(allReadOnly.Contains("write list = \n") && !allReadOnly.Contains("write list = alice"), "Samba global read-only has no write-list override");
        const string marker = "# RelaxKonOS SMB managed include - do not edit";
        const string include = "include = /etc/samba/relaxkonos.conf";
        var legacyMain = "[global]\n" + marker + "\n" + include + "\nworkgroup = WORKGROUP\n\n[printers]\npath = /var/tmp\n";
        var integrated = "[global]\nworkgroup = WORKGROUP\n" + marker + "\n" + include + "\n[printers]\npath = /var/tmp\n";
        Check(RelaxKonOS.PrivilegedHelper.SambaMainConfiguration.HasManagedInclude(integrated, marker, include)
            && !RelaxKonOS.PrivilegedHelper.SambaMainConfiguration.HasManagedInclude(legacyMain, marker, include)
            && !RelaxKonOS.PrivilegedHelper.SambaMainConfiguration.HasManagedInclude("[global]\n", marker, include)
            && !RelaxKonOS.PrivilegedHelper.SambaMainConfiguration.HasManagedInclude(integrated + marker, marker, include),
            "Ordinary share changes require an existing unambiguous include and never repair the main file.");
        var service = new SambaServiceEntry("/etc/samba/smb.conf", 42, "instance", "smbd");
        var staging = Guid.NewGuid();
        var baseline = "# /etc/samba/relaxkonos.conf\r\n" + integrated.Replace("[printers]", "[external]");
        var tree = RelaxKonOS.PrivilegedHelper.SambaMainConfiguration.Inspect(service,
            Encoding.UTF8.GetBytes(baseline), Encoding.UTF8.GetBytes(config));
        var view = SambaCandidateTree.ValidationView(tree, staging, default)!;
        var isolated = SambaCandidateTree.ValidationDirectory(staging);
        Check(Encoding.UTF8.GetString(view[isolated + "/0000.conf"].Bytes.Span) ==
                baseline.Replace(include, "include = " + isolated + "/0001.conf") &&
            Encoding.UTF8.GetString(view[isolated + "/0001.conf"].Bytes.Span) == config &&
            SambaCandidateTree.ValidationView(tree, Guid.Empty, default) == null,
            "Only the active include value changed in the validation entry.");
        foreach (var (entry, body) in new[] {
            (service with { Configuration = "/etc/samba/other.conf" }, config),
            (service, config + "[EXTERNAL]\npath=/other\n"),
            (service, config + "include=/etc/samba/other.conf\n"),
            (service, config + "copy=other\n"),
            (service, config + "[homes]\npath=/fixture\n")
        })
        {
            try
            {
                RelaxKonOS.PrivilegedHelper.SambaMainConfiguration.Inspect(entry, Encoding.UTF8.GetBytes(baseline),
                    Encoding.UTF8.GetBytes(body));
                throw new InvalidOperationException("Unsafe Samba candidate accepted");
            }
            catch (InvalidDataException) { }
        }
        Check(RelaxKonOS.PrivilegedHelper.SambaCredentialCommand.SetPassword("nanami").SequenceEqual(["-a", "-s", "nanami"]),
            "Setting a Samba password creates and enables the missing Samba account");
        var enabledUsers = RelaxKonOS.PrivilegedHelper.SambaUserStatus.ParseEnabledUsers("""
            Unix username:        enabled-user
            Account Flags:        [U          ]

            Unix username:        disabled-user
            Account Flags:        [DU         ]
            """);
        Check(enabledUsers.SetEquals(["enabled-user"]),
            "Disabled Samba accounts must not be reported as enabled merely because pdbedit lists them");
        Check(RelaxKonOS.PrivilegedHelper.LinuxDistributionSupport.IsSambaSupported("ID=ubuntu\nVERSION_ID=24.04\n"),
            "Ubuntu 24.04 is accepted for Samba management");
        Check(RelaxKonOS.PrivilegedHelper.LinuxDistributionSupport.IsSambaSupported("ID=ubuntu\nVERSION_ID=26.04\n"),
            "Ubuntu 26.04 is accepted for Samba management");
        Check(!RelaxKonOS.PrivilegedHelper.LinuxDistributionSupport.IsSambaSupported("ID=ubuntu\nVERSION_ID=20.04\n"),
            "Unsupported Ubuntu releases remain rejected for Samba management");
        foreach (var system in RelaxKonOS.Protocol.ServerCenter.ServerHostPlatformSupport.SupportedLinuxSystems)
        {
            var parts = system.Split('-', 2);
            Check(RelaxKonOS.PrivilegedHelper.LinuxDistributionSupport.IsSambaSupported($"ID=\"{parts[0]}\"\nVERSION_ID=\"{parts[1]}\"\n"),
                $"{system} accepted for Samba management with quoted os-release values");
        }
        Check(!RelaxKonOS.PrivilegedHelper.LinuxDistributionSupport.IsSambaSupported("ID=linuxmint\nVERSION_ID=23\nID_LIKE=ubuntu\n"),
            "Unknown Mint versions remain rejected despite ID_LIKE");
        Check(RelaxKonOS.PrivilegedHelper.LinuxDistributionSupport.ResolveDockerRepository("debian", "13") == ("debian", "trixie"),
            "Debian 13 Docker uses Debian Trixie repository");
        foreach (var version in new[] { "21", "21.1", "21.2", "21.3" })
            Check(RelaxKonOS.PrivilegedHelper.LinuxDistributionSupport.ResolveDockerRepository("linuxmint", version) == ("ubuntu", "jammy"),
                $"Mint {version} Docker uses Ubuntu Jammy repository");
        foreach (var version in new[] { "22", "22.1", "22.2", "22.3" })
            Check(RelaxKonOS.PrivilegedHelper.LinuxDistributionSupport.ResolveDockerRepository("linuxmint", version) == ("ubuntu", "noble"),
                $"Mint {version} Docker uses Ubuntu Noble repository");
        Check(RelaxKonOS.PrivilegedHelper.LinuxDistributionSupport.ResolveDockerRepository("linuxmint", "23") is null
            && RelaxKonOS.PrivilegedHelper.LinuxDistributionSupport.ResolveDockerRepository("linuxmint", "7") is null,
            "Unknown Mint and LMDE cannot select a Docker repository");
        if (OperatingSystem.IsWindows()) CheckWindowsGuestAcl();
        Check(RelaxKonOS.PrivilegedHelper.WindowsFeatureInstallationState.Evaluate(0, false) is null,
            "Windows installation in progress must keep polling");
        Check(RelaxKonOS.PrivilegedHelper.WindowsFeatureInstallationState.Evaluate(1, false) is { Success: true },
            "Windows completed installation succeeds");
        Check(RelaxKonOS.PrivilegedHelper.WindowsFeatureInstallationState.Evaluate(1, true) is { ProblemCode: RelaxKonOS.Protocol.Privileged.PrivilegedProblemCode.RestartRequired },
            "Windows completed installation preserves restart requirement");
        foreach (var state in new byte[] { 2, 255 })
            Check(RelaxKonOS.PrivilegedHelper.WindowsFeatureInstallationState.Evaluate(state, false) is { Success: false, ProblemCode: RelaxKonOS.Protocol.Privileged.PrivilegedProblemCode.InternalError },
                "Windows failed or unknown installation state never succeeds");
        var provider = new FakeProvider();
        var manager = new FileServiceManager(new FileServiceProviderResolver([provider]));
        var full = provider.Capabilities;
        var draft = new UpsertFileShareRequest("fixture", "fixture", null, false, true, false, []);
        provider.Capabilities = full with { ShareCreationSupported = false };
        Check(!(await manager.CreateShareAsync(draft, default)).Succeeded &&
            (await manager.UpdateShareAsync("fixture", draft, default)).Succeeded, "Creation is independent of permission changes");
        provider.Capabilities = full with { SharePermissionChangeSupported = false, ShareRemovalSupported = false };
        Check((await manager.CreateShareAsync(draft, default)).Succeeded &&
            !(await manager.UpdateShareAsync("fixture", draft, default)).Succeeded, "Creation does not grant permission changes");
        provider.Capabilities = full with { ServiceControlSupported = false, SambaCredentialsSupported = false };
        Check(!(await manager.LifecycleAsync(SmbLifecycleAction.Restart, default)).Succeeded && provider.LifecycleCalls == 0 &&
            !(await manager.SetUserEnabledAsync("fixture", true, default)).Succeeded &&
            !(await manager.SetUserPasswordAsync("fixture", "fixture", default)).Succeeded, "Unavailable actions never reach the provider");
        provider.Capabilities = full;
        var status = await manager.GetStatusAsync(CancellationToken.None);
        Check(status.Protocol == FileServiceProtocol.Smb && status.State == FileServiceRuntimeState.Running, "SMB resolver selects the applicable provider");
        var connection = manager.GetConnectionInfo();
        Check(connection.Port == 445 && connection.WindowsUncPrefix.StartsWith("\\\\", StringComparison.Ordinal) && connection.SmbUriPrefix.StartsWith("smb://", StringComparison.Ordinal), "Connection information exposes only SMB host/port prefixes");
        var unsupported = new FileServiceManager(new FileServiceProviderResolver([]));
        var unsupportedStatus = await unsupported.GetStatusAsync(CancellationToken.None);
        Check(unsupportedStatus.State == FileServiceRuntimeState.Unsupported && unsupportedStatus.HealthProblemCode == FileServiceProblemCodes.UnsupportedPlatform, "Missing provider fails closed as unsupported platform");
        var unavailableLinux = new LinuxSambaFileServiceProvider(new FakeLinuxPlatform(new(FileServiceProtocol.Smb, FileServiceRuntimeState.Unavailable, null, false, false, FileServiceProblemCodes.DetectionFailed)));
        var unavailableLinuxCapabilities = await unavailableLinux.GetCapabilitiesAsync(CancellationToken.None);
        Check(unavailableLinuxCapabilities is { Supported: true, InstallSupported: true, SambaCredentialsSupported: true },
            "A failed Linux probe retains the explicit Samba install capability");
        var unsupportedLinux = new LinuxSambaFileServiceProvider(new FakeLinuxPlatform(new(FileServiceProtocol.Smb, FileServiceRuntimeState.Unsupported, null, false, false, FileServiceProblemCodes.UnsupportedPlatform)));
        Check(!(await unsupportedLinux.GetCapabilitiesAsync(CancellationToken.None)).Supported,
            "An unsupported Linux platform still withholds Samba capabilities");
        var result = await manager.LifecycleAsync(SmbLifecycleAction.Restart, CancellationToken.None);
        Check(result.Succeeded && provider.LifecycleCalls == 1, "Manager dispatches lifecycle through provider abstraction");
        await Task.WhenAll(
            manager.LifecycleAsync(SmbLifecycleAction.Start, CancellationToken.None),
            manager.LifecycleAsync(SmbLifecycleAction.Restart, CancellationToken.None));
        Check(provider.MaximumConcurrentLifecycleCalls == 1, "Manager serializes concurrent SMB mutations");
        var windows = new FakeWindowsPlatform(); var windowsLedger = new FakeWindowsLedger();
        var windowsProvider = new WindowsSmbFileServiceProvider(windows, windowsLedger);
        var lifecycle = await windowsProvider.LifecycleAsync(SmbLifecycleAction.Start, Guid.NewGuid(), CancellationToken.None);
        Check(lifecycle.Succeeded && await windowsLedger.GetServerSecurityAsync(CancellationToken.None) is null,
            "Windows lifecycle leaves global policy ownership untouched");
        // Share fingerprint lifecycle: the ledger must hold the digest, and that same digest is what
        // drift comparison and the Helper's expected-snapshot check consume.
        var sharePlatform = new FakeWindowsPlatform(); var shareLedger = new FakeWindowsLedger();
        var shareProvider = new WindowsSmbFileServiceProvider(sharePlatform, shareLedger);
        var shareDirectory = Directory.CreateTempSubdirectory("smb-ledger-");
        try
        {
            var createRequest = new UpsertFileShareRequest("台账共享", shareDirectory.FullName, null, false, true, false, [new("S-1-5-32-544", FileShareAccess.Read)]);
            sharePlatform.Complete = false;
            var partialRefused = false;
            try { await shareProvider.CreateShareAsync(createRequest, Guid.NewGuid(), default); }
            catch (FileServiceReadException) { partialRefused = true; }
            Check(partialRefused && sharePlatform.Shares.Count == 0, "Incomplete Windows inventory cannot authorize creation");
            sharePlatform.Complete = true;
            var unconfirmedPlatform = new FakeWindowsPlatform { ChangeAfterWrite = true };
            var unconfirmedLedger = new FakeWindowsLedger();
            var unconfirmed = new WindowsSmbFileServiceProvider(unconfirmedPlatform, unconfirmedLedger);
            var creationId = Guid.NewGuid();
            var failedCreation = await unconfirmed.CreateShareAsync(createRequest, creationId, default);
            var pendingCreation = await unconfirmedLedger.GetAsync(createRequest.Name, default);
            Check(!failedCreation.Succeeded && failedCreation.ProblemCode == FileServiceProblemCodes.ReconciliationRequired &&
                pendingCreation is { HasCreationReceipt: false, ReconciliationRequired: true } &&
                pendingCreation.PendingOperation == creationId &&
                (await unconfirmed.ObserveSharesAsync(default)).Items.Single() is
                    { Ownership: ShareOwnershipEvidence.Pending, Resource.Value.Managed: false },
                "Changed creation readback was silently adopted");
            unconfirmedPlatform.Shares.Clear();
            Check(!(await unconfirmed.CreateShareAsync(createRequest, Guid.NewGuid(), default)).Succeeded &&
                unconfirmedPlatform.Shares.Count == 0, "Missing native row released an unconfirmed creation");
            var created = await shareProvider.CreateShareAsync(createRequest, Guid.NewGuid(), CancellationToken.None);
            var fingerprint = await shareLedger.GetAsync(createRequest.Name, CancellationToken.None);
            Check(created.Succeeded && fingerprint is not null && fingerprint.SnapshotHash.Length == 64 && !fingerprint.SnapshotHash.Contains('\n'),
                "Ownership ledger records the SHA-256 share fingerprint instead of the raw snapshot text");
            Check(fingerprint!.CreationOperation == created.OperationId && fingerprint.CreationSnapshot == fingerprint.SnapshotHash,
                "Creation receipt was not bound to the initial snapshot");
            await shareLedger.UpsertAsync(fingerprint with { CreationOperation = null, CreationSnapshot = null }, default);
            var historical = (await shareProvider.ObserveSharesAsync(default)).Items.Single();
            Check(historical is { Ownership: ShareOwnershipEvidence.Unknown, Resource.Value.Managed: false } &&
                !(await shareProvider.UpdateShareAsync(createRequest.Name, createRequest, Guid.NewGuid(), default)).Succeeded,
                "A historical digest without a receipt authorized a write");
            await shareLedger.UpsertAsync(fingerprint, default);
            var listed = await shareProvider.ObserveSharesAsync(CancellationToken.None);
            Check(listed.Items.Count == 1 && listed.Items[0].Resource.Value is { Managed: true, Drifted: false },
                "A freshly created Windows share is owned and never reported as drifted");
            sharePlatform.Lossless = false;
            var readOnly = (await shareProvider.ObserveSharesAsync(default)).Items.Single();
            Check(readOnly.Ownership == ShareOwnershipEvidence.Recorded && !readOnly.Resource.Value.Drifted &&
                readOnly.Resource.Actions.Single(a => a.Action == "edit") is
                    { Availability: ActionAvailability.Denied, ReasonCode: "permissions_not_representable" } &&
                !(await shareProvider.UpdateShareAsync(createRequest.Name, createRequest, Guid.NewGuid(), default)).Succeeded &&
                await shareLedger.GetAsync(createRequest.Name, default) == fingerprint,
                "A lossy projection must stay observable without reserving a permission write");
            sharePlatform.Lossless = true;
            var restricted = RelaxKonOS.Server.Endpoints.FileServiceEndpoints.RestrictShareActions(listed, false);
            Check(restricted.Items.Single().Resource.Actions.All(a => a.Availability == ActionAvailability.Denied)
                && listed.Items.Single().Resource.Actions.Single(a => a.Action == "edit").Availability == ActionAvailability.RequiresConfirmation
                && listed.Items.Single().Resource.Actions.Single(a => a.Action == "remove") is
                    { Availability: ActionAvailability.Denied, ReasonCode: "creation_continuity_unverified" },
                "Read-only policy exposed share management actions or mutated the source observation");
            Check(sharePlatform.Shares.Count == 1 && await shareLedger.GetAsync(createRequest.Name, default) == fingerprint,
                "A matching snapshot alone authorized removal without identity continuity");
            sharePlatform.Complete = false;
            var partial = await shareProvider.ObserveSharesAsync(default);
            Check(partial.Summary.Outcome == ObservationOutcome.Partial && partial.Items.Count == 1 &&
                partial.Items[0].Resource.Actions.All(a => a.Availability == ActionAvailability.Unknown),
                "Partial enumeration did not preserve read-only rows");
            sharePlatform.Complete = true;
            shareLedger.Offline = true;
            var offline = await shareProvider.ObserveSharesAsync(default);
            var json = JsonSerializer.Serialize(offline, RelaxKonOsJsonOptions.Default);
            var decoded = JsonSerializer.Deserialize<Observation<FileShareItem>>(json, RelaxKonOsJsonOptions.Default)!;
            Check(decoded.Summary.Outcome == ObservationOutcome.Partial &&
                decoded.Items.Single() is { Ownership: ShareOwnershipEvidence.Unknown, Resource.Value.Managed: false } &&
                !json.Contains("private ledger error"), "Ledger failure hid native shares or granted management");
            shareLedger.Offline = false;
            foreach (var storage in new[] { "sqlite", "memory" })
            {
                var missingDb = Path.Combine(shareDirectory.FullName, "missing;ownership.db");
                var ledgerConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:Provider"] = storage, ["Storage:DatabasePath"] = missingDb
                }).Build();
                var durable = new WindowsSmbOwnershipLedger(ledgerConfig, new TestHostEnvironment(shareDirectory.FullName));
                var observer = new WindowsSmbFileServiceProvider(sharePlatform, durable);
                var nativeOnly = await observer.ObserveSharesAsync(default);
                Check(nativeOnly.Summary.Outcome == ObservationOutcome.Partial &&
                    nativeOnly.Items.Single().Ownership == ShareOwnershipEvidence.Unknown &&
                    nativeOnly.Items.Single().Resource.Actions.All(action => action.Availability == ActionAvailability.Unknown) &&
                    !Directory.EnumerateFiles(shareDirectory.FullName).Any(),
                    "Missing ownership storage created a database or authorized a Windows share");
                try
                {
                    await observer.CreateShareAsync(createRequest with { Name = "another" }, Guid.NewGuid(), default);
                    throw new Exception("Missing durable storage accepted share creation.");
                }
                catch (FileServiceReadException) { }
                Check(sharePlatform.Shares.Count == 1 && !File.Exists(missingDb),
                    "Share creation reached native dispatch or initialized missing storage");
                try
                {
                    await observer.ObserveSharesAsync(new CancellationToken(true));
                    throw new Exception("Cancelled ownership read became a partial inventory.");
                }
                catch (OperationCanceledException) { }
            }
            foreach (var changed in new[] { createRequest with { Name = "renamed" },
                createRequest with { Path = shareDirectory.CreateSubdirectory("other").FullName } })
            {
                var moveResult = await shareProvider.UpdateShareAsync(createRequest.Name, changed, Guid.NewGuid(), default);
                Check(!moveResult.Succeeded && moveResult.ProblemCode == FileServiceProblemCodes.ConfigurationInvalid &&
                    sharePlatform.Shares.Single().Path == createRequest.Path, "Windows update cannot move or rename a share");
            }
            foreach (var hash in new[] { null, new string('B', 64) })
            {
                sharePlatform.DescriptorHash = hash;
                var observed = (await shareProvider.ObserveSharesAsync(default)).Items.Single().Resource;
                Check(observed.Value.Drifted && observed.Actions.Single(a => a.Action == "remove").Availability
                        is ActionAvailability.Unknown or ActionAvailability.Denied,
                    "Unreadable or changed descriptor cannot authorize removal");
            }
            sharePlatform.DescriptorHash = new string('A', 64);
            await shareLedger.UpsertAsync(fingerprint! with { ReconciliationRequired = true }, default);
            Check(!(await shareProvider.UpdateShareAsync(createRequest.Name, createRequest, Guid.NewGuid(), default)).Succeeded,
                "Pending ownership reconciliation blocks matching snapshots");
            await shareLedger.UpsertAsync(fingerprint!, default);
            sharePlatform.ChangeAfterWrite = true;
            var racedId = Guid.NewGuid();
            var mixedRemark = await shareProvider.UpdateShareAsync(createRequest.Name,
                createRequest with { Description = "own", GuestAllowed = true }, Guid.NewGuid(), default);
            Check(!mixedRemark.Succeeded && mixedRemark.ProblemCode == FileServiceProblemCodes.ConfigurationInvalid &&
                await shareLedger.GetAsync(createRequest.Name, default) == fingerprint && sharePlatform.Shares[0].Description == null,
                "A mixed remark and permission update bypassed review");
            var raced = await shareProvider.UpdateShareAsync(createRequest.Name, createRequest with { GuestAllowed = true }, racedId, default);
            Check(!raced.Succeeded && raced.ProblemCode == FileServiceProblemCodes.ReconciliationRequired &&
                await shareLedger.GetAsync(createRequest.Name, default) == (fingerprint! with { ReconciliationRequired = true, PendingOperation = racedId }) &&
                (await shareProvider.ObserveSharesAsync(default)).Items.Single().Resource.Value.Drifted,
                "A concurrent remark edit was adopted as an owned snapshot");
            await shareLedger.UpsertAsync(fingerprint!, default);
            sharePlatform.ChangeAfterWrite = false;
            sharePlatform.Shares[0] = sharePlatform.Shares[0] with { Description = null, GuestAllowed = createRequest.GuestAllowed };
            var updated = await shareProvider.UpdateShareAsync(createRequest.Name, createRequest with { GuestAllowed = true }, Guid.NewGuid(), CancellationToken.None);
            Check(updated.Succeeded, "An untouched Windows share updates without a false reconciliation refusal");
            sharePlatform.Shares[0] = sharePlatform.Shares[0] with { ReadOnly = true };
            var drifted = (await shareProvider.ObserveSharesAsync(CancellationToken.None)).Items[0].Resource.Value;
            var refused = await shareProvider.UpdateShareAsync(createRequest.Name, createRequest, Guid.NewGuid(), CancellationToken.None);
            Check(drifted.Drifted && !refused.Succeeded && refused.ProblemCode == FileServiceProblemCodes.ReconciliationRequired,
                "An externally modified Windows share is still detected as drifted and refuses overwrite");
        }
        finally { shareDirectory.Delete(recursive: true); }
        // Host-side share failures must not be reported as an invalid configuration: the Helper has
        // already validated the payload before it touches the Windows API.
        Check(LinuxSambaPlatformAdapter.Problem(new(false, 1, Error: "Windows SMB share health check failed", ProblemCode: RelaxKonOS.Protocol.Privileged.PrivilegedProblemCode.InternalError))
                == FileServiceProblemCodes.WindowsApiUnavailable,
            "A failed Windows share mutation reports an unavailable API instead of an invalid configuration");
        Check(LinuxSambaPlatformAdapter.Problem(new(false, 1, Error: "Windows SMB share changed externally", ProblemCode: RelaxKonOS.Protocol.Privileged.PrivilegedProblemCode.Conflict))
                == FileServiceProblemCodes.ReconciliationRequired,
            "An externally changed Windows share still reports configuration drift");
        Check(LinuxSambaPlatformAdapter.Problem(new(false, 1, Error: "invalid Windows SMB share request", ProblemCode: RelaxKonOS.Protocol.Privileged.PrivilegedProblemCode.InvalidRequest))
                == FileServiceProblemCodes.ConfigurationInvalid,
            "A rejected Windows share payload still reports an invalid configuration");
        Check(LinuxSambaPlatformAdapter.Problem(new(false, 1, Error: "Samba configuration invalid", ProblemCode: RelaxKonOS.Protocol.Privileged.PrivilegedProblemCode.InternalError))
                == FileServiceProblemCodes.ConfigurationInvalid,
            "Non-Windows Helper failures keep their existing classification");
        Check(LinuxSambaPlatformAdapter.CredentialResult(Guid.NewGuid(), new(false, 1, Error: "Samba credential update failed", ProblemCode: RelaxKonOS.Protocol.Privileged.PrivilegedProblemCode.InternalError)).ProblemCode
                == FileServiceProblemCodes.CredentialUpdateFailed,
            "Samba credential failures are never reported as invalid share configurations");
        var failedProbe = LinuxSambaPlatformAdapter.DetectionFailure(new(false, 1, Error: "helper operation failed", ProblemCode: RelaxKonOS.Protocol.Privileged.PrivilegedProblemCode.InternalError));
        Check(failedProbe.State == FileServiceRuntimeState.Unavailable && failedProbe.HealthProblemCode == FileServiceProblemCodes.DetectionFailed,
            "A failed Samba probe reports an unknown state instead of an invalid share configuration");
        var unsupportedProbe = LinuxSambaPlatformAdapter.DetectionFailure(new(false, 64, Error: "Linux distribution is unsupported", ProblemCode: RelaxKonOS.Protocol.Privileged.PrivilegedProblemCode.UnsupportedOperation));
        Check(unsupportedProbe.State == FileServiceRuntimeState.Unsupported && unsupportedProbe.HealthProblemCode == FileServiceProblemCodes.UnsupportedPlatform,
            "An explicitly unsupported Samba platform remains unsupported");
        var timedOutInstall = await new LinuxSambaPlatformAdapter(new TimedOutSmbOperations()).InstallAsync(Guid.NewGuid(), CancellationToken.None);
        Check(!timedOutInstall.Succeeded && timedOutInstall.ProblemCode == FileServiceProblemCodes.InstallationFailed,
            "A timed-out Samba installation returns an installation failure instead of a configuration error");
    }
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void CheckWindowsGuestAcl()
    {
        var bytes = RelaxKonOS.PrivilegedHelper.WindowsSmbShareSecurity.CreateDescriptor(
            [new("S-1-5-32-544", "ReadWrite"), new("S-1-1-0", "ReadWrite")], false, true);
        var acl = new System.Security.AccessControl.RawSecurityDescriptor(bytes, 0).DiscretionaryAcl!;
        var entries = acl.Cast<System.Security.AccessControl.CommonAce>().ToArray();
        Check(entries.Any(x => x.SecurityIdentifier.Value == "S-1-5-32-544" && x.AceQualifier == System.Security.AccessControl.AceQualifier.AccessAllowed && (x.AccessMask & 2) != 0), "Windows administrators retain write access with guest enabled");
        foreach (var sid in new[] { "S-1-5-7", "S-1-5-32-546" })
        {
            var deny = entries.Single(x => x.SecurityIdentifier.Value == sid && x.AceQualifier == System.Security.AccessControl.AceQualifier.AccessDenied);
            Check((deny.AccessMask & 0x000D0156) == 0x000D0156 && (deny.AccessMask & 0x00120089) == 0, "Windows guest denies writes without denying reads even with Everyone write");
        }
        var readOnly = new System.Security.AccessControl.RawSecurityDescriptor(RelaxKonOS.PrivilegedHelper.WindowsSmbShareSecurity.CreateDescriptor([new("S-1-5-32-544", "ReadWrite")], true, false), 0);
        Check(readOnly.DiscretionaryAcl!.Cast<System.Security.AccessControl.CommonAce>().All(x => (x.AccessMask & 2) == 0), "Global read-only also applies to administrators");
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS FILE SERVICES: " + message);
    }
    private sealed class TimedOutSmbOperations : IPrivilegedSmbOperations
    {
        private static Task<RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult> TimedOut() => Task.FromResult(
            new RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult(false, 124, Error: "privileged helper timed out", ProblemCode: RelaxKonOS.Protocol.Privileged.PrivilegedProblemCode.TimedOut));
        public Task<RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult> DetectAsync(Guid operationId, CancellationToken ct) => TimedOut();
        public Task<RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult> InstallAsync(Guid operationId, CancellationToken ct) => TimedOut();
        public Task<RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult> ServiceAsync(RelaxKonOS.Protocol.Privileged.SmbServiceAction action, Guid operationId, CancellationToken ct) => TimedOut();
        public Task<RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult> ReadManagedConfigurationAsync(Guid operationId, CancellationToken ct) => TimedOut();
        public Task<RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult> ObserveWindowsSharesAsync(Guid operationId, CancellationToken ct) => TimedOut();
        public Task<PrivilegedOperationResult> ApplyWindowsPermissionsAsync(SmbWindowsPermissionWrite write, Guid operationId, CancellationToken ct) => TimedOut();
        internal Func<SmbWindowsPermissionsQuery, SmbWindowsPermissionsEvidence>? Permissions;
        public Task<PrivilegedOperationResult> PreviewWindowsPermissionsAsync(SmbWindowsPermissionsQuery query, Guid operationId, CancellationToken ct) =>
            Permissions == null ? TimedOut() : Task.FromResult(new PrivilegedOperationResult(true,
                OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(Permissions(query)))));
        internal Func<SmbWindowsRemarkQuery, SmbWindowsRemarkEvidence>? Remark;
        public Task<PrivilegedOperationResult> PreviewWindowsRemarkAsync(SmbWindowsRemarkQuery query, Guid operationId, CancellationToken ct) =>
            Remark == null ? TimedOut() : Task.FromResult(new PrivilegedOperationResult(true,
                OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(Remark(query)))));
        public Task<PrivilegedOperationResult> PreviewLinuxPatchAsync(SmbLinuxPatchQuery query, Guid operationId, CancellationToken ct) => TimedOut();
        public Task<RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult> ObserveLinuxSharesAsync(Guid operationId, CancellationToken ct) => TimedOut();
        public Task<RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult> ReadUsersAsync(Guid operationId, CancellationToken ct) => TimedOut();
        public Task<RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult> ChangeLinuxShareAsync(RelaxKonOS.Protocol.Privileged.SmbLinuxShareChange change, Guid operationId, CancellationToken ct) => TimedOut();
        public Task<RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult> ApplyWindowsShareAsync(RelaxKonOS.Protocol.Privileged.SmbManagedShareRequest share, string? snapshot, Guid operationId, CancellationToken ct) => TimedOut();
        public Task<RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult> SetUserEnabledAsync(string username, bool enabled, Guid operationId, CancellationToken ct) => TimedOut();
        public Task<RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult> SetUserPasswordAsync(string username, string password, Guid operationId, CancellationToken ct) => TimedOut();
    }
    private sealed class FakeProvider : IFileServiceProvider
    {
        public int LifecycleCalls { get; private set; }
        public int MaximumConcurrentLifecycleCalls { get; private set; }
        private int _activeLifecycleCalls;
        public FileServiceProtocol Protocol => FileServiceProtocol.Smb;
        public bool IsApplicable => true;
        public Task<FileServiceStatusDto> GetStatusAsync(CancellationToken ct) => Task.FromResult(new FileServiceStatusDto(FileServiceProtocol.Smb, FileServiceRuntimeState.Running, "fake", true, true));
        public FileServiceCapabilitiesDto Capabilities { get; set; } = new(true, true, true, false, true, true, true, true, true, true, true, null);
        public Task<FileServiceCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct) => Task.FromResult(Capabilities);
        public Task<FileServiceOperationResultDto> InstallAsync(Guid id, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(id, true));
        public async Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, Guid id, CancellationToken ct)
        {
            LifecycleCalls++;
            var active = Interlocked.Increment(ref _activeLifecycleCalls);
            MaximumConcurrentLifecycleCalls = Math.Max(MaximumConcurrentLifecycleCalls, active);
            try { await Task.Delay(10, ct); return new(id, true); }
            finally { Interlocked.Decrement(ref _activeLifecycleCalls); }
        }
        internal Action? OnObserve;
        internal Func<FileShareItem>? Observed;
        public Task<Observation<FileShareItem>> ObserveSharesAsync(CancellationToken ct)
        {
            OnObserve?.Invoke();
            var item = Observed?.Invoke() ?? ShareObservations.Item("fixture", new("Team", "Team", "/data", null, true, true, false, [], false),
                ShareOwnershipEvidence.NoRecord, "revision", true, true) with { ShareAcl = new(ShareAclKind.Present, true, true) };
            return Task.FromResult(new Observation<FileShareItem>(ObservationSummary.Create(DateTimeOffset.UtcNow,
                [new("fixture", ObservationSourceStatus.Succeeded, [])]), [item]));
        }
        public Task<FileServiceOperationResultDto> CreateShareAsync(UpsertFileShareRequest request, Guid id, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(id, true));
        public Task<FileServiceOperationResultDto> UpdateShareAsync(string id, UpsertFileShareRequest request, Guid operationId, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(operationId, true));
        public Task<IReadOnlyList<FileServiceUserDto>> ListUsersAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<FileServiceUserDto>>([]);
        public Task<FileServiceOperationResultDto> SetUserEnabledAsync(string username, bool enabled, Guid id, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(id, true));
        public Task<FileServiceOperationResultDto> SetUserPasswordAsync(string username, string password, Guid id, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(id, true));
    }
    private sealed class FakeWindowsPlatform : IWindowsSmbPlatformAdapter
    {
        public List<FileShareDto> Shares { get; } = [];
        public Task<FileServiceStatusDto> DetectAsync(CancellationToken ct) => Task.FromResult(new FileServiceStatusDto(FileServiceProtocol.Smb, FileServiceRuntimeState.Running, "fake", true, true));
        public Task<FileServiceOperationResultDto> InstallAsync(Guid id, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(id, true));
        public Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, Guid id, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(id, true));
        public bool Complete { get; set; } = true;
        public string? DescriptorHash = new string('A', 64);
        public bool ChangeAfterWrite;
        public bool Lossless = true;
        private SmbWindowsItem Describe(FileShareDto x) => new(x,
            DescriptorHash == null ? SmbDaclState.Unreadable : SmbDaclState.Present,
            DescriptorHash, false, false, uint.MaxValue, 0, DescriptorHash != null && Lossless);
        public Task<SmbWindowsInventory> ObserveSharesAsync(CancellationToken ct) =>
            Task.FromResult(new SmbWindowsInventory(Complete, Shares.Select(Describe).ToArray()));
        public Task<WindowsShareWrite> ApplyShareAsync(FileShareDto share, string? snapshot, Guid id, CancellationToken ct)
        {
            var digest = Describe(share).Fingerprint();
            Shares.RemoveAll(item => item.Id == share.Id);
            Shares.Add(share with { Managed = true, Description = ChangeAfterWrite ? "external" : share.Description });
            return Task.FromResult(new WindowsShareWrite(new(id, true), digest));
        }

    }
    private sealed class FakeLinuxPlatform(FileServiceStatusDto status) : ISambaPlatformAdapter
    {
        public Task<FileServiceStatusDto> DetectAsync(CancellationToken ct) => Task.FromResult(status);
        public Task<FileServiceOperationResultDto> InstallAsync(Guid id, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(id, true));
        public Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, Guid id, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(id, true));
        public Task<Observation<FileShareItem>> ObserveSharesAsync(CancellationToken ct) => Task.FromResult(ShareObservations.Missing("fixture"));
        public Task<IReadOnlyList<FileShareDto>> ReadManagedSharesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<FileShareDto>>([]);
        public Task<IReadOnlyList<FileServiceUserDto>> ReadUsersAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<FileServiceUserDto>>([]);
        public Task<FileServiceOperationResultDto> ChangeManagedShareAsync(RelaxKonOS.Protocol.Privileged.SmbLinuxChangeKind kind, string id, FileShareDto? replacement, Guid operationId, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(operationId, true));
        public Task<FileServiceOperationResultDto> SetUserAsync(string username, bool enabled, string? password, Guid id, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(id, true));
    }
    private sealed class ReplayCheckingSmbTransport : RelaxKonOS.Server.Privileged.IPrivilegedOperationTransport
    {
        public HashSet<Guid> RequestIds { get; } = [];
        public bool WrongOperation;
        public bool WrongProof;
        public PermissionOutcome PermissionResult = PermissionOutcome.Committed;
        public Task<RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult> ExecuteAsync(RelaxKonOS.Protocol.Privileged.PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
        {
            if (!RequestIds.Add(request.OperationId!.Value))
                return Task.FromResult(new RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult(false, ProblemCode: RelaxKonOS.Protocol.Privileged.PrivilegedProblemCode.Conflict));
            if (request.Operation == PrivilegedOperationKind.SmbApplyWindowsPermissions)
            {
                var write = request.SmbWindowsPermissionWrite!;
                Check(!cancellationToken.CanBeCanceled && write.IsValid() && request.SmbShare == null,
                    "Permission dispatch mixed a full replacement or retained cancellation.");
                var receipt = new SmbWindowsPermissionReceipt(WrongOperation ? Guid.NewGuid() : request.OperationId.Value,
                    WrongProof ? "different" : write.Evidence.Proof, PermissionResult);
                return Task.FromResult(new PrivilegedOperationResult(true,
                    OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(receipt))));
            }
            return Task.FromResult(new RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult(
                request.Operation == RelaxKonOS.Protocol.Privileged.PrivilegedOperationKind.SmbApplyWindowsShare,
                OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new SmbWindowsWriteReceipt(WrongOperation ? Guid.NewGuid() : request.OperationId.Value, new string('A', 64))))));
        }
    }
    private sealed class FakeWindowsLedger : IWindowsSmbOwnershipLedger
    {
        private readonly Dictionary<string, WindowsSmbOwnershipRecord> _shares = new(StringComparer.Ordinal);
        private WindowsSmbServerSecurityRecord? _security;
        public Task<bool> TryReserveCreationAsync(string name, string pathHash, Guid operation, CancellationToken ct) =>
            Task.FromResult(_shares.TryAdd(name, new(name, name, pathHash, "", true, operation, null, operation)));

        internal bool FailCompletion;
        public Task<bool> TryCompleteAsync(string name, Guid operation, string fingerprint, CancellationToken ct)
        {
            if (FailCompletion) throw new IOException("unavailable");
            if (!_shares.TryGetValue(name, out var row) || row.PendingOperation != operation) return Task.FromResult(false);
            _shares[name] = row with { SnapshotHash = fingerprint, CreationSnapshot = row.CreationSnapshot ?? fingerprint,
                ReconciliationRequired = false, PendingOperation = null };
            return Task.FromResult(true);
        }

        public Task<bool> TryBeginChangeAsync(WindowsSmbOwnershipRecord expected, Guid operation, CancellationToken ct)
        {
            if (expected.ReconciliationRequired || _shares.GetValueOrDefault(expected.Id) != expected)
                return Task.FromResult(false);
            _shares[expected.Id] = expected with { ReconciliationRequired = true, PendingOperation = operation };
            return Task.FromResult(true);
        }
        public Task<WindowsSmbOwnershipRecord?> GetAsync(string id, CancellationToken ct) => Task.FromResult(_shares.GetValueOrDefault(id));
        public bool Offline;
        public Task<IReadOnlyDictionary<string, WindowsSmbOwnershipRecord>> ListAsync(CancellationToken ct) =>
            Offline ? throw new IOException("private ledger error") : Task.FromResult<IReadOnlyDictionary<string, WindowsSmbOwnershipRecord>>(_shares);
        public Task UpsertAsync(WindowsSmbOwnershipRecord record, CancellationToken ct) { _shares[record.Id] = record; return Task.CompletedTask; }
        public Task<WindowsSmbServerSecurityRecord?> GetServerSecurityAsync(CancellationToken ct) => Task.FromResult(_security);
        public Task UpsertServerSecurityAsync(WindowsSmbServerSecurityRecord record, CancellationToken ct) { _security = record; return Task.CompletedTask; }
    }
}
