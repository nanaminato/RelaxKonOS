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
            // A shared socket can appear under one or several children. Check
            // every owner against the pinned generation, including during reload.
            var ids = new HashSet<int>();
            foreach (var (owner, startedUtc) in workers)
                if (!ids.Add(owner.Id) || owner.HasExited || owner.StartTime.ToUniversalTime() != startedUtc
                    || !string.Equals(owner.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase))
                    return false;
            // A second binding on the same port makes the grant ambiguous even
            // when the other address family belongs to this worker generation.
            var ports = checks.Select(c => c.Port).ToHashSet();
            var loopback = checks[0].IPv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
            if (checks.Any(c => c.IPv6 != checks[0].IPv6)) return false;
            var found = new HashSet<int>();
            foreach (var ipv6 in new[] { false, true })
            {
                ct.ThrowIfCancellationRequested();
                foreach (var row in WindowsOwnedListeners.ReadTcp(ipv6))
                {
                    if (!ports.Contains(row.Port)) continue;
                    if (!row.Address.Equals(loopback) || !ids.Contains(row.ProcessId)) return false;
                    found.Add(row.Port);
                }
            }
            if (found.Count != ports.Count) return false;
            return workers.All(w => !w.Owner.HasExited);
        }
        catch (Exception error) when (error is RuntimePolicyException or System.ComponentModel.Win32Exception
            or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
