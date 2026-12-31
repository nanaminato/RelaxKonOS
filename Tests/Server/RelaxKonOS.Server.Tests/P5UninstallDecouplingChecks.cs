using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Server.Stateless;

internal static class P5UninstallDecouplingChecks
{
    public static async Task RunAsync()
    {
        CheckBusinessSelection();
        await VerifyPlatformDriverAsync();
        var fixedNow = new DateTimeOffset(2026, 12, 17, 14, 0, 0, TimeSpan.Zero);
        var coordinator = new UninstallPlanCoordinator(() => fixedNow);

        // P5-01: Clearing platform data MUST NEVER implicitly select any third-party component or business data.
        var cleanInventory = CreateCleanLinuxInventory();
        var deletePlatformOnly = new DecoupledUninstallSelection(
            RemovePlatformBinaries: true,
            RemovePlatformData: true,
            RemoveIndependentExecutors: [],
            RemoveComponents: [],
            DestroyBusinessDataIds: [],
            ConfirmedBusinessDataIds: []);

        var task = cleanInventory.ContinuousTasks.Single();
        var data = cleanInventory.BusinessData.Single();
        foreach (var incomplete in new[]
        {
            cleanInventory with { HostRevision = " " },
            cleanInventory with { Components = [.. cleanInventory.Components, cleanInventory.Components[0]] },
            cleanInventory with { ContinuousTasks = [task, task] },
            cleanInventory with { BusinessData = [data, data] },
            cleanInventory with { IndependentExecutors = [] },
            cleanInventory with { ContinuousTasks = [task with { HasIndependentExecutor = false }] }
        })
        {
            var driver = new StubUninstallDriver(incomplete.HostRevision);
            var refused = coordinator.BuildPlan(deletePlatformOnly, incomplete);
            Check(!refused.CanExecute && !(await coordinator.ExecuteAsync(refused, driver)).Succeeded &&
                driver.ObservedOrder.Count == 0, "Incomplete inventory reached the uninstall driver.");
        }
        var destroy = deletePlatformOnly with { DestroyBusinessDataIds = [data.DataId], ConfirmedBusinessDataIds = [data.DataId] };
        Check(!coordinator.BuildPlan(destroy, cleanInventory with
        {
            BusinessData = [data with { ExpectedRevision = "", CurrentRevision = "" }]
        }).CanExecute, "Two missing revisions cannot establish business data identity.");
        var linked = cleanInventory with
        {
            Components = [cleanInventory.Components[0] with { SharedDependents = ["nginx"] }, cleanInventory.Components[1]]
        };
        Check(!coordinator.BuildPlan(deletePlatformOnly with { RemoveComponents = ["smb", "nginx"] }, linked).CanExecute &&
            coordinator.BuildPlan(deletePlatformOnly with { RemoveComponents = ["nginx", "smb"] }, linked).CanExecute,
            "Remove shared dependents first, so a later failure cannot leave them without their provider.");
        var cleanPlan = coordinator.BuildPlan(deletePlatformOnly, cleanInventory);
        Check(cleanPlan.CanExecute, "Clean decoupled plan should be executable.");
        Check(cleanPlan.Selection.RemoveComponents.Count == 0, "Clearing platform data must not implicitly select components.");
        foreach (var compId in new[] { "component.smb", "component.nginx", "component.frp", "component.mihomo" })
        {
            var entry = cleanPlan.Resources.Single(r => r.ResourceId == compId);
            Check(entry.Action == UninstallResourceAction.Keep, $"Expected {compId} to be kept when not explicitly selected.");
        }
        Check(cleanPlan.Resources.Single(r => r.ResourceId == "executor.guardian-agent").Action == UninstallResourceAction.Keep,
            "Independent executor guardian-agent must be kept unless explicitly selected.");
        Check(cleanPlan.Resources.Single(r => r.ResourceId == "platform.binaries").Action == UninstallResourceAction.StopAndRemove,
            "Platform binaries should be removed.");
        Check(cleanPlan.Resources.Single(r => r.ResourceId == "platform.data").Action == UninstallResourceAction.DestroyData,
            "Platform data should be cleaned when all safety guards pass.");

        var executors = new List<string> { "guardian-agent" };
        var onlyAgent = deletePlatformOnly with
        {
            RemovePlatformBinaries = false, RemovePlatformData = false, RemoveIndependentExecutors = executors
        };
        var agentPlan = coordinator.BuildPlan(onlyAgent, cleanInventory);
        executors[0] = "unreviewed";
        var agentDriver = new StubUninstallDriver(cleanInventory.HostRevision);
        var agentReceipt = await coordinator.ExecuteAsync(agentPlan, agentDriver);
        Check(agentReceipt.Succeeded && !agentDriver.PlatformBinariesRemoved && !agentDriver.PlatformDataCleaned &&
            agentDriver.ObservedOrder.Last() == "RemoveExecutor:guardian-agent" &&
            agentReceipt.Completed.Last() is { Stage: UninstallExecutionStage.RemovePrograms, TargetId: "executor.guardian-agent" },
            "An executor-only plan must remove exactly the reviewed executor and leave both platform scopes untouched.");
        foreach (var invalid in new[] { onlyAgent,
            deletePlatformOnly with { RemoveIndependentExecutors = ["guardian-agent", "guardian-agent"] },
            deletePlatformOnly with { RemoveComponents = ["frp", "frp"] },
            deletePlatformOnly with { DestroyBusinessDataIds = ["db.pg.backups"], ConfirmedBusinessDataIds = ["DB.PG.BACKUPS"] } })
        {
            var badPlan = coordinator.BuildPlan(invalid, cleanInventory);
            var driver = new StubUninstallDriver(cleanInventory.HostRevision);
            Check(!badPlan.CanExecute && !(await coordinator.ExecuteAsync(badPlan, driver)).Succeeded &&
                  driver.ObservedOrder.Count == 0, "An invalid target reached the uninstall driver.");
        }

        // P5-02a: Platform binary removal blocked when retained continuous task or executor depends on platform binaries.
        var platformDepInventory = cleanInventory with
        {
            ContinuousTasks =
            [
                new UninstallRetainedTaskDescriptor(
                    TaskId: "task.acme.renew",
                    ExecutorId: "platform-scheduler",
                    DependsOnPlatformBinaries: true,
                    DependsOnPlatformHelperOrEnv: true,
                    HasIndependentExecutor: false,
                    SecurityConstraintEnforced: false)
            ]
        };
        var platformDepPlan = coordinator.BuildPlan(
            deletePlatformOnly with { RemovePlatformData = false },
            platformDepInventory);
        Check(!platformDepPlan.CanExecute, "Removing platform binaries with dependent retained task must be blocked.");
        Check(platformDepPlan.Blockers.Any(b => b.Code == "uninstall.blocked.retained_task_depends_on_platform"),
            "Expected retained_task_depends_on_platform blocker.");
        Check(platformDepPlan.TaskDispositions.Single(t => t.TaskId == "task.acme.renew").Disposition == TaskHandoffDisposition.Blocked,
            "Task disposition should be Blocked.");

        // P5-02b: Platform data removal blocked on platform-exclusive key, nested retained component directory, or unresolved transaction.
        var unsafeDataInventory = cleanInventory with
        {
            Components =
            [
                new UninstallComponentDescriptor(
                    ComponentId: "mihomo",
                    DisplayName: "Mihomo",
                    DataDirectory: "/var/lib/relaxkonos/managed-mihomo",
                    Owner: "relaxkonos",
                    OwnershipVerified: true,
                    InstallReceiptVerified: true,
                    StateReadable: true,
                    EncryptionKeyPlatformExclusive: true,
                    SharedDependents: [])
            ],
            UnresolvedTransactionIds = ["tx-frpc-001"]
        };
        var unsafeDataPlan = coordinator.BuildPlan(deletePlatformOnly, unsafeDataInventory);
        Check(!unsafeDataPlan.CanExecute, "Unsafe platform data clear must be blocked.");
        Check(unsafeDataPlan.Blockers.Any(b => b.Code == "uninstall.blocked.platform_exclusive_key"),
            "Expected platform_exclusive_key blocker.");
        Check(unsafeDataPlan.Blockers.Any(b => b.Code == "uninstall.blocked.nested_retained_directory"),
            "Expected nested_retained_directory blocker.");
        Check(unsafeDataPlan.Blockers.Any(b => b.Code == "uninstall.blocked.unresolved_transaction"),
            "Expected unresolved_transaction blocker.");

        // Verify prefix collision (/var/lib/relaxkonos-components vs /var/lib/relaxkonos) is NOT falsely treated as nested.
        Check(!UninstallPlanCoordinator.IsNestedUnderRoot("/var/lib/relaxkonos-components/frp", "/var/lib/relaxkonos", isWindows: false),
            "Sibling directory with shared prefix must not be treated as nested.");
        Check(UninstallPlanCoordinator.IsNestedUnderRoot(@"C:\ProgramData\RelaxKonOS\managed-mihomo", @"c:\programdata\relaxkonos", isWindows: true),
            "Windows nested path check must be case-insensitive.");

        var removeEngine = deletePlatformOnly with { RemoveComponents = ["mihomo"] };
        var keepData = coordinator.BuildPlan(removeEngine, unsafeDataInventory with { UnresolvedTransactionIds = [] });
        Check(!keepData.CanExecute && keepData.Blockers.Any(b => b.Code == "uninstall.blocked.platform_exclusive_key") &&
            keepData.Blockers.Any(b => b.Code == "uninstall.blocked.nested_retained_directory"),
            "Selecting a component authorized implicit destruction of its data or key.");
        foreach (var unsafePath in new[] { "", "relative", "/var/lib", "/external/../var/lib/relaxkonos",
                     "/opt/relaxkonos/runtime", "/opt/relaxkonos", "/srv//unknown" })
        {
            var inventory = cleanInventory with { Components = [cleanInventory.Components[3] with { DataDirectory = unsafePath }] };
            var blocked = coordinator.BuildPlan(removeEngine, inventory);
            var driver = new StubUninstallDriver(inventory.HostRevision);
            Check(!blocked.CanExecute && !(await coordinator.ExecuteAsync(blocked, driver)).Succeeded && driver.ObservedOrder.Count == 0,
                "An overlapping or unverified component data path reached removal.");
        }
        foreach (var target in new[] { "/", "/var/lib", "/opt/relaxkonos", "/etc", "/srv/backups", "/srv/backups/../data" })
        {
            var inventory = cleanInventory with
            {
                BusinessData = [data with { Path = target }, data with { DataId = "retained", Path = "/srv/backups/keep" }]
            };
            Check(!coordinator.BuildPlan(destroy, inventory).CanExecute,
                "Explicit data destruction could recursively consume another resource.");
        }
        Check(coordinator.BuildPlan(destroy, cleanInventory).CanExecute, "An isolated confirmed backup could not be selected.");

        var windows = cleanInventory with
        {
            IsWindows = true, PlatformDataRoot = @"C:\ProgramData\RelaxKonOS", PlatformInstallRoot = @"C:\RelaxKonOS",
            Components = [], BusinessData = []
        };
        var purgeOnly = deletePlatformOnly with { RemovePlatformBinaries = false };
        Check(coordinator.BuildPlan(purgeOnly, windows).CanExecute, "An isolated Windows data root should be eligible.");
        foreach (var path in new[] { @"C:\", @"C:relative", @"\\host\share", @"C:\Data\..\Root", @"C:\Data.", @"C:\Data:other" })
            Check(!coordinator.BuildPlan(purgeOnly, windows with { PlatformDataRoot = path }).CanExecute,
                "An ambiguous Windows path was accepted for recursive deletion.");
        Check(!coordinator.BuildPlan(purgeOnly, windows with
        {
            BusinessData = [data with { Path = @"c:\programdata\relaxkonos\retained" }]
        }).CanExecute, "Windows case differences concealed retained data.");

        // P5-02c: Explicit component removal blocked on unknown origin, shared dependent, or unreadable state.
        var unsafeComponentInventory = cleanInventory with
        {
            Components =
            [
                new UninstallComponentDescriptor("nginx", "Nginx", "/etc/nginx", "external",
                    OwnershipVerified: false, InstallReceiptVerified: false, StateReadable: true,
                    EncryptionKeyPlatformExclusive: false, SharedDependents: ["site.billing"]),
                new UninstallComponentDescriptor("frp", "frpc", "/etc/frp", "relaxkonos",
                    OwnershipVerified: true, InstallReceiptVerified: true, StateReadable: false,
                    EncryptionKeyPlatformExclusive: false, SharedDependents: [])
            ]
        };
        var unsafeCompPlan = coordinator.BuildPlan(
            deletePlatformOnly with
            {
                RemovePlatformBinaries = false,
                RemovePlatformData = false,
                RemoveComponents = ["nginx", "frp"]
            },
            unsafeComponentInventory);
        Check(!unsafeCompPlan.CanExecute, "Unsafe component removal must be blocked.");
        Check(unsafeCompPlan.Blockers.Any(b => b.Code == "uninstall.blocked.component_unknown_origin" && b.ResourceId == "nginx"),
            "Expected component_unknown_origin blocker for externally owned nginx.");
        Check(unsafeCompPlan.Blockers.Any(b => b.Code == "uninstall.blocked.component_shared_dependent" && b.ResourceId == "nginx"),
            "Expected component_shared_dependent blocker for nginx.");
        Check(unsafeCompPlan.Blockers.Any(b => b.Code == "uninstall.blocked.component_state_unreadable" && b.ResourceId == "frp"),
            "Expected component_state_unreadable blocker for frp.");

        // P5-02d: Explicit business data destruction blocked on missing per-item confirmation, active shared references, target drift, or incomplete receipt.
        var unsafeBizInventory = cleanInventory with
        {
            BusinessData =
            [
                new UninstallBusinessDataDescriptor(
                    DataId: "cert.wildcard",
                    Path: "/srv/certs/wildcard.key",
                    Owner: "acme-vault",
                    ExpectedRevision: "rev-1",
                    CurrentRevision: "rev-2",
                    EncryptionKeyPlatformExclusive: false,
                    PriorCleanupReceiptComplete: false,
                    ActiveSharedReferences: ["nginx:site-a"])
            ]
        };
        var unsafeBizPlan = coordinator.BuildPlan(
            deletePlatformOnly with
            {
                RemovePlatformBinaries = false,
                RemovePlatformData = false,
                DestroyBusinessDataIds = ["cert.wildcard"],
                ConfirmedBusinessDataIds = []
            },
            unsafeBizInventory);
        Check(!unsafeBizPlan.CanExecute, "Unsafe business data destruction must be blocked.");
        Check(unsafeBizPlan.Blockers.Any(b => b.Code == "uninstall.blocked.business_data_unconfirmed"),
            "Expected business_data_unconfirmed blocker.");
        Check(unsafeBizPlan.Blockers.Any(b => b.Code == "uninstall.blocked.business_data_shared_reference"),
            "Expected business_data_shared_reference blocker.");
        Check(unsafeBizPlan.Blockers.Any(b => b.Code == "uninstall.blocked.business_data_target_drift"),
            "Expected business_data_target_drift blocker.");
        Check(unsafeBizPlan.Blockers.Any(b => b.Code == "uninstall.blocked.business_data_receipt_incomplete"),
            "Expected business_data_receipt_incomplete blocker.");

        // P5-03: Ordered execution, revision drift abort, fail-stop on mid-plan error, and retry receipt reconciliation.
        var explicitPlan = coordinator.BuildPlan(
            new DecoupledUninstallSelection(
                RemovePlatformBinaries: true,
                RemovePlatformData: true,
                RemoveIndependentExecutors: [],
                RemoveComponents: ["smb", "frp"],
                DestroyBusinessDataIds: [],
                ConfirmedBusinessDataIds: []),
            cleanInventory);
        Check(explicitPlan.CanExecute, "Explicit decoupled plan should be executable.");

        // 3a. Revision drift halts before any component or platform deletion.
        var driftDriver = new StubUninstallDriver("rev-changed");
        var driftReceipt = await coordinator.ExecuteAsync(explicitPlan, driftDriver);
        Check(!driftReceipt.Succeeded, "Revision drift must fail execution.");
        Check(driftReceipt.RecoveryMaterialPreserved, "Recovery material must be preserved.");
        Check(driftReceipt.Failed.Single().ErrorCode == "uninstall.plan_revision_drift", "Expected revision drift error.");
        Check(driftDriver.RemovedComponents.Count == 0 && !driftDriver.PlatformBinariesRemoved && !driftDriver.PlatformDataCleaned,
            "No destructive steps may run after revision drift.");

        // 3b. Mid-plan component failure halts subsequent destructive steps and preserves recovery material.
        var failDriver = new StubUninstallDriver(cleanInventory.HostRevision, failComponentId: "frp");
        var failReceipt = await coordinator.ExecuteAsync(explicitPlan, failDriver);
        Check(!failReceipt.Succeeded, "Mid-plan failure must fail receipt.");
        Check(failReceipt.RecoveryMaterialPreserved, "Recovery material must be preserved on failure.");
        Check(failReceipt.Completed.Any(c => c.Stage == UninstallExecutionStage.ProcessExplicitComponents && c.TargetId == "smb"),
            "First component smb should be recorded as Completed.");
        Check(failReceipt.Failed.Single().Stage == UninstallExecutionStage.ProcessExplicitComponents && failReceipt.Failed.Single().TargetId == "frp",
            "Failed component frp should be recorded in Failed.");
        Check(failReceipt.NotExecuted.Any(n => n.Stage == UninstallExecutionStage.RemovePrograms),
            "RemovePlatformBinaries must be in NotExecuted.");
        Check(failReceipt.NotExecuted.Any(n => n.Stage == UninstallExecutionStage.CleanPlatformData),
            "CleanPlatformData must be in NotExecuted.");
        Check(!failDriver.PlatformBinariesRemoved && !failDriver.PlatformDataCleaned,
            "Platform binaries and data must NOT be removed after component cleanup failure.");

        foreach (var invalid in new[]
        {
            failReceipt with { RecoveryMaterialPreserved = false },
            failReceipt with { PlanId = "unrelated" }, failReceipt with { PlanRevision = "other" },
            failReceipt with { Succeeded = true }, failReceipt with { Completed = failReceipt.Completed.Reverse().ToArray() },
            failReceipt with { NotExecuted = [] }, failReceipt with { Failed = [] },
            failReceipt with { Completed = [.. failReceipt.Completed.SkipLast(1), failReceipt.Completed[0]] }
        })
        {
            var driver = new StubUninstallDriver(cleanInventory.HostRevision);
            try
            {
                await coordinator.ExecuteAsync(explicitPlan, driver, invalid);
                throw new InvalidOperationException("Mismatched prior receipt accepted.");
            }
            catch (InvalidDataException) { }
            Check(driver.ObservedOrder.Count == 0, "Malformed recovery evidence reached the driver.");
        }
        var untrusted = new StubUninstallDriver(cleanInventory.HostRevision) { EvidenceVerified = false };
        try
        {
            await coordinator.ExecuteAsync(explicitPlan, untrusted, failReceipt);
            throw new InvalidOperationException("Unverified receipt accepted.");
        }
        catch (InvalidDataException) { }
        Check(untrusted.ObservedOrder.SequenceEqual(["FreezeConflictingWrites"]), "Untrusted recovery initiated removal.");
        var delayed = await coordinator.ExecuteAsync(explicitPlan, new StubUninstallDriver("drift"), failReceipt);
        Check(!delayed.Succeeded && delayed.Completed.Any(item => item.Status == UninstallStepStatus.SkippedAlreadyCompleted &&
            item.TargetId == "smb"), "Earlier irreversible checkpoint lost during a failed retry.");

        // 3c. Retry with prior receipt skips already-completed smb and finishes cleanly in exact order.
        var retryDriver = new StubUninstallDriver(cleanInventory.HostRevision);
        var retryReceipt = await coordinator.ExecuteAsync(explicitPlan, retryDriver, priorReceipt: delayed);
        Check(!retryReceipt.RecoveryMaterialPreserved, "Cleaned data cannot be claimed as preserved.");
        Check(retryReceipt.Succeeded, "Retry should succeed once failure is resolved.");
        Check(!retryDriver.RemovedComponents.Contains("smb"), "Retry must not re-run already-completed smb removal.");
        Check(retryDriver.RemovedComponents.SequenceEqual(["frp"]), "Retry should only remove remaining component frp.");
        Check(retryDriver.PlatformBinariesRemoved && retryDriver.PlatformDataCleaned,
            "Retry should finish platform binary removal and platform data cleanup.");
        Check(retryDriver.ObservedOrder.IndexOf("RemovePlatformBinaries") < retryDriver.ObservedOrder.IndexOf("CleanPlatformData"),
            "Platform binaries must be removed before platform data is cleaned.");

        Console.WriteLine("PASS: P5 decoupled uninstall planning, mandatory blockers, fail-stop execution, and retry receipt reconciliation.");
    }

    private static void CheckBusinessSelection()
    {
        static string Code(string prefix, int id = 1, char nonce = 'a') => $"{prefix}-{id:x32}-{new string(nonce, 64)}";
        static bool Accepted(params string[] codes) => OfflineBusinessRemoval.ValidSelection(string.Join(',', codes), ServerInstallMode.WindowsSystem);
        var bookmarks = "bkm-" + new string('a', 64);
        var history = "hst-" + new string('b', 64);
        string[] selection = [bookmarks, history, Code("sub"), Code("prf"), Code("tpf"), Code("tdf"),
            Code("bdf"), Code("cps"), Code("dpl"), Code("crt"), Code("inp")];
        if (OperatingSystem.IsWindows()) selection = [..selection, Code("ngx")];
        TestAssert.Assert(Accepted(selection) && Accepted(Code("prf"), Code("sub"), Code("tdf"), Code("tpf")) &&
            Accepted(Code("bdf"), Code("crt"), Code("inc")), "Canonical or sparse selection rejected.");
        // Only the two proxy records and the two tunnel records can trade places.
        for (var index = 0; index + 1 < selection.Length; index++)
        {
            if (index is 2 or 4) continue;
            var changed = selection.ToArray();
            (changed[index], changed[index + 1]) = (changed[index + 1], changed[index]);
            TestAssert.Assert(!Accepted(changed), "Coordinator accepted an out-of-order business category.");
        }
        foreach (var kind in new[] { "prf", "sub", "tdf", "tpf", "bdf", "cps", "crt" })
            TestAssert.Assert(!Accepted(Code(kind), Code(kind, nonce: 'b')), "Two grants selected the same record.");
        foreach (var kind in new[] { "dpl", "inc", "inp", "ins", "ind", "inr" })
            TestAssert.Assert(!Accepted(Code(kind), Code(kind, 2)), "Singleton target accepted twice.");
        TestAssert.Assert(Accepted(Code("bdf"), Code("cps", 2), Code("cps"), Code("dpl")) &&
            !Accepted(Code("cps"), Code("dpl"), Code("cps", 2)), "Compose groups must be contiguous.");
        var leaves = Enumerable.Range(1, 16).Select(i => Code("crt", i)).ToArray();
        TestAssert.Assert(Accepted(leaves) && !Accepted([..leaves, Code("inc")]) &&
            Accepted(Code("dpl"), Code("crt", 2), Code("crt"), Code("inp")) &&
            !Accepted(Code("crt"), Code("inp"), Code("crt", 2)) &&
            !OfflineBusinessRemoval.ValidSelection(string.Join(",", leaves), ServerInstallMode.LinuxUser),
            "Certificate batch order, system mode or shared limit violated.");
        var backups = Enumerable.Range(1, 16).Select(i => Code("bdf", i)).ToArray();
        TestAssert.Assert(Accepted(backups) && !Accepted([..backups, Code("cps")]) &&
            !Accepted(Code("bdf"), Code("cps"), Code("bdf", 2)) &&
            !OfflineBusinessRemoval.ValidSelection(string.Join(",", backups), ServerInstallMode.LinuxUser),
            "Backup batch order, system mode or shared limit violated.");
        static bool Personal(params string[] codes) =>
            OfflineBusinessRemoval.ValidSelection(string.Join(',', codes), ServerInstallMode.WindowsUser);
        TestAssert.Assert(Personal([bookmarks, history, ..backups]) && Personal(backups) &&
            !Personal([..backups, Code("bdf", 17)]) && !Personal(Code("bdf"), Code("bdf", nonce: 'b')) &&
            !Personal(Code("bdf"), history) && !Personal(bookmarks, Code("bdf"), bookmarks) &&
            Personal([bookmarks, history, ..backups[..15], Code("cps")]) && Personal(Code("cps")) &&
            !Personal([..backups, Code("cps")]) && !Personal(Code("cps"), Code("bdf")) &&
            !Personal(Code("cps"), Code("cps", nonce: 'b')) &&
            Personal([bookmarks, history, ..backups[..14], Code("cps"), Code("dpl")]) &&
            !Personal([..backups, Code("dpl")]) && !Personal(Code("dpl"), Code("dpl", 2)) &&
            !Personal(Code("dpl"), Code("cps")) &&
            Personal(bookmarks, history, Code("sub"), Code("prf"), Code("bdf"), Code("cps"), Code("dpl")) &&
            Personal(Code("prf"), Code("sub")) && !Personal(Code("bdf"), Code("sub")) &&
            !Personal(Code("sub"), Code("sub", nonce: 'b')) && !Personal([Code("prf"), ..backups]) &&
            Personal(bookmarks, history, Code("sub"), Code("tdf"), Code("tpf"), Code("bdf"), Code("cps"), Code("dpl")) &&
            Personal(Code("tpf"), Code("tdf")) && !Personal(Code("tdf"), Code("sub")) &&
            !Personal(Code("tpf"), Code("tpf", nonce: 'b')) && !Personal([Code("tdf"), ..backups]) &&
            Personal([bookmarks, history, ..leaves]) && !Personal([Code("dpl"), ..leaves]) &&
            Personal(Code("dpl"), Code("crt", 2), Code("crt")) && !Personal(Code("crt"), Code("dpl")) &&
            !Personal(Code("crt"), Code("crt", nonce: 'b')) && !Personal(Code("crt"), Code("inp")) &&
            (Personal(Code("crt"), Code("ngx")) == OperatingSystem.IsWindows()) &&
            !Personal(Code("ngx"), Code("crt")) && !Personal(Code("inp"), Code("ngx")) &&
            !Personal([..leaves, Code("ngx")]) && !Personal(Code("ngx"), Code("ngx", 2)) &&
            selection.Except([bookmarks, history, Code("sub"), Code("prf"), Code("tdf"), Code("tpf"),
                Code("bdf"), Code("cps"), Code("dpl"), Code("crt"), Code("ngx")]).All(code =>
                !Personal(code) && !Personal(code, backups[0]) && !Personal(backups[0], code)) &&
            !OfflineBusinessRemoval.ValidSelection(bookmarks, (ServerInstallMode)99),
            "Windows personal uninstall permits browser data, proxy and tunnel records, backups, Compose sources and one retained instance in order.");
        var full = Enumerable.Range(1, 16).Select(i => Code("sub", i)).ToArray();
        TestAssert.Assert(Accepted([bookmarks, history, ..full[..15], Code("dpl")]) &&
            !Accepted([..full, Code("dpl")]) && !OfflineBusinessRemoval.ValidSelection(Code("dpl"), ServerInstallMode.LinuxUser),
            "Deployment selection consumes one record slot and excludes Linux personal mode.");
        TestAssert.Assert(Accepted([bookmarks, history, ..full]) && !Accepted([..full, Code("crt")]) &&
            !Accepted(Code("inc"), Code("inp", 2)) && !Accepted(Code("inp"), Code("ins", 2)) && !Accepted(Code("prf"), "") &&
            !OfflineBusinessRemoval.ValidSelection(Code("sub"), ServerInstallMode.LinuxUser), "Incorrect record count or installation mode.");
        Console.WriteLine("PASS P5 business selection order including deployment, repeated targets, system-only limits and both browser slots.");
    }

    private static async Task VerifyPlatformDriverAsync()
    {
        var revision = new string('a', 64);
        async Task<UninstallExecutionReceipt> Check(string retention, string guardian, string[] replies, string[] expected, bool success,
            Func<string, string?>? review = null, bool system = false, bool windows = false, string components = "none")
        {
            var mode = windows ? system ? ServerInstallMode.WindowsSystem : ServerInstallMode.WindowsUser
                : system ? ServerInstallMode.LinuxSystem : ServerInstallMode.LinuxUser;
            using var output = new StringWriter();
            var rc = await RelaxKonOS.Server.Installations.PlatformUninstallDriver.RunAsync(
                [revision, retention, guardian, windows ? @"C:\Program Files\RK" : "/home/u/data", windows ? @"C:\State" : "/home/u/state", components, "none"],
                new StringReader(string.Join('\n', replies)), output, mode, path =>
                {
                    TestAssert.Assert(retention == "delete" && path == (windows ? @"C:\State\server" : "/home/u/state/server"), "Wrong purge review scope.");
                    return review == null ? "stable" : review(path);
                });
            var lines = output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            TestAssert.Assert(rc == (success ? 0 : 66) && lines[0].StartsWith("plan ") &&
                lines[^1].StartsWith("receipt ") && lines[1..^1].SequenceEqual(expected),
                "Platform uninstall sent actions outside the selected scope or after failure.");
            var receipt = System.Text.Json.JsonSerializer.Deserialize<UninstallExecutionReceipt>(lines[^1][8..])!;
            TestAssert.Assert(receipt.RecoveryMaterialPreserved == !expected.Contains("data approved"),
                "The receipt must distinguish denial from an approved purge with an uncertain result.");
            TestAssert.Assert(receipt.PlanRevision == revision && receipt.Succeeded == success &&
                lines[0].Contains(receipt.PlanId, StringComparison.Ordinal) &&
                lines[0].Contains($"\"components\":\"{components}\"", StringComparison.Ordinal), "Incorrect user uninstall receipt.");
            return receipt;
        }
        string[] verified = ["freeze ok", "revision " + revision, "independence ok"];
        string[] prefix = ["freeze", "revision", "independence"];
        foreach (var (system, windows) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            var partial = await Check("delete", "absent", [.. verified, "programs ready", "programs ok", "data ready", "data failed"],
                [.. prefix, "programs", "programs approved", "data", "data approved"], false, system: system, windows: windows);
            TestAssert.Assert(partial.Failed.Single().Stage == UninstallExecutionStage.CleanPlatformData &&
                !partial.RecoveryMaterialPreserved, "Partial cleanup reported a recovery guarantee.");
        }
        Console.WriteLine("PASS all four platform modes report uncertain recovery after approved data cleanup fails.");
        foreach (var (system, windows) in new[] { (true, false), (true, true), (false, true) })
        {
            var combined = await Check("retain", "absent", [.. verified, "components ok", "verify-components ok", "programs ok"],
                [.. prefix, "components", "verify-components", "programs"], true, system: system, windows: windows, components: "nginx,frp");
            TestAssert.Assert(combined.Completed[3] is { Stage: UninstallExecutionStage.ProcessExplicitComponents, TargetId: "batch.nginx,frp" }
                && combined.Completed[4] is { Stage: UninstallExecutionStage.VerifyComponentReceipts, TargetId: "batch.nginx,frp" },
                "Missing component batch evidence.");
            var invalid = await Check("delete", "absent", [.. verified, "components ready", "components ok", "verify-components failed"],
                [.. prefix, "components", "components approved", "verify-components"], false, system: system, windows: windows, components: "mihomo");
            TestAssert.Assert(invalid.Failed.Single().Stage == UninstallExecutionStage.VerifyComponentReceipts && invalid.NotExecuted.Count == 2,
                "Invalid maintenance receipt allowed platform removal.");
        }
        foreach (var systemHost in new[] { true, false })
        foreach (var guardian in new[] { "remove", "absent" })
        foreach (var batch in new[] { "none", "mihomo" })
        {
            if (!systemHost && batch != "none") continue;
            var first = guardian == "remove" ? "guardian" : "programs";
            var before = new List<string>(verified);
            var prompts = new List<string>(prefix);
            if (batch != "none")
            {
                before.AddRange(["components ready", "components ok", "verify-components ok"]);
                prompts.AddRange(["components", "components approved", "verify-components"]);
            }
            var reviews = 0;
            var refusedPlan = await Check("delete", guardian, [.. before, first + " ready", first + " failed"],
                [.. prompts, first, first + " denied"], false, _ => ++reviews == (batch == "none" ? 2 : 3) ? "changed" : "clean",
                system: systemHost, components: batch);
            var refusal = refusedPlan.Failed.Single();
            TestAssert.Assert(refusal.ErrorCode == (systemHost ? "uninstall.system_purge_drift" : "uninstall.user_purge_drift"), "Expected refusal before approval.");

            async Task<int> Retry(UninstallExecutionReceipt prior)
            {
                var replies = new List<string>(verified);
                if (batch != "none") replies.Add("verify-components ok");
                if (guardian == "remove") replies.AddRange(["guardian ready", "guardian ok"]);
                replies.AddRange(["programs ready", "programs ok", "data ready", "data ok"]);
                using var output = new StringWriter();
                using var input = new StringReader(System.Text.Json.JsonSerializer.Serialize(prior) + "\n" + string.Join('\n', replies));
                var code = await RelaxKonOS.Server.Installations.PlatformUninstallDriver.RunAsync(
                    [revision, "delete", guardian, "/opt/program", "/var/data", batch, "none"], input, output,
                    systemHost ? ServerInstallMode.LinuxSystem : ServerInstallMode.LinuxUser, _ => "clean", resumePlan: true);
                if (code == 0)
                {
                    var lines = output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                    TestAssert.Assert(lines[^1].Contains(prior.PlanId) && lines.Contains("programs approved") &&
                        lines.Contains("data approved") && lines.Contains("guardian approved") == (guardian == "remove") &&
                        lines.Contains("verify-components") == (batch != "none") && !lines.Contains("components"),
                        "The retry lost its plan, repeated maintenance or skipped approval.");
                }
                return code;
            }
            TestAssert.Assert(await Retry(refusedPlan) == 0 &&
                await Retry(refusedPlan with { Failed = [refusal with { ErrorCode = "uninstall.system_programs_failed" }] }) == 66 &&
                await Retry(refusedPlan with { Failed = [refusal with { TargetId = "platform.data" }] }) == 66 &&
                await Retry(refusedPlan with { RecoveryMaterialPreserved = false }) == 66,
                "Program approval retry did not require the exact failed boundary.");
        }
        Console.WriteLine("PASS LinuxSystem and LinuxUser pre-approval refusal retry with and without Guardian and verified checks.");
        async Task<(int Code, string Output)> Resume(string batch, string receipt, ServerInstallMode mode = ServerInstallMode.LinuxSystem)
        {
            using var output = new StringWriter();
            var input = new StringReader(receipt + "\n" + string.Join('\n', verified) + "\nverify-components ok\nprograms ok\n");
            var code = await RelaxKonOS.Server.Installations.PlatformUninstallDriver.RunAsync(
                [revision, "retain", "absent", mode == ServerInstallMode.LinuxSystem ? "/opt/program" : @"C:\Program",
                    mode == ServerInstallMode.LinuxSystem ? "/var/data" : @"C:\State", batch, "none"], input, output,
                mode, resumePlan: true);
            return (code, output.ToString());
        }
        var initial = await Check("retain", "absent", [.. verified, "components ok", "verify-components failed"],
            [.. prefix, "components", "verify-components"], false, system: true, components: "mihomo");
        var saved = System.Text.Json.JsonSerializer.Serialize(initial);
        var personal = await Check("retain", "absent", [.. verified, "components ok", "verify-components failed"],
            [.. prefix, "components", "verify-components"], false, windows: true, components: "mihomo");
        var userSaved = System.Text.Json.JsonSerializer.Serialize(personal);
        foreach (var mode in new[] { ServerInstallMode.WindowsUser, ServerInstallMode.WindowsSystem })
        {
            var user = mode == ServerInstallMode.WindowsUser;
            TestAssert.Assert((await Resume("mihomo", user ? userSaved : saved, mode)).Code == 0,
                "Windows rejected the verified local retry.");
            var mismatch = await Resume("mihomo", user ? saved : userSaved, mode);
            TestAssert.Assert(mismatch is (66, ""), "Cross-mode retry reached the plan or freeze.");
        }
        var verifyError = initial.Failed.Single().ErrorCode!;
        foreach (var invalid in new[]
        {
            saved.Replace(verifyError, "uninstall.system_components_failed"),
            saved.Replace(verifyError, "uninstall.system_purge_drift"),
            saved.Replace("\"failed\":[", "\"failed\":[null],\"failed\":["),
            saved.Insert(1, "\"unknown\":false,"),
            System.Text.Json.JsonSerializer.Serialize(initial with { Completed = [null!, .. initial.Completed.Skip(1)] }),
            System.Text.Json.JsonSerializer.Serialize(initial with { Failed = [null!] }),
            System.Text.Json.JsonSerializer.Serialize(initial with { NotExecuted = [null!] }),
            System.Text.Json.JsonSerializer.Serialize(initial with
                { NotExecuted = [initial.NotExecuted.Single() with { ErrorCode = "unexpected" }] })
        })
            TestAssert.Assert(await Resume("mihomo", invalid) is (66, ""), "Malformed retry reached plan or freeze.");
        Console.WriteLine("PASS batch verification retry rejected cross-mode, wrong error, duplicate, unknown and null evidence before freeze.");
        TestAssert.Assert((await Resume("smb", saved, ServerInstallMode.WindowsUser)).Code == 64,
            "Windows personal host accepted a system share retry.");
        var resumed = await Resume("mihomo", saved);
        var replies = resumed.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        TestAssert.Assert(resumed.Code == 0 && replies[1..^1].SequenceEqual([.. prefix, "verify-components", "programs"]) &&
            replies[^1].Contains("SkippedAlreadyCompleted") && replies[^1].Contains(initial.PlanId),
            "Resuming a verified batch repeated maintenance or skipped verification.");
        foreach (var invalid in new[] { "{}", saved.Replace("batch.mihomo", "batch.smb"), saved.Replace(revision, new string('f', 64)) })
            TestAssert.Assert((await Resume("mihomo", invalid)).Code == 66, "Unrelated prior receipt accepted.");
        TestAssert.Assert((await Resume("frp", saved)).Code == 64, "Unverified native removal was skipped.");
        var changing = new Queue<string?>(["initial", "drift"]);
        var denied = await Check("delete", "remove", [.. verified, "components ready", "components failed"],
            [.. prefix, "components", "components denied"], false, _ => changing.Dequeue(), true, components: "frp");
        TestAssert.Assert(denied.Failed.Single().ErrorCode == "uninstall.system_purge_drift" && denied.NotExecuted.Count == 4,
            "Component removal was authorized with stale data.");
        var retain = await Check("retain", "keep", [.. verified, "programs ok"], [.. prefix, "programs"], true);
        TestAssert.Assert(retain.Completed.Count == 4 && retain.Completed[^1].TargetId == "platform.binaries",
            "Retain mode removed an unselected executor or data.");
        var purge = await Check("delete", "remove", [.. verified, "guardian ready", "guardian ok",
            "programs ready", "programs ok", "data ready", "data ok"],
            [.. prefix, "guardian", "guardian approved", "programs", "programs approved", "data", "data approved"], true);
        TestAssert.Assert(purge.Completed.TakeLast(3).Select(r => r.TargetId)
            .SequenceEqual(["executor.guardian", "platform.binaries", "platform.data"]), "Wrong removal order.");
        var snapshots = new Queue<string?>(["initial", "initial", null]);
        var blocked = await Check("delete", "absent", [.. verified, "programs ready", "programs ok", "data ready", "data ok"],
            [.. prefix, "programs", "programs approved", "data", "data denied"], false, _ => snapshots.Dequeue());
        TestAssert.Assert(blocked.Failed.Single().ErrorCode == "uninstall.user_purge_drift" &&
            blocked.Completed[^1].TargetId == "platform.binaries", "New pending work permitted data removal.");
        snapshots = new(["initial", "other"]);
        var changed = await Check("delete", "remove", [.. verified, "guardian ready", "guardian failed"],
            [.. prefix, "guardian", "guardian denied"], false, _ => snapshots.Dequeue());
        TestAssert.Assert(changed.NotExecuted.Count == 2, "Changed ledger identity permitted program removal.");
        await Check("delete", "keep", verified[..2], prefix[..2], false, _ => null);
        var systemKeep = await Check("delete", "keep", [.. verified, "programs ready", "programs ok", "data ready", "data ok"],
            [.. prefix, "programs", "programs approved", "data", "data approved"], true, system: true);
        TestAssert.Assert(systemKeep.Completed.Count == 5 && systemKeep.Completed[^1].TargetId == "platform.data",
            "System purge selected the independent Guardian.");
        snapshots = new(["initial", "initial", "late"]);
        var systemDrift = await Check("delete", "absent", [.. verified, "programs ready", "programs ok", "data ready", "data failed"],
            [.. prefix, "programs", "programs approved", "data", "data denied"], false, _ => snapshots.Dequeue(), true);
        TestAssert.Assert(systemDrift.Failed.Single().ErrorCode == "uninstall.system_purge_drift",
            "System purge missed replacement after deleting binaries.");
        await Check("retain", "absent", [.. verified, "programs ok"], [.. prefix, "programs"], true, windows: true);
        await Check("delete", "remove", [.. verified, "guardian ready", "guardian ok",
            "programs ready", "programs ok", "data ready", "data ok"],
            [.. prefix, "guardian", "guardian approved", "programs", "programs approved", "data", "data approved"],
            true, system: true, windows: true);
        snapshots = new(["initial", "initial", "late"]);
        var winDrift = await Check("delete", "keep", [.. verified, "programs ready", "programs ok", "data ready", "data failed"],
            [.. prefix, "programs", "programs approved", "data", "data denied"], false, _ => snapshots.Dequeue(), true, true);
        TestAssert.Assert(winDrift.Failed.Single().ErrorCode == "uninstall.system_purge_drift",
            "Windows purge missed replacement after deleting binaries.");
        foreach (var args in new string[][]
        {
            [revision, "delete", "absent", @"C:\Program", @"c:\PROGRAM\state", "none", "none"],
            [revision, "delete", "absent", @"C:\Program", @"C:\State\..\Other", "none", "none"],
            [revision, "delete", "absent", @"\\share\Program", @"C:\State", "none", "none"],
            [revision, "retain", "absent", @"C:\Program", @"C:\State", "frp,nginx", "none"],
            [revision, "retain", "absent", @"C:\Program", @"C:\State", "frp,frp", "none"],
            [revision, "retain", "absent", @"C:\Program", @"C:\State", "all", "none"],
            [revision, "delete", "remove", @"C:\Program", @"C:\State", "none", "none"]
        })
        {
            using var output = new StringWriter();
            TestAssert.Assert(await RelaxKonOS.Server.Installations.PlatformUninstallDriver.RunAsync(
                args, TextReader.Null, output, ServerInstallMode.WindowsUser) == 64 && output.ToString().Length == 0,
                "Invalid personal uninstall selection initiated a stop.");
        }
        var drift = await Check("delete", "absent", ["freeze ok", "revision " + new string('b', 64)],
            ["freeze", "revision"], false);
        TestAssert.Assert(drift.Failed.Single().Stage == UninstallExecutionStage.ReverifyPlanRevision
            && drift.NotExecuted.Count == 3, "A different post-stop revision approved deletion.");
        var agent = await Check("delete", "remove", [.. verified, "programs ok"], [.. prefix, "guardian"], false);
        TestAssert.Assert(agent.Failed.Single().TargetId == "executor.guardian" && agent.NotExecuted.Count == 2,
            "Out-of-order confirmation advanced beyond Guardian.");
        var failed = await Check("delete", "absent", verified, [.. prefix, "programs"], false);
        TestAssert.Assert(failed.NotExecuted.Single().TargetId == "platform.data", "Pipe closure permitted data cleanup.");
        await Check("delete", "keep", ["freeze failed"], ["freeze"], false);
        await Check("delete", "remove", ["freeze ok", "revision " + revision, "independence failed"], prefix, false);
        foreach (var args in new string[][]
        {
            [revision, "retain", "absent", "/data", "/state", "none", "browser.bookmarks"],
            [revision, "delete", "unknown", "/data", "/state", "none", "none"],
            [revision, "delete", "keep", "/data", "/data/state", "none", "none"],
            [revision, "delete", "keep", "/data", "/state", "extra", "none"],
            [revision, "delete", "absent", "/data", "/state", "frp", "none"],
            ["abc", "delete", "keep", "/data", "/state", "none", "none"]
        })
        {
            using var output = new StringWriter();
            TestAssert.Assert(await RelaxKonOS.Server.Installations.PlatformUninstallDriver.RunAsync(
                args, TextReader.Null, output, ServerInstallMode.LinuxUser) == 64 && output.ToString().Length == 0,
                "Invalid engine selection initiated a stop.");
        }
    }

    private static UninstallHostInventory CreateCleanLinuxInventory() => new(
        HostRevision: "host-rev-001",
        IsWindows: false,
        PlatformInstallRoot: "/opt/relaxkonos",
        PlatformDataRoot: "/var/lib/relaxkonos",
        IndependentExecutors:
        [
            new UninstallExecutorDescriptor("guardian-agent", "relaxkonos-guardian.service", "relaxkonos-guardian",
                DependsOnPlatformBinaries: false, Dependents: ["task.db.backup"])
        ],
        Components:
        [
            new UninstallComponentDescriptor("smb", "Samba", "/etc/samba", "relaxkonos", true, true, true, false, []),
            new UninstallComponentDescriptor("nginx", "Nginx", "/etc/nginx", "relaxkonos", true, true, true, false, []),
            new UninstallComponentDescriptor("frp", "frpc", "/var/lib/relaxkonos-components/frp", "relaxkonos", true, true, true, false, []),
            new UninstallComponentDescriptor("mihomo", "Mihomo", "/etc/relaxkonos/proxy", "relaxkonos", true, true, true, false, [])
        ],
        BusinessData:
        [
            new UninstallBusinessDataDescriptor("db.pg.backups", "/srv/backups/postgres", "postgres", "rev-1", "rev-1", false, true, [])
        ],
        ContinuousTasks:
        [
            new UninstallRetainedTaskDescriptor("task.db.backup", "guardian-agent",
                DependsOnPlatformBinaries: false, DependsOnPlatformHelperOrEnv: false,
                HasIndependentExecutor: true, SecurityConstraintEnforced: false)
        ],
        UnresolvedTransactionIds: []);

    private sealed class StubUninstallDriver : IUninstallExecutionDriver
    {
        private readonly string _currentRevision;
        private readonly string? _failComponentId;

        public StubUninstallDriver(string currentRevision, string? failComponentId = null)
        {
            _currentRevision = currentRevision;
            _failComponentId = failComponentId;
        }

        public List<string> ObservedOrder { get; } = [];
        public List<string> RemovedComponents { get; } = [];
        public bool PlatformBinariesRemoved { get; private set; }
        public bool PlatformDataCleaned { get; private set; }

        public Task<(bool, string?, string?)> FreezeConflictingWritesAsync(string planId, CancellationToken ct)
        {
            ObservedOrder.Add("FreezeConflictingWrites");
            return Task.FromResult<(bool, string?, string?)>((true, null, "Frozen"));
        }

        public bool EvidenceVerified { get; init; } = true;
        public Task<bool> VerifyExecutionEvidenceAsync(DecoupledUninstallPlan plan, UninstallExecutionReceipt? priorReceipt,
            CancellationToken ct) => Task.FromResult(EvidenceVerified);

        public Task<string> ReadCurrentHostRevisionAsync(CancellationToken ct)
        {
            ObservedOrder.Add("ReverifyPlanRevision");
            return Task.FromResult(_currentRevision);
        }

        public Task<(bool, string?, string?)> VerifyRetainedIndependenceAsync(DecoupledUninstallPlan plan, CancellationToken ct)
        {
            ObservedOrder.Add("VerifyRetainedIndependence");
            return Task.FromResult<(bool, string?, string?)>((true, null, "Independent"));
        }

        public Task<(bool, string?, string?)> RemoveComponentAsync(string componentId, CancellationToken ct)
        {
            ObservedOrder.Add($"RemoveComponent:{componentId}");
            if (string.Equals(componentId, _failComponentId, StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<(bool, string?, string?)>((false, "component.cleanup_failed", $"Simulated failure removing {componentId}."));
            }

            RemovedComponents.Add(componentId);
            return Task.FromResult<(bool, string?, string?)>((true, null, $"Removed {componentId}"));
        }

        public Task<(bool, string?, string?)> VerifyComponentReceiptAsync(string componentId, CancellationToken ct)
        {
            ObservedOrder.Add($"VerifyComponentReceipt:{componentId}");
            return Task.FromResult<(bool, string?, string?)>((true, null, $"Receipt verified for {componentId}"));
        }

        public Task<(bool, string?, string?)> DestroyBusinessDataAsync(string dataId, CancellationToken ct)
        {
            ObservedOrder.Add($"DestroyBusinessData:{dataId}");
            return Task.FromResult<(bool, string?, string?)>((true, null, $"Destroyed {dataId}"));
        }

        public Task<(bool, string?, string?)> RemoveIndependentExecutorAsync(string executorId, CancellationToken ct)
        {
            ObservedOrder.Add($"RemoveExecutor:{executorId}");
            return Task.FromResult<(bool, string?, string?)>((true, null, null));
        }

        public Task<(bool, string?, string?)> RemovePlatformBinariesAsync(CancellationToken ct)
        {
            ObservedOrder.Add("RemovePlatformBinaries");
            PlatformBinariesRemoved = true;
            return Task.FromResult<(bool, string?, string?)>((true, null, "Removed platform binaries"));
        }

        public bool PlatformDataDeletionAuthorized => PlatformDataCleaned;

        public Task<(bool, string?, string?)> CleanPlatformDataAsync(CancellationToken ct)
        {
            ObservedOrder.Add("CleanPlatformData");
            PlatformDataCleaned = true;
            return Task.FromResult<(bool, string?, string?)>((true, null, "Cleaned platform data"));
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("P5 check failed: " + message);
        }
    }
}
