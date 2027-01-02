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
    internal sealed record CompensationRecovery(RuntimeSwitchResult Result, int Applies, Guid? AppliedId);

    private static async Task<RuntimeSwitchResult> VerifyDirectCompensationHttpAsync(IProxyPlatformPaths paths,
        MihomoPublicationStore store, MihomoSettingsPublicationFiles files, IMihomoControllerClient controller,
        IProxyControllerSecretStore secrets, ReplyRelay relay, Guid operation, CancellationToken ct)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("fixture")
            .AddScheme<AuthenticationSchemeOptions, MihomoRuntimeHttpChecks.Authentication>("fixture", _ => { });
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(RuntimeCatalogEndpoints.ReadPolicy, policy => policy.RequireAuthenticatedUser());
            options.AddPolicy(RuntimeCatalogEndpoints.ManagePolicy, policy => policy.RequireClaim("permission", "manage"));
        });
        builder.Services.AddSingleton<IServerModeResolver, CompensationHostMode>();
        builder.Services.AddSingleton<IHostElevationSessionStore, MihomoRuntimeHttpChecks.Elevations>();
        builder.Services.AddSingleton<RuntimeCatalogService>(_ => throw new InvalidOperationException("Unexpected catalog resolution."));
        var ids = new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.ProxyId };
        builder.Services.AddSingleton(services => new ModuleResidencyCoordinator([new ProxyWorkRuntimeFactory()],
            ModuleResidencyOptions.Parse(builder.Configuration, ids, ids), services,
            ServerModuleContext.Create(builder.Configuration, builder.Environment, "private-compensation"),
            NullLogger<ModuleResidencyCoordinator>.Instance, residentWorkModuleIds: ids));
        builder.Services.AddSingleton<IProxyWorkLeaseSource, ProxyWorkLeaseSource>();
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new CompensationScopeBarrier();
        builder.Services.AddScoped(_ => cleanup);
        builder.Services.AddTransient(services =>
        {
            services.GetRequiredService<CompensationScopeBarrier>();
            return new MihomoDirectSettingsCompensationService(paths, store, files, controller, secrets,
                services.GetRequiredService<IProxyWorkLeaseSource>());
        });
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(async () =>
            {
                sending.TrySetResult();
                await send.Task.WaitAsync(ct);
            });
            await next(context);
        });
        app.MapRuntimeCatalogEndpoints();
        await app.StartAsync(ct);
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new(app.Urls.Single()) };
        client.DefaultRequestHeaders.Authorization = new("Bearer", "elevated-installer");
        var coordinator = app.Services.GetRequiredService<ModuleResidencyCoordinator>();
        var response = client.PostAsJsonAsync(RuntimeRoutes.MihomoRecoveryCompensate,
            new RuntimeRecoveryActionRequest(operation, Confirmed: true), ct);
        try
        {
            if (await Task.WhenAny(response, relay.Committed.Task, sending.Task).WaitAsync(ct) != relay.Committed.Task
                || await relay.Committed.Task != (await store.ReadAsync(ct)).DirectReload?.Compensation?.Id
                || coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.ActiveLeases != 1)
                throw new InvalidOperationException("The original compensation did not own its live Helper response.");
            var id = await relay.Committed.Task;
            relay.DropHeldResponse();
            await sending.Task.WaitAsync(ct);
            if (response.IsCompleted || coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.ActiveLeases != 1)
                throw new InvalidOperationException("The compensation lost its lease before sending the HTTP response.");
            send.TrySetResult();
            await cleanup.Entered.Task.WaitAsync(ct);
            using var reply = await response.WaitAsync(ct);
            reply.EnsureSuccessStatusCode();
            var result = await reply.Content.ReadFromJsonAsync<RuntimeSwitchResult>(ct);
            if (result is not { Outcome: RuntimeSwitchOutcome.RecoveryRequired } || result.OperationId != operation
                || result.CompensationOperationId != id || coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.ActiveLeases != 1)
                throw new InvalidOperationException("The original HTTP receipt or its cleanup lease was lost.");
            cleanup.Release.TrySetResult();
            while (coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.ActiveLeases != 0) await Task.Delay(10, ct);
            Console.WriteLine($"PASS MIHOMO COMPENSATION HTTP LEASE: original {operation}, compensation {id}, one lease through Helper, response and asynchronous cleanup");
            return result;
        }
        finally
        {
            relay.DropHeldResponse();
            send.TrySetResult();
            cleanup.Release.TrySetResult();
        }
    }

    private sealed class CompensationHostMode : IServerModeResolver
    {
        public ServerMode Mode => ServerMode.System;
        public bool Supports(ServerHostFeature feature) => feature == ServerHostFeature.PrivilegedOperations;
        public ServerCapabilitiesDto Describe() => throw new NotSupportedException();
    }

    private sealed class CompensationScopeBarrier : IAsyncDisposable
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask DisposeAsync()
        {
            Entered.TrySetResult();
            await Release.Task;
        }
    }

    internal static async Task<CompensationRecovery> RecoverDirectCompensationFixtureAsync(string root, string state, string relay,
        string socket, Guid operationId, CancellationToken ct)
    {
        MihomoIpcStartupAcceptance.RequirePrivateHost();
        var paths = new DirectReloadFixturePaths(state);
        var protection = ManagedServiceChecks.OpenProtection(root);
        var secrets = new DataProtectionProxyControllerSecretStore(
            new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { ContentRootPath = Path.Combine(root, "full-server") }, protection);
        using var controller = new MihomoControllerClient(new HttpClient(new SocketsHttpHandler { UseProxy = false }), secrets,
            new() { Endpoint = new(relay + "/") });
        var store = new MihomoPublicationStore(paths, protection);
        var checkpoint = (await store.ReadAsync(ct)).DirectReload;
        var transport = new CompensationTransport(new UnixSocketPrivilegedOperationTransport(new() { SocketPath = socket },
            NullLogger<UnixSocketPrivilegedOperationTransport>.Instance), operationId,
            checkpoint?.OperationId == operationId ? checkpoint.Compensation?.Id : null);
        var files = new MihomoSettingsPublicationFiles(paths, new HostSystemProxyService(transport));
        var result = await new MihomoDirectSettingsCompensationService(paths, store, files, controller, secrets)
            .CompensateAsync(operationId, true, ct);
        return new(result, transport.Applies, transport.AppliedId);
    }

    internal static async Task ExecuteDirectSettingsCommitFixtureAsync(string root, string state, string relay,
        string socket, string barrier, CancellationToken ct)
    {
        MihomoIpcStartupAcceptance.RequirePrivateHost();
        var paths = new DirectReloadFixturePaths(state);
        var protection = ManagedServiceChecks.OpenProtection(root);
        var secrets = new DataProtectionProxyControllerSecretStore(
            new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { ContentRootPath = Path.Combine(root, "full-server") }, protection);
        using var controller = new MihomoControllerClient(new HttpClient(new SocketsHttpHandler { UseProxy = false }), secrets,
            new() { Endpoint = new(relay + "/") });
        var transport = new UnixSocketPrivilegedOperationTransport(new() { SocketPath = socket },
            NullLogger<UnixSocketPrivilegedOperationTransport>.Instance);
        var armed = false;
        var host = new HostSystemProxyService(new SettingsHostAcknowledgement(transport, () =>
        {
            File.AppendAllText(Path.Combine(state, "host-applied"), "1\n");
            armed = true;
        }));
        var settingsFile = Path.Combine(state, "mihomo-settings.json");
        var publication = new MihomoPublicationStore(new DirectReloadFixturePaths(state, () =>
        {
            if (armed && barrier == "after-settings-file" && ProxySettingsReader.Decode(File.ReadAllBytes(settingsFile)).LogLevel == "warning")
                Block();
        }), protection);
        var files = new MihomoSettingsPublicationFiles(new DirectReloadFixturePaths(state, () =>
        {
            if (armed && barrier == "before-settings-file") Block();
        }), host);
        var writer = new MihomoSettingsService(paths, controller, secrets, new() { Endpoint = new("http://127.0.0.1:9090/") },
            host, publication, files);
        var prior = await new ProxySettingsReader(paths).GetAsync(ct);
        var candidate = barrier.StartsWith("tracked-host-", StringComparison.Ordinal) ? TrackedCandidate(prior, barrier)
            : prior with { LogLevel = "warning" };
        var problem = await writer.UpdateAsync(SettingsRequest(candidate), static () => Task.FromResult(true), ct);
        throw new InvalidOperationException($"The direct settings writer returned before the barrier. Problem={problem}.");

        void Block()
        {
            using (File.Create(Path.Combine(state, "settings-commit-barrier"))) { }
            Thread.Sleep(Timeout.Infinite);
        }
    }

    private static UpdateProxySettingsRequest SettingsRequest(ProxySettingsDto value) =>
        new(value.SystemProxyEnabled, value.AllowLan, value.DnsEnabled, value.Ipv6Enabled, value.UnifiedDelay, value.LogLevel,
            value.MixedPort, value.AllowInsecureSubscriptionSources, value.SystemProxyHost, value.Tun, value.SystemProxy);

    private static ProxySettingsDto TrackedCandidate(ProxySettingsDto previous, string variant)
    {
        var candidate = previous with { LogLevel = "warning" };
        if (variant == "tracked-host-enable") return candidate with { SystemProxyEnabled = true };
        if (variant == "tracked-host-disable") return candidate with { SystemProxyEnabled = false };
        const string portPrefix = "tracked-host-port-";
        if (variant.StartsWith(portPrefix, StringComparison.Ordinal))
            return candidate with { MixedPort = int.Parse(variant[portPrefix.Length..], System.Globalization.CultureInfo.InvariantCulture) };
        var options = previous.SystemProxy ?? ProxySystemProxyOptionsDto.Default;
        return candidate with { SystemProxy = options with { BypassList = options.BypassList.TrimEnd(',', ';') + ",tracked-fixture.invalid" } };
    }

    private static int ReserveProxyPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<bool> CanConnectToProxyAsync(int port, CancellationToken ct)
    {
        using var client = new TcpClient();
        try { await client.ConnectAsync(IPAddress.Loopback, port, ct); return true; }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused) { return false; }
    }

    private static async Task VerifyProxyListenerAsync(int proxyPort, CancellationToken ct)
    {
        using var origin = new TcpListener(IPAddress.Parse("93.184.216.34"), 0);
        origin.Start();
        using var client = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy($"http://127.0.0.1:{proxyPort}") });
        var response = client.GetStringAsync($"http://93.184.216.34:{((IPEndPoint)origin.LocalEndpoint).Port}/", ct);
        using var connection = await origin.AcceptTcpClientAsync(ct);
        using var stream = connection.GetStream();
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(ct) is { Length: > 0 }) { }
        await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 8\r\nConnection: close\r\n\r\nproxy-ok"u8.ToArray(), ct);
        if (await response != "proxy-ok") throw new InvalidOperationException("The new Mihomo listener did not forward the origin response.");
    }

    private sealed class TrackedSettingsRecoveryTransport(IPrivilegedOperationTransport inner, Guid original) : IPrivilegedOperationTransport
    {
        internal int Observations { get; private set; }
        internal int GuardWrites { get; private set; }
        public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken ct)
        {
            if (request.Operation == PrivilegedOperationKind.LinuxSystemProxyReceipt && request.OperationId == original) Observations++;
            else if (request.Operation == PrivilegedOperationKind.LinuxSystemProxyApply && request.OperationId != original) GuardWrites++;
            else throw new InvalidOperationException("Recovery attempted a new tracked effect or queried a different ID.");
            return inner.ExecuteAsync(request, ct);
        }
    }

    private sealed class CompensationTransport(IPrivilegedOperationTransport inner, Guid original, Guid? expectedCompensation = null)
        : IPrivilegedOperationTransport
    {
        internal Guid? AppliedId { get; private set; }
        internal int Applies { get; private set; }
        public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken ct)
        {
            if (request.OperationId is not { } id || id == original)
                throw new InvalidOperationException("Compensation reused the original ID.");
            if (expectedCompensation is { } expected && id != expected)
                throw new InvalidOperationException("Compensation changed the persisted Helper operation ID.");
            if (request.Operation == PrivilegedOperationKind.LinuxSystemProxyApplyTracked) { Applies++; AppliedId = id; }
            else if (request.Operation != PrivilegedOperationKind.LinuxSystemProxyReceipt || id != (AppliedId ?? expectedCompensation))
                throw new InvalidOperationException("Compensation used an unrelated Helper operation.");
            return inner.ExecuteAsync(request, ct);
        }
    }

    private sealed class SettingsHostAcknowledgement(IPrivilegedOperationTransport inner, Action acknowledge) : IPrivilegedOperationTransport
    {
        public async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken ct)
        {
            var result = await inner.ExecuteAsync(request, ct);
            if (request.Operation == PrivilegedOperationKind.LinuxSystemProxyApply && result.Success) acknowledge();
            return result;
        }
    }

    internal static async Task<string?> ExecuteDirectReloadFixtureAsync(string root, string state, string relay, CancellationToken ct)
    {
        MihomoIpcStartupAcceptance.RequirePrivateHost();
        var paths = new DirectReloadFixturePaths(state);
        var protection = ManagedServiceChecks.OpenProtection(root);
        var publication = new RelaxKonOS.Server.Proxy.Mihomo.MihomoPublicationStore(paths, protection);
        var secrets = new RelaxKonOS.Server.Proxy.Mihomo.DataProtectionProxyControllerSecretStore(
            new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { ContentRootPath = Path.Combine(root, "full-server") }, protection);
        using var client = new RelaxKonOS.Server.Proxy.Mihomo.MihomoControllerClient(new HttpClient(new SocketsHttpHandler { UseProxy = false }),
            secrets, new() { Endpoint = new(relay + "/") });
        var host = MihomoPublicationTransactionChecks.Stub<RelaxKonOS.Server.Proxy.Platform.IHostSystemProxyService>(
            _ => throw new InvalidOperationException("Unknown reload must not dispatch host proxy changes."));
        var settings = new RelaxKonOS.Server.Proxy.Mihomo.MihomoSettingsService(paths, client, secrets,
            new() { Endpoint = new("http://127.0.0.1:9090/") }, host, publication, new(paths, host));
        var previous = await new RelaxKonOS.Server.Proxy.ProxySettingsReader(paths).GetAsync(ct);
        return await settings.UpdateAsync(new(false, previous.AllowLan, previous.DnsEnabled, previous.Ipv6Enabled,
            previous.UnifiedDelay, "warning", previous.MixedPort, previous.AllowInsecureSubscriptionSources,
            previous.SystemProxyHost, previous.Tun, previous.SystemProxy), static () => Task.FromResult(true), ct);
    }

    internal static async Task ExecuteDirectProfileFixtureAsync(string root, string state, string relay, string binary,
        Guid profileId, string barrier, CancellationToken ct)
    {
        MihomoIpcStartupAcceptance.RequirePrivateHost();
        var paths = new DirectReloadFixturePaths(state);
        var protection = ManagedServiceChecks.OpenProtection(root);
        var publication = new MihomoPublicationStore(paths, protection);
        var secrets = new DataProtectionProxyControllerSecretStore(
            new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { ContentRootPath = Path.Combine(root, "full-server") }, protection);
        using var controller = new MihomoControllerClient(new HttpClient(new SocketsHttpHandler { UseProxy = false }), secrets,
            new() { Endpoint = new(relay + "/") });
        var repository = await MihomoProfilePublicationChecks.CreateAsync(state);
        var profiles = new ProfileCommitBarrier(repository, Path.Combine(state, "commit-barrier"), barrier == "after-sqlite");
        var engine = new MihomoEngine(controller, new NativeProfileValidator(binary));
        var service = new ProxyConfigurationTransactionService(paths, new ProxyEngineRegistry([engine]), profiles, secrets,
            new() { Endpoint = new("http://127.0.0.1:9090/") }, publication, new ProxySettingsReader(paths));
        var result = await service.ApplyAsync(profileId, "mode: rule\nrules:\n  - MATCH,DIRECT\n", static () => Task.FromResult(true), ct);
        throw new InvalidOperationException($"Direct profile publication exited before the commit barrier. Problem={result}.");
    }

    private sealed class NativeProfileValidator(string binary) : IMihomoConfigurationValidator
    {
        public async Task<string?> ValidateAsync(string configurationPath, CancellationToken ct)
        {
            var start = new ProcessStartInfo(binary) { UseShellExecute = false };
            foreach (var argument in new[] { "-t", "-d", Path.GetDirectoryName(binary)!, "-f", configurationPath })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not run native profile validation.");
            await process.WaitForExitAsync(ct);
            return process.ExitCode == 0 ? null : ProxyProblemCodes.ConfigInvalid;
        }
    }

    private sealed class ProfileCommitBarrier(IProxyProfileRepository inner, string marker, bool afterCommit) : IProxyProfileRepository
    {
        public Task<IReadOnlyList<ProxyProfileDto>> ListAsync(CancellationToken ct) => inner.ListAsync(ct);
        public Task<ProxyProfileDto?> GetAsync(Guid id, CancellationToken ct) => inner.GetAsync(id, ct);
        public Task<ProxyProfileDto?> GetActiveAsync(CancellationToken ct) => inner.GetActiveAsync(ct);
        public Task<ProxyProfileDto> UpsertAsync(Guid? id, string name, string engineId, long? revision, Func<Task<bool>> canCommit, CancellationToken ct) => throw new NotSupportedException();
        public Task<ProxyProfileDto?> SetActiveAsync(Guid id, CancellationToken ct, MihomoSubscriptionRefresh? refresh = null) => throw new NotSupportedException();
        public Task ValidatePublicationAsync(MihomoProfilePublication selection, CancellationToken ct) => inner.ValidatePublicationAsync(selection, ct);
        public async Task CommitPublicationAsync(Guid operationId, MihomoProfilePublication selection, string identity, CancellationToken ct)
        {
            if (afterCommit) await inner.CommitPublicationAsync(operationId, selection, identity, ct);
            await File.WriteAllTextAsync(marker, operationId.ToString("D"), ct);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }
    }

    private sealed class DirectReloadFixturePaths(string state, Action? beforeStateAccess = null) : RelaxKonOS.Server.Proxy.IProxyPlatformPaths
    {
        private readonly RelaxKonOS.Server.Proxy.Platform.ProxyPlatformPaths native = new();
        public string GetStateDirectory() { beforeStateAccess?.Invoke(); return state; }
        public string GetProtectedConfigurationDirectory() => native.GetProtectedConfigurationDirectory();
        public string GetSanitizedLogDirectory() => native.GetSanitizedLogDirectory();
        public string GetEngineVersionsDirectory(string engineId) => native.GetEngineVersionsDirectory(engineId);
        public string GetEngineDataDirectory(string engineId) => native.GetEngineDataDirectory(engineId);
    }
}
