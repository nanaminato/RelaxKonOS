using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.GatewayProxy;
using RelaxKonOS.Server.Privileged;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Hosting;
using System.Net.Http.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;

internal static class SquidGatewayChecks
{
    public static async Task RunAsync()
    {
        await SquidListenerTransactionChecks.RunAsync();
        await SquidRecoveryProbeChecks.RunAsync();
        await SquidInstanceChecks.RunAsync();
        await SquidNativeGraphChecks.RunAsync();
        foreach (var system in RelaxKonOS.Protocol.ServerCenter.ServerHostPlatformSupport.SupportedLinuxSystems)
        {
            var split = system.LastIndexOf('-');
            var id = system[..split]; var version = system[(split + 1)..];
            Check(RelaxKonOS.PrivilegedHelper.LinuxDistributionSupport.IsSquidPackageSupported($"ID={id}\nVERSION_ID=\"{version}\"\n"),
                $"Squid APT package control must support {system}, including Debian 12 and 13.");
        }
        Check(RelaxKonOS.PrivilegedHelper.LinuxDistributionSupport.IsSquidPackageSupported("# Debian\r\nID='debian'\r\nVERSION_ID='13'\r\n"),
            "Quoted Debian os-release values and CRLF must be accepted.");
        foreach (var unsupported in new[] { "ID=debian\nVERSION_ID=11", "ID=debian", "ID=fedora\nVERSION_ID=43",
            "ID=unknown\nID_LIKE=debian\nVERSION_ID=13", "ID=debian\nID=ubuntu\nVERSION_ID=13", "ID=debian\nVERSION_ID=\"13" })
            Check(!RelaxKonOS.PrivilegedHelper.LinuxDistributionSupport.IsSquidPackageSupported(unsupported),
                "Unknown, unsupported or ambiguous distributions must not advertise package control.");
        VerifyGatewayCapabilityContract();
        VerifyFailureClassification();
        VerifyAccessControl();
        var defaults = new SquidConfiguration();
        var result = SquidConfigurationRenderer.Preview(defaults);
        Check(result.Valid && result.Configuration!.Contains("http_port 127.0.0.1:3128\n"), "Defaults must bind loopback.");
        var config = result.Configuration!;
        Check(config.Contains("http_access deny all\n") && !config.Contains("http_access allow all"), "A default-deny boundary is required.");
        Check(config.IndexOf("http_access deny rk_connect !rk_tls_ports", StringComparison.Ordinal)
            < config.IndexOf("http_access allow rk_sources", StringComparison.Ordinal), "CONNECT port restriction must precede source grants.");
        Check(config.Contains("cache deny all") && !config.Contains("ssl_bump"), "The first phase must not enable caching or TLS interception.");

        var invalid = new SquidConfiguration[]
        {
            defaults with { BindAddress = "0.0.0.0" },
            defaults with { BindAddress = "::" },
            defaults with { BindAddress = "::ffff:127.0.0.1" },
            defaults with { BindAddress = "fe80::1%2", AllowRemoteClients = true },
            defaults with { BindAddress = "127.0.0.1\nhttp_access allow all" },
            defaults with { Port = 80 }, defaults with { Port = 65536 },
            defaults with { AllowedNetworks = [] },
            defaults with { AllowedNetworks = null! },
            defaults with { AllowedNetworks = ["0.0.0.0/0"] },
            defaults with { AllowedNetworks = ["::/0"] },
            defaults with { AllowedNetworks = ["127.0.0.1/32\nhttp_access allow all"] },
            defaults with { AllowedNetworks = [null!] },
            defaults with { AllowedNetworks = ["::ffff:0:0/96"] },
            defaults with { AllowedDomains = null! },
            defaults with { DeniedDomains = ["example.org\ninclude /tmp/evil"] },
            defaults with { AllowedDomains = ["*.example.org"] },
            defaults with { AllowedDomains = ["..example.org"] },
            defaults with { AllowedDomains = ["/etc/passwd"] },
            defaults with { AllowedDomains = ["127.0.0.1"] },
            defaults with { Upstream = new("127.0.0.1", 3128) },
            defaults with { Upstream = new("-evil", 7890) },
            defaults with { Upstream = new("parent\nnever_direct deny all", 7890) },
            defaults with { Upstream = new("127.0.0.1", 0) },
        };
        foreach (var item in invalid)
        {
            var rejected = SquidConfigurationRenderer.Preview(item);
            Check(!rejected.Valid && rejected.Configuration is null && rejected.Errors.Length > 0, "Unsafe configuration produced native text.");
        }
        Check(!SquidConfigurationRenderer.Preview(null).Valid, "Null configuration must fail.");
        var remote = defaults with
        {
            BindAddress = "0.0.0.0", AllowRemoteClients = true, AllowedNetworks = ["192.168.10.0/24"],
            AllowedDomains = [".example.org"], DeniedDomains = ["blocked.example.org"], Upstream = new("127.0.0.1", 7890),
        };
        var rendered = SquidConfigurationRenderer.Preview(remote).Configuration!;
        Check(rendered.Contains("http_access allow rk_sources rk_allowed"), "Destination grants must remain source constrained.");
        Check(rendered.IndexOf("http_access deny rk_denied", StringComparison.Ordinal)
            < rendered.IndexOf("http_access allow rk_sources", StringComparison.Ordinal), "Deny must take precedence over allow.");
        Check(rendered.Contains("cache_peer 127.0.0.1 parent 7890 0 no-query default name=rk_parent\nnever_direct allow all"),
            "HTTP parent must prohibit silent direct fallback.");
        Check(SquidConfigurationRenderer.Preview(defaults with { BindAddress = "::1" }).Configuration!.Contains("http_port [::1]:3128"), "IPv6 listeners require brackets.");
        Check(SquidConfigurationRenderer.Preview(remote).Configuration == rendered, "Rendering must be deterministic.");
        Check(!rendered.Contains('\r'), "Native output must use LF on every build platform.");
        var roundTrip = JsonSerializer.Deserialize<SquidConfiguration>(JsonSerializer.Serialize(remote))!;
        Check(SquidConfigurationRenderer.Preview(roundTrip).Configuration == rendered, "Wire round trip changed policy.");

        var helper = new RecordingHelper();
        var directory = Path.Combine(Path.GetTempPath(), "squid-state-" + Guid.NewGuid().ToString("N"));
        var paths = new TestProxyPaths(directory);
        var service = new SquidGatewayService(helper, new SquidConfigurationStore(paths));
        var operation = Guid.NewGuid();
        string? stage = null;
        Task Report(string value) { stage = value; return Task.CompletedTask; }
        Check(!Enum.GetNames<PrivilegedOperationKind>().Contains("SquidApplyConfiguration") &&
            typeof(SquidGatewayService).GetMethod("ApplyAsync") == null, "Full Squid replacement remains callable.");
        Check(await service.ExecuteAsync(operation, (SquidServiceAction)999, Report, default) == "squid.action.invalid" && helper.Requests.Count == 0,
            "Unknown lifecycle verbs must fail before dispatch.");
        await service.ExecuteAsync(operation, SquidServiceAction.Reload, Report, default);
        Check(helper.Requests.Last() is { Operation: PrivilegedOperationKind.SquidTrackedLifecycle,
            SquidServiceAction: SquidServiceAction.Reload } tracked && tracked.OperationId == operation
            && stage == SquidGatewayService.LifecyclePending, "Reload must carry its original ID and checkpoint.");
        helper.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(
            new SquidLifecycleReceipt(operation, SquidServiceAction.Start))));
        Check(!await service.RecoverLifecycleAsync(operation, SquidServiceAction.Reload),
            "A terminal for another action cannot confirm the original reload.");
        helper.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(
            new SquidLifecycleReceipt(operation, SquidServiceAction.Reload))));
        Check(await service.RecoverLifecycleAsync(operation, SquidServiceAction.Reload)
            && helper.Requests.Last() is { Operation: PrivilegedOperationKind.SquidLifecycleReceipt } query
            && query.OperationId == operation, "Only the original named lifecycle receipt can close recovery.");
        helper.Result = new(false, Error: "squid.recovery.required");
        Check(await service.ExecuteAsync(operation, SquidServiceAction.Start, Report, default) == "squid.recovery.required", "Recovery failure was hidden.");
        helper.Result = new(false, Error: "arbitrary transport diagnostic");
        Check(await service.ExecuteAsync(operation, SquidServiceAction.Start, Report, default) == "squid.helper.unavailable", "Unstructured transport errors must not become problem codes.");
        Check(await service.GetStatusAsync(default) is null, "Unavailable status must not masquerade as stopped.");
        helper.Result = new(true, OutputBase64: "invalid base64");
        Check(await service.GetStatusAsync(default) is null, "Malformed helper status must fail closed.");
        var status = new SquidStatus(true, true, true, true, true, "revision", true, true);
        helper.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(status)));
        Check(await service.GetStatusAsync(default) == status, "Status recovery state was lost.");
        var incompleteStatus = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(status))!.AsObject();
        incompleteStatus.Remove(nameof(SquidStatus.PackageManagementSupported));
        helper.Result = new(true, OutputBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes(incompleteStatus.ToJsonString())));
        Check(await service.GetStatusAsync(default) is null, "A missing package capability must reject an outdated Helper response.");
        var before = helper.Requests.Count;
        Check(!(await service.ValidateAsync(invalid[0], default)).Valid && helper.Requests.Count == before,
            "Invalid native validation must not invoke the Helper.");
        helper.Result = new(false, OutputBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes("line 12: parse error")), Error: "squid.configuration.parse_failed");
        var validation = await service.ValidateAsync(defaults, default);
        Check(!validation.Valid && validation.Diagnostics == "line 12: parse error"
            && helper.Requests.Last().Operation == PrivilegedOperationKind.SquidValidateConfiguration, "Native parser diagnostics must be available without applying.");
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(rendered))).ToLowerInvariant();
        helper.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(status with { ConfigurationRevision = hash, RecoveryRequired = false })));
        var state = new SquidConfigurationStore(paths);
        await state.WriteAsync(new(remote, 1, 1, hash, null, operation), default);
        var restarted = new SquidGatewayService(helper, new SquidConfigurationStore(paths));
        var snapshot = (await restarted.GetConfigurationAsync(default))!;
        Check(snapshot.State.DesiredRevision == 1 && snapshot.State.PublishedRevision == 1 && snapshot.MatchesPublishedConfiguration,
            "Publication receipt and editor state must survive service recreation.");
        Check(SquidConfigurationRenderer.Preview(snapshot.State.Configuration).Configuration == rendered, "Persisted editor configuration changed.");
        helper.Result = new(false, Error: "squid.configuration.parse_failed");
        await state.WriteAsync(new(defaults, 2, 1, hash, "squid.configuration.parse_failed", Guid.NewGuid()), default);
        helper.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(status with { RecoveryRequired = false })));
        snapshot = (await restarted.GetConfigurationAsync(default))!;
        Check(snapshot.State.DesiredRevision == 2 && snapshot.State.PublishedRevision == 1
            && snapshot.State.LastProblemCode == "squid.configuration.parse_failed" && !snapshot.MatchesPublishedConfiguration,
            "Failed publication must retain the previous receipt and expose drift.");
        helper.Result = new(false);
        Check(await restarted.GetConfigurationAsync(default) is null, "Unavailable Helper must not yield a verified snapshot.");
        Directory.Delete(directory, recursive: true);
        await VerifyEndpointMetadataAsync();
        Console.WriteLine("Squid gateway configuration, injection, ACL ordering, wire and Helper boundary checks passed.");
    }

    /// <summary>
    /// A failed start must stay generic unless the host printed a diagnosable reason: claiming
    /// "address unavailable" for a daemon that died of an unreadable configuration would send the
    /// operator to the wrong field.
    /// </summary>
    private static void VerifyFailureClassification()
    {
        const string addressLine = "ERROR: commBind Cannot bind socket FD 10 to 192.168.1.4:3128: (99) Cannot assign requested address";
        Check(SquidFailureClassifier.Classify(addressLine) == SquidFailureClassifier.AddressUnavailable,
            "A bind rejection must become the listener-address diagnosis.");
        Check(SquidFailureClassifier.Classify("(98) Address already in use\nFATAL: Unable to open HTTP Socket") == SquidFailureClassifier.PortInUse,
            "An occupied port must beat the generic socket line Squid prints for both cases.");
        Check(SquidFailureClassifier.Classify("FATAL: Unable to open HTTP Socket") == SquidFailureClassifier.ProcessFailed,
            "The shared socket line alone proves nothing and must keep the generic code.");
        Check(SquidFailureClassifier.Classify("FATAL: Squid configuration error") == SquidFailureClassifier.ProcessFailed
            && SquidFailureClassifier.Classify(null) == SquidFailureClassifier.ProcessFailed
            && SquidFailureClassifier.Classify("  ") == SquidFailureClassifier.ProcessFailed,
            "Unrelated or empty output must never be classified as a bind problem.");
        Check(SquidFailureClassifier.AddressUnavailable == "squid.listener.address_unavailable"
            && SquidFailureClassifier.PortInUse == "squid.listener.port_in_use"
            && SquidFailureClassifier.ProcessFailed == "squid.process.failed",
            "Classifications are stable wire codes; the Helper spells the address code out itself and must match.");
    }

    private static void VerifyAccessControl()
    {
        var password = new SquidConfiguration { AccessMode = SquidAccessMode.Password, AllowedNetworks = [] };
        var preview = SquidConfigurationRenderer.Preview(password);
        Check(preview.Valid && preview.Configuration!.Contains("auth_param basic program /usr/lib/squid/basic_ncsa_auth /etc/squid/relaxkonos.passwd")
            && preview.Configuration.Contains("auth_param basic credentialsttl 1 seconds")
            && preview.Configuration.Contains("http_access allow rk_authenticated") && !preview.Configuration.Contains("rk_sources"),
            "Password-only mode must authenticate without an IP allowlist or unauthenticated grant.");
        var combined = SquidConfigurationRenderer.Preview(password with { AccessMode = SquidAccessMode.PasswordAndIpWhitelist, AllowedNetworks = ["192.168.1.8/32"] }).Configuration!;
        Check(combined.IndexOf("http_access deny !rk_sources", StringComparison.Ordinal) < combined.IndexOf("http_access allow rk_authenticated", StringComparison.Ordinal),
            "Combined mode must deny other sources before challenging for authentication.");
        var restricted = SquidConfigurationRenderer.Preview(password with { AllowedDomains = ["example.com"], DeniedDomains = ["blocked.example.com"] }).Configuration!;
        Check(restricted.IndexOf("http_access deny !rk_allowed", StringComparison.Ordinal) < restricted.IndexOf("http_access allow rk_authenticated", StringComparison.Ordinal)
            && restricted.IndexOf("http_access deny rk_denied", StringComparison.Ordinal) < restricted.IndexOf("http_access allow rk_authenticated", StringComparison.Ordinal),
            "Authentication must not bypass allowed or denied domains.");
        Check(!SquidConfigurationRenderer.Preview(password with { AccessMode = (SquidAccessMode)999 }).Valid
            && !SquidConfigurationRenderer.Preview(password with { AccessMode = SquidAccessMode.PasswordAndIpWhitelist }).Valid,
            "Unknown modes and combined mode without networks must fail closed.");
        Check(JsonSerializer.Serialize(password).Contains("\"password\""), "Access modes must use the current camel-case wire contract.");
        try { JsonSerializer.Deserialize<SquidConfiguration>("{}"); throw new Exception("Missing mode was accepted."); }
        catch (JsonException) { }
        var request = new SquidAccountMutation(SquidAccountAction.Create, "proxy-user", "test-only-Password!92");
        Check(SquidAccountValidation.Valid(request) && !request.ToString().Contains(request.Password!), "Account requests must validate and redact passwords from diagnostic strings.");
        foreach (var invalid in new[] { request with { Username = "user\nhttp_access allow all" }, request with { Password = "short" },
            request with { Password = "password\nvalue" }, request with { Username = "../admin" }, request with { Enabled = false },
            request with { Action = SquidAccountAction.Delete }, request with { Action = (SquidAccountAction)999 } })
            Check(!SquidAccountValidation.Valid(invalid), "Malformed account mutations must fail before queueing or privilege escalation.");
        var metadata = JsonSerializer.Serialize(new SquidAccount("proxy-user", true));
        Check(!metadata.Contains("Password", StringComparison.OrdinalIgnoreCase), "Account read contracts must not expose passwords or hashes.");
    }

    private static async Task VerifyEndpointMetadataAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var revokeAfter = 0;
        var login = new[] { "sub", "sid", "workspace_id", "device_id" }
            .Select(type => new Claim(type, Guid.NewGuid().ToString("D"))).ToArray();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", scheme => scheme.ClaimsIssuer = login[0].Value);
        builder.Services.AddAuthorization(options =>
        {
            foreach (var name in new[] { "ProxyRead", "ProxyManage" })
                options.AddPolicy(name, p => p.RequireAuthenticatedUser().RequireAssertion(_ => revokeAfter == 0 || --revokeAfter > 0));
        });
        builder.Services.Configure<RelaxKonOS.Server.Identity.JwtOptions>(options => options.Secret = new string('q', 48));
        var helper = new RecordingHelper();
        builder.Services.AddSingleton<IPrivilegedOperationTransport>(helper);
        builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase)));
        builder.Services.AddSingleton<SquidConfigurationStore>();
        builder.Services.AddScoped<SquidGatewayService>();
        var ids = new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.ProxyId };
        var module = ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory");
        builder.Services.AddSingleton(services => new ModuleResidencyCoordinator([new ProxyWorkRuntimeFactory()],
            ModuleResidencyOptions.Parse(builder.Configuration, ids, ids), services, module,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ModuleResidencyCoordinator>.Instance, residentWorkModuleIds: ids));
        builder.Services.AddSingleton<IProxyWorkLeaseSource, TestProxyWorkLeases>(); builder.Services.AddSingleton<ProxyOperationStore>();
        builder.Services.AddSingleton<RelaxKonOS.Server.Residency.IResidentModuleWorkLeaseSource, TestResidentBackgroundLeases>();
        builder.Services.AddSingleton<ProxyAuditStore>();
        var directory = Path.Combine(Path.GetTempPath(), "squid-route-check-" + Guid.NewGuid().ToString("N"));
        builder.Services.AddSingleton<IProxyPlatformPaths>(new TestProxyPaths(directory));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            if (context.User.Identity is ClaimsIdentity { IsAuthenticated: true } identity)
                identity.AddClaims(login);
            await next(context);
        });
        app.UseAuthorization();
        app.MapGatewayProxyEndpoints();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(10) };
        using (var anonymous = await client.GetAsync(GatewayProxyRoutes.Configuration))
            Check((int)anonymous.StatusCode == 401, "Anonymous maintenance read must be rejected.");
        client.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        Check((await InvokeAsync(GatewayProxyRoutes.Root + "/status", null)).Status == 404 &&
            (await InvokeAsync(GatewayProxyRoutes.Root + "/configuration/apply", new SquidConfiguration())).Status == 404,
            "A retired Squid HTTP endpoint still responds.");
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToArray();
        Check(endpoints.Length == 6 && endpoints.All(e => e.RoutePattern.RawText != GatewayProxyRoutes.Root + "/status"),
            "The retired status route must not be registered.");
        var expected = new SquidStatus(true, true, true, true, true, "revision", true, true);
        helper.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(expected)));
        var snapshot = await InvokeAsync(GatewayProxyRoutes.Configuration, null);
        Check(snapshot.Status == 200 && JsonSerializer.Deserialize<SquidConfigurationSnapshot>(snapshot.Body, RelaxKonOsJsonOptions.Default)?.Status == expected,
            "The maintenance snapshot must retain package recovery state.");
        revokeAfter = 3;
        Check(await InvokeAsync(GatewayProxyRoutes.Configuration, null) == (403, ""), "Late denial leaked a configuration snapshot.");
        foreach (var endpoint in endpoints)
        {
            var isStatus = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains("GET");
            var policy = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            Check(policy.Any(item => item.Policy == (isStatus ? "ProxyRead" : "ProxyManage")), "Gateway endpoint has an incorrect authorization boundary.");
        }
        var invalidPreview = await InvokeAsync(GatewayProxyRoutes.Preview, new SquidConfiguration { Port = 1 });
        Check(invalidPreview.Status == 200 && !JsonSerializer.Deserialize<SquidConfigurationPreview>(invalidPreview.Body, RelaxKonOsJsonOptions.Default)!.Valid,
            "Invalid previews must retain their structured HTTP 200 outcome for both clients.");
        helper.Result = new(false, Error: "squid.configuration.parse_failed", OutputBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes("native parse error")));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        helper.AwaitReply = token => { started.TrySetResult(); return release.Task.WaitAsync(token); };
        var validating = InvokeAsync(GatewayProxyRoutes.Validate, new SquidConfiguration());
        var coordinator = app.Services.GetRequiredService<ModuleResidencyCoordinator>();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // Helper entry may precede disposal of the short admission lease on the Kestrel thread.
            using var settling = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (coordinator.Describe(ServerModules.ProxyId) is { ActiveLeases: > 1 })
                await Task.Delay(10, settling.Token);
            Check(!validating.IsCompleted && coordinator.Describe(ServerModules.ProxyId) is { ActiveLeases: 1 },
                "Squid native validation must retain the management lease while the Helper response is pending.");
        }
        finally { release.TrySetResult(); }
        var native = await validating;
        helper.AwaitReply = null;
        using var draining = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (coordinator.Describe(ServerModules.ProxyId) is { ActiveLeases: > 0 })
            await Task.Delay(10, draining.Token);
        Check(coordinator.Describe(ServerModules.ProxyId) is { ActiveLeases: 0 },
            "Squid native validation must release the management lease after the response and scope cleanup.");
        Check(native.Status == 200 && JsonSerializer.Deserialize<SquidNativeValidation>(native.Body, RelaxKonOsJsonOptions.Default) is { Valid: false, Diagnostics: "native parse error" },
            "Native parse failure must preserve structured diagnostics for client editors.");
        helper.Result = new(true);
        Check(!endpoints.Any(e => e.RoutePattern.RawText == GatewayProxyRoutes.Root + "/configuration/apply"),
            "Legacy full-configuration apply route must be retired.");
        var operations = app.Services.GetRequiredService<ProxyOperationStore>();
        ProxyOperationDto? operation = null;
        var accountRequest = new SquidAccountMutation(SquidAccountAction.Create, "test-proxy", "test-only-Password!92");
        Check((await InvokeAsync(GatewayProxyRoutes.Accounts, accountRequest with { Password = "short" }, "invalid-account")).Status == 400,
            "Invalid account data must be rejected before queueing.");
        Check((await InvokeAsync(GatewayProxyRoutes.Accounts, accountRequest)).Status == 400,
            "Account mutations require an idempotency key.");
        revokeAfter = 3;
        Check(await InvokeAsync(GatewayProxyRoutes.Accounts, accountRequest, "account-create") == (403, "") &&
            !helper.Requests.Any(x => x.Operation == PrivilegedOperationKind.SquidAccountMutate),
            "Account command dispatched after admission denial.");
        revokeAfter = 4;
        Check(await InvokeAsync(GatewayProxyRoutes.Accounts, accountRequest, "account-create") == (403, ""),
            "Accepted account task leaked a receipt after access loss.");
        var created = await InvokeAsync(GatewayProxyRoutes.Accounts, accountRequest, "account-create");
        var replayAccount = await InvokeAsync(GatewayProxyRoutes.Accounts, accountRequest, "account-create");
        var changedPassword = await InvokeAsync(GatewayProxyRoutes.Accounts,
            accountRequest with { Password = "another-test-password" }, "account-create");
        Check(changedPassword.Status == 400 && changedPassword.Body.Contains("proxy.idempotency_conflict"),
            "A different password under the original key must conflict without a second mutation.");
        Check(created.Status == 202 && created.Body == replayAccount.Body && !created.Body.Contains(accountRequest.Password!),
            "Account retries return one operation without echoing the secret.");
        var accountId = JsonSerializer.Deserialize<ProxyOperationAcceptedDto>(created.Body, RelaxKonOsJsonOptions.Default)!.OperationId;
        for (var attempt = 0; attempt < 200; attempt++)
        {
            operation = await operations.GetAsync(accountId, default);
            if (operation?.State is ProxyOperationState.Succeeded or ProxyOperationState.Failed) break;
            await Task.Delay(10);
        }
        Check(operation?.State == ProxyOperationState.Succeeded, "Account creation must complete in the operation ledger.");
        var lifecycle = new SquidLifecycleRequest(SquidServiceAction.Stop);
        Check((await InvokeAsync(GatewayProxyRoutes.Lifecycle, lifecycle)).Status == 400, "Mutations require a request key.");
        revokeAfter = 3;
        Check(await InvokeAsync(GatewayProxyRoutes.Lifecycle, lifecycle, "same-key") == (403, "") &&
            !helper.Requests.Any(x => x.Operation == PrivilegedOperationKind.SquidTrackedLifecycle),
            "Lifecycle action dispatched after revocation.");
        revokeAfter = 4;
        Check(await InvokeAsync(GatewayProxyRoutes.Lifecycle, lifecycle, "same-key") == (403, ""),
            "Lifecycle acceptance leaked its receipt after revocation.");
        var first = await InvokeAsync(GatewayProxyRoutes.Lifecycle, lifecycle, "same-key");
        var second = await InvokeAsync(GatewayProxyRoutes.Lifecycle, lifecycle, "same-key");
        Check(first.Status == 202 && second.Status == 202 && first.Body == second.Body, "Replaying a request key must return the original operation.");
        var lifecycleId = JsonSerializer.Deserialize<ProxyOperationAcceptedDto>(first.Body, RelaxKonOsJsonOptions.Default)!.OperationId;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (await operations.GetAsync(lifecycleId, budget.Token) is { State: ProxyOperationState.Queued or ProxyOperationState.Running })
            await Task.Delay(10, budget.Token);
        Check((await operations.GetAsync(lifecycleId, budget.Token))?.State == ProxyOperationState.Succeeded &&
            helper.Requests.Count(x => x.Operation == PrivilegedOperationKind.SquidTrackedLifecycle) == 1,
            "Reauthorization must find the same completed lifecycle task.");
        Console.WriteLine("PASS Squid Kestrel anonymous 401, status and full apply 404, denied lifecycle receipt and single execution.");
        var changed = await InvokeAsync(GatewayProxyRoutes.Lifecycle, new SquidLifecycleRequest(SquidServiceAction.Restart), "same-key");
        Check(changed.Status == 400 && changed.Body.Contains(ProxyProblemCodes.IdempotencyConflict),
            "A reused key with changed lifecycle intent must be refused.");
        Check((await InvokeAsync(GatewayProxyRoutes.Lifecycle, new SquidLifecycleRequest((SquidServiceAction)6), "old-package-action")).Status == 400,
            "Package mutation is confined to the installation ledger.");
        Check(operation?.State == ProxyOperationState.Succeeded
            && helper.Requests.Count(x => x.Operation == PrivilegedOperationKind.SquidAccountMutate) == 1
            && helper.Requests.Any(x => x.SquidAccount?.Username == "test-proxy"), "Account creation must execute once through the closed Helper boundary.");
        helper.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new[] { new SquidAccount("test-proxy", true) })));
        revokeAfter = 3;
        Check(await InvokeAsync(GatewayProxyRoutes.Accounts, null) == (403, ""), "Late denial leaked account data.");
        Console.WriteLine("PASS Squid old status retired, maintenance recovery retained, account and lifecycle admission refused, accepted account replayed once.");
        var accountRead = await InvokeAsync(GatewayProxyRoutes.Accounts, null);
        Check(accountRead.Status == 200 && accountRead.Body.Contains("test-proxy") && !accountRead.Body.Contains("password", StringComparison.OrdinalIgnoreCase),
            "Account reads return metadata only.");
        await app.StopAsync();
        Directory.Delete(directory, recursive: true);

        async Task<(int Status, string Body)> InvokeAsync(string route, object? body, string? key = null)
        {
            using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, route);
            if (body != null) request.Content = JsonContent.Create(body, body.GetType(), options: RelaxKonOsJsonOptions.Default);
            if (key != null) request.Headers.Add("Idempotency-Key", key);
            using var response = await client.SendAsync(request);
            if ((int)response.StatusCode == 403)
                Check(response.Headers.CacheControl?.NoStore == true && response.Headers.Location == null && revokeAfter == 0,
                    "Squid revocation response leaked a location or cacheable data.");
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
        }
    }

    /// <summary>
    /// Clients decide whether the Squid entry exists from these strings alone, so the Server must
    /// advertise the gateway wherever it can answer the contract, and nowhere else.
    /// </summary>
    private static void VerifyGatewayCapabilityContract()
    {
        static ServerHostCapabilitiesDto Host(bool proxy) => new(
            Files: true, Terminal: true, Git: true, Metrics: true, Processes: true, Guardian: true,
            Docker: false, Firewall: false, FileServices: false, WebServer: false, Certificates: false,
            Tunnels: false, Proxy: proxy, PrivilegedOperations: false);

        var defaultModules = RelaxKonOS.Server.Startup.ServerModules.Create(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build()).Capabilities;
        var windows = ServerDescriptorFactory.Create(HostPlatformKind.Windows, new StubModeResolver(Host(proxy: true)),
            new EventAlertsOptions(), new UnavailableBackupRecoveryKey(), defaultModules);
        Check(windows.Capabilities.Contains(ServerCapabilities.GatewayProxy),
            "A Windows host answers the gateway contract with an unsupported status, so the capability must stay advertised; dropping it makes every client hide the application instead of explaining the host.");

        var unprivileged = ServerDescriptorFactory.Create(HostPlatformKind.Linux, new StubModeResolver(Host(proxy: false)),
            new EventAlertsOptions(), new UnavailableBackupRecoveryKey(), defaultModules);
        Check(!unprivileged.Capabilities.Contains(ServerCapabilities.GatewayProxy)
            && !unprivileged.Capabilities.Contains(ServerCapabilities.Proxy),
            "A Linux User Mode host has no privileged Helper and must not advertise the gateway at all.");
        Check(!windows.Capabilities.Contains(ServerCapabilities.PosixPermissions) && windows.Platform == HostPlatformKind.Windows,
            "The descriptor must keep reporting the requested platform rather than probing the executing host.");
    }

    private sealed class StubModeResolver(ServerHostCapabilitiesDto capabilities) : IServerModeResolver
    {
        public ServerMode Mode => ServerMode.System;
        public ServerCapabilitiesDto Describe() => new(Mode, new ServerExecutionIdentityDto(1000, "server", "/home/server"),
            new ServerListenerDto("loopback"), new ServerAuthenticationDto("hostAccount", "helper"), capabilities, []);
        public bool Supports(ServerHostFeature feature) => feature switch
        {
            ServerHostFeature.Proxy => capabilities.Proxy,
            ServerHostFeature.Firewall => capabilities.Firewall,
            ServerHostFeature.PrivilegedOperations => capabilities.PrivilegedOperations,
            ServerHostFeature.ApplicationDeployments => capabilities.ApplicationDeployments,
            _ => false,
        };
    }

    private sealed class UnavailableBackupRecoveryKey : RelaxKonOS.Server.BackupRecovery.IBackupRecoveryKeyProvider
    {
        public RelaxKonOS.Protocol.BackupRecovery.BackupRecoveryAvailabilityDto Availability { get; } = new(false);
        public RelaxKonOS.Server.BackupRecovery.BackupDataKeyEnvelope Wrap(Guid backupId, ReadOnlySpan<byte> dataKey) => throw new NotSupportedException();
        public byte[] Unwrap(Guid backupId, RelaxKonOS.Server.BackupRecovery.BackupDataKeyEnvelope envelope) => throw new NotSupportedException();
    }

    private static void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
    private sealed class RecordingHelper : IPrivilegedOperationTransport
    {
        public List<PrivilegedOperationRequest> Requests { get; } = [];
        public PrivilegedOperationResult Result { get; set; } = new(true);
        public Func<CancellationToken, Task>? AwaitReply { get; set; }
        public async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (AwaitReply is { } awaitReply) await awaitReply(cancellationToken);
            if (Result.Success && request is { Operation: PrivilegedOperationKind.SquidTrackedLifecycle,
                OperationId: { } id, SquidServiceAction: { } action })
                return new PrivilegedOperationResult(true, OutputBase64: Convert.ToBase64String(
                    JsonSerializer.SerializeToUtf8Bytes(new SquidLifecycleReceipt(id, action))));
            if (Result.Success && request is { Operation: PrivilegedOperationKind.SquidAccountMutate,
                OperationId: { } accountId, SquidAccountRequestIdentity: { } identity })
                return new PrivilegedOperationResult(true, OutputBase64: Convert.ToBase64String(
                    JsonSerializer.SerializeToUtf8Bytes(new SquidAccountReceipt(accountId, identity, null))));
            return Result;
        }
    }
}
