using System.Diagnostics;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.PrivilegedHelper;

internal static partial class NginxWindowsPublication
{
    private sealed class Live : IDisposable
    {
        private readonly Process master;
        private readonly NginxWindowsWorker worker;
        private readonly IReadOnlyList<NginxRouteCheck> checks;
        internal string Generation => worker.Generation;
        internal bool AliveAtCapture(DateTimeOffset capturedAt) =>
            master.StartTime.ToUniversalTime() <= capturedAt.UtcDateTime && !master.HasExited;

        internal Live(Grant grant, IReadOnlyList<NginxRouteCheck> checks, CancellationToken ct)
        {
            if (grant.Master is not (> 4 and <= int.MaxValue) || grant.Probes == null) throw new InvalidDataException();
            this.checks = checks;
            master = Process.GetProcessById((int)grant.Master.Value);
            try
            {
                _ = master.SafeHandle;
                worker = new NginxWindowsWorker(null, master, grant.Binary, grant.Offer.WorkerCount);
                if (!worker.Owns(checks, ct)) throw new InvalidOperationException();
            }
            catch
            {
                worker?.Dispose();
                master.Dispose();
                throw;
            }
        }

        internal bool SameWorkers(CancellationToken ct) => worker.Owns(checks, ct);

        internal async Task<bool> VerifyAsync(bool original, CancellationToken ct) =>
            worker.Owns(checks, ct) && await NginxRouteChecks.VerifyAsync(checks, original, ct)
            && worker.Owns(checks, ct);

        internal async Task<bool> ReloadAsync(Grant current, CancellationToken ct)
        {
            if (current.Master != master.Id || master.HasExited) return false;
            return await worker.ReloadAsync(checks, token => RunPinnedAsync(current, current.Original.Bytes,
                () => worker.SameWorkers(checks, token), token), ct) == SiteReload.Confirmed;
        }

        public void Dispose()
        {
            worker.Dispose();
            master.Dispose();
        }
    }
}
