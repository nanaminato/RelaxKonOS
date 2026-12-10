using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Deployment;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ManagedRuntimes;

namespace RelaxKonOS.Client.Services.Modules;

internal sealed record ModuleDeploymentSnapshot(DeploymentTarget Target, ImmutableArray<DeploymentRelease> Releases,
    ImmutableDictionary<string, ServerModuleStoreItemDto> Store);

/// <summary>Projects module management facts and signed catalog metadata into the deployment planner.</summary>
internal sealed class ModuleDeploymentCatalog(ServerModuleManagementClient client)
{
    public async Task<ModuleDeploymentSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        var sources = await client.StoreSourcesAsync(cancellationToken);
        var store = ImmutableDictionary.CreateBuilder<string, ServerModuleStoreItemDto>(StringComparer.Ordinal);
        for (int? offset = 0; offset is { } position;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (position > 2048) throw new InvalidOperationException("deployment-module-catalog-limit");
            var page = await client.SearchStoreAsync(null, offset: position, cancellationToken: cancellationToken);
            foreach (var item in page.Items)
            {
                if (!item.RidCompatible || !item.HostApiCompatible || item.Revoked || item.BlockedBy.Count != 0)
                    continue;
                if (!store.TryAdd(Identity(item.SourceId, item.ReleaseId, item.ArtifactSha256), item))
                    throw new InvalidDataException("Duplicate module release in deployment catalog.");
            }
            offset = page.NextOffset;
        }

        var modules = await client.ReadAsync(cancellationToken);
        var installed = (await client.InstalledPackagesAsync(cancellationToken)).Items;
        var verifiedModules = await client.ReadAsync(cancellationToken);
        var verifiedInstalled = (await client.InstalledPackagesAsync(cancellationToken)).Items;
        var verifiedSources = await client.StoreSourcesAsync(cancellationToken);
        var target = Target(modules, installed, sources);
        if (target != Target(verifiedModules, verifiedInstalled, verifiedSources))
            throw new InvalidOperationException("deployment-snapshot-changed");

        var releases = ImmutableArray.CreateBuilder<DeploymentRelease>();
        foreach (var module in modules)
        {
            var package = installed.SingleOrDefault(item => item.ModuleId == module.Id);
            if (module is { ConfigurationWritable: true, EffectiveEnabled: false, DesiredEnabled: false,
                    RestartRequired: false, PendingOperationId: null }
                && !RequiresRecovery(module)
                && InstalledActivationVersion(module) is { } activationVersion)
            {
                ServerModuleStoreItemDto? signed = null;
                if (module.Packaging == "independent" && package is { Active: true, Quarantined: false }
                    && package.ArtifactSha256 == module.ArtifactDigest && package.Version == module.InstalledVersion)
                    store.TryGetValue(Identity(package.SourceId, package.ReleaseId, package.ArtifactSha256), out signed);

                if (module.Packaging == "bundled" || signed?.ModuleId == module.Id && signed.Version == activationVersion
                    && signed.ManifestSha256 == package!.ManifestSha256)
                {
                    var requirements = signed is null
                        ? module.Requires.Select(id => new DeploymentRequirement(Key(id)))
                        : package!.Dependencies.Select(ToRequirement);
                    var activationIdentity = signed is null ? module.ArtifactDigest!
                        : Identity(signed.SourceId, signed.ReleaseId, signed.ArtifactSha256);
                    releases.Add(new DeploymentRelease(Key(module.Id), activationVersion, activationIdentity, false,
                        [.. requirements], ObservedCapabilities(module))
                    {
                        ActivationOnly = true,
                        CurrentVersion = activationVersion,
                    });
                }
            }
            var effectiveVersion = EffectivePackageVersion(module);
            if (!IsEffective(module) || effectiveVersion is null)
                continue;
            string identity;
            if (module.Packaging == "independent")
            {
                if (package is not { Active: true, Quarantined: false } || package.Version != module.EffectiveVersion
                    || package.ArtifactSha256 != module.ArtifactDigest)
                    continue;
                identity = Identity(package.SourceId, package.ReleaseId, package.ArtifactSha256);
            }
            else
            {
                identity = module.ArtifactDigest ?? $"bundled/{module.Id}/{module.EffectiveVersion}";
            }
            var dependencies = module.Packaging == "independent"
                ? package!.Dependencies.Select(ToRequirement)
                : module.Requires.Select(id => new DeploymentRequirement(Key(id)));
            releases.Add(new DeploymentRelease(Key(module.Id), effectiveVersion, identity, true, [..dependencies],
                ObservedCapabilities(module)));
        }

        foreach (var entry in store)
        {
            var release = entry.Value;
            releases.Add(new DeploymentRelease(Key(release.ModuleId), release.Version, entry.Key, false,
                [..release.Dependencies.Select(ToRequirement)], Capabilities(release.Capabilities, release.CapabilityContractVersions))
            {
                CurrentVersion = modules.SingleOrDefault(item => item.Id == release.ModuleId)?.EffectiveVersion
                    ?? installed.SingleOrDefault(item => item.ModuleId == release.ModuleId)?.Version,
            });
        }

