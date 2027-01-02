extern alias desktopclient;

using RelaxKonOS.ServerModule.Certificates.Contracts;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;
using System.Net.Security;
using System.Reflection;
using desktopclient::RelaxKonOS.Client.Apps.Certificates;
using desktopclient::RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Startup;

internal static class CertificateBindingChecks
{
    private static void VerifyTransferPins()
    {
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var certificate = Guid.NewGuid();
        var version = Guid.NewGuid().ToString("N");
        string[] args = ["certificate-transfer", "export", source.ToString("D"), target.ToString("D"),
            certificate.ToString("D"), version, "12", new('A', 64), new('B', 64), new('C', 64)];
        var expected = CertificateTransfer.Parse(args);
        TestAssert.Assert(expected != null && expected.Source == source && expected.Target == target &&
            expected.Id == certificate && expected.Version == version && expected.Revision == 12 &&
            expected.Leaf == args[7] && expected.Chain == args[8] && expected.KeyFingerprint == args[9],
            "Certificate transfer changed the operator pins.");
        args[1] = "import";
        TestAssert.Assert(CertificateTransfer.Parse(args) == expected &&
            CertificateTransfer.Parse(args[..^1]) == null && CertificateTransfer.Parse([..args, "extra"]) == null,
            "Import and export did not require the same exact pins.");
        foreach (var action in new[] { "export-revocation", "import-revocation" })
        {
            string[] revoke = [..args];
            revoke[1] = action;
            TestAssert.Assert(CertificateTransfer.Parse(revoke) == expected && CertificateTransfer.Parse(revoke[..^1]) == null,
                "Revocation must require the same exact source and recipient pins.");
        }
        foreach (var (index, invalid) in new (int, string)[]
        {
            (0, "certificate-key"), (1, "restore"), (2, Guid.Empty.ToString("D")), (3, args[2]),
            (4, "unknown"), (5, Guid.Empty.ToString("N")), (5, new('A', 32)), (6, "0"), (6, "-1"),
            (6, " 12"), (6, "9223372036854775808"), (7, new('a', 64)), (8, new('G', 64)), (9, new('C', 63))
        })
        {
            var altered = (string[])args.Clone();
            altered[index] = invalid;
            TestAssert.Assert(CertificateTransfer.Parse(altered) == null, $"Invalid certificate transfer argument {index} accepted.");
        }
    }

