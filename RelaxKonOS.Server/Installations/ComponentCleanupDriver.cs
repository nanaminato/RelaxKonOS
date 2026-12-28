using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Protocol.Privileged;
using Step = (bool Succeeded, string? ErrorCode, string? Message);

namespace RelaxKonOS.Server.Installations;

// Private adapter for a single authorized local maintenance command. It does not
// accept a plan, receipt or executable name supplied over the wire. Component
// managers must still verify ownership, dependencies and the native state.
internal sealed class ComponentCleanupDriver : IUninstallExecutionDriver
{
    public bool PlatformDataDeletionAuthorized => false;
    private readonly (string Name, Func<CancellationToken, Task<string?>> Execute)[] steps;
    private readonly Func<bool>? recheck;
    private readonly Guid operation = Guid.NewGuid();
    private readonly string path;
    private readonly DirectoryInfo directory;
    private readonly PinnedDirectoryReader pinned;
    private readonly string transaction;
    private readonly DecoupledUninstallPlan plan;
    private readonly byte[] intent;
    private readonly List<ComponentCleanupResult> results = [];
    private string intentStamp = "";
    private (string Stamp, byte[] Bytes) checkpoint;
    private bool uncertain;
    private int verified;

    internal ComponentCleanupDriver((string Name, Func<CancellationToken, Task<string?>> Execute)[] actions,
        string receiptPath, Func<bool>? recheck)
    {
        steps = actions.ToArray();
        var names = steps.Select(s => s.Name).ToArray();
        if (names.Any(n => string.IsNullOrWhiteSpace(n) || n.Contains(',')) ||
            !ManagedComponentCleanup.ValidSelection(string.Join(',', names)))
            throw new ArgumentException("Invalid cleanup steps.", nameof(actions));
        this.recheck = recheck;
        path = Path.GetFullPath(receiptPath);
        directory = new DirectoryInfo(Path.GetDirectoryName(path)!);
        for (var item = directory; item != null; item = item.Parent)
            if (item.LinkTarget != null || item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Unsafe cleanup receipt directory.");
        if (OperatingSystem.IsWindows()) directory.Create();
        else Directory.CreateDirectory(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(directory.Parent!.FullName);
        pinned = new PinnedDirectoryReader([directory.FullName]);
        transaction = Path.Combine(directory.FullName, "pending-transaction.json");

        // Only the local intent is in scope here. No authority over program or data roots.
        var selection = new DecoupledUninstallSelection(false, false, [], Array.AsReadOnly(names), [], []);
        plan = new(operation.ToString("D"), Revision(), DateTimeOffset.UtcNow, selection, [], [], []);
        intent = JsonSerializer.SerializeToUtf8Bytes(new { OperationId = operation, Components = names, plan.PlanRevision });
    }

    private string Revision() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        operation, path, directory = pinned.IdentifyDirectory(directory.FullName), components = steps.Select(s => s.Name)
    })));

    internal async Task<ComponentCleanupReceipt> ExecuteAsync(CancellationToken ct)
    {
        var execution = await new UninstallPlanCoordinator().ExecuteAsync(plan, this, cancellationToken: ct);
        var success = execution.Succeeded && verified == steps.Length && results.All(r => r.Succeeded);
        if (execution.Succeeded != success) throw new InvalidDataException("Component receipt sequence incomplete.");
        var receipt = new ComponentCleanupReceipt(operation, success, results.ToArray(), execution);
        checkpoint = await PublishAsync(receipt, checkpoint);
        await VerifyAsync(checkpoint);
        if (!uncertain)
        {
            File.Delete(transaction);
            if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(directory.FullName);
        }
        return receipt;
    }

    async Task<Step> IUninstallExecutionDriver.FreezeConflictingWritesAsync(string planId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (planId != plan.PlanId) throw new InvalidDataException();
        WriteNew(transaction, intent);
        intentStamp = pinned.Identify(transaction);
        if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(directory.FullName);
        checkpoint = await PublishAsync(new(operation, false, [], null));
        return (true, null, null);
    }

    async Task<bool> IUninstallExecutionDriver.VerifyExecutionEvidenceAsync(DecoupledUninstallPlan current,
        UninstallExecutionReceipt? prior, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await VerifyAsync(checkpoint);
        return ReferenceEquals(current, plan) && prior == null && results.Count == 0 && verified == 0;
    }

    Task<string> IUninstallExecutionDriver.ReadCurrentHostRevisionAsync(CancellationToken ct) =>
        Task.FromResult(Revision());

    Task<Step> IUninstallExecutionDriver.VerifyRetainedIndependenceAsync(DecoupledUninstallPlan current, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!ReferenceEquals(current, plan) || current.Selection is not
            { RemovePlatformBinaries: false, RemovePlatformData: false, RemoveIndependentExecutors.Count: 0,
              DestroyBusinessDataIds.Count: 0, ConfirmedBusinessDataIds.Count: 0 } ||
            !current.Selection.RemoveComponents.SequenceEqual(steps.Select(s => s.Name), StringComparer.Ordinal))
            throw new InvalidDataException();
        return Task.FromResult<Step>(recheck?.Invoke() == false
            ? (false, "deployment.component_ownership_missing", null) : (true, null, null));
    }

    async Task<Step> IUninstallExecutionDriver.RemoveComponentAsync(string componentId, CancellationToken ct)
    {
        await VerifyAsync(checkpoint);
        if (verified != results.Count || verified >= steps.Length || steps[verified].Name != componentId ||
            Revision() != plan.PlanRevision) throw new InvalidDataException();
        ct.ThrowIfCancellationRequested();
        string? problem;
        try { problem = await steps[verified].Execute(ct); }
        catch (Exception)
        {
            uncertain = true;
            problem = "deployment.component_cleanup_failed";
        }
        var succeeded = string.IsNullOrEmpty(problem);
        results.Add(new(componentId, succeeded, problem));
        // Checkpoint even after cancellation. No partial receipt can authorize outer uninstall.
        await VerifyAsync(checkpoint);
        checkpoint = await PublishAsync(new(operation, false, results.ToArray(), null), checkpoint);
        return (succeeded, problem, null);
    }

    async Task<Step> IUninstallExecutionDriver.VerifyComponentReceiptAsync(string componentId, CancellationToken ct)
    {
        await VerifyAsync(checkpoint);
        if (verified + 1 != results.Count || !results[verified].Succeeded || results[verified].Component != componentId)
            throw new InvalidDataException();
        verified++;
        return (true, null, null);
    }

    Task<Step> IUninstallExecutionDriver.DestroyBusinessDataAsync(string id, CancellationToken ct) => throw new InvalidOperationException();
    Task<Step> IUninstallExecutionDriver.RemoveIndependentExecutorAsync(string id, CancellationToken ct) => throw new InvalidOperationException();
    Task<Step> IUninstallExecutionDriver.RemovePlatformBinariesAsync(CancellationToken ct) => throw new InvalidOperationException();
    Task<Step> IUninstallExecutionDriver.CleanPlatformDataAsync(CancellationToken ct) => throw new InvalidOperationException();

    // The native operation might already have run. Never repair a changed checkpoint
    // by overwriting it, even if the next step would otherwise be safe to attempt.
    private async Task VerifyAsync((string Stamp, byte[] Bytes) checkpoint)
    {
        await VerifyFileAsync(path, checkpoint.Stamp, checkpoint.Bytes);
        await VerifyFileAsync(transaction, intentStamp, intent);
    }

    private async Task VerifyFileAsync(string file, string stamp, byte[] bytes)
    {
        var stored = await pinned.ReadPinnedAsync(file, bytes.Length, CancellationToken.None);
        if (stored.PathStamp != stamp || !stored.Bytes.Span.SequenceEqual(bytes) || pinned.Identify(file) != stamp)
            throw new IOException("Component cleanup evidence changed.");
    }

    private async Task<(string Stamp, byte[] Bytes)> PublishAsync(ComponentCleanupReceipt current,
        (string Stamp, byte[] Bytes)? previous = null)
    {
        var temporary = Path.Combine(directory.FullName, $".cleanup-{Guid.NewGuid():N}.tmp");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(current);
        await VerifyFileAsync(transaction, intentStamp, intent);
        WriteNew(temporary, bytes);
        var stamp = pinned.Identify(temporary);
        await VerifyFileAsync(temporary, stamp, bytes);
        if (previous is { } prior) await VerifyAsync(prior);
        else await VerifyFileAsync(transaction, intentStamp, intent);
        File.Move(temporary, path, overwrite: true);
        if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(directory.FullName);
        return (stamp, bytes);
    }

    private static void WriteNew(string file, byte[] bytes)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(file, options);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }
}
