using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

namespace RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;

internal static class UninstallImpactEvaluator
{
    public static UninstallReport Evaluate(UninstallPreviewRequest request, UninstallEvidence evidence)
    {
        var target = request.Target;
        var mode = target.Mode;
        var windows = mode is ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser;
        var personal = mode == ServerInstallMode.WindowsUser;
        var user = mode == ServerInstallMode.LinuxUser;
        var keepGuardian = !personal && request.Selection.KeepGuardian;
        var delete = request.Selection.Retention == ServerDataRetention.Delete;
        var plan = UninstallSelection.Inspect(mode, request.Selection.Retention, request.Selection.RequestComponents(mode), true);
        var rules = UninstallRules.Resolve(target.Entry, mode, evidence.LauncherHash, evidence.EngineHash, evidence.Source);
        var issues = new HashSet<ObservationIssue>();
        var steps = new List<PreviewStep>();
        var impacts = new List<ResourceImpact>();
        var blocked = false;
        var unknown = false;
        var coverage = evidence.Observation.Outcome;
        void Gap(string code, bool key = false)
        {
            issues.Add(new("uninstall", code, true));
            unknown |= key;
        }
        void Step(ActionStep action, Failure failure = Failure.None, bool skip = false)
        {
            var reach = skip ? Reach.Skipped : blocked ? Reach.Blocked :
                action == ActionStep.Preflight ? Reach.Applicable : Reach.Conditional;
            steps.Add(new(action, reach, skip || blocked ? Failure.None : failure));
            if (failure != Failure.None && !skip && !blocked)
            {
                blocked = true;
                issues.Add(new("uninstall", "uninstall." + failure, false));
            }
        }
        UninstallReport Result() => new(plan,
            coverage == ObservationOutcome.Complete && issues.Any(i => i.Retryable) ? ObservationOutcome.Partial : coverage,
            blocked ? Disposition.ExpectedRefusal : unknown || keepGuardian ? Disposition.Indeterminate : Disposition.Conditional,
            steps, impacts.OrderBy(i => i.Step).ThenBy(i => i.Resource).ThenBy(i => i.Consumer).ThenBy(i => i.Phase)
                .ThenBy(i => i.Location).ThenBy(i => i.Effect).ThenBy(i => i.Basis).ThenBy(i => i.Severity).ToArray(),
            issues.OrderBy(i => i.SourceId, StringComparer.Ordinal).ThenBy(i => i.Code, StringComparer.Ordinal)
                .ThenBy(i => i.Retryable).ToArray());

        if (target != evidence.Target || evidence.Mode is { } actual && actual != mode ||
            target.InstallationId is { } expected && evidence.InstallationId is { } observed && expected != observed)
        {
            coverage = ObservationOutcome.Unavailable;
            Step(ActionStep.Preflight, Failure.IdentityChanged);
            return Result();
        }
        foreach (var source in evidence.Observation.Sources) issues.UnionWith(source.Issues);
        if (coverage is ObservationOutcome.Unavailable or ObservationOutcome.Unsupported || rules.Id == "unsupported")
        {
            if (rules.Id == "unsupported") coverage = ObservationOutcome.Unsupported;
            Gap("uninstall.unavailable", true);
            return Result();
        }
        if (!rules.Known) Gap("uninstall.rules.unknown", true);
        if (evidence.Mode is null || !ServerInstallationId.IsValid(evidence.InstallationId)
            || !ServerInstallationId.IsValid(target.InstallationId)) Gap("uninstall.identity.unknown", true);
        if (evidence.Installed == Finding.Unknown || evidence.Engine == Finding.Unknown) Gap("uninstall.installation.unknown", true);
        if (!evidence.ReferenceInventoryComplete) Gap("uninstall.references.partial");
        if ((user || personal) && evidence.PersonalIdentityMatches == Finding.Unknown)
            Gap("uninstall.account.unknown", true);
        if (evidence.ManifestInScope == Finding.Unknown) Gap("uninstall.manifest.unknown", true);
        var system = !user && !personal;
        var shareConflict = evidence.ProgramShareConflict;
        var inspectShareData = delete || system && plan.Engine.HasFlag(Removal.Smb);
        if (inspectShareData && shareConflict != Finding.Present && evidence.DataShareConflict != Finding.Absent)
            shareConflict = evidence.DataShareConflict;
        if (system && evidence.ProxyServerRegistered == Finding.Unknown) Gap("uninstall.service.unknown", true);
        if (system && evidence.OfflineJobBlocked == Finding.Unknown) Gap("uninstall.service.unknown", true);
        var checksGuardian = mode != ServerInstallMode.WindowsUser;
        // Independence remains a preflight question. It does not change which
        // verified files the keep selection excludes from a successful purge.
        if (keepGuardian) Gap("uninstall.guardian.independence");
        if (checksGuardian && (evidence.GuardianWorkloads == Finding.Unknown || evidence.GuardianScriptsBusy == Finding.Unknown)) Gap("uninstall.service.unknown", true);
        var cleanComponents = !user && plan.Engine != Removal.None;
        if (cleanComponents && evidence.CleanupPending == Finding.Unknown) Gap("uninstall.ownership.unknown", true);
        if (delete && evidence.DataBlocked == Finding.Unknown) Gap("uninstall.ownership.unknown", true);
        var inspectMihomo = !user && plan.Engine.HasFlag(Removal.Mihomo);
        var keepNested = !user && (delete || inspectMihomo);
        if (inspectMihomo && evidence.MihomoRemnants == Finding.Unknown) Gap("uninstall.mihomo.unknown", true);
        if (keepNested && evidence.NestedMihomo == Finding.Unknown) Gap("uninstall.ownership.unknown", true);
        if (!user && evidence.Payload == Finding.Unknown) Gap("uninstall.payload.unknown", true);

        var preflight = plan.Error != SelectionError.None || request.Selection.KeepGuardian && (personal || request.Selection.Checked != Removal.None) ? Failure.InvalidSelection :
            (user || personal) && evidence.PersonalIdentityMatches == Finding.Absent ? Failure.PersonalIdentity :
            evidence.Installed == Finding.Absent ? Failure.NotInstalled :
            evidence.Engine == Finding.Absent ? Failure.NoEngine :
            !rules.Known ? Failure.None :
            mode == ServerInstallMode.LinuxSystem && evidence.Payload == Finding.Absent ? Failure.UnrecognizedPayload :
            evidence.ManifestInScope == Finding.Absent ? Failure.ScopeRejected :
            system && shareConflict == Finding.Present ? Failure.ShareConflict :
            mode == ServerInstallMode.WindowsSystem && plan.Engine.HasFlag(Removal.Smb) ? Failure.ShareReferencesUnknown :
            system && evidence.OfflineJobBlocked == Finding.Present ? Failure.OfflineJobBlocked :
            system && evidence.ProxyServerRegistered == Finding.Present ? Failure.ProxyServerRegistered :
            checksGuardian && (evidence.GuardianScriptsBusy == Finding.Present ||
                !keepGuardian && evidence.GuardianWorkloads == Finding.Present) ? Failure.GuardianBusy :
            cleanComponents && evidence.CleanupPending == Finding.Present ? Failure.DataBlocked :
            delete && evidence.DataBlocked == Finding.Present ? Failure.DataBlocked :
            keepNested && evidence.NestedMihomo == Finding.Present ? Failure.DataBlocked :
            inspectMihomo && evidence.MihomoRemnants == Finding.Present ? Failure.MissingOwnership : Failure.None;
        Step(ActionStep.Preflight, preflight);
        if (preflight == Failure.PersonalIdentity || (user || personal) && evidence.PersonalIdentityMatches != Finding.Present)
            return Result();

        var cleanup = plan.Engine != Removal.None;
        if (cleanup && evidence.CleanupProgram == Finding.Unknown) Gap("uninstall.cleanup.unknown");
        Step(ActionStep.StopPlatform, rules.Known && cleanup && evidence.CleanupProgram == Finding.Absent
            ? Failure.NoCleanupProgram : Failure.None);
        if (!user)
        {
            var smb = (plan.Engine & ~plan.Skipped).HasFlag(Removal.Smb);
            // The unprivileged Linux preview cannot attest to the private
            // Samba view, reserved includes or the maintenance ledgers.
            if (mode == ServerInstallMode.LinuxSystem && smb ||
                system && (!smb || !rules.Known) && shareConflict == Finding.Unknown)
                Gap("uninstall.share.unknown", true);
            Step(ActionStep.Smb, skip: !smb);
            Step(ActionStep.Nginx, skip: !plan.Engine.HasFlag(Removal.Nginx));
            Step(ActionStep.Frp, skip: !plan.Engine.HasFlag(Removal.Frp));
            Step(ActionStep.Mihomo, skip: !inspectMihomo);
        }
        if (windows && evidence.Junction is LinkState.Unknown or LinkState.Broken) Gap("uninstall.junction.unknown");
        Step(ActionStep.Integration, rules.Known && windows && evidence.Payload == Finding.Present &&
            evidence.Junction == LinkState.Foreign ? Failure.ForeignLink : Failure.None);
        Step(ActionStep.Data);

        foreach (var integration in evidence.Integrations ?? [])
        {
            if (integration.Installed == Finding.Absent) continue;
            if (integration.Installed != Finding.Present || integration.Associated != Finding.Present)
            {
                Gap("uninstall.integration.unverified", mode == ServerInstallMode.LinuxSystem &&
                    integration.Kind is ResourceKind.DockerWatch or ResourceKind.GuardianWatch or ResourceKind.TunnelWatch or ResourceKind.ProxyExpiry);
                impacts.Add(new(integration.Kind, null, null, ImpactKind.Unknown, Severity.Unknown,
                    ActionStep.Integration, UsePhase.Restart, Basis.Unverified));
                continue;
            }
            if (keepGuardian && integration.Kind == ResourceKind.Guardian)
            {
                impacts.Add(new(integration.Kind, null, RootRole.UserGuardian, ImpactKind.Retain, Severity.High,
                    ActionStep.Integration, UsePhase.Current, Basis.Rule));
                continue;
            }
            var scheduled = integration.Kind is ResourceKind.CertificateRenewal or ResourceKind.PostgreSqlSchedule or ResourceKind.SubscriptionRefresh
                or ResourceKind.CertificateRenewalService or ResourceKind.SubscriptionRefreshService;
            if (integration.Running == Finding.Present)
                impacts.Add(new(integration.Kind, null, null, ImpactKind.Stop, Severity.High,
                    integration.Kind is ResourceKind.Helper or ResourceKind.ProxyExpiry ||
                    integration.Kind is not (ResourceKind.DockerWatch or ResourceKind.GuardianWatch or ResourceKind.TunnelWatch) && !scheduled && !cleanup && !user && !personal
                        ? ActionStep.Integration : ActionStep.StopPlatform,
                    UsePhase.Current, Basis.Rule));
            else if (integration.Running == Finding.Unknown && integration.Kind != ResourceKind.Startup)
                Gap("uninstall.service.unknown");
            // A per-user PID record is not a service registration.
            if (user || personal && integration.Kind == ResourceKind.Server) continue;
            impacts.Add(new(integration.Kind, null, null, ImpactKind.Delete, Severity.High,
                ActionStep.Integration, scheduled ? UsePhase.Schedule : UsePhase.Restart, Basis.Rule));
        }

        var roots = new Dictionary<RootRole, PathFact>();
        foreach (var group in evidence.Roots.GroupBy(r => r.Role))
        {
            if (group.Count() != 1) { Gap("uninstall.root.ambiguous", true); continue; }
            var path = group.Single().Path;
            roots.Add(group.Key, path);
            if (ImpactPaths.Problem(path, windows) is var problem && problem != PathProblem.None)
                Gap("uninstall.root." + problem, true);
        }
        RootRole[] required = user ? [RootRole.Data, RootRole.Config, RootRole.State, RootRole.Cache] :
            [RootRole.Program, RootRole.Data];
        if (required.Any(role => !roots.ContainsKey(role))) Gap("uninstall.root.missing", true);
        foreach (var a in required)
        foreach (var b in required.Where(b => b > a))
            if (roots.TryGetValue(a, out var x) && roots.TryGetValue(b, out var y) &&
                ImpactPaths.Compare(x, y, windows).Relation != PathRelation.Separate)
                Gap("uninstall.root.overlap");

        var removals = new List<(RootRole Role, PathFact Path, ActionStep Step)>();
        if (user)
        {
            if (roots.TryGetValue(RootRole.Data, out var data))
            {
                removals.Add((RootRole.UserServer, data.Child("server"), ActionStep.Integration));
                removals.Add((RootRole.UserBin, data.Child("bin"), ActionStep.Integration));
                var agent = data.Child("guardian");
                if (!keepGuardian) removals.Add(delete ? (RootRole.UserGuardian, agent, ActionStep.Data)
                    : (RootRole.UserGuardianProgram, agent.Child("program"), ActionStep.Integration));
            }
            if (delete)
                foreach (var role in required.Where(r => r != RootRole.Data))
                    if (roots.TryGetValue(role, out var path)) removals.Add((role, path, ActionStep.Data));
        }
        else
        {
            if (roots.TryGetValue(RootRole.Program, out var program) && evidence.Payload == Finding.Present)
                removals.Add((RootRole.Program, program, ActionStep.Integration));
            if (delete && roots.TryGetValue(RootRole.Data, out var data)) removals.Add((RootRole.Data, data, ActionStep.Data));
            if (!delete && mode == ServerInstallMode.LinuxSystem && !keepGuardian && roots.TryGetValue(RootRole.Data, out var systemData))
                removals.Add((RootRole.UserGuardianProgram, systemData.Child("guardian").Child("program"), ActionStep.Integration));
            if (windows && evidence.Junction == LinkState.Expected && evidence.Payload == Finding.Present)
                impacts.Add(new(ResourceKind.Program, null, RootRole.Program, ImpactKind.Unlink,
                    Severity.Information, ActionStep.Integration, UsePhase.Current, Basis.Rule));
        }

        foreach (var removal in removals)
        {
            if (evidence.MountedScopes?.Contains(removal.Role) != true) continue;
            Gap("uninstall.root.mount", true);
            impacts.Add(new(ResourceKind.NestedMount, null, removal.Role, ImpactKind.Unknown,
                Severity.Critical, removal.Step, UsePhase.Current, Basis.Observed));
        }

        void FileImpact(ResourceKind kind, bool? present, ImpactKind effect, RootRole? location = null)
        {
            if (present == false) return;
            if (present is null || effect == ImpactKind.Unknown)
            {
                Gap("uninstall.deployment.unknown", true);
                effect = ImpactKind.Unknown;
            }
            impacts.Add(new(kind, null, location, effect,
                effect == ImpactKind.Unknown ? Severity.Unknown : effect == ImpactKind.Retain ? Severity.Information :
                kind is ResourceKind.HostConfiguration or ResourceKind.RetainedEnvironment ? Severity.Critical : Severity.High,
                location == RootRole.Data && delete ? ActionStep.Data : ActionStep.Integration,
                UsePhase.Restart, effect == ImpactKind.Unknown ? Basis.Unverified : Basis.Rule));
        }

        if (windows && evidence.WindowsConfiguration is { } config)
        {
            bool? copying = delete || evidence.Payload == Finding.Absent || config.Source == false
                ? false : evidence.Payload == Finding.Present ? config.Source : null;
            FileImpact(ResourceKind.HostConfiguration, config.Source, evidence.Payload switch
            {
                Finding.Present => ImpactKind.Delete, Finding.Absent => ImpactKind.Retain, _ => ImpactKind.Unknown
            }, RootRole.Program);
            if (copying == true)
                FileImpact(ResourceKind.HostConfiguration, true, ImpactKind.CopyToData, RootRole.Data);
            FileImpact(ResourceKind.RetainedEnvironment, config.Retained, delete ? ImpactKind.Delete :
                copying switch { true => ImpactKind.Replace, false => ImpactKind.Retain, null => ImpactKind.Unknown },
                RootRole.Data);
        }
        if (mode == ServerInstallMode.LinuxSystem && evidence.Deployment is { } deployment)
        {

            FileImpact(ResourceKind.HostConfiguration, deployment.Server, ImpactKind.Delete);
            FileImpact(ResourceKind.GuardianConfiguration, deployment.Guardian, keepGuardian ? ImpactKind.Retain : ImpactKind.Delete);
            FileImpact(ResourceKind.HelperConfiguration, deployment.Helper, ImpactKind.Delete);
            FileImpact(ResourceKind.HelperTools, deployment.Tools, ImpactKind.Delete);
            FileImpact(ResourceKind.SudoPolicy, deployment.Policy, ImpactKind.Delete);
            FileImpact(ResourceKind.PamPolicy, deployment.Pam, deployment.PamManaged switch
            {
                true => ImpactKind.Delete, false => ImpactKind.Retain, null => ImpactKind.Unknown
            });
            if (!delete && deployment.Server == true)
                FileImpact(ResourceKind.HostConfiguration, true, ImpactKind.CopyToData, RootRole.Data);
            FileImpact(ResourceKind.RetainedEnvironment, deployment.Retained, delete ? ImpactKind.Delete :
                deployment.Server switch { true => ImpactKind.Replace, false => ImpactKind.Retain, null => ImpactKind.Unknown },
                RootRole.Data);
        }

        if (evidence.Resources.Count > 256 || evidence.ReferencesTruncated) Gap("uninstall.references.truncated", true);
        if (evidence.UnverifiedResources is { Count: > 0 } unverified)
        {
            Gap("uninstall.reference.unverified");
            foreach (var kind in unverified)
                impacts.Add(new(kind, null, null, ImpactKind.Unknown, Severity.Unknown, ActionStep.Data,
                    UsePhase.Current, Basis.Unverified));
        }
        foreach (var reference in evidence.Resources.OrderBy(r => r.Resource).ThenBy(r => r.Consumer)
                     .ThenBy(r => r.Phase).ThenBy(r => r.ManagedComponent).ThenBy(r => r.PlatformExecutor)
                     .ThenBy(r => r.Basis).ThenBy(r => r.Target.Kind).ThenBy(r => r.Target.Logical, StringComparer.Ordinal)
                     .ThenBy(r => r.Target.Physical, StringComparer.Ordinal).ThenBy(r => r.Target.Volume, StringComparer.Ordinal).Take(256))
        {
            void Add(ImpactKind kind, Severity level, ActionStep step, RootRole? location, Basis basis = Basis.Rule) =>
                impacts.Add(new(reference.Resource, reference.Consumer, location, kind, level, step, reference.Phase, basis));
            var uncertain = reference.Basis != Basis.Observed || ImpactPaths.Problem(reference.Target, windows) != PathProblem.None;
            if (uncertain) Gap("uninstall.reference.unverified");
            if (reference.PlatformExecutor && reference.Basis == Basis.Observed)
                Add(ImpactKind.Stop, reference.Phase == UsePhase.Schedule ? Severity.Critical : Severity.High, ActionStep.StopPlatform, null);
            var componentStep = reference.ManagedComponent switch
            {
                Removal.Smb => ActionStep.Smb,
                Removal.Frp => ActionStep.Frp,
                Removal.Nginx => ActionStep.Nginx,
                _ => (ActionStep?)null
            };
            var selected = componentStep.HasValue && (plan.Engine & ~plan.Skipped).HasFlag(reference.ManagedComponent);
            if (selected && reference.Basis == Basis.Observed)
                Add(ImpactKind.Delete, Severity.High, componentStep!.Value, null);
            var hit = selected;
            foreach (var removal in removals)
            {
                if (keepGuardian && !user)
                {
                    var retained = removal.Role switch
                    {
                        RootRole.Data => removal.Path.Child("guardian"),
                        RootRole.Program when windows => removal.Path.Child("guardian-service"),
                        _ => null
                    };
                    if (retained is not null &&
                        ImpactPaths.Compare(retained, reference.Target, windows).Relation is PathRelation.Same or PathRelation.Contains)
                        continue;
                }
                var relation = ImpactPaths.Compare(removal.Path, reference.Target, windows);
                if (relation.Relation == PathRelation.Unknown)
                {
                    Gap("uninstall.path." + relation.Problem);
                    uncertain = true;
                    continue;
                }
                if (relation.Relation == PathRelation.Separate || reference.Basis != Basis.Observed) continue;
                hit = true;
                var level = reference.Resource switch
                {
                    ResourceKind.PostgreSql or ResourceKind.MySql or ResourceKind.DatabaseBackup or ResourceKind.PlatformDatabase
                        or ResourceKind.Credentials or ResourceKind.Certificate => Severity.Critical,
                    ResourceKind.Audit or ResourceKind.Index => Severity.Medium,
                    ResourceKind.Program => Severity.Information,
                    _ => Severity.High
                };
                if (relation.Relation == PathRelation.Inside)
                    Add(ImpactKind.PartialTree, level, removal.Step, removal.Role);
                else
                {
                    Add(ImpactKind.Delete, level, removal.Step, removal.Role);
                    if (reference.Consumer is not null) Add(ImpactKind.LostReference, level, removal.Step, removal.Role);
                }
            }
            if (!hit && reference.Resource is ResourceKind.Frp or ResourceKind.Nginx or ResourceKind.Share &&
                reference.ManagedComponent == Removal.None && cleanup)
            {
                uncertain = true;
                Gap("uninstall.ownership.unknown");
            }
            var retainedAgentData = keepGuardian && roots.TryGetValue(RootRole.Data, out var dataRoot) &&
                ImpactPaths.Compare(dataRoot.Child("guardian"), reference.Target, windows).Relation
                    is PathRelation.Same or PathRelation.Contains;
            if (uncertain || !hit && (unknown || keepGuardian && !retainedAgentData || !rules.Known ||
                !user && evidence.Payload == Finding.Unknown))
                Add(ImpactKind.Unknown, Severity.Unknown, ActionStep.Data, null, Basis.Unverified);
            else if (!hit && retainedAgentData && reference.Resource is ResourceKind.PlatformDatabase or ResourceKind.Credentials)
                impacts.Add(new(reference.Resource, reference.Consumer ?? ResourceKind.Guardian, RootRole.UserGuardian,
                    ImpactKind.Retain, Severity.Information, ActionStep.Data, reference.Phase, Basis.Rule));
            else if (!hit) Add(ImpactKind.Retain, Severity.Information, ActionStep.Data, null);
        }
        foreach (var removal in removals)
        {
            var deleted = impacts.Where(i => i.Location == removal.Role && i.Effect == ImpactKind.Delete).Select(i => i.Resource).ToArray();
            if (deleted.Contains(ResourceKind.DatabaseBackup) && deleted.Any(k => k is ResourceKind.PostgreSql or ResourceKind.MySql))
                impacts.Add(new(ResourceKind.DatabaseBackup, null, removal.Role, ImpactKind.SharedBackupRoot,
                    Severity.Critical, removal.Step, UsePhase.Recovery, Basis.Rule));
        }
        return Result();
    }
}
