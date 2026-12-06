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
    internal static async Task RunAsync(string root, string assembly, string socket, ISingBoxArchiveHost host,
        ProxyFullServerTrafficProbe traffic, ProxyServerSecret retained, Func<RuntimeArchiveState> nativeState,
        Func<Task> stopHelper, Func<Task> restartHelper, ProxySystemdGuardProbe guard,
        Func<Guid, Task<ProxyServerPublicationReceipt>> readReceipt)
    {
        var login = ReadLogin();
        var store = ManagedServiceChecks.OpenFullServerStore(root);
        var state = await store.ReadAsync(default);
        var published = state.Published ?? throw new InvalidOperationException("Missing private published material.");
        var inbound = published.Configuration.Inbounds.Single();
        var added = new StoredCredential(Guid.NewGuid(), Guid.NewGuid(), "authenticated-fixture", [inbound.Id],
            Guid.NewGuid().ToString("D"), true, null);
        var draft = published.Configuration with { Revision = published.Configuration.Revision + 1 };
        await store.WriteAsync(state with { Configuration = draft, Credentials = [.. state.Credentials, added] }, default);
        await SeedCertificateAsync(Path.Combine(root, "full-server"), inbound, published.Certificates!.Single());
        // The ordinary fixture assigns this entire private content directory to the non-root Server.
        var start = await ManagedServiceChecks.PrepareFullServerAsync(assembly, socket, root, reuse: true);
        start.Environment["Modules__Proxy__Enabled"] = "true";
        start.Environment["Identity__LinuxPamTransport"] = "helper";
        start.Environment["Certificate__StorageRoot"] = Path.Combine(start.WorkingDirectory, "certificate-fixture");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = budget.Token;
        var before = nativeState().Installation.StateRevision;
        var key = Guid.NewGuid().ToString("N");
        Guid operation;
        string nativePid;
        // /run is a private tmpfs in the systemd fixture, so the relay socket is invisible to the host.
        await using (var relay = new ReplyRelay("/run/relaxkonos-proxy-fixture.sock", socket, ct))
        {
            start.Environment["PrivilegedHelper__SocketPath"] = relay.Path;
            using var initial = Start(start);
            try
            {
                using var client = await ConnectAsync(initial, login, ct);
                operation = await SubmitAsync(client, ProxyServerRoutes.Apply, key, ct);
                while (!relay.Committed.Task.IsCompleted)
                {
                    var current = await ReadAsync(client, operation, ct);
                    if (current.State is not (ProxyOperationState.Running or ProxyOperationState.Queued))
                        throw new InvalidOperationException($"The original publication ended before the reply barrier: {current.ProblemCode}");
                    await Task.Delay(40, ct);
                }
                var pending = await store.ReadAsync(ct);
                if (await relay.Committed.Task != operation || pending.PendingPublicationOperationId != operation
                    || !pending.PendingQueuedPublication || nativeState().Installation.StateRevision != before + 1)
                    throw new InvalidOperationException("Production HTTP and native apply did not share the same pending operation.");
                using var live = await traffic.ForwardAsync(added.Value, ct);
                nativePid = await ReadNativePidAsync();
                initial.Kill();
                await initial.WaitForExitAsync(ct);
                if (initial.ExitCode == 0) throw new InvalidOperationException("The original Server did not crash.");
            }
            finally { await StopAsync(initial); }
        }

        start.Environment["PrivilegedHelper__SocketPath"] = socket;
        using var restarted = Start(start);
        try
        {
            using var client = await ConnectAsync(restarted, login, ct);
            using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
            using var rejected = await anonymous.PostAsync(ProxyServerRoutes.Recovery, null, ct);
            if (rejected.StatusCode != HttpStatusCode.Unauthorized
                || await SubmitAsync(client, ProxyServerRoutes.Apply, key, ct) != operation
                || (await ReadAsync(client, operation, ct)).State != ProxyOperationState.Interrupted)
                throw new InvalidOperationException("Production authorization or the original interrupted receipt was lost.");
            var recoveryKey = Guid.NewGuid().ToString("N");
            if (await SubmitAsync(client, ProxyServerRoutes.Recovery, recoveryKey, ct) != operation)
                throw new InvalidOperationException("The recovery route returned a different operation ID.");
            ProxyOperationDto receipt;
            do { receipt = await ReadAsync(client, operation, ct); if (receipt.State != ProxyOperationState.Succeeded) await Task.Delay(40, ct); }
            while (receipt.State is ProxyOperationState.Running or ProxyOperationState.Queued or ProxyOperationState.Interrupted);
            var final = await store.ReadAsync(ct);
            if (receipt.State != ProxyOperationState.Succeeded || final.PendingPublication is not null
                || final.QueuedPublicationCompletions.GetValueOrDefault(operation) != ProxyServerPublicationOutcome.Committed
                || await SubmitAsync(client, ProxyServerRoutes.Recovery, recoveryKey, ct) != operation
                || await ReadAsync(client, operation, ct) != receipt || nativeState().Installation.StateRevision != before + 1 || !(await host.ObserveAsync(ct)).Running
                || await ReadNativePidAsync() != nativePid)
                throw new InvalidOperationException("The original publication was not confirmed exactly once.");
            using var oldTraffic = await traffic.ForwardAsync(retained.Value, ct);
            using var newTraffic = await traffic.ForwardAsync(added.Value, ct);
            Console.WriteLine($"PASS AUTHENTICATED PROXY QUEUE RECOVERY: {operation}; PAM, original HTTP receipt, native apply once and real traffic");
        }
        finally { await StopAsync(restarted); }
        await VerifyInFlightAsync(root, assembly, socket, host, traffic, retained, added, login, nativeState, stopHelper, restartHelper);
        await VerifyMihomoOverviewRestartAsync(root, assembly, socket, login, nativeState, guard);
        await VerifyMihomoObservationCancellationAsync(root, assembly, socket, login, nativeState, guard);
        await VerifySystemProxyShutdownAsync(root, assembly, socket, login, nativeState, guard);
        await VerifySafetyShutdownAsync(root, assembly, socket, login, nativeState, guard, traffic, retained, added, readReceipt);
        await VerifyManagedPublicationShutdownAsync(root, assembly, socket, login, nativeState, traffic, retained, added, readReceipt);
        await VerifySubscriptionBodyResidencyAsync(guard);
        await VerifyDirectReloadLossAsync(root, socket, guard);
        if (OperatingSystem.IsLinux())
            await MihomoDirectSubscriptionAcceptance.RunAsync(root, assembly, socket, login, guard);
        if (Environment.GetEnvironmentVariable("RELAXKONOS_TEST_PROXY_BENCHMARK_BASELINE") is { Length: > 0 } baseline)
            await ProxyConnectionBenchmark.RunAsync(root, socket, baseline, assembly, login, guard, nativeState);
    }

}
