extern alias modulehelper;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using modulehelper::RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.WebServer.Native;

// Uses the production extractor and a foreground master. Only the installed Core may trigger reload.
internal sealed class WindowsNginxFixture(WindowsManagedRuntimePolicy policy, WebServerMetadataRepository metadata,
    string instance, string executable) : IAsyncDisposable
{
    private const string Site = "renewal";
    private Process? _master;
    private bool _bound;

    internal static async Task<WindowsNginxFixture> StartAsync(WebServerMetadataRepository metadata, Guid certificate,
        (string FullChainPath, string PrivateKeyPath) paths, int port, CancellationToken ct)
    {
        var staging = Directory.GetParent(Environment.CurrentDirectory)!.FullName;
        var sid = new NTAccount("NT SERVICE", "RelaxKonOSServer").Translate(typeof(SecurityIdentifier)).Value;
        var policy = WindowsManagedRuntimePolicy.Create(null, null, [staging], [sid], null);
        var root = policy.NginxRoot;
        var components = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RelaxKonOS-Components");
        if (port is < 1024 or > 65535 || Directory.Exists(root) || Directory.Exists(components)
            || Process.GetProcessesByName("nginx").Length != 0 || File.Exists("finish-nginx"))
            throw new InvalidOperationException("Expected an unused fixture and no Nginx or detached services.");
        var pin = policy.NginxReleases.Single(x => x.Version == "1.30.6");
        var archive = Path.Combine(staging, $"nginx-{pin.Version}.zip");
        await using var locked = File.OpenRead(archive);
        if (Convert.ToHexStringLower(await SHA256.HashDataAsync(locked, ct)) != pin.Sha256)
            throw new InvalidDataException("Wrong Nginx archive.");
        var executable = Path.Combine(root, "nginx.exe");
        var instance = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(executable)))[..32];
        var fixture = new WindowsNginxFixture(policy, metadata, instance, executable);
        await fixture.RequireAsync(new(ManagedRuntime.Nginx, ManagedRuntimeAction.Install, Version: pin.Version, ArchivePath: archive));
        try
        {
            var entry = Path.Combine(root, "conf", "nginx.conf");
            var file = Path.Combine(root, "conf", "conf.d", "relaxkonos.d", Site + ".conf");
            RequireReader(executable, sid, FileSystemRights.ReadAndExecute);
            RequireReader(entry, sid, FileSystemRights.Read);
            RequireReader(Path.Combine(root, "conf", "mime.types"), sid, FileSystemRights.Read);
            var site = $$"""
                server {
                    listen 127.0.0.1:{{port}} ssl;
                    server_name renewal.mb05.test;
                    ssl_certificate {{paths.FullChainPath.Replace('\\', '/')}};
                    ssl_certificate_key {{paths.PrivateKeyPath.Replace('\\', '/')}};
                    location = /healthz { return 200 'ok'; }
                }
                """;
            await fixture.WriteConfigurationAsync(entry, "events {}\nhttp {\n    include conf.d/relaxkonos.d/*.conf;\n}\n", sid);
            await fixture.WriteConfigurationAsync(file, site, sid);
            await fixture.RequireAsync(new(ManagedRuntime.Nginx, ManagedRuntimeAction.Test));
            var stamp = await new NginxCertificateEvidence(executable, entry).CaptureAsync(file, site, ct)
                ?? throw new InvalidDataException("Nginx site write failed.");
            await metadata.SetBindingAsync(instance, Site, new(instance, Site, certificate, stamp), ct);
            fixture._bound = true;
            fixture._master = fixture.Launch();
            var pidFile = Path.Combine(root, "logs", "nginx.pid");
            for (var i = 0; i < 80 && !fixture._master.HasExited; i++)
            {
                if (File.Exists(pidFile) && (await File.ReadAllTextAsync(pidFile, ct)).Trim() == fixture._master.Id.ToString())
                    return fixture;
                await Task.Delay(100, ct);
            }
            throw new InvalidOperationException("Nginx did not publish its PID.");
        }
        catch
        {
            await fixture.DisposeAsync();
            throw;
        }
    }

    private static void RequireReader(string file, string sid, FileSystemRights expected)
    {
        var acl = new FileInfo(file).GetAccessControl();
        var grants = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Where(rule => rule.AccessControlType == AccessControlType.Allow && rule.IdentityReference.Value == sid);
        var rights = grants.Aggregate((FileSystemRights)0, (mask, rule) => mask | rule.FileSystemRights);
        if (!acl.AreAccessRulesProtected || (rights & ~FileSystemRights.Synchronize) != expected)
            throw new InvalidOperationException("Unexpected Server grant for " + Path.GetFileName(file));
    }

    private async Task WriteConfigurationAsync(string file, string text, string sid)
    {
        var result = await WindowsManagedRuntimeHost.FileAsync(new(PrivilegedOperationKind.NginxWriteManagedFile,
            Path: file, ContentBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes(text))), policy);
        if (!result.Success) throw new InvalidOperationException($"Nginx write failed ({result.ProblemCode}).");
        RequireReader(file, sid, FileSystemRights.Read);
    }

    private Process Launch(params string[] args)
    {
        var info = new ProcessStartInfo(executable) { WorkingDirectory = policy.NginxRoot, UseShellExecute = false,
            CreateNoWindow = true, ArgumentList = { "-p", policy.NginxRoot.Replace('\\', '/') + "/", "-c", "conf/nginx.conf" } };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new InvalidOperationException();
    }

    private async Task RequireAsync(ManagedRuntimeRequest request)
    {
        var result = await WindowsManagedRuntimeHost.ExecuteAsync(request, policy);
        if (!result.Success) throw new InvalidOperationException($"Nginx {request.Action} failed ({result.ProblemCode}).");
    }

    public async ValueTask DisposeAsync()
    {
        using var master = _master;
        if (master is { HasExited: false })
        {
            var pid = Path.Combine(policy.NginxRoot, "logs", "nginx.pid");
            if (File.ReadAllText(pid).Trim() != master.Id.ToString()) throw new InvalidOperationException("Master changed.");
            using var quit = Launch("-s", "quit");
            if (!quit.WaitForExit(8000) || quit.ExitCode != 0 || !master.WaitForExit(10000))
                throw new InvalidOperationException("Nginx did not stop.");
        }
        if (_bound) await metadata.SetBindingAsync(instance, Site, null, CancellationToken.None);
        await RequireAsync(new(ManagedRuntime.Nginx, ManagedRuntimeAction.Uninstall));
    }
}
