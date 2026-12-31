using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;
using RelaxKonOS.Protocol.ServerCenter;

[SupportedOSPlatform("windows")]
internal static class WindowsPreviewChannelChecks
{
    public static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("windows-channel-");
        try { await VerifyAsync(root.FullName); }
        finally { root.Delete(recursive: true); }
    }

    private static async Task VerifyAsync(string root)
    {
        var id = ServerInstallationId.NewId();
        var binding = new PreviewTargetBinding(PreviewEntry.RemoteSsh, "host", 1, Environment.UserName, "trust",
            ServerInstallMode.WindowsSystem, id, Version: "1.2.3");
        var locator = Directory.CreateDirectory(Path.Combine(root, "RelaxKonOS-Deployment"));
        var installRoot = Directory.CreateDirectory(Path.Combine(root, "部署 $(fixture)")).FullName;
        var dataRoot = Directory.CreateDirectory(Path.Combine(root, "服务数据")).FullName;
        var config = Path.Combine(locator.FullName, "roots.json");
        File.WriteAllText(config, JsonSerializer.Serialize(new { installRoot, dataRoot }));
        File.WriteAllText(Path.Combine(dataRoot, "install-state.json"), JsonSerializer.Serialize(new
        {
            schemaVersion = 1, mode = "windowsSystem", installed = true, installationId = id,
            version = binding.Version, installRoot, dataRoot
        }));
        var folder = Directory.CreateDirectory(Path.Combine(installRoot, "server"));
        File.WriteAllText(Path.Combine(folder.FullName, "RelaxKonOS.Server.exe"), "fixture");
        var storage = Directory.CreateDirectory(Path.Combine(dataRoot, "server"));
        var database = Path.Combine(storage.FullName, "relaxkonos.db");
        var backup = Directory.CreateDirectory(Path.Combine(dataRoot, "deployment"));
        File.WriteAllText(Path.Combine(backup.FullName, "appsettings.host.json"), "retained");
        using var source = File.Open(Path.Combine(folder.FullName, "appsettings.host.json"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        var certificates = Directory.CreateDirectory(Path.Combine(storage.FullName, "certificates"));
        using var certificate = File.Open(Path.Combine(certificates.FullName, "bootstrap.pfx"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        File.WriteAllText(Path.Combine(storage.FullName, "security-audit.db"), "audit");

        async Task<UninstallEvidence?> Probe(PreviewTargetBinding target)
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                SshNetServerCenterTransport.WindowsPreviewCommand["powershell.exe ".Length..])
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            info.Environment["ProgramData"] = root;
            info.Environment["ProgramFiles"] = root;
            using var child = Process.Start(info)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var output = SshNetServerCenterTransport.ReadPreviewOutputAsync(
                child.StandardOutput.BaseStream, child.StandardError.BaseStream, timeout);
            await child.StandardInput.BaseStream.WriteAsync(SshNetServerCenterTransport.WindowsPreviewInput(target), timeout.Token);
            child.StandardInput.Close();
            await child.WaitForExitAsync(timeout.Token);
            var bytes = await output;
            if (child.ExitCode != 0)
            {
                Check(bytes.Length == 0);
                return null;
            }
            return SshNetServerCenterTransport.ParsePreview(bytes, target, "fixture");
        }
        Check((await Probe(binding))?.CleanupProgram == Finding.Absent);
        var recovery = Path.Combine(Directory.CreateDirectory(Path.Combine(dataRoot, "deployment")).FullName, ".purge-sqlite");
        using (File.Open(recovery, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            Check((await Probe(binding))?.ManifestInScope == Finding.Absent);
        File.Delete(recovery);
        Directory.CreateDirectory(recovery);
        Check((await Probe(binding))?.ManifestInScope == Finding.Absent);
        Directory.Delete(recovery);
        Check((await Probe(binding))?.ManifestInScope == Finding.Present);
        var active = Directory.CreateDirectory(Path.Combine(installRoot, "versions", binding.Version!, "server"));
        File.WriteAllText(Path.Combine(active.FullName, "RelaxKonOS.Server.exe"), "fixture");
        Check((await Probe(binding))?.DataBlocked == Finding.Present);
        using var locked = File.Open(database, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        var guardian = Directory.CreateDirectory(Path.Combine(dataRoot, "guardian"));
        var tasksRoot = guardian.FullName;
        var workloads = Path.Combine(tasksRoot, "workloads.json");
        var scripts = Path.Combine(tasksRoot, "scripts.json");
        File.WriteAllText(workloads, "[{}]");
        File.WriteAllText(scripts, """[{"state":"running"}]""");
        Check(await Probe(binding) is { GuardianWorkloads: Finding.Present, GuardianScriptsBusy: Finding.Present });
        File.WriteAllText(scripts, "invalid");
        Check(await Probe(binding) is { GuardianWorkloads: Finding.Present, GuardianScriptsBusy: Finding.Unknown });
        File.WriteAllText(scripts, """[{"state":"interrupted"}]""");
        Check(await Probe(binding) is { GuardianWorkloads: Finding.Present, GuardianScriptsBusy: Finding.Absent });
        File.Delete(scripts);
        File.Delete(workloads);
        using var claims = File.Open(Path.Combine(guardian.FullName, "script-claims.db"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var runs = File.Open(Path.Combine(guardian.FullName, "workload-runs.db"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var watch = File.Open(Path.Combine(guardian.FullName, "workload-events.db"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var alerts = File.Open(Path.Combine(storage.FullName, "event-alerts.db"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        Check((await Probe(binding))?.Resources.Count(r => r.Resource == ResourceKind.PlatformDatabase) == 5);
        Directory.CreateDirectory(database + "-wal");
        Check((await Probe(binding))?.DataBlocked == Finding.Present);
        Directory.Delete(database + "-wal");
        using var wal = File.Open(database + "-wal", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        foreach (var relative in new[] { @"Proxy\state\inbound\proxy-server.protected.expiry.new",
            @"Proxy\config\inbound\PROXY-SERVER.HEAD.UNINSTALL", @"Proxy\state\proxy-operations.json.new",
            @"Proxy\config\backup-id.yaml" })
        {
            var path = Path.Combine(dataRoot, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                Check((await Probe(binding))?.DataBlocked == Finding.Present);
            File.Delete(path);
        }
        Check((await Probe(binding))?.DataBlocked == Finding.Absent);
        Console.WriteLine("PASS Windows preview blocks isolated inbound, pending proxy and retained configuration without reading content.");
        var receiptsPath = Path.Combine(dataRoot, @"Proxy\state\inbound\proxy-server.receipts");
        var sealPath = Path.Combine(dataRoot, @"Proxy\config\inbound\proxy-server.receipts.seal");
        using (File.Open(receiptsPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            Check((await Probe(binding))?.DataBlocked == Finding.Present);
            using (File.Open(sealPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                Check((await Probe(binding))?.DataBlocked == Finding.Absent);
        }
        File.Delete(receiptsPath);
        Check((await Probe(binding))?.DataBlocked == Finding.Present);
        File.Delete(sealPath);
        File.WriteAllText(sealPath + ".new", "pending");
        Check((await Probe(binding))?.DataBlocked == Finding.Present);
        File.Delete(sealPath + ".new");
        Check((await Probe(binding))?.DataBlocked == Finding.Absent);
        Console.WriteLine("PASS Windows PowerShell preview detects orphan and pending receipt files without opening a locked pair.");
        foreach (var basis in new[] { dataRoot, storage.FullName })
        {
            var nested = Directory.CreateDirectory(Path.Combine(basis, "databases"));
            Check((await Probe(binding))?.DataBlocked == Finding.Present);
            nested.Delete();
        }
        var webRoot = Path.Combine(dataRoot, "webserver");
        Directory.CreateDirectory(webRoot);
        Check((await Probe(binding))?.DataBlocked == Finding.Absent);
        foreach (var siteFolder in new[] { "nginx", "nginx-retained-" + Guid.NewGuid().ToString("N"), ".nginx-install" })
        {
            var instance = Directory.CreateDirectory(Path.Combine(webRoot, siteFolder));
            var site = Path.Combine(instance.FullName, "site.conf");
            using (File.Open(site, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                Check((await Probe(binding))?.DataBlocked == Finding.Present);
            File.Delete(site);
            instance.Delete();
        }
        Directory.Delete(webRoot);
        File.WriteAllText(webRoot, "unexpected");
        Check((await Probe(binding))?.DataBlocked == Finding.Present);
        File.Delete(webRoot);
        foreach (var location in new[] { @"server\application-deployments", @"server\backup-recovery",
            @"server\tunnels\frp", @"server\tunnels\recovery", @"server\runtimes\frp\frps",
            @"privileged-runtimes\frp", @"runtimes\frp", @"Proxy\config\profiles" })
        {
            var retainedRoot = Directory.CreateDirectory(Path.Combine(dataRoot, location));
            var privateFile = Path.Combine(retainedRoot.FullName, ".private");
            using (File.Open(privateFile, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                Check((await Probe(binding))?.DataBlocked == Finding.Present);
            File.Delete(privateFile);
        }
        Check((await Probe(binding))?.DataBlocked == Finding.Absent);
        foreach (var composeFolder in new[] { "compose", "docker-compose" })
        {
            var stacks = Path.Combine(dataRoot, composeFolder);
            var scratch = Directory.CreateDirectory(Path.Combine(stacks, "preview"));
            var history = Path.Combine(stacks, "stack-operations.json");
            using (File.Open(history, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                Check((await Probe(binding))?.DataBlocked == Finding.Absent);
                var draftPath = Path.Combine(scratch.FullName, ".draft");
                File.WriteAllText(draftPath, "private");
                Check((await Probe(binding))?.DataBlocked == Finding.Present);
                File.Delete(draftPath);
                var project = Directory.CreateDirectory(Path.Combine(stacks, "project"));
                Check((await Probe(binding))?.DataBlocked == Finding.Present);
                project.Delete();
            }
            File.Delete(history);
            scratch.Delete();
            if (composeFolder == "docker-compose") Directory.Delete(stacks);
        }
        var account = Directory.CreateDirectory(Path.Combine(storage.FullName, "managed-certificates", "acme"));
        Check((await Probe(binding))?.DataBlocked == Finding.Present);
        account.Delete();
        Check((await Probe(binding))?.DataBlocked == Finding.Absent);
        var inbound = Directory.CreateDirectory(Path.Combine(dataRoot, @"Proxy\state\inbound"));
        var ledger = Path.Combine(inbound.FullName, "proxy-server.protected");
        File.WriteAllText(ledger, "fixture");
        Check((await Probe(binding))?.DataBlocked == Finding.Present);
        File.Delete(ledger);
        foreach (var basis in new[] { dataRoot, storage.FullName })
        foreach (var relative in new[] { "managed-mihomo", @"Proxy\engines\mihomo", @"Proxy\state\mihomo-runtime.json" })
        {
            var item = Directory.CreateDirectory(Path.Combine(basis, relative));
            Check((await Probe(binding))?.NestedMihomo == Finding.Present);
            item.Delete();
        }
        var result = await Probe(binding);
        Check(result is { DataBlocked: Finding.Absent, NestedMihomo: Finding.Absent });
        Check(result is { CleanupProgram: Finding.Present, Payload: Finding.Present, Engine: Finding.Absent });
        Check(result!.Integrations is { Count: 7 } && result.Integrations.Any(i => i.Kind == ResourceKind.ProxyExpiry)
            && result.Integrations.Any(i => i.Kind == ResourceKind.CertificateRenewalService)
            && result.Integrations.Any(i => i.Kind == ResourceKind.SubscriptionRefreshService)
            && result.Integrations.Any(i => i.Kind == ResourceKind.TunnelWatch)
            && result.Integrations.All(i => i.Associated != Finding.Present));
        Check(result.Resources.Any(r => r.Resource == ResourceKind.PlatformDatabase));
        Check(result.WindowsConfiguration is { Source: true, Retained: true });
        Check(result.Resources.Any(r => r.Resource == ResourceKind.Certificate) &&
            result.Resources.Any(r => r.Resource == ResourceKind.Audit));
        Check(result.Roots.Single(r => r.Role == RootRole.Data).Path.Logical == dataRoot);
        Directory.CreateDirectory(Path.Combine(installRoot, @"runtime\server\appsettings.host.json"));
        File.WriteAllText(Path.Combine(storage.FullName, "database-secrets"), "not a directory");
        var ambiguous = await Probe(binding);
        Check(ambiguous?.WindowsConfiguration is { Source: null, Retained: true });
        Check(ambiguous?.UnverifiedResources?.Contains(ResourceKind.Credentials) == true);
        var proxy = Directory.CreateDirectory(Path.Combine(root, @"RelaxKonOS\Proxy"));
        var state = Path.Combine(proxy.FullName, "state");
        File.WriteAllText(state, "blocked");
        Check((await Probe(binding))?.MihomoRemnants == Finding.Unknown);
        File.Delete(state);
        Directory.CreateDirectory(Path.Combine(state, "mihomo-runtime.json"));
        Check((await Probe(binding))?.MihomoRemnants == Finding.Unknown);
        Check(await Probe(binding with { AccountRef = "other'$(fixture)" }) is null);
        Check(await Probe(binding with { InstallationId = ServerInstallationId.NewId() }) is null);
        File.WriteAllText(config, "{\"dataRoot\":\"x\",\"dataRoot\":\"y\"}");
        Check(await Probe(binding) is null);
        Console.WriteLine("PASS: Windows PowerShell stdin probe, relocated roots, locked database, Nginx, deployment, backup, tunnel and proxy storage, invalid actor, ID and duplicate locator.");
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new InvalidOperationException($"Windows preview channel assertion failed at {line}.");
    }
}
