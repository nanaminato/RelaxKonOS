using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Client.Apps.AppInstaller.ViewModels;
using RelaxKonOS.Client.Apps.AppInstaller.Views;
using RelaxKonOS.Client.Apps.ComponentCenter;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.ManagedRuntimes.Catalog;
using RelaxKonOS.Runtime;

internal static class OfflineSoftwareBundleChecks
{
    private const string AppId = "offline-fixture.notepad";
    private const string SourceId = "offline-fixture-components";
    private const string ArtifactPath = "packages/notepad.roapp";

    public static void Run(string artifact, string? upgradeArtifact = null, ShellSettings? settings = null,
        RelaxKonOS.AppSDK.ISystemLanguage? language = null)
    {
        var task = RunAsync(Path.GetFullPath(artifact), upgradeArtifact, settings, language);
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!task.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        if (!task.IsCompleted) throw new TimeoutException("Offline bundle acceptance timed out.");
        task.GetAwaiter().GetResult();
        Console.WriteLine("Offline bundle installed and upgraded Notepad; tampering, replay and network access checks passed.");
    }

    private static async Task RunAsync(string artifact, string? upgradeArtifact, ShellSettings? settings,
        RelaxKonOS.AppSDK.ISystemLanguage? language)
    {
        var root = Directory.CreateTempSubdirectory("relaxkonos-offline-test-");
        var transport = new BlockedNetwork();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var services = new ServiceCollection().BuildServiceProvider();
        using var http = new HttpClient(transport, disposeHandler: false);
        using var trust = new ComponentCatalogSourceStore(Path.Combine(root.FullName, "trust"), "offline-test", transport);
        var policy = new ComponentCatalogSourcePolicy(1, SourceId, "Test publisher", "offline-fixture", "user-trusted",
            "https://offline-fixture.invalid/", "catalog.signed.json",
            new Dictionary<string, string> { ["test"] = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) }, ["roapp"], [], 604800, true);
        trust.Approve(policy, trust.Revision, policy.Fingerprint);
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        var apps = new ApplicationManager(windows, services);
        var permissions = new RoappCatalogChecks.Permissions();
        ExternalAppContextFactory? context = null;
        if (upgradeArtifact is not null)
        {
            windows.Attach(new Canvas { Width = 1100, Height = 800 });
            var auth = DispatchProxy.Create<IAuthSession, TailscaleScopeAuthFixture>();
            context = new ExternalAppContextFactory(permissions, null!, language!, settings!, null!, auth, null!, windows,
                null!, null!, new SshDesktopSession(null!, settings!), null!, null!, null!, null!, apps,
                new UsageMemoryStore(Path.Combine(root.FullName, "memory.json")), null!, null!, null!, null!);
        }
        var official = Directory.CreateDirectory(Path.Combine(root.FullName, "OfficialApps")).FullName;
        await File.WriteAllTextAsync(Path.Combine(official, OfficialDesktopPackages.SourceFile),
            """{"catalogUri":"https://offline-fixture.invalid/catalog.json"}""");
        var packages = new DeveloperPackageManager(apps, context!, windows, permissions,
            new RoappCatalogChecks.Diagnostics(), new VirtualSystemDrive(Path.Combine(root.FullName, "drive")), official, http);
        var installer = new AppPackageInstallerService(packages, null!, trust);
        using var model = new AppInstallerViewModel(installer);
        var window = new Window { Width = 620, Height = 620, Content = new AppInstallerView { DataContext = model } };
        try
        {
            window.Show();
            await model.OpenAsync();
            var first = await PublishAsync("1.0.0", 1);
            var update = await PublishAsync("1.1.0", 2);
            var revision = trust.Revision;
            await SelectAsync(first);
            Check(trust.Revision == revision && packages.FindInstalled(AppId) is null && model.ReviewOfflineCommand.CanExecute(null),
                "Opening the bundle previews a release without accepting the catalog or installing.");
            var view = (AppInstallerView)window.Content!;
            var search = view.FindControl<TextBox>("OfflineSearch")!;
            Dispatcher.UIThread.RunJobs();
            search.Text = "missing-app";
            Dispatcher.UIThread.RunJobs();
            Check(model.NoOfflineMatches && !model.ReviewOfflineCommand.CanExecute(null),
                "An empty filter cannot review a previously selected package.");
            search.Text = AppId.ToUpperInvariant();
            Dispatcher.UIThread.RunJobs();
            Check(model.SelectedOfflineApp?.Id == AppId && model.ReviewOfflineCommand.CanExecute(null),
                "Filtering the actual offline catalog by application ID selects the release.");
            Check(search.Focus(), "Offline search accepts keyboard focus.");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Check(view.FindControl<ListBox>("OfflineList")!.IsKeyboardFocusWithin && !model.HasPackage &&
                !model.IsBusy && packages.FindInstalled(AppId) is null,
                "Enter moves to the offline result without opening review or installing.");
            await model.ReviewOfflineCommand.ExecuteAsync(null);
            Check(model.CurrentPackage is { IsOfflineBundle: true } && packages.FindInstalled(AppId) is null,
                "Staging must wait for the normal install confirmation.");
            await model.InstallCommand.ExecuteAsync(null);
            Check(packages.FindInstalled(AppId)?.Version == "1.0.0", $"Initial offline install failed: {model.Status}");
            await VerifyLaunchAsync();
            await SelectAsync(first);
            Check(model.OfflineSearch == AppId.ToUpperInvariant() && model.SelectedOfflineApp?.Id == AppId,
                "Returning from install retains the bundle search and selection.");
            Check(!model.ReviewOfflineCommand.CanExecute(null), "The already installed version cannot be reinstalled through the bundle.");

            var tampered = Path.Combine(root.FullName, "tampered.rkoffline");
            File.Copy(update, tampered);
            using (var zip = ZipFile.Open(tampered, ZipArchiveMode.Update))
            {
                var original = zip.GetEntry(ArtifactPath)!;
                var bytes = new byte[checked((int)original.Length)];
                using (var input = original.Open())
                    await input.ReadExactlyAsync(bytes);
                original.Delete();
                bytes[^1] ^= 1;
                await using var altered = zip.CreateEntry(ArtifactPath).Open();
                await altered.WriteAsync(bytes);
            }
            await SelectAsync(tampered);
            await model.ReviewOfflineCommand.ExecuteAsync(null);
            Check(model.CurrentPackage is null && trust.Snapshot(SourceId).Publication.Sequence == 1
                && packages.FindInstalled(AppId)?.Version == "1.0.0", "Tampering cannot advance the catalog or the installed version.");

            await SelectAsync(update);
            await model.ReviewOfflineCommand.ExecuteAsync(null);
            Check(model.CurrentPackage is { IsUpdate: true, Manifest.Version: "1.1.0" }, $"Upgrade review failed: {model.Status}");
            await model.InstallCommand.ExecuteAsync(null);
            Check(packages.FindInstalled(AppId)?.Version == "1.1.0" && apps.IsRegistered(new AppId(AppId)),
                $"Offline upgrade must register the new version: {model.Status}");
            await VerifyLaunchAsync();
            model.CloseOfflineCommand.Execute(null);
            await SelectAsync(first);
            Check(!model.HasOfflineCatalog && packages.FindInstalled(AppId)?.Version == "1.1.0", "An older signed catalog is rejected.");
            var needsModule = await PublishAsync("1.2.0", 3, requiresModule: true);
            await SelectAsync(needsModule);
            await model.ReviewOfflineCommand.ExecuteAsync(null);
            Check(model.CurrentPackage is null && trust.Snapshot(SourceId).Publication.Sequence == 2
                && packages.FindInstalled(AppId)?.Version == "1.1.0",
                "The first offline slice cannot silently deploy required server modules.");
            Check(transport.Attempts == 0, "Opening App Installer and all bundle actions must avoid both network transports.");
        }
        finally
        {
            window.Close();
            trust.Dispose();
            try { root.Delete(recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        async Task SelectAsync(string path)
        {
            model.RequestOfflineBundleAsync = () => Task.FromResult<string?>(path);
            await model.ChooseOfflineCommand.ExecuteAsync(null);
        }

        async Task VerifyLaunchAsync()
        {
            if (upgradeArtifact is null) return;
            var installed = packages.FindInstalled(AppId)!;
            Check(await packages.LaunchAsync(AppId)
                && windows.Windows.Any(window => window.View.Content?.GetType() is { } view
                    && view.FullName == "RelaxKonOS.App.Notepad.NotepadView"
                    && view.Assembly.Location.StartsWith(installed.InstallationPath + Path.DirectorySeparatorChar, StringComparison.Ordinal)),
                "The offline-installed Notepad must open its editor from the current installed version.");
            Console.WriteLine($"Notepad {installed.Version} opened its editor offline.");
        }

        async Task<string> PublishAsync(string version, long sequence, bool requiresModule = false)
        {
            var site = Directory.CreateDirectory(Path.Combine(root.FullName, version)).FullName;
            Directory.CreateDirectory(Path.Combine(site, "packages"));
            Directory.CreateDirectory(Path.Combine(site, "manifests"));
            var package = Path.Combine(site, ArtifactPath);
            File.Copy(sequence == 1 ? artifact : upgradeArtifact ?? artifact, package);
            using (var zip = ZipFile.Open(package, ZipArchiveMode.Update))
            {
                var entry = zip.GetEntry("manifest.json")!;
                JsonObject manifest;
                using (var reader = new StreamReader(entry.Open())) manifest = JsonNode.Parse(await reader.ReadToEndAsync())!.AsObject();
                entry.Delete();
                manifest["id"] = AppId;
                manifest["version"] = version;
                if (requiresModule)
                    manifest["dependencies"] = JsonNode.Parse("""{"required":[{"package":{"kind":1,"id":"relaxkonos.terminal"}}]}""");
                await using var output = zip.CreateEntry("manifest.json").Open();
                await JsonSerializer.SerializeAsync(output, manifest);
            }
            var digest = RemoteCatalogRules.Hash(await File.ReadAllBytesAsync(package));
            var desktop = RoappComponentInstallerProvider.Desktop;
            var target = new ComponentInstallTarget(desktop.Os, [desktop.Architecture], new("roapp", true), "DesktopApp", false,
                new("catalog"), new("catalog-artifact", Format: "roapp", Reference: "../" + ArtifactPath, Sha256: digest, Version: version));
            var component = new ComponentManifest(1, AppId, AppId, "system", "Notepad", "fixture.description", "Application", AppId,
                [], [], [], [AppId], [target]);
            var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            await File.WriteAllTextAsync(Path.Combine(site, "manifests/notepad.json"), JsonSerializer.Serialize(component, json));
            await File.WriteAllTextAsync(Path.Combine(site, "catalog.json"),
                JsonSerializer.Serialize(new ComponentCatalogIndex(1, [new(AppId, "manifests/notepad.json")], []), json));
            var now = DateTimeOffset.UtcNow.AddMinutes(-1);
            var signed = await ComponentCatalogPublisher.BuildAsync(site, SourceId, "offline-fixture", sequence, "test", key,
                now, now.AddDays(7), [], []);
            var bundle = Path.Combine(root.FullName, version + ".rkoffline");
            await OfflineComponentBundle.WriteAsync(site, bundle, signed);
            return bundle;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class BlockedNetwork : HttpMessageHandler, IComponentCatalogTransport
    {
        internal int Attempts { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Attempts++;
            throw new HttpRequestException("Network is disabled for offline bundle acceptance.");
        }

        public Task CopyAsync(ComponentCatalogSourcePolicy policy, string path, long maximumBytes, Stream destination, CancellationToken ct)
        {
            Attempts++;
            throw new HttpRequestException("Network is disabled for offline bundle acceptance.");
        }
    }
}
