using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Protocol.Settings;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.ManagedRuntimes;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Proxy.Platform;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;

internal static partial class ProxyAuthenticatedPublicationChecks
{
    private static async Task VerifyInFlightAsync(string root, string assembly, string socket, ISingBoxArchiveHost host,
        ProxyFullServerTrafficProbe traffic, ProxyServerSecret retained, StoredCredential kept, LoginRequest login,
        Func<RuntimeArchiveState> nativeState, Func<Task> stopHelper, Func<Task> restartHelper)
    {
        const string fault = "/run/relaxkonos-proxy-start";
        var armed = Path.Combine(fault, "armed");
        var blocked = Path.Combine(fault, "blocked");
        var store = ManagedServiceChecks.OpenFullServerStore(root);
        var old = await store.ReadAsync(default);
        var candidate = kept with { Id = Guid.NewGuid(), Name = "interrupted-fixture", Value = Guid.NewGuid().ToString("D") };
        await store.WriteAsync(old with { Configuration = old.Configuration with { Revision = old.Configuration.Revision + 1 },
            Credentials = [.. old.Credentials, candidate] }, default);
        var start = await ManagedServiceChecks.PrepareFullServerAsync(assembly, socket, root, reuse: true);
        start.Environment["Modules__Proxy__Enabled"] = "true";
        start.Environment["Identity__LinuxPamTransport"] = "helper";
        start.Environment["Certificate__StorageRoot"] = Path.Combine(start.WorkingDirectory, "certificate-fixture");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = budget.Token;
        var baseline = nativeState();
        await host.SetBootAsync(true, ct);
        var key = Guid.NewGuid().ToString("N");
        Guid id;
        using (var initial = Start(start))
        {
            try
            {
                using var client = await ConnectAsync(initial, login, ct);
                await File.WriteAllTextAsync(armed, "private-start", ct);
                id = await SubmitAsync(client, ProxyServerRoutes.Apply, key, ct);
                while (!File.Exists(blocked))
                {
                    var current = await ReadAsync(client, id, ct);
                    if (current.State is not (ProxyOperationState.Queued or ProxyOperationState.Running))
                        throw new InvalidOperationException($"The original apply ended before native start: {current.ProblemCode}");
                    await Task.Delay(40, ct);
                }
                var pending = await store.ReadAsync(ct);
                var inFlight = nativeState();
                var observed = await host.ObserveAsync(ct);
                if (inFlight.ProxyPublication is not { Outcome: ProxyServerPublicationOutcome.InFlight } receipt
                    || receipt.OperationId != id || pending.PendingPublicationOperationId != id || !pending.PendingQueuedPublication
                    || inFlight.Installation.StateRevision != baseline.Installation.StateRevision || observed.Running || observed.BootEnabled != true
                    || observed.RegisteredConfigurationIdentity != receipt.CandidateHash || receipt.PreviousHash != baseline.ConfigurationIdentity)
                    throw new InvalidOperationException("Production Helper had no matching native candidate at the start boundary.");
                Console.WriteLine($"PASS AUTHENTICATED PROXY NATIVE BOUNDARY: {id}; candidate registered and service stopped before start");
                initial.Kill();
                await initial.WaitForExitAsync(ct);
                if (initial.ExitCode == 0) throw new InvalidOperationException("The original Server did not crash.");
                await stopHelper();
            }
            finally
            {
                await StopAsync(initial);
                File.Delete(armed);
            }
        }

        while (!File.Exists(Path.Combine(fault, "released"))) await Task.Delay(20, ct);
        await restartHelper();
        using var restarted = Start(start);
        try
        {
            using var client = await ConnectAsync(restarted, login, ct);
            if (await SubmitAsync(client, ProxyServerRoutes.Apply, key, ct) != id
                || (await ReadAsync(client, id, ct)).State != ProxyOperationState.Interrupted
                || nativeState().ProxyPublication?.Outcome != ProxyServerPublicationOutcome.InFlight)
                throw new InvalidOperationException("The original interrupted apply did not survive the two process exits.");
            var recoveryKey = Guid.NewGuid().ToString("N");
            if (await SubmitAsync(client, ProxyServerRoutes.Recovery, recoveryKey, ct) != id)
                throw new InvalidOperationException("Recovery must return the original authenticated publication ID.");
            var terminal = await WaitForTerminalAsync(client, id, ct);
            var compensated = nativeState();
            var stopped = await host.ObserveAsync(ct);
            var domain = await store.ReadAsync(ct);
            if (terminal.State != ProxyOperationState.Failed || terminal.ProblemCode != "proxy_server.config_apply_failed"
                || compensated.ProxyPublication is not { Outcome: ProxyServerPublicationOutcome.Compensated } proof || proof.OperationId != id
                || compensated.Installation.StateRevision != baseline.Installation.StateRevision
                || stopped.Running || stopped.BootEnabled != false || stopped.RegisteredConfigurationIdentity != baseline.ConfigurationIdentity
                || domain.PendingPublication is not null || domain.QueuedPublicationCompletions.GetValueOrDefault(id) != ProxyServerPublicationOutcome.Compensated
                || await SubmitAsync(client, ProxyServerRoutes.Recovery, recoveryKey, ct) != id
                || await SubmitAsync(client, ProxyServerRoutes.Apply, key, ct) != id || await ReadAsync(client, id, ct) != terminal)
                throw new InvalidOperationException("Original compensation did not restore configuration and close the authenticated receipt exactly once.");
            var startId = await SubmitAsync(client, ProxyServerRoutes.RuntimeActions + "/start", Guid.NewGuid().ToString("N"), ct);
            if ((await WaitForTerminalAsync(client, startId, ct)).State != ProxyOperationState.Succeeded)
                throw new InvalidOperationException("Authorized HTTP start failed after compensation.");
            using var retainedTraffic = await traffic.ForwardAsync(retained.Value, ct);
            using var keptTraffic = await traffic.ForwardAsync(kept.Value, ct);
            await traffic.DeniedAsync(candidate.Value, ct);
            Console.WriteLine($"PASS AUTHENTICATED PROXY QUEUE COMPENSATION: {id}; original Failed receipt, no apply replay, candidate grant rejected");
        }
        finally { await StopAsync(restarted); }
    }
}
