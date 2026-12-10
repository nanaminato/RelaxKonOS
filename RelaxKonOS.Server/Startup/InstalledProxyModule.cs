using RelaxKonOS.ServerModules.Packaging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.GatewayProxy;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Startup.Modules;
using RelaxKonOS.ServerModule.Proxy.Contracts;

namespace RelaxKonOS.Server.Startup;

internal sealed class InstalledProxyModule(InstalledModuleRecord record, string contentRoot)
    : ProxyModule, IInstalledModuleInfo
{
    private protected override ProxyConnectionExecutionGate Execution { get; } =
        new(TimeSpan.FromSeconds(30), () => ResolveEntry(record, contentRoot));
    private protected override ProxyExecutionCodeGate SubscriptionExecution { get; } =
        new("subscription", () => ResolveEntry(record, contentRoot));
    private protected override ProxyExecutionCodeGate DirectPublication { get; } =
        new("direct-publication", () => ResolveEntry(record, contentRoot));
    private protected override ProxyExecutionCodeGate SquidReceiptExecution { get; } =
        new("squid-receipts", () => ResolveEntry(record, contentRoot));
    public string InstalledVersion => record.Version;
    public string ArtifactDigest => record.ArtifactSha256;
    public string SourceId => record.SourceId;
    public string TrustState => record.Quarantined ? "quarantined" : "installed";

    internal static bool MatchesManifest(ModulePackageManifest manifest) =>
        manifest.ModuleId == ServerModules.ProxyId && manifest.Purpose == "official" && manifest.Runtime == "in-process"
        && manifest.EntryType == ProxyConnectionExecutionGate.OverviewEntryType
        && manifest.EntryAssembly == $"server/{manifest.Rid}/{ProxyExecutionLoadContext.AssemblyFile}"
        && manifest.Capabilities.Length == 3
        && manifest.Capabilities.Contains(ServerCapabilities.Proxy, StringComparer.Ordinal)
        && manifest.Capabilities.Contains(ServerCapabilities.GatewayProxy, StringComparer.Ordinal)
        && manifest.Capabilities.Contains(ServerCapabilities.ProxyServer, StringComparer.Ordinal)
        && manifest.Dependencies.Length == 0;

    internal static void VerifyStagedExecution(string path)
    {
        using var code = new ProxyExecutionCodeGate("install-verification", () => path).Acquire();
        code.RequireConstructor<IProxyOverviewExecutor>(ProxyConnectionExecutionGate.OverviewEntryType);
        code.RequireConstructor<IProxyConnectionSnapshotReader>(ProxyConnectionExecutionGate.SnapshotReaderEntryType,
            typeof(Action<ProxyConnectionSnapshotEntry>), typeof(bool));
        code.RequireConstructor<IProxySubscriptionNormalizer>("RelaxKonOS.ServerModule.Proxy.ProxySubscriptionNormalizer");
        code.RequireConstructor<IProxyQueuedSubscriptionExecutor>(ProxySubscriptionOperations.EntryType,
            typeof(IProxySubscriptionActions), typeof(IProxySubscriptionBatch));
        code.RequireConstructor<IMihomoDirectPublicationExecutor>(MihomoDirectPublicationCode.EntryType);
        code.RequireConstructor<ISquidReceiptVerifier>(SquidGatewayService.ReceiptVerifierEntryType);
    }

    public override void ConfigureServices(WebApplicationBuilder builder, ServerModuleContext context)
    {
        if (record.Quarantined) return;
        using var verified = Execution.AcquireOverview();
        using var subscription = SubscriptionExecution.Acquire();
        _ = subscription.Create<IProxySubscriptionNormalizer>("RelaxKonOS.ServerModule.Proxy.ProxySubscriptionNormalizer");
        subscription.RequireConstructor<IProxyQueuedSubscriptionExecutor>(ProxySubscriptionOperations.EntryType,
            typeof(IProxySubscriptionActions), typeof(IProxySubscriptionBatch));
        using var publication = MihomoDirectPublicationCode.Acquire(DirectPublication);
        using var squid = SquidReceiptExecution.Acquire();
        _ = squid.Create<ISquidReceiptVerifier>(SquidGatewayService.ReceiptVerifierEntryType);
        base.ConfigureServices(builder, context);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints, ServerModuleContext context)
    {
        if (!record.Quarantined) base.MapEndpoints(endpoints, context);
    }

    private static string ResolveEntry(InstalledModuleRecord record, string contentRoot)
    {
        var manifest = InstalledModuleStore.VerifyPackage(contentRoot, record);
        if (!MatchesManifest(manifest) || manifest.Rid != ModulePackagePlatform.CurrentRid)
            throw new ModulePackageException("module-package-installed-identity");
        return Path.Combine(InstalledModuleStore.ResolvePackageRoot(contentRoot, record.PackagePath), manifest.EntryAssembly);
    }
}
