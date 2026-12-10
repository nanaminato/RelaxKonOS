extern alias modulehelper;

using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Server.GatewayProxy;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.Tailscale;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.Modules;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.DesktopRestore;
using RelaxKonOS.Client.Apps.Terminal;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Apps.AppInstaller.ViewModels;
using RelaxKonOS.Client.Apps.ComponentCenter;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Deployment;
using RelaxKonOS.ManagedRuntimes.Catalog;
using RelaxKonOS.ServerModules.Packaging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Runtimes;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.Tunnels;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Runtime;
using RelaxKonOS.Server.Certificate;
using ApplicationArchiveExecution = RelaxKonOS.Server.ApplicationDeployments.ApplicationArchiveExecution;
using ApplicationDeploymentOptions = RelaxKonOS.Server.ApplicationDeployments.ApplicationDeploymentOptions;
using ApplicationSourceKind = RelaxKonOS.Protocol.ApplicationDeployments.ApplicationSourceKind;
using ApplicationWorkloadKind = RelaxKonOS.Protocol.ApplicationDeployments.ApplicationWorkloadKind;
using ArchiveDeploymentPlan = RelaxKonOS.Server.ApplicationDeployments.DeploymentPlan;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;

internal static partial class JointDeploymentAcceptance
{
    private static async Task RunAsync(string archive, IReadOnlyList<string> bundledModuleArchives)
    {
        var parent = Path.Combine(AppContext.BaseDirectory, "test-data");
        var root = Directory.CreateDirectory(Path.Combine(parent, "joint-deployment-" + Guid.NewGuid().ToString("N"))).FullName;
        var publish = Directory.CreateDirectory(Path.Combine(root, "module-publish")).FullName;
        var official = Directory.CreateDirectory(Path.Combine(root, "OfficialApps")).FullName;
        var serverRoot = Directory.CreateDirectory(Path.Combine(root, "server")).FullName;
        var packagePath = Path.Combine(official, AppIdText + ".roapp");
        TestHost? host = null;
        try
        {
            await PrepareDesktopArchiveAsync(archive, packagePath, optionalModuleId: RelaxKonOS.Server.Startup.ServerModules.FirewallId,
                capability: ServerCapabilities.Metrics, contractVersion: "2");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "FixtureModule.dll"), Path.Combine(publish, "FixtureModule.dll"));
            using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var key = Path.Combine(root, "fixture-signing-key.pem");
            await File.WriteAllTextAsync(key, signer.ExportPkcs8PrivateKeyPem());
            var now = DateTimeOffset.UtcNow;
            var rid = ModulePackagePlatform.CurrentRid;
            var build = await ModulePackageBuilder.BuildAsync(new(publish, Path.Combine(root, "module-package"), ModuleId,
                "1.0.0", "joint-fixture-1.0.0-" + rid, "fixture", "official", rid, "FixtureModule.dll",
                "FixtureModule.FixtureInstalledModule", "joint-fixture", new string('a', 40), "official", 1,
                "https://modules.example/", key, "fixture-key", 3600,
                Ui: new("Joint Fixture", "", "", null, "UNLICENSED"), Capabilities: [ServerCapabilities.Metrics],
                CapabilityContractVersions: new Dictionary<string, string> { [ServerCapabilities.Metrics] = "2" }), now);
            try
            {
                ModulePackageVerifier.ValidateManifest(build.Manifest with
                {
                    CapabilityContractVersions = new Dictionary<string, string> { [ServerCapabilities.Files] = "2" }
                });
                throw new InvalidOperationException("Expected an undeclared capability contract to be rejected.");
            }
            catch (ModulePackageException error) when (error.ProblemCode == "module-package-capability-contract-version-invalid") { }
            File.Delete(key);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ModuleManagement:Authority"] = "managed",
                ["ModulePackages:Sources:official:SchemaVersion"] = "1",
                ["ModulePackages:Sources:official:SourceId"] = "official",
                ["ModulePackages:Sources:official:Revision"] = "1",
                ["ModulePackages:Sources:official:Enabled"] = "true",
                ["ModulePackages:Sources:official:PublisherId"] = "fixture",
                ["ModulePackages:Sources:official:Purpose"] = "official",
                ["ModulePackages:Sources:official:ArtifactOrigin"] = "https://modules.example/",
                ["ModulePackages:Sources:official:AuthorizedModuleIds:0"] = ModuleId,
                ["ModulePackages:Sources:official:PublicKeysSpki:fixture-key"] = build.PublicKeySpkiBase64,
                ["ModulePackages:Sources:official:MaximumValiditySeconds"] = "3600",
            }).Build();

            string serviceId;
            using (var store = new ModuleManagementStore(config, serverRoot)) serviceId = store.ServiceId;
            using (var catalog = new ModulePackageCatalogStore(serverRoot, serviceId))
                catalog.Accept(await File.ReadAllBytesAsync(build.CatalogPath), ModulePackageHostConfiguration.Source(config, "official"),
                    new ModulePackageContext(serviceId, rid, ModulePackageHostConfiguration.HostApiVersion, false),
                    ModulePackageCatalogStore.InitialRevision,
                    ModuleTestAuthentication.Admin, "joint-accept", now);

            host = await TestHost.StartAsync(serverRoot, config);
            var auth = DispatchProxy.Create<IAuthSession, SessionProxy>();
            var session = (SessionProxy)(object)auth;
            session.Url = host.Url;
            using var factory = new FixtureHttpFactory(await File.ReadAllBytesAsync(build.ArchivePath));
            using var services = new ServiceCollection().BuildServiceProvider();
            var windows = new RelaxKonOS.WindowManager.WindowManager();
            var applications = new ApplicationManager(windows, services);
            var drive = new VirtualSystemDrive(Path.Combine(root, "desktop-drive"));
            var permissions = DispatchProxy.Create<IAppPermissionManager, PermissionProxy>();
            var packages = new DeveloperPackageManager(applications, null!, windows, permissions, new Diagnostics(), drive, official,
                moduleHttp: factory, moduleSession: auth);
            await packages.LoadInstalledAsync();
            using var trust = new ComponentCatalogSourceStore(Path.Combine(root, "component-trust"), "joint-fixture");
            var installer = new AppPackageInstallerService(packages, null!, trust);
            var journalPath = Path.Combine(root, "journal");
            JointAppDeploymentService Service() => new(factory, auth, installer, packages, applications, new(journalPath));
            var candidate = await installer.InspectLocalAsync(packagePath);
            var joint = Service();
            const string prerequisiteId = "fixture.prerequisite";
            var prerequisitePath = Path.Combine(root, "prerequisite.roapp");
            await RewriteDesktopArchiveAsync(archive, prerequisitePath, manifest => manifest["id"] = prerequisiteId);
            await installer.InstallAsync(await installer.InspectLocalAsync(prerequisitePath));
            var mixedPath = Path.Combine(root, "mixed.roapp");
            await RewriteDesktopArchiveAsync(packagePath, mixedPath, manifest =>
            {
                manifest["id"] = "fixture.mixed";
                manifest["dependencies"]!["required"]!.AsArray().Add(new JsonObject
                {
                    ["package"] = new JsonObject { ["kind"] = (int)DeploymentPackageKind.Application, ["id"] = prerequisiteId },
                });
            });
            var mixedCandidate = await installer.InspectLocalAsync(mixedPath);
            var mixed = await joint.PrepareAsync(mixedCandidate, [], default);
            Require(mixed.Plan.OrderedReleases.Select(release => release.Package.Id)
                    .SequenceEqual([ModuleId, prerequisiteId, mixedCandidate.Manifest.Id]),
                "the mixed plan orders the module before the local prerequisite");
            factory.BeforeNextRequest = () => packages.UninstallAsync(prerequisiteId);
            try
            {
                await joint.ExecuteAsync(mixed, default);
                throw new InvalidOperationException("the mixed plan accepted a removed prerequisite");
            }
            catch (InvalidOperationException error) when (error.Message == "deployment-client-dependency-changed") { }
            Require(!applications.IsRegistered(new AppId(prerequisiteId))
                && ModulePackageOperationStore.Read(serverRoot).Count == 0,
                "removing a local prerequisite during snapshot observation prevents the module operation");
            var reopenedMixedJournal = new FileDeploymentJournal(journalPath);
            Require(await Service().FindPendingAsync(mixedCandidate, default) is null
                && (await reopenedMixedJournal.ReadPendingRecoveriesAsync(auth.CurrentUser!.Id, auth.ServiceId!))
                    .Any(recovery => recovery.Plan.Id == mixed.Plan.Id && recovery.RequiresReview),
                "the reopened journal offers a new review instead of resuming the invalidated mixed plan");

            var optional = candidate.Manifest.Dependencies!.Optional.Single();
            var requestsBeforeInvalidSelection = factory.Requests;
            try
            {
                await joint.PrepareAsync(candidate, [optional with { MinimumVersion = "9.0.0" }], default);
                throw new InvalidOperationException("an altered optional dependency was accepted");
            }
            catch (InvalidOperationException error) when (error.Message == "deployment-optional-selection-invalid") { }
            Require(factory.Requests == requestsBeforeInvalidSelection, "altered optional requirements are rejected before server requests");
            var withOptional = await joint.PrepareAsync(candidate, [optional], default);
            Require(withOptional.Plan.OrderedReleases.Any(release => release.Package == optional.Package && release.Satisfied),
                "selecting the declared optional module keeps it in the plan");
            var withoutOptional = await joint.PrepareAsync(candidate, [], default);
            Require(withoutOptional.Plan.PreparedSteps.Length == 1 && withoutOptional.Plan.OrderedReleases[0].Package.Id == ModuleId
                && withoutOptional.Plan.OrderedReleases.All(release => release.Package != optional.Package),
                "deselecting the optional module preserves the missing required signed module");
            factory.ExpirePackageApply = true;
            try
            {
                await joint.ExecuteAsync(withoutOptional, default);
                throw new InvalidOperationException("Expected expiry between package plan read and apply.");
            }
            catch (DeploymentPlanReviewRequiredException error) when (error.Message == "deployment-module-plan-expired") { }
            Require(await joint.FindPendingAsync(candidate, default) is null
                    && ModulePackageOperationStore.Read(serverRoot).Count == 0,
                "authoritative expiry at apply requires a new review without starting a package operation");
            var missingUpload = await joint.PrepareAsync(candidate, [], default);
            var uploadId = ModulePackagePlanStore.Read(serverRoot)
                .Single(plan => plan.PlanId == missingUpload.Plan.PreparedSteps.Single().InstallerPlanId).UploadId;
            var upload = Path.Combine(serverRoot, "data", "module-management", "staging", "uploads", uploadId + ".rkmodule");
            Require(File.Exists(upload), "the reviewed module archive is staged on the server");
            File.Delete(upload);
            try
            {
                await joint.ExecuteAsync(missingUpload, default);
                throw new InvalidOperationException("Expected the server to reject a missing package upload.");
            }
            catch (DeploymentPlanReviewRequiredException error) when (error.Message == "module-package-upload-not-found") { }
            Require(await joint.FindPendingAsync(candidate, default) is null
                    && ModulePackageOperationStore.Read(serverRoot).Count == 0,
                "a missing staged archive requires a new review before any package operation starts");
            var changedManifest = await joint.PrepareAsync(candidate, [], default);
            factory.SubstitutePlanManifest = changedManifest.Plan.PreparedSteps.Single().InstallerPlanId;
            try
            {
                await joint.ExecuteAsync(changedManifest, default);
                throw new InvalidOperationException("Expected a change to the reviewed package manifest to require review.");
            }
            catch (DeploymentPlanReviewRequiredException error) when (error.Message == "deployment-module-plan-changed") { }
            finally { factory.SubstitutePlanManifest = null; }
            Require(await joint.FindPendingAsync(candidate, default) is null
                    && ModulePackageOperationStore.Read(serverRoot).Count == 0,
                "changing only the package plan's manifest digest requires review before apply");
            var review = await joint.PrepareAsync(candidate, [optional], default);
            var settings = new ShellSettings(null!);
            var localization = new LocalizationService(settings, new SshDesktopSession(null!, settings));
            using (var uiServices = new ServiceCollection().AddSingleton(localization).BuildServiceProvider())
            {
                typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, uiServices);
                using var model = new AppInstallerViewModel(installer) { JointDeployment = joint, CurrentPackage = candidate };
                model.SelectOptionalAsync = _ => Task.FromResult<IReadOnlyList<DeploymentRequirement>?>([]);
                var requestsBeforeLoginChange = 0;
                var confirmations = 0;
                model.ConfirmDeploymentAsync = _ =>
                {
                    if (++confirmations != 1) return Task.FromResult(false);
                    requestsBeforeLoginChange = factory.Requests;
                    factory.BeforeNextClient = () => session.Url = host.Url;
                    return Task.FromResult(true);
                };
                await model.InstallCommand.ExecuteAsync(null);
                Require(factory.Requests == requestsBeforeLoginChange
                    && !applications.IsRegistered(new AppId(AppIdText)),
                    "a replacement login during client binding sends no module request");
                await model.InstallCommand.ExecuteAsync(null);
                Require(confirmations == 2 && !applications.IsRegistered(new AppId(AppIdText)),
                    "retry after a replacement login requires a fresh confirmation");
            }
            factory.SubstituteServerIdentity = Guid.NewGuid().ToString("D");
            try
            {
                await joint.ExecuteAsync(review, default);
                throw new InvalidOperationException("Expected a changed server identity to reject the original plan.");
            }
            catch (InvalidOperationException error) when (error.Message == "deployment-server-changed") { }
            finally { factory.SubstituteServerIdentity = null; }
            Require(!applications.IsRegistered(new AppId(AppIdText))
                && ModulePackageOperationStore.Read(serverRoot).Count == 0
                && await new FileDeploymentJournal(journalPath).FindStartedPlanAsync(review.Plan.Id) is null,
                "a different server identity at the same address rejects the old plan before creating a checkpoint or applying it");
            factory.DropPackageApplyReply = true;
            try
            {
                await joint.ExecuteAsync(review, default);
                throw new InvalidOperationException("Expected the accepted package apply response to be lost.");
            }
            catch (HttpRequestException error) when (error.Message == "fixture-package-apply-response-lost") { }
            Require((await joint.FindPendingAsync(candidate, default))?.Plan.Id == review.Plan.Id
                    && ModulePackageOperationStore.Read(serverRoot).Count == 1,
                "losing an accepted package apply response keeps the original plan and its single durable operation");
            await ExpectRestartAsync(joint, review);
            Require(!applications.IsRegistered(new AppId(AppIdText)) && InstalledModuleStore.Read(serverRoot).Single().ModuleId == ModuleId,
                "the first execution installs the signed module and leaves the desktop package pending");

            factory.SubstituteReceiptRelease = true;
            try
            {
                await joint.ExecuteAsync(review, default);
                throw new InvalidOperationException("Expected the substituted receipt to be rejected.");
            }
            catch (InvalidOperationException error) when (error.Message == "deployment-module-receipt-unavailable") { }
            finally { factory.SubstituteReceiptRelease = false; }
            Require(!applications.IsRegistered(new AppId(AppIdText)) && factory.SubmittedEnableApplies == 0,
                "a receipt with a mismatched release cannot enable the module or install the application");

            await host.DisposeAsync();
            host = null;
            host = await TestHost.StartAsync(serverRoot, config);
            session.Url = host.Url;
            joint = Service();
            session.Online = false;
            session.KeepDisconnectedIdentity = true;
            Require(await joint.FindPendingAsync(candidate, default) is null,
                "a disconnected client cannot recover a server plan using cached account and service IDs");
            session.KeepDisconnectedIdentity = false;
            session.Online = true;
            var originalAccount = session.AccountId;
            var requestsBeforeAccountChange = factory.Requests;
            session.AccountId = Guid.NewGuid();
            try
            {
                Require(await joint.FindPendingAsync(candidate, default) is null,
                    "a different account on the same connection cannot find the original pending plan");
                try
                {
                    await joint.ExecuteAsync(review, default);
                    throw new InvalidOperationException("Expected the other account to be unable to execute the original review.");
                }
                catch (InvalidOperationException error) when (error.Message == "deployment-account-changed") { }
                Require(factory.Requests == requestsBeforeAccountChange,
                    "the rejected account does not send any module requests");
            }
            finally { session.AccountId = originalAccount; }
            var originalConnection = session.ConnectionIdentity;
            session.ConnectionIdentity = "different-joint-test-server";
            try
            {
                Require(await joint.FindPendingAsync(candidate, default) is null,
                    "the same account on a different connection cannot find the pending plan");
                Require((await joint.RecoverArchivesAsync([], default)).Count == 0,
                    "the recovery queue does not surface archives from a different connection");
                Require(factory.Requests == requestsBeforeAccountChange,
                    "looking for recovery on the other connection does not send module requests");
            }
            finally { session.ConnectionIdentity = originalConnection; }
            review = await joint.FindPendingAsync(candidate, default) ?? throw new InvalidOperationException("Missing pending deployment.");
            using (var cancellation = new CancellationTokenSource())
            {
                var entered = factory.HoldNextEnableApply();
                var execution = joint.ExecuteAsync(review, cancellation.Token);
                await entered.WaitAsync(TimeSpan.FromSeconds(10));
                cancellation.Cancel();
                try
                {
                    await execution.WaitAsync(TimeSpan.FromSeconds(10));
                    throw new InvalidOperationException("Expected the blocked enable request to be cancelled.");
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            }
            Require(factory.SubmittedEnableApplies == 0 && !applications.IsRegistered(new AppId(AppIdText)),
                "cancelling an in-flight enable request leaves the application pending without submitting enable");
            factory.DropNextEnableResponse();
            await ExpectInterruptedEnableAsync(joint, review);
            Require(factory.EnablePreviewKeys.Distinct(StringComparer.Ordinal).Count() == 2,
                "retry after an interrupted enable requests a fresh server preview");
            await ExpectRestartAsync(joint, review);
            Require(factory.EnablePreviewKeys.Count == 2 && factory.SubmittedEnableApplies == 1,
                "a lost enable response is reconciled from the pending server state without submitting enable again");
            Require(!applications.IsRegistered(new AppId(AppIdText)), "the desktop stays pending while module enable awaits restart");

            await host.DisposeAsync();
            host = null;
            host = await TestHost.StartAsync(serverRoot, config);
            session.Url = host.Url;
            joint = Service();
            review = await joint.FindPendingAsync(candidate, default) ?? throw new InvalidOperationException("Missing deployment after enable.");
            var failureJournal = new FileDeploymentJournal(Path.Combine(journalPath, "failed-package"));
            var failureService = new JointAppDeploymentService(factory, auth, installer, packages, applications, failureJournal);
            await using (var lease = await failureJournal.OpenAsync(review.Plan, default))
                await lease.SaveAsync(new DeploymentCheckpoint(0, false), default);
            factory.SubstituteFailedPackage = true;
            try
            {
                await failureService.ExecuteAsync(review, default);
                throw new InvalidOperationException("Expected a failed package receipt to require a new review.");
            }
            catch (ModulePackageDeploymentFailedException error) when (error.ModuleId == ModuleId
                && error.OperationId != Guid.Empty && error.Message == "fixture-package-failure") { }
            finally { factory.SubstituteFailedPackage = false; }
            var reopenedFailure = new JointAppDeploymentService(factory, auth, installer, packages, applications,
                new FileDeploymentJournal(Path.Combine(journalPath, "failed-package")));
            var recoveredFailure = await reopenedFailure.RecoverArchivesAsync([], default);
            Require(!applications.IsRegistered(new AppId(AppIdText))
                && await reopenedFailure.FindPendingAsync(candidate, default) is null
                && recoveredFailure is [{ IsRecoveredDeployment: true, RequiresDeploymentReview: true } recovered]
                && recovered.ExpectedSha256 == review.Plan.OrderedReleases[^1].ArtifactIdentity,
                "a terminal package failure recovers the exact desktop archive for review instead of resuming execution");
            factory.DropDependencyReply = true;
            factory.BlockDependencyRelease = true;
            try
            {
                await joint.ExecuteAsync(review, default);
                throw new InvalidOperationException("Expected the dependency registration reply to be lost.");
            }
            catch (HttpRequestException error) when (error.Message == "fixture-dependency-reply-lost") { }
            var abandonedRelease = drive.ResolveRootChild($"System/desktop-module-releases/{review.Plan.Id:N}.json");
            Require(!applications.IsRegistered(new AppId(AppIdText)) && File.Exists(abandonedRelease),
                "a lost dependency reply leaves an uncommitted application and a durable release record");
            factory.BlockDependencyRelease = false;
            await packages.LoadInstalledAsync();
            Require(!File.Exists(abandonedRelease), "startup reconciles the uncommitted dependency before retry");
            factory.BlockHealthWhen = () => applications.IsRegistered(new AppId(AppIdText));
            try
            {
                await joint.ExecuteAsync(review, default);
                throw new InvalidOperationException("Expected final module health to prevent deployment completion.");
            }
            catch (InvalidOperationException error) when (error.Message == "deployment-module-unhealthy") { }
            finally { factory.BlockHealthWhen = null; }
            var committedPath = packages.FindInstalled(AppIdText)?.InstallationPath;
            await using (var lease = await new FileDeploymentJournal(journalPath).OpenAsync(review.Plan, default))
                Require(committedPath is not null && lease.Checkpoint is { Verified: false, RequiresReview: false } pending
                    && pending.CompletedSteps == review.Plan.OrderedReleases.Length,
                    "failed final health leaves the committed application awaiting verification");
            joint = Service();
            var resumedCandidate = (await joint.RecoverArchivesAsync([], default))
                .Single(item => item.ExpectedSha256 == review.Plan.OrderedReleases[^1].ArtifactIdentity);
            using (var uiServices = new ServiceCollection().AddSingleton(localization).BuildServiceProvider())
            {
                typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, uiServices);
                using var model = new AppInstallerViewModel(installer)
                {
                    JointDeployment = joint,
                    CurrentPackage = resumedCandidate,
                    ConfirmDeploymentAsync = plan => Task.FromResult(plan.Id == review.Plan.Id),
                };
                Require(resumedCandidate.IsRepair && model.ActionLabel == localization.Get("app_installer.deployment.resume", ""),
                    "the installer offers to resume an already committed deployment");
                await model.InstallCommand.ExecuteAsync(null);
                var current = packages.FindInstalled(AppIdText);
                Require(current is not null && current.InstallationPath == committedPath && model.CurrentPackage is null
                    && model.Status.Resolve() == string.Format(localization.Get("app_installer.status.installed", ""),
                        current.DisplayName, current.Version),
                    "resuming the final health check preserves the installation and reports the original install");
            }
            var installed = packages.FindInstalled(AppIdText)!;
            var executor = new ModuleDeploymentExecutor(new(factory.CreateClient("joint-fixture"), auth));
            var moduleRelease = review.Plan.OrderedReleases.Single(item => item.Package.Id == ModuleId);
            factory.FaultedModule = ModuleId;
            try
            {
                await executor.VerifyAsync(review.Plan, moduleRelease, default);
                throw new InvalidOperationException("Expected module recovery to block joint deployment verification.");
            }
            catch (ModuleDeploymentRecoveryException error) when (error.ModuleId == ModuleId) { }
            finally { factory.FaultedModule = null; }
            factory.SubstituteHealthVersion = true;
            try
            {
                await executor.VerifyAsync(review.Plan, moduleRelease, default);
                throw new InvalidOperationException("Expected mismatched running version to be rejected.");
            }
            catch (InvalidOperationException error) when (error.Message == "deployment-module-unhealthy") { }
            finally { factory.SubstituteHealthVersion = false; }
            await executor.VerifyAsync(review.Plan, moduleRelease, default);
            factory.SubstituteInstalledDigest = true;
            try
            {
                await executor.VerifyAsync(review.Plan, moduleRelease, default);
                throw new InvalidOperationException("Expected changed installed package identity to be rejected.");
            }
            catch (DeploymentPlanReviewRequiredException error) when (error.Message == "deployment-module-not-effective") { }
            finally { factory.SubstituteInstalledDigest = false; }
            factory.SubstituteInstalledManifest = true;
            try
            {
                await executor.VerifyAsync(review.Plan, moduleRelease, default);
                throw new InvalidOperationException("Expected the installed manifest digest to match the reviewed step.");
            }
            catch (DeploymentPlanReviewRequiredException error) when (error.Message == "deployment-module-not-effective")
            {
                Console.WriteLine("PASS: installed manifest drift is rejected even when the archive digest is unchanged");
            }
            finally { factory.SubstituteInstalledManifest = false; }
            factory.SubstituteInventorySource = "different-source";
            try
            {
                await executor.VerifyAsync(review.Plan, moduleRelease, default);
                throw new InvalidOperationException("Expected running source drift to require a new review.");
            }
            catch (DeploymentPlanReviewRequiredException error) when (error.Message == "deployment-module-not-effective") { }
            finally { factory.SubstituteInventorySource = null; }
            factory.SubstituteBlockedHealth = true;
            try
            {
                var report = await new ServerModuleManagementClient(factory.CreateClient("joint-fixture"), auth).CheckHealthAsync();
                Require(report.Modules.Single(item => item.ModuleId == ModuleId) is
                    { Status: "blocked", ProblemCode: "module-host-code-trust-required" },
                    "the desktop accepts a valid health report containing a blocked ModuleHost");
            }
            finally { factory.SubstituteBlockedHealth = false; }
            try
            {
                await joint.ExecuteAsync(review with
                {
                    Candidate = review.Candidate with { ExpectedSha256 = new string('0', 64) },
                }, default);
                throw new InvalidOperationException("Expected the completed plan to reject a different candidate.");
            }
            catch (InvalidOperationException error) when (error.Message == "deployment-application-plan-changed") { }
            Require(await joint.ExecuteAsync(review, default) == installed,
                "completed deployment replay accepts the confirmed application archive identity");
            using var ready = new HttpClient { BaseAddress = new Uri(host.Url) };
            ready.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
            var health = await ready.GetFromJsonAsync<ServerModuleHealthPageDto>(
                ServerModuleManagementRoutes.ModuleHealth, RelaxKonOsJsonOptions.Default);
            Require(installed.Id == AppIdText && applications.IsRegistered(new AppId(AppIdText))
                && health?.Modules.Single(item => item.ModuleId == ModuleId) is { Enabled: true, Version: "1.0.0", Status: "healthy" }
                && ModulePackageOperationStore.Read(serverRoot).Count == 1
                && await ready.GetStringAsync("/api/v1.0/fixture-module/ping") == "pong"
                && await ready.GetStringAsync("/fixture-core") == "ready"
                && await joint.FindPendingAsync(candidate, default) is null,
                "the resumed deployment verifies the running module, Core and desktop application registration");
            using (var state = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(serverRoot, "data", "module-management", "state.json"))))
            {
                var desktopClaim = state.RootElement.GetProperty("desktopDependencies").EnumerateArray()
                    .Single(claim => claim.GetProperty("installationId").GetGuid() == review.Plan.Id);
                Require(desktopClaim.GetProperty("requiredModules").EnumerateArray().Select(module => module.GetString())
                    .SequenceEqual([ModuleId]), "the server protects the required module without protecting the selected optional module");
            }
            using (var readinessServices = new ServiceCollection().AddSingleton(packages).AddSingleton(applications)
                .AddSingleton<IHttpClientFactory>(factory).BuildServiceProvider())
            using (var readiness = new ApplicationAvailabilityService(auth, readinessServices, null!))
            {
                var manifest = applications.GetManifest(new AppId(AppIdText))!;
                var requestsBeforeReadiness = factory.Requests;
                factory.BeforeNextClient = () => session.Url = host.Url;
                await readiness.RefreshAsync(manifest);
                Require(factory.Requests == requestsBeforeReadiness,
                    "launch readiness does not query modules using a replacement login");
                Require(await readiness.RefreshAsync(manifest) is { CanOpen: true }, "a healthy module satisfies launch readiness");
                factory.HideEffectiveVersion = true;
                Require(await readiness.RefreshAsync(manifest) is
                    { CanOpen: false, State: ComponentAvailabilityKind.Unknown, ComponentId: ModuleId },
                    "an installed independent module without a running version blocks launch without reporting it missing");
                factory.HideEffectiveVersion = false;
                var moduleCatalog = new ModuleDeploymentCatalog(new ServerModuleManagementClient(factory.CreateClient("joint-fixture"), auth));
                var healthy = await moduleCatalog.ReadAsync(default);
                Require(healthy.Releases.Single(release => release.Package.Id == ModuleId && release.Satisfied)
                    .Capabilities.GetValueOrDefault(ServerCapabilities.Metrics) == "2",
                    "the signed package capability contract is preserved by installed module inventory");
                factory.SubstituteCapabilities = true;
                Require(await moduleCatalog.ObserveAsync(default) != healthy.Target,
                    "changing only the module's advertised capabilities invalidates the deployment target");
                var advertised = await moduleCatalog.ReadAsync(default);
                var versioned = advertised.Releases.Single(release => release.Package.Id == ModuleId && release.Satisfied);
                Require(versioned.Capabilities.GetValueOrDefault("fixture.changed") == "2",
                    "the effective candidate preserves the explicit capability contract version");
                factory.ObservedCapabilityVersion = "3";
                Require(await moduleCatalog.ObserveAsync(default) != advertised.Target,
                    "changing only a capability contract version invalidates the deployment target");
                var versionExecutor = new ModuleDeploymentExecutor(new(factory.CreateClient("joint-fixture"), auth));
                try
                {
                    await versionExecutor.VerifyAsync(review.Plan, versioned, default);
                    throw new InvalidOperationException("Expected exact capability contract verification to fail.");
                }
                catch (DeploymentPlanReviewRequiredException error) when (error.Message == "deployment-module-not-effective") { }
                factory.ObservedCapabilityVersion = "2";
                await versionExecutor.VerifyAsync(review.Plan, versioned, default);
                factory.SubstituteCapabilities = false;
                factory.SubstituteInstalledDigest = true;
                Require(await moduleCatalog.ObserveAsync(default) != healthy.Target,
                    "changing only the active installed archive invalidates the deployment target");
                factory.SubstituteInstalledDigest = false;
                factory.SubstituteInventoryDigest = true;
                var mismatched = await moduleCatalog.ReadAsync(default);
                Require(!mismatched.Releases.Any(release => release.Package.Id == ModuleId && release.Satisfied),
                    "a running independent module with a mismatched installed digest is not reusable");
                factory.SubstituteInventoryDigest = false;
                factory.FaultedModule = ModuleId;
                Require(await readiness.RefreshAsync(manifest) is
                    { CanOpen: false, State: ComponentAvailabilityKind.Recovery, ComponentId: ModuleId },
                    "a faulted module cannot satisfy launch readiness even when effectively enabled");
                var faulted = await moduleCatalog.ReadAsync(default);
                Require(healthy.Releases.Any(release => release.Package.Id == ModuleId && release.Satisfied)
                    && faulted.Releases.All(release => release.Package.Id != ModuleId || !release.Satisfied)
                    && healthy.Target.StateRevision != faulted.Target.StateRevision,
                    "a faulted module invalidates the deployment snapshot and is never a satisfied candidate");
                factory.FaultedModule = null;
            }
            var protectionClient = new ServerModuleManagementClient(factory.CreateClient("joint-fixture"), auth);
            var protectedInventory = await protectionClient.ReadAsync();
            var disableProtected = await protectionClient.PreviewAsync(new(serviceId, ServerModuleAction.Disable, [ModuleId],
                protectedInventory.Where(module => module.DesiredEnabled && module.Id != ModuleId).Select(module => module.Id).ToArray(),
                protectedInventory[0].DesiredRevision!, "verify-registered-dependency"));
            Require(disableProtected.BlockedBy.Any(blocker => blocker.ProblemCode == "module-desktop-dependency-blocked" && blocker.ModuleId == ModuleId),
                "committing the application registers a server-side blocker for its required module");
            var upgradeSource = Path.Combine(root, "versioned-upgrade-source.roapp");
            File.Copy(packagePath, upgradeSource);
            await RewriteDesktopArchiveAsync(upgradeSource, packagePath, manifest => manifest["version"] = "1.1.0");
            await using (var upgradedArchive = File.OpenRead(packagePath))
                await File.WriteAllTextAsync(packagePath + ".sha256", Convert.ToHexStringLower(await SHA256.HashDataAsync(upgradedArchive)));
            var upgradeCandidate = await installer.InspectLocalAsync(packagePath);
            var interruptedUpgrade = await joint.PrepareAsync(upgradeCandidate, [], default);
            factory.SubstituteHealthVersion = true;
            try
            {
                await joint.ExecuteAsync(interruptedUpgrade, default);
                throw new InvalidOperationException("Expected the upgrade to wait for healthy module status.");
            }
            catch (InvalidOperationException error) when (error is not DeploymentPlanReviewRequiredException
                && error.Message == "deployment-module-unhealthy") { }
            finally { factory.SubstituteHealthVersion = false; }
            Require((await joint.FindPendingAsync(upgradeCandidate, default))?.Plan.Id == interruptedUpgrade.Plan.Id,
                "a transient module health mismatch leaves the confirmed upgrade available to retry");
            factory.SubstituteInstalledDigest = true;
            try
            {
                await joint.ExecuteAsync(interruptedUpgrade, default);
                throw new InvalidOperationException("Expected a changed package identity to invalidate the confirmed upgrade.");
            }
            catch (DeploymentPlanReviewRequiredException error) when (error.Message == "deployment-module-not-effective") { }
            finally { factory.SubstituteInstalledDigest = false; }
            Require(await joint.FindPendingAsync(upgradeCandidate, default) is null && packages.FindInstalled(AppIdText) == installed,
                "changed module identity invalidates the pending upgrade and preserves the installed application");
            var upgrade = await joint.PrepareAsync(upgradeCandidate, [], default);
            Require((await joint.ExecuteAsync(upgrade, default)).Version == "1.1.0",
                "upgrading the desktop application commits a replacement module dependency");
            factory.DropDependencyReply = true;
            factory.BlockDependencyRelease = true;
            var interruptedRollback = await packages.SwitchAsync(AppIdText, rollback: true, launch: false, default);
            Require(!interruptedRollback.Ok && packages.FindInstalled(AppIdText)?.Version == "1.1.0"
                && File.Exists(abandonedRelease),
                $"an interrupted rollback leaves the current version and queues its uncommitted dependency ({interruptedRollback.Code}, {packages.FindInstalled(AppIdText)?.Version}, queued={File.Exists(abandonedRelease)})");
            factory.BlockDependencyRelease = false;
            await packages.LoadInstalledAsync();
            Require(!File.Exists(abandonedRelease), "startup reconciles the uncommitted rollback dependency");
            Require((await packages.SwitchAsync(AppIdText, rollback: true, launch: false, default)).Ok
                && packages.FindInstalled(AppIdText)?.Version == installed.Version,
                "rolling back the desktop application restores its original module dependency before switching");

            var secondWindows = new RelaxKonOS.WindowManager.WindowManager();
            var secondApplications = new ApplicationManager(secondWindows, services);
            var secondDrive = new VirtualSystemDrive(Path.Combine(root, "second-desktop-drive"));
            var secondPackages = new DeveloperPackageManager(secondApplications, null!, secondWindows, permissions,
                new Diagnostics(), secondDrive, official, moduleHttp: factory, moduleSession: auth);
            await secondPackages.LoadInstalledAsync();
            var secondInstaller = new AppPackageInstallerService(secondPackages, null!, trust);
            var secondCoordinator = new JointAppDeploymentService(factory, auth, secondInstaller, secondPackages,
                secondApplications, new(Path.Combine(root, "second-desktop-journal")));
            var secondReview = await secondCoordinator.PrepareAsync(await secondInstaller.InspectLocalAsync(packagePath), [], default);
            Require(secondReview.Plan.Id != review.Plan.Id
                && (await secondCoordinator.ExecuteAsync(secondReview, default)).Version == "1.1.0",
                "a second desktop under the same account independently registers the same module dependency");

            session.Online = false;
            await packages.UninstallAsync(AppIdText);
            var releaseDirectory = drive.ResolveRootChild("System/desktop-module-releases");
            Require(Directory.EnumerateFiles(releaseDirectory, "*.json").Any(),
                "offline desktop uninstall queues its server dependency release");
            session.Online = true;
            var sharedClient = new ServerModuleManagementClient(factory.CreateClient("joint-fixture"), auth);
            var sharedInventory = await sharedClient.ReadAsync();
            var sharedDisable = new ServerModulePlanRequest(serviceId, ServerModuleAction.Disable, [ModuleId],
                sharedInventory.Where(module => module.DesiredEnabled && module.Id != ModuleId).Select(module => module.Id).ToArray(),
                sharedInventory[0].DesiredRevision!, "second-desktop-still-installed");
            Require((await sharedClient.PreviewAsync(sharedDisable with { IdempotencyKey = "offline-release-queued" })).BlockedBy.Any(blocker =>
                    blocker.ProblemCode == "module-desktop-dependency-blocked" && blocker.ModuleId == ModuleId),
                "the server still blocks disable while the offline release is queued");
            Require(await secondPackages.UninstallAsync(AppIdText),
                "the second desktop can uninstall and release its claim while the first release is queued");
            var secondReleaseDirectory = secondDrive.ResolveRootChild("System/desktop-module-releases");
            Require(!Directory.Exists(secondReleaseDirectory) || !Directory.EnumerateFiles(secondReleaseDirectory, "*.json").Any(),
                "the online uninstall leaves no deferred release on the second desktop");
            Require((await sharedClient.PreviewAsync(sharedDisable with { IdempotencyKey = "only-offline-release-queued" })).BlockedBy.Any(blocker =>
                    blocker.ProblemCode == "module-desktop-dependency-blocked" && blocker.ModuleId == ModuleId),
                "the unreported offline uninstall alone keeps module protection in force");
            await packages.LoadInstalledAsync();
            Require(!Directory.EnumerateFiles(releaseDirectory, "*.json").Any(),
                "startup releases an offline uninstall record on the original server and account");
            Require((await sharedClient.PreviewAsync(sharedDisable with { IdempotencyKey = "both-claims-released" })).BlockedBy.Count == 0,
                "reconciling the last claim allows the module to be disabled");

            await installer.InstallAsync(await installer.InspectLocalAsync(prerequisitePath));
            var replacementMixed = await joint.PrepareAsync(mixedCandidate, [], default);
            Require(replacementMixed.Plan.Id != mixed.Plan.Id
                && replacementMixed.Plan.OrderedReleases.Take(2).All(release => release.Satisfied),
                "reviewing again after restoring the local prerequisite reuses the now healthy module");
            var mixedInstalled = await joint.ExecuteAsync(replacementMixed, default);
            Require(mixedInstalled.Id == mixedCandidate.Manifest.Id
                && applications.IsRegistered(new AppId(mixedInstalled.Id))
                && ModulePackageOperationStore.Read(serverRoot).Count == 1
                && !(await reopenedMixedJournal.ReadPendingRecoveriesAsync(auth.CurrentUser!.Id, auth.ServiceId!))
                    .Any(recovery => recovery.Plan.OrderedReleases[^1].Package.Id == mixedInstalled.Id),
                "completing the replacement plan retires the old recovery entry without installing the module again");
            await packages.UninstallAsync(mixedInstalled.Id);
            await packages.UninstallAsync(prerequisiteId);

            var activationArchives = bundledModuleArchives.Where(path =>
                Path.GetFileNameWithoutExtension(path) is RelaxKonOS.Server.Startup.ServerModules.FirewallId or RelaxKonOS.Server.Startup.ServerModules.GitId
                    or RelaxKonOS.Server.Startup.ServerModules.DatabaseId or RelaxKonOS.Server.Startup.ServerModules.DockerId or RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId
                    or "relaxkonos.webservers" or "relaxkonos.tunnels" or "relaxkonos.tailscale")
                .ToDictionary(path => Path.GetFileNameWithoutExtension(path) == "relaxkonos.webservers"
                    ? RelaxKonOS.Server.Startup.ServerModules.WebServerId : Path.GetFileNameWithoutExtension(path), StringComparer.Ordinal);
            var activationDependencies = new[] { RelaxKonOS.Server.Startup.ServerModules.FirewallId, ModuleId }
                .Concat(new[] { RelaxKonOS.Server.Startup.ServerModules.GitId, RelaxKonOS.Server.Startup.ServerModules.DatabaseId, RelaxKonOS.Server.Startup.ServerModules.DockerId, RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId,
                        RelaxKonOS.Server.Startup.ServerModules.WebServerId, "relaxkonos.tunnels", "relaxkonos.tailscale" }
                    .Where(activationArchives.ContainsKey));
            foreach (var dependencyId in activationDependencies)
            {
                var moduleClient = new ServerModuleManagementClient(factory.CreateClient("joint-fixture"), auth);
                var inventory = await moduleClient.ReadAsync();
                var enabled = inventory.Where(module => module.DesiredEnabled && module.Id != dependencyId)
                    .Select(module => module.Id).Order(StringComparer.Ordinal).ToArray();
                var disable = await moduleClient.PreviewAsync(new(serviceId, ServerModuleAction.Disable,
                    [dependencyId], enabled, inventory[0].DesiredRevision!, "disable-for-joint-test-" + dependencyId));
                Require(disable.BlockedBy.Count == 0,
                    $"the isolated host previews disabling {dependencyId}: "
                    + string.Join(", ", disable.BlockedBy.Select(item => $"{item.ProblemCode}/{item.ModuleId}")));
                var disabled = await moduleClient.ApplyAsync(disable.PlanId);
                Require(disabled.State == ServerModuleOperationState.AwaitingRestart,
                    $"the isolated host accepts disabling {dependencyId} ({disabled.State}/{disabled.ProblemCode})");
                await host.DisposeAsync();
                host = await TestHost.StartAsync(serverRoot, config);
                session.Url = host.Url;
                joint = Service();
                var restartedClient = new ServerModuleManagementClient(factory.CreateClient("joint-fixture"), auth);
                var stoppedInventory = await restartedClient.ReadAsync();
                var stopped = stoppedInventory.Single(module => module.Id == dependencyId);
                var stopReceipt = await restartedClient.OperationAsync(disabled.OperationId);
                Require(!stopped.DesiredEnabled && !stopped.EffectiveEnabled && !stopped.RestartRequired
                    && stopReceipt.State == ServerModuleOperationState.Succeeded,
                    $"restart completes the disable receipt and makes {dependencyId} ineffective");

                var officialArchive = activationArchives.GetValueOrDefault(dependencyId);
                var activationAppId = officialArchive is null ? "fixture.bundled" : Path.GetFileNameWithoutExtension(officialArchive);
                var activationArchive = officialArchive is null
                    ? Path.Combine(root, dependencyId + "-dependent.roapp")
                    : Path.Combine(official, activationAppId + ".roapp");
                if (officialArchive is not null)
                {
                    File.Copy(officialArchive, activationArchive);
                    File.Copy(officialArchive + ".sha256", activationArchive + ".sha256");
                }
                else
                    await PrepareDesktopArchiveAsync(archive, activationArchive, activationAppId,
                        new DeploymentPackageKey(DeploymentPackageKind.ServerModule, dependencyId));
                var activationCandidate = await installer.InspectLocalAsync(activationArchive);
                var activationReview = await joint.PrepareAsync(activationCandidate, [], default);
                Require(activationReview.Plan.PreparedSteps.IsEmpty &&
                    activationReview.Plan.OrderedReleases.Single(release => release.ActivationOnly)
                        is { Satisfied: false } activation && activation.Package.Id == dependencyId,
                    $"{dependencyId} is reviewed as enable-only without a package download");
                if (dependencyId == RelaxKonOS.Server.Startup.ServerModules.WebServerId)
                    Require(activationReview.Plan.OrderedReleases.Select(release => release.Package.Id)
                            .SequenceEqual([RelaxKonOS.Server.Startup.ServerModules.CertificatesId, RelaxKonOS.Server.Startup.ServerModules.WebServerId, activationAppId])
                        && activationReview.Plan.OrderedReleases[0].Satisfied,
                        "the Web Server Manager review reuses Certificates before activating Web Servers");
                await ExpectRestartAsync(joint, activationReview);
                Require(!applications.IsRegistered(new AppId(activationAppId))
                    && ModulePackageOperationStore.Read(serverRoot).Count == 1,
                    $"enabling {dependencyId} leaves the application pending without a package operation");
                await host.DisposeAsync();
                host = await TestHost.StartAsync(serverRoot, config);
                session.Url = host.Url;
                joint = Service();
                var activeClient = new ServerModuleManagementClient(factory.CreateClient("joint-fixture"), auth);
                var effective = (await activeClient.ReadAsync()).Single(module => module.Id == dependencyId);
                Require(effective.DesiredEnabled && effective.EffectiveEnabled && !effective.RestartRequired
                    && effective.RecoveryState == "none" && !applications.IsRegistered(new AppId(activationAppId)),
                    $"restart makes {dependencyId} effective before the desktop application is registered");
                var activationPending = await joint.FindPendingAsync(activationCandidate, default)
                    ?? throw new InvalidOperationException("Missing activation-only deployment after restart.");
                var activationInstalled = await joint.ExecuteAsync(activationPending, default);
                Require(activationInstalled.Id == activationAppId && applications.IsRegistered(new AppId(activationAppId)),
                    $"restart activates {dependencyId} and permits desktop application registration");
                await packages.UninstallAsync(activationAppId);
            }

            var proxyDependents = new List<string>();
            foreach (var bundledArchive in bundledModuleArchives)
            {
                var appId = Path.GetFileNameWithoutExtension(bundledArchive);
                string[] expectedModules = appId switch
                {
                    "relaxkonos.certificates" => [RelaxKonOS.Server.Startup.ServerModules.CertificatesId],
                    "relaxkonos.webservers" => [RelaxKonOS.Server.Startup.ServerModules.CertificatesId, RelaxKonOS.Server.Startup.ServerModules.WebServerId],
                    "relaxkonos.git" => [RelaxKonOS.Server.Startup.ServerModules.GitId],
                    "relaxkonos.firewall" => [RelaxKonOS.Server.Startup.ServerModules.FirewallId],
                    "relaxkonos.database" => [RelaxKonOS.Server.Startup.ServerModules.DatabaseId],
                    "relaxkonos.docker" => [RelaxKonOS.Server.Startup.ServerModules.DockerId],
                    RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId => [RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId],
                    "relaxkonos.tunnels" => ["relaxkonos.tunnels"],
                    "relaxkonos.tailscale" => ["relaxkonos.tailscale"],
                    "relaxkonos.proxy" or "relaxkonos.proxy-server" or "relaxkonos.squid" => [RelaxKonOS.Server.Startup.ServerModules.ProxyId],
                    _ => throw new ArgumentException($"Unrecognized bundled-module test package: {appId}"),
                };
                var bundledPath = Path.Combine(official, appId + ".roapp");
                File.Copy(bundledArchive, bundledPath, overwrite: true);
                File.Copy(bundledArchive + ".sha256", bundledPath + ".sha256", overwrite: true);
                var bundledCandidate = await installer.InspectLocalAsync(bundledPath);
                var bundledReview = await joint.PrepareAsync(bundledCandidate, [], default);
                var releases = bundledReview.Plan.OrderedReleases;
                Require(bundledReview.Plan.PreparedSteps.IsEmpty && releases.Length == expectedModules.Length + 1
                    && releases[^1].Package == new DeploymentPackageKey(DeploymentPackageKind.Application, appId)
                    && releases.Take(expectedModules.Length).All(item =>
                        item.Package.Kind == DeploymentPackageKind.ServerModule && item.Satisfied)
                    && releases.Take(expectedModules.Length).Select(item => item.Package.Id).SequenceEqual(expectedModules),
                    $"{appId} reuses every effective server dependency in dependency order");
                if (appId == "relaxkonos.git")
                {
                    const string version = RelaxKonOS.Protocol.Git.GitApiRoutes.CapabilityContractVersion;
                    Require(bundledCandidate.Manifest.Dependencies?.Required.Any(requirement =>
                            requirement.Capability == ServerCapabilities.Git && requirement.ContractVersion == version) == true
                        && releases[0].Capabilities.GetValueOrDefault(ServerCapabilities.Git) == version,
                        "the official Project Editor archive resolves the bundled Git capability contract");
                }
                var operationsBefore = ModulePackageOperationStore.Read(serverRoot).Count;
                var installedBundled = await joint.ExecuteAsync(bundledReview, default);
                Require(installedBundled.Id == appId && applications.IsRegistered(new AppId(appId))
                    && ModulePackageOperationStore.Read(serverRoot).Count == operationsBefore,
                    $"{appId} installs through the coordinator without mutating existing modules");
                if (expectedModules.Contains(RelaxKonOS.Server.Startup.ServerModules.ProxyId))
                {
                    proxyDependents.Add(appId);
                }
                else
                {
                    var directModules = appId == "relaxkonos.webservers" ? [RelaxKonOS.Server.Startup.ServerModules.WebServerId] : expectedModules;
                    var dependencies = directModules.Select(id => new DeploymentPackageKey(DeploymentPackageKind.ServerModule, id)).ToArray();
                    Require(dependencies.All(key => packages.RequiredBy(key).Contains(appId)),
                        $"{appId} is recorded as a dependent of each directly required module");
                    if (appId == "relaxkonos.webservers")
                    {
                        var moduleClient = new ServerModuleManagementClient(factory.CreateClient("joint-fixture"), auth);
                        var inventory = await moduleClient.ReadAsync();
                        var desired = inventory.Where(module => module.DesiredEnabled && module.Id != RelaxKonOS.Server.Startup.ServerModules.CertificatesId)
                            .Select(module => module.Id).Order(StringComparer.Ordinal).ToArray();
                        var disable = await moduleClient.PreviewAsync(new(serviceId, ServerModuleAction.Disable,
                            [RelaxKonOS.Server.Startup.ServerModules.CertificatesId], desired, inventory[0].DesiredRevision!, "verify-webserver-certificate-protection"));
                        Require(disable.BlockedBy.Any(blocker => blocker.ProblemCode == "module-dependency-blocked"
                            && blocker.ModuleId == RelaxKonOS.Server.Startup.ServerModules.CertificatesId),
                            "the server protects Certificates while Web Servers requires it");
                    }
                    await packages.UninstallAsync(appId);
                    Require(dependencies.All(key => !packages.RequiredBy(key).Contains(appId))
                        && ModulePackageOperationStore.Read(serverRoot).Count == operationsBefore,
                        $"uninstalling {appId} removes its dependency without changing the reused modules");
                }
            }

            var proxyModule = new DeploymentPackageKey(DeploymentPackageKind.ServerModule, RelaxKonOS.Server.Startup.ServerModules.ProxyId);
            if (proxyDependents.Count > 0)
            {
                Require(packages.RequiredBy(proxyModule).SequenceEqual(proxyDependents.Order(StringComparer.Ordinal)),
                    "every installed Proxy application protects the shared server module");
                foreach (var appId in proxyDependents)
                {
                    await packages.UninstallAsync(appId);
                    var remaining = proxyDependents.SkipWhile(item => item != appId).Skip(1).Order(StringComparer.Ordinal);
                    Require(packages.RequiredBy(proxyModule).SequenceEqual(remaining),
                        $"uninstalling {appId} preserves the shared dependency of the remaining applications");
                }
            }

            // Use the original desktop archive as a local prerequisite without a server dependency.
            File.Copy(archive, packagePath, overwrite: true);
            await using (var file = File.OpenRead(packagePath))
                await File.WriteAllTextAsync(packagePath + ".sha256", Convert.ToHexStringLower(await SHA256.HashDataAsync(file)));
            await installer.InstallAsync(await installer.InspectLocalAsync(packagePath));
            var offlineArchive = Path.Combine(root, "dependent.roapp");
            await PrepareDesktopArchiveAsync(archive, offlineArchive, "fixture.offline",
                new DeploymentPackageKey(DeploymentPackageKind.Application, AppIdText));
            session.Online = false;
            var requests = factory.Requests;
            var offlineCandidate = await installer.InspectLocalAsync(offlineArchive);
            var offline = await joint.PrepareAsync(offlineCandidate, [], default);
            var offlineApp = await joint.ExecuteAsync(offline, default);
            Require(offlineApp.Id == "fixture.offline" && factory.Requests == requests
                && offline.Plan.OrderedReleases[0].Satisfied,
                "a real desktop package with a satisfied client-only dependency installs offline without module API calls");
            using var availabilityServices = new ServiceCollection().AddSingleton(packages).AddSingleton(applications).BuildServiceProvider();
            using var availability = new ApplicationAvailabilityService(auth, availabilityServices, null!);
            Require(availability.GetCached(new AppId(offlineApp.Id)) is
                    { CanOpen: true, PackageKind: DeploymentPackageKind.Application, ServerIdentity: null }
                && factory.Requests == requests,
                "the offline desktop reports a satisfied local dependency without making a module API call");
            var original = packages.FindInstalled(AppIdText);
            await RewriteDesktopArchiveAsync(archive, packagePath, manifest => manifest["version"] = "2.0.0");
            var blocked = false;
            try { await installer.InstallAsync(await installer.InspectLocalAsync(packagePath)); }
            catch (InvalidOperationException error) when (error.Message.Contains("fixture.offline", StringComparison.Ordinal))
            {
                blocked = true;
            }
            Require(blocked && packages.FindInstalled(AppIdText) == original,
                "an incompatible replacement preserves the app version required by another installed app");
            await packages.UninstallAsync("fixture.offline");
            var upgraded = await installer.InstallAsync(await installer.InspectLocalAsync(packagePath));
            Require(upgraded.Version == "2.0.0", "removing the consuming app lets the same replacement proceed");
            await packages.UninstallAsync(AppIdText);

        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            if (Path.GetDirectoryName(root) == parent)
            {
                // Windows can retain the app's loaded package files until the process exits.
                try { Directory.Delete(root, recursive: true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static Task PrepareDesktopArchiveAsync(string source, string path,
        string appId = AppIdText, DeploymentPackageKey? dependency = null, string? optionalModuleId = null,
        string? capability = null, string? contractVersion = null) =>
        RewriteDesktopArchiveAsync(source, path, manifest =>
        {
            var package = dependency ?? new DeploymentPackageKey(DeploymentPackageKind.ServerModule, ModuleId);
            manifest["id"] = appId;
            manifest["dependencies"] = new JsonObject
            {
                ["required"] = new JsonArray(new JsonObject
                {
                    ["package"] = new JsonObject { ["kind"] = (int)package.Kind, ["id"] = package.Id },
                    ["minimumVersion"] = "1.0.0",
                    ["maximumVersionExclusive"] = "2.0.0",
                }),
            };
            if (capability is not null)
            {
                var required = manifest["dependencies"]!["required"]![0]!;
                required["capability"] = capability;
                required["contractVersion"] = contractVersion;
            }
            if (optionalModuleId is not null)
                manifest["dependencies"]!["optional"] = new JsonArray(new JsonObject
                {
                    ["package"] = new JsonObject { ["kind"] = (int)DeploymentPackageKind.ServerModule, ["id"] = optionalModuleId },
                });
        });

    private static async Task RewriteDesktopArchiveAsync(string source, string path, Action<JsonNode> edit)
    {
        File.Copy(source, path, overwrite: true);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            var entry = archive.GetEntry("manifest.json")!;
            JsonNode manifest;
            using (var input = entry.Open()) manifest = JsonNode.Parse(input)!;
            edit(manifest);
            entry.Delete();
            using var output = new StreamWriter(archive.CreateEntry("manifest.json").Open());
            await output.WriteAsync(manifest.ToJsonString());
        }
        await using var file = File.OpenRead(path);
        await File.WriteAllTextAsync(path + ".sha256", Convert.ToHexStringLower(await SHA256.HashDataAsync(file)));
    }

    private static async Task ExpectRestartAsync(JointAppDeploymentService service, JointAppDeploymentService.Review review)
    {
        try { await service.ExecuteAsync(review, default); }
        catch (InvalidOperationException error) when (error.Message == "deployment-module-AwaitingRestart") { return; }
        throw new InvalidOperationException("The installation should wait for a server restart.");
    }

    private static async Task ExpectInterruptedEnableAsync(JointAppDeploymentService service, JointAppDeploymentService.Review review)
    {
        try { await service.ExecuteAsync(review, default); }
        catch (HttpRequestException error) when (error.Message == "fixture-enable-apply-interrupted") { return; }
        throw new InvalidOperationException("Expected the enable request to be interrupted.");
    }
}
