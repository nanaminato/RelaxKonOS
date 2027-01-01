internal static class WebServerChecks
{
internal static void VerifyStaticSiteRootValidation()
{
    bool Accepts(string? path, bool requireAccessibleDirectory) =>
        RelaxKonOS.Server.WebServer.Native.NginxFieldValidation.TryNormalizeRootPath(path, out _, requireAccessibleDirectory);
    var unavailable = Path.Combine(Path.GetTempPath(), "relaxkon-unavailable-" + Guid.NewGuid().ToString("N"));
    TestAssert.Assert(Accepts(unavailable, false), "Directory visibility must be deferred until the privileged grant.");
    TestAssert.Assert(!Accepts(unavailable, true), "A missing directory without an ACL grant must be rejected.");
    TestAssert.Assert(Accepts(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), true), "An accessible directory was rejected.");
    TestAssert.Assert(Accepts(null, false), "Proxy-only sites must not require a static root.");
    foreach (var invalid in new[] { "relative/site", unavailable + ";injected", unavailable + "\nchild", unavailable + "/bad$name" })
    {
        TestAssert.Assert(!Accepts(invalid, false), "ACL grants must not bypass static-root syntax validation.");
    }
}
[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
private static extern bool CreateHardLinkW(string link, string existing, nint security);
[System.Runtime.InteropServices.DllImport("libc", EntryPoint = "link")]
private static extern int Link(string existing, string link);

internal static void VerifyUninstallCapabilities()
{
    var fixture = Directory.CreateTempSubdirectory("nginx-cleanup-");
    try
    {
        var external = Path.Combine(fixture.FullName, "external.conf");
        File.WriteAllText(external, "server { listen 8080; }");
        var marker = Path.Combine(fixture.FullName, NginxManagedPaths.MarkerName);
        File.WriteAllText(marker, "replaced");
        TestAssert.Assert(NginxPackageMarker.Acquire(fixture.FullName) == null && File.ReadAllText(marker) == "replaced",
            "Package cleanup removed a replaced marker.");
        File.WriteAllText(marker, NginxManagedPaths.MarkerContent);
        var alias = marker + ".alias";
        TestAssert.Assert(OperatingSystem.IsWindows() ? CreateHardLinkW(alias, marker, 0) : Link(marker, alias) == 0,
            "Could not prepare a linked package marker.");
        TestAssert.Assert(NginxPackageMarker.Acquire(fixture.FullName) == null &&
            !NginxManagedPaths.MarkerAbsent(marker), "A hard link cannot authorize package cleanup.");
        File.Delete(alias);
        using (var previous = NginxPackageMarker.Acquire(fixture.FullName) ?? throw new IOException())
        {
            File.Move(marker, alias);
            File.WriteAllText(marker, NginxManagedPaths.MarkerContent);
            TestAssert.Assert(!previous.Matches() && !previous.Release() && File.Exists(marker),
                "A same-byte replacement cannot complete the original package operation.");
        }
        File.Delete(alias);
        if (OperatingSystem.IsLinux())
        {
            using var previous = NginxPackageMarker.Acquire(fixture.FullName) ?? throw new IOException();
            File.Delete(marker);
            File.WriteAllText(marker, NginxManagedPaths.MarkerContent);
            TestAssert.Assert(!previous.Release() && File.Exists(marker), "The original inode must stay pinned.");
            File.Delete(marker);
            using (var installed = NginxPackageMarker.Create(fixture.FullName))
            {
                try
                {
                    using var duplicate = NginxPackageMarker.Create(fixture.FullName);
                    throw new InvalidOperationException("An install replaced an existing marker.");
                }
                catch (IOException) { }
                TestAssert.Assert(installed.Release(), "Cannot release a newly installed marker.");
            }
            File.CreateSymbolicLink(marker, alias);
            TestAssert.Assert(!NginxManagedPaths.MarkerAbsent(marker) && NginxPackageMarker.Acquire(fixture.FullName) == null,
                "A dangling symlink is not an absent marker.");
            File.Delete(marker);
            File.WriteAllText(marker, NginxManagedPaths.MarkerContent);
            Console.WriteLine("PASS Linux pinned marker creation refuses overwrites, inode reuse and dangling links.");
        }
        using var current = NginxPackageMarker.Acquire(fixture.FullName) ?? throw new IOException();
        TestAssert.Assert(current.Release() && !current.Release() && NginxManagedPaths.MarkerAbsent(marker) &&
            File.ReadAllText(external) == "server { listen 8080; }", "Package removal must preserve business files.");
        Console.WriteLine("PASS Nginx package cleanup refuses hard links and identical replacements and preserves external files.");
        TestAssert.Assert(NginxWebServerManager.CheckIntegratedCleanup(fixture.FullName) is null,
            "External configuration alone is outside the integration cleanup boundary.");
        var anchor = Path.Combine(fixture.FullName, "relaxkonos.conf");
        File.WriteAllText(anchor, "# generated\ninclude relaxkonos.d/*.conf;");
        TestAssert.Assert(NginxWebServerManager.CheckIntegratedCleanup(fixture.FullName) == "webserver.configuration_changed"
            && File.Exists(anchor), "An anchor is not a deletion receipt.");
        File.Delete(anchor);
        var sites = fixture.CreateSubdirectory("relaxkonos.d");
        var metadata = Path.Combine(sites.FullName, "sites.json");
        var declaration = Path.Combine(sites.FullName, "one.conf");
        File.WriteAllText(metadata, "[]");
        File.WriteAllText(declaration, "server {}");
        TestAssert.Assert(NginxWebServerManager.CheckIntegratedCleanup(fixture.FullName) == "webserver.configuration_changed"
            && File.ReadAllText(metadata) == "[]" && File.ReadAllText(declaration) == "server {}"
            && File.ReadAllText(external) == "server { listen 8080; }",
            "Orphaned snippets and apparently empty metadata cannot authorize cleanup.");
    }
    finally { fixture.Delete(true); }

    TestAssert.Assert(NginxWebServerManager.CanUninstallInstallation(true, false, false, "nginx.exe", null), "Managed installation must support uninstall.");
    TestAssert.Assert(NginxWebServerManager.CanUninstallInstallation(false, true, true, "/usr/sbin/nginx", "/etc/nginx/nginx.conf"), "Integrated APT installation must support uninstall.");
    TestAssert.Assert(!NginxWebServerManager.CanUninstallInstallation(false, true, false, "/usr/sbin/nginx", "/etc/nginx/nginx.conf"), "Unintegrated host installation must not support uninstall.");
    TestAssert.Assert(!NginxWebServerManager.CanUninstallInstallation(false, false, true, "/usr/sbin/nginx", "/etc/nginx/nginx.conf"), "APT must be available for system-package uninstall.");
    TestAssert.Assert(!NginxWebServerManager.CanUninstallInstallation(false, true, true, "/opt/nginx", "/etc/nginx/nginx.conf"), "External executable must not enable package uninstall.");
    TestAssert.Assert(!NginxWebServerManager.CanUninstallInstallation(false, true, true, "/usr/sbin/nginx", "/opt/nginx.conf"), "External configuration must not enable package uninstall.");
}
internal static void VerifySiteConcurrency()
{
    var timestamp = DateTimeOffset.Parse("2026-09-30T00:00:00.1234567Z");
    var site = new WebServerSiteDto("one", "nginx", "one", [new("one.example.test", 80)], null,
        false, [new("/", "http://127.0.0.1:8080")], null, false, false, false, timestamp);
    WebServerSiteConcurrency.RequireCurrent(null, null);
    WebServerSiteConcurrency.RequireCurrent(site, timestamp);
    static void Conflict(WebServerSiteDto? existing, DateTimeOffset? expected, string code)
    {
        try { WebServerSiteConcurrency.RequireCurrent(existing, expected); throw new InvalidOperationException("Stale site mutation was accepted."); }
        catch (NginxWebServerManager.WebServerSiteConflictException error) { TestAssert.Assert(error.ProblemCode == code, "Wrong site conflict code."); }
    }
    Conflict(site, null, "webserver.site_already_exists");
    Conflict(null, timestamp, "webserver.site_changed");
    Conflict(site, timestamp.AddTicks(-1), "webserver.site_changed");
    Conflict(site, default(DateTimeOffset), "webserver.site_changed");
    // Two editors saw the same version. Only the first update can use it, including sub-millisecond changes.
    Conflict(site with { UpdatedAt = timestamp.AddTicks(1) }, timestamp, "webserver.site_changed");
    var request = new UpsertWebServerSiteRequest(site.Id, site.Name, site.Bindings, Routes: site.Routes, ExpectedUpdatedAt: timestamp);
    var wire = System.Text.Json.JsonSerializer.Serialize(request, RelaxKonOsJsonOptions.Default);
    var roundTrip = System.Text.Json.JsonSerializer.Deserialize<UpsertWebServerSiteRequest>(wire, RelaxKonOsJsonOptions.Default)!;
    TestAssert.Assert(roundTrip.ExpectedUpdatedAt == timestamp, "Site version lost its timestamp precision.");
    try { System.Text.Json.JsonSerializer.Deserialize<DeleteWebServerSiteRequest>("{}", RelaxKonOsJsonOptions.Default); throw new InvalidOperationException("Missing delete version was accepted."); }
    catch (System.Text.Json.JsonException) { }
    try { System.Text.Json.JsonSerializer.Deserialize<UpsertWebServerSiteRequest>(wire.TrimEnd('}') + ",\"legacyVersion\":1}", RelaxKonOsJsonOptions.Default); throw new InvalidOperationException("Unknown site request field was accepted."); }
    catch (System.Text.Json.JsonException) { }
}
internal static async Task VerifyCurrentNginxAsync(string root)
{
    var databasePath = Path.Combine(root, "current-nginx.db");
    await HostGlobalMigrationRunner.MigrateAsync($"Data Source={databasePath}", CancellationToken.None);
    await HostGlobalMigrationRunner.MigrateAsync($"Data Source={databasePath}", CancellationToken.None);
    var environment = new TestHostEnvironment(root);
    var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Storage:Provider"] = "sqlite",
        ["Storage:DatabasePath"] = databasePath
    }).Build();
    var selection = new WebServerMetadataRepository(environment, configuration);
    TestAssert.Assert(await selection.ReadCurrentNginxAsync(CancellationToken.None) is null, "A fresh host has no explicit Nginx selection.");
    await selection.SelectCurrentNginxAsync("chosen", CancellationToken.None);
    var reopened = new WebServerMetadataRepository(environment, configuration);
    TestAssert.Assert(await reopened.ReadCurrentNginxAsync(CancellationToken.None) == "chosen", "Nginx selection must survive reopening host storage.");
    await reopened.SelectCurrentNginxAsync("replacement", CancellationToken.None);
    TestAssert.Assert(await selection.ReadCurrentNginxAsync(CancellationToken.None) == "replacement", "Nginx selection must be host-wide and replaceable.");
    var first = new WebServerDto("first", "nginx", WebServerType.Nginx, WebServerManagementMode.Integrated, "/usr/sbin/nginx", "/etc/nginx/nginx.conf", "1.26", DateTimeOffset.UtcNow, new(true, true, true));
    var second = first with { Id = "second" };
    TestAssert.Assert(WebServerMetadataRepository.ResolveCurrentNginx(null, []).ServerId is null, "Missing Nginx must remain unavailable.");
    TestAssert.Assert(WebServerMetadataRepository.ResolveCurrentNginx(null, [first]).ServerId == first.Id, "A sole Nginx should be selected automatically.");
    TestAssert.Assert(WebServerMetadataRepository.ResolveCurrentNginx(null, [first, second]).ServerId is null, "Multiple Nginx instances require a selection.");
    TestAssert.Assert(WebServerMetadataRepository.ResolveCurrentNginx(second.Id, [first, second]).ServerId == second.Id, "Explicit host selection must win.");
    TestAssert.Assert(WebServerMetadataRepository.ResolveCurrentNginx("removed", [first]).ServerId is null, "A stale selection must never fall back to another Nginx.");
    var cert = Guid.NewGuid();
    var binding = new NginxCertificateBinding("instance", "site", cert, new string('a', 64));
    TestAssert.Assert((await selection.BindingsAsync(cert, default)).Count == 0, "Selection does not grant TLS deployment.");
    await selection.SetBindingAsync("instance", "site", binding, default);
    await selection.SetBindingAsync("instance", "site", binding, default);
    TestAssert.Assert((await reopened.BindingsAsync(cert, default)).Single() == binding, "TLS deployment survives reopening without duplicates.");
    var rotated = binding with { CertificateId = Guid.NewGuid() };
    await reopened.SetBindingAsync("instance", "site", rotated, default);
    TestAssert.Assert((await selection.BindingsAsync(cert, default)).Count == 0
        && (await selection.BindingsAsync(rotated.CertificateId, default)).Single() == rotated,
        "Rebinding a site retires the prior certificate.");
    await reopened.SetBindingAsync("instance", "site", null, default);
    TestAssert.Assert((await selection.BindingsAsync(rotated.CertificateId, default)).Count == 0, "Retired sites lose renewal authority.");
    Console.WriteLine("Current Nginx selection and certificate deployment checks passed.");
}
internal static async Task VerifyDeploymentAndNginxSnapshotsAsync(string root)
{
    await VerifyCurrentNginxAsync(root);
    foreach (var (response, expected) in new (PrivilegedOperationResult, bool?)[]
    {
        (new(true, NginxRunning: true), true), (new(true, NginxRunning: false), false),
        (new(true), null), (new(false, NginxRunning: true), null), (new(false, NginxRunning: false), null)
    })
    {
        var helper = new PrivilegedNginxOperations(new RetirementTransport((request, _) =>
        {
            TestAssert.Assert(request.Operation == PrivilegedOperationKind.ManagedRuntime &&
                request.ManagedRuntime == new ManagedRuntimeRequest(ManagedRuntime.Nginx, ManagedRuntimeAction.Status),
                "Windows Nginx status requires the closed Helper status request.");
            return Task.FromResult(response);
        }));
        TestAssert.Assert(NginxWebServerManager.PackageRunning(response) == expected,
            "A missing package status cannot authorize a stopped publication.");
        TestAssert.Assert(await NginxWebServerManager.WindowsRunningAsync(helper, default) == expected,
            "Missing or rejected Helper evidence must remain unknown.");
    }
    Console.WriteLine("PASS missing or rejected Nginx runtime evidence never reports stopped");
    var databasePath = Path.Combine(root, "deployment-and-snapshots.db");
    await HostGlobalMigrationRunner.MigrateAsync($"Data Source={databasePath}", CancellationToken.None);
    var environment = new TestHostEnvironment(root);
    var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Storage:Provider"] = "sqlite",
        ["Storage:DatabasePath"] = databasePath
    }).Build();
    var certificateId = Guid.NewGuid();
    var certificate = new StoredCertificate(certificateId, "a".PadLeft(32, 'a'), "one.example.test", ["one.example.test"],
        CertificateChallengeType.WebRootHttp01, CertificateKeyAlgorithm.EcdsaP256, null, null, null, DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow.AddDays(7), CertificateStatus.Active, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "ops@example.test", null, null, null, null);
    var deployments = new CertificateDeploymentRepository(environment, configuration);
    await deployments.RecordKestrelAsync(certificate, false, "certificate.kestrel_activation_failed", CancellationToken.None);
    TestAssert.Assert((await deployments.ListKestrelAsync(CancellationToken.None)).Count == 0, "A failed Kestrel deployment became restartable.");
    await deployments.RecordKestrelAsync(certificate, true, null, CancellationToken.None);
    TestAssert.Assert((await deployments.ListKestrelAsync(CancellationToken.None)).Single().CurrentVersion == certificate.Version, "A successful Kestrel deployment was not persisted.");
    await deployments.RecordKestrelAsync(certificate, true, null, CancellationToken.None, makeDefault: true);
    var otherCertificate = certificate with { Id = Guid.NewGuid(), PrimaryDomain = "two.example.test", Domains = ["two.example.test"] };
    await deployments.RecordKestrelAsync(otherCertificate, true, null, CancellationToken.None, makeDefault: true);
    await deployments.RecordKestrelAsync(certificate with { Version = new string('b', 32) }, true, null, CancellationToken.None);
    var renewedDefault = otherCertificate with { Version = new string('c', 32) };
    await deployments.RecordKestrelAsync(renewedDefault, true, null, default);
    await deployments.RecordKestrelAsync(otherCertificate, false, "certificate.kestrel_activation_failed", default);
    await using (var check = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={databasePath}"))
    {
        await check.OpenAsync();
        await using var query = check.CreateCommand();
        query.CommandText = """
            SELECT COUNT(*) FROM certificate_deployment_records
            WHERE certificate_id=$id AND target_type IN ('kestrel','kestrel-default')
              AND current_version=$version AND last_successful_version=$version
            """;
        query.Parameters.AddWithValue("$id", renewedDefault.Id.ToString("D"));
        query.Parameters.AddWithValue("$version", renewedDefault.Version);
        TestAssert.Assert(await query.ExecuteScalarAsync() is 2L,
            "Default selection did not retain the last successful renewal version.");
    }
    var restoredBindings = await deployments.ListKestrelAsync(CancellationToken.None);
    TestAssert.Assert(restoredBindings.Single(binding => binding.IsDefault).CertificateId == otherCertificate.Id,
        "Renewing another SNI certificate changed the persisted server default.");
    await deployments.RecordKestrelAsync(certificate, false, "certificate.kestrel_activation_failed", CancellationToken.None, makeDefault: true);
    TestAssert.Assert((await deployments.ListKestrelAsync(CancellationToken.None)).Single(binding => binding.IsDefault).CertificateId == otherCertificate.Id,
        "A failed replacement changed the persisted server default.");
    await deployments.RemoveKestrelAsync(otherCertificate.Id, CancellationToken.None);
    TestAssert.Assert(!(await deployments.ListKestrelAsync(CancellationToken.None)).Any(binding => binding.IsDefault), "Removing the selected certificate retained its default marker.");

    var configPath = Path.Combine(root, "nginx.conf");
    Directory.CreateDirectory(Path.Combine(root, "conf.d"));
    await File.WriteAllTextAsync(configPath, "events {}\nhttp {\n  include conf.d/*.conf;\n}\n");
    var instance = new WebServerDto("nginx-test", "nginx", WebServerType.Nginx, WebServerManagementMode.Integrated, "/usr/sbin/nginx", configPath,
        "test", DateTimeOffset.UtcNow, new WebServerCapabilities(true, true, true));
    var webServers = new WebServerMetadataRepository(environment, configuration);
    await webServers.UpsertInstanceAsync(instance, CancellationToken.None);
    var snapshot = await webServers.CreateSnapshotAsync(instance, CancellationToken.None) ?? throw new InvalidOperationException("Nginx snapshot was not created.");
    TestAssert.Assert(await webServers.IsSnapshotCurrentAsync(configPath, snapshot, CancellationToken.None), "Fresh Nginx snapshot was incorrectly stale.");
    await File.AppendAllTextAsync(configPath, "# external change\n");
    TestAssert.Assert(!await webServers.IsSnapshotCurrentAsync(configPath, snapshot, CancellationToken.None), "Nginx external modification was not detected.");

    var resolver = typeof(NginxWebServerManager).GetMethod("FindOwnedIncludeDirectory", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Nginx include resolver was not found.");
    var resolved = (string?)resolver.Invoke(null, [configPath]);
    TestAssert.Assert(string.Equals(resolved, Path.Combine(root, "conf.d"), StringComparison.Ordinal), "Nginx http-context include was not found.");
    var outsideHttp = Path.Combine(root, "outside-http.conf");
    await File.WriteAllTextAsync(outsideHttp, "include conf.d/*.conf;\nevents {}\nhttp {}\n");
    TestAssert.Assert(resolver.Invoke(null, [outsideHttp]) is null, "Nginx include outside http context was accepted.");

    var managedRoot = Path.Combine(root, "managed-nginx");
    var resolveManagedExecutable = typeof(NginxWebServerManager).GetMethod("ResolveManagedExecutablePath", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Managed Nginx executable resolver was not found.");
    var managedExecutable = (string)resolveManagedExecutable.Invoke(null, [managedRoot, true])!;
    if (OperatingSystem.IsLinux())
        TestAssert.Assert(managedExecutable == "/usr/sbin/nginx", "Built-in Linux installation must use the package executable instead of creating a second copy.");

    var shouldSkipManaged = typeof(NginxWebServerManager).GetMethod("ShouldSkipManagedExecutable", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Nginx managed executable de-duplication check was not found.");
    TestAssert.Assert(!(bool)shouldSkipManaged.Invoke(null, [false, "/usr/sbin/nginx", "/usr/sbin/nginx"])!,
        "An unmanaged system Nginx was incorrectly hidden from integration candidates.");
    TestAssert.Assert((bool)shouldSkipManaged.Invoke(null, [true, "/usr/sbin/nginx", "/usr/sbin/nginx"])!,
        "A managed Nginx executable was not de-duplicated from discovery.");

    var resolveManagedConfiguration = typeof(NginxWebServerManager).GetMethod("ResolveManagedConfigurationPath", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Managed Nginx configuration resolver was not found.");
    var managedConfigurationPath = (string)resolveManagedConfiguration.Invoke(null, [managedRoot, true])!;
    if (OperatingSystem.IsLinux())
        TestAssert.Assert(managedConfigurationPath == "/etc/nginx/nginx.conf", "Built-in Linux installation must use the package configuration managed by nginx.service.");

    if (OperatingSystem.IsLinux())
    {
        var isPosixProcessAlive = typeof(NginxWebServerManager).GetMethod("IsPosixProcessAlive", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Linux process liveness checker was not found.");
        TestAssert.Assert((bool)isPosixProcessAlive.Invoke(null, [Environment.ProcessId])!, "The current Linux process was not recognized as alive.");
        TestAssert.Assert(!(bool)isPosixProcessAlive.Invoke(null, [int.MaxValue])!, "A non-existent Linux process was reported as alive.");
    }

    static bool ValidName(string value) => RelaxKonOS.Server.WebServer.Native.NginxFieldValidation.IsValidServerName(value);
    TestAssert.Assert(ValidName("192.0.2.10"), "IPv4 addresses were rejected as Nginx server names.");
    TestAssert.Assert(ValidName("2001:db8::10"), "IPv6 addresses were rejected as Nginx server names.");
    TestAssert.Assert(ValidName("localhost"), "The explicit localhost development binding was rejected.");
    TestAssert.Assert(!ValidName("internal-service"), "An arbitrary single-label host name was accepted.");
    TestAssert.Assert(!ValidName("example.com; return 200"), "Unsafe Nginx server name was accepted.");

    var isNginxProcessName = typeof(NginxWebServerManager).GetMethod("IsNginxProcessName", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Nginx process-name matcher was not found.");
    TestAssert.Assert((bool)isNginxProcessName.Invoke(null, ["nginx"])!, "The normal Nginx process name was rejected.");
    TestAssert.Assert((bool)isNginxProcessName.Invoke(null, ["nginx: master process /usr/sbin/nginx"])!, "The Linux Nginx master-process name was rejected.");
    TestAssert.Assert((bool)isNginxProcessName.Invoke(null, ["nginx: worker process"])!, "The Linux Nginx worker-process name was rejected.");
    TestAssert.Assert(!(bool)isNginxProcessName.Invoke(null, ["nginx-helper"])!, "An unrelated process name was accepted as Nginx.");

    var multiPortSite = new WebServerSiteDto("multi-port", "nginx-test", "multi-port",
        [new WebServerSiteBindingDto("app.example.test", 5000), new WebServerSiteBindingDto("admin.example.test", 6000)],
        "/srv/relaxkonos-sites/multi-port", true, [new WebServerProxyRouteDto("/api/", "http://127.0.0.1:5090")], null, false, false, false, DateTimeOffset.UtcNow);
    TestAssert.Assert(multiPortSite.DomainsDisplay == "app.example.test:5000, admin.example.test:6000", "Multi-port bindings were not formatted for the site table.");
    var renderSite = typeof(NginxWebServerManager).GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
        .Single(method => method.Name == "RenderSiteConfiguration" && method.GetParameters().Length == 2);
    var rendered = (string)renderSite.Invoke(null, [multiPortSite, null])!;
    TestAssert.Assert(rendered.Split("server {", StringSplitOptions.None).Length == 2 && rendered.Contains("listen 5000;") && rendered.Contains("listen 6000;")
        && rendered.Contains("server_name app.example.test admin.example.test;"), "A multi-port site was not rendered as one Nginx server with all listeners and names.");
    var proxySite = multiPortSite with { Id = "proxy-site", RootPath = null, Routes = [new WebServerProxyRouteDto("/", "http://127.0.0.1:5090")] };
    var renderedProxy = (string)renderSite.Invoke(null, [proxySite, null])!;
    TestAssert.Assert(renderedProxy.Contains("proxy_http_version 1.1;")
        && renderedProxy.Contains("proxy_set_header Upgrade $http_upgrade;")
        && renderedProxy.Contains("proxy_set_header Connection \"upgrade\";"), "A reverse-proxy site did not preserve WebSocket upgrades for SignalR.");
    var integratedSite = multiPortSite with
    {
        Id = "relaxkon",
        Bindings = [new WebServerSiteBindingDto("relaxkon.com", 80), new WebServerSiteBindingDto("www.relaxkon.com", 80), new WebServerSiteBindingDto("downloads.relaxkon.com", 80)],
        RootPath = "/srv/relaxkon/frontend/browser",
        SpaFallback = true,
        Routes = [
            new WebServerProxyRouteDto("/api/", "http://127.0.0.1:5062"),
            new WebServerProxyRouteDto("/relaxkonos/", "http://127.0.0.1:5062", true),
            new WebServerProxyRouteDto("/apt/", "http://127.0.0.1:5062", true),
        ],
        HttpsEnabled = true,
        RedirectHttpToHttps = true,
        Ipv6Enabled = true,
    };
    (string FullChainPath, string PrivateKeyPath)? integrationCertificate = ("/etc/letsencrypt/live/relaxkon.com/fullchain.pem", "/etc/letsencrypt/live/relaxkon.com/privkey.pem");
    var renderedIntegrated = (string)renderSite.Invoke(null, [integratedSite, integrationCertificate])!;
    var expectedSiteRoot = Path.GetFullPath("/srv/relaxkon/frontend/browser").Replace('\\', '/');
    TestAssert.Assert(renderedIntegrated.Contains("return 301 https://$host$request_uri;")
        && renderedIntegrated.Contains("listen [::]:80;")
        && renderedIntegrated.Contains("listen 443 ssl http2;")
        && renderedIntegrated.Contains("listen [::]:443 ssl http2;")
        && renderedIntegrated.Contains("root " + expectedSiteRoot + ";", StringComparison.Ordinal)
        && renderedIntegrated.Contains("try_files $uri $uri/ /index.html;")
        && renderedIntegrated.Contains("location ^~ /api/")
        && renderedIntegrated.Contains("location ^~ /relaxkonos/")
        && renderedIntegrated.Contains("proxy_request_buffering off;")
        && renderedIntegrated.Contains("proxy_buffering off;"), "A combined static-and-proxy site did not render its HTTPS, SPA, routing, and download settings.");
    var configurationTestProblem = typeof(NginxWebServerManager).GetMethod("ConfigurationTestProblem", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Nginx configuration-test problem classifier was not found.");
    TestAssert.Assert((string)configurationTestProblem.Invoke(null, ["[emerg] host not found in upstream \"locahost\""])! == "webserver.site_upstream_unresolvable",
        "An unresolvable reverse-proxy upstream was not given a specific error.");
    TestAssert.Assert((string)configurationTestProblem.Invoke(null, ["[emerg] unexpected \"}\""])! == "webserver.site_config_test_failed",
        "An unrelated Nginx configuration error was misclassified as an upstream-resolution error.");
    var renderWithAcme = typeof(NginxWebServerManager).GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
        .Single(method => method.Name == "RenderSiteConfiguration" && method.GetParameters().Length == 3);
    var renderedWithAcme = (string)renderWithAcme.Invoke(null, [proxySite, null, "/var/lib/relaxkonos/acme-challenge"])!;
    var expectedAcmeRoot = Path.GetFullPath("/var/lib/relaxkonos/acme-challenge").Replace('\\', '/');
    TestAssert.Assert(renderedWithAcme.Contains("location ^~ /.well-known/acme-challenge/")
        && renderedWithAcme.Contains("alias " + expectedAcmeRoot + "/;", StringComparison.Ordinal)
        && renderedWithAcme.Contains("location ^~ / {"), "ACME HTTP-01 routing was not rendered ahead of the site location.");

    var findRoutingConflict = typeof(NginxWebServerManager).GetMethod("FindRoutingConflict", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Nginx site conflict detector was not found.");
    var existingSite = new WebServerSiteDto("existing", "nginx-test", "existing",
        [new WebServerSiteBindingDto("app.example.test", 5000)], "/srv/relaxkonos-sites/existing", false, [], null, false, false, false, DateTimeOffset.UtcNow);
    var conflictingSite = new WebServerSiteDto("new-site", "nginx-test", "new-site",
        [new WebServerSiteBindingDto("app.example.test", 5000)], "/srv/relaxkonos-sites/new-site", false, [], null, false, false, false, DateTimeOffset.UtcNow);
    TestAssert.Assert(findRoutingConflict.Invoke(null, [new[] { existingSite }, conflictingSite]) is not null, "Duplicate domain and port bindings were not rejected.");
    var tlsSite = existingSite with { Id = "tls-site", HttpsEnabled = true };
    var port443Site = conflictingSite with { Id = "port-443-site", Bindings = [new WebServerSiteBindingDto("app.example.test", 443)] };
    TestAssert.Assert(findRoutingConflict.Invoke(null, [new[] { tlsSite }, port443Site]) is not null, "The implicit HTTPS listener was not checked for conflicts.");
    var crossProductSite = conflictingSite with { Id = "cross-product-site", Bindings = [new WebServerSiteBindingDto("other.example.test", 5000), new WebServerSiteBindingDto("app.example.test", 6000)] };
    TestAssert.Assert(findRoutingConflict.Invoke(null, [new[] { existingSite }, crossProductSite]) is not null, "All site names were not checked against every configured listener.");
}

internal static async Task VerifyOperationIdempotencyAsync(string root)
{
    var environment = new TestHostEnvironment(root);
    var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Provider"] = "memory" }).Build();
    var options = new CertificateOptions { StorageRoot = Path.Combine(root, "operation-certificates") };
    var certificates = new FileCertificateStore(environment, options, new CertificateMetadataRepository(environment, configuration));
    var retries = new CertificateRenewalAttemptRepository(environment, configuration, options);
    var journal = new HostOperationJournal(environment, configuration);
    var certificateOperations = new CertificateOperationStore(environment, journal, certificates, retries, NullLogger<CertificateOperationStore>.Instance, new TestResidentBackgroundLeases());
    await certificateOperations.StartAsync(CancellationToken.None);
    var certificateId = Guid.NewGuid();
    var first = await certificateOperations.StartAsync("same-key", certificateId, "issue", "test", _ => Task.FromResult(""), CancellationToken.None, CancellationToken.None);
    var duplicate = await certificateOperations.StartAsync("same-key", certificateId, "issue", "test", _ => Task.FromResult("certificate.should_not_run"), CancellationToken.None, CancellationToken.None);
    TestAssert.Assert(first.OperationId == duplicate.OperationId, "Certificate idempotency key created duplicate work.");
    TestAssert.Assert((await TestOperations.WaitForCertificateOperationAsync(certificateOperations, first.OperationId)).State == CertificateOperationState.Succeeded, "Certificate operation did not complete.");

    var webOperations = new WebServerOperationStore(environment, journal, Microsoft.Extensions.Logging.Abstractions.NullLogger<WebServerOperationStore>.Instance, new TestResidentBackgroundLeases());
    await webOperations.StartAsync(default);
    var webFirst = await webOperations.StartAsync("same-key", "nginx-test", "reload", new("test", static () => Task.FromResult(true)), _ => Task.FromResult(WebServerOperationResult.Success), CancellationToken.None);
    var webDuplicate = await webOperations.StartAsync("same-key", "nginx-test", "reload", new("test", static () => Task.FromResult(true)), _ => Task.FromResult(new WebServerOperationResult("webserver.should_not_run")), CancellationToken.None);
    TestAssert.Assert(webFirst.OperationId == webDuplicate.OperationId, "WebServer idempotency key created duplicate work.");
    TestAssert.Assert((await webOperations.FindRequestAsync("same-key", "nginx-test", "reload", "test", CancellationToken.None))?.OperationId == webFirst.OperationId,
        "Original web-server request could not be recovered without rediscovery.");
    TestAssert.Assert(await webOperations.FindRequestAsync("same-key", "nginx-test", "reload", "another-user", CancellationToken.None) is null,
        "Web-server request recovery exposed another actor's operation.");
    var conflictingActor = await webOperations.StartAsync("same-key", "nginx-test", "reload", new("another-user", static () => Task.FromResult(true)),
        _ => throw new InvalidOperationException("A conflicting actor ran the operation."), default);
    TestAssert.Assert(conflictingActor.OperationId == Guid.Empty && conflictingActor.ProblemCode == "webserver.idempotency_conflict",
        "The atomic admission check must also refuse another actor's receipt.");
    TestAssert.Assert(await webOperations.FindRequestAsync("different-key", "nginx-test", "reload", "test", CancellationToken.None) is null,
        "Web-server request recovery matched a different key.");
    TestAssert.Assert((await TestOperations.WaitForWebOperationAsync(webOperations, webFirst.OperationId)).State == WebServerOperationState.Succeeded, "WebServer operation did not complete.");
}

internal static async Task VerifyOperationCancellationDrainAsync(string root)
{
    Directory.CreateDirectory(root);
    var environment = new TestHostEnvironment(root);
    var configuration = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Provider"] = "memory" }).Build();
    var leases = new TestResidentBackgroundLeases();
    using var store = new WebServerOperationStore(environment, new HostOperationJournal(environment, configuration),
        NullLogger<WebServerOperationStore>.Instance, leases);
    await store.StartAsync(default);
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var cleanupEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var cleanupReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var scopes = new OperationTestScopeFactory<object>(() => new object(),
        async () => { cleanupEntered.SetResult(); await cleanupReleased.Task; });
    var budget = TimeSpan.FromSeconds(10);
    var denied = await store.StartScopedAsync<object>("drain", "nginx", "reload",
        new("test", static () => Task.FromResult(false)), scopes, (_, _, _) => throw new InvalidOperationException(), default);
    TestAssert.Assert(denied.OperationId == Guid.Empty && denied.ProblemCode == "webserver.admission_denied"
        && await store.FindRequestAsync("drain", "nginx", "reload", "test", default) == null,
        "Revoked admission must neither dispatch work nor consume the idempotency key.");
    var receipt = await store.StartScopedAsync<object>("drain", "nginx", "reload", new("test", static () => Task.FromResult(true)), scopes, async (_, _, ct) =>
    {
        using var notification = ct.Register(() => cancelled.TrySetResult());
        entered.TrySetResult();
        await released.Task;
        return WebServerOperationResult.Success;
    }, default);
    try
    {
        await entered.Task.WaitAsync(budget);
        var conflict = await store.StartScopedAsync<object>("drain", "nginx", "reload", new("other-actor", static () => Task.FromResult(true)), scopes,
            (_, _, _) => throw new InvalidOperationException("Another actor ran a conflicting operation."), default);
        TestAssert.Assert(conflict.OperationId == Guid.Empty && conflict.ProblemCode == "webserver.idempotency_conflict",
            "Concurrent admission must preserve the original actor's receipt.");
        TestAssert.Assert(await store.GetAsync(receipt.OperationId, "foreign", default) == null
            && await store.CancelAsync(receipt.OperationId, "foreign", () => throw new InvalidOperationException(), default) == null
            && await store.CancelAsync(receipt.OperationId, "test", () => Task.FromResult(false), default) == null,
            "A foreign or revoked controller must not read or cancel a queued operation.");
        var result = await store.CancelAsync(receipt.OperationId, "test", () => Task.FromResult(true), default);
        await cancelled.Task.WaitAsync(budget);
        TestAssert.Assert(result?.State == WebServerOperationState.Running
            && Volatile.Read(ref leases.Active) == 1
            && WebServerOperationStore.ReadPending(environment).Single().OperationId == receipt.OperationId,
            "Cancellation must leave the original active receipt and lease until the action drains.");
        released.TrySetResult();
        await cleanupEntered.Task.WaitAsync(budget);
        TestAssert.Assert(Volatile.Read(ref leases.Active) == 1
            && WebServerOperationStore.ReadPending(environment).Single().OperationId == receipt.OperationId,
            "The original receipt and lease must remain active until asynchronous scope cleanup finishes.");
    }
    finally { released.TrySetResult(); cleanupReleased.TrySetResult(); }
    var completed = await TestOperations.WaitForWebOperationAsync(store, receipt.OperationId);
    await store.StopAsync(default).WaitAsync(budget);
    TestAssert.Assert(completed.State == WebServerOperationState.Cancelled && leases.Active == 0
        && WebServerOperationStore.ReadPending(environment).Count == 0,
        "Actual action completion must precede a durable Cancelled receipt and lease release.");

    var cleanupEnvironment = new TestHostEnvironment(Directory.CreateDirectory(Path.Combine(root, "unknown-scope-cleanup")).FullName);
    var unresolvedLeases = new TestResidentBackgroundLeases();
    using (var unresolved = new WebServerOperationStore(cleanupEnvironment, new HostOperationJournal(cleanupEnvironment, configuration),
        NullLogger<WebServerOperationStore>.Instance, unresolvedLeases))
    {
        var cleanupFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failedScope = new OperationTestScopeFactory<object>(() => new object(), () =>
        {
            cleanupFailed.SetResult();
            throw new IOException("Fixture scope cleanup failed.");
        });
        await unresolved.StartAsync(default);
        var uncertain = await unresolved.StartScopedAsync<object>("unknown-cleanup", "nginx", "reload", new("test", static () => Task.FromResult(true)), failedScope,
            (_, _, _) => Task.FromResult(WebServerOperationResult.Success), default);
        await cleanupFailed.Task.WaitAsync(budget);
        try
        {
            await unresolved.StopAsync(default).WaitAsync(budget);
            throw new InvalidOperationException("Unconfirmed execution cleanup was treated as complete.");
        }
        catch (InvalidOperationException error) when (error.InnerException is IOException) { }
        TestAssert.Assert(unresolvedLeases.Active == 1 && unresolvedLeases.RecoveryRequired == 1
            && WebServerOperationStore.ReadPending(cleanupEnvironment).Single().OperationId == uncertain.OperationId,
            "Unconfirmed execution cleanup must retain the original active receipt and faulted work responsibility.");
    }
    var retirementEnvironment = new TestHostEnvironment(Directory.CreateDirectory(Path.Combine(root, "native-retirement")).FullName);
    var retirementLeases = new TestResidentBackgroundLeases();
    var retryEntered = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseRetry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var attempts = 0;
    var queries = 0;
    var transport = new RetirementTransport(async (request, ct) =>
    {
        if (request.Operation == PrivilegedOperationKind.NginxReloadReceipt && request.OperationId is { } id)
        {
            Interlocked.Increment(ref queries);
            return new(true, NginxReloadReceipt: new(id, true));
        }
        TestAssert.Assert(request.Operation == PrivilegedOperationKind.NginxRetireReloadReceipt && request.OperationId is not null,
            "Receipt cleanup must only send retirement for the original ID.");
        if (Interlocked.Increment(ref attempts) == 1) return new(false, ProblemCode: PrivilegedProblemCode.HelperUnavailable);
        retryEntered.TrySetResult(request.OperationId!.Value);
        await releaseRetry.Task.WaitAsync(ct);
        return new(true);
    });
    using (var retirement = new WebServerOperationStore(retirementEnvironment,
        new HostOperationJournal(retirementEnvironment, configuration), NullLogger<WebServerOperationStore>.Instance,
        retirementLeases, new PrivilegedNginxOperations(transport)))
    {
        await retirement.StartAsync(default);
        var original = await retirement.StartAsync("retirement", "nginx", "reload", new("test", static () => Task.FromResult(true)),
            _ => Task.FromResult(new WebServerOperationResult(WebServerOperationStore.NativeRecoveryRequired)), default);
        try
        {
            TestAssert.Assert(await retryEntered.Task.WaitAsync(budget) == original.OperationId
                && retirementLeases.Active == 1
                && WebServerOperationStore.ReadPending(retirementEnvironment).Single() is { State: WebServerOperationState.Succeeded } pending
                && pending.OperationId == original.OperationId,
                "The original terminal receipt and lease must remain visible while native retirement is retried.");
            var later = await retirement.StartAsync("independent", "nginx", "reload", new("test", static () => Task.FromResult(true)),
                _ => Task.FromResult(WebServerOperationResult.Success), default);
            TestAssert.Assert((await TestOperations.WaitForWebOperationAsync(retirement, later.OperationId)).State == WebServerOperationState.Succeeded,
                "Receipt retirement must not retain the Nginx execution lock after original native reconciliation.");
        }
        finally { releaseRetry.TrySetResult(); }
        using var deadline = new CancellationTokenSource(budget);
        while (Volatile.Read(ref retirementLeases.Active) != 0) await Task.Delay(20, deadline.Token);
        TestAssert.Assert(queries == 1 && attempts == 2 && WebServerOperationStore.ReadPending(retirementEnvironment).Count == 0
            && (await retirement.GetAsync(original.OperationId, "test", default))?.State == WebServerOperationState.Succeeded,
            "Confirmed retirement must persist before the lease ends and preserve the original terminal outcome.");
        await retirement.StopAsync(default);
        Console.WriteLine($"PASS NGINX RETIREMENT WORK: original {original.OperationId}, two retirement attempts, durable terminal and cleanup");
    }
    var path = Path.Combine(root, "data", "webserver-operations.json");
    await File.WriteAllTextAsync(path, "{broken");
    var failedLeases = new TestResidentBackgroundLeases();
    using var failedStore = new WebServerOperationStore(environment, new HostOperationJournal(environment, configuration),
        NullLogger<WebServerOperationStore>.Instance, failedLeases);
    await failedStore.StartAsync(default);
    try
    {
        await failedStore.StartAsync("unsafe", "nginx", "reload", new("test", static () => Task.FromResult(true)),
            _ => throw new InvalidOperationException("Corrupt ledger admitted a side effect."), default);
        throw new InvalidOperationException("Corrupt ledger admitted a new operation.");
    }
    catch (RelaxKonOS.Server.Residency.ModuleUnavailableException) { }
    TestAssert.Assert(failedLeases.Active == 1 && failedLeases.RecoveryRequired == 1
        && await File.ReadAllTextAsync(path) == "{broken",
        "Unreadable startup state must retain recovery responsibility and preserve the original ledger.");
    Console.WriteLine("Web-server operation cancellation drain checks passed.");
}

private sealed class RetirementTransport(Func<PrivilegedOperationRequest, CancellationToken, Task<PrivilegedOperationResult>> execute)
    : IPrivilegedOperationTransport
{
    public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default) =>
        execute(request, cancellationToken);
}

internal static async Task VerifyNginxPackageScopeAsync()
{
    foreach (var managed in new[] { true, false })
    {
        var calls = 0;
        var client = new PrivilegedNginxOperations(new RetirementTransport((request, _) =>
        {
            var expected = new PrivilegedOperationRequest(PrivilegedOperationKind.NginxPackageUninstall,
                NginxManagedStorage: managed);
            TestAssert.Assert(request == expected, "Package removal must use an explicit storage scope without paths.");
            var encoded = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(request);
            TestAssert.Assert(System.Text.Json.JsonSerializer.Deserialize<PrivilegedOperationRequest>(encoded) == expected,
                "Package scope must survive the wire contract.");
            calls++;
            return Task.FromResult(new PrivilegedOperationResult(true));
        }));
        TestAssert.Assert((await client.UninstallPackageAsync(managed)).Success && calls == 1,
            "Package storage scope must reach the Helper exactly once.");
    }
    Console.WriteLine("PASS Linux Nginx package requests preserve explicit default or external storage scope without paths.");
}

internal static async Task VerifyWebServerProviderRoutingAsync()
{
    var provider = new FakeWebServerProvider();
    IWebServerManager manager = new WebServerManager([provider]);
    var discovered = await manager.DiscoverAsync(CancellationToken.None);
    TestAssert.Assert(discovered.Count == 1 && discovered[0].ProviderId == provider.ProviderId, "Web Server Manager did not aggregate provider discovery.");
    var candidates = await manager.ListIntegrationCandidatesAsync(CancellationToken.None);
    TestAssert.Assert(candidates.Single().Id == provider.Candidate.Id, "Web Server Manager did not aggregate integration candidates.");
    var integrated = await manager.IntegrateCandidateAsync(provider.Candidate.Id, "candidate-routing", new IntegrateWebServerRequest(true), new("test", static () => Task.FromResult(true)), CancellationToken.None);
    TestAssert.Assert(integrated?.State == WebServerOperationState.Succeeded && provider.IntegratedCandidateId == provider.Candidate.Id,
        "Web Server Manager did not route candidate integration to its provider.");
    provider.CandidateVisible = false;
    TestAssert.Assert((await manager.IntegrateCandidateAsync(provider.Candidate.Id, "candidate-routing", new IntegrateWebServerRequest(true), new("test", static () => Task.FromResult(true)), CancellationToken.None))?.InstanceId == provider.Candidate.Id,
        "Web Server Manager blocked provider recovery after a candidate disappeared.");
    TestAssert.Assert(await manager.IntegrateCandidateAsync("unknown", "candidate-routing-unknown", new IntegrateWebServerRequest(true), new("test", static () => Task.FromResult(true)), CancellationToken.None) is null,
        "Web Server Manager routed an unknown integration candidate.");
    var status = await manager.GetStatusAsync(provider.Instance.Id, CancellationToken.None);
    TestAssert.Assert(status?.RuntimeState == WebServerRuntimeState.Running, "Web Server Manager did not route the instance to its provider.");
    TestAssert.Assert(await manager.GetStatusAsync("unknown", CancellationToken.None) is null, "Web Server Manager routed an unknown instance.");
}

}
