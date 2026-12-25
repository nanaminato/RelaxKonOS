using RelaxKonOS.App.ComponentCenter;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Services;
using RelaxKonOS.ManagedRuntimes;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.AppInstaller.ViewModels;
using RelaxKonOS.Client.Apps.ComponentCenter;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.ProxyServer;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Deployment;
using RelaxKonOS.ManagedRuntimes.Catalog;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Runtime;

internal static class RoappCatalogChecks
{
    public static void Run(ShellSettings settings)
    {
        var task = RunAsync(settings);
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (!task.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        if (!task.IsCompleted) throw new Exception("Local package test timed out.");
        task.GetAwaiter().GetResult();
    }
    private static async Task RunAsync(ShellSettings settings)
    {
        var parent = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, ".tmp"));
        var root = Path.Combine(parent, "roapp-catalog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "manifests"));
        Directory.CreateDirectory(Path.Combine(root, "packages"));
        using var services = new ServiceCollection().BuildServiceProvider();
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        var applications = new ApplicationManager(windows, services);
        var permissions = new Permissions();
        var packages = new DeveloperPackageManager(applications, null!, windows, permissions, new Diagnostics(),
            new VirtualSystemDrive(Path.Combine(root, "drive")));
        using var catalogSources = new ComponentCatalogSourceStore(Path.Combine(root, "catalog-trust"), "test-desktop", new DirectoryTransport(root));
        var installer = new AppPackageInstallerService(packages, null!, catalogSources);
        var provider = new RoappComponentInstallerProvider(installer);
        var source = new LocalCatalogSource(root, "test-local-source");
        var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        const string id = "example.catalog-app";
        var packagePath = Path.Combine(root, "packages", "example.roapp");
        async Task PublishAsync(string version)
        {
            var entryType = typeof(RelaxKonOS.App.SshFiles.SshFilesApp);
            if (File.Exists(packagePath)) File.Delete(packagePath);
            using (var archive = ZipFile.Open(packagePath, ZipArchiveMode.Create))
            {
                await using (var entry = archive.CreateEntry("manifest.json").Open())
                    await JsonSerializer.SerializeAsync(entry, new DeveloperPackageManifest(id, "Catalog fixture", version,
                        "lib/fixture.dll", entryType.FullName!, RequestedPermissions: [], PermissionModelVersion: 2), json);
                archive.CreateEntryFromFile(entryType.Assembly.Location, "lib/fixture.dll");
            }
            var digest = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(packagePath)));
            var target = new ComponentInstallTarget(RoappComponentInstallerProvider.Desktop.Os,
                [RoappComponentInstallerProvider.Desktop.Architecture], new("roapp", true), "DesktopApp", false,
                new("catalog"), new("catalog-artifact", Format: "roapp", Reference: "../packages/example.roapp", Sha256: digest, Version: version));
            var manifest = new ComponentManifest(1, id, id, "system", "Fixture", "fixture.description", "Application", id,
                [], [], [], [id], [target]);
            await File.WriteAllTextAsync(Path.Combine(root, "manifests", "example.json"), JsonSerializer.Serialize(manifest, json));
            await File.WriteAllTextAsync(Path.Combine(root, "catalog.json"), JsonSerializer.Serialize(new ComponentCatalogIndex(1,
                [new(id, "./manifests/example.json")], []), json));
        }
        try
        {
            await PackageDiscoveryChecks.RunAsync(root);
            await PublishAsync("1.0.0");
            await StagingInterruptionChecks.RunAsync(root, packagePath, id, PublishAsync);
            await PublishAsync("1.0.0");
            var auth = DispatchProxy.Create<IAuthSession, RecoveryArchiveAuth>();
            var actor = (RecoveryArchiveAuth)(object)auth;
            var transport = new RecoveryArchiveTransport { Bytes = await File.ReadAllBytesAsync(packagePath) };
            var dispatch = new RecoveryDispatchHandler { InnerHandler = new AuthenticatedHttpHandler(auth) { InnerHandler = transport } };
            using var archiveHttp = new HttpClient(dispatch);
            var files = new ExplorerClient(archiveHttp, auth, new UsageMemoryStore(Path.Combine(root, "archive-memory.json")));
            var serverInstaller = new AppPackageInstallerService(packages, files, catalogSources, auth);
            var serverJournalPath = Path.Combine(root, "server-archive-recovery");
            var serverJournal = new FileDeploymentJournal(serverJournalPath);
            var serverDeployment = new JointAppDeploymentService(null!, auth, serverInstaller, packages, applications, serverJournal);
            var remoteArchive = await serverInstaller.StageServerPackageAsync("/archives/example.roapp");
            actor.DuringServiceIdRead = actor.ReplaceLogin;
            try
            {
                await serverDeployment.PrepareAsync(remoteArchive, [], CancellationToken.None);
                throw new Exception("Preparing a server archive accepted a replaced login.");
            }
            catch (InvalidOperationException error) when (error.Message == "deployment-account-changed") { }
            finally { actor.DuringServiceIdRead = null; }
            var remoteReview = await serverDeployment.PrepareAsync(remoteArchive, [], CancellationToken.None);
            actor.DuringServiceIdRead = actor.ReplaceLogin;
            try
            {
                await serverDeployment.ExecuteAsync(remoteReview, CancellationToken.None);
                throw new Exception("Executing a server archive accepted a replaced login.");
            }
            catch (InvalidOperationException error) when (error.Message == "deployment-account-changed") { }
            finally { actor.DuringServiceIdRead = null; }
            await using (var lease = await serverJournal.OpenAsync(remoteReview.Plan, CancellationToken.None))
                await lease.SaveAsync(new DeploymentCheckpoint(0, false), CancellationToken.None);
            serverInstaller.Discard(remoteArchive);
            var reopenedServer = new JointAppDeploymentService(null!, auth, serverInstaller, packages, applications,
                new FileDeploymentJournal(serverJournalPath));
            var reviewedServer = actor.ServiceId;
            actor.ServiceId = "http://another-fixture.invalid";
            Check((await reopenedServer.RecoverArchivesAsync([], CancellationToken.None)).Count == 0 && transport.Downloads == 1,
                "Changing servers must prevent even a download of a recorded server archive.");
            actor.ServiceId = reviewedServer;
            actor.DuringServiceIdRead = actor.ReplaceLogin;
            Check((await reopenedServer.RecoverArchivesAsync([], CancellationToken.None)).Count == 0 && transport.Downloads == 1,
                "Re-login to the same account and server during journal lookup must invalidate that recovery attempt.");
            actor.DuringServiceIdRead = null;
            var recoveredServer = (await reopenedServer.RecoverArchivesAsync([], CancellationToken.None)).Single();
            try
            {
                Check(recoveredServer.ServerArchive == remoteArchive.ServerArchive
                    && recoveredServer.LocalPath != remoteArchive.LocalPath && transport.Downloads == 2
                    && packages.FindInstalled(id) is null,
                    "Reopening the journal must stage the server archive again without installing it.");
                Check((await reopenedServer.FindPendingAsync(recoveredServer, CancellationToken.None, localOnly: true))?.Plan.Id == remoteReview.Plan.Id,
                    "A re-downloaded server archive must match the original pending plan.");
                actor.DuringServiceIdRead = actor.ReplaceLogin;
                Check(await reopenedServer.FindPendingAsync(recoveredServer, CancellationToken.None, localOnly: true) is null,
                    "Replacing the login during lookup must invalidate even a local plan backed by a server archive.");
                actor.DuringServiceIdRead = null;
            }
            finally { serverInstaller.Discard(recoveredServer); }
            transport.Bytes = [.. transport.Bytes, 0];
            Check((await reopenedServer.RecoverArchivesAsync([], CancellationToken.None)).Count == 0 && transport.Downloads == 3,
                "A server archive whose bytes changed must not enter the recovery queue.");
            actor.DuringTokenRefresh = () => actor.ServiceId = "http://another-fixture.invalid";
            Check((await reopenedServer.RecoverArchivesAsync([], CancellationToken.None)).Count == 0 && transport.Downloads == 3,
                "A login switch during token lookup must not send an archive request.");
            actor.DuringTokenRefresh = null;
            actor.ServiceId = reviewedServer;
            dispatch.BeforeAuthentication = () => actor.ServiceId = "http://another-fixture.invalid";
            Check((await reopenedServer.RecoverArchivesAsync([], CancellationToken.None)).Count == 0 && transport.Downloads == 3,
                "A login switch between URI construction and authentication must not send an archive request.");
            actor.ServiceId = reviewedServer;
            var originCurrent = true;
            dispatch.BeforeAuthentication = () => originCurrent = false;
            await RejectAsync(() => files.DownloadAsync("/archives/example.roapp", isCurrent: () => originCurrent),
                "a download whose calling operation lost its original login");
            Check(transport.Downloads == 3, "The download must enforce the caller's login guard at dispatch.");
            dispatch.BeforeAuthentication = null;
            transport.Bytes = await File.ReadAllBytesAsync(packagePath);
            await using (var lease = await serverJournal.OpenAsync(remoteReview.Plan, CancellationToken.None))
                await lease.SaveAsync(new DeploymentCheckpoint(0, false) { RequiresReview = true }, CancellationToken.None);
            using (var recovery = new AppInstallerViewModel(serverInstaller) { JointDeployment = reopenedServer })
            {
                await recovery.OpenAsync();
                Check(recovery.CurrentPackage is { RequiresDeploymentReview: true }
                    && recovery.Status.Resolve() == RelaxKonOS.Client.Localization.LocalizedText.Get("app_installer.deployment.review_again")
                    && packages.FindInstalled(id) is null,
                    "Recovered archives requiring review must show that fact before installation.");
            }
            var plan = await provider.PlanAsync(source, id);
            using (var review = new AppInstallerViewModel(installer) { AllowPackageSelection = false })
            {
                await review.QueueCatalogPlanAsync(plan);
                Check(packages.FindInstalled(id) is null && review.HasPackage && review.CurrentPackage!.ExpectedSha256 is not null,
                    "catalog planning opens review without installing or granting permissions");
                await File.AppendAllTextAsync(plan.Package.LocalPath, "changed-after-review");
                await RejectAsync(() => installer.InstallAsync(plan.Package), "staged bytes changed after plan");
            }
            plan = await provider.PlanAsync(source, id);
            // Once staged, later catalog/source changes cannot substitute the reviewed bytes.
            await File.WriteAllTextAsync(packagePath, "source replaced");
            File.Delete(Path.Combine(root, "catalog.json"));
            var installed = await installer.InstallAsync(plan.Package);
            Check(installed.Version == "1.0.0" && packages.FindInstalled(id)?.Version == "1.0.0"
                && !applications.IsBuiltIn(new(id)), "existing installer installs exact frozen package after catalog removal without BuiltIn trust");
            await PublishAsync("1.0.1");
            var update = await provider.PlanAsync(source, id);
            var stale = await provider.PlanAsync(source, id);
            Check(update.Package.InstalledVersion == "1.0.0", "update plan freezes installed version");
            await installer.InstallAsync(update.Package);
            await RejectAsync(() => installer.InstallAsync(stale.Package), "installed version changed after planning");
            installer.Discard(stale.Package);
            Check(packages.FindInstalled(id)?.Version == "1.0.1" && permissions.Clears == 2,
                "domain update remains authoritative and resets permission decisions");
            await packages.UninstallAsync(id);
            Check(packages.FindInstalled(id) is null, "domain uninstall remains independent of catalog");
            Console.WriteLine("Local .roapp catalog plan/review/install/update checks passed.");

            using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var draft = new CatalogSourceDraft
            {
                SourceId = "desktop-test-source", PublisherId = "example", DisplayName = "Reviewed publisher",
                BaseUri = "https://desktop.example/catalog/", KeyId = "publisher-key",
                PublicKeySpki = Convert.ToBase64String(signingKey.ExportSubjectPublicKeyInfo()), MaximumValiditySeconds = "604800"
            };
            using var sources = new CatalogSourcesViewModel(catalogSources, draft);
            sources.ReviewCommand.Execute(null);
            Check(sources.IsReviewing && sources.CanConfirm && catalogSources.Revision == 0, "review alone cannot trust a source: " + sources.Notice + " / " + sources.IsReviewing + " / " + sources.CanConfirm + " / " + catalogSources.Revision);
            draft.AllowApt = true;
            Check(!sources.IsReviewing && !sources.CanConfirm, "changing provider scope invalidates the displayed approval");
            draft.AllowApt = false; sources.ReviewCommand.Execute(null); sources.ConfirmCommand.Execute(null);
            Check(catalogSources.Sources().Single().Policy.InstallerProviders.SequenceEqual(["roapp"]), "only the explicitly reviewed provider allow-list is approved");
            var now = DateTimeOffset.UtcNow;
            var envelope = await ComponentCatalogPublisher.BuildAsync(root, "desktop-test-source", "example", 1, "publisher-key", signingKey,
                now.AddMinutes(-1), now.AddDays(7).AddMinutes(-1), [], []);
            await File.WriteAllBytesAsync(Path.Combine(root, "catalog.signed.json"), envelope);
            await sources.RefreshCommand.ExecuteAsync(new CatalogSourceRow(catalogSources.Sources().Single()));
            Check(catalogSources.Sources().Single().Status == "ready" && packages.FindInstalled(id) is null, "signed refresh discovers but never installs a package");
            ComponentCatalog.UseSources(catalogSources);
            Check(ComponentCatalog.Find(id)?.IsDesktop == true && ComponentCatalog.RemoteSourceId(id) == "desktop-test-source"
                && ComponentCatalog.LaunchGate(id) is null, "remote data adds a desktop component without rewriting built-in launch gates");
            using var runtime = new ProxyServerRuntimeViewModel(DispatchProxy.Create<IRuntimeCatalogClient, DisplayOnlyRuntime>());
            using var center = new ComponentCenterViewModel(new ComponentCenterSearchState(), runtime, new(), "https://host.example/", Guid.NewGuid());
            RoappComponentInstallPlan? selectedPlan = null;
            center.ReviewDesktopPackageAsync = async componentId =>
                selectedPlan = await provider.PlanAsync(ComponentCatalog.SourceFor(componentId), componentId);
            center.SelectedNode = center.VisibleRoots.SelectMany(node => node.VisibleDescendantsAndSelf())
                .Single(node => node.ComponentId == id);
            Check(center.ShowDesktopPackage && center.ReviewDesktopCatalogPackageCommand.CanExecute(null),
                "the signed catalog entry is selectable and installable from Component Center");
            await center.ReviewDesktopCatalogPackageCommand.ExecuteAsync(null);
            var remotePlan = selectedPlan ?? throw new InvalidOperationException("Component Center did not stage the selected release.");
            Check(remotePlan.ComponentId == id && remotePlan.Package.Manifest.Id == id && packages.FindInstalled(id) is null,
                "Component Center stages the selected desktop release for review without installing it");
            Check(remotePlan.Package.CatalogAuthorization is not null, "remote plan freezes durable source authorization");
            var deploymentPath = Path.Combine(root, "joint-deployment");
            var journal = new FileDeploymentJournal(deploymentPath);
            var deployment = new JointAppDeploymentService(null!, null!, installer, packages, applications, journal);
            var reviewed = await deployment.PrepareAsync(remotePlan.Package, [], CancellationToken.None);
            var expiredPlan = reviewed.Plan with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) };
            await using (var lease = await journal.OpenAsync(expiredPlan, CancellationToken.None))
                await lease.SaveAsync(new DeploymentCheckpoint(0, false), CancellationToken.None);
            installer.Discard(remotePlan.Package);
            Check(!File.Exists(remotePlan.Package.LocalPath), "Recovery starts after the original staged archive is removed.");
            var refreshedEnvelope = await ComponentCatalogPublisher.BuildAsync(root, "desktop-test-source", "example", 2,
                "publisher-key", signingKey, now.AddMinutes(-1), now.AddDays(7).AddMinutes(-1), [], []);
            await File.WriteAllBytesAsync(Path.Combine(root, "catalog.signed.json"), refreshedEnvelope);
            await catalogSources.RefreshAsync("desktop-test-source");
            var reopenedBytes = new AppPackageInstallerService(packages, null!, catalogSources);
            var reopened = new JointAppDeploymentService(null!, null!, reopenedBytes, packages, applications,
                new FileDeploymentJournal(deploymentPath));
            selectedPlan = null;
            await center.ReviewDesktopCatalogPackageCommand.ExecuteAsync(null);
            var restaged = selectedPlan?.Package
                ?? throw new InvalidOperationException("Reopening Component Center did not stage the selected release.");
            try
            {
                Check(restaged.LocalPath != remotePlan.Package.LocalPath && restaged.CatalogAuthorization?.CatalogSequence == 2,
                    "opening the same catalog entry again obtains a new temporary file under the refreshed source");
                var pending = await reopened.FindPendingAsync(restaged, CancellationToken.None);
                Check(pending?.Plan.Id == reviewed.Plan.Id && packages.FindInstalled(id) is null,
                    "the installer finds the original plan for the restaged catalog entry before making changes");
                using var catalogReview = new AppInstallerViewModel(reopenedBytes) { JointDeployment = reopened };
                await catalogReview.QueueCatalogPlanAsync(selectedPlan!);
                Check(catalogReview.CurrentPackage is { IsRecoveredDeployment: true }
                    && catalogReview.Status.Resolve() == RelaxKonOS.Client.Localization.LocalizedText.Get("app_installer.deployment.resume_pending")
                    && packages.FindInstalled(id) is null,
                    "the reopened Component Center installer identifies a started plan even after its initial confirmation window expires");
                var invalidJournal = new FileDeploymentJournal(Path.Combine(root, "invalid-joint-deployment"));
                var invalidDeployment = new JointAppDeploymentService(null!, null!, reopenedBytes, packages, applications, invalidJournal);
                await using (var lease = await invalidJournal.OpenAsync(reviewed.Plan, CancellationToken.None))
                    await lease.SaveAsync(new DeploymentCheckpoint(0, false) { RequiresReview = true }, CancellationToken.None);
                Check(await invalidDeployment.FindPendingAsync(restaged, CancellationToken.None) is null,
                    "the invalidated plan cannot be resumed for execution");
                using var invalidReview = new AppInstallerViewModel(reopenedBytes) { JointDeployment = invalidDeployment };
                await invalidReview.QueueCatalogPlanAsync(selectedPlan!);
                Check(invalidReview.CurrentPackage is { RequiresDeploymentReview: true }
                    && invalidReview.Status.Resolve() == RelaxKonOS.Client.Localization.LocalizedText.Get("app_installer.deployment.review_again"),
                    "reopening the catalog entry explains that the previous plan needs a new review");
            }
            finally { reopenedBytes.Discard(restaged); }
            var recovered = (await reopened.RecoverArchivesAsync([], CancellationToken.None)).Single();
            try
            {
                Check(recovered.IsRecoveredDeployment && recovered.LocalPath != remotePlan.Package.LocalPath
                    && recovered.CatalogAuthorization?.CatalogSequence == 2 && packages.FindInstalled(id) is null,
                    "Recovery stages the same reviewed release under the current signed catalog without installing.");
                var resume = await reopened.FindPendingAsync(recovered, CancellationToken.None, localOnly: true);
                Check(resume?.Plan.Id == reviewed.Plan.Id, "The recovered archive must resume the original deployment.");
                await reopened.ExecuteAsync(resume!, CancellationToken.None);
                Check(!File.Exists(recovered.LocalPath), "A verified deployment cleans up the recovered archive.");
            }
            finally { reopenedBytes.Discard(recovered); }
            Check(packages.FindInstalled(id)?.Version == "1.0.1" && !applications.IsBuiltIn(new(id)), "remote signed package uses the real domain installer without BuiltIn promotion");
            var revokedPlan = await provider.PlanAsync(ComponentCatalog.SourceFor(id), id);
            Check(revokedPlan.Package.IsRepair && !revokedPlan.Package.IsUpdate, "same-version reinstall is a repair, never an upgrade");
            sources.EditCommand.Execute(new CatalogSourceRow(catalogSources.Sources().Single()));
            RenderSources(settings, sources);
            sources.CancelReviewCommand.Execute(null);
            Check(!sources.IsReviewing && sources.Notice.IsEmpty, "Cancel leaves no stale review prompt.");
            catalogSources.SetEnabled("desktop-test-source", false, catalogSources.Revision);
            await RejectAsync(() => installer.InstallAsync(revokedPlan.Package), "source disabled after review");
            installer.Discard(revokedPlan.Package);
            Check(packages.FindInstalled(id)?.Version == "1.0.1", "source disable preserves installed facts");
            await packages.UninstallAsync(id);
            Console.WriteLine("Remote .roapp source review, signed deployment recovery, installation and disable checks passed.");
        }
        finally
        {
            ComponentCatalog.UseSources(null);
            catalogSources.Dispose();
            if (!Path.GetFullPath(root).StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new Exception("Unsafe test cleanup");
            try { Directory.Delete(root, true); }
            catch (Exception error) when (OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException)
            {
                // A collectible load context can retain a fixture assembly until this process exits.
            }
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task RejectAsync(Func<Task> action, string message)
    {
        try { await action(); }
        catch (Exception error) when (error is InvalidOperationException or RuntimePolicyException) { return; }
        throw new Exception("Accepted " + message);
    }
    private static void RenderSources(ShellSettings settings, CatalogSourcesViewModel sources)
    {
        var language = settings.Language; var appearance = settings.Appearance;
        var output = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "component-sources"); Directory.CreateDirectory(output);
        try
        {
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            foreach (var dark in new[] { false, true })
            {
                settings.Language = culture;
                settings.Appearance = appearance with { Mode = dark ? RelaxKonOS.Protocol.Desktop.ThemeKind.Dark : RelaxKonOS.Protocol.Desktop.ThemeKind.Light };
                var view = new CatalogSourcesView { DataContext = sources };
                var window = new Window { Width = 900, Height = 950, Content = new ScrollViewer
                {
                    Content = view, Padding = new Thickness(24, 20),
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
                } };
                window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                Check(view.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible
                    && Equals(button.Command, sources.ConfirmCommand) && button.IsEnabled), "explicit source approval is visible and enabled only after review");
                var labels = view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).ToArray();
                Check(labels.Count(t => t.Text == sources.Labels("component_center.sources.review_notice")) == 1,
                    "The signature warning appears exactly once during review.");
                foreach (var key in new[] { "key_fingerprints", "policy_digest", "lifetime", "providers", "sequence", "review" })
                    Check(labels.Any(t => t.Text == sources.Labels("component_center.sources." + key)), "Missing label " + key);
                Check(labels.OfType<SelectableTextBlock>().Any(t => t.Text == sources.ReviewFingerprint),
                    "The exact policy digest can be selected for comparison.");
                using var bitmap = new RenderTargetBitmap(new PixelSize(900, 950)); bitmap.Render(window);
                bitmap.Save(Path.Combine(output, culture + (dark ? "-dark" : "-light") + ".png"));
                window.Width = 360;
                window.Height = 500;
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                var confirm = view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Command, sources.ConfirmCommand));
                confirm.BringIntoView();
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                Check(confirm.TranslatePoint(default, window) is { } point && point.Y >= 0 &&
                    point.Y + confirm.Bounds.Height <= window.Bounds.Height + 1, "Narrow source review reaches confirmation.");
                var cancel = view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Command, sources.CancelReviewCommand));
                Check(cancel.TranslatePoint(default, window) is { } cancelPoint &&
                    cancelPoint.Y + cancel.Bounds.Height <= window.Bounds.Height + 1 &&
                    cancelPoint.X + cancel.Bounds.Width <= window.Bounds.Width,
                    "Narrow review keeps cancellation in view alongside confirmation.");
                var digest = labels.OfType<SelectableTextBlock>().Single(t => t.Text == sources.ReviewFingerprint);
                Check(digest.Bounds.Height > 24 && digest.TranslatePoint(default, window) is { } origin &&
                    origin.X + digest.Bounds.Width <= window.Bounds.Width, "The entire digest wraps within the narrow review.");
                using var compact = new RenderTargetBitmap(new PixelSize(360, 500));
                compact.Render(window);
                compact.Save(Path.Combine(output, "compact-" + culture + (dark ? "-dark" : "-light") + ".png"));
                window.Close(); Dispatcher.UIThread.RunJobs();
            }
        }
        finally { settings.Language = language; settings.Appearance = appearance; }
    }
    private sealed class DirectoryTransport(string root) : IComponentCatalogTransport
    {
        public async Task CopyAsync(ComponentCatalogSourcePolicy policy, string path, long maximumBytes, Stream destination, CancellationToken ct)
        {
            await using var input = await new LocalCatalogSource(root, policy.SourceId).OpenAsync(path, "catalog.json", ct);
            if (input.Length > maximumBytes) throw new IOException("Bounded fixture transport");
            await input.CopyToAsync(destination, ct);
        }
    }
    internal sealed class Diagnostics : IAppActivationDiagnostics { public void Record(string message) { } }
    public class RecoveryArchiveAuth : TailscaleScopeAuthFixture
    {
        private SessionDto? replacementLogin;
        public Action? DuringTokenRefresh { get; set; }
        public Action? DuringServiceIdRead { get; set; }

        public void ReplaceLogin()
        {
            var getter = typeof(IAuthSession).GetProperty(nameof(IAuthSession.CurrentSession))!.GetMethod;
            var original = (SessionDto)base.Invoke(getter, null)!;
            replacementLogin = original with { Id = Guid.NewGuid() };
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "get_ServiceId") DuringServiceIdRead?.Invoke();
            if (method?.Name == "get_CurrentSession" && replacementLogin is not null) return replacementLogin;
            if (method?.Name != nameof(IAuthSession.GetAccessTokenAsync)) return base.Invoke(method, args);
            DuringTokenRefresh?.Invoke();
            return Task.FromResult<string?>("fixture-access-token");
        }
    }

    private sealed class RecoveryArchiveTransport : HttpMessageHandler
    {
        public byte[] Bytes { get; set; } = [];
        public int Downloads { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check(request.Method == HttpMethod.Get && request.RequestUri is { } uri
                && uri.GetLeftPart(UriPartial.Authority) == "http://fixture.invalid"
                && uri.AbsolutePath == RelaxKonOS.Protocol.Files.FileApiRoutes.Download
                && Uri.UnescapeDataString(uri.Query) == "?path=/archives/example.roapp"
                && request.Headers.Authorization is { Scheme: "Bearer", Parameter: "fixture-access-token" },
                "Server archive recovery must use the authenticated file download route for the recorded server and file.");
            Downloads++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(Bytes),
            });
        }
    }

    private sealed class RecoveryDispatchHandler : DelegatingHandler
    {
        public Action? BeforeAuthentication { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            BeforeAuthentication?.Invoke();
            return base.SendAsync(request, cancellationToken);
        }
    }
    internal sealed class Permissions : IAppPermissionManager
    {
        public int Clears;
        public long GetRevision(AppId id, string permission) => 0;
        public AppPermissionStatus GetUserDecision(AppId id, string permission) => AppPermissionStatus.Undecided;
        public AppPermissionStatus GetStatus(AppId id, string permission) => default;
        public Func<AppId, string, bool>? Grant { get; init; }
        public bool IsGranted(AppId id, string permission) => Grant?.Invoke(id, permission) == true;
        public void SetStatus(AppId id, string permission, AppPermissionStatus status) { }
        public void SetGranted(AppId id, string permission, bool granted) { }
        public void Clear(AppId id) => Clears++;
    }
}
