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

    private sealed class DirectoryPolicy(string root) : INginxDirectoryPolicy
    {
        public Task<NginxDirectorySource?> AuthorizedRootsAsync(ObservationScope scope, NginxInstance target,
            CancellationToken ct) => Task.FromResult<NginxDirectorySource?>(new([root]));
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

    internal static async Task SessionAsync(string? pinnedArchive = null)
    {
        var users = new InMemoryUserRepository();
        var sessions = new InMemorySessionRepository();
        var user = users.Add(new() { Id = Guid.NewGuid(), SecurityVersion = 1 });
        var login = sessions.Add(new() { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), WorkspaceId = Guid.NewGuid(), UserId = user.Id,
            AuthenticationMethod = "system", Status = SessionStatus.Active });
        bool controls = true, member = true;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IUserRepository>(users);
        services.AddSingleton<ISessionRepository>(sessions);
        services.AddAuthorization(o =>
        {
            RelaxKonOS.Server.Startup.AuthenticationServiceRegistration.AddWorkspacePolicies(o,
                (_, control) => member && (!control || controls));
            o.AddPolicy(FileAuthorizationPolicies.Read, p => p.RequireClaim("read"));
            o.AddPolicy(FileAuthorizationPolicies.List, p => p.RequireClaim("list"));
            o.AddPolicy(FileAuthorizationPolicies.Write, p => p.RequireClaim("write"));
        });
        using var provider = services.BuildServiceProvider();
        var validity = new SessionValidityService(provider.GetRequiredService<IServiceScopeFactory>());
        var scopes = new ObservationScopeFactory(provider.GetRequiredService<IAuthorizationService>(),
            new UploadSessionChecks.SystemMode(), validity, new LocalUser(user.Id));
        var identity = new ClaimsIdentity("fixture");
        identity.AddClaims([new("role", "controller"), new("sub", user.Id.ToString()), new("workspace_id", login.WorkspaceId.ToString()),
            new("device_id", login.DeviceId.ToString()), new("security_version", "1"), new("auth_time", "1"),
            new("sid", login.Id.ToString()), new("amr", "system")]);
        var principal = new ClaimsPrincipal(identity);
        var root = Directory.CreateTempSubdirectory("nginx-observer-");
        try
        {
            var bin = root.CreateSubdirectory("bin").FullName;
            var config = root.CreateSubdirectory("conf").FullName;
            var executable = Path.Combine(bin, OperatingSystem.IsWindows() ? "nginx.exe" : "nginx");
            var entry = Path.Combine(config, "nginx.conf");
            PinnedValidation? validator = null;
            if (pinnedArchive == null) await File.WriteAllTextAsync(executable, "non-executable");
            else validator = await PinnedValidation.CreateAsync(pinnedArchive, root, executable);
            await File.WriteAllTextAsync(entry, "events {} http { server { listen 8000; } }");
            var service = new NginxLaunch(NginxEvidenceKind.Service, "unit", "1",
                executable, root.FullName, root.FullName, entry, []);
            var catalog = new Catalog(new([bin], [config],
                [service, service with { Kind = NginxEvidenceKind.StoppedService }], []));
            var discovery = new LocalNginxDiscovery(catalog, TimeProvider.System);
            var presenter = new NginxSiteObservation(TimeProvider.System);
            var api = new NginxReadSession(scopes, validity, discovery, presenter,
                provider.GetRequiredService<IAuthorizationService>());
            TestAssert.Assert(await api.ListAsync(principal, default) is ForbidHttpResult && catalog.Calls == 0,
                "Authorization precedes all native discovery.");
            identity.AddClaim(new("read", "true"));
            member = false;
            TestAssert.Assert(await api.ListAsync(principal, default) is ForbidHttpResult && catalog.Calls == 0,
                "File access without current workspace membership cannot discover instances.");
            member = true;
            async Task<string> ListAsync() =>
                ((Ok<Observation<WebServerInstanceItem>>)await api.ListAsync(principal, default)).Value!.Items.Single().InstanceRef;
            var reference = await ListAsync();
            catalog.During = _ => throw new IOException("inventory unavailable");
            TestAssert.Assert(await api.ListAsync(principal, default, reference) is StatusCodeHttpResult { StatusCode: 503 }
                && await api.SitesAsync(reference, principal, default) is StatusCodeHttpResult { StatusCode: 503 },
                "Incomplete Nginx evidence must not imply deletion.");
            catalog.During = _ => { member = false; throw new IOException("revoked"); };
            TestAssert.Assert(await api.SitesAsync(reference, principal, default) is ForbidHttpResult,
                "Late revocation must precede even an unavailable or missing instance response.");
            member = true;
            var lastSample = catalog.Calls + 3;
            catalog.During = call => { if (call == lastSample) throw new IOException("lost inventory after graph read"); };
            TestAssert.Assert(await api.SitesAsync(reference, principal, default) is StatusCodeHttpResult { StatusCode: 503 },
                "Inventory outage after graph inspection must not imply a confirmed conflict.");
            catalog.During = null;
            Console.WriteLine("PASS Nginx missing evidence before and after graph read, late membership revocation and 503 semantics.");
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
                false, [], _ => false, _ => true));
            var directoryClock = new ReviewClock();
            var directoryTokens = new NginxDirectoryTokens();
            var directories = new NginxSiteDirectories(api, provider.GetRequiredService<IAuthorizationService>(),
                new LocalFileService(new UploadSessionChecks.SystemMode()), new DirectoryPolicy(approvedRoot),
                directoryTokens, directoryClock);
            identity.AddClaim(new("write", "true"));
            controls = false;
            TestAssert.Assert(!await api.CanManageAsync(principal) && await api.CaptureAsync(principal, default) != null,
                "Controller handoff must preserve observation but withhold changes even with a stale controller claim.");
            identity.AddClaim(new("list", "true"));
            var beforeDenied = catalog.Calls;
            TestAssert.Assert(await directories.SelectAsync(reference, new(approvedRoot), principal, default)
                is StatusCodeHttpResult { StatusCode: 403 } && catalog.Calls == beforeDenied,
                "An observer cannot issue a directory grant, even with list and write access.");
            controls = true;
            TestAssert.Assert(await api.CanManageAsync(principal), "A current controller lost review permission.");
            catalog.During = _ => controls = false;
            TestAssert.Assert(await directories.SelectAsync(reference, new(approvedRoot), principal, default)
                is StatusCodeHttpResult { StatusCode: 403 } && !controls,
                "Handoff during instance resolution must prevent directory grant issuance.");
            catalog.During = null;
            controls = true;
            var selection = (Ok<SiteDirectoryReference>)await directories.SelectAsync(reference,
                new(approvedRoot), principal, default);
            var ticket = selection.Value!;
            var actual = (await discovery.ObserveAsync(scope, default)).Items.Single();
            var rawIntent = new SiteChangeIntent(SiteChangeKind.Create, new string('a', 64),
                CreateTargetRef: "nc_" + new string('b', 64), NewSite: new("site.example", 8080, ticket.RootRef));
            foreach (var foreign in new[]
            {
                presenter.InstanceRef(scope with { SessionId = Guid.NewGuid() }, actual),
                presenter.InstanceRef(scope with { WorkspaceId = Guid.NewGuid() }, actual),
                presenter.InstanceRef(scope, actual with { Stamp = "other" })
            })
            {
                try
                {
                    directoryTokens.Open(foreign, ticket.RootRef);
                    throw new Exception("Directory grant crossed a scope or instance.");
                }
                catch (UnauthorizedAccessException) { }
            }
            directoryClock.Now = ticket.ExpiresAtUtc;
            try
            {
                await directories.ResolveAsync(principal, scope, actual, reference, rawIntent, default);
                throw new Exception("Expired directory grant accepted.");
            }
            catch (UnauthorizedAccessException) { }
            identity.RemoveClaim(identity.FindFirst("list")!);
            identity.RemoveClaim(identity.FindFirst("write")!);
            directoryClock.Now = DateTimeOffset.UtcNow;
            var preview = new NginxPreviewSession(api,
                authority, presenter, new NginxChangePlanner(presenter, TimeProvider.System), directories);
            await HttpAsync(api, principal, reference, root.FullName, preview, authority, directories, validator, sessions);
            validator?.VerifyCounts();
            catalog.During = _ => member = false;
            TestAssert.Assert(await api.SitesAsync(reference, principal, default) is ForbidHttpResult && !member,
                "Losing membership during observation must suppress the graph despite a live login.");
            member = true;
            var revokeAt = catalog.Calls + 2;
            catalog.During = calls => { if (calls == revokeAt) validity.ExpireSession(principal); };
            TestAssert.Assert(await api.SitesAsync(reference, principal, default) is ForbidHttpResult,
                "Revoking a session during graph inspection suppresses its result.");
        }
        finally { root.Delete(true); }
    }
}
