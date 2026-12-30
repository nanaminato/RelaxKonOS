using System.Diagnostics;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.PrivilegedHelper;

internal static partial class WindowsManagedRuntimeHost
{
    // A single protected slot is sufficient: Core serializes each instance and
    // refuses a new publication while its previous outcome is unresolved.
    private sealed record ReloadProof(Guid Id, int Master, DateTime StartedAt, string Graph, string? Generation);

    internal static int ManagedWorkerCount(ReadOnlyMemory<byte> entry)
    {
        var directives = NginxSyntax.Parse(entry, CancellationToken.None).Directives;
        var workers = directives.Where(d => d.Name.Value == "worker_processes").ToArray();
        if (workers.Length == 0 && !directives.Any(d => d.Name.Value == "include")) return 1;
        if (workers is not [{ Name: { Quoted: false, Escaped: false }, Block: null,
                Arguments: [{ Quoted: false, Escaped: false, Value: var value }] }] ||
            value.Length is < 1 or > 2 || value[0] == '0' || !value.All(char.IsAsciiDigit) ||
            !int.TryParse(value, out var count) || !NginxWindowsWorker.CanReload(count)) return 0;
        return count;
    }

    private static async Task<PrivilegedOperationResult> ReloadNginxAsync(WindowsManagedRuntimePolicy policy, Guid? id, bool query)
    {
        var root = policy.NginxRoot;
        var unknown = Failure(PrivilegedProblemCode.RecoveryRequired);
        if (query && id == null) return unknown;
        var executable = Path.Combine(root, "nginx.exe");
        var entry = Path.Combine(root, "conf", "nginx.conf");
        // Status queries skip the command path's configuration walk. Check
        // both names before the first open, including the parent of nginx.conf.
        WindowsManagedRuntimePolicy.RequireNoLinks(executable);
        WindowsManagedRuntimePolicy.RequireNoLinks(entry);
        RequireProtectedPath(root, true);
        RequireProtectedPath(Path.GetDirectoryName(entry)!, true);
        RequireProtectedPath(entry, false);
        RequireProtectedPath(executable, false);
        using var binary = File.OpenRead(executable);
        using var config = File.OpenRead(entry);
        if (config.Length > 16 * 1024 * 1024 || !await VerifyIntegrityAsync(root, "nginx.exe")) return unknown;
        var bytes = new byte[checked((int)config.Length)];
        await config.ReadExactlyAsync(bytes);
        var count = ManagedWorkerCount(bytes);
        if (count == 0 || WindowsComponentService.ReadVerifiedProcess(ComponentKind.Nginx, root) is not { } state)
            return unknown;
        using var master = Process.GetProcessById(state.ProcessId);
        _ = master.SafeHandle;
        bool VerifyMaster() => !master.HasExited && master.StartTime.ToUniversalTime() == state.StartedAt &&
            WindowsComponentService.NginxStatus(root) == true &&
            WindowsComponentService.ReadVerifiedProcess(ComponentKind.Nginx, root) is { } current &&
            current.ProcessId == state.ProcessId && current.StartedAt == state.StartedAt;

        var path = Path.Combine(root, ".helper-last-reload.json");
        var reader = new NginxConfigurationReader(new NginxDirectorySource([Path.GetDirectoryName(entry)!]), TimeProvider.System);
        async Task<ReloadInputs?> CaptureAsync() => ReloadInputs.Capture(policy, await reader.ReadGraphAsync(
            new NginxDirectorySource([root]).Identify(executable), entry, CancellationToken.None));
        using var inputs = id == null ? null : await CaptureAsync();

        ReloadProof? pending = null;
        if (id is { } operation)
        {
            if (inputs == null || !VerifyMaster()) return unknown;
            pending = new(operation, state.ProcessId, state.StartedAt, inputs.Stamp, null);
            WindowsManagedRuntimePolicy.RequireNoLinks(path);
            if (File.Exists(path))
            {
                RequireProtectedPath(path, false);
                using var input = File.OpenRead(path);
                if (input.Length > 8192 || JsonSerializer.Deserialize<ReloadProof>(input) is not { } prior)
                    return unknown;
                if (prior.Id == operation)
                {
                    if (prior.Generation == null || (prior with { Generation = null }) != pending ||
                        prior.Generation != NginxWindowsWorker.ManagedGeneration(master, executable, count) ||
                        !VerifyMaster()) return unknown;
                    return Confirmed(operation);
                }
            }
            if (query) return unknown;
            // Never dispatch the same operation again after an interrupted attempt.
            await AtomicWriteAsync(path, JsonSerializer.SerializeToUtf8Bytes(pending));
        }

        var generation = await NginxWindowsWorker.ReloadManagedAsync(master, executable, count, VerifyMaster,
            async _ => (await NginxCommandAsync(root, ["-s", "reload"])).Success, CancellationToken.None);
        if (generation == null) return unknown;
        if (pending == null) return new PrivilegedOperationResult(true);
        using var current = await CaptureAsync();
        if (current?.Stamp != pending.Graph || !VerifyMaster() ||
            generation != NginxWindowsWorker.ManagedGeneration(master, executable, count)) return unknown;
        await AtomicWriteAsync(path, JsonSerializer.SerializeToUtf8Bytes(pending with { Generation = generation }));
        return Confirmed(pending.Id);

        static PrivilegedOperationResult Confirmed(Guid op) =>
            new(true, NginxRunning: true, NginxReloadReceipt: new(op, true));
    }
}
