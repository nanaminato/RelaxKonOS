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
    private static async Task VerifyManagedPublicationShutdownAsync(string root, string assembly, string socket, LoginRequest login,
        Func<RuntimeArchiveState> nativeState, ProxyFullServerTrafficProbe traffic, ProxyServerSecret retained,
        StoredCredential previous, Func<Guid, Task<ProxyServerPublicationReceipt>> readReceipt)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var ct = budget.Token;
        var store = ManagedServiceChecks.OpenFullServerStore(root);
        var state = await store.ReadAsync(ct);
        var next = previous with { Id = Guid.NewGuid(), Name = "shutdown-fixture", Value = Guid.NewGuid().ToString("D"), ExpiresAt = null };
        await store.WriteAsync(state with { Configuration = state.Configuration with { Revision = state.Configuration.Revision + 1 },
            Credentials = [.. state.Credentials, next] }, ct);
        var start = await ManagedServiceChecks.PrepareFullServerAsync(assembly, socket, root, reuse: true);
        start.Environment["Modules__Proxy__Enabled"] = "true";
        start.Environment["Identity__LinuxPamTransport"] = "helper";
        start.Environment["Certificate__StorageRoot"] = Path.Combine(start.WorkingDirectory, "certificate-fixture");
        start.Environment["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";
        var key = Guid.NewGuid().ToString("N");
        var revision = nativeState().Installation.StateRevision;
        await using var relay = new ReplyRelay("/run/relaxkonos-proxy-queue-drain.sock", socket, ct);
        start.Environment["PrivilegedHelper__SocketPath"] = relay.Path;
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = Start(start, onOutput: line =>
        {
            if (line.Contains("Application is shutting down", StringComparison.Ordinal)) stopping.TrySetResult();
        });
        try
        {
            using var client = await ConnectAsync(server, login, ct);
            var original = await SubmitAsync(client, ProxyServerRoutes.Apply, key, ct);
            if (await relay.Committed.Task.WaitAsync(ct) != original || (await ReadAsync(client, original, ct)).State != ProxyOperationState.Running
                || (await store.ReadAsync(ct)).PendingPublicationOperationId != original)
                throw new InvalidOperationException("Accepted management work did not retain its original HTTP receipt at the Helper barrier.");
            var receipt = await readReceipt(original).WaitAsync(ct);
            var pid = await ReadNativePidAsync();
            if (receipt.Outcome != ProxyServerPublicationOutcome.Committed || receipt.OperationId != original
                || nativeState().Installation.StateRevision != revision + 1)
                throw new InvalidOperationException("Missing the original committed management publication.");
            await SignalShutdownAsync(server, client, stopping.Task, ct);
            if (server.HasExited || (await store.ReadAsync(ct)).PendingPublicationOperationId != original)
                throw new InvalidOperationException("Host stop did not retain admitted management work.");
            using (await traffic.ForwardAsync(next.Value, ct)) { }
            relay.ReleaseHeldResponse();
            await server.WaitForExitAsync(ct);
            var final = await store.ReadAsync(ct);
            if (server.ExitCode != 0 || final.PendingPublication is not null
                || final.QueuedPublicationCompletions.GetValueOrDefault(original) != ProxyServerPublicationOutcome.Committed)
                throw new InvalidOperationException("The Host exited before completing the original queued publication.");

            using var restart = Start(start);
            try
            {
                using var restarted = await ConnectAsync(restart, login, ct);
                var operation = await ReadAsync(restarted, original, ct);
                if (operation.State != ProxyOperationState.Succeeded || operation.CompletedAt is null
                    || await SubmitAsync(restarted, ProxyServerRoutes.Apply, key, ct) != original
                    || await ReadAsync(restarted, original, ct) != operation || await readReceipt(original).WaitAsync(ct) != receipt
                    || nativeState().Installation.StateRevision != revision + 1 || await ReadNativePidAsync() != pid)
                    throw new InvalidOperationException("Restart changed or replayed the original management operation.");
                using var keptTraffic = await traffic.ForwardAsync(retained.Value, ct);
                using var newTraffic = await traffic.ForwardAsync(next.Value, ct);
                Console.WriteLine($"PASS FULL SERVER PROXY QUEUE SIGTERM DRAIN: original operation {original}, durable HTTP receipt and one native apply");
            }
            finally { await StopAsync(restart); }
        }
        finally
        {
            relay.ReleaseHeldResponse();
            await StopAsync(server);
        }
    }

    private static async Task VerifySafetyShutdownAsync(string root, string assembly, string socket, LoginRequest login,
        Func<RuntimeArchiveState> nativeState, ProxySystemdGuardProbe guard, ProxyFullServerTrafficProbe traffic,
        ProxyServerSecret retained, StoredCredential expiring, Func<Guid, Task<ProxyServerPublicationReceipt>> readReceipt)
    {
        var store = ManagedServiceChecks.OpenFullServerStore(root);
        var before = await store.ReadAsync(default);
        if (before.PendingPublication is not null || before.Published?.Credentials.Any(item => item.Id == expiring.Id) != true)
            throw new InvalidOperationException("The joint shutdown requires the original live grant and a settled publication.");
        using var oldConnection = await traffic.ForwardAsync(expiring.Value, default);
        var baseline = nativeState();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reloads = 0;
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var relay = builder.Build();
        using var upstream = new HttpClient(new SocketsHttpHandler { UseProxy = false })
            { BaseAddress = new Uri("http://127.0.0.1:9090/") };
        relay.Run(async context =>
        {
            var reload = HttpMethods.IsPut(context.Request.Method) && context.Request.Path == "/configs";
            using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), context.Request.Path + context.Request.QueryString);
            request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToArray());
            if (reload)
            {
                Interlocked.Increment(ref reloads);
                request.Content = new StreamContent(context.Request.Body);
                request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(context.Request.ContentType!);
            }
            try
            {
                using var response = await upstream.SendAsync(request, context.RequestAborted);
                var body = await response.Content.ReadAsByteArrayAsync(context.RequestAborted);
                if (HttpMethods.IsGet(context.Request.Method) && context.Request.Path == "/configs"
                    && response.IsSuccessStatusCode && Volatile.Read(ref reloads) != 0 && !ready.Task.IsCompleted)
                {
                    using var observed = JsonDocument.Parse(body);
                    if (!observed.RootElement.TryGetProperty("tun", out var tun) || tun.GetProperty("enable").ValueKind == JsonValueKind.False)
                    {
                        ready.TrySetResult();
                        await release.Task.WaitAsync(context.RequestAborted);
                    }
                }
                context.Response.StatusCode = (int)response.StatusCode;
                if (response.Content.Headers.ContentType is { } contentType) context.Response.ContentType = contentType.ToString();
                await context.Response.Body.WriteAsync(body, context.RequestAborted);
            }
            catch (HttpRequestException) when (reload) { context.Abort(); }
        });
        await relay.StartAsync();
        var endpoint =
            relay.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single() + "/";
        var mihomoPid = guard.RuntimePid;
        await guard.VerifyTrafficAsync(async (_, ct) =>
        {
            var originalProxy = guard.ReadOwnershipWitness();
            var tunOperation = Guid.Empty;
            // The original connection was established under a live grant. Let expiry commit on
            // the original route before creating the independent TUN recovery marker.
            await store.WriteAsync(before with { Credentials = before.Credentials.Select(item =>
                item.Id == expiring.Id ? item with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1) } : item).ToArray() }, ct);
            var start = await ManagedServiceChecks.PrepareFullServerAsync(assembly, socket, root, reuse: true);
            start.Environment["Identity__LinuxPamTransport"] = "helper";
            start.Environment["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";
            start.Environment["Proxy__Mihomo__Controller__TimeoutSeconds"] = "30";
            start.Environment["Proxy__Mihomo__Controller__Endpoint"] = endpoint;

            var applies = 0;
            await using var expiryRelay = new ReplyRelay("/run/relaxkonos-expiry-drain.sock", socket, ct, (kind, _) =>
            {
                if (kind != "ProxyServerApply") return false;
                Interlocked.Increment(ref applies);
                return true;
            });
            start.Environment["PrivilegedHelper__SocketPath"] = expiryRelay.Path;
            var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var process = Start(start, onError: line => Console.WriteLine($"Joint Proxy Server stderr: {line}"), onOutput: line =>
            {
                if (line.Contains("Application is shutting down", StringComparison.Ordinal)) stopping.TrySetResult();
                if (line.Contains("TUN was disabled", StringComparison.Ordinal) && line.Contains(tunOperation.ToString(), StringComparison.OrdinalIgnoreCase))
                    restored.TrySetResult();
            });
            try
            {
                using var client = await ConnectAsync(process, login, ct);
                var expiryOperation = await expiryRelay.Committed.Task.WaitAsync(ct);
                var pending = await store.ReadAsync(ct);
                var committed = nativeState();
                var receipt = await readReceipt(expiryOperation).WaitAsync(ct);
                var singBoxPid = await ReadNativePidAsync();
                if (pending.PendingPublicationOperationId != expiryOperation || pending.PendingQueuedPublication
                    || pending.PendingPublication is not { } candidate || candidate.Credentials.Any(item => item.Id == expiring.Id)
                    || pending.Published?.Credentials.Any(item => item.Id == expiring.Id) != true
                    || receipt.OperationId != expiryOperation || receipt.Outcome != ProxyServerPublicationOutcome.Committed
                    || receipt.PreviousHash != baseline.ConfigurationIdentity || receipt.CandidateHash != committed.ConfigurationIdentity
                    || committed.Installation.StateRevision != baseline.Installation.StateRevision + 1)
                    throw new InvalidOperationException("The natural expiry did not leave its original committed receipt and pending application state.");
                tunOperation = await guard.PrepareTunShutdownAsync(root);
                await ready.Task.WaitAsync(ct);
                await guard.VerifyTunShutdownBoundaryAsync(tunOperation, waitingForReply: true, ct);
                await ProxyFullServerTrafficProbe.ClosedAsync(oldConnection, ct);
                await traffic.DeniedAsync(expiring.Value, ct);
                using (await traffic.ForwardAsync(retained.Value, ct)) { }
                guard.SetCompetingValue();
                await SignalShutdownAsync(process, client, stopping.Task, ct);
                if (process.HasExited || restored.Task.IsCompleted || (await store.ReadAsync(ct)).PendingPublicationOperationId != expiryOperation
                    || Volatile.Read(ref reloads) != 1 || Volatile.Read(ref applies) != 1)
                    throw new InvalidOperationException("SIGTERM lost one of the two in-flight safety operations.");
                await guard.VerifyTunShutdownBoundaryAsync(tunOperation, waitingForReply: true, ct);

                expiryRelay.ReleaseHeldResponse();
                while ((await store.ReadAsync(ct)).PendingPublicationOperationId == expiryOperation)
                {
                    if (process.HasExited) throw new InvalidOperationException("The Server exited before expiry persisted.");
                    await Task.Delay(40, ct);
                }
                await VerifyExpiryTerminalAsync();
                if (process.HasExited || restored.Task.IsCompleted)
                    throw new InvalidOperationException("Completing expiry released the independent TUN responsibility.");
                await guard.VerifyTunShutdownBoundaryAsync(tunOperation, waitingForReply: true, ct);
                if (!guard.HasCompetingValue())
                    throw new InvalidOperationException("The guard wrote while TUN owned the shared publication gate.");

                release.TrySetResult();
                await process.WaitForExitAsync(ct);
                if (process.ExitCode != 0 || !restored.Task.IsCompleted)
                    throw new InvalidOperationException("The Server did not confirm and drain the original TUN recovery.");
                await guard.VerifyTunShutdownBoundaryAsync(tunOperation, waitingForReply: false, ct);
                // If the original guard was already admitted when TUN released the gate, its
                // completed repair is authoritative. Restart must observe it without writing again.
                var repairedBeforeRestart = !guard.HasCompetingValue();
                var proxyBeforeRestart = repairedBeforeRestart ? guard.ReadOwnershipWitness() : originalProxy;

                await using var restartRelay = new ReplyRelay("/run/relaxkonos-joint-safety-restart.sock", socket, ct, (kind, _) =>
                {
                    if (kind == "ProxyServerApply") Interlocked.Increment(ref applies);
                    return kind == "LinuxSystemProxyApply";
                });
                start.Environment["PrivilegedHelper__SocketPath"] = restartRelay.Path;
                using var restart = Start(start);
                try
                {
                    var guardOperation = await restartRelay.Committed.Task.WaitAsync(ct);
                    var proxy = guard.ReadOwnershipWitness();
                    if (proxy.Environment != originalProxy.Environment || proxy.Journal != originalProxy.Journal
                        || proxy.EnvironmentWrite == originalProxy.EnvironmentWrite
                        || (repairedBeforeRestart && proxy != proxyBeforeRestart))
                        throw new InvalidOperationException("Guard recovery lost the original ownership or repeated an already committed repair.");
                    restartRelay.ReleaseHeldResponse();
                    using var restarted = await ConnectAsync(restart, login, ct);
                    await VerifyExpiryTerminalAsync();
                    await guard.VerifyTunShutdownBoundaryAsync(tunOperation, waitingForReply: false, ct);
                    if (Volatile.Read(ref reloads) != 1 || guard.RuntimePid != mihomoPid || guard.ReadOwnershipWitness() != proxy)
                        throw new InvalidOperationException("Restart changed the native proxy or repeated TUN teardown.");
                    await traffic.DeniedAsync(expiring.Value, ct);
                    using var forwarded = await traffic.ForwardAsync(retained.Value, ct);
                    var guardRepair = repairedBeforeRestart ? "drained before restart" : "completed on restart";
                    Console.WriteLine($"PASS FULL SERVER JOINT PROXY SAFETY: expiry {expiryOperation}, TUN {tunOperation}, guard {guardOperation} ({guardRepair}); one apply, one reload, original receipt and traffic");
                }
                finally
                {
                    restartRelay.ReleaseHeldResponse();
                    await StopAsync(restart);
                }

                async Task VerifyExpiryTerminalAsync()
                {
                    var final = await store.ReadAsync(ct);
                    var schedule = await store.ReadExpiryScheduleAsync(ct);
                    if (final.PendingPublication is not null || final.PendingPublicationOperationId is not null
                        || final.Published?.Credentials.Any(item => item.Id == expiring.Id) != false
                        || final.Published.Credentials.Any(item => item.Id == retained.Id) != true
                        || schedule.RequiresPass(DateTimeOffset.UtcNow) || await readReceipt(expiryOperation).WaitAsync(ct) != receipt
                        || nativeState().Installation.StateRevision != committed.Installation.StateRevision
                        || await ReadNativePidAsync() != singBoxPid || Volatile.Read(ref applies) != 1)
                        throw new InvalidOperationException("Expiry did not retain its original receipt, terminal state and live runtime.");
                }
            }
            finally
            {
                expiryRelay.ReleaseHeldResponse();
                release.TrySetResult();
                await StopAsync(process);
            }
        }, TimeSpan.FromSeconds(65));
    }

    private static async Task VerifySystemProxyShutdownAsync(string root, string assembly, string socket, LoginRequest login,
        Func<RuntimeArchiveState> nativeState, ProxySystemdGuardProbe guard)
    {
        var start = await ManagedServiceChecks.PrepareFullServerAsync(assembly, socket, root, reuse: true);
        start.Environment["Identity__LinuxPamTransport"] = "helper";
        start.Environment["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";
        var nativeBefore = nativeState();
        var runtimePid = guard.RuntimePid;
        await guard.VerifyTrafficAsync(async (_, ct) =>
        {
            var original = guard.ReadOwnershipWitness();
            guard.SetCompetingValue();
            await using var relay = new ReplyRelay("/run/relaxkonos-system-proxy-drain.sock", socket, ct,
                static (kind, _) => kind == "LinuxSystemProxyApply");
            start.Environment["PrivilegedHelper__SocketPath"] = relay.Path;
            var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var process = Start(start, onOutput: line =>
            {
                if (line.Contains("Application is shutting down", StringComparison.Ordinal)) stopping.TrySetResult();
            });
            try
            {
                var operation = await relay.Committed.Task.WaitAsync(ct);
                using var client = await ConnectAsync(process, login, ct);
                var committed = guard.ReadOwnershipWitness();
                if (committed.Environment != original.Environment || committed.Journal != original.Journal
                    || committed.EnvironmentWrite == original.EnvironmentWrite || guard.RuntimePid != runtimePid)
                    throw new InvalidOperationException("The original guard operation did not restore the owned environment before replying.");
                await SignalShutdownAsync(process, client, stopping.Task, ct);
                if (process.HasExited || guard.ReadOwnershipWitness() != committed)
                    throw new InvalidOperationException("SIGTERM released the guard before its real Helper reply.");
                relay.ReleaseHeldResponse();
                await process.WaitForExitAsync(ct);
                if (process.ExitCode != 0 || guard.ReadOwnershipWitness() != committed)
                    throw new InvalidOperationException("The Server did not drain the accepted system proxy write.");

                // Startup is allowed a fresh reconciliation. The Helper must find the existing
                // environment already owned and leave both durable files untouched.
                await using var restartRelay = new ReplyRelay("/run/relaxkonos-system-proxy-restart.sock", socket, ct,
                    static (kind, _) => kind == "LinuxSystemProxyApply");
                start.Environment["PrivilegedHelper__SocketPath"] = restartRelay.Path;
                using var restart = Start(start);
                try
                {
                    var next = await restartRelay.Committed.Task.WaitAsync(ct);
                    if (next == operation || guard.ReadOwnershipWitness() != committed)
                        throw new InvalidOperationException("Restart replayed the original system proxy side effect.");
                    restartRelay.ReleaseHeldResponse();
                    using var restarted = await ConnectAsync(restart, login, ct);
                    if (guard.ReadOwnershipWitness() != committed || guard.RuntimePid != runtimePid
                        || nativeState().Installation.StateRevision != nativeBefore.Installation.StateRevision
                        || nativeState().ConfigurationIdentity != nativeBefore.ConfigurationIdentity)
                        throw new InvalidOperationException("Restart changed proxy ownership, the runtime or the inbound publication.");
                    Console.WriteLine($"PASS FULL SERVER SYSTEM PROXY SIGTERM DRAIN: original apply {operation}, restart observation {next}, no replayed write");
                }
                finally
                {
                    restartRelay.ReleaseHeldResponse();
                    await StopAsync(restart);
                }
            }
            finally
            {
                relay.ReleaseHeldResponse();
                await StopAsync(process);
            }
        }, TimeSpan.FromSeconds(40));
    }
}
