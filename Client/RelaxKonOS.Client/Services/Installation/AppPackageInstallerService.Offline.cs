using RelaxKonOS.Client.Apps.ComponentCenter;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.ManagedRuntimes.Catalog;
using RelaxKonOS.Protocol.Developer;

namespace RelaxKonOS.Client.Services.Installation;

public sealed partial class AppPackageInstallerService
{
    internal async Task<OfflineAppCatalog> BrowseOfflineAsync(string path, CancellationToken ct)
    {
        using var bundle = new OfflineComponentBundle(path);
        var snapshot = await _catalogSources.PreviewLocalAsync(bundle.SourceId, bundle, ct);
        if (snapshot.Catalog.Components.Count == 0
            || snapshot.Catalog.Components.SelectMany(component => component.Targets).Any(target => target.Installer.Type != "roapp"))
            throw RemoteCatalogRules.Error("offline_entry");
        return new OfflineAppCatalog(path, snapshot);
    }

    internal IReadOnlyList<OfflineAppRelease> OfflineReleases(OfflineAppCatalog catalog)
    {
        var desktop = RoappComponentInstallerProvider.Desktop;
        var snapshot = catalog.Snapshot;
        var index = ComponentCatalogFormat.Read<ComponentCatalogIndex>(snapshot.Metadata[snapshot.Publication.Catalog]);
        return snapshot.Catalog.Components.Select(component =>
        {
            var target = CompatibilityResolver.Resolve(component, desktop.Os, desktop.Architecture,
                target => target.Installer.Type == "roapp").Target;
            var installed = _packages.FindInstalled(component.Id);
            if (target is null)
                return new OfflineAppRelease(component.Id, installed, null, null, "app_installer.offline.platform");

            var declaring = RemoteCatalogRules.Resolve(index.Components.Single(entry => entry.Id == component.Id).Manifest);
            var path = RemoteCatalogRules.Resolve(target.Artifact.Reference!, declaring);
            var resource = snapshot.Publication.Resources.Single(entry => entry.Path == path);
            var release = new OfficialDesktopRelease(component.Id, target.Artifact.Version!, component.Name, null,
                resource.Sha256, resource.Bytes, null);
            var problem = InstalledProblem(release, installed)
                ?? (component.RequiredComponents.Any(id => _packages.FindInstalled(id) is null)
                    ? "app_installer.offline.dependencies" : null);
            return new OfflineAppRelease(component.Id, installed, release, path, problem);
        }).OrderBy(row => row.Release?.DisplayName ?? row.AppId, StringComparer.CurrentCulture).ToArray();
    }

    private static string? InstalledProblem(OfficialDesktopRelease release, DeveloperAppInfo? installed) =>
        installed?.Version == release.Version ? "app_installer.offline.current"
        : !OfficialDesktopCatalogRules.ValidVersion(release.Version) || !CanInstallRelease(release, installed)
            ? "app_installer.offline.older" : null;

    internal async Task<AppPackageCandidate> StageOfflineAsync(OfflineAppCatalog catalog, OfflineAppRelease choice, CancellationToken ct)
    {
        var row = OfflineReleases(catalog).Single(item => item.AppId == choice.AppId);
        if (row != choice || row.Problem is not null || row.Release is not { } release || row.ArtifactPath is not { } artifactPath)
            throw new InvalidOperationException("component.package_expectation_changed");

        using var bundle = new OfflineComponentBundle(catalog.Path);
        var snapshot = catalog.Snapshot;
        var path = NewStagingPath();
        try
        {
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await bundle.CopyAsync(snapshot.Policy, artifactPath, release.Bytes, output, ct);
            await using (var input = File.OpenRead(path))
            {
                if (input.Length != release.Bytes) throw RemoteCatalogRules.Error("digest_mismatch");
                await VerifyFrozenAsync(input, release.Sha256, ct);
            }

            var official = snapshot.Policy.Trust == "official" && OfficialDesktopPackages.IsExternalOfficialId(row.AppId);
            var manifest = official
                ? await _packages.InspectOfficialReleaseAsync(path, release, ct)
                : (await _packages.InspectAsync(path, ct)).Manifest;
            if (manifest.Id != release.AppId || manifest.Version != release.Version)
                throw RemoteCatalogRules.Error("artifact_identity_invalid");
            if (manifest.Dependencies?.Required is { Count: > 0 })
                throw new InvalidOperationException("app_installer.offline.dependencies");
            var platforms = ApplicationPlatformNames.Normalize(manifest.ClientPlatforms);
            if (platforms.Count > 0 && !platforms.Contains(ApplicationCompatibilityService.DetectClientPlatform(), StringComparer.Ordinal))
                throw new InvalidOperationException("app_installer.offline.platform");

            var icon = await ReadIconAsync(path, manifest.IconPath, ct);
            var accepted = await _catalogSources.AcceptLocalAsync(bundle.SourceId, bundle, snapshot, ct);
            var authorization = _catalogSources.Authorize(bundle.SourceId, row.AppId, RoappComponentInstallerProvider.Desktop);
            if (authorization.PolicyRevision != accepted.PolicyRevision || authorization.CatalogSequence != accepted.Publication.Sequence
                || authorization.ArtifactSha256 != release.Sha256)
                throw RemoteCatalogRules.Error("authorization_changed");
            return new AppPackageCandidate(path, Path.GetFileName(catalog.Path), manifest, row.Installed?.Version,
                DeleteWhenFinished: true, IconData: icon, ExpectedSha256: release.Sha256,
                CatalogSourceId: bundle.SourceId, CatalogAuthorization: authorization)
            {
                OfficialRelease = official ? release : null,
                ExpectedInstalledPath = row.Installed?.InstallationPath,
                CatalogComponentId = row.AppId,
                IsOfflineBundle = true,
            };
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }
}

internal sealed record OfflineAppCatalog(string Path, ComponentCatalogSourceSnapshot Snapshot);
internal sealed record OfflineAppRelease(string AppId, DeveloperAppInfo? Installed, OfficialDesktopRelease? Release,
    string? ArtifactPath, string? Problem);
