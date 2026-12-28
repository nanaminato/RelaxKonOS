using RelaxKonOS.ServerModules.Packaging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Startup.Modules;
using RelaxKonOS.Server.Terminal;
using RoyalTerminal.Terminal;

namespace RelaxKonOS.Server.Startup;

internal sealed class InstalledTerminalModule(InstalledModuleRecord record, string contentRoot)
    : TerminalModule, IOfficialInstalledModule
{
    public string InstalledVersion => record.Version;
    public string ArtifactDigest => record.ArtifactSha256;
    public string SourceId => record.SourceId;
    public string TrustState => record.Quarantined ? "quarantined" : "installed";

    internal static bool MatchesManifest(ModulePackageManifest manifest) =>
        OfficialInstalledModules.MatchesOfficialInProcess(manifest, ServerModules.TerminalId,
            BundledTerminalPtyFactory.EntryType, BundledTerminalPtyFactory.AssemblyFile, requireSupportedRid: true)
        && manifest.Capabilities is [ServerCapabilities.Terminal] && manifest.Dependencies is [];

    public override void ConfigureServices(WebApplicationBuilder builder, ServerModuleContext context)
    {
        if (!record.Quarantined) base.ConfigureServices(builder, context);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints, ServerModuleContext context)
    {
        if (!record.Quarantined) base.MapEndpoints(endpoints, context);
    }

    private protected override IPtyFactory CreateLocalFactory() =>
        BundledTerminalPtyFactory.Create(OfficialInstalledModules.ResolveVerifiedEntry(record, contentRoot, MatchesManifest));
}
