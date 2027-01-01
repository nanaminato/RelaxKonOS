using System.Runtime.Versioning;
using System.Text.Json;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

[SupportedOSPlatform("windows")]
internal static class LocalUninstallEvidenceChecks
{
    public static async Task RunAsync()
    {
        Check(WindowsActiveShares.ShareOverlaps(@"C:\APP\shared", @"c:\app"));
        Check(WindowsActiveShares.ShareOverlaps(@"c:\", @"C:\data"));
        Check(WindowsActiveShares.ShareOverlaps(@"C:\data", @"C:\data\"));
        Check(!WindowsActiveShares.ShareOverlaps(@"C:\app-other", @"C:\app"));
        Check(!WindowsActiveShares.ShareOverlaps(@"\\server\share", @"C:\app"));
        const string server = @"""C:\Program Files\RK\versions\1\server\RelaxKonOS.Server.exe"" ";
        foreach (var (kind, command) in new[]
        {
            (ResourceKind.Server, server + "--urls \"http://localhost:5000\""),
            (ResourceKind.ProxyExpiry, server + "proxy-expiry-worker"),
            (ResourceKind.SubscriptionRefreshService, server + "subscription-refresh-worker"),
            (ResourceKind.CertificateRenewalService, server + "certificate-renewal-worker"),
            (ResourceKind.TunnelWatch, server + "tunnel-watch-worker"),
            (ResourceKind.Helper, @"""C:\Program Files\RK\versions\1\privileged-helper\RelaxKonOS.PrivilegedHelper.exe"" --windows-service --config ""C:\Data\privileged-helper\helper.json"""),
            (ResourceKind.Guardian, @"""C:\Program Files\RK\guardian-service\1\RelaxKonOS.Guardian.Agent.exe"" --config ""C:\Data\guardian\guardian.json""")
        })
        {
            var account = kind is ResourceKind.Guardian or ResourceKind.Helper ? "LocalSystem" : @"NT AUTHORITY\LocalService";
            bool Matches(string value, string owner) => WindowsIntegrationProbe.MatchesRegistration(kind,
                @"C:\Program Files\RK", @"C:\Data", "1", "http://localhost:5000/", value, owner);
            Check(Matches(command, account));
            Check(!Matches(command + " --foreign", account));
            Check(!Matches(command.Replace(@"\1\", @"\2\"), account));
            Check(!Matches(command, "NetworkService"));
        }
        Console.WriteLine("PASS seven local service registrations reject wrong role, version and account.");
        var registryPath = @"Software\RelaxKonOS.Tests." + Guid.NewGuid().ToString("N");
        using var user = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.CurrentUser,
            Microsoft.Win32.RegistryView.Registry64);
        try
        {
            using var machine = user.CreateSubKey(registryPath);
            Check(!LocalWindowsEvidenceReader.HasOfflinePolicy(machine));
            using var recovery = machine.CreateSubKey(@"SOFTWARE\RelaxKonOS");
            using var grant = machine.CreateSubKey(@"SOFTWARE\Policies\RelaxKonOS");
            recovery.SetValue("Other", 1);
            Check(!LocalWindowsEvidenceReader.HasOfflinePolicy(machine));
            recovery.SetValue("inboundrecovery", 0);
            Check(LocalWindowsEvidenceReader.HasOfflinePolicy(machine));
            grant.SetValue("SubscriptionRefresh", "[]");
            recovery.DeleteValue("InboundRecovery");
            Check(LocalWindowsEvidenceReader.HasOfflinePolicy(machine));
            grant.DeleteValue("SubscriptionRefresh");
            Check(!LocalWindowsEvidenceReader.HasOfflinePolicy(machine));
            Console.WriteLine("PASS: Windows preview blocked malformed inbound policy and subscription grants independently.");
        }
        finally { user.DeleteSubKeyTree(registryPath); }
        var fixture = Directory.CreateTempSubdirectory("uninstall-preview-");
        try { await VerifyAsync(fixture.FullName); }
        finally { fixture.Delete(recursive: true); }
    }

    private static async Task VerifyAsync(string root)
    {
        var identity = new WindowsPreviewIdentity("fixture-user", false, root, root, root);
        static IReadOnlyList<IntegrationFact> Probe(bool personal, string program, string data, string version, string? listenUrl) => personal
            ? [new(ResourceKind.Startup, Finding.Present, Finding.Present, Finding.Unknown)]
            : [new(ResourceKind.Server, Finding.Present, Finding.Present, Finding.Absent)];
        var reader = new LocalWindowsEvidenceReader(() => identity, Probe);
        var program = Directory.CreateDirectory(Path.Combine(root, @"RelaxKonOS-Personal\program")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(root, @"RelaxKonOS-Personal\data")).FullName;
        var id = ServerInstallationId.NewId();
        var target = new PreviewTargetBinding(PreviewEntry.LocalWindows, LocalWindowsServerInstaller.JournalHostId, 1,
            identity.Sid, "local", ServerInstallMode.WindowsUser, id, program, data, "1.0");
        var state = Path.Combine(data, "install-state.json");
        string State(string mode) => JsonSerializer.Serialize(new { schemaVersion = 1, installed = true, mode,
            installationId = id, version = "1.0", installRoot = program, dataRoot = data });
        File.WriteAllText(state, State("windowsUser"), System.Text.Encoding.UTF8);
        var engine = Directory.CreateDirectory(Path.Combine(program, @"deployment\bootstrap"));
        File.WriteAllText(Path.Combine(engine.FullName, "Uninstall-RelaxKonOS.ps1"), "throw 'must never execute'");
        var exe = Directory.CreateDirectory(Path.Combine(program, "server"));
        File.WriteAllText(Path.Combine(exe.FullName, "RelaxKonOS.Server.exe"), "not an executable");
        var server = Directory.CreateDirectory(Path.Combine(data, "server"));
        var db = Path.Combine(server.FullName, "relaxkonos.db");
        File.WriteAllText(db, "not a database");
        var events = Path.Combine(server.FullName, "event-alerts.db");
        File.WriteAllText(events, "opaque");
        var unexpected = Directory.CreateDirectory(Path.Combine(data, "guardian"));
        File.WriteAllText(Path.Combine(unexpected.FullName, "script-claims.db"), "not a personal component");
        File.WriteAllText(Path.Combine(unexpected.FullName, "workload-runs.db"), "not a personal component");
        var version = Directory.CreateDirectory(Path.Combine(program, @"versions\1.0\server"));
        var config = Path.Combine(version.FullName, "appsettings.host.json");
        File.WriteAllText(config, "private");
        Directory.CreateDirectory(Path.Combine(server.FullName, "managed-certificates"));
        File.WriteAllText(Path.Combine(server.FullName, "security-audit.db"), "audit");
        var proxy = Directory.CreateDirectory(Path.Combine(data, @"Proxy\state"));
        Directory.CreateDirectory(Path.Combine(data, "compose"));
        string[] Snapshot() => Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(p => p + File.GetLastWriteTimeUtc(p).Ticks +
                (File.Exists(p) ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))) : "")).ToArray();
        // An unrelated executable at the root cannot replace the version-bound cleanup process.
        Check((await reader.ReadAsync(target, default)).CleanupProgram == Finding.Absent);
        File.WriteAllText(Path.Combine(version.FullName, "RelaxKonOS.Server.exe"), "fixture");
        foreach (var relative in new[] { @"Proxy\state\inbound\proxy-server.protected",
            @"Proxy\state\inbound\proxy-server.protected.staged", @"Proxy\config\inbound\proxy-server.head",
            @"Proxy\state\inbound\proxy-server.protected.expiry", @"Proxy\state\inbound\proxy-server.protected.expiry.new",
            @"Proxy\state\inbound\proxy-server.protected.uninstall", @"Proxy\config\inbound\proxy-server.head.uninstall",
            @"Proxy\config\inbound\PROXY-SERVER.HEAD.NEW", @"Proxy\state\proxy-server.protected.staged.new",
            @"Proxy\config\proxy-server.head.recovered", @"Proxy\state\proxy-operations.json.new",
            @"Proxy\state\proxy-tun-recovery.json.bak", @"Proxy\config\backup-id.yaml",
            @"Proxy\state\mihomo-publication.protected", @"Proxy\config\active.yaml.bak" })
        {
            var path = Path.Combine(data, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "fixture");
            Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
            File.Delete(path);
        }
        var receiptsPath = Path.Combine(data, @"Proxy\state\inbound\proxy-server.receipts");
        var sealPath = Path.Combine(data, @"Proxy\config\inbound\proxy-server.receipts.seal");
        using (File.Open(receiptsPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
            using (File.Open(sealPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Absent);
        }
        File.Delete(receiptsPath);
        Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
        File.Delete(sealPath);
        File.WriteAllText(sealPath + ".new", "pending");
        Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
        File.Delete(sealPath + ".new");
        Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Absent);
        Console.WriteLine("PASS Windows local preview detects orphan and pending receipt files without opening a locked pair.");
        foreach (var basis in new[] { data, server.FullName })
        {
            var nested = Directory.CreateDirectory(Path.Combine(basis, "databases"));
            Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
            nested.Delete();
        }
        var external = Directory.CreateDirectory(Path.Combine(root, "RelaxKonOS-Personal", identity.Sid, "webserver"));
        var siteRoot = external.CreateSubdirectory("nginx-retained-" + Guid.NewGuid().ToString("N"));
        Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Absent);
        foreach (var name in new[] { "nginx-removing-review.json", ".removing-stage" })
        {
            var intent = Path.Combine(external.FullName, name);
            using (File.Open(intent, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
            File.Delete(intent);
        }
        siteRoot.Delete();
        external.Delete();
        var webRoot = Path.Combine(data, "webserver");
        Directory.CreateDirectory(webRoot);
        Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Absent);
        foreach (var siteFolder in new[] { "nginx", "nginx-retained-" + Guid.NewGuid().ToString("N"), ".nginx-install" })
        {
            var instance = Directory.CreateDirectory(Path.Combine(webRoot, siteFolder));
            var site = Path.Combine(instance.FullName, "site.conf");
            using (File.Open(site, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
            File.Delete(site);
            instance.Delete();
        }
        Directory.Delete(webRoot);
        File.WriteAllText(webRoot, "unexpected");
        Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
        File.Delete(webRoot);
        var recovery = Path.Combine(Directory.CreateDirectory(Path.Combine(data, "deployment")).FullName, ".purge-sqlite");
        using (File.Open(recovery, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            Check((await reader.ReadAsync(target, default)).ManifestInScope == Finding.Absent);
        File.Delete(recovery);
        Directory.CreateDirectory(recovery);
        Check((await reader.ReadAsync(target, default)).ManifestInScope == Finding.Absent);
        Directory.Delete(recovery);
        Check((await reader.ReadAsync(target, default)).ManifestInScope == Finding.Present);
        foreach (var location in new[] { @"server\application-deployments", @"server\backup-recovery",
            @"server\tunnels\frp", @"server\tunnels\recovery", @"server\runtimes\frp\frps",
            @"privileged-runtimes\frp", @"runtimes\frp", @"Proxy\config\profiles" })
        {
            var retainedRoot = Directory.CreateDirectory(Path.Combine(data, location));
            var privateFile = Path.Combine(retainedRoot.FullName, ".private");
            using (File.Open(privateFile, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
            File.Delete(privateFile);
        }
        Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Absent);
        foreach (var composeFolder in new[] { "compose", "docker-compose" })
        {
            var stacks = Path.Combine(data, composeFolder);
            var scratch = Directory.CreateDirectory(Path.Combine(stacks, "preview"));
            var history = Path.Combine(stacks, "stack-operations.json");
            using (File.Open(history, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Absent);
                var draftPath = Path.Combine(scratch.FullName, ".draft");
                File.WriteAllText(draftPath, "private");
                Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
                File.Delete(draftPath);
                var project = Directory.CreateDirectory(Path.Combine(stacks, "project"));
                Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
                project.Delete();
            }
            File.Delete(history);
            scratch.Delete();
            if (composeFolder == "docker-compose") Directory.Delete(stacks);
        }
        var account = Directory.CreateDirectory(Path.Combine(server.FullName, "managed-certificates", "acme"));
        Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
        account.Delete();
        Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Absent);
        File.Move(db, db + ".saved");
        Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
        Directory.CreateDirectory(db);
        Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
        Directory.Delete(db);
        File.Move(db + ".saved", db);
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
        {
            Directory.CreateDirectory(db + suffix);
            Check((await reader.ReadAsync(target, default)).DataBlocked == Finding.Present);
            Directory.Delete(db + suffix);
        }
        Check((await reader.ReadAsync(target, default)).NestedMihomo == Finding.Absent);
        foreach (var basis in new[] { data, server.FullName })
        foreach (var relative in new[] { "managed-mihomo", @"Proxy\engines\mihomo", @"Proxy\state\mihomo-runtime.json" })
        {
            var entry = Directory.CreateDirectory(Path.Combine(basis, relative));
            Check((await reader.ReadAsync(target, default)).NestedMihomo == Finding.Present);
            entry.Delete();
            if (relative == @"Proxy\engines\mihomo") Directory.Delete(Path.Combine(basis, @"Proxy\engines"));
        }
        File.WriteAllText(Path.Combine(proxy.FullName, "mihomo-runtime.json"), "private marker");
        var original = Snapshot();
        using (File.Open(config, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (File.Open(events, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (File.Open(db, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            for (var i = 0; i < 3; i++)
            {
                var result = await reader.ReadAsync(target, default);
                Check(result.Observation.Outcome == ObservationOutcome.Partial && result.Installed == Finding.Present);
                Check(result.Resources.Count(r => r.Resource == ResourceKind.PlatformDatabase) == 2 &&
                    result.Resources.Any(r => r.Resource == ResourceKind.Deployment));
                Check(result.WindowsConfiguration is { Source: true, Retained: false });
                Check(result.Resources.Any(r => r.Resource == ResourceKind.Certificate) &&
                    result.Resources.Any(r => r.Resource == ResourceKind.Audit));
                Check(result.CleanupProgram == Finding.Present && result.MihomoRemnants == Finding.Present &&
                    result.NestedMihomo == Finding.Present && result.DataBlocked == Finding.Absent);
                var rules = UninstallRules.Resolve(target.Entry, target.Mode, result.LauncherHash, result.EngineHash, result.Source);
                Check(rules.LauncherKnown && !rules.EngineKnown);
            }
        }
        Check(original.SequenceEqual(Snapshot()));
        Directory.CreateDirectory(Path.Combine(data, @"deployment\appsettings.host.json"));
        File.WriteAllText(Path.Combine(server.FullName, "database-secrets"), "not a directory");
        var ambiguous = await reader.ReadAsync(target, default);
        Check(ambiguous.WindowsConfiguration is { Source: true, Retained: null });
        Check(ambiguous.UnverifiedResources?.Contains(ResourceKind.Credentials) == true);
        var marker = Path.Combine(proxy.FullName, "mihomo-runtime.json");
        File.Move(marker, marker + ".bak");
        Directory.CreateDirectory(marker);
        Check((await reader.ReadAsync(target, default)).MihomoRemnants == Finding.Unknown);
        Directory.Delete(marker);
        File.WriteAllText(Path.Combine(data, @"Proxy\engines"), "blocked");
        Check((await reader.ReadAsync(target, default)).MihomoRemnants == Finding.Unknown);
        async Task CheckJunctionAsync(string destination, LinkState? expected, bool broken = false, bool current = false)
        {
            // Create only the fixture junction outside the reader. No administrative symlink privilege is needed.
            var start = new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                ArgumentList = { "-NoProfile", "-NonInteractive", "-Command",
                    "New-Item -ItemType Junction -Path $env:RK_FIXTURE_LINK -Target $env:RK_FIXTURE_TARGET -ErrorAction Stop | Out-Null" }
            };
            var link = current ? Path.Combine(program, "current") : Path.Combine(exe.FullName, "data");
            start.Environment["RK_FIXTURE_LINK"] = link;
            start.Environment["RK_FIXTURE_TARGET"] = destination;
            using var process = System.Diagnostics.Process.Start(start)!;
            await process.WaitForExitAsync();
            Check(process.ExitCode == 0 && new DirectoryInfo(link).LinkTarget is not null);
            try
            {
                if (broken) Directory.Move(destination, destination + ".held");
                var evidence = await reader.ReadAsync(target, default);
                if (expected is null)
                {
                    Check(evidence.Installed == Finding.Unknown && evidence.Resources.Count == 0);
                    return;
                }
                if (evidence.Junction != expected)
                    throw new InvalidOperationException($"Expected {expected}, got {evidence.Junction}, issues={string.Join(",", evidence.Observation.Sources.SelectMany(s => s.Issues).Select(i => i.Code))}");
                Check(new DirectoryInfo(link).LinkTarget is not null);
                Check(evidence.Integrations?.Single(i => i.Kind == ResourceKind.Startup).Installed == Finding.Present);
                Check(evidence.Integrations?.Single(i => i.Kind == ResourceKind.Server).Running == Finding.Unknown);
            }
            finally
            {
                Directory.Delete(link);
                if (broken) Directory.Move(destination + ".held", destination);
            }
        }
        await CheckJunctionAsync(version.Parent!.FullName, LinkState.None, current: true);
        var other = Directory.CreateDirectory(Path.Combine(program, "versions", "2.0"));
        await CheckJunctionAsync(other.FullName, null, current: true);
        await CheckJunctionAsync(server.FullName, LinkState.Expected);
        await CheckJunctionAsync(Path.Combine(data, "compose"), LinkState.Foreign);
        await CheckJunctionAsync(root, LinkState.Unknown);
        await CheckJunctionAsync(server.FullName, LinkState.Broken, true);
        async Task RejectAsync(PreviewTargetBinding binding)
        {
            var result = await reader.ReadAsync(binding, default);
            Check(result.Observation.Outcome == ObservationOutcome.Unavailable && result.Resources.Count == 0);
        }
        await RejectAsync(target with { AccountRef = "another-user" });
        await RejectAsync(target with { Version = "2.0" });
        await RejectAsync(target with { InstallationId = ServerInstallationId.NewId() });
        await RejectAsync(target with { DataRoot = program });
        identity = identity with { Elevated = true };
        await RejectAsync(target);
        identity = identity with { Elevated = false };
        var calls = 0;
        var switched = new LocalWindowsEvidenceReader(() => calls++ == 0 ? identity : identity with { Sid = "changed" }, Probe);
        Check((await switched.ReadAsync(target, default)).Resources.Count == 0);
        File.WriteAllText(state, State("windowsSystem"));
        target = target with { Mode = ServerInstallMode.WindowsSystem };
        var tasksRoot = Directory.CreateDirectory(Path.Combine(data, "guardian")).FullName;
        var workloads = Path.Combine(tasksRoot, "workloads.json");
        var scripts = Path.Combine(tasksRoot, "scripts.json");
        File.WriteAllText(workloads, "[{}]");
        File.WriteAllText(scripts, """[{"state":"running"}]""");
        Check(await reader.ReadAsync(target, default) is { GuardianWorkloads: Finding.Present, GuardianScriptsBusy: Finding.Present });
        File.WriteAllText(scripts, "invalid");
        Check(await reader.ReadAsync(target, default) is { GuardianWorkloads: Finding.Present, GuardianScriptsBusy: Finding.Unknown });
        File.WriteAllText(scripts, """[{"state":"interrupted"}]""");
        Check(await reader.ReadAsync(target, default) is { GuardianWorkloads: Finding.Present, GuardianScriptsBusy: Finding.Unknown });
        using var proofFile = File.Open(Path.Combine(tasksRoot, "script-claims.key"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        var paired = await reader.ReadAsync(target, default);
        Check(paired is { GuardianWorkloads: Finding.Present, GuardianScriptsBusy: Finding.Absent });
        Check(paired.Resources.Any(r => r.Resource == ResourceKind.Credentials && r.Target.Logical == proofFile.Name));
        Console.WriteLine("PASS Windows local preview reports missing script key as unknown and identifies the locked key by metadata.");
        File.Delete(scripts);
        File.Delete(workloads);
        Check((await reader.ReadAsync(target, default)).Payload == Finding.Present);
        File.WriteAllText(state, State("windowsSystem").Replace("{", "{\"installed\":false,"));
        await RejectAsync(target);
        var view = new UninstallPreviewCoordinator(reader);
        File.WriteAllBytes(state, new byte[262145]);
        await view.RefreshAsync(new(target, UninstallSelection.Local(ServerDataRetention.Delete), 1));
        Check(view.Status == PreviewStatus.Unavailable && view.Result!.Report.Issues.Any(i => i.Code == "uninstall.invalid"));
        view.Dispose();
        Console.WriteLine("PASS: Local Windows metadata, locked database, Nginx, deployment, backup, tunnel and proxy storage, read-only snapshots, identity isolation and bounded state.");
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new InvalidOperationException($"Local Windows uninstall evidence failed at {line}.");
    }
}
