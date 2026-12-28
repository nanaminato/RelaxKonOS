using RelaxKonOS.ServerModules.Packaging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Startup.Modules;
using RelaxKonOS.Server.SystemPerformance;
using RelaxKonOS.ServerModule.SystemPerformance.Contracts;

namespace RelaxKonOS.Server.Startup;

internal sealed class InstalledSystemPerformanceModule(InstalledModuleRecord record, string contentRoot)
    : SystemPerformanceModule, IOfficialInstalledModule
{
    public string InstalledVersion => record.Version;
    public string ArtifactDigest => record.ArtifactSha256;
    public string SourceId => record.SourceId;
    public string TrustState => record.Quarantined ? "quarantined" : "installed";

    internal static bool MatchesManifest(ModulePackageManifest manifest) =>
        OfficialInstalledModules.MatchesOfficialInProcess(manifest, ServerModules.SystemPerformanceId,
            BundledPerformanceSource.EntryType(manifest.Rid.StartsWith("win-", StringComparison.Ordinal)),
            BundledPerformanceSource.AssemblyFile, requireSupportedRid: true)
        && manifest.Capabilities is { Length: 2 } capabilities && capabilities.Contains(ServerCapabilities.Metrics)
        && capabilities.Contains(ServerCapabilities.Processes) && manifest.Dependencies is [];

    public override void ConfigureServices(WebApplicationBuilder builder, ServerModuleContext context)
    {
        if (!record.Quarantined) base.ConfigureServices(builder, context);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints, ServerModuleContext context)
    {
        if (!record.Quarantined) base.MapEndpoints(endpoints, context);
    }

    private protected override ISystemPerformanceSource CreateSource() =>
        BundledPerformanceSource.Create(OfficialInstalledModules.ResolveVerifiedEntry(record, contentRoot, MatchesManifest));
}
