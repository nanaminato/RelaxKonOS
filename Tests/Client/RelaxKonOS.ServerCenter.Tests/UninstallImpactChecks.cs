using RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

internal static class UninstallImpactChecks
{
    private static PathFact Path(string name) => new(name, name, "volume", PathKind.Verified);
    private static RootEvidence Root(RootRole role, string name) => new(role, Path(name));
    private static ResourceReference Ref(ResourceKind kind, string name) => new(kind, Path(name));

    public static void Run()
    {
        Check(ServerDeploymentModeMatrix.LinuxSystem.ServiceNames.SequenceEqual([
            "relaxkonos-server.service", "relaxkonos-privileged-helper.service",
            "relaxkonos-proxy-expiry.service", "relaxkonos-docker-watch.service", "relaxkonos-guardian-watch.service", "relaxkonos-tunnel-watch.service",
            "relaxkonos-certificate-renewal.timer",
            "relaxkonos-certificate-renewal.service", "relaxkonos-postgresql-backup.timer",
            "relaxkonos-postgresql-backup.service", "relaxkonos-subscription-refresh.timer",
            "relaxkonos-subscription-refresh.service", "relaxkonos-guardian.service",
        ]));
        Check(ServerDeploymentModeMatrix.LinuxUser.ServiceNames.Count == 0);
        Check(ServerDeploymentModeMatrix.WindowsSystem.ServiceNames.Contains("RelaxKonOSCertificateRenewal"));
        Check(ServerDeploymentModeMatrix.WindowsSystem.ServiceNames.Contains("RelaxKonOSSubscriptionRefresh"));
        Check(ServerDeploymentModeMatrix.WindowsSystem.ServiceNames.Contains("RelaxKonOSTunnelWatch"));
        Check(ServerDeploymentModeMatrix.WindowsUser.ServiceNames.Count == 0);
        Check(ImpactPaths.CompareNames("/srv/rk-data", "/srv/rk-data-old", false) == PathRelation.Separate);
        Check(ImpactPaths.CompareNames("/srv/rk-data", "/srv", false) == PathRelation.Inside);
        Check(ImpactPaths.CompareNames("/srv/Web", "/srv/web", false) == PathRelation.Separate);
        Check(ImpactPaths.CompareNames(@"C:\Local", "c:/local/app", true) == PathRelation.Contains);
        Check(ImpactPaths.CompareNames(@"C:\Local", "D:/local/app", true) == PathRelation.Separate);
        foreach (var bad in new[] { @"C:\", @"C:\a\..", @"\\host\folder", "C:/x:y", "C:/a\nb", "C:/a.", "C:/AUX" })
            Check(ImpactPaths.CompareNames(bad, "C:/x", true) == PathRelation.Unknown);
        foreach (var kind in Enum.GetValues<PathKind>().Except([PathKind.Verified]))
            Check(ImpactPaths.Compare(Path("/data"), Path("/data/x") with { Kind = kind }, false).Relation == PathRelation.Unknown);
        Check(ImpactPaths.Compare(Path("/data"), Path("/data/x") with { Volume = "other" }, false).Problem == PathProblem.Volume);
        Check(ImpactPaths.Compare(Path("/data"), Path("/alias") with { Physical = "/data" }, false).Problem == PathProblem.Alias);

        const string id = "rki-26691ddcd2e74b6080ee10052cddbe11";
        var target = new PreviewTargetBinding(PreviewEntry.RemoteSsh, "host", 1, "account", "key", ServerInstallMode.LinuxSystem, id);
        var summary = ObservationSummary.Create(DateTimeOffset.UnixEpoch, [new("metadata", ObservationSourceStatus.Succeeded, [])]);
        var facts = new UninstallEvidence(target, summary, target.Mode, id, Finding.Present,
            [Root(RootRole.Data, "/var/lib/relaxkonos"), Root(RootRole.Program, "/opt/relaxkonos")],
            [Ref(ResourceKind.PostgreSql, "/var/lib/relaxkonos/databases/a/data"),
             Ref(ResourceKind.DatabaseBackup, "/var/lib/relaxkonos/postgresql-control/backups/a"),
             Ref(ResourceKind.MySql, "/var/lib/relaxkonos/mysql/b/data"),
             Ref(ResourceKind.Frp, "/var/lib/relaxkonos-components/frp") with { ManagedComponent = Removal.Frp },
             Ref(ResourceKind.Share, "/var/lib"),
             new(ResourceKind.Certificate, Path("/var/lib/relaxkonos/cert"), ResourceKind.Site, UsePhase.Reload),
             new(ResourceKind.Job, Path("/srv/tasks"), null, UsePhase.Schedule, PlatformExecutor: true)],
            UninstallRuleDigests.LinuxLauncher,
            UninstallRuleDigests.LinuxSystemEngine,
            EngineSource.Installed, Finding.Present, Finding.Present, Finding.Present, Finding.Absent, Finding.Present,
            ReferenceInventoryComplete: true, DataShareConflict: Finding.Absent, CleanupPending: Finding.Absent, GuardianWorkloads: Finding.Absent, GuardianScriptsBusy: Finding.Absent, DataBlocked: Finding.Absent, NestedMihomo: Finding.Absent,
            ProxyServerRegistered: Finding.Absent, OfflineJobBlocked: Finding.Absent, ManifestInScope: Finding.Present);
        UninstallReport Evaluate(UninstallEvidence sample, bool delete = true, Removal? components = null) => UninstallImpactEvaluator.Evaluate(
            new(sample.Target, new(delete ? ServerDataRetention.Delete : ServerDataRetention.Retain, components ?? Removal.None, SelectionOrigin.Retention), 1), sample);
        foreach (var delete in new[] { true, false })
        {
            Check(Evaluate(facts with { ManifestInScope = Finding.Absent }, delete).Steps.First().Failure == Failure.ScopeRejected);
            var unknown = Evaluate(facts with { ManifestInScope = Finding.Unknown }, delete);
            Check(unknown.Issues.Any(issue => issue.Code == "uninstall.manifest.unknown"));
        }
        var systemAgent = facts with
        {
            GuardianWorkloads = Finding.Present,
            Integrations = [new(ResourceKind.Guardian, Finding.Present, Finding.Present, Finding.Present)],
            Resources = [Ref(ResourceKind.Program, "/var/lib/relaxkonos/guardian/program"),
                Ref(ResourceKind.Credentials, "/var/lib/relaxkonos/guardian/workloads.json")]
        };
        var keepSystem = UninstallImpactEvaluator.Evaluate(new(target,
            new(ServerDataRetention.Delete, Removal.None, SelectionOrigin.Guardian, true), 1), systemAgent);
        Check(keepSystem.Disposition == Disposition.Indeterminate &&
            keepSystem.Impacts.Any(i => i.Resource == ResourceKind.Guardian && i.Effect == ImpactKind.Retain) &&
            !keepSystem.Impacts.Any(i => i.Effect is ImpactKind.Stop or ImpactKind.Delete));
        var journalImpact = UninstallImpactEvaluator.Evaluate(new(target,
            new(ServerDataRetention.Delete, Removal.None, SelectionOrigin.Guardian, true), 1), systemAgent with
        {
            Resources = [Ref(ResourceKind.PlatformDatabase, "/var/lib/relaxkonos/server/event-alerts.db"),
                Ref(ResourceKind.PlatformDatabase, "/var/lib/relaxkonos/guardian/script-claims.db"),
                Ref(ResourceKind.PlatformDatabase, "/var/lib/relaxkonos/guardian/workload-runs.db"),
                Ref(ResourceKind.PlatformDatabase, "/var/lib/relaxkonos/guardian/workload-events.db")]
        });
        Check(journalImpact.Disposition == Disposition.Indeterminate &&
            journalImpact.Issues.Any(i => i.Code == "uninstall.guardian.independence") &&
            journalImpact.Impacts.Count(i => i.Resource == ResourceKind.PlatformDatabase && i.Effect == ImpactKind.Retain &&
                i.Consumer == ResourceKind.Guardian && i.Location == RootRole.UserGuardian) == 3 &&
            journalImpact.Impacts.Count(i => i.Resource == ResourceKind.PlatformDatabase && i.Effect == ImpactKind.Delete) == 1);
        Check(UninstallImpactEvaluator.Evaluate(new(target,
            new(ServerDataRetention.Delete, Removal.Frp, SelectionOrigin.Guardian, true), 1), systemAgent)
            .Steps.First().Failure == Failure.InvalidSelection);
        // P5: deleting platform data without explicit components does not implicitly select any component.
        var dataOnly = Evaluate(facts, delete: true, Removal.None);
        Check(Evaluate(facts with { OfflineJobBlocked = Finding.Present }, false).Steps.First().Failure == Failure.OfflineJobBlocked);
        Check(Evaluate(facts with { OfflineJobBlocked = Finding.Present }).Steps.First().Failure == Failure.OfflineJobBlocked);
        Check(Evaluate(facts with { OfflineJobBlocked = Finding.Unknown }).Disposition == Disposition.Indeterminate);
        Check(Evaluate(facts with { ProxyServerRegistered = Finding.Present }, false).Steps.First().Failure == Failure.ProxyServerRegistered);
        Check(Evaluate(facts with { ProxyServerRegistered = Finding.Present }).Steps.First().Failure == Failure.ProxyServerRegistered);
        Check(Evaluate(facts with { ProxyServerRegistered = Finding.Unknown }).Disposition == Disposition.Indeterminate);
        Check(Evaluate(facts with { GuardianWorkloads = Finding.Present }, false).Steps.First().Failure == Failure.GuardianBusy);
        Check(Evaluate(facts with { DataBlocked = Finding.Present }).Steps.First().Failure == Failure.DataBlocked);
        Check(Evaluate(facts with { NestedMihomo = Finding.Present }).Steps.First().Failure == Failure.DataBlocked);
        Check(Evaluate(facts with { NestedMihomo = Finding.Present }, true, Removal.Mihomo).Steps.First().Failure == Failure.DataBlocked);
        Check(Evaluate(facts with { NestedMihomo = Finding.Present }, false, Removal.Mihomo).Steps.First().Failure == Failure.DataBlocked);
        Check(Evaluate(facts with { CleanupPending = Finding.Present }, false, Removal.Frp).Steps.First().Failure == Failure.DataBlocked);
        Check(Evaluate(facts with { CleanupPending = Finding.Present }, false).Steps.First().Failure == Failure.None);
        Check(Evaluate(facts with { CleanupPending = Finding.Unknown }, false, Removal.Frp).Disposition == Disposition.Indeterminate);
        Check(dataOnly.Selection.Engine == Removal.None);
        Check(dataOnly.Steps.Where(s => s.Action is ActionStep.Smb or ActionStep.Nginx or ActionStep.Frp or ActionStep.Mihomo)
            .All(s => s.Reach == Reach.Skipped));
        // With explicit component selection, all component guards and impact rules still apply.
        var result = Evaluate(facts, delete: true, Removal.All & ~Removal.Smb);
        Check(result.Disposition == Disposition.ExpectedRefusal && result.Steps.First().Failure == Failure.MissingOwnership);
        Check(result.Steps.Last().Reach == Reach.Blocked && result.Steps[1].Reach == Reach.Blocked);
        Check(result.Impacts.Count(i => i.Location == RootRole.Data && i.Effect == ImpactKind.Delete) == 4);
        Check(result.Impacts.Any(i => i.Effect == ImpactKind.SharedBackupRoot));
        Check(result.Impacts.Single(i => i.Resource == ResourceKind.Frp).Step == ActionStep.Frp);
        Check(result.Impacts.Any(i => i.Resource == ResourceKind.Share && i.Effect == ImpactKind.PartialTree));
        Check(result.Impacts.Any(i => i.Consumer == ResourceKind.Site && i.Effect == ImpactKind.LostReference && i.Phase == UsePhase.Reload));
        Check(result.Impacts.Count(i => i.Resource == ResourceKind.Job && i.Effect is ImpactKind.Retain or ImpactKind.Stop) == 2);
        Check(result.Impacts.SequenceEqual(Evaluate(facts with { Resources = facts.Resources.Reverse().ToArray() }, delete: true, Removal.All & ~Removal.Smb).Impacts));
        Check(Evaluate(facts with { ProgramShareConflict = Finding.Present }, delete: true, Removal.All).Steps.Single(s => s.Failure != Failure.None).Failure == Failure.ShareConflict);
        Check(Evaluate(facts with { CleanupProgram = Finding.Absent, MihomoRemnants = Finding.Absent }, delete: true, Removal.All & ~Removal.Smb).Steps.Single(s => s.Failure != Failure.None).Action == ActionStep.StopPlatform);
        Check(Evaluate(facts with { EngineHash = null }).Disposition == Disposition.Indeterminate);
        Check(Evaluate(facts with { InstallationId = ServerInstallationId.NewId() }).Impacts.Count == 0);
        var user = facts with
        {
            Target = target with { Mode = ServerInstallMode.LinuxUser }, Mode = ServerInstallMode.LinuxUser,
            EngineHash = UninstallRuleDigests.LinuxUserEngine,
            PersonalIdentityMatches = Finding.Present, ManifestInScope = Finding.Present,
            GuardianWorkloads = Finding.Absent, DataBlocked = Finding.Absent,
            Roots = [Root(RootRole.Data, "/d"), Root(RootRole.Config, "/cfg"), Root(RootRole.State, "/state"), Root(RootRole.Cache, "/cache")],
            Resources = [Ref(ResourceKind.Program, "/d/server"), Ref(ResourceKind.Program, "/d/bin/tool"),
                Ref(ResourceKind.PlatformDatabase, "/state/server/relaxkonos.db"), Ref(ResourceKind.Other, "/d/sibling")]
        };
        Check(Evaluate(user, false).Impacts.Count(i => i.Effect == ImpactKind.Delete) == 2);
        Check(Evaluate(user).Impacts.Count(i => i.Effect == ImpactKind.Delete) == 3);
        Check(Evaluate(user).Steps.All(s => s.Action is not (ActionStep.Smb or ActionStep.Mihomo)));
        Check(Evaluate(user with { ManifestInScope = Finding.Absent }).Steps.First().Failure == Failure.ScopeRejected);
        Check(Evaluate(user with { GuardianWorkloads = Finding.Present }, false).Steps.First().Failure == Failure.GuardianBusy);
        Check(Evaluate(user with { GuardianWorkloads = Finding.Unknown }).Disposition == Disposition.Indeterminate);
        var withAgent = user with
        {
            GuardianWorkloads = Finding.Present,
            Integrations = [new(ResourceKind.Guardian, Finding.Present, Finding.Present, Finding.Present)],
            Resources = [Ref(ResourceKind.Program, "/d/guardian/program"), Ref(ResourceKind.Credentials, "/d/guardian/ipc.secret")]
        };
        var journals = withAgent with { Resources = [
            Ref(ResourceKind.PlatformDatabase, "/d/guardian/state/script-claims.db"),
            Ref(ResourceKind.Credentials, "/d/guardian/state/script-claims.key"),
            Ref(ResourceKind.PlatformDatabase, "/state/server/event-alerts.db")] };
        var keepJournals = new UninstallPreviewRequest(user.Target,
            new(ServerDataRetention.Delete, Removal.None, SelectionOrigin.Guardian, true), 1);
        var kept = UninstallImpactEvaluator.Evaluate(keepJournals, journals);
        Check(UninstallImpactEvaluator.Evaluate(keepJournals, journals with { GuardianScriptsBusy = Finding.Present })
            .Steps.First().Failure == Failure.GuardianBusy);
        Check(Evaluate(user with { GuardianScriptsBusy = Finding.Present }, false).Steps.First().Failure == Failure.GuardianBusy);
        Check(Evaluate(user with { GuardianScriptsBusy = Finding.Unknown }).Disposition == Disposition.Indeterminate);
        Check(kept.Impacts.Any(i => i.Consumer == ResourceKind.Guardian && i.Resource == ResourceKind.PlatformDatabase &&
            i.Effect == ImpactKind.Retain && i.Location == RootRole.UserGuardian));
        Check(kept.Impacts.Any(i => i.Resource == ResourceKind.Credentials && i.Consumer == ResourceKind.Guardian &&
            i.Location == RootRole.UserGuardian && i.Effect == ImpactKind.Retain));
        Check(kept.Impacts.Any(i => i.Resource == ResourceKind.PlatformDatabase && i.Location == RootRole.State &&
            i.Effect == ImpactKind.Delete));
        Check(!UninstallImpactEvaluator.Evaluate(keepJournals, journals with { EngineHash = "unrecognized" })
            .Impacts.Any(i => (i.Resource is ResourceKind.PlatformDatabase or ResourceKind.Credentials) && i.Effect == ImpactKind.Retain));
        var retainedAgent = UninstallImpactEvaluator.Evaluate(new(user.Target,
            new(ServerDataRetention.Delete, Removal.None, SelectionOrigin.Guardian, true), 1), withAgent);
        Check(retainedAgent.Disposition == Disposition.Indeterminate &&
            retainedAgent.Impacts.Any(i => i.Resource == ResourceKind.Guardian && i.Effect == ImpactKind.Retain) &&
            !retainedAgent.Impacts.Any(i => i.Effect is ImpactKind.Stop or ImpactKind.Delete));
        Check(Evaluate(withAgent with { GuardianWorkloads = Finding.Absent }).Impacts.Count(i => i.Effect == ImpactKind.Delete) == 2);
        Check(Evaluate(user with { DataBlocked = Finding.Present }).Steps.First().Failure == Failure.DataBlocked);
        Check(Evaluate(user with { DataBlocked = Finding.Present }, false).Steps.First().Failure == Failure.None);
        Check(Evaluate(user with { ManifestInScope = Finding.Absent }, false).Steps.First().Failure == Failure.ScopeRejected);
        var uncertainManifest = Evaluate(user with { ManifestInScope = Finding.Unknown });
        Check(uncertainManifest.Disposition == Disposition.Indeterminate &&
            uncertainManifest.Steps.First().Failure == Failure.None &&
            uncertainManifest.Issues.Any(i => i.Code == "uninstall.manifest.unknown"));
        var privateData = user with { Resources = [Ref(ResourceKind.Credentials, "/cfg/secrets"),
            Ref(ResourceKind.Cache, "/cache"), Ref(ResourceKind.Audit, "/state/server/security-audit.db")] };
        var erase = Evaluate(privateData);
        Check(erase.Impacts.Any(i => i.Resource == ResourceKind.Credentials && i.Location == RootRole.Config
            && i.Severity == Severity.Critical && i.Effect == ImpactKind.Delete));
        Check(erase.Impacts.Any(i => i.Resource == ResourceKind.Cache && i.Location == RootRole.Cache && i.Effect == ImpactKind.Delete));
        Check(erase.Impacts.Any(i => i.Resource == ResourceKind.Audit && i.Location == RootRole.State && i.Effect == ImpactKind.Delete));
        Check(Evaluate(privateData, false).Impacts.Count(i => i.Effect == ImpactKind.Retain) == 3);
        var mounts = user with { MountedScopes = new HashSet<RootRole> { RootRole.UserBin, RootRole.State } };
        var keep = Evaluate(mounts, false);
        Check(keep.Disposition == Disposition.Indeterminate &&
            keep.Impacts.Single(i => i.Resource == ResourceKind.NestedMount) is
                { Location: RootRole.UserBin, Step: ActionStep.Integration, Severity: Severity.Critical });
        Check(Evaluate(mounts).Impacts.Any(i => i.Resource == ResourceKind.NestedMount
            && i.Location == RootRole.State && i.Step == ActionStep.Data && i.Effect == ImpactKind.Unknown));
        var windows = facts with
        {
            Target = target with { Mode = ServerInstallMode.WindowsUser }, Mode = ServerInstallMode.WindowsUser,
            LauncherHash = UninstallRuleDigests.WindowsLauncherLf,
            EngineHash = UninstallRuleDigests.WindowsEngineCrLf,
            Roots = [Root(RootRole.Data, "C:/Data"), Root(RootRole.Program, "C:/App")],
            Resources = [Ref(ResourceKind.PlatformDatabase, "c:/data/server/file")],
            PersonalIdentityMatches = Finding.Present, MihomoRemnants = Finding.Absent, Junction = LinkState.Expected
        };
        foreach (var sample in new[] { user, windows })
        {
            var runtime = Evaluate(sample with { Integrations =
                [new(ResourceKind.Server, Finding.Present, Finding.Present, Finding.Present)] }, false);
            var process = runtime.Impacts.Single(i => i.Resource == ResourceKind.Server);
            Check(process.Effect == ImpactKind.Stop && process.Step == ActionStep.StopPlatform);
            var stale = Evaluate(sample with { Integrations =
                [new(ResourceKind.Server, Finding.Present, Finding.Unknown, Finding.Present)] }, false);
            Check(stale.Impacts.Single(i => i.Resource == ResourceKind.Server).Effect == ImpactKind.Unknown);
        }
        var configured = windows with { WindowsConfiguration = new(true, true) };
        Check(Evaluate(configured, false).Impacts.Count(i => i.Effect is ImpactKind.CopyToData or ImpactKind.Replace) == 2);
        Check(Evaluate(configured with { DataBlocked = Finding.Present }).Steps.First().Failure == Failure.DataBlocked);
        Check(Evaluate(configured with { NestedMihomo = Finding.Present }).Steps.First().Failure == Failure.DataBlocked);
        Check(Evaluate(configured with { NestedMihomo = Finding.Present }, true, Removal.Mihomo).Steps.First().Failure == Failure.DataBlocked);
        Check(Evaluate(configured, false).Impacts.Any(i => i.Resource == ResourceKind.HostConfiguration
            && i.Effect == ImpactKind.Delete && i.Location == RootRole.Program));
        var system = configured with { Target = configured.Target with { Mode = ServerInstallMode.WindowsSystem },
            Mode = ServerInstallMode.WindowsSystem };
        foreach (var sample in new[] { configured, system })
        foreach (var delete in new[] { false, true })
        {
            Check(Evaluate(sample with { ManifestInScope = Finding.Absent }, delete).Steps.First().Failure == Failure.ScopeRejected);
            Check(Evaluate(sample with { ManifestInScope = Finding.Unknown }, delete).Issues.Any(i => i.Code == "uninstall.manifest.unknown"));
        }
        foreach (var purge in new[] { false, true })
            Check(Evaluate(system with { OfflineJobBlocked = Finding.Present }, purge).Steps.First().Failure == Failure.OfflineJobBlocked);
        foreach (var sample in new[] { facts, system })
        foreach (var purge in new[] { true, false })
        {
            var unverified = Evaluate(sample with { ProgramShareConflict = Finding.Unknown }, purge);
            Check(unverified.Disposition == Disposition.Indeterminate &&
                  unverified.Issues.Any(i => i.Code == "uninstall.share.unknown"));
            var dataConflict = Evaluate(sample with { DataShareConflict = Finding.Present }, purge);
            Check((dataConflict.Steps.First().Failure == Failure.ShareConflict) == purge);
            var explicitSmb = Evaluate(sample with { DataShareConflict = Finding.Present }, purge, Removal.Smb);
            Check(explicitSmb.Steps.First().Failure == Failure.ShareConflict);
            var dataUnknown = Evaluate(sample with { DataShareConflict = Finding.Unknown }, purge);
            Check(dataUnknown.Issues.Any(i => i.Code == "uninstall.share.unknown") == purge);
            var conflict = Evaluate(sample with { ProgramShareConflict = Finding.Present }, purge);
            Check(conflict.Steps.First().Failure == Failure.ShareConflict &&
                  conflict.Steps.Single(s => s.Action == ActionStep.StopPlatform).Reach == Reach.Blocked);
            Check(!Evaluate(sample with { ProgramShareConflict = Finding.Absent }, purge)
                .Issues.Any(i => i.Code == "uninstall.share.unknown"));
            foreach (var personalMode in new[] { user, windows })
                Check(!Evaluate(personalMode with { ProgramShareConflict = Finding.Unknown }, purge).Issues.Any(i => i.Code == "uninstall.share.unknown"));
            var scoped = Evaluate(sample, purge, Removal.Smb);
            if (sample.Mode == ServerInstallMode.WindowsSystem)
                Check(scoped.Disposition == Disposition.ExpectedRefusal &&
                      scoped.Steps.First() is { Action: ActionStep.Preflight, Failure: Failure.ShareReferencesUnknown } &&
                      scoped.Steps.Single(s => s.Action == ActionStep.StopPlatform).Reach == Reach.Blocked);
            else
                Check(scoped.Disposition == Disposition.Indeterminate && scoped.Steps.First().Failure == Failure.None &&
                      scoped.Issues.Any(i => i.Code == "uninstall.share.unknown"));
            Check(Evaluate(sample with { EngineHash = null }, purge, Removal.Smb).Disposition == Disposition.Indeterminate);
            Check(Evaluate(windows, purge, Removal.Smb).Steps.Single(s => s.Action == ActionStep.Smb).Reach == Reach.Skipped);
        }
        var windowsKeep = UninstallSelection.Local(ServerDataRetention.Delete) with { KeepGuardian = true };
        var windowsAgent = system with
        {
            GuardianWorkloads = Finding.Present, Integrations = withAgent.Integrations,
            Resources = [Ref(ResourceKind.Program, "C:/App/guardian-service/1/Agent.exe"),
                Ref(ResourceKind.Credentials, "C:/Data/GUARDIAN/guardian.json"),
                Ref(ResourceKind.PlatformDatabase, "C:/Data/server/relaxkonos.db")]
        };
        var handoff = UninstallImpactEvaluator.Evaluate(new(system.Target, windowsKeep, 1), windowsAgent);
        Check(UninstallImpactEvaluator.Evaluate(new(system.Target, windowsKeep, 1), windowsAgent with { GuardianScriptsBusy = Finding.Present })
            .Steps.First().Failure == Failure.GuardianBusy);
        Check(handoff.Disposition == Disposition.Indeterminate && handoff.Steps.First().Failure == Failure.None);
        Check(handoff.Impacts.Any(i => i.Resource == ResourceKind.Guardian && i.Effect == ImpactKind.Retain));
        Check(handoff.Impacts.Any(i => i.Resource == ResourceKind.Credentials && i.Consumer == ResourceKind.Guardian &&
            i.Location == RootRole.UserGuardian && i.Effect == ImpactKind.Retain));
        Check(handoff.Impacts.Any(i => i.Resource == ResourceKind.PlatformDatabase && i.Effect == ImpactKind.Delete));
        Check(!handoff.Impacts.Any(i => (i.Resource is ResourceKind.Credentials or ResourceKind.Program or ResourceKind.Guardian)
            && i.Effect == ImpactKind.Delete));
        Check(UninstallImpactEvaluator.Evaluate(new(windows.Target, windowsKeep, 1), windows).Steps.First().Failure == Failure.InvalidSelection);
        Check(UninstallImpactEvaluator.Evaluate(new(system.Target, windowsKeep with { Checked = Removal.Frp }, 1),
            windowsAgent).Steps.First().Failure == Failure.InvalidSelection);
        Check(Evaluate(system, false).Impacts.Count(i => i.Effect is ImpactKind.CopyToData or ImpactKind.Replace) == 2);
        Check(Evaluate(system with { ProxyServerRegistered = Finding.Present }, false).Steps.First().Failure == Failure.ProxyServerRegistered);
        Check(Evaluate(system with { GuardianWorkloads = Finding.Present }, false).Steps.First().Failure == Failure.GuardianBusy);
        Check(!Evaluate(system).Impacts.Any(i => i.Effect is ImpactKind.CopyToData or ImpactKind.Replace));
        Check(!Evaluate(system with { Payload = Finding.Absent }, false).Impacts.Any(i => i.Effect is ImpactKind.CopyToData or ImpactKind.Replace));
        Check(Evaluate(system with { WindowsConfiguration = new(null, true) }, false).Impacts
            .Single(i => i.Resource == ResourceKind.RetainedEnvironment).Effect == ImpactKind.Unknown);
        Check(Evaluate(windows, false).Impacts.Any(i => i.Effect == ImpactKind.Unlink));
        Check(Evaluate(windows, false).Impacts.All(i => i.Effect != ImpactKind.Delete));
        Check(Evaluate(windows).Steps.Single(s => s.Action == ActionStep.Smb).Reach == Reach.Skipped);
        Check(Evaluate(windows with { Junction = LinkState.Foreign }).Steps.Last().Reach == Reach.Blocked);
        Check(Evaluate(windows with { Payload = Finding.Absent }).Impacts.Single().Effect == ImpactKind.Delete);
        Check(Evaluate(windows with { PersonalIdentityMatches = Finding.Absent }).Impacts.Count == 0);
        Console.WriteLine("PASS: Target paths, database and backup, dependency timing, cleanup order and personal modes.");
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new InvalidOperationException($"Uninstall impact assertion failed at {line}.");
    }
}