        return new ModuleDeploymentSnapshot(target, releases.ToImmutable(), store.ToImmutable());
    }

    public async Task<DeploymentTarget> ObserveAsync(CancellationToken cancellationToken)
    {
        var modules = await client.ReadAsync(cancellationToken);
        var installed = (await client.InstalledPackagesAsync(cancellationToken)).Items;
        var sources = await client.StoreSourcesAsync(cancellationToken);
        return Target(modules, installed, sources);
    }

    private static DeploymentTarget Target(IReadOnlyList<ServerModuleDto> modules,
        IReadOnlyList<ServerInstalledModuleDto> installed, ServerModuleStoreSourcePageDto sources)
    {
        var state = modules.OrderBy(module => module.Id, StringComparer.Ordinal).Select(module => new
        {
            module.Id, module.DesiredRevision, module.EffectiveRevision, module.ProcessGeneration,
            module.DesiredVersion, module.EffectiveVersion, module.InstalledVersion, module.ArtifactDigest,
            module.DesiredEnabled, module.EffectiveEnabled, module.RecoveryState, module.RestartRequired,
            RequiresRecovery = RequiresRecovery(module),
            module.PendingOperationId, module.Packaging, module.TrustState, module.ConfigurationWritable,
            Requires = module.Requires.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
            Capabilities = ObservedCapabilities(module).OrderBy(capability => capability.Key, StringComparer.Ordinal)
        });
        var packages = installed.OrderBy(package => package.ModuleId, StringComparer.Ordinal).Select(package => new
        {
            package.ModuleId, package.Version, package.SourceId, package.ReleaseId,
            package.ArtifactSha256, package.ManifestSha256, package.Active, package.Quarantined,
            Dependencies = package.Dependencies.OrderBy(dependency => dependency.ModuleId, StringComparer.Ordinal),
        });
        return new DeploymentTarget(modules[0].ServiceId!, Digest(new { Modules = state, Packages = packages }), CatalogRevision(sources));
    }

    internal static string CatalogRevision(ServerModuleStoreSourcePageDto sources) => Digest(new
    {
        sources.CatalogRevision,
        Sources = sources.Sources.OrderBy(source => source.SourceId, StringComparer.Ordinal)
    });

    private static string Digest<T>(T value) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private static DeploymentPackageKey Key(string id) => new(DeploymentPackageKind.ServerModule, id);

    internal static bool RequiresRecovery(ServerModuleDto module) =>
        module.RecoveryState != "none" || module.TrustState == "quarantined" || module.Residency?.State == "faulted";

    internal static bool IsEffective(ServerModuleDto module) =>
        module.EffectiveEnabled && !module.RestartRequired && !RequiresRecovery(module);

    internal static string? EffectivePackageVersion(ServerModuleDto module)
    {
        if (RuntimeSemanticVersion.TryParse(module.EffectiveVersion, out var version)) return version.Normalized;
        // Bundled modules advertise the host assembly version. A zero revision has the same
        // precedence as its three-component package version.
        return module.Packaging == "bundled" ? BundledPackageVersion(module.EffectiveVersion) : null;
    }

    internal static string? InstalledActivationVersion(ServerModuleDto module)
    {
        if (module.ArtifactDigest is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigitLower))
            return null;

        return module switch
        {
            { Packaging: "bundled", TrustState: "host" } => BundledPackageVersion(module.InstalledVersion),
            { Packaging: "independent", TrustState: "installed" } when
                RuntimeSemanticVersion.TryParse(module.InstalledVersion, out var version) => version.Normalized,
            _ => null,
        };
    }

    private static string? BundledPackageVersion(string? value) =>
        RuntimeSemanticVersion.TryParse(value, out var version) ? version.Normalized
        : Version.TryParse(value, out var assembly) && assembly.Revision == 0 ? assembly.ToString(3) : null;

    internal static DeploymentRequirement ToRequirement(ServerModuleReleaseDependencyDto dependency) =>
        new(Key(dependency.ModuleId), dependency.MinimumVersion, dependency.MaximumVersionExclusive);

    private static string Identity(string sourceId, string releaseId, string digest) =>
        $"{sourceId}/{releaseId}/{digest}";

    internal static ImmutableDictionary<string, string> ObservedCapabilities(ServerModuleDto module) =>
        Capabilities(module.Capabilities, module.CapabilityContractVersions);

    private static ImmutableDictionary<string, string> Capabilities(IEnumerable<string> capabilities,
        IReadOnlyDictionary<string, string>? contractVersions) =>
        capabilities.Distinct(StringComparer.Ordinal).ToImmutableDictionary(name => name,
            name => contractVersions?.GetValueOrDefault(name) ?? "", StringComparer.Ordinal);
}
