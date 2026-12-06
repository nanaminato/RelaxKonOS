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
    private static async Task VerifyMihomoObservationCancellationAsync(string root, string assembly, string socket, LoginRequest login,
        Func<RuntimeArchiveState> nativeState, ProxySystemdGuardProbe guard)
    {
        var start = await ManagedServiceChecks.PrepareFullServerAsync(assembly, socket, root, reuse: true);
        start.Environment["Modules__Proxy__Enabled"] = "true";
        start.Environment["Identity__LinuxPamTransport"] = "helper";
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var relay = builder.Build();
        using var upstream = new HttpClient(new SocketsHttpHandler { UseProxy = false })
            { BaseAddress = new Uri("http://127.0.0.1:9090/") };
        var responseReady = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var outboundCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdFirst = 1;
        relay.MapGet("/{**path}", async (HttpContext context) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, context.Request.Path + context.Request.QueryString);
            request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToArray());
            using var response = await upstream.SendAsync(request, context.RequestAborted);
            var body = await response.Content.ReadAsByteArrayAsync(context.RequestAborted);
            if (context.Request.Path == "/connections" && response.IsSuccessStatusCode && Interlocked.Exchange(ref holdFirst, 0) == 1)
            {
                using var registration = context.RequestAborted.Register(() => outboundCancelled.TrySetResult());
                responseReady.TrySetResult(body);
                await outboundCancelled.Task;
                return;
            }
            context.Response.StatusCode = (int)response.StatusCode;
            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(body, context.RequestAborted);
        });
        await relay.StartAsync();
        start.Environment["Proxy__Mihomo__Controller__Endpoint"] =
            relay.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single() + "/";
        var revision = nativeState().Installation.StateRevision;
        var pid = guard.RuntimePid;
        await guard.VerifyTrafficAsync(async (port, ct) =>
        {
            using var server = Start(start);
            try
            {
                using var client = await ConnectAsync(server, login, ct);
                using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var pending = client.GetAsync(ProxyApiRoutes.Connections, caller.Token);
                var snapshot = await responseReady.Task.WaitAsync(ct);
                var destination = $"93.184.216.34:{port}";
                using var native = JsonDocument.Parse(snapshot);
                var original = native.RootElement.GetProperty("connections").EnumerateArray().Single(connection =>
                    connection.GetProperty("metadata").GetProperty("destinationPort").ToString() == port.ToString()).GetProperty("id").GetString();
                if (await ReadLeasesAsync() != 2)
                    throw new InvalidOperationException("The held connection read must own both the sampling and HTTP response leases.");
                caller.Cancel();
                try { using var unexpected = await pending; throw new InvalidOperationException("Expected client cancellation."); }
                catch (OperationCanceledException) when (caller.IsCancellationRequested) { }
                await outboundCancelled.Task.WaitAsync(ct);
                while (await ReadLeasesAsync() != 0) await Task.Delay(25, ct);
                var connections = await client.GetFromJsonAsync<ProxyConnectionDto[]>(ProxyApiRoutes.Connections, RelaxKonOSJsonOptions.Default, ct);
                if (connections?.SingleOrDefault(item => item.Destination == destination)?.Id != original
                    || guard.RuntimePid != pid || nativeState().Installation.StateRevision != revision)
                    throw new InvalidOperationException("Cancelling an observation changed the original connection or native authority.");
                Console.WriteLine("PASS AUTHENTICATED MIHOMO OBSERVATION CANCELLATION: real controller, active work lease, original connection and publication");

                async Task<int> ReadLeasesAsync()
                {
                    var module = await client.GetFromJsonAsync<ServerModuleDto>(
                        ServerModuleManagementRoutes.Detail.Replace("{moduleId}", "relaxkonos.proxy", StringComparison.Ordinal),
                        RelaxKonOSJsonOptions.Default, ct);
                    return module?.Residency?.ActiveLeases
                        ?? throw new InvalidOperationException("Proxy residency did not expose its work count.");
                }
            }
            finally { await StopAsync(server); }
        });
    }

    private static async Task VerifyMihomoOverviewRestartAsync(string root, string assembly, string socket, LoginRequest login,
        Func<RuntimeArchiveState> nativeState, ProxySystemdGuardProbe guard)
    {
        var start = await ManagedServiceChecks.PrepareFullServerAsync(assembly, socket, root, reuse: true);
        start.Environment["Modules__Proxy__Enabled"] = "true";
        start.Environment["Identity__LinuxPamTransport"] = "helper";
        start.Environment["Certificate__StorageRoot"] = Path.Combine(start.WorkingDirectory, "certificate-fixture");
        var revision = nativeState().Installation.StateRevision;
        var originalPid = guard.RuntimePid;
        await guard.VerifyTrafficAsync(async (port, ct) =>
        {
            async Task<string> ObserveAsync(HttpClient client)
            {
                using var anonymous = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = client.BaseAddress };
                using var rejected = await anonymous.GetAsync(ProxyApiRoutes.Overview, ct);
                using var rejectedConnections = await anonymous.GetAsync(ProxyApiRoutes.Connections, ct);
                if (rejected.StatusCode != HttpStatusCode.Unauthorized || rejectedConnections.StatusCode != HttpStatusCode.Unauthorized)
                    throw new InvalidOperationException("Anonymous clients must not see the Mihomo overview or connection details.");
                var overview = await client.GetFromJsonAsync<ProxyOverviewDto>(ProxyApiRoutes.Overview, RelaxKonOSJsonOptions.Default, ct);
                var runtime = await client.GetFromJsonAsync<ProxyRuntimeDto>(ProxyApiRoutes.Runtime, RelaxKonOSJsonOptions.Default, ct);
                var connections = await client.GetFromJsonAsync<ProxyConnectionDto[]>(ProxyApiRoutes.Connections, RelaxKonOSJsonOptions.Default, ct);
                var target = connections?.SingleOrDefault(item => item.Destination == $"93.184.216.34:{port}");
                if (overview is null || !overview.Health.ControllerReachable || overview.Recovery.RecoveryRequired
                    || runtime != overview.Runtime
                    || target is null || overview.ActiveConnections != connections!.Length)
                    throw new InvalidOperationException("Production HTTP did not report the held Mihomo connection and current Core safety state.");
                return target.Id;
            }

            string original;
            using (var initial = Start(start))
            {
                try
                {
                    using var client = await ConnectAsync(initial, login, ct);
                    original = await ObserveAsync(client);
                    initial.Kill();
                    await initial.WaitForExitAsync(ct);
                    if (initial.ExitCode == 0) throw new InvalidOperationException("The original Server did not crash.");
                }
                finally { await StopAsync(initial); }
            }
            var parserEvents = Channel.CreateUnbounded<string>();
            start.Environment["DOTNET_STARTUP_HOOKS"] = typeof(StartupHook).Assembly.Location;
            using var restarted = Start(start, line =>
            {
                if (line.StartsWith(StartupHook.ParserEventPrefix, StringComparison.Ordinal))
                    parserEvents.Writer.TryWrite(line[StartupHook.ParserEventPrefix.Length..]);
            });
            try
            {
                using var client = await ConnectAsync(restarted, login, ct);
                if (await ObserveAsync(client) != original || guard.RuntimePid != originalPid
                    || nativeState().Installation.StateRevision != revision)
                    throw new InvalidOperationException("Server restart changed the original connection or publication revision.");

                var loaded = await parserEvents.Reader.ReadAsync(ct);
                if (!loaded.StartsWith("load ", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Expected the first parser generation to load, observed {loaded}.");
                var unloaded = await parserEvents.Reader.ReadAsync(ct);
                if (unloaded != $"unload {loaded[5..]}" || restarted.HasExited)
                    throw new InvalidOperationException($"Expected idle unload in the same Server process, observed {unloaded}.");
                if (await ObserveAsync(client) != original || guard.RuntimePid != originalPid
                    || nativeState().Installation.StateRevision != revision || restarted.HasExited)
                    throw new InvalidOperationException("Parser wake changed the connection, publication revision or process.");
                var reloaded = await parserEvents.Reader.ReadAsync(ct);
                if (!reloaded.StartsWith("load ", StringComparison.Ordinal) || reloaded == loaded)
                    throw new InvalidOperationException($"Expected a new parser generation, observed {reloaded} after {loaded}.");
            }
            finally { await StopAsync(restarted); }
        }, TimeSpan.FromSeconds(55));
        Console.WriteLine("PASS AUTHENTICATED MIHOMO OVERVIEW RESTART: original held HTTP connection, authenticated count and details, same runtime and publication revision");
        Console.WriteLine("PASS AUTHENTICATED MIHOMO PARSER IDLE: same Server and held connection across parser unload and new generation");
    }
}
