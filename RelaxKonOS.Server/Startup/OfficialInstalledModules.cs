using System.Diagnostics.CodeAnalysis;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.SystemPerformance;
using RelaxKonOS.Server.Tailscale;
using RelaxKonOS.Server.Terminal;
using RelaxKonOS.Server.Tunnels;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.ServerModules.Packaging;

namespace RelaxKonOS.Server.Startup;

/// <summary>Marks an official in-process module adapter that replaces its compiled-in counterpart.</summary>
internal interface IOfficialInstalledModule : IInstalledModuleInfo
{
}

internal sealed record OfficialInstalledModuleDescriptor(
    string ModuleId,
    Func<ModulePackageManifest, bool> MatchesManifest,
    Action<string, ModulePackageManifest> VerifyStagedExecution,
    Func<InstalledModuleRecord, string, IServerModule> Create);

/// <summary>
/// Single source of truth for official in-process replaceable server modules: manifest matching,
/// staged execution verification, runtime instantiation, and shared verified entry resolution.
/// </summary>
internal static class OfficialInstalledModules
{
    private static readonly IReadOnlyDictionary<string, OfficialInstalledModuleDescriptor> ByModuleId =
        new OfficialInstalledModuleDescriptor[]
        {
            new(
                Modules.TailscaleModule.ModuleId,
                InstalledTailscaleModule.MatchesManifest,
                static (entry, _) => CollectibleTailscaleExecution.VerifyStagedExecution(entry),
                static (record, contentRoot) => new InstalledTailscaleModule(record, contentRoot)),
            new(
                ServerModules.FirewallId,
                InstalledFirewallModule.MatchesManifest,
                static (entry, _) => CollectibleFirewallExecution.VerifyStagedExecution(entry),
                static (record, contentRoot) => new InstalledFirewallModule(record, contentRoot)),
            new(
                ServerModules.GitId,
                InstalledGitModule.MatchesManifest,
                static (entry, _) => CollectibleGitExecution.VerifyStagedExecution(entry),
                static (record, contentRoot) => new InstalledGitModule(record, contentRoot)),
            new(
                ServerModules.DockerId,
                InstalledDockerModule.MatchesManifest,
                static (entry, _) => DockerComposeExecution.ValidateEntryPoints(entry),
                static (record, contentRoot) => new InstalledDockerModule(record, contentRoot)),
            new(
                ServerModules.ApplicationDeploymentsId,
                InstalledApplicationDeploymentsModule.MatchesManifest,
                static (entry, _) => ApplicationArchiveExecution.ValidateEntryPoint(entry),
                static (record, contentRoot) => new InstalledApplicationDeploymentsModule(record, contentRoot)),
            new(
                Modules.TunnelsModule.ModuleId,
                InstalledTunnelsModule.MatchesManifest,
                static (entry, _) => CollectibleTunnelExecution.VerifyStagedExecution(entry),
                static (record, contentRoot) => new InstalledTunnelsModule(record, contentRoot)),
            new(
                ServerModules.WebServerId,
                InstalledWebServerModule.MatchesManifest,
                static (entry, _) => WebServerExecutionCode.ValidateEntryPoints(entry),
                static (record, contentRoot) => new InstalledWebServerModule(record, contentRoot)),
            new(
                ServerModules.CertificatesId,
                InstalledCertificateModule.MatchesManifest,
                static (entry, _) => AcmeExecution.ValidateEntryPoint(entry),
                static (record, contentRoot) => new InstalledCertificateModule(record, contentRoot)),
            new(
                ServerModules.ProxyId,
                InstalledProxyModule.MatchesManifest,
                static (entry, _) => InstalledProxyModule.VerifyStagedExecution(entry),
                static (record, contentRoot) => new InstalledProxyModule(record, contentRoot)),
            new(
                ServerModules.SystemPerformanceId,
                InstalledSystemPerformanceModule.MatchesManifest,
                static (entry, manifest) => BundledPerformanceSource.Verify(
                    entry, manifest.Rid.StartsWith("win-", StringComparison.Ordinal)),
                static (record, contentRoot) => new InstalledSystemPerformanceModule(record, contentRoot)),
            new(
                ServerModules.TerminalId,
                InstalledTerminalModule.MatchesManifest,
                static (entry, _) => BundledTerminalPtyFactory.Verify(entry),
                static (record, contentRoot) => new InstalledTerminalModule(record, contentRoot)),
        }.ToDictionary(descriptor => descriptor.ModuleId, StringComparer.Ordinal);

    internal static bool MatchesManifest(ModulePackageManifest manifest) =>
        ByModuleId.TryGetValue(manifest.ModuleId, out var descriptor) && descriptor.MatchesManifest(manifest);

    internal static bool TryCreate(
        InstalledModuleRecord record,
        string contentRoot,
        [NotNullWhen(true)] out IServerModule? module)
    {
        if (record.Runtime == "in-process" && ByModuleId.TryGetValue(record.ModuleId, out var descriptor))
        {
            module = descriptor.Create(record, contentRoot);
            return true;
        }
        module = null;
        return false;
    }

    internal static void VerifyStagedExecution(string entry, ModulePackageManifest manifest)
    {
        if (ByModuleId.TryGetValue(manifest.ModuleId, out var descriptor) && descriptor.MatchesManifest(manifest))
            descriptor.VerifyStagedExecution(entry, manifest);
    }

    internal static bool MatchesOfficialInProcess(
        ModulePackageManifest manifest,
        string moduleId,
        string entryType,
        string assemblyFile,
        bool requireSupportedRid = false) =>
        manifest.ModuleId == moduleId
        && manifest.Purpose == "official"
        && manifest.Runtime == "in-process"
        && (!requireSupportedRid || manifest.Rid is "win-x64" or "win-arm64" or "linux-x64" or "linux-arm64")
        && manifest.EntryType == entryType
        && manifest.EntryAssembly == $"server/{manifest.Rid}/{assemblyFile}";

    internal static string ResolveVerifiedEntry(
        InstalledModuleRecord record,
        string contentRoot,
        Func<ModulePackageManifest, bool> matchesManifest)
    {
        if (record.Quarantined) throw new ModulePackageException("module-package-quarantined");
        var manifest = InstalledModuleStore.VerifyPackage(contentRoot, record);
        if (!matchesManifest(manifest) || manifest.Rid != ModulePackagePlatform.CurrentRid)
            throw new ModulePackageException("module-package-installed-identity");
        return Path.Combine(InstalledModuleStore.ResolvePackageRoot(contentRoot, record.PackagePath), manifest.EntryAssembly);
    }
}
