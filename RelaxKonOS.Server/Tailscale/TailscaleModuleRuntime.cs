using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Settings;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.ServerModule.Tailscale.Contracts;

namespace RelaxKonOS.Server.Tailscale;

internal sealed class TailscaleModuleRuntimeFactory(Func<CollectibleTailscaleExecution> loadExecution) : IServerModuleRuntimeFactory
{
    public string ModuleId => "relaxkonos.tailscale";
    public ValueTask<IServerModuleRuntime> CreateAsync(IServiceProvider services, ServerModuleContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IServerModuleRuntime>(new TailscaleModuleRuntime(services, loadExecution));
    }
}

internal sealed class TailscaleModuleRuntime : IServerModuleRuntime
{
    private readonly ModuleServiceContainer _services;
    private readonly Lazy<CollectibleTailscaleExecution> _execution;
    public string ModuleId => "relaxkonos.tailscale";
    internal TailscaleModuleRuntime(IServiceProvider root, Func<CollectibleTailscaleExecution> loadExecution)
    {
        _execution = new Lazy<CollectibleTailscaleExecution>(loadExecution);
        _services = new ModuleServiceContainer(ModuleId, root);
        _services.AddSingleton<ITailscaleControlAuthorization>(services => services.Create<TailscaleControlAuthorization>());
        _services.AddSingleton<ITailscaleControlHost>(services => services.Create<HelperTailscaleControlHost>());
        _services.AddSingleton<ITailscaleControl>(services => _execution.Value.Module.CreateControl(
            root.GetRequiredService<IHostEnvironment>(), root.GetRequiredService<IDataProtectionProvider>(),
            services.GetRequired<ITailscaleControlHost>(), services.GetRequired<ITailscaleControlAuthorization>()));
        _services.AddSingleton<ITailscaleLoginHost>(services => services.Create<HelperTailscaleLoginHost>());
        _services.AddSingleton<ITailscaleLogin>(services => _execution.Value.Module.CreateLogin(
            root.GetRequiredService<IHostEnvironment>(), root.GetRequiredService<IDataProtectionProvider>(),
            services.GetRequired<ITailscaleLoginHost>(), services.GetRequired<ITailscaleControlAuthorization>(),
            () => root.GetRequiredService<ServerRuntimeSettingsStore>().Current.InstanceId));
        _services.AddSingleton<ITailscaleNodeReader>(_ => new HelperTailscaleNodeReader(
            root.GetRequiredService<RelaxKonOS.Server.Privileged.IPrivilegedOperationTransport>()));
        _services.AddSingleton<ITailscaleManager>(_ => new HelperTailscaleManager(root.GetRequiredService<RelaxKonOS.Server.Privileged.IPrivilegedOperationTransport>()));
    }
    public object Resolve(Type serviceType) => _services.GetRequired(serviceType);
    public ValueTask<ModuleUnloadBlocker?> CanUnloadAsync(CancellationToken cancellationToken)
        => ValueTask.FromResult<ModuleUnloadBlocker?>(null);
    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync().ConfigureAwait(false);
        if (_execution.IsValueCreated)
            _execution.Value.Dispose();
    }
}