    internal static async Task RunAsync(string root)
    {
        await CertificateScanIdentityChecks.RunAsync(root, "files");
        await CertificateScanIdentityChecks.RunAsync(root, "sqlite");
        VerifyKestrelSniProjection();
        VerifyTransferPins();
        TestAssert.Assert(CertificateUsagePolicy.Covers(["*.example.test"], "ONE.EXAMPLE.TEST."), "Wildcard DNS coverage failed.");
        TestAssert.Assert(!CertificateUsagePolicy.Covers(["*.example.test"], "deep.one.example.test") && !CertificateUsagePolicy.Covers(["*.example.test"], "example.test"), "Wildcard covered multiple levels or the apex.");
        TestAssert.Assert(CertificateUsagePolicy.Covers(["xn--bcher-kva.example"], "bücher.example"), "IDN coverage failed.");
        TestAssert.Assert(CertificateUsagePolicy.Covers(["2001:db8::1"], "2001:0db8:0:0:0:0:0:1") && !CertificateUsagePolicy.Covers(["*.0.0.1"], "127.0.0.1"), "IP coverage is not exact.");
        var environment = new TestHostEnvironment(root);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Provider"] = "files" }).Build();
        var options = new CertificateOptions { StorageRoot = Path.Combine(root, "material") };
        var certificates = new FileCertificateStore(environment, options, new CertificateMetadataRepository(environment, configuration));
        var id = Guid.NewGuid();
        await certificates.SaveAsync(CertificateChecks.CreateMaterial(id, "one.example.test"), CancellationToken.None);
        var metadata = (await certificates.GetAsync(id, CancellationToken.None))!;
        var now = DateTimeOffset.UtcNow;
        TestAssert.Assert(CertificateUsagePolicy.Problem(metadata, now) is null, "Issued valid material was refused.");
        TestAssert.Assert(CertificateUsagePolicy.Problem(metadata with { NotAfter = now }, now) == "certificate.not_usable", "Expiry boundary was accepted.");
        TestAssert.Assert(CertificateUsagePolicy.Problem(metadata with { NotBefore = now.AddSeconds(1) }, now) == "certificate.not_usable", "Future material was accepted.");
        TestAssert.Assert(CertificateUsagePolicy.Problem(metadata with { Status = CertificateStatus.Revoked }, now) == "certificate.revoked", "Revoked material was accepted.");
        using (var lifecycle = new KestrelCertificateRegistry())
        {
            var first = await certificates.LoadKestrelVersionAsync(id, metadata.Version, default);
            var second = await certificates.LoadKestrelVersionAsync(id, metadata.Version, default);
            TestAssert.Assert(lifecycle.Activate(id, first!, metadata.Domains) &&
                lifecycle.Activate(id, second!, metadata.Domains) && first!.TargetCertificate.HasPrivateKey,
                "A handshake lost its key during replacement.");
            lifecycle.Dispose();
            TestAssert.Assert(first!.TargetCertificate.Handle == IntPtr.Zero && second!.TargetCertificate.Handle == IntPtr.Zero &&
                lifecycle.Select("one.example.test") == null, "TLS keys remained open after host shutdown.");
        }
        var paths = await certificates.GetNginxPathsAsync(id, default)
            ?? throw new InvalidOperationException("Missing shared certificate material.");
        using (var bindings = new KestrelCertificateRegistry())
        {
            var context = await certificates.LoadKestrelVersionAsync(id, metadata.Version, default);
            TestAssert.Assert(context != null && bindings.Activate(id, context, metadata.Domains) && bindings.Deactivate(id),
                "An individual Kestrel deployment could not be removed.");
        }
        using (var retained = await certificates.LoadRenewalMaterialAsync(metadata, default))
            TestAssert.Assert(retained?.HasPrivateKey == true && File.Exists(paths.FullChainPath) && File.Exists(paths.PrivateKeyPath) &&
                (await certificates.GetAsync(id, default))?.Version == metadata.Version,
                "Removing a deployment changed shared Nginx paths or destroyed the certificate.");
        foreach (var renewalCandidate in new[]
        {
            metadata with { Kind = CertificateKind.Imported },
            metadata with { Kind = CertificateKind.SelfSigned },
            metadata with { Status = CertificateStatus.Revoked },
            metadata with { Domains = ["other.example.test"] },
            metadata with { Version = Guid.NewGuid().ToString("N") }
        })
        {
            using var invalidMaterial = await certificates.LoadRenewalMaterialAsync(renewalCandidate, default);
            TestAssert.Assert(invalidMaterial == null, "Non-ACME or stale record supplied renewal material.");
        }
        Console.WriteLine("PASS detached TLS binding preserved shared material, non-ACME and stale renewal denied.");
        var registry = new KestrelCertificateRegistry();
        using var wildcard = CertificateChecks.CreateX509("*.example.test");
        using var exact = CertificateChecks.CreateX509("one.example.test");
        var wildcardId = Guid.NewGuid();
        TestAssert.Assert(registry.Activate(wildcardId, SslStreamCertificateContext.Create(wildcard, null, offline: true), ["*.example.test"]), "Wildcard registration failed.");
        TestAssert.Assert(registry.Activate(id, SslStreamCertificateContext.Create(exact, null, offline: true), ["one.example.test"]), "Exact registration failed.");
        TestAssert.Assert(registry.Select("ONE.EXAMPLE.TEST.")?.TargetCertificate == exact
            && registry.Select("two.example.test")?.TargetCertificate == wildcard, "SNI exact/wildcard priority failed.");
        TestAssert.Assert(registry.Snapshot(wildcardId).IsDefault && !registry.Snapshot(id).IsDefault, "Deployment unexpectedly changed the default.");
        TestAssert.Assert(registry.Snapshot(id).FingerprintSha256 == exact.GetCertHashString(HashAlgorithmName.SHA256), "Snapshot did not report actual runtime material.");
        var server = new BindingServer();
        var ledgerLeases = new TestResidentBackgroundLeases();
        var ledger = new CertificateOperationStore(environment, new HostOperationJournal(environment, configuration), certificates,
            new CertificateRenewalAttemptRepository(environment, configuration, options), NullLogger<CertificateOperationStore>.Instance, ledgerLeases);
        await ledger.StartAsync(CancellationToken.None);
        var inboundStore = new ProxyServerStore(new TestProxyPaths(Path.Combine(root, "proxy")),
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(), Guid.NewGuid());
        var inboundGuard = new CertificateInboundGuard(RelaxKonOS.Protocol.Common.ServerMode.System, inboundStore);
        var manager = new CertificateManager(certificates, null!, null!, ledger, registry,
            new CertificateDeploymentRepository(environment, configuration), server, new BindingPrivileges(), new TestApplicationLifetime(), NullLogger<CertificateManager>.Instance, inboundGuard, options);
        foreach (var (days, expected) in new[] { (0, 1), (7, 7), (91, 90) })
        {
            options.RenewalFallbackDays = days;
            var detail = await manager.GetAsync(id, default);
            var summary = (await manager.ListAsync(default)).Single(row => row.Id == id);
            TestAssert.Assert(detail?.RenewalWindowStart == metadata.NotAfter.AddDays(-expected) &&
                detail.RenewalWindowEnd == metadata.NotAfter && summary.RenewalWindowStart == detail.RenewalWindowStart,
                "Renewal window did not use the same configured fallback as the scheduled scan.");
        }
        options.RenewalFallbackDays = 30;
        var privateKey = Path.Combine(options.StorageRoot, id.ToString("D"), "versions", metadata.Version, "private.key");
        using (var current = await certificates.LoadRenewalMaterialAsync(metadata, default))
            TestAssert.Assert(current?.HasPrivateKey == true, "The original matching private key must be renewable.");
        using (var mismatched = await certificates.LoadRenewalMaterialAsync(metadata with { FingerprintSha256 = "mismatch" }, default))
            TestAssert.Assert(mismatched == null, "An inconsistent certificate index enabled renewal.");
        File.Move(privateKey, privateKey + ".held");
        try
        {
            var visible = await manager.GetAsync(id, default);
            TestAssert.Assert(visible?.Renewal?.AutomaticEnabled == false, "A missing private key must only disable renewal.");
            foreach (var automatic in new[] { false, true })
            {
                var denied = await manager.RenewAsync(id, Guid.NewGuid().ToString("N"), "fixture", default, automatic ? metadata : null);
                TestAssert.Assert(denied.ProblemCode == "certificate.material_unavailable" && denied.OperationId == Guid.Empty,
                    "A renewal with missing material reached the operation queue.");
            }
            await File.WriteAllTextAsync(privateKey, "not a key");
            using var invalid = await certificates.LoadRenewalMaterialAsync(metadata, default);
            TestAssert.Assert(invalid == null, "An unreadable key must not enable renewal.");
        }
        finally { File.Move(privateKey + ".held", privateKey, overwrite: true); }
        Console.WriteLine("PASS certificate missing and malformed key, mismatched index, manual and automatic renewal denied.");
        var unprivilegedManager = new CertificateManager(certificates, null!, null!, ledger, registry,
            new CertificateDeploymentRepository(environment, configuration), server, new UnprivilegedBindingPrivileges(), new TestApplicationLifetime(), NullLogger<CertificateManager>.Instance, inboundGuard, options);
        var created = await unprivilegedManager.CreateSelfSignedAsync("unprivileged-self-signed",
            new CreateSelfSignedCertificateRequest(["192.168.1.5"]), "alice", CancellationToken.None);
        TestAssert.Assert(created.OperationId != Guid.Empty, "Self-signed creation still requires an administrator Server process.");
        var createdResult = await TestOperations.WaitForCertificateOperationAsync(ledger, created.OperationId);
        TestAssert.Assert(createdResult.State == CertificateOperationState.Succeeded, "Self-signed creation failed in the Server-owned store.");
        var createdCertificate = await certificates.GetAsync(created.CertificateId!.Value, CancellationToken.None);
        TestAssert.Assert(createdCertificate?.Kind == CertificateKind.SelfSigned && createdCertificate.Domains.SequenceEqual(["192.168.1.5"]), "Self-signed IP certificate was not saved.");
        var imported = Guid.NewGuid();
        await certificates.SaveAsync(CertificateChecks.CreateMaterial(imported, "imported.example.test") with
            { Kind = CertificateKind.Imported, ContactEmail = "unused@example.test" }, default);
        var manual = (await manager.ListAsync(default)).Where(row => row.Id == imported || row.Id == created.CertificateId).ToArray();
        TestAssert.Assert(manual.Length == 2 && manual.All(row => row.RenewalWindowStart == null && row.RenewalWindowEnd == null),
            "A locally issued or imported leaf advertised automatic renewal.");
        Console.WriteLine("PASS certificate detail and inventory follow configured renewal bounds and omit unmanaged windows.");
        TestAssert.Assert((await manager.RenewAsync(imported, "imported-renew", "alice", default)).ProblemCode == "certificate.imported_unmanaged"
            && (await manager.RevokeAsync(imported, "imported-revoke", new(true), "alice", default)).ProblemCode == "certificate.imported_unmanaged",
            "Imported material was allowed to exercise ACME authority.");
        var facts = await manager.GetKestrelDeploymentAsync(id, CancellationToken.None);
        TestAssert.Assert(facts.CertificateExists && facts.Registered && !facts.HttpsConfigured && facts.HostNames.SequenceEqual(["one.example.test"]), "GET confused issuance, registration, and listeners.");
        var rejected = await manager.DeployKestrelAsync(id, "request", "alice", CancellationToken.None);
        TestAssert.Assert(rejected.ProblemCode == "certificate.kestrel_https_not_configured", "Deployment without HTTPS was accepted.");
        server.Addresses.Add("https://127.0.0.1:8443");
        var deployed = await unprivilegedManager.DeployKestrelAsync(id, "request", "alice", CancellationToken.None);
        var finished = await TestOperations.WaitForCertificateOperationAsync(ledger, deployed.OperationId);
        TestAssert.Assert(finished.State == CertificateOperationState.Succeeded, "Deployment failed with a configured listener.");
        TestAssert.Assert(registry.Snapshot(id).IsDefault && registry.Select(null) == registry.Select("one.example.test"), "Replacement did not update the default used by non-SNI connections.");
        facts = await manager.GetKestrelDeploymentAsync(id, CancellationToken.None);
        TestAssert.Assert(facts.HttpsConfigured && facts.FingerprintSha256!.Equals(metadata.FingerprintSha256!.Replace(":", ""), StringComparison.OrdinalIgnoreCase), "GET used metadata rather than deployed certificate fingerprint.");
        TestAssert.Assert(!(await manager.GetAsync(created.CertificateId!.Value, CancellationToken.None))!.Renewal!.AutomaticEnabled,
            "Self-signed certificate was shown as automatically renewable.");
        await VerifyReplacementEndpointAsync(unprivilegedManager, ledger, id, created.CertificateId!.Value, environment, ledgerLeases);
        var automaticRenewal = await ledger.StartAsync("renewal-history-failure", id, "renew", "renewal-worker",
            _ => Task.FromResult("certificate.validation_failed"), CancellationToken.None, CancellationToken.None);
        await TestOperations.WaitForCertificateOperationAsync(ledger, automaticRenewal.OperationId);
        var renewal = (await manager.GetAsync(id, CancellationToken.None))!.Renewal!;
        TestAssert.Assert(renewal.AutomaticEnabled && renewal.Attempts.Single().Automatic && renewal.Attempts.Single().Operation.State == CertificateOperationState.Failed
            && renewal.Attempts.Single().Operation.CompletedAt is not null && renewal.ConsecutiveFailures == 1 && renewal.RetryAfter is not null,
            "Renewal details omitted automatic failure time or retry schedule.");
        var releaseRenewal = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var manualRenewal = await ledger.StartAsync("renewal-history-success", id, "renew", "alice", _ => releaseRenewal.Task, CancellationToken.None, CancellationToken.None);
        renewal = (await manager.GetAsync(id, CancellationToken.None))!.Renewal!;
        TestAssert.Assert(!renewal.Attempts[0].Automatic && renewal.Attempts[0].Operation.OperationId == manualRenewal.OperationId
            && renewal.Attempts[0].Operation.State is CertificateOperationState.Queued or CertificateOperationState.Running,
            "Running manual renewal was absent or misidentified as automatic.");
        releaseRenewal.SetResult("");
        await TestOperations.WaitForCertificateOperationAsync(ledger, manualRenewal.OperationId);
        renewal = (await manager.GetAsync(id, CancellationToken.None))!.Renewal!;
        TestAssert.Assert(renewal.Attempts.Count == 2 && renewal.Attempts[0].Operation.State == CertificateOperationState.Succeeded
            && renewal.ConsecutiveFailures == 0 && renewal.RetryAfter is null, "Success did not retain failure history and reset retry state.");
        var reopenedLedger = new CertificateOperationStore(environment, new HostOperationJournal(environment, configuration), certificates,
            new CertificateRenewalAttemptRepository(environment, configuration, options), NullLogger<CertificateOperationStore>.Instance, new TestResidentBackgroundLeases());
        await reopenedLedger.StartAsync(CancellationToken.None);
        TestAssert.Assert((await reopenedLedger.GetRenewalInfoAsync(id, true, CancellationToken.None)).Attempts.Count == 2,
            "Renewal execution history was lost after reopening the ledger.");
        for (var index = 0; index < 5; index++) {
            var entry = await ledger.StartAsync($"renewal-history-{index}", id, "renew", "alice", _ => Task.FromResult(""), CancellationToken.None, CancellationToken.None);
            await TestOperations.WaitForCertificateOperationAsync(ledger, entry.OperationId);
        }
        var foreignRenewal = await ledger.StartAsync("foreign-renewal-history", Guid.NewGuid(), "renew", "alice", _ => Task.FromResult(""), CancellationToken.None, CancellationToken.None);
        await TestOperations.WaitForCertificateOperationAsync(ledger, foreignRenewal.OperationId);
        renewal = (await manager.GetAsync(id, CancellationToken.None))!.Renewal!;
        TestAssert.Assert(renewal.Attempts.Count == 5 && renewal.Attempts.All(attempt => attempt.Operation.CertificateId == id)
            && renewal.Attempts.All(attempt => attempt.Operation.OperationId != automaticRenewal.OperationId),
            "Renewal history exceeded its bound or included another certificate's executions.");
        await CertificateRemovalChecks.VerifyRegistrationAsync(Path.Combine(root, "registration"));
        await CertificateRemovalChecks.VerifyPersistentAsync(Path.Combine(root, "removal"), "sqlite");
        await CertificateRemovalChecks.VerifyPersistentAsync(Path.Combine(root, "default-provider"), " ");
        Console.WriteLine("PASS blank storage provider uses SQLite for certificate registration, deployments and Nginx bindings");
        await CertificateRemovalChecks.VerifyRefusalAsync(manager, ledger, registry, metadata, options.StorageRoot);
        var beforeInbound = (await manager.GetAsync(id, default))!.DeletionReview!;
        var draft = new ProxyServerInbound(Guid.NewGuid(), "draft", ProxyServerProtocol.Trojan,
            "127.0.0.1", 24443, "one.example.test", 24443, "one.example.test", id, Enabled: false);
        var linked = new ProxyServerConfiguration(1, [draft]);
        var published = new ProxyServerMaterial(linked, [], []);
        foreach (var state in new[]
        {
            ProxyServerState.Empty with { Configuration = linked },
            ProxyServerState.Empty with { Published = published },
            ProxyServerState.Empty with { PreviousPublished = published },
            ProxyServerState.Empty with { PendingPublication = published }
        })
        {
            await inboundStore.WriteAsync(state, default);
            TestAssert.Assert((await manager.GetAsync(id, default)) is { DeletionReview: null },
                "A certificate referenced by a draft, publication, rollback or pending publication was removable.");
        }
        var refused = await manager.DeleteAsync(id, "inbound-reference", new(true, beforeInbound.Revision), "alice", default);
        TestAssert.Assert((await TestOperations.WaitForCertificateOperationAsync(ledger, refused.OperationId)).ProblemCode ==
            "certificate.material_unavailable" && registry.Snapshot(id).Registered && File.Exists(privateKey),
            "A stale review removed a newly referenced certificate or its live binding.");
        await inboundStore.WriteAsync(ProxyServerState.Empty with
            { Configuration = new(2, [draft with { CertificateId = Guid.NewGuid() }]) }, default);
        Console.WriteLine("PASS certificate removal retained draft, live, rollback and pending inbound dependencies.");
        var deleted = await manager.DeleteAsync(id, "delete", new DeleteCertificateRequest(true, (await manager.GetAsync(id, default))!.DeletionReview!.Revision), "alice", CancellationToken.None);
        await TestOperations.WaitForCertificateOperationAsync(ledger, deleted.OperationId);
        facts = await manager.GetKestrelDeploymentAsync(id, CancellationToken.None);
        TestAssert.Assert(!facts.CertificateExists && !facts.Registered && facts.FingerprintSha256 is null, "Deletion retained a live selector certificate.");
        var replay = await manager.DeployKestrelAsync(id, "request", "alice", CancellationToken.None);
        TestAssert.Assert(replay.OperationId == deployed.OperationId, "Lost deployment response could not recover original operation after facts changed.");
        TestAssert.Assert(registry.Select("one.example.test")?.TargetCertificate == wildcard, "Deleted exact binding did not fall back to the surviving default.");
    }

