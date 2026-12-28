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
    private readonly TextReader input;
    private readonly TextWriter output;
    private readonly DecoupledUninstallPlan plan;
    private readonly string guardian;
    private readonly Func<string?> inspectPurge;
    private string? stoppedRevision;
    private readonly string errorPrefix;
    private bool frozen;
    private string? previousExecution;
    private OfflineBookmarkRemoval? bookmarks;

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

    internal static async Task<int> RunAsync(string[] args, TextReader input, TextWriter output, ServerInstallMode mode,
        Func<string, string?>? review = null, bool resumeComponentVerification = false)
    {
        var windows = mode is ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser;
        var system = mode is ServerInstallMode.LinuxSystem or ServerInstallMode.WindowsSystem;
        if (!Enum.IsDefined(mode) || args is not [var revision, var retention, var guardian, var data, var state, var components, var bookmarkAuthorization]
            || revision.Length != 64 || !revision.All(char.IsAsciiHexDigitLower)
            || retention is not ("retain" or "delete") || guardian is not ("absent" or "remove" or "keep")
            || (mode == ServerInstallMode.WindowsUser && guardian != "absent")
            || (components != "none" && (mode == ServerInstallMode.LinuxUser || guardian == "keep" ||
                !ManagedComponentCleanup.ValidSelection(components) ||
                components != string.Join(",", new[] { "smb", "nginx", "frp", "mihomo" }.Intersect(components.Split(',')))))
            || (bookmarkAuthorization != "none" && (!BrowserApiRoutes.IsUninstallAuthorizationId(bookmarkAuthorization) || resumeComponentVerification))
            || UninstallPlanCoordinator.MayOverlap(data, state, windows)) return 64;

        var directory = state + (windows ? @"\server" : "/server");
        var removal = bookmarkAuthorization == "none" ? null :
            new OfflineBookmarkRemoval(directory, bookmarkAuthorization, retention == "delete");
        var grant = removal?.Inspect(false);
        if (removal != null && grant == null) return 66;
        string[] business = grant == null ? [] : [OfflineBookmarkRemoval.Target];
        var coordinator = new UninstallPlanCoordinator();
        var selection = new DecoupledUninstallSelection(true, retention == "delete",
            guardian == "remove" ? ["guardian"] : [], [], business, business);
        var guardianService = windows ? "RelaxKonOSGuardian"
            : system ? "relaxkonos-guardian.service" : data + "/guardian/program";
        var inventory = new UninstallHostInventory(revision, windows, mode == ServerInstallMode.LinuxUser ? data + "/server" : data, state,
            guardian == "absent" ? [] : [new("guardian", guardianService, "relaxkonos.guardian", false, [])],
            [], grant == null ? [] : [new(OfflineBookmarkRemoval.Target, removal!.DatabasePath,
                "relaxkonos.browser", grant.Inventory.Revision, grant.Inventory.Revision, false, true, [])], [], []);
        var plan = coordinator.BuildPlan(selection, inventory);
        if (!plan.CanExecute) return 66;
        // The privileged engine dispatches one indivisible maintenance request.
        // Its nested plan owns per-component checks and partial failure receipts.
        // Do not invent a verified host inventory for resources this process cannot inspect.
        if (components != "none")
            plan = plan with { Selection = plan.Selection with { RemoveComponents = ["batch." + components] } };
        UninstallExecutionReceipt? previous = null;
        if (resumeComponentVerification)
        {
            // Only the bootstrapper holding the deployment lock can authorize a
            // resume. It rechecks the local authorization before acknowledging freeze.
            if (mode == ServerInstallMode.LinuxUser || components is not ("mihomo" or "smb" or "smb,mihomo") ||
                mode == ServerInstallMode.WindowsUser && components != "mihomo")
                return 64;
            var line = await input.ReadLineAsync();
            if (line is not { Length: > 0 and <= 16384 }) return 66;
            try { previous = JsonSerializer.Deserialize<UninstallExecutionReceipt>(line); }
            catch (JsonException) { return 66; }
            if (previous is not { Succeeded: false, RecoveryMaterialPreserved: true, PlanId: { Length: 38 } id,
                Completed: [_, _, _, { Stage: UninstallExecutionStage.ProcessExplicitComponents }],
                Failed: [{ Stage: UninstallExecutionStage.VerifyComponentReceipts }], NotExecuted: not null } ||
                !id.StartsWith("uplan-", StringComparison.Ordinal) || !id[6..].All(char.IsAsciiHexDigitLower) ||
                previous.PlanRevision != revision) return 66;
            plan = plan with { PlanId = id };
        }
        var driver = new PlatformUninstallDriver(plan, guardian, input, output,
            removal != null ? removal.ReviewPurge : () => (review ?? InspectPurge)(directory), system)
            { bookmarks = removal };
        if (previous != null) driver.previousExecution = JsonSerializer.Serialize(previous);
        // Bind the pipe to the selection before the first stop. Serialize here,
        // while the release directory is still present.
        await output.WriteLineAsync("plan " + JsonSerializer.Serialize(new
        {
            planId = plan.PlanId, revision, retention, guardian, components, bookmarkAuthorization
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
        if (bookmarks != null && bookmarks.Inspect(true) == null) return "unverified";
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
        if (!frozen || bookmarks == null || id != OfflineBookmarkRemoval.Target ||
            plan.Selection.DestroyBusinessDataIds is not [OfflineBookmarkRemoval.Target] ||
            plan.Selection.ConfirmedBusinessDataIds is not [OfflineBookmarkRemoval.Target])
            throw new InvalidDataException();
        if (await RequestAsync("bookmarks", ct) != "bookmarks ok" || !bookmarks.Apply(stoppedRevision, ct))
            return (false, errorPrefix + "bookmarks_conflict", "The selected bookmarks could not be removed.");
        // The deletion has committed. Preserve that fact even when a changed
        // non-bookmark ledger now requires refusing the following removal.
        if (plan.Selection.RemovePlatformData) stoppedRevision = inspectPurge();
        return (true, null, null);
    }
}
