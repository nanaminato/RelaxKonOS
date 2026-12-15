using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    private sealed class LocalUser(Guid user) : IUserExecutionContextResolver
    {
        public UserExecutionContext Resolve(ClaimsPrincipal principal) => new(user,
            new(OperatingSystem.IsWindows() ? HostPlatformKind.Windows : HostPlatformKind.Linux,
                ServerProcessIdentity.CurrentStableIdentity()!, Environment.UserName, Path.GetTempPath()));
    }

    private sealed class Catalog(NginxProbePlan plan) : INginxLaunchCatalog
    {
        internal int Calls;
        internal Action<int>? During;
        public Task<NginxProbePlan> ReadAsync(ObservationScope scope, CancellationToken ct)
        {
            Calls++;
            During?.Invoke(Calls);
            return Task.FromResult(plan);
        }
    }

    internal static async Task SessionAsync()
    {
        var users = new InMemoryUserRepository();
        var sessions = new InMemorySessionRepository();
        var user = users.Add(new() { Id = Guid.NewGuid(), SecurityVersion = 1 });
        var login = sessions.Add(new() { Id = Guid.NewGuid(), UserId = user.Id,
            AuthenticationMethod = "system", Status = SessionStatus.Active });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IUserRepository>(users);
        services.AddSingleton<ISessionRepository>(sessions);
        services.AddAuthorization(o =>
        {
            o.AddPolicy(FileAuthorizationPolicies.Read, p => p.RequireClaim("read"));
            o.AddPolicy(FileAuthorizationPolicies.Write, p => p.RequireClaim("write"));
        });
        using var provider = services.BuildServiceProvider();
        var validity = new SessionValidityService(provider.GetRequiredService<IServiceScopeFactory>());
        var scopes = new ObservationScopeFactory(provider.GetRequiredService<IAuthorizationService>(),
            new UploadSessionChecks.SystemMode(), validity, new LocalUser(user.Id));
        var identity = new ClaimsIdentity("fixture");
        identity.AddClaims([new("sub", user.Id.ToString()), new("workspace_id", Guid.NewGuid().ToString()),
            new("device_id", Guid.NewGuid().ToString()), new("security_version", "1"), new("auth_time", "1"),
            new("sid", login.Id.ToString()), new("amr", "system")]);
        var principal = new ClaimsPrincipal(identity);
        var root = Directory.CreateTempSubdirectory("nginx-observer-");
        try
        {
            var bin = root.CreateSubdirectory("bin").FullName;
            var config = root.CreateSubdirectory("conf").FullName;
            var executable = Path.Combine(bin, "nginx");
            var entry = Path.Combine(config, "nginx.conf");
            await File.WriteAllTextAsync(executable, "non-executable");
            await File.WriteAllTextAsync(entry, "http { server { listen 8000; } }");
            var catalog = new Catalog(new([bin], [config], [new(NginxEvidenceKind.Service, "unit", "1",
                executable, root.FullName, root.FullName, entry, [])], []));
            var discovery = new LocalNginxDiscovery(catalog, TimeProvider.System);
            var presenter = new NginxSiteObservation(TimeProvider.System);
            var api = new NginxReadSession(scopes, validity, discovery, presenter,
                provider.GetRequiredService<IAuthorizationService>());
            TestAssert.Assert(await api.ListAsync(principal, default) is ForbidHttpResult && catalog.Calls == 0,
                "Authorization precedes all native discovery.");
            identity.AddClaim(new("read", "true"));
            async Task<string> ListAsync() =>
                ((Ok<Observation<WebServerInstanceItem>>)await api.ListAsync(principal, default)).Value!.Items.Single().InstanceRef;
            var reference = await ListAsync();
            var scope = await scopes.CreateAsync(principal, ObservationPolicy.Nginx, default)
                ?? throw new InvalidOperationException("No observation grant.");
            var installed = new NginxHostCatalog([new(executable, config, root.FullName, entry, null, [], true)]);
            var local = new LocalNginxDiscovery(installed, TimeProvider.System);
            TestAssert.Assert((await local.ObserveAsync(scope, default)).Summary.Outcome == ObservationOutcome.Unavailable,
                "A candidate executable alone cannot confer managed layout evidence.");
            await File.WriteAllTextAsync(Path.Combine(bin, NginxManagedPaths.MarkerName), NginxManagedPaths.MarkerContent);
            var inventory = await local.ObserveAsync(scope, default);
            TestAssert.Assert(inventory.Summary.Outcome == ObservationOutcome.Complete
                && (await local.InspectAsync(scope, inventory.Items.Single(), default)).Outcome == ObservationOutcome.Complete
                && Directory.GetFiles(config).Length == 1, "Approved layout evidence reads disk without running the executable or creating site metadata.");
            TestAssert.Assert(await api.SitesAsync(reference, principal, default) is
                Ok<WebServerSiteObservation> { Value.Items.Count: 1 }, "A live session reads native sites without registration.");
            File.Move(entry, entry + ".old");
            File.Copy(entry + ".old", entry);
            TestAssert.Assert(await api.SitesAsync(reference, principal, default) is NotFound,
                "A new entry at the old path cannot inherit its reference.");
            reference = await ListAsync();
            var approvedRoot = root.CreateSubdirectory("www").FullName;
            var authority = new FixtureAuthority(new(discovery, new NginxDirectorySource([config]), "approved",
                false, [], id => id == "root-ref" ? approvedRoot : null, _ => false, _ => true));
            var preview = new NginxPreviewSession(api, provider.GetRequiredService<IAuthorizationService>(),
                authority, presenter, new NginxChangePlanner(presenter, TimeProvider.System));
            await HttpAsync(api, principal, reference, root.FullName, preview, authority);
            var revokeAt = catalog.Calls + 2;
            catalog.During = calls => { if (calls == revokeAt) validity.ExpireSession(principal); };
            TestAssert.Assert(await api.SitesAsync(reference, principal, default) is ForbidHttpResult,
                "Revoking a session during graph inspection suppresses its result.");
        }
        finally { root.Delete(true); }
    }
}
