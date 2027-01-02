using RelaxKonOS.ServerModule.Abstractions;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Residency;

internal static class ModuleManagementHttpChecks
{
    private sealed class UnusedHostWorkSource : IResidentModuleWorkLeaseSource
    {
        public ValueTask<IModuleWorkLease> AcquireAsync(string moduleId, CancellationToken ct = default) =>
            throw new InvalidOperationException("This HTTP management fixture has no configured ModuleHost.");
    }
    internal static async Task RunAsync(Action<bool, string> check)
    {
        check(!ServerModuleManagementEndpoints.CanManage(new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("role", "controller")]))), "unauthenticated controller claims cannot manage modules");
        check(ServerModuleManagementEndpoints.CanManage(new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("role", "controller")], "test")))
            && ServerModuleManagementEndpoints.CanManage(new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.Role, "controller")], "test"))),
            "raw and mapped authenticated controller roles need no module administrator configuration");
        var root = Path.Combine(AppContext.BaseDirectory, "test-data", "management-http-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ModuleManagement:Authority"] = "managed",
            });
            using var store = new ModuleManagementStore(builder.Configuration, root);
            var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(store.DesiredIds);
            builder.Services.AddSingleton(store);
            builder.Services.AddSingleton<ModuleManagementExecutor>();
            builder.Services.AddHostedService(services => services.GetRequiredService<ModuleManagementExecutor>());
            builder.Services.AddSingleton(modules);
            builder.Services.AddSingleton(ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
            builder.Services.AddSingleton(new ModuleHostSupervisor(builder.Environment, builder.Configuration,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<ModuleHostSupervisor>.Instance, new UnusedHostWorkSource()));
            builder.Services.AddAuthentication("module-test").AddScheme<AuthenticationSchemeOptions, ModuleTestAuthentication>("module-test", _ => { });
            builder.Services.AddAuthorization(options => options.AddPolicy(ServerModuleManagementEndpoints.ManagePolicy,
                policy => policy.RequireAuthenticatedUser().RequireAssertion(context => ServerModuleManagementEndpoints.CanManage(context.User))));
            await using var app = builder.Build();
            app.UseAuthentication(); app.UseAuthorization();
            app.MapServerModuleManagementEndpoints();
            app.Urls.Add("http://127.0.0.1:0");
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            var detail = ServerModuleManagementRoutes.Detail.Replace("{moduleId}", RelaxKonOS.Server.Startup.ServerModules.GitId);
            var installationId = Guid.NewGuid();
            var dependencyRoute = ServerModuleManagementRoutes.DesktopDependencies + "/" + installationId.ToString("D");
            var dependency = new ServerDesktopDependencyRequest(store.ServiceId, "fixture.editor", [RelaxKonOS.Server.Startup.ServerModules.GitId]);
            check((await client.PutAsJsonAsync(dependencyRoute, dependency)).StatusCode == HttpStatusCode.Unauthorized,
                "desktop dependency registration requires authentication");
            var receiptRoute = ServerModuleManagementRoutes.PackageOperation.Replace("{operationId:guid}", Guid.NewGuid().ToString("D"));
            check((await client.GetAsync(detail)).StatusCode == HttpStatusCode.Unauthorized, "module detail rejects unauthenticated requests");
            check((await client.GetAsync(ServerModuleManagementRoutes.InstalledPackages)).StatusCode == HttpStatusCode.Unauthorized
                && (await client.GetAsync(ServerModuleManagementRoutes.PackageOperations)).StatusCode == HttpStatusCode.Unauthorized
                && (await client.GetAsync(receiptRoute)).StatusCode == HttpStatusCode.Unauthorized
                && (await client.PostAsync(ServerModuleManagementRoutes.PackageUpload, new ByteArrayContent([]))).StatusCode == HttpStatusCode.Unauthorized
                && (await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackageInstall,
                    new ServerModulePackageInstallRequest("official", "release-1", Guid.NewGuid().ToString("N")))).StatusCode == HttpStatusCode.Unauthorized
                && (await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackagePlans,
                    new ServerModulePackageInstallRequest("official", "release-1", Guid.NewGuid().ToString("N")))).StatusCode == HttpStatusCode.Unauthorized
                && (await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackageRollback,
                    new ServerModulePackageRollbackRequest(RelaxKonOS.Server.Startup.ServerModules.GitId, "9.9.9"))).StatusCode == HttpStatusCode.Unauthorized
                && (await client.GetAsync(ServerModuleManagementRoutes.ModuleStoreSearch)).StatusCode == HttpStatusCode.Unauthorized
                && (await client.GetAsync(ServerModuleManagementRoutes.ModuleStoreSources)).StatusCode == HttpStatusCode.Unauthorized
                && (await client.PostAsJsonAsync(ServerModuleManagementRoutes.ModuleStoreDownload,
                    new ServerModuleStoreDownloadRequest("official", "release-1"))).StatusCode == HttpStatusCode.Unauthorized
                && (await client.PostAsJsonAsync(ServerModuleManagementRoutes.ModuleStoreRefresh,
                    new ServerModuleCatalogRefreshRequest("official", "uninitialized", "refresh-1", null))).StatusCode == HttpStatusCode.Unauthorized
                && (await client.GetAsync(ServerModuleManagementRoutes.ModuleHealth)).StatusCode == HttpStatusCode.Unauthorized
                && (await client.GetAsync(ServerModuleManagementRoutes.ModuleHosts)).StatusCode == HttpStatusCode.Unauthorized
                && (await client.GetAsync(ServerModuleManagementRoutes.ModuleHostProxy.Replace("{moduleId}", "fixture-host")
                    .Replace("{**path}", "hello"))).StatusCode == HttpStatusCode.Unauthorized,
                "module package read and write APIs reject unauthenticated requests");
            client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Observer);
            using var forbiddenReceipt = await client.GetAsync(receiptRoute);
            check(forbiddenReceipt.StatusCode == HttpStatusCode.Forbidden,
                "individual package receipts require module management permission");
            var observer = await client.GetFromJsonAsync<ServerModuleDto>(detail, RelaxKonOsJsonOptions.Default);
            check(observer?.AllowedActions?.All(x => !x.Allowed && x.BlockedBy.Any(reason => reason.ProblemCode == "module-forbidden")) == true,
                "ordinary module readers receive explicit forbidden action admissions");
            var target = store.DesiredIds.Where(id => id != RelaxKonOS.Server.Startup.ServerModules.GitId).Order(StringComparer.Ordinal).ToArray();
            var request = new ServerModulePlanRequest(store.ServiceId, ServerModuleAction.Disable, [RelaxKonOS.Server.Startup.ServerModules.GitId], target, store.Revision, "http-one");
            check((await client.PostAsJsonAsync(ServerModuleManagementRoutes.Plans, request)).StatusCode == HttpStatusCode.Forbidden,
                "global module changes require the existing controller role");
            check((await client.PutAsJsonAsync(dependencyRoute, dependency)).StatusCode == HttpStatusCode.Forbidden,
                "desktop dependency registration requires the existing controller role");
            client.DefaultRequestHeaders.Remove("test-user"); client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
            using (var wrongServer = await client.PutAsJsonAsync(dependencyRoute, dependency with { ServiceId = "other" }))
                check(wrongServer.StatusCode == HttpStatusCode.Conflict, "desktop dependency registration binds the service identity");
            using (var registered = await client.PutAsJsonAsync(dependencyRoute, dependency))
                check(await registered.Content.ReadFromJsonAsync<ServerDesktopDependencyReceipt>(RelaxKonOsJsonOptions.Default)
                    == new ServerDesktopDependencyReceipt(store.ServiceId, installationId),
                    "the authorized desktop dependency registration returns a bound receipt");
            client.DefaultRequestHeaders.Remove("test-user"); client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.SecondAdmin);
            var releaseRoute = dependencyRoute + "?serviceId=" + store.ServiceId;
            check((await client.DeleteAsync(releaseRoute)).IsSuccessStatusCode,
                "a different controller can only release records under its own identity");
            using (var blocked = await client.PostAsJsonAsync(ServerModuleManagementRoutes.Plans,
                request with { IdempotencyKey = "desktop-claim" }, RelaxKonOsJsonOptions.Default))
            {
                var blockedPlan = await blocked.Content.ReadFromJsonAsync<ServerModulePlanDto>(RelaxKonOsJsonOptions.Default);
                check(blockedPlan?.BlockedBy.Any(item => item.ProblemCode == "module-desktop-dependency-blocked") == true,
                    "a separate controller is blocked by the registered desktop dependency");
            }
            client.DefaultRequestHeaders.Remove("test-user"); client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
            check((await client.DeleteAsync(releaseRoute)).IsSuccessStatusCode,
                "the owning controller can release its desktop dependency");
            var installedPackages = await client.GetFromJsonAsync<ServerInstalledModulePageDto>(ServerModuleManagementRoutes.InstalledPackages, RelaxKonOsJsonOptions.Default);
            var packageOperations = await client.GetFromJsonAsync<ServerPackageOperationPageDto>(ServerModuleManagementRoutes.PackageOperations, RelaxKonOsJsonOptions.Default);
            var packageVersions = await client.GetFromJsonAsync<ServerInstalledModulePageDto>(
                ServerModuleManagementRoutes.PackageVersions.Replace("{moduleId}", RelaxKonOS.Server.Startup.ServerModules.GitId), RelaxKonOsJsonOptions.Default);
            var storeSearch = await client.GetFromJsonAsync<ServerModuleStorePageDto>(
                ServerModuleManagementRoutes.ModuleStoreSearch, RelaxKonOsJsonOptions.Default);
            var storeSources = await client.GetFromJsonAsync<ServerModuleStoreSourcePageDto>(
                ServerModuleManagementRoutes.ModuleStoreSources, RelaxKonOsJsonOptions.Default);
            var health = await client.GetFromJsonAsync<ServerModuleHealthPageDto>(
                ServerModuleManagementRoutes.ModuleHealth, RelaxKonOsJsonOptions.Default);
            check(installedPackages?.Items.Count == 0 && packageOperations?.Items.Count == 0 && packageVersions?.Items.Count == 0
                && storeSearch?.Items.Count == 0 && storeSources?.Sources.Count == 0,
                "module package and store read APIs expose empty facts without inventing an installable release");
            check(health?.Healthy == true && health.Modules.Count > 0
                && health.Modules.All(module => module.Status == "host"),
                "module health reports the compiled Host set as healthy");
            var hosts = await client.GetFromJsonAsync<ServerModuleHostPageDto>(
                ServerModuleManagementRoutes.ModuleHosts, RelaxKonOsJsonOptions.Default);
            check(hosts?.Hosts.Count == 0, "ModuleHost supervisor exposes no host when none is configured");
            check((await client.GetAsync(ServerModuleManagementRoutes.ModuleHostProxy.Replace("{moduleId}", "fixture-host")
                .Replace("{**path}", "hello"))).StatusCode == HttpStatusCode.NotFound,
                "ModuleHost proxy rejects an unknown isolated module");
            check((await client.PostAsJsonAsync(ServerModuleManagementRoutes.ModuleStoreRefresh,
                    new ServerModuleCatalogRefreshRequest("official", "uninitialized", "refresh-1", null)))
                .StatusCode == HttpStatusCode.BadRequest,
                "catalog refresh rejects a source without a configured HTTPS URI before fetching");
            check((await client.PostAsync(ServerModuleManagementRoutes.PackageUpload, new ByteArrayContent([]))).StatusCode == HttpStatusCode.BadRequest,
                "module package upload rejects an empty body before creating an install candidate");
            check((await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackagePlans,
                    new ServerModulePackageInstallRequest("official", "release-1", Guid.NewGuid().ToString("N")))).StatusCode == HttpStatusCode.NotFound
                && (await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackageRollback,
                    new ServerModulePackageRollbackRequest(RelaxKonOS.Server.Startup.ServerModules.GitId, "9.9.9"))).StatusCode == HttpStatusCode.NotFound,
                "package plan and rollback reject missing uploads or uninstalled modules without mutating state");
            var response = await client.PostAsJsonAsync(ServerModuleManagementRoutes.Plans, request, RelaxKonOsJsonOptions.Default);
            response.EnsureSuccessStatusCode();
            var plan = (await response.Content.ReadFromJsonAsync<ServerModulePlanDto>(RelaxKonOsJsonOptions.Default))!;
            check(plan.BlockedBy.Count == 0, "HTTP module preview binds a valid exact set");
            var apply = ServerModuleManagementRoutes.Apply.Replace("{planId:guid}", plan.PlanId.ToString());
            var applied = await client.PostAsync(apply, null); applied.EnsureSuccessStatusCode();
            var operation = (await applied.Content.ReadFromJsonAsync<ServerModuleOperationDto>(RelaxKonOsJsonOptions.Default))!;
            var current = (await client.GetFromJsonAsync<ServerModuleDto>(detail, RelaxKonOsJsonOptions.Default))!;
            check(operation.State == ServerModuleOperationState.AwaitingRestart && current.EffectiveEnabled && !current.DesiredEnabled
                && current.RestartRequired && current.PendingOperationId == operation.OperationId,
                "HTTP apply retains effective routes and reports pending restart with original operation");
            var receipt = await client.GetFromJsonAsync<ServerModuleOperationDto>(ServerModuleManagementRoutes.Operation.Replace("{operationId:guid}", operation.OperationId.ToString()), RelaxKonOsJsonOptions.Default);
            check(receipt?.OperationId == operation.OperationId, "HTTP operation query returns the durable original receipt");
            var status = await client.GetFromJsonAsync<ServerModulePlanStatusDto>(ServerModuleManagementRoutes.Plan.Replace("{planId:guid}", plan.PlanId.ToString()), RelaxKonOsJsonOptions.Default);
            check(status?.Operation?.OperationId == operation.OperationId, "HTTP original plan lookup recovers receipt without resubmitting changes");
            var policyRequest = new ServerModulePlanRequest(store.ServiceId, ServerModuleAction.SetResidencyPolicy,
                [RelaxKonOS.Server.Startup.ServerModules.GitId], target, store.Revision, "http-policy", Strategy: "KeepLoaded", IdleGraceSeconds: 42);
            var policyResponse = await client.PostAsJsonAsync(ServerModuleManagementRoutes.Plans, policyRequest, RelaxKonOsJsonOptions.Default);
            policyResponse.EnsureSuccessStatusCode();
            var policyPlan = (await policyResponse.Content.ReadFromJsonAsync<ServerModulePlanDto>(RelaxKonOsJsonOptions.Default))!;
            var policyApplied = await client.PostAsync(ServerModuleManagementRoutes.Apply.Replace("{planId:guid}", policyPlan.PlanId.ToString()), null);
            policyApplied.EnsureSuccessStatusCode();
            var policyFact = (await client.GetFromJsonAsync<ServerModuleDto>(detail, RelaxKonOsJsonOptions.Default))!;
            check(policyFact.DesiredResidencyPolicy == new ServerModuleResidencyPolicyDto("KeepLoaded", 42)
                && policyFact.EffectiveResidencyPolicy == new ServerModuleResidencyPolicyDto("IdleDelayed", 300) && policyFact.RestartRequired,
                "HTTP policy apply exposes desired and effective strategies independently while awaiting restart");
            await app.StopAsync();
        }
        finally { Directory.Delete(root, true); }
    }
}

internal sealed class ModuleTestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    internal static readonly Guid Workspace = Guid.NewGuid();
    internal static readonly Guid Device = Guid.NewGuid();
    private static readonly Guid AdminSession = Guid.NewGuid(), ObserverSession = Guid.NewGuid(), SecondSession = Guid.NewGuid();
    internal static Guid Login(string user) => user == Admin ? AdminSession : user == Observer ? ObserverSession : SecondSession;
    internal const string Admin = "10000000-0000-0000-0000-000000000001";
    internal const string Observer = "10000000-0000-0000-0000-000000000002";
    internal const string SecondAdmin = "10000000-0000-0000-0000-000000000003";
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var id = Request.Headers["test-user"].ToString();
        if (id is not (Admin or Observer or SecondAdmin)) return Task.FromResult(AuthenticateResult.NoResult());
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", id),
            new Claim("sid", Login(id).ToString()), new Claim("security_version", "1"),
            new Claim("workspace_id", Workspace.ToString()),
            new Claim("device_id", Device.ToString()),
            new Claim("amr", "system"), new Claim("auth_time", "1"), new Claim("role", id == Observer ? "observer" : "controller")], Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }
}