    private static void VerifyKestrelSniProjection()
    {
        const string endpoint = "Endpoints:Managed";
        var host = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Kestrel:{endpoint}:Url"] = "https://127.0.0.1:9443",
            [$"Kestrel:{endpoint}:ClientCertificateMode"] = "RequireCertificate",
            ["Kestrel:Endpoints:Local:Url"] = "http://127.0.0.1:9080",
        }).Build();
        using var effective = (ConfigurationRoot)new ConfigurationBuilder().Add(new KestrelSniConfiguration(host, [], false)).Build();
        TestAssert.Assert(effective[$"{endpoint}:Sni:*"] == "" && effective[$"{endpoint}:ClientCertificateMode"] == "RequireCertificate"
            && !effective.GetSection("Endpoints:Local:Sni").GetChildren().Any(), "Kestrel SNI projection changed TLS policy or attached TLS to HTTP.");
        host[$"Kestrel:{endpoint}:Sni:allowed.example.test:ClientCertificateMode"] = "RequireCertificate";
        host.Reload();
        TestAssert.Assert(effective[$"{endpoint}:Sni:*"] is null
            && effective[$"{endpoint}:Sni:allowed.example.test:ClientCertificateMode"] == "RequireCertificate",
            "Kestrel SNI reload broadened the explicit hostname policy.");
    }
    private static async Task VerifyReplacementEndpointAsync(ICertificateManager manager, CertificateOperationStore ledger, Guid id, Guid selfSignedId,
        IHostEnvironment environment, TestResidentBackgroundLeases ledgerLeases)
    {
        var mode = new UploadSessionChecks.SystemMode();
        var elevations = new HostElevationSessionStore(new TestHostAccountPrivilegeService(), mode, new HostElevationSessionState());
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("role", "controller"), new Claim("sub", "https-user"), new Claim("jti", "https-session"), new Claim("name", "alice"), new Claim("amr", "alias")], "test"));
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var revoked = false;
        builder.Services.AddAuthorization(options => RelaxKonOS.Server.Startup.AuthenticationServiceRegistration
            .AddWorkspacePolicies(options, (user, control) =>
            {
                if (!control || user.FindFirst(ClaimTypes.NameIdentifier)?.Value != "progress-test") return true;
                var allowed = !Volatile.Read(ref revoked);
                admitted.TrySetResult();
                return allowed;
            }));
        builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(
            new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
        builder.Services.AddSingleton<ICertificateManager>(manager);
        builder.Services.AddSingleton(ledger);
        OrderObservationFixture? orderFixture = null;
        builder.Services.AddScoped<IAcmeService>(_ => new OrderObservationScope(orderFixture
            ?? throw new InvalidOperationException("An observation without an original order must not resolve ACME.")));
        // MapCertificateEndpoints 的续期扫描端点取 CertificateRenewalRunRepository。这个类型没有注册时
        // ASP.NET Core 会把该复杂类型参数按「请求体」推断，而 MapGet 不允许推断请求体，
        // 于是 AuthorizationPolicyCache 在枚举端点元数据时就抛 InvalidOperationException。生产的 DI 里注册过。
        builder.Services.AddSingleton(new RelaxKonOS.Server.Certificate.CertificateRenewalRunRepository(environment));
        builder.Services.AddSingleton<IHostElevationSessionStore>(elevations);
        var responseLeases = new TestResidentBackgroundLeases();
        builder.Services.AddSingleton<RelaxKonOS.Server.Residency.IResidentModuleWorkLeaseSource>(responseLeases);
        builder.Services.AddSingleton<IServerModeResolver>(mode);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (!context.Request.Headers.ContainsKey("X-Anonymous")
                && (context.Request.Method != "GET" || context.Request.Path != CertificateApiRoutes.Certificates
                    || context.Request.Headers.Authorization == "Bearer fixture-desktop-access"))
                context.User = principal;
            if (context.Request.Headers.ContainsKey("X-Hold-Order") && orderFixture is { } current)
            {
                context.Response.OnStarting(async () =>
                {
                    current.Response.TrySetResult();
                    await current.ReleaseResponse.Task.WaitAsync(deadline.Token);
                });
                try { await next(context); }
                finally { current.Exited.TrySetResult(); }
                return;
            }
            if (!context.Request.Headers.ContainsKey("X-Hold-Receipt"))
            {
                await next(context);
                return;
            }
            using var registration = context.RequestAborted.Register(() => disconnected.TrySetResult());
            context.Response.OnStarting(async () =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(deadline.Token);
            });
            try { await next(context); }
            finally { exited.TrySetResult(); }
        });
        app.UseAuthorization();
        app.MapCertificateEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
        using (var anonymousList = await http.GetAsync(CertificateApiRoutes.Certificates))
            TestAssert.Assert(anonymousList.StatusCode == HttpStatusCode.Unauthorized, "Certificate metadata was exposed without authentication.");
        var auth = DispatchProxy.Create<IAuthSession, LoopbackDesktopSession>();
        ((LoopbackDesktopSession)(object)auth).BaseUrl = http.BaseAddress.AbsoluteUri;
        using (var observer = new HttpClient { BaseAddress = http.BaseAddress })
        {
            observer.DefaultRequestHeaders.Add("X-Anonymous", "1");
            observer.DefaultRequestHeaders.Add("X-Test-Role", "observer");
            using var allowed = await observer.GetAsync(CertificateApiRoutes.Certificates);
            TestAssert.Assert(allowed.IsSuccessStatusCode, "Certificate summary must remain readable.");
            foreach (var path in new[] { CertificateApiRoutes.CancelOperation.Replace("{operationId}", Guid.NewGuid().ToString("N")),
                CertificateApiRoutes.SelfSigned, CertificateApiRoutes.Preflight, CertificateApiRoutes.UninstallReview(id) })
            {
                using var denied = await observer.PostAsync(path, null);
                TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden, "Certificate observer reached management route " + path);
            }
            Console.WriteLine("PASS certificate Kestrel observer read allowed, cancellation, self-signed, preflight and uninstall denied before binding.");
        }
        // Hold the actual ledger lock while another controller passes the HTTP policy.
        var releaseLedger = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocker = ledger.CancelAsync(Guid.Empty, () =>
        {
            holding.TrySetResult();
            return releaseLedger.Task.WaitAsync(deadline.Token);
        }, deadline.Token);
        try
        {
            await holding.Task.WaitAsync(deadline.Token);
            using var controller = new HttpClient { BaseAddress = http.BaseAddress };
            controller.DefaultRequestHeaders.Add("X-Anonymous", "1");
            controller.DefaultRequestHeaders.Add("X-Test-Role", "controller");
            var pending = controller.PostAsync(CertificateApiRoutes.CancelOperation.Replace("{operationId}", Guid.NewGuid().ToString("N")), null, deadline.Token);
            await admitted.Task.WaitAsync(deadline.Token);
            Volatile.Write(ref revoked, true);
            releaseLedger.TrySetResult(true);
            using var response = await pending;
            TestAssert.Assert(response.StatusCode == HttpStatusCode.Forbidden, "Revoked cancellation disclosed operation existence.");
            Console.WriteLine("PASS certificate HTTP controller lost authority after admission, ledger check returned 403 before lookup.");
        }
        finally
        {
            releaseLedger.TrySetResult(true);
            await blocker;
        }
        var client = new RemoteCertificateClient(http, auth, null!);
        var list = await client.ListAsync();
        TestAssert.Assert(list.Any(item => item.Id == id && item.PrimaryDomain == "one.example.test")
            && list.Any(item => item.Id == selfSignedId && item.Kind == CertificateKind.SelfSigned),
            "The desktop HTTP client did not read both stored certificates through the Server endpoint.");
        async Task<HttpResponseMessage> Submit(bool hold = false, CancellationToken ct = default)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, CertificateApiRoutes.Deploy.Replace("{id}", id.ToString("D")));
            request.Headers.Add("Idempotency-Key", "https-endpoint-test");
            if (hold) request.Headers.Add("X-Hold-Receipt", "1");
            return await http.SendAsync(request, ct);
        }
        using (var denied = await Submit())
            TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden && (await denied.Content.ReadAsStringAsync()).Contains("elevation-required"), "HTTPS replacement bypassed administrator authorization.");
        elevations.Grant(principal, HostElevationCapability.CertificateReplaceServerHttps, $"certificates/{Guid.NewGuid():D}/server-https", false, "test");
        using (var wrongTarget = await Submit())
            TestAssert.Assert(wrongTarget.StatusCode == HttpStatusCode.Forbidden, "HTTPS replacement accepted another certificate's grant.");
        elevations.Grant(principal, HostElevationCapability.CertificateReplaceServerHttps, $"certificates/{id:D}/server-https", false, "test");
        using var accepted = await Submit();
        TestAssert.Assert(responseLeases.Acquired == 1, "The accepted certificate response must acquire a response lease.");
        TestAssert.Assert(accepted.StatusCode == HttpStatusCode.Accepted,  $"Authorized HTTPS replacement returned {accepted.StatusCode}: {await accepted.Content.ReadAsStringAsync()}");
        var operation = JsonSerializer.Deserialize<CertificateOperationDto>(await accepted.Content.ReadAsStringAsync(), RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default)!;
        TestAssert.Assert((await TestOperations.WaitForCertificateOperationAsync(ledger, operation.OperationId)).State == CertificateOperationState.Succeeded,
            "Authorized HTTPS replacement did not complete.");
        elevations.Grant(principal, HostElevationCapability.CertificateReplaceServerHttps, $"certificates/{id:D}/server-https", false, "test");
        using (var clientCancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token))
        {
            var response = Submit(hold: true, ct: clientCancellation.Token);
            try
            {
                await entered.Task.WaitAsync(deadline.Token);
                TestAssert.Assert(responseLeases.Active == 1, "The replay response must hold a lease after the original operation is terminal.");
                clientCancellation.Cancel();
                await disconnected.Task.WaitAsync(deadline.Token);
                try { using var unexpected = await response; throw new InvalidOperationException("Expected the HTTP client to disconnect."); }
                catch (OperationCanceledException) when (clientCancellation.IsCancellationRequested) { }
                TestAssert.Assert(responseLeases.Active == 1 && !exited.Task.IsCompleted,
                    "Client disconnect must retain the lease until actual response execution exits.");
            }
            finally { release.TrySetResult(); }
            await exited.Task.WaitAsync(deadline.Token);
            TestAssert.Assert(responseLeases.Active == 0, "Response execution must return its lease after draining.");
        }
        elevations.Grant(principal, HostElevationCapability.CertificateReplaceServerHttps, $"certificates/{id:D}/server-https", false, "test");
        using (var retry = await Submit())
        {
            var replay = JsonSerializer.Deserialize<CertificateOperationDto>(await retry.Content.ReadAsStringAsync(),
                RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default);
            TestAssert.Assert(retry.StatusCode == HttpStatusCode.Accepted && replay?.OperationId == operation.OperationId
                && replay.State == CertificateOperationState.Succeeded, "Retry must return the original terminal certificate operation.");
        }
        Console.WriteLine($"PASS CERTIFICATE HTTP RECEIPT DRAIN: operation={operation.OperationId}");
        using (var observed = await http.GetAsync(CertificateApiRoutes.ObserveOrder.Replace("{operationId}", operation.OperationId.ToString("D"))))
        {
            var observation = JsonSerializer.Deserialize<CertificateOrderObservationDto>(await observed.Content.ReadAsStringAsync(),
                RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default);
            TestAssert.Assert(observed.StatusCode == HttpStatusCode.OK && observed.Headers.CacheControl?.NoStore == true
                && observation?.Operation.OperationId == operation.OperationId && observation.RemoteStatus == "identity-unavailable",
                "Order observation must return the original receipt with no cache or guessed CA identity.");
        }
        using (var missing = await http.GetAsync(CertificateApiRoutes.ObserveOrder.Replace("{operationId}", Guid.NewGuid().ToString("D"))))
            TestAssert.Assert(missing.StatusCode == HttpStatusCode.NotFound, "Order observation must reject an unknown operation.");

        var order = new AcmeOrderIdentity(new("https://ca.test/dir"), new("https://ca.test/account/1"), "fixture", new("https://ca.test/order/2"));
        var original = await ledger.StartOrderAsync("observe-original", id, "issue", "alice", async (checkpoint, _, _, _) =>
        {
            await checkpoint(order);
            return CertificateOperationStore.InterruptedProblem;
        }, deadline.Token, deadline.Token);
        var originalReceipt = await TestOperations.WaitForCertificateOperationAsync(ledger, original.OperationId);
        var orderRoute = CertificateApiRoutes.ObserveOrder.Replace("{operationId}", original.OperationId.ToString("D"));
        var ledgerPath = Path.Combine(environment.ContentRootPath, "data", "certificate-operations.json");
        var ledgerBefore = await File.ReadAllBytesAsync(ledgerPath, deadline.Token);
        var admittedBefore = ledgerLeases.Acquired;
        using (var anonymous = new HttpRequestMessage(HttpMethod.Get, orderRoute))
        {
            anonymous.Headers.Add("X-Anonymous", "1");
            using var response = await http.SendAsync(anonymous, deadline.Token);
            TestAssert.Assert(response.StatusCode == HttpStatusCode.Unauthorized && ledgerLeases.Acquired == admittedBefore,
                "An unauthorized order observation must not acquire work.");
        }
        foreach (var cancel in new[] { true, false })
        {
            var current = orderFixture = new OrderObservationFixture(order);
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            using var request = new HttpRequestMessage(HttpMethod.Get, orderRoute);
            request.Headers.Add("X-Hold-Order", "1");
            var pending = http.SendAsync(request, caller.Token);
            try
            {
                await current.Entered.Task.WaitAsync(deadline.Token);
                TestAssert.Assert(ledgerLeases.Active == 1, "The original CA call must hold one work lease.");
                if (cancel)
                {
                    await caller.CancelAsync();
                    await current.Cancelled.Task.WaitAsync(deadline.Token);
                    try { using var unexpected = await pending; throw new InvalidOperationException("Expected observation disconnect."); }
                    catch (OperationCanceledException) when (caller.IsCancellationRequested) { }
                    TestAssert.Assert(ledgerLeases.Active == 1 && !current.Exited.Task.IsCompleted,
                        "The original CA task must remain owned after client cancellation.");
                }
                current.ReleaseRead.TrySetResult();
                if (!cancel)
                {
                    await current.Response.Task.WaitAsync(deadline.Token);
                    TestAssert.Assert(ledgerLeases.Active == 1 && !current.Cleaning.Task.IsCompleted,
                        "The same lease must protect the real order response.");
                    current.ReleaseResponse.TrySetResult();
                }
                await current.Cleaning.Task.WaitAsync(deadline.Token);
                TestAssert.Assert(ledgerLeases.Active == 1 && !current.Exited.Task.IsCompleted,
                    "The same lease must protect asynchronous scope cleanup.");
            }
            finally { current.ReleaseRead.TrySetResult(); current.ReleaseResponse.TrySetResult(); current.ReleaseCleanup.TrySetResult(); }
            if (!cancel)
            {
                using var response = await pending;
                var observation = JsonSerializer.Deserialize<CertificateOrderObservationDto>(await response.Content.ReadAsStringAsync(),
                    RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default);
                TestAssert.Assert(response.StatusCode == HttpStatusCode.OK && response.Headers.CacheControl?.NoStore == true
                    && observation == new CertificateOrderObservationDto(originalReceipt, "valid"), "Observation changed the original receipt.");
            }
            await current.Exited.Task.WaitAsync(deadline.Token);
            TestAssert.Assert(ledgerLeases.Active == 0, "An observation must return its lease only after cleanup.");
        }
        var ledgerAfter = await File.ReadAllBytesAsync(ledgerPath, deadline.Token);
        TestAssert.Assert(ledgerBefore.SequenceEqual(ledgerAfter), "Order observation must leave the ledger untouched.");
        Console.WriteLine($"PASS CERTIFICATE ORDER OBSERVATION DRAIN: original {original.OperationId}, one lease through task, response and cleanup");

        var reviewed = (await client.GetAsync(selfSignedId))!.DeletionReview!;
        TestAssert.Assert(reviewed.VersionCount == 1 && reviewed.Revision.Length == 64 && list.All(c => c.DeletionReview == null),
            "The desktop did not obtain the single-certificate review from detail.");
        var deleteBody = JsonSerializer.Serialize(new DeleteCertificateRequest(true, reviewed.Revision));
        foreach (var (capability, action, method, body, problem) in new[] {
            (HostElevationCapability.CertificateIssue, "issue", HttpMethod.Post, "{\"domains\":[\"example.test\"],\"challengeType\":\"directHttp01\",\"contactEmail\":\"a@example.test\",\"acceptedTerms\":false}", "certificate.terms_not_accepted"),
            (HostElevationCapability.CertificateRenew, "renew", HttpMethod.Post, "{}", "certificate.self_signed_not_renewable"),
            (HostElevationCapability.CertificateRevoke, "revoke", HttpMethod.Post, "{\"confirmed\":true}", "certificate.self_signed_not_revocable"),
            (HostElevationCapability.CertificateDelete, "delete", HttpMethod.Delete, deleteBody, "") })
        {
            var target = action == "issue" ? "certificates/issue" : action == "delete"
                ? new DeleteCertificateRequest(true, reviewed.Revision).ElevationTarget(selfSignedId) : $"certificates/{selfSignedId:D}/{action}";
            var route = action == "issue" ? CertificateApiRoutes.Certificates : action == "delete" ? $"{CertificateApiRoutes.Certificates}/{selfSignedId:D}" : $"{CertificateApiRoutes.Certificates}/{selfSignedId:D}/{action}";
            async Task<HttpResponseMessage> Mutate(string? payload = null)
            {
                using var request = new HttpRequestMessage(method, route) { Content = new StringContent(payload ?? body, System.Text.Encoding.UTF8, "application/json") };
                request.Headers.Add("Idempotency-Key", "lifecycle-" + action);
                return await http.SendAsync(request);
            }
            using (var denied = await Mutate()) TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden, $"{action} bypassed authorization.");
            elevations.Grant(principal, capability, target + "-wrong", false, "test");
            using (var denied = await Mutate()) TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden, $"{action} accepted another resource's grant.");
            elevations.Grant(principal, capability, target, false, "test");
            if (action == "delete")
            {
                using var missing = await Mutate("{\"confirmed\":true}");
                TestAssert.Assert(missing.StatusCode == HttpStatusCode.BadRequest, "An unreviewed deletion was accepted.");
            }
            using var result = await Mutate();
            var response = await result.Content.ReadAsStringAsync();
            if (action == "delete") {
                TestAssert.Assert(result.StatusCode == HttpStatusCode.Accepted, "Authorized deletion required an administrator Server process.");
                var deletion = JsonSerializer.Deserialize<CertificateOperationDto>(response, RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default)!;
                TestAssert.Assert((await TestOperations.WaitForCertificateOperationAsync(ledger, deletion.OperationId)).State == CertificateOperationState.Succeeded, "Authorized deletion did not finish.");
                using var replay = await Mutate();
                var changed = deleteBody.Replace(reviewed.Revision, new string('0', 64));
                using var denied = await Mutate(changed);
                TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden, "Deletion authorization crossed review revisions.");
                elevations.Grant(principal, capability, target.Replace(reviewed.Revision, new string('0', 64)), false, "test");
                using var mismatch = await Mutate(changed);
                TestAssert.Assert(replay.StatusCode == HttpStatusCode.Accepted &&
                    (await replay.Content.ReadAsStringAsync()).Contains(deletion.OperationId.ToString("D")) &&
                    mismatch.StatusCode == HttpStatusCode.Conflict, "A changed review recovered a deletion receipt.");
            } else TestAssert.Assert(result.StatusCode == HttpStatusCode.Conflict && response.Contains(problem), $"Authorized {action} did not reach domain validation: {response}");
        }
    }
    private sealed class OrderObservationFixture(AcmeOrderIdentity identity)
    {
        internal AcmeOrderIdentity Identity { get; } = identity;
        internal readonly TaskCompletionSource Entered = Signal(), Cancelled = Signal(), Response = Signal(), Cleaning = Signal(), Exited = Signal();
        internal readonly TaskCompletionSource ReleaseRead = Signal(), ReleaseResponse = Signal(), ReleaseCleanup = Signal();
        private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class OrderObservationScope(OrderObservationFixture fixture) : IAcmeService, IAsyncDisposable
    {
        public Task<AcmeIssuedCertificate> ReadIssuedCertificateAsync(AcmeOrderIdentity identity, CancellationToken ct) => throw new NotSupportedException();
        public async Task<string> ObserveOrderAsync(AcmeOrderIdentity identity, CancellationToken ct)
        {
            TestAssert.Assert(identity == fixture.Identity, "Observation must use the original CA order identity.");
            using var registration = ct.Register(() => fixture.Cancelled.TrySetResult());
            fixture.Entered.TrySetResult();
            await fixture.ReleaseRead.Task;
            return "valid";
        }

        public Task<CertificateMaterial> IssueAsync(AcmeAccountAccess access, Guid certificateId, IReadOnlyList<string> domains, CertificateChallengeType challengeType,
            CertificateKeyAlgorithm keyAlgorithm, string contactEmail, CancellationToken ct,
            Func<AcmeOrderIdentity, Task>? recordOrder = null, Func<WebRootChallengeFile, Task>? recordChallenge = null,
            Func<string, Task>? recordCertificateKey = null) => throw new NotSupportedException();

        public Task RevokeAsync(X509Certificate2 certificate, string contactEmail, CancellationToken ct) => throw new NotSupportedException();

        public async ValueTask DisposeAsync()
        {
            fixture.Cleaning.TrySetResult();
            await fixture.ReleaseCleanup.Task;
        }
    }

    private sealed class UnprivilegedBindingPrivileges : IHostPrivilegeService { public bool IsAdministrator => false; }
    private sealed class BindingPrivileges : IHostPrivilegeService { public bool IsAdministrator => true; }
    private sealed class BindingServer : IServer
    {
        public IFeatureCollection Features { get; } = new FeatureCollection();
        public ICollection<string> Addresses { get; }
        public BindingServer() { var feature = new ServerAddressesFeature(); Features.Set<IServerAddressesFeature>(feature); Addresses = feature.Addresses; }
        public Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken cancellationToken) where TContext : notnull => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public void Dispose() { }
    }
}
