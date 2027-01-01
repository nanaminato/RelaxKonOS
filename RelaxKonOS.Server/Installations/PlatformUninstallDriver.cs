using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.ServerCenter;
using System.Text.Json;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Server.Stateless;
using Step = (bool Succeeded, string? ErrorCode, string? Message);

namespace RelaxKonOS.Server.Installations;

// Private pipes to the platform engine holding the deployment lock. Only the engine
// knows the manifest, process identities and exact deletion roots. Neither side
// interprets the other side's output as a path or a command to run.
internal sealed class PlatformUninstallDriver : IUninstallExecutionDriver
{
    private static readonly JsonSerializerOptions RetryJson = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };
    private readonly TextReader input;
    private readonly TextWriter output;
    private readonly DecoupledUninstallPlan plan;
    private readonly string guardian;
    private readonly Func<string?> inspectPurge;
    private string? stoppedRevision;
    private readonly string errorPrefix;
    private bool frozen;
    public bool PlatformDataDeletionAuthorized { get; private set; }
    private string? previousExecution;
    private OfflineBusinessRemoval? records;

    private PlatformUninstallDriver(DecoupledUninstallPlan plan, string guardian, TextReader input, TextWriter output,
        Func<string?> inspectPurge, bool system)
    {
        errorPrefix = system ? "uninstall.system_" : "uninstall.user_";
        this.plan = plan;
        this.guardian = guardian;
        this.inspectPurge = inspectPurge;
        this.input = input;
        this.output = output;
    }

    internal static int CheckBusiness(string[] args, TextWriter output)
    {
        if (args is not ["check-business-uninstall", var directory, var selection, "retain" or "delete", var name])
            return 64;
        ServerInstallMode? mode = name switch
        {
            "windowsSystem" when OperatingSystem.IsWindows() => ServerInstallMode.WindowsSystem,
            "windowsUser" when OperatingSystem.IsWindows() => ServerInstallMode.WindowsUser,
            "linuxSystem" when OperatingSystem.IsLinux() => ServerInstallMode.LinuxSystem,
            "linuxUser" when OperatingSystem.IsLinux() => ServerInstallMode.LinuxUser,
            _ => null
        };
        if (!mode.HasValue || !Path.IsPathFullyQualified(directory)) return 64;
        var purge = args[3] == "delete";
        var records = new OfflineBusinessRemoval(directory, selection, purge);
        var allowed = records.InspectForMode(mode.Value) != null && (!purge || records.ReviewPurge() != null);
        output.WriteLine(allowed ? "business-check-ok" : "business-check-blocked");
        return allowed ? 0 : 66;
    }

    internal static async Task<int> RunAsync(string[] args, TextReader input, TextWriter output, ServerInstallMode mode,
        Func<string, string?>? review = null, bool resumePlan = false)
    {
        var windows = mode is ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser;
        var system = mode is ServerInstallMode.LinuxSystem or ServerInstallMode.WindowsSystem;
        if (!Enum.IsDefined(mode) || args is not [var revision, var retention, var guardian, var data, var state, var components, var authorizations]
            || revision.Length != 64 || !revision.All(char.IsAsciiHexDigitLower)
            || retention is not ("retain" or "delete") || guardian is not ("absent" or "remove" or "keep")
            || (mode == ServerInstallMode.WindowsUser && guardian != "absent")
            || (components != "none" && (mode == ServerInstallMode.LinuxUser || guardian == "keep" ||
                !ManagedComponentCleanup.ValidSelection(components) ||
                components != string.Join(",", new[] { "smb", "nginx", "frp", "mihomo" }.Intersect(components.Split(',')))))
            || (authorizations != "none" && (!OfflineBusinessRemoval.ValidSelection(authorizations, mode) || resumePlan))
            || UninstallPlanCoordinator.MayOverlap(data, state, windows)) return 64;

        var directory = state + (windows ? @"\server" : "/server");
        var removal = authorizations == "none" ? null :
            new OfflineBusinessRemoval(directory, authorizations, retention == "delete");
        var grants = removal?.InspectForMode(mode);
        if (removal != null && grants == null) return 66;
        var business = grants?.Select(g => g.Resource).ToArray() ?? [];
        var coordinator = new UninstallPlanCoordinator();
        var selection = new DecoupledUninstallSelection(true, retention == "delete",
            guardian == "remove" ? ["guardian"] : [], [], business, business);
        var guardianService = windows ? "RelaxKonOSGuardian"
            : system ? "relaxkonos-guardian.service" : data + "/guardian/program";
        var inventory = new UninstallHostInventory(revision, windows, mode == ServerInstallMode.LinuxUser ? data + "/server" : data, state,
            guardian == "absent" ? [] : [new("guardian", guardianService, "relaxkonos.guardian", false, [])],
            [], grants?.Select(g => new UninstallBusinessDataDescriptor(g.Resource, removal!.ResourcePath(g),
                g.Git != null ? "relaxkonos.git" : g.Nginx != null ? "relaxkonos.webservers" : g.Inbound != null ? "relaxkonos.proxy-server" : g.Certificate != null ? "relaxkonos.certificates" : g.Compose != null ? "relaxkonos.docker" : g.Backup != null || g.Deployment != null ? "relaxkonos.application-deployments" : g.Tunnel != null ? "relaxkonos.tunnels" : g.Proxy == null ? "relaxkonos.browser" : "relaxkonos.proxy",
                g.Revision, g.Revision, false, true, [])).ToArray() ?? [], [], []);
        var plan = coordinator.BuildPlan(selection, inventory, removal);
        if (!plan.CanExecute) return 66;
        // The privileged engine dispatches one indivisible maintenance request.
        // Its nested plan owns per-component checks and partial failure receipts.
        // Do not invent a verified host inventory for resources this process cannot inspect.
        if (components != "none")
            plan = plan with { Selection = plan.Selection with { RemoveComponents = ["batch." + components] } };
        UninstallExecutionReceipt? previous = null;
        if (resumePlan)
        {
            // Only the bootstrapper holding the deployment lock can authorize a
            // resume. It rechecks the local authorization before acknowledging freeze.
            var programReview = retention == "delete" && guardian != "keep";
            if (components is not ("mihomo" or "smb" or "smb,mihomo") && !(programReview && components == "none") ||
                mode == ServerInstallMode.WindowsUser && components is not ("mihomo" or "none"))
                return 64;
            var line = await input.ReadLineAsync();
            if (line is not { Length: > 0 and <= 16384 }) return 66;
            try { previous = JsonSerializer.Deserialize<UninstallExecutionReceipt>(line, RetryJson); }
            catch (JsonException) { return 66; }
            if (previous is not { Succeeded: false, RecoveryMaterialPreserved: true, PlanId: { Length: 38 } id,
                Completed: not null, Failed: [{ Status: UninstallStepStatus.Failed } failure], NotExecuted: not null } ||
                previous.Completed.Any(row => row == null || row.ErrorCode != null) ||
                previous.NotExecuted.Any(row => row == null || row.ErrorCode != null || row.Message != null) ||
                !id.StartsWith("uplan-", StringComparison.Ordinal) || !id[6..].All(char.IsAsciiHexDigitLower) ||
                previous.PlanRevision != revision) return 66;
            var verification = components != "none" && failure.Stage == UninstallExecutionStage.VerifyComponentReceipts &&
                failure.ErrorCode == (system ? "uninstall.system_verify-components_failed" : "uninstall.user_verify-components_failed") &&
                failure.TargetId == "batch." + components &&
                previous.Completed is [_, _, _, { Stage: UninstallExecutionStage.ProcessExplicitComponents }];
            // Only this refusal proves the engine never received approval for
            // the first program removal. Never replay partial filesystem work.
            var refused = programReview && failure is { Stage: UninstallExecutionStage.RemovePrograms,
                ErrorCode: var error } && error == (system ? "uninstall.system_purge_drift" : "uninstall.user_purge_drift") &&
                failure.TargetId == (guardian == "remove" ? "executor.guardian" : "platform.binaries") &&
                (components == "none" ? previous.Completed is [_, _, _] :
                    previous.Completed is [_, _, _, { Stage: UninstallExecutionStage.ProcessExplicitComponents },
                        { Stage: UninstallExecutionStage.VerifyComponentReceipts }]);
            if (!verification && !refused) return 66;
            plan = plan with { PlanId = id };
        }
        var driver = new PlatformUninstallDriver(plan, guardian, input, output,
            removal != null ? removal.ReviewPurge : () => (review ?? InspectPurge)(directory), system)
            { records = removal };
        if (previous != null) driver.previousExecution = JsonSerializer.Serialize(previous);
        // Bind the pipe to the selection before the first stop. Serialize here,
        // while the release directory is still present.
        await output.WriteLineAsync("plan " + JsonSerializer.Serialize(new
        {
            planId = plan.PlanId, revision, retention, guardian, components, businessTargets = business
        }));
        await output.FlushAsync();
        UninstallExecutionReceipt receipt;
        try { receipt = await coordinator.ExecuteAsync(plan, driver, previous); }
        catch (InvalidDataException) when (previous != null) { return 66; }
        await output.WriteLineAsync("receipt " + JsonSerializer.Serialize(receipt));
        await output.FlushAsync();
        return receipt.Succeeded ? 0 : 66;
    }

    private static string? InspectPurge(string directory)
    {
        var review = UninstallPlanCoordinator.ReviewPlatformPurge(directory);
        return review.CanExecute ? review.PlanRevision : null;
    }

    // Core can checkpoint SQLite as it exits. Compare the quiescent snapshot,
    // and keep the loaded inspector available after its own files are gone.
    private async Task<Step> RemoveAsync(string step, CancellationToken ct)
    {
        if (!plan.Selection.RemovePlatformData) return await ApplyAsync(step, ct);
        if (await RequestAsync(step, ct) != step + " ready")
            return (false, errorPrefix + step + "_failed", "The local engine did not confirm the removal scope.");
        if (stoppedRevision == null || inspectPurge() != stoppedRevision)
        {
            await RequestAsync(step + " denied", ct);
            return (false, errorPrefix + "purge_drift", "Data changed or purge is no longer safe.");
        }
        if (step == "data") PlatformDataDeletionAuthorized = true;
        return await RequestAsync(step + " approved", ct) == step + " ok" ? (true, null, null)
            : (false, errorPrefix + step + "_failed", "The local engine did not confirm removal.");
    }

    private async Task<string?> RequestAsync(string step, CancellationToken ct)
    {
        await output.WriteLineAsync(step);
        await output.FlushAsync(ct);
        return await input.ReadLineAsync(ct);
    }

    private async Task<Step> ApplyAsync(string step, CancellationToken ct) =>
        await RequestAsync(step, ct) == step + " ok" ? (true, null, null)
            : (false, errorPrefix + step + "_failed", "The local engine did not confirm this step.");

    async Task<Step> IUninstallExecutionDriver.FreezeConflictingWritesAsync(string planId, CancellationToken ct)
    {
        if (planId != plan.PlanId || frozen) throw new InvalidDataException();
        var outcome = await ApplyAsync("freeze", ct);
        frozen = outcome.Succeeded;
        return outcome;
    }

    Task<bool> IUninstallExecutionDriver.VerifyExecutionEvidenceAsync(DecoupledUninstallPlan current,
        UninstallExecutionReceipt? prior, CancellationToken ct) =>
        Task.FromResult(frozen && ReferenceEquals(plan, current) &&
            (prior == null ? previousExecution == null : JsonSerializer.Serialize(prior) == previousExecution));

    async Task<string> IUninstallExecutionDriver.ReadCurrentHostRevisionAsync(CancellationToken ct)
    {
        if (await RequestAsync("revision", ct) != "revision " + plan.PlanRevision) return "unverified";
        if (records != null && records.Inspect(true) == null) return "unverified";
        if (plan.Selection.RemovePlatformData && (stoppedRevision = inspectPurge()) == null) return "unverified";
        return plan.PlanRevision;
    }

    Task<Step> IUninstallExecutionDriver.VerifyRetainedIndependenceAsync(DecoupledUninstallPlan current, CancellationToken ct) =>
        ReferenceEquals(current, plan) ? ApplyAsync("independence", ct) : throw new InvalidDataException();

    Task<Step> IUninstallExecutionDriver.RemoveIndependentExecutorAsync(string id, CancellationToken ct) =>
        guardian == "remove" && id == "guardian" ? RemoveAsync("guardian", ct) : throw new InvalidDataException();

    Task<Step> IUninstallExecutionDriver.RemovePlatformBinariesAsync(CancellationToken ct) => RemoveAsync("programs", ct);

    Task<Step> IUninstallExecutionDriver.CleanPlatformDataAsync(CancellationToken ct) =>
        plan.Selection.RemovePlatformData ? RemoveAsync("data", ct) : throw new InvalidDataException();

    Task<Step> IUninstallExecutionDriver.RemoveComponentAsync(string id, CancellationToken ct) =>
        plan.Selection.RemoveComponents is [var target] && target == id
            ? RemoveAsync("components", ct) : throw new InvalidDataException();

    Task<Step> IUninstallExecutionDriver.VerifyComponentReceiptAsync(string id, CancellationToken ct) =>
        plan.Selection.RemoveComponents is [var target] && target == id
            ? ApplyAsync("verify-components", ct) : throw new InvalidDataException();

    async Task<Step> IUninstallExecutionDriver.DestroyBusinessDataAsync(string id, CancellationToken ct)
    {
        if (!frozen || records == null || !plan.Selection.DestroyBusinessDataIds.Contains(id) ||
            !plan.Selection.ConfirmedBusinessDataIds.Contains(id)) throw new InvalidDataException();
        var step = id == BookmarkRemovalReview.Target ? "bookmarks" : id;
        if (await RequestAsync(step, ct) != step + " ok" || !records.Apply(id, stoppedRevision, ct))
            return records.GitRemovalUncertain
                ? (false, errorPrefix + "git_removal_uncertain", "Check the Git ledger and the original removal receipt before retrying.")
                : records.DeploymentRemovalUncertain
                ? (false, errorPrefix + "deployment_removal_uncertain", "Check the retained deployment receipt and secret publication before retrying.")
                : records.NginxRemovalUncertain
                ? (false, errorPrefix + "nginx_removal_uncertain", "Check the retained directory and removal receipt before retrying.")
                : records.InboundRemovalUncertain
                ? (false, errorPrefix + "inbound_removal_uncertain", "Check the protected inbound ledger and receipt before retrying.")
                : records.CertificateRemovalUncertain
                ? (false, errorPrefix + "certificate_removal_uncertain", "Check certificate material and the receipt before retrying.")
                : records.SourceRemovalUncertain
                ? (false, errorPrefix + "source_removal_uncertain", "Check the project files and receipt before retrying.")
                : records.AuditIncomplete
                ? (false, errorPrefix + "business_audit_incomplete", "Removal committed. Check the record receipt and audit.")
                : (false, errorPrefix + "business_conflict", "The selected records could not be removed.");
        // A committed row remains completed even if the next target is now unsafe.
        if (plan.Selection.RemovePlatformData) stoppedRevision = inspectPurge();
        return (true, null, null);
    }
}
