using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace RelaxKonOS.Server.Startup.Modules;

/// <summary>
/// Host firewall editing. The module only selects the platform implementation; every change still
/// runs through the Core-owned privileged Helper transport and the elevation grant check, so
/// enabling or disabling it never widens the authorization surface.
/// </summary>
internal class FirewallModule : IServerModule, IServerModuleResidency, IServerModuleDeactivationGuard
{
    public string Id => ServerModules.FirewallId;
    public IReadOnlyList<string> Capabilities => [ServerCapabilities.Firewall];
    public virtual IReadOnlyList<string> Requires => [];
    public virtual IServerModuleRuntimeFactory RuntimeFactory { get; } = new FirewallModuleRuntimeFactory();

    public virtual void ConfigureServices(WebApplicationBuilder builder, ServerModuleContext context)
    {
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddFirewallObservation();
        builder.Services.AddSingleton<FirewallReferenceLedger>();
        var windows = OperatingSystem.IsWindows() && builder.Configuration.GetValue<bool>("Firewall:WindowsGuard:Enabled");
        var rules = windows || OperatingSystem.IsLinux() && builder.Configuration.GetValue<bool>("Firewall:UfwGuard:Enabled");
        var defaults = OperatingSystem.IsLinux() && builder.Configuration.GetValue<bool>("Firewall:UfwDefaultsGuard:Enabled");
        if (rules || defaults)
        {
            builder.Services.AddSingleton(sp => new FirewallGuardHost(sp.GetRequiredService<IPrivilegedOperationTransport>(),
                sp.GetRequiredService<FirewallReferenceLedger>(), rules, defaults, windows));
            builder.Services.AddSingleton<IFirewallSafetyAuthority>(sp => sp.GetRequiredService<FirewallGuardHost>());
            if (rules) builder.Services.AddSingleton<IConditionalFirewallHost<VerifiedFirewallChange>>(sp =>
                sp.GetRequiredService<FirewallGuardHost>().Rules);
            if (windows && builder.Configuration["Firewall:WindowsGuard:RecheckRestoredOperation"] is { Length: > 0 } selected)
            {
                if (!Guid.TryParseExact(selected, "D", out var id) || id == Guid.Empty)
                    throw new InvalidOperationException("Invalid Windows firewall recheck operation ID.");
                builder.Services.AddHostedService(sp => ActivatorUtilities.CreateInstance<FirewallRestorationCheck>(sp, id));
            }
            if (defaults) builder.Services.AddSingleton<IConditionalFirewallHost<VerifiedFirewallPolicy>>(sp =>
                sp.GetRequiredService<FirewallGuardHost>().Defaults);
        }
    }

    public ValueTask<IReadOnlyList<ServerModuleOrphanedWork>> InspectOrphanedWorkAsync(
        IServiceProvider services, ServerModuleContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // A disabled module has no registered ledger or executor. Inspect only the
        // pending bit shared by rule and policy operations, without loading either.
        try
        {
            if (context.StorageProvider == "sqlite")
            {
                var storage = context.Configuration.GetSection("Storage").Get<StorageOptions>() ?? new();
                if (!PurgeSafety.FirewallSettled(Path.GetFullPath(storage.DatabasePath, context.ContentRootPath)))
                    return Blocked("Firewall operations still require receipt verification.");
            }
            return ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>([]);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return Blocked($"Firewall operation ledger cannot be read ({error.GetType().Name}).");
        }

        ValueTask<IReadOnlyList<ServerModuleOrphanedWork>> Blocked(string reason) =>
            ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>([new(Id, reason, RecoveryRequired: true)]);
    }

    public virtual void MapEndpoints(IEndpointRouteBuilder endpoints, ServerModuleContext context)
    {
        // The routes only exist on hosts with a firewall backend; the group additionally re-checks
        // the deployment mode on every request through RequireHostFeature.
        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows()) endpoints.MapFirewallEndpoints();
    }
}
