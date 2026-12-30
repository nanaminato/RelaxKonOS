using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class PrivilegedOperationExecutor
{
    private const string NginxReloadReceiptDirectory = "/var/lib/relaxkonos-nginx-reloads";
    private static readonly SemaphoreSlim NginxServiceGate = new(1, 1);
    private sealed record NginxReloadRecord(Guid OperationId, bool Completed, bool Failed = false, NginxSystemServiceAction? Action = null);

    private static async Task<PrivilegedOperationResult> ConfirmNginxServiceIdleAsync()
    {
        if (!OperatingSystem.IsLinux()) return Fail(69, PrivilegedProblemCode.UnsupportedOperation, "Linux is required");
        if (!NginxServiceGate.Wait(0)) return UnknownReload();
        try { return await CheckNginxJobsAsync(); }
        finally { NginxServiceGate.Release(); }
    }

    private static async Task<PrivilegedOperationResult> CheckNginxJobsAsync()
    {
        var jobs = await RunFixedCommandWithOutputAsync("/usr/bin/systemctl",
            ["list-jobs", "--no-legend", "--no-pager", "nginx.service"], "Nginx service jobs could not be read");
        return jobs is { Success: true, OutputBase64: "" } ? new PrivilegedOperationResult(true) : UnknownReload();
    }

    private static Task<PrivilegedOperationResult> RunTrackedNginxLifecycleAsync(Guid? operationId, NginxSystemServiceAction? action) =>
        action is NginxSystemServiceAction.Start or NginxSystemServiceAction.Stop or NginxSystemServiceAction.Restart
            ? RunTrackedNginxServiceAsync(operationId, action)
            : Task.FromResult(Fail(65, PrivilegedProblemCode.InvalidRequest, "A start, stop or restart action is required"));

    private static async Task<PrivilegedOperationResult> RunTrackedNginxServiceAsync(Guid? operationId, NginxSystemServiceAction? action = null)
    {
        if (!OperatingSystem.IsLinux()) return Fail(69, PrivilegedProblemCode.UnsupportedOperation, "Linux is required");
        if (operationId is not Guid id || id == Guid.Empty) return Fail(65, PrivilegedProblemCode.InvalidRequest, "A Nginx operation ID is required");
        var path = ReloadReceiptPath(id);
        await NginxServiceGate.WaitAsync();
        try
        {
            EnsureNginxReceiptDirectory();
            try { WriteReloadRecord(path, new NginxReloadRecord(id, false, Action: action), overwrite: false); }
            catch (IOException) when (File.Exists(path))
            {
                // An accepted ID is read-only, even after Helper restart.
                return AsExecutionResult(QueryNginxServiceReceipt(id, action));
            }

            if (action is NginxSystemServiceAction.Start or NginxSystemServiceAction.Restart)
            {
                var enabled = await RunFixedCommandWithOutputAsync("/usr/bin/systemctl", ["enable", "nginx.service"], "Nginx enable failed");
                if (!enabled.Success) return UnknownReload();
            }
            var command = action?.ToString().ToLowerInvariant() ?? "reload";
            var result = await RunFixedCommandWithOutputAsync("/usr/bin/systemctl", [command, "nginx.service"], "Nginx service job failed");
            // Only systemctl's result for the specific job is terminal evidence.
            if (!result.Success && !IsConfirmedServiceFailure(result)) return UnknownReload();
            WriteReloadRecord(path, new NginxReloadRecord(id, true, Failed: !result.Success, Action: action), overwrite: true);
            return AsExecutionResult(new PrivilegedOperationResult(true, NginxReloadReceipt: new NginxNativeReloadReceipt(id, result.Success)));
        }
        catch (Exception error) when (ReloadRecordError(error))
        {
            return UnknownReload();
        }
        finally { NginxServiceGate.Release(); }
    }

    [SupportedOSPlatform("linux")]
    private static void EnsureNginxReceiptDirectory()
    {
        RuntimeSourceStore.RequireNoLinks(NginxReloadReceiptDirectory);
        Directory.CreateDirectory(NginxReloadReceiptDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        RequireProtectedReloadPath(NginxReloadReceiptDirectory);
        LinuxDirectorySync.Flush(Path.GetDirectoryName(NginxReloadReceiptDirectory)!);
    }

    // Explicit acknowledgement of an unresolved reviewed publication only.
    // Serialize even a missing-ID seal with admission. A delayed request then
    // observes the permanent marker and can never submit a systemd job.
    private static async Task<PrivilegedOperationResult> SealNginxPublicationReloadAsync(PrivilegedOperationRequest request)
    {
        if (!OperatingSystem.IsLinux() || request.OperationId is not { } id || id == Guid.Empty ||
            request != new PrivilegedOperationRequest(PrivilegedOperationKind.NginxSealPublicationReload,
                OperationId: id, Correlation: request.Correlation))
            return Fail(65, PrivilegedProblemCode.InvalidRequest, "A publication operation ID is required");
        if (!NginxServiceGate.Wait(0)) return UnknownReload();
        try
        {
            if (!(await CheckNginxJobsAsync()).Success) return UnknownReload();
            EnsureNginxReceiptDirectory();
            var path = ReloadReceiptPath(id);
            bool missing;
            try { _ = File.GetAttributes(path); missing = false; }
            catch (FileNotFoundException) { missing = true; }
            if (!missing)
            {
                RequireProtectedReloadPath(path);
                if (new FileInfo(path).Length != 0)
                {
                    var record = ReadReloadRecord(path);
                    if (record == null || record.OperationId != id || record.Action != null) return UnknownReload();
                    if (record.Completed) return QueryNginxServiceReceipt(id, null);
                    if (record.Failed) return UnknownReload();
                }
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if (await RelaxKonOS.Server.WebServer.Native.NginxLinuxMaster.PackageRunningAsync(timeout.Token) ||
                !(await CheckNginxJobsAsync()).Success) return UnknownReload();
            // Preserve an incomplete record as admission evidence. A missing
            // record gets an empty tombstone, never a fabricated outcome.
            if (missing) WriteReloadRecord(path, null, overwrite: false);
            RequireProtectedReloadPath(path);
            LinuxDirectorySync.Flush(NginxReloadReceiptDirectory);
            return new PrivilegedOperationResult(true);
        }
        catch (Exception error) when (ReloadRecordError(error) || NginxNativeInventory.Unavailable(error))
        {
            return UnknownReload();
        }
        finally { NginxServiceGate.Release(); }
    }

    private static PrivilegedOperationResult QueryNginxServiceReceipt(Guid? operationId, NginxSystemServiceAction? action)
    {
        if (!OperatingSystem.IsLinux()) return Fail(69, PrivilegedProblemCode.UnsupportedOperation, "Linux is required");
        if (operationId is not Guid id || id == Guid.Empty) return Fail(65, PrivilegedProblemCode.InvalidRequest, "A reload operation ID is required");
        try
        {
            var path = ReloadReceiptPath(id);
            RequireProtectedReloadPath(NginxReloadReceiptDirectory);
            RequireProtectedReloadPath(path);
            var receipt = ReadReloadRecord(path);
            return receipt is { Completed: true } && receipt.OperationId == id && receipt.Action == action
                ? new PrivilegedOperationResult(true, NginxReloadReceipt: new NginxNativeReloadReceipt(id, !receipt.Failed))
                : UnknownReload();
        }
        catch (Exception error) when (ReloadRecordError(error))
        {
            return UnknownReload();
        }
    }

    private static PrivilegedOperationResult RetireNginxReloadReceipt(Guid? operationId)
    {
        if (!OperatingSystem.IsLinux()) return Fail(69, PrivilegedProblemCode.UnsupportedOperation, "Linux is required");
        if (operationId is not Guid id || id == Guid.Empty) return Fail(65, PrivilegedProblemCode.InvalidRequest, "A reload operation ID is required");
        try
        {
            var path = ReloadReceiptPath(id);
            RequireProtectedReloadPath(NginxReloadReceiptDirectory);
            RequireProtectedReloadPath(path);
            // The existing path is the permanent admission marker. Retiring the outcome must
            // never create a window where the same ID can be admitted again.
            if (new FileInfo(path).Length != 0)
            {
                if (ReadReloadRecord(path) is { Completed: true } receipt && receipt.OperationId == id)
                    WriteReloadRecord(path, null, overwrite: true);
                else if (new FileInfo(path).Length != 0)
                    return UnknownReload();
            }
            LinuxDirectorySync.Flush(NginxReloadReceiptDirectory);
            return new PrivilegedOperationResult(true);
        }
        catch (Exception error) when (ReloadRecordError(error))
        {
            return UnknownReload();
        }
    }

    private static string ReloadReceiptPath(Guid id) =>
        Path.Combine(NginxReloadReceiptDirectory, id.ToString("N") + ".json");

    private static NginxReloadRecord? ReadReloadRecord(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return input.Length is > 0 and <= 512 ? JsonSerializer.Deserialize<NginxReloadRecord>(input) : null;
    }

    private static bool ReloadRecordError(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException or RuntimePolicyException or OperationCanceledException;

    private static bool IsConfirmedServiceFailure(PrivilegedOperationResult result)
    {
        if (result.ProblemCode != PrivilegedProblemCode.InternalError || result.OutputBase64 is not { } output) return false;
        var text = Encoding.UTF8.GetString(Convert.FromBase64String(output));
        using var lines = new StringReader(text);
        while (lines.ReadLine() is { } line)
            if (line is "Job for nginx.service failed." or
                "Job for nginx.service failed because the control process exited with error code.")
                return true;
        return false;
    }

    private static PrivilegedOperationResult AsExecutionResult(PrivilegedOperationResult observation) =>
        observation.NginxReloadReceipt is { Succeeded: false }
            ? observation with { Success = false, ExitCode = 1, ProblemCode = PrivilegedProblemCode.InternalError }
            : observation;

    [SupportedOSPlatform("linux")]
    private static void RequireProtectedReloadPath(string path)
    {
        RuntimeSourceStore.RequireNoLinks(path);
        var stat = new LinuxUnixSocketFileSystem().Stat(path) ?? throw new FileNotFoundException();
        if (stat.OwnerId != 0 || stat.IsSocket || (stat.Mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
            throw new UnauthorizedAccessException("The Nginx reload receipt path must be protected.");
    }

    [SupportedOSPlatform("linux")]
    private static void WriteReloadRecord(string path, NginxReloadRecord? record, bool overwrite)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            };
            using (var output = new FileStream(temporary, options))
            {
                if (record is not null) JsonSerializer.Serialize(output, record);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite);
            LinuxDirectorySync.Flush(NginxReloadReceiptDirectory);
        }
        finally { File.Delete(temporary); }
    }

    private static PrivilegedOperationResult UnknownReload() =>
        Fail(69, PrivilegedProblemCode.RecoveryRequired, "The original Nginx service result is unverified");
}