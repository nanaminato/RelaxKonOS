using RelaxKonOS.ServerModules.Packaging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Startup.Modules;
using RelaxKonOS.Server.Tunnels;

namespace RelaxKonOS.Server.Startup;

internal sealed class InstalledTunnelsModule(InstalledModuleRecord record, string contentRoot)
    : TunnelsModule, IOfficialInstalledModule
{
    public string InstalledVersion => record.Version;
    public string ArtifactDigest => record.ArtifactSha256;
    public string SourceId => record.SourceId;
    public string TrustState => record.Quarantined ? "quarantined" : "installed";

    internal static bool MatchesManifest(ModulePackageManifest manifest) =>
        OfficialInstalledModules.MatchesOfficialInProcess(manifest, ModuleId,
            CollectibleTunnelExecution.EntryType, CollectibleTunnelExecution.AssemblyFile)
        && manifest.Capabilities is [ServerCapabilities.Tunnels] && manifest.Dependencies is [];

    public override void ConfigureServices(WebApplicationBuilder builder, ServerModuleContext context)
    {
        if (record.Quarantined) return;
        using var execution = LoadExecution();
        base.ConfigureServices(builder, context);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints, ServerModuleContext context)
    {
        if (!record.Quarantined) base.MapEndpoints(endpoints, context);
    }

    private protected override CollectibleTunnelExecution LoadExecution() =>
        new(OfficialInstalledModules.ResolveVerifiedEntry(record, contentRoot, MatchesManifest));
}
