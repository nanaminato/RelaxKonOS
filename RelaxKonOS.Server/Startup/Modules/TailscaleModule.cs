using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Storage.Sqlite;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Tailscale;
using RelaxKonOS.ServerModule.Tailscale.Contracts;

namespace RelaxKonOS.Server.Startup.Modules;

internal class TailscaleModule : IServerModule, IServerModuleResidency, IServerModuleDeactivationGuard
{
    internal const string ModuleId = "relaxkonos.tailscale";
    public string Id => ModuleId;
    public IReadOnlyList<string> Capabilities => [ServerCapabilities.Tailscale];
    public virtual IReadOnlyList<string> Requires => [];
    public virtual IServerModuleRuntimeFactory RuntimeFactory { get; } = new TailscaleModuleRuntimeFactory(static () => new CollectibleTailscaleExecution());
    public ValueTask<IReadOnlyList<ServerModuleOrphanedWork>> InspectOrphanedWorkAsync(
        IServiceProvider services, ServerModuleContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            // Both journals are independent SQLite stores even with an in-memory host.
            // Do not activate an execution package or create missing journals here.
            var data = Path.Combine(context.ContentRootPath, "data");
            if (!Present(data)) return Clear();
            var root = ModuleManagementStore.DataDirectory(context.ContentRootPath);
            var reader = new PinnedDirectoryReader([root]);
            var stamp = reader.IdentifyDirectory(root);
            foreach (var login in new[] { false, true })
            {
                var directory = Path.Combine(root, login ? "tailscale-login" : "tailscale-operations");
                if (!Present(directory)) continue;
                var folder = reader.IdentifyDirectory(directory);
                var path = Path.Combine(directory, "operations.db");
                string[] files = [path, path + "-wal", path + "-shm", path + "-journal"];
                string? Identity(string file) => Present(file) ? reader.IdentifySharedFile(file) : null;
                var before = files.Select(Identity).ToArray();
                if (before[0] == null || !PurgeSafety.TailscaleSettled(path, login) ||
                    !before.SequenceEqual(files.Select(Identity)) || reader.IdentifyDirectory(directory) != folder)
                    return Blocked(login ? "Tailscale login receipts require verification."
                        : "Tailscale control receipts require verification.");
            }
            if (ModuleManagementStore.DataDirectory(context.ContentRootPath) != root || reader.IdentifyDirectory(root) != stamp)
                return Blocked("Tailscale journal root changed during inspection.");
            return Clear();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return Blocked("Tailscale operation journals could not be verified.");
        }

        static bool Present(string path)
        {
            try { _ = File.GetAttributes(path); return true; }
            catch (FileNotFoundException) { return false; }
        }
        static ValueTask<IReadOnlyList<ServerModuleOrphanedWork>> Clear() =>
            ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>([]);
        ValueTask<IReadOnlyList<ServerModuleOrphanedWork>> Blocked(string reason) =>
            ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>([new(Id, reason, RecoveryRequired: true)]);
    }

    public virtual void ConfigureServices(WebApplicationBuilder builder, ServerModuleContext context)
    {
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddTailscaleObservation();
        builder.Services.AddSingleton<ITailscaleManager>(services =>
            ModuleServiceProxy<ITailscaleManager>.Create(services.GetRequiredService<ModuleResidencyCoordinator>(), Id));
        builder.Services.AddSingleton<ITailscaleControl>(services =>
            new TailscaleServiceBoundary.Control(ModuleServiceProxy<ITailscaleControl>.Create(
                services.GetRequiredService<ModuleResidencyCoordinator>(), Id)));
        builder.Services.AddSingleton<ITailscaleLogin>(services =>
            new TailscaleServiceBoundary.Login(ModuleServiceProxy<ITailscaleLogin>.Create(
                services.GetRequiredService<ModuleResidencyCoordinator>(), Id)));
    }
    public virtual void MapEndpoints(IEndpointRouteBuilder endpoints, ServerModuleContext context)
    {
        endpoints.MapTailscaleStatus((scope, _) => Task.FromResult(scope.SessionId));
        endpoints.MapTailscaleReviewedControl((scope, _) => Task.FromResult(scope.SessionId),
            TailscaleRecoveryConsole.InspectAsync);
    }
}
