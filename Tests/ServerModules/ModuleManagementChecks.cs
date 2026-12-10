using RelaxKonOS.ServerModules.Packaging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Startup;

internal static class ModuleManagementChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-data", "module-management-" + Guid.NewGuid().ToString("N"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["ModuleManagement:Authority"] = "managed" }).Build();
        static void Error(Action action, string code)
        {
            try { action(); }
            catch (ModuleManagementException ex) when (ex.Code == code) { return; }
            throw new Exception("Expected " + code);
        }
        var inventory = new[]
        {
            new ServerModuleDto("base", true, [], [], ["dependent"], []),
            new ServerModuleDto("dependent", true, [], ["base"], [], []),
            new ServerModuleDto("durable", true, [], [], [], ["unresolved"]),
        };
        // The store is tested with the real compiled set; synthetic members below only exercise
        // dependency admission and do not become a startup module registration.
        try
        {
            var externalRoot = Path.Combine(root, "external-layout");
            var external = new ConfigurationBuilder().AddConfiguration(configuration).AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ModuleManagement:DefaultDisabledModules:0"] = RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId,
            }).Build();
            using (var store = new ModuleManagementStore(external, externalRoot))
            {
                var module = RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId;
                check(store.Writable && !store.DesiredIds.Contains(module), "managed installation seeds the external layout in the disabled state");
                var facts = store.DesiredIds.Select(id => new ServerModuleDto(id, true, [], [], [], []))
                    .Append(new ServerModuleDto(module, false, [], [], [], [])).ToArray();
                var request = new ServerModulePlanRequest(store.ServiceId, ServerModuleAction.Enable, [module],
                    [.. store.DesiredIds, module], store.Revision, "enable-external-layout");
                var missing = facts.Select(fact => fact.Id == module ? fact with { Packaging = "independent" } : fact).ToArray();
                var blocked = store.Preview("actor", request with { IdempotencyKey = "enable-before-install" }, missing);
                check(blocked.BlockedBy.Any(blocker => blocker.ProblemCode == "module-package-install-required")
                    && !store.Admissions(awaitingExternalPackage: true).Single(action => action.Action == ServerModuleAction.Enable).Allowed,
                    "an external module cannot be enabled before its execution package is installed");
                var plan = store.Preview("actor", request, facts);
                Error(() => store.Apply("actor", plan.PlanId, missing), "module-package-install-required");
                store.Apply("actor", plan.PlanId, facts);
            }
            using (var restarted = new ModuleManagementStore(external, externalRoot))
                check(restarted.DesiredIds.Contains(RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId),
                    "a managed enable survives restart despite the external layout default");

            var lockRoot = Path.Combine(root, "startup-lock");
            using (var running = ModuleManagementStore.StartHost(configuration, lockRoot))
            {
                var marker = ModulePackageStartupGuard.PathFor(lockRoot);
                var before = File.ReadAllBytes(marker);
                var rejected = false;
                try { using var competing = ModuleManagementStore.StartHost(configuration, lockRoot); }
                catch (IOException) { rejected = true; }
                check(rejected && File.ReadAllBytes(marker).SequenceEqual(before),
                    "a competing host cannot replace the package startup marker while the owner holds host.lock");
                ModulePackageStartupGuard.Complete(lockRoot);
            }
            Guid planId; Guid operationId; string service;
            using (var store = new ModuleManagementStore(configuration, root))
            {
                service = store.ServiceId;
                var all = RelaxKonOS.Server.Startup.ServerModules.Create(configuration).EnabledIds.Order(StringComparer.Ordinal).ToArray();
                var facts = all.Select(id => new ServerModuleDto(id, true, [], [], [], [])).ToArray();
                var target = all.Where(id => id != RelaxKonOS.Server.Startup.ServerModules.GitId).ToArray();
                var request = new ServerModulePlanRequest(service, ServerModuleAction.Disable, [RelaxKonOS.Server.Startup.ServerModules.GitId], target, store.Revision, "one");
                var plan = store.Preview("actor", request, facts);
                planId = plan.PlanId;
                check(plan.RestartRequired && plan.BlockedBy.Count == 0, "management exact-set preview freezes restart impact");
                check(store.Preview("actor", request, facts).PlanId == planId, "management preview is idempotent");
                Error(() => store.Preview("actor", request with { ModuleIds = [RelaxKonOS.Server.Startup.ServerModules.ProxyId] }, facts), "module-idempotency-conflict");
                Error(() => store.Apply("other", planId, facts), "module-plan-not-found");
                var stale = store.Preview("actor", request with { IdempotencyKey = "stale" }, facts);
                var operation = store.Apply("actor", planId, facts);
                foreach (var wire in new[] { "0", "\"0\"", "\"disable\"" })
                {
                    var invalidWire = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(request, RelaxKonOsJsonOptions.Default))!.AsObject();
                    invalidWire["action"] = System.Text.Json.Nodes.JsonNode.Parse(wire);
                    try { System.Text.Json.JsonSerializer.Deserialize<ServerModulePlanRequest>(invalidWire.ToJsonString(), RelaxKonOsJsonOptions.Default); throw new Exception("Accepted enum alias"); }
                    catch (System.Text.Json.JsonException) { check(true, "module action wire rejects numeric or noncanonical alias " + wire); }
                }
                operationId = operation.OperationId;
                check(operation.State == ServerModuleOperationState.AwaitingRestart && !store.DesiredIds.Contains(RelaxKonOS.Server.Startup.ServerModules.GitId),
                    "management atomically persists desired set and awaiting-restart receipt");
                check(store.Apply("actor", planId, facts).OperationId == operationId, "management lost apply reply recovers the original receipt");
                Error(() => store.Apply("actor", stale.PlanId, facts), "module-revision-conflict");
                check(store.Operations("other", null, 0, 25).Items.Count == 0, "management history isolates actors");
                check(store.Operations("actor", RelaxKonOS.Server.Startup.ServerModules.GitId, 0, 1).Items.Count == 1, "management history filters by module");
                var invalid = new ServerModulePlanRequest(service, ServerModuleAction.Disable, ["base"], ["dependent"], store.Revision, "dependency");
                var rejected = store.Preview("actor", invalid, inventory);
                check(rejected.BlockedBy.Any(x => x.ProblemCode == "module-dependency-blocked")
                    && rejected.BlockedBy.Any(x => x.ProblemCode == "module-recovery-blocked"), "management dependency and durable work block invalid exact sets");
            }
            using (var restarted = new ModuleManagementStore(configuration, root))
            {
                check(restarted.ServiceId == service && restarted.Operation("actor", operationId).PlanId == planId,
                    "management identity and operation survive a host restart");
                restarted.VerifyStartup(restarted.DesiredIds);
                check(restarted.Operation("actor", operationId).State == ServerModuleOperationState.Succeeded,
                    "management verifies original effective target after restart");
                File.AppendAllText(Path.Combine(root, "data", "module-management", "state.json"), " ");
                Error(() => _ = restarted.Revision, "module-revision-conflict");
                check(true, "management external state edits invalidate running-process previews");
            }
            var readonlyRoot = Path.Combine(root, "readonly");
            var dependencyRoot = Path.Combine(root, "desktop-dependencies");
            var installId = Guid.NewGuid();
            using (var guarded = new ModuleManagementStore(configuration, dependencyRoot))
            {
                var enabled = guarded.DesiredIds.ToArray();
                var facts = enabled.Select(id => new ServerModuleDto(id, true, [], [], [], [])).ToArray();
                var disable = new ServerModulePlanRequest(guarded.ServiceId, ServerModuleAction.Disable,
                    [RelaxKonOS.Server.Startup.ServerModules.GitId], enabled.Where(id => id != RelaxKonOS.Server.Startup.ServerModules.GitId).ToArray(), guarded.Revision, "before-claim");
                var original = guarded.Preview("operator", disable, facts);
                guarded.RegisterDesktopDependency("owner", installId, "fixture.editor", [RelaxKonOS.Server.Startup.ServerModules.GitId], facts);
                guarded.RegisterDesktopDependency("owner", installId, "fixture.editor", [RelaxKonOS.Server.Startup.ServerModules.GitId], facts);
                Error(() => guarded.Apply("operator", original.PlanId, facts), "module-desktop-dependency-blocked");
                check(true, "a desktop dependency registered after preview blocks apply");
            }
            try
            {
                ModulePackageMaintenanceCommand.RemoveInstalledOffline(dependencyRoot, RelaxKonOS.Server.Startup.ServerModules.GitId);
                throw new InvalidOperationException("Expected offline module removal to respect the desktop dependency.");
            }
            catch (RelaxKonOS.ServerModules.Packaging.ModulePackageException error) when (error.ProblemCode == "module-desktop-dependency-blocked")
            {
                check(true, "offline module removal respects the persisted desktop dependency");
            }
            using (var guarded = new ModuleManagementStore(configuration, dependencyRoot))
            {
                var enabled = guarded.DesiredIds.ToArray();
                var facts = enabled.Select(id => new ServerModuleDto(id, true, [], [], [], [])).ToArray();
                var disable = new ServerModulePlanRequest(guarded.ServiceId, ServerModuleAction.Disable,
                    [RelaxKonOS.Server.Startup.ServerModules.GitId], enabled.Where(id => id != RelaxKonOS.Server.Startup.ServerModules.GitId).ToArray(), guarded.Revision, "after-restart");
                guarded.ReleaseDesktopDependency("other", installId);
                check(guarded.Preview("operator", disable, facts).BlockedBy.Any(item =>
                    item.ProblemCode == "module-desktop-dependency-blocked" && item.ModuleId == RelaxKonOS.Server.Startup.ServerModules.GitId),
                    "desktop dependency survives restart and cannot be released by another actor");
                guarded.ReleaseDesktopDependency("owner", installId);
                check(guarded.Preview("operator", disable with { IdempotencyKey = "after-release" }, facts).BlockedBy.Count == 0,
                    "removing the owning desktop dependency restores module disable eligibility");
            }
            using var readOnly = new ModuleManagementStore(new ConfigurationBuilder().Build(), readonlyRoot);
            check(readOnly.Admissions().All(x => !x.Allowed), "deployment-owned configuration exposes no writable action");
            var conflicting = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["ModuleManagement:Authority"] = "managed", ["Modules:Git:Enabled"] = "false" }).Build();
            try { using var _ = new ModuleManagementStore(conflicting, Path.Combine(root, "conflict")); throw new Exception("Accepted competing authorities"); }
            catch (InvalidOperationException) { check(true, "management refuses competing configuration authorities"); }
        }
        finally { Directory.Delete(root, true); }
    }
}
