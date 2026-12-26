using System.Text.Json;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Server.Stateless;
using Step = (bool Succeeded, string? ErrorCode, string? Message);

namespace RelaxKonOS.Server.Installations;

// Private pipes to the Linux user engine holding launcher.lock. Only the engine
// knows the manifest, process identities and exact deletion roots. Neither side
// interprets the other side's output as a path or a command to run.
internal sealed class LinuxUserUninstallDriver : IUninstallExecutionDriver
{
    private readonly TextReader input;
    private readonly TextWriter output;
    private readonly DecoupledUninstallPlan plan;
    private readonly string guardian;
    private bool frozen;

    private LinuxUserUninstallDriver(DecoupledUninstallPlan plan, string guardian, TextReader input, TextWriter output)
    {
        this.plan = plan;
        this.guardian = guardian;
        this.input = input;
        this.output = output;
    }

    internal static async Task<int> RunAsync(string[] args, TextReader input, TextWriter output)
    {
        if (args is not [var revision, var retention, var guardian, var data, var state]
            || revision.Length != 64 || !revision.All(char.IsAsciiHexDigitLower)
            || retention is not ("retain" or "delete") || guardian is not ("absent" or "remove" or "keep")
            || !Root(data) || !Root(state) || data == state
            || data.StartsWith(state + "/", StringComparison.Ordinal)
            || state.StartsWith(data + "/", StringComparison.Ordinal)) return 64;

        var coordinator = new UninstallPlanCoordinator();
        var selection = new DecoupledUninstallSelection(true, retention == "delete",
            guardian == "remove" ? ["guardian"] : [], [], [], []);
        var inventory = new UninstallHostInventory(revision, false, data + "/server", state,
            guardian == "absent" ? [] : [new("guardian", data + "/guardian/program", "relaxkonos.guardian", false, [])],
            [], [], [], []);
        var plan = coordinator.BuildPlan(selection, inventory);
        if (!plan.CanExecute) return 66;
        var driver = new LinuxUserUninstallDriver(plan, guardian, input, output);
        // Bind the pipe to the selection before the first stop. Serialize here,
        // while the release directory is still present.
        await output.WriteLineAsync("plan " + JsonSerializer.Serialize(new
        {
            planId = plan.PlanId, revision, retention, guardian
        }));
        await output.FlushAsync();
        var receipt = await coordinator.ExecuteAsync(plan, driver);
        await output.WriteLineAsync("receipt " + JsonSerializer.Serialize(receipt));
        await output.FlushAsync();
        return receipt.Succeeded ? 0 : 66;

        static bool Root(string path) => path.StartsWith('/') && !path.Contains('\\') && !path.Any(char.IsControl)
            && path[1..].Split('/').All(part => part is not ("" or "." or ".."));
    }

    private async Task<string?> RequestAsync(string step, CancellationToken ct)
    {
        await output.WriteLineAsync(step);
        await output.FlushAsync(ct);
        return await input.ReadLineAsync(ct);
    }

    private async Task<Step> ApplyAsync(string step, CancellationToken ct) =>
        await RequestAsync(step, ct) == step + " ok" ? (true, null, null)
            : (false, "uninstall.user_" + step + "_failed", "The local engine did not confirm this step.");

    async Task<Step> IUninstallExecutionDriver.FreezeConflictingWritesAsync(string planId, CancellationToken ct)
    {
        if (planId != plan.PlanId || frozen) throw new InvalidDataException();
        var outcome = await ApplyAsync("freeze", ct);
        frozen = outcome.Succeeded;
        return outcome;
    }

    Task<bool> IUninstallExecutionDriver.VerifyExecutionEvidenceAsync(DecoupledUninstallPlan current,
        UninstallExecutionReceipt? prior, CancellationToken ct) =>
        Task.FromResult(frozen && ReferenceEquals(plan, current) && prior == null);

    async Task<string> IUninstallExecutionDriver.ReadCurrentHostRevisionAsync(CancellationToken ct) =>
        await RequestAsync("revision", ct) == "revision " + plan.PlanRevision ? plan.PlanRevision : "unverified";

    Task<Step> IUninstallExecutionDriver.VerifyRetainedIndependenceAsync(DecoupledUninstallPlan current, CancellationToken ct) =>
        ReferenceEquals(current, plan) ? ApplyAsync("independence", ct) : throw new InvalidDataException();

    Task<Step> IUninstallExecutionDriver.RemoveIndependentExecutorAsync(string id, CancellationToken ct) =>
        guardian == "remove" && id == "guardian" ? ApplyAsync("guardian", ct) : throw new InvalidDataException();

    Task<Step> IUninstallExecutionDriver.RemovePlatformBinariesAsync(CancellationToken ct) => ApplyAsync("programs", ct);

    Task<Step> IUninstallExecutionDriver.CleanPlatformDataAsync(CancellationToken ct) =>
        plan.Selection.RemovePlatformData ? ApplyAsync("data", ct) : throw new InvalidDataException();

    Task<Step> IUninstallExecutionDriver.RemoveComponentAsync(string id, CancellationToken ct) => throw new InvalidOperationException();
    Task<Step> IUninstallExecutionDriver.VerifyComponentReceiptAsync(string id, CancellationToken ct) => throw new InvalidOperationException();
    Task<Step> IUninstallExecutionDriver.DestroyBusinessDataAsync(string id, CancellationToken ct) => throw new InvalidOperationException();
}
