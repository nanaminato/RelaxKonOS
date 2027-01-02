using RelaxKonOS.PrivilegedHelper;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Settings;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Settings;
using RelaxKonOS.Server.SystemPerformance;
using RelaxKonOS.Protocol.SystemMonitor;

public static class HostElevationWireChecks
{
    public static async Task RunAsync()
    {
        var privileges = new TestHostAccountPrivilegeService { Level = HostAccountPrivilege.HostAdministrator };
        var mode = new UploadSessionChecks.SystemMode();
        var state = new HostElevationSessionState();
        var store = new HostElevationSessionStore(privileges, mode, state);
        var administrator = new Administrator();
        var method = "system";
        var rememberToken = false;
        var rememberedExpiry = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds().ToString();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var controller = true;
        var workspace = true;
        builder.Services.AddAuthorization(options => RelaxKonOS.Server.Startup.AuthenticationServiceRegistration.AddWorkspacePolicies(
            options, (_, control) => workspace && (!control || controller)));
        builder.Services.AddSingleton<IServerModeResolver>(mode);
        builder.Services.AddSingleton<IHostAccountPrivilegeService>(privileges);
        builder.Services.AddSingleton(state);
        builder.Services.AddScoped<IHostElevationSessionStore, HostElevationSessionStore>();
        builder.Services.AddSingleton<IHostAdministratorAuthenticator>(administrator);
        builder.Services.AddSingleton<IHostEnvironmentService, EnvironmentTargets>();
        builder.Services.AddSingleton<OwnerDeviceKeyService>();
        var processes = new ProcessReads();
        builder.Services.AddSingleton<IProcessService>(processes);
        builder.Services.AddSingleton<ISystemPerformanceWorkLeaseSource, TestSystemPerformanceWorkLeases>();
        builder.Services.AddSingleton<IPerformanceSampler>(_ => throw new NotSupportedException("Performance is outside this HTTP fixture."));
        builder.Services.ConfigureHttpJsonOptions(options =>
        { foreach (var converter in RelaxKonOsJsonOptions.Default.Converters) options.SerializerOptions.Converters.Add(converter); });
        await using var app = builder.Build();
        app.Use((context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("role", "controller"), new Claim("sub", "wire-user"), new Claim("jti", method + (rememberToken ? "-remembered-token" : "-token")), new Claim("name", "alice"),
                new Claim("amr", method),
                .. (rememberToken ? new[] { new Claim("sid", Guid.Parse("11111111-1111-1111-1111-111111111111").ToString()),
                    new Claim("security_version", "1"), new Claim("exp", rememberedExpiry) } : Array.Empty<Claim>())], "test"));
            return next(context);
        });
        app.UseAuthorization(); app.MapPrivilegedEndpoints(); app.MapSystemMonitorEndpoints(); await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
        async Task<bool> Grant(HostElevationRequest request, HttpStatusCode expected)
        {
            using var response = await http.PostAsJsonAsync(PrivilegedApiRoutes.Elevation, request, RelaxKonOsJsonOptions.Default);
            Assert(response.StatusCode == expected, "Unexpected elevation response: " + await response.Content.ReadAsStringAsync());
            return response.IsSuccessStatusCode;
        }
        var enable = new HostElevationRequest(HostElevationCapability.FirewallSetEnabled, "firewall:enabled:" + new string('A', 64));
        var defaults = new HostElevationRequest(HostElevationCapability.FirewallSetDefaults, "firewall:defaults:" + new string('B', 64));
        var rule = new HostElevationRequest(HostElevationCapability.FirewallRuleApply, "firewall:rule:" + new string('C', 64));
        var system = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "wire-user"),
            new Claim("jti", "system-token"), new Claim("amr", "system")], "test"));
        var alert = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
        var suppression = new RelaxKonOS.Protocol.EventAlerts.SuppressAlertRequest("计划维护", DateTimeOffset.FromUnixTimeSeconds(2000000000));
        var critical = new HostElevationRequest(HostElevationCapability.CriticalAlertSuppress, suppression.ElevationTarget(alert, 7));
        Assert(critical.Target == "event-alerts:suppress:5B1A9C0B41B3F057B76542C624118B05045D1DBB94BD4559233E01BFA94ACC84",
            "Suppression target differs from the mobile protocol.");
        Assert(!store.IsGranted(system, critical.Capability, critical.Target), "Admin bypassed alert review");
        await Grant(critical with { Target = critical.Target.ToLowerInvariant() }, HttpStatusCode.BadRequest);
        await Grant(critical, HttpStatusCode.OK);
        Assert(store.IsGranted(system, critical.Capability, critical.Target) &&
            !store.IsGranted(system, critical.Capability, suppression.ElevationTarget(alert, 8)) &&
            !store.IsGranted(system, critical.Capability, suppression.ElevationTarget(Guid.NewGuid(), 7)) &&
            !store.IsGranted(system, critical.Capability, (suppression with { Reason = "other" }).ElevationTarget(alert, 7)) &&
            !store.IsGranted(system, critical.Capability, (suppression with { ExpiresAt = suppression.ExpiresAt.AddSeconds(1) }).ElevationTarget(alert, 7)),
            "Critical suppression crossed alert, version, reason or expiry.");
        Console.WriteLine("PASS critical suppression grant binds the reviewed alert, version, expiry and UTF-8 reason.");
        Assert(!store.IsGranted(system, enable.Capability, enable.Target), "Admin bypassed review target");
        var leaf = Guid.NewGuid();
        var deletion = new RelaxKonOS.Protocol.Certificates.DeleteCertificateRequest(true, new string('A', 64));
        var removeLeaf = new HostElevationRequest(HostElevationCapability.CertificateDelete, deletion.ElevationTarget(leaf));
        Assert(!store.IsGranted(system, removeLeaf.Capability, removeLeaf.Target), "Admin bypassed certificate review");
        await Grant(removeLeaf with { Target = $"certificates/{leaf:D}/delete" }, HttpStatusCode.BadRequest);
        await Grant(removeLeaf with { Target = removeLeaf.Target.ToLowerInvariant() }, HttpStatusCode.BadRequest);
        await Grant(removeLeaf, HttpStatusCode.OK);
        Assert(store.IsGranted(system, removeLeaf.Capability, removeLeaf.Target)
            && !store.IsGranted(system, removeLeaf.Capability, deletion.ElevationTarget(Guid.NewGuid()))
            && !store.IsGranted(system, removeLeaf.Capability, removeLeaf.Target.Replace(new string('A', 64), new string('B', 64))),
            "Certificate grant crossed a review or leaf boundary");
        var plan = $"uplan-{Guid.NewGuid():N}";
        var uninstallLeaf = removeLeaf with { Target = $"certificates/{leaf:D}/uninstall/{plan}/{deletion.ExpectedRevision}" };
        Assert(!store.IsGranted(system, uninstallLeaf.Capability, uninstallLeaf.Target),
            "An online deletion grant authorized uninstall of the same reviewed material.");
        await Grant(uninstallLeaf with { Target = uninstallLeaf.Target.Replace(plan, "unplanned") }, HttpStatusCode.BadRequest);
        await Grant(uninstallLeaf, HttpStatusCode.OK);
        Assert(store.IsGranted(system, uninstallLeaf.Capability, uninstallLeaf.Target) &&
            !store.IsGranted(system, uninstallLeaf.Capability, uninstallLeaf.Target.Replace(plan, $"uplan-{Guid.NewGuid():N}")),
            "An uninstall grant authorized a different plan for the same material.");
        var compose = new HostElevationRequest(HostElevationCapability.DockerComposeDeploy, "docker:compose:" + new string('D', 64));
        Assert(!store.IsGranted(system, compose.Capability, compose.Target), "Admin bypassed Compose review target");
        await Grant(compose with { Target = rule.Target }, HttpStatusCode.BadRequest);
        var access = new RelaxKonOS.Protocol.Tunnels.GrantFrpcAccessRequest(Guid.NewGuid(), Guid.NewGuid(),
            "bind", DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(), true);
        var frpc = new HostElevationRequest(HostElevationCapability.FrpcInstanceAccess, access.ElevationTarget());
        Assert(!store.IsGranted(system, frpc.Capability, frpc.Target), "Admin bypassed FRPC target");
        await Grant(frpc with { Target = frpc.Target.Replace("/bind/", "/stop/") }, HttpStatusCode.BadRequest);
        await Grant(frpc, HttpStatusCode.OK);
        Assert(store.IsGranted(system, frpc.Capability, frpc.Target) &&
            !store.IsGranted(system, frpc.Capability, (access with { Access = "read" }).ElevationTarget()) &&
            !store.IsGranted(system, frpc.Capability, (access with { Expires = access.Expires + 1 }).ElevationTarget()) &&
            !store.IsGranted(system, frpc.Capability, (access with { ServiceId = Guid.NewGuid() }).ElevationTarget()),
            "FRPC grant scope mismatch");
        await Grant(compose, HttpStatusCode.OK);
        Assert(store.IsGranted(system, compose.Capability, compose.Target) &&
            !store.IsGranted(system, compose.Capability, "docker:compose:" + new string('E', 64)),
            "Compose approval crossed operations");
        await Grant(enable with { Target = defaults.Target }, HttpStatusCode.BadRequest);
        await Grant(defaults with { Target = rule.Target }, HttpStatusCode.BadRequest);
        await Grant(enable, HttpStatusCode.OK);
        Assert(store.IsGranted(system, enable.Capability, enable.Target) &&
            !store.IsGranted(system, defaults.Capability, defaults.Target) &&
            !store.IsGranted(system, enable.Capability, "firewall:enabled:" + new string('B', 64)),
            "Automatic grant crossed review or action boundaries");
        var request = new HostElevationRequest(HostElevationCapability.HostEnvironmentChange, "host/environment/machine");
        await Grant(request, HttpStatusCode.OK);
        Assert(administrator.Calls == 0, "System administrator must not be challenged again");
        privileges.Level = HostAccountPrivilege.StandardUser;
        Assert(!store.IsGranted(system, enable.Capability, enable.Target), "Revoked firewall administrator retained grant");
        Assert(!store.IsGranted(system, compose.Capability, compose.Target), "Revoked Compose administrator retained grant");
        Assert(!store.IsGranted(system, removeLeaf.Capability, removeLeaf.Target), "Revoked certificate administrator retained grant");
        await Grant(request, HttpStatusCode.Forbidden);
        Assert(administrator.Calls == 1, "Revocation must be checked before reusing automatic authorization");
        privileges.Level = HostAccountPrivilege.HostAdministrator; method = "alias";
        await Grant(request, HttpStatusCode.Forbidden);
        await Grant(request with { AdministratorUsername = "alice", Password = "test-password" }, HttpStatusCode.OK);
        Assert(administrator.Calls == 3, "Alias requires explicit administrator credentials");
        // Manual machine grants must never authorize the user's store, or a different capability.
        if (OperatingSystem.IsWindows())
        {
            await Grant(request with { Target = "host/environment/user/owned-sid" }, HttpStatusCode.OK);
            Assert(administrator.Calls == 3, "Own Windows environment must not need administrator credentials");
        }
        await Grant(new(HostElevationCapability.HostIdentityChange, "host/identity"), HttpStatusCode.Forbidden);
        await Grant(request with { Target = "host/environment/user/another-sid" }, HttpStatusCode.Forbidden);
        await Grant(new(HostElevationCapability.FileRead, Path.GetFullPath("test")), HttpStatusCode.BadRequest);
        var selfSignedRequest = new HostElevationRequest(HostElevationCapability.CertificateCreateSelfSigned, "certificates/self-signed");
        await Grant(selfSignedRequest, HttpStatusCode.Forbidden);
        await Grant(selfSignedRequest with { AdministratorUsername = "alice", Password = "test-password" }, HttpStatusCode.OK);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "wire-user"), new Claim("jti", "alias-token"), new Claim("amr", "alias")], "test"));
        Assert(store.IsGranted(principal, HostElevationCapability.CertificateCreateSelfSigned, "certificates/self-signed"), "Certificate creation grant was not recognized");
        Assert(!store.IsGranted(principal, HostElevationCapability.CertificateCreateSelfSigned, "certificates/other"), "Certificate grant crossed targets");
        Assert(!store.IsGranted(principal, HostElevationCapability.NginxConfigurationWrite, "certificates/self-signed"), "Certificate grant crossed capabilities");
        var certificateTarget = $"certificates/{Guid.NewGuid():D}/server-https";
        var replacement = new HostElevationRequest(HostElevationCapability.CertificateReplaceServerHttps, certificateTarget);
        await Grant(replacement, HttpStatusCode.Forbidden);
        await Grant(replacement with { AdministratorUsername = "alice", Password = "test-password" }, HttpStatusCode.OK);
        Assert(store.IsGranted(principal, HostElevationCapability.CertificateReplaceServerHttps, certificateTarget), "Server HTTPS grant was not recognized");
        Assert(!store.IsGranted(principal, HostElevationCapability.CertificateReplaceServerHttps, $"certificates/{Guid.NewGuid():D}/server-https"), "Server HTTPS grant crossed certificate targets");
        Assert(!store.IsGranted(principal, HostElevationCapability.CertificateCreateSelfSigned, certificateTarget), "Server HTTPS grant crossed capabilities");
        method = "system"; privileges.Level = HostAccountPrivilege.HostAdministrator;
        var processGrant = new HostElevationRequest(HostElevationCapability.ProcessManage, "host/processes");
        var authenticationCalls = administrator.Calls;
        await Grant(processGrant, HttpStatusCode.OK);
        Assert(administrator.Calls == authenticationCalls, "Already authenticated administrator enters process mode without another password");
        using (var ordinary = await http.GetAsync(SystemMonitorApiRoutes.ProcessQuery))
            Assert(ordinary.IsSuccessStatusCode && !processes.LastElevated, "Ordinary request remains ordinary even for an administrator");
        var beforeLegacy = processes.Calls;
        foreach (var (query, json) in new[]
        {
            ("", "{}"),
            ("", """{"expectedStartTime":"2026-10-01T00:00:00Z"}"""),
            ("", """{"expectedStartTime":"0001-01-01T00:00:00Z","elevated":false}"""),
            ("", """{"expectedStartTime":"2026-10-01T00:00:00Z","elevated":false,"force":true}"""),
            ("?force=true", """{"expectedStartTime":"2026-10-01T00:00:00Z","elevated":false}""")
        })
        {
            using var legacy = new HttpRequestMessage(HttpMethod.Delete, SystemMonitorApiRoutes.ProcessKill.Replace("{id}", "42") + query)
            { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
            using var refused = await http.SendAsync(legacy);
            Assert(refused.StatusCode == HttpStatusCode.BadRequest && processes.Calls == beforeLegacy,
                "Unreviewed legacy process request reached the service.");
        }
        using (var exact = new HttpRequestMessage(HttpMethod.Delete, SystemMonitorApiRoutes.ProcessKill.Replace("{id}", "42"))
            { Content = JsonContent.Create(new TerminateProcessRequest(DateTimeOffset.UtcNow, false), options: RelaxKonOsJsonOptions.Default) })
        using (var accepted = await http.SendAsync(exact))
            Assert(accepted.IsSuccessStatusCode && processes.Calls == beforeLegacy + 1 && !processes.LastElevated,
                "Current process instance request did not reach the test service exactly once.");
        Console.WriteLine("PASS process DELETE rejects PID-only, missing mode, zero time, force field and force query; current contract dispatched once.");
        controller = false;
        var beforeHandoff = processes.Calls;
        using (var observerRead = await http.GetAsync(SystemMonitorApiRoutes.ProcessQuery))
            Assert(observerRead.IsSuccessStatusCode && processes.Calls == beforeHandoff + 1, "Ordinary process observation survives handoff");
        using (var elevatedRead = await http.GetAsync(SystemMonitorApiRoutes.ProcessQuery + "?Elevated=True"))
            Assert(elevatedRead.StatusCode == HttpStatusCode.Forbidden, "Lost control blocks elevated query despite grant");
        using (var elevatedIcon = await http.GetAsync(SystemMonitorApiRoutes.ProcessIcon.Replace("{id}", "42") + "?startTime=2026-10-01T00:00:00Z&elevated=true"))
            Assert(elevatedIcon.StatusCode == HttpStatusCode.Forbidden, "Lost control blocks elevated icon despite grant");
        foreach (var elevatedMode in new[] { false, true })
        {
            using var blockedKill = new HttpRequestMessage(HttpMethod.Delete, SystemMonitorApiRoutes.ProcessKill.Replace("{id}", "42"))
            { Content = JsonContent.Create(new TerminateProcessRequest(DateTimeOffset.UtcNow, elevatedMode), options: RelaxKonOsJsonOptions.Default) };
            using var denied = await http.SendAsync(blockedKill);
            Assert(denied.StatusCode == HttpStatusCode.Forbidden && processes.Calls == beforeHandoff + 1,
                "Control handoff reached process management");
        }
        controller = true;
        processes.OnQuery = () => workspace = false;
        using (var late = await http.GetAsync(SystemMonitorApiRoutes.ProcessQuery))
            Assert(late.StatusCode == HttpStatusCode.Forbidden && (await late.Content.ReadAsByteArrayAsync()).Length == 0,
                "Late process page exposed after workspace loss");
        processes.OnQuery = null;
        workspace = true;
        Console.WriteLine("PASS process response withheld after workspace revocation during query.");
        Console.WriteLine("PASS process controller handoff preserves ordinary read, blocks privileged query, icon and both termination modes.");
        using (var elevated = await http.GetAsync(SystemMonitorApiRoutes.ProcessQuery + "?elevated=true"))
            Assert(elevated.IsSuccessStatusCode && processes.LastElevated, "Authorized process query selects the helper context");
        privileges.Level = HostAccountPrivilege.StandardUser;
        var reads = processes.Calls;
        using (var revoked = await http.GetAsync(SystemMonitorApiRoutes.ProcessQuery + "?elevated=true"))
            Assert(revoked.StatusCode == HttpStatusCode.Forbidden && processes.Calls == reads, "Revoked admin cannot read a cached privileged snapshot");
        using (var icon = await http.GetAsync(SystemMonitorApiRoutes.ProcessIcon.Replace("{id}", "42") + "?startTime=2026-10-01T00:00:00Z&elevated=true"))
            Assert(icon.StatusCode == HttpStatusCode.Forbidden && processes.Calls == reads, "Privileged icon is authorized before lookup");
        using (var terminationRequest = new HttpRequestMessage(HttpMethod.Delete, SystemMonitorApiRoutes.ProcessKill.Replace("{id}", "42"))
            { Content = JsonContent.Create(new TerminateProcessRequest(DateTimeOffset.UtcNow, true), options: RelaxKonOsJsonOptions.Default) })
        using (var terminate = await http.SendAsync(terminationRequest))
            Assert(terminate.StatusCode == HttpStatusCode.Forbidden && processes.Calls == reads, "Unapproved termination never reaches the process service");
        await Grant(processGrant, HttpStatusCode.Forbidden);
        await Grant(processGrant with { AdministratorUsername = "alice", Password = "test-password" }, HttpStatusCode.OK);
        using (var authorized = await http.GetAsync(SystemMonitorApiRoutes.ProcessQuery + "?elevated=true"))
            Assert(authorized.IsSuccessStatusCode && processes.LastElevated, "Ordinary user enters administrator mode after exact process grant");
        await Grant(processGrant with { Target = "host/other" }, HttpStatusCode.BadRequest);
        method = "alias";
        using (var otherToken = await http.GetAsync(SystemMonitorApiRoutes.ProcessQuery + "?elevated=true"))
            Assert(otherToken.StatusCode == HttpStatusCode.Forbidden, "Process elevation cannot cross access-token identities");
        rememberToken = true;
        var beforeRemember = administrator.Calls;
        await Grant(selfSignedRequest, HttpStatusCode.Forbidden);
        await Grant(selfSignedRequest with { AdministratorUsername = "alice", Password = "test-password" }, HttpStatusCode.OK);
        var afterRemember = administrator.Calls;
        var rememberedUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "wire-user"),
            new Claim("jti", "alias-remembered-token"), new Claim("amr", "alias"),
            new Claim("sid", "11111111-1111-1111-1111-111111111111"), new Claim("security_version", "1"),
            new Claim("exp", rememberedExpiry)], "test"));
        Assert(!store.IsGranted(rememberedUser, defaults.Capability, defaults.Target), "Session skipped policy grant");
        await Grant(defaults, HttpStatusCode.OK);
        Assert(store.IsGranted(rememberedUser, defaults.Capability, defaults.Target) &&
            !store.IsGranted(rememberedUser, rule.Capability, rule.Target) && administrator.Calls == afterRemember,
            "Remembered verification crossed firewall targets or required a redundant password");
        Assert(afterRemember == beforeRemember + 2, "Remembered mode still requires a successful first administrator verification");
        await Grant(processGrant, HttpStatusCode.OK);
        using (var rememberedProcess = await http.GetAsync(SystemMonitorApiRoutes.ProcessQuery + "?elevated=true"))
            Assert(rememberedProcess.IsSuccessStatusCode && administrator.Calls == afterRemember,
                "Same token reuses administrator verification across capabilities without a second password");
        await Grant(processGrant with { Target = "host/other" }, HttpStatusCode.BadRequest);
        await Grant(request with { Target = "host/environment/user/another-sid" }, HttpStatusCode.Forbidden);
        Console.WriteLine("Host elevation HTTP checks passed: administrator revalidation, alias challenge, exact grants and target ownership.");
    }

    private static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private sealed class ProcessReads : IProcessService
    {
        public int Calls { get; private set; }
        public bool LastElevated { get; private set; }
        internal Action? OnQuery;
        public Task<ProcessPageDto> QueryAsync(int page, int pageSize, string? filter, string? sort, bool descending,
            bool elevated = false, CancellationToken cancellationToken = default)
        { Calls++; LastElevated = elevated; OnQuery?.Invoke(); return Task.FromResult(new ProcessPageDto([], 0, DateTimeOffset.UtcNow)); }
        public Task<ProcessIconContent?> GetIconAsync(int id, DateTimeOffset time, bool elevated = false, CancellationToken cancellationToken = default)
        { Calls++; LastElevated = elevated; return Task.FromResult<ProcessIconContent?>(null); }
        public Task<KillProcessResultDto> KillAsync(int id, DateTimeOffset time, bool elevated = false, CancellationToken cancellationToken = default)
        { Calls++; LastElevated = elevated; return Task.FromResult(new KillProcessResultDto(false, false, "process.not_found", null)); }
    }
    private sealed class Administrator : IHostAdministratorAuthenticator
    {
        public int Calls { get; private set; }
        public HostAdministratorAuthenticationResult Authenticate(string current, string? account, string? password)
        {
            Calls++;
            return account == "alice" && password == "test-password" ? new(true, "", "linux-pam-administrator", "fixture:alice")
                : new(false, "elevation-password-required", "none", null);
        }
    }
    private sealed class EnvironmentTargets : IHostEnvironmentService
    {
        public SettingsTarget ResolveTarget(ClaimsPrincipal principal, SettingsScope scope) => scope == SettingsScope.HostMachine
            ? new("host/environment/machine", scope) : new("host/environment/user/owned-sid", scope, "owned-sid");
        public void RequireGrant(ClaimsPrincipal principal, SettingsTarget target, HostElevationCapability capability) => throw new NotSupportedException();
        public Task<HostEnvironmentSnapshot> ReadAsync(ClaimsPrincipal principal, SettingsScope scope, CancellationToken ct) => throw new NotSupportedException();
        public Task<PrivilegedEnvironmentState> ReadRawAsync(ClaimsPrincipal principal, SettingsTarget target, CancellationToken ct) => throw new NotSupportedException();
        public Task<PrivilegedOperationResult> ApplyAsync(ClaimsPrincipal principal, SettingsTarget target, EnvironmentChangeSet change, string revision, Guid id, CancellationToken ct) => throw new NotSupportedException();
    }
}
