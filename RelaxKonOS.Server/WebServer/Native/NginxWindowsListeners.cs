using System.Diagnostics;
using System.Net;
using System.Runtime.Versioning;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.PrivilegedHelper;

namespace RelaxKonOS.Server.WebServer.Native;

[SupportedOSPlatform("windows")]
internal static class NginxWindowsListeners
{
    // All processes must already be bound by the execution authority. Only exact loopback
    // bindings are eligible. Wildcards or competing owners disable probing.
    internal static bool Owns(IReadOnlyList<(Process Owner, DateTime StartedUtc)> workers, string executable,
        IReadOnlyList<NginxRouteCheck> checks, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!NginxRouteChecks.Valid(checks)) return false;
        try
        {
            // Windows may attribute both shared sockets to just one child. Every
            // observed owner must be in the pinned generation, including during reload.
            var ids = new HashSet<int>();
            foreach (var (owner, startedUtc) in workers)
                if (!ids.Add(owner.Id) || owner.HasExited || owner.StartTime.ToUniversalTime() != startedUtc
                    || !string.Equals(owner.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase))
                    return false;
            foreach (var group in checks.GroupBy(c => c.IPv6))
            {
                ct.ThrowIfCancellationRequested();
                var rows = WindowsOwnedListeners.ReadTcp(group.Key);
                var loopback = group.Key ? IPAddress.IPv6Loopback : IPAddress.Loopback;
                var any = group.Key ? IPAddress.IPv6Any : IPAddress.Any;
                foreach (var port in group.Select(c => c.Port).Distinct())
                {
                    var relevant = rows.Where(row => row.Port == port
                        && (row.Address.Equals(loopback) || row.Address.Equals(any))).ToArray();
                    if (relevant.Length == 0 || relevant.Any(r => !ids.Contains(r.ProcessId) || !r.Address.Equals(loopback)))
                        return false;
                }
            }
            return workers.All(w => !w.Owner.HasExited);
        }
        catch (Exception error) when (error is RuntimePolicyException or System.ComponentModel.Win32Exception
            or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
