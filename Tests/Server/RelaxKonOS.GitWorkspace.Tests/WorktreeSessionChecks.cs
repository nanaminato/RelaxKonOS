using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.ServerModule.Git;
using RelaxKonOS.ServerModule.Git.Contracts;

internal static class WorktreeSessionChecks
{
    private sealed class Resolver(Guid user) : IUserExecutionContextResolver
    {
        public UserExecutionContext Resolve(ClaimsPrincipal principal) =>
            new(user, new(default, "local", "local", "home"));
    }

    internal static async Task RunAsync(string root, string sub, string linked, Guid user, IHttpContextAccessor http,
        Action<bool, string> check)
    {
        var users = new InMemoryUserRepository();
        users.Add(new() { Id = user, SecurityVersion = 1 });
        var sessions = new InMemorySessionRepository();
        var login = sessions.Add(new() { Id = Guid.NewGuid(), UserId = user,
            AuthenticationMethod = "system", Status = SessionStatus.Active });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IUserRepository>(users);
        services.AddSingleton<ISessionRepository>(sessions);
        services.AddAuthorization(o => o.AddPolicy(FileAuthorizationPolicies.Read, p => p.RequireClaim("read")));
        using var provider = services.BuildServiceProvider();
        var validity = new SessionValidityService(provider.GetRequiredService<IServiceScopeFactory>());
        var auth = new GitWorktreeAuthorization(new ObservationScopeFactory(provider.GetRequiredService<IAuthorizationService>(),
            new UserMode(), validity, new Resolver(user)), validity);
        var principal = http.HttpContext!.User;
        var identity = (ClaimsIdentity)principal.Identity!;
        identity.AddClaims([new("workspace_id", Guid.NewGuid().ToString()), new("device_id", Guid.NewGuid().ToString()),
            new("security_version", "1"), new("auth_time", "1"), new("sid", login.Id.ToString()),
            new("amr", "system"), new("read", "true")]);
        using var references = new GitWorktreeReferences(validity, TimeProvider.System);
        var host = new HostGitRepositoryAccess(provider.GetRequiredService<IServiceScopeFactory>(),
            DispatchProxy.Create<IUserExecutionTransport, RejectProxy>(), new UserMode(),
            new UserExecutionBackendSelection(UserExecutionBackend.Helper), http);
        using var git = new LocalGitRepositoryService(
            new(() => throw new Exception("Registration storage resolved during direct open")),
            new(() => throw new Exception("Credential storage resolved during direct open")),
            new HostGitCli(), new EphemeralDataProtectionProvider(), NullLogger<LocalGitRepositoryService>.Instance, host);
        var resolver = new GitWorktreeResolver(auth, references, git, host);
        var (main, _) = await resolver.ResolveAsync(principal, sub, default);
        var (other, _) = await resolver.ResolveAsync(principal, linked, default);
        check(main?.Target.Root == root && other?.Target.Root == linked && main.Reference != other.Reference
            && main.Target.CommonId == other.Target.CommonId && main.Target.AdminId != other.Target.AdminId,
            "Live login resolves subdirectory and linked worktree with a throwing registration store");
        check(await resolver.ResolveForOperationAsync(principal, main!.Reference, default) == main,
            "A new Git observation revalidates the reference without storage");
        await FavoriteChecks.RunAsync(main, other!, check);
        check((await resolver.ResolveAsync(principal, sub, default)).Tree?.Target == main.Target
            && await resolver.ResolveForOperationAsync(principal, main.Reference, default) == main,
            "Direct resolution and existing references are independent of favorite availability");
        var held = linked + ".original";
        Directory.Move(linked, held);
        try
        {
            Directory.CreateDirectory(linked);
            File.Copy(Path.Combine(held, ".git"), Path.Combine(linked, ".git"));
            check(await resolver.ResolveForOperationAsync(principal, other!.Reference, default) == null,
                "Same HEAD and git-dir cannot redirect a live reference to a new root");
        }
        finally
        {
            File.Delete(Path.Combine(linked, ".git"));
            Directory.Delete(linked);
            Directory.Move(held, linked);
        }
        check(await resolver.ResolveForOperationAsync(principal, other!.Reference, default) == null,
            "Restoring an old directory does not revive a rejected reference");
        validity.ExpireSession(principal);
        check(await resolver.ResolveForOperationAsync(principal, main.Reference, default) == null
            && (await resolver.ResolveAsync(principal, sub, default)).Tree == null,
            "Expired login can neither reuse nor mint a reference");
    }
}
