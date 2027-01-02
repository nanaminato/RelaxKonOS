using System.Reflection;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Storage.Sqlite;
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
        var login = sessions.Add(new() { Id = Guid.NewGuid(), UserId = user, WorkspaceId = Guid.NewGuid(), DeviceId = Guid.NewGuid(),
            AuthenticationMethod = "system", Status = SessionStatus.Active });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IUserRepository>(users);
        services.AddSingleton<ISessionRepository>(sessions);
        services.AddAuthorization(o =>
        {
            o.AddPolicy(FileAuthorizationPolicies.Read, p => p.RequireClaim("read"));
            o.AddPolicy(FileAuthorizationPolicies.List, p => p.RequireClaim("list"));
        });
        using var provider = services.BuildServiceProvider();
        var validity = new SessionValidityService(provider.GetRequiredService<IServiceScopeFactory>());
        var auth = new GitWorktreeAuthorization(new ObservationScopeFactory(provider.GetRequiredService<IAuthorizationService>(),
            new UserMode(), validity, new Resolver(user)), validity);
        var principal = http.HttpContext!.User;
        var identity = (ClaimsIdentity)principal.Identity!;
        identity.AddClaims([new("workspace_id", login.WorkspaceId.ToString()), new("device_id", login.DeviceId.ToString()),
            new("security_version", "1"), new("auth_time", "1"), new("sid", login.Id.ToString()),
            new("amr", "system"), new("read", "true")]);
        using var references = new GitWorktreeReferences(validity, TimeProvider.System);
        var host = new HostGitRepositoryAccess(provider.GetRequiredService<IServiceScopeFactory>(),
            DispatchProxy.Create<IUserExecutionTransport, RejectProxy>(), new UserMode(),
            new UserExecutionBackendSelection(UserExecutionBackend.Helper), http);
        using var git = new LocalGitRepositoryService(
            new(() => throw new Exception("Credential storage resolved during direct open")),
            new HostGitCli(), new EphemeralDataProtectionProvider(), NullLogger<LocalGitRepositoryService>.Instance, host);
        var resolver = new GitWorktreeResolver(auth, references, git, host);
        check(await new GitWorktreeSearch(TimeProvider.System).RunAsync(new([root], 0), principal, auth, host, git, default)
            is ForbidHttpResult, "Discovery requires list permission in addition to read.");
        var (main, _) = await resolver.ResolveAsync(principal, sub, default);
        var (other, _) = await resolver.ResolveAsync(principal, linked, default);
        check(main?.Target.Root == root && other?.Target.Root == linked && main.Reference != other.Reference
            && main.Target.CommonId == other.Target.CommonId && main.Target.AdminId != other.Target.AdminId,
            "Live login resolves subdirectory and linked worktree without a registration store");
        check(await resolver.ResolveForOperationAsync(principal, main!.Reference, default) == main,
            "A new Git observation revalidates the reference without storage");
        var sample = Path.Combine(root, "revision-test.bin");
        try
        {
            await File.WriteAllBytesAsync(sample, [0, 255, 1]);
            var versions = await host.FileRevisionsAsync(main.Target,
                ["revision-test.bin", "missing.bin", Path.GetFileName(sub)], default);
            check(versions is [{ Length: 64 }, "absent", null],
                "Batch inspection distinguishes binary, missing and non-file entries");
            await File.WriteAllBytesAsync(sample, [0, 255, 2]);
            var edited = await host.FileRevisionsAsync(main.Target, ["revision-test.bin"], default);
            await File.WriteAllBytesAsync(sample, []);
            var empty = await host.FileRevisionsAsync(main.Target, ["revision-test.bin"], default);
            check(edited[0] is { Length: 64 } && edited[0] != versions[0]
                && empty[0] == "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
                "Byte revisions detect equal-length edits and distinguish empty files from missing files");
        }
        finally { File.Delete(sample); }
        var resolved = (Ok<GitResolveResult>)await GitWorktreeEndpoints.ResolveAsync(new(sub), principal, resolver, default);
        var wire = JsonSerializer.Serialize(resolved.Value, RelaxKonOsJsonOptions.Default);
        var snapshot = JsonSerializer.Deserialize<GitResolveResult>(wire, RelaxKonOsJsonOptions.Default)!.Worktree!;
        check(snapshot.RootPath == root && snapshot.HeadKind == GitHeadKind.Branch
            && snapshot.HeadObjectId == main.Native.Commit && snapshot.ConfigVersion == main.Native.ConfigVersion
            && !wire.Contains(".git", StringComparison.Ordinal) && !wire.Contains(main.Target.RootId, StringComparison.Ordinal),
            "Resolve response identifies the worktree without exposing management paths or native file IDs");
        var detail = (Ok<GitWorktreeSnapshot>)await GitWorktreeEndpoints.DetailsAsync(snapshot.WorktreeRef, principal, resolver, default);
        check(detail.Value!.Revision == snapshot.Revision && detail.Value.WorktreeRef == snapshot.WorktreeRef,
            "Details recheck the live worktree without changing its reference");
        foreach (var invalid in new[] { Guid.NewGuid().ToString(), "fav_" + Guid.NewGuid().ToString("N") })
        {
            check(await GitWorktreeEndpoints.DetailsAsync(invalid, principal, resolver, default) is NotFound,
                "Foreign identifier domains never select a worktree");
            try
            {
                JsonSerializer.Deserialize<GitResolveResult>(wire.Replace(snapshot.WorktreeRef, invalid), RelaxKonOsJsonOptions.Default);
                throw new Exception("Invalid reference accepted by the wire contract");
            }
            catch (JsonException) { }
        }
        var failed = (Ok<GitResolveResult>)await GitWorktreeEndpoints.ResolveAsync(new(Path.Combine(root, "missing")), principal, resolver, default);
        check(failed.Value is { Kind: GitResolveKind.Unavailable, Worktree: null, Observation.Outcome: ObservationOutcome.Unavailable },
            "A failed inspection cannot offer Git initialization or a worktree handle");
        var preferencePath = Path.Combine(Path.GetDirectoryName(root)!, "session-favorites.sqlite");
        var factory = new Factory(new DbContextOptionsBuilder<RelaxKonOsDbContext>()
            .UseSqlite($"Data Source={preferencePath};Pooling=False").Options);
        await using (var db = factory.CreateDbContext()) GitFavoriteStore.EnsureSchema(db);
        var store = new GitFavoriteStore(factory, http);
        var peer = sessions.Add(new() { Id = Guid.NewGuid(), UserId = user, WorkspaceId = Guid.NewGuid(), DeviceId = login.DeviceId,
            AuthenticationMethod = "system", Status = SessionStatus.Active });
        var otherLogin = sessions.Add(new() { Id = Guid.NewGuid(), UserId = user, WorkspaceId = login.WorkspaceId, DeviceId = login.DeviceId,
            AuthenticationMethod = "system", Status = SessionStatus.Active });
        var credentialFactory = new Factory(new DbContextOptionsBuilder<RelaxKonOsDbContext>()
            .UseSqlite($"Data Source={preferencePath}.accounts;Pooling=False").Options);
        await using (var db = credentialFactory.CreateDbContext()) await db.Database.EnsureCreatedAsync();
        var observedHost = DispatchProxy.Create<IGitRepositoryHost, GitDispatchProbe>();
        ((GitDispatchProbe)observedHost).Host = host;
        using var httpGit = new LocalGitRepositoryService(new(() => new HostGitCredentialStore(credentialFactory, http)),
            new HostGitCli(), new EphemeralDataProtectionProvider(), NullLogger<LocalGitRepositoryService>.Instance, observedHost);
        async Task RejectCommitAsync(Func<Task> mutate)
        {
            http.HttpContext!.Features.Set(new GitWorktreeEndpoints.RequestGuard(() => Task.FromResult(false)));
            try
            {
                await mutate();
                throw new InvalidOperationException("Revoked transaction committed.");
            }
            catch (GitWorktreeEndpoints.DispatchDeniedException) { }
            finally { http.HttpContext.Features.Set<GitWorktreeEndpoints.RequestGuard>(null); }
        }
        await RejectCommitAsync(() => store.AddAsync(user, main, "denied", default));
        await RejectCommitAsync(() => httpGit.SaveCredentialAccountAsync(user, new("example.invalid", "fixture", "fixture")));
        check((await store.ListAsync(user, default)).Count == 0 && (await httpGit.ListCredentialAccountsAsync(user)).Count == 0,
            "SQLite favorite and protected credential inserts roll back at revoked commit");
        var temporary = await store.AddAsync(user, main, "temporary", default);
        var account = await httpGit.SaveCredentialAccountAsync(user, new("example.invalid", "fixture", "fixture"));
        await RejectCommitAsync(() => store.RemoveAsync(user, temporary.FavoriteId, temporary.Revision, default));
        await RejectCommitAsync(() => httpGit.DeleteCredentialAccountAsync(user, account.Id));
        check((await store.ListAsync(user, default)).Single() == temporary
            && (await httpGit.ListCredentialAccountsAsync(user)).Single().Id == account.Id
            && await store.RemoveAsync(user, temporary.FavoriteId, temporary.Revision, default)
            && await httpGit.DeleteCredentialAccountAsync(user, account.Id),
            "SQLite favorite and protected credential deletes roll back at revoked commit");
        await WorktreeHttpChecks.RunAsync(root, sub, principal, httpGit, observedHost, resolver, auth, store,
            otherLogin.Id, (peer.Id, peer.WorkspaceId), validity.ExpireSession, check);
        var saved = await GitFavoriteEndpoints.AddAsync(new(main.Reference, "main"), principal, resolver, auth, store, default);
        var favorite = ((Ok<GitFavoriteDto>)saved).Value!;
        check(favorite.PathHint == root && (await GitFavoriteEndpoints.ListAsync(principal, auth, store, default))
            is Ok<IReadOnlyList<GitFavoriteDto>> { Value.Count: 1 }, "Favorite endpoint stores the verified root, not the selected subdirectory");
        check(await GitFavoriteEndpoints.AddAsync(new(favorite.FavoriteId, "invalid"), principal, resolver, auth, store, default)
            is NotFound, "Favorite IDs cannot issue another favorite as a worktree reference");
        Task<IResult> Remove(string? revision) => GitFavoriteEndpoints.RemoveAsync(favorite.FavoriteId, revision, principal, auth, store, default);
        check(await Remove(null) is StatusCodeHttpResult { StatusCode: 428 } && await Remove("invalid") is BadRequest
            && await Remove(Guid.NewGuid().ToString("N")) is Conflict && await Remove(favorite.Revision) is NoContent,
            "Favorite deletion requires a matching revision, failed checks preserve the entry");
        await FavoriteChecks.RunAsync(main, other!, check);
        var reopened = (await resolver.ResolveAsync(principal, sub, default)).Tree;
        var refreshed = await resolver.ResolveForOperationAsync(principal, main.Reference, default);
        check(reopened?.Target == main.Target && refreshed?.Target == main.Target
            && refreshed.Native.Commit != main.Native.Commit && refreshed.Native == reopened.Native,
            "Direct open and the original reference observe the same new commit independently of favorites");
        var editor = new GitTextEditor(host);
        var validationCalled = false;
        var savedUnderLock = await editor.SaveAsync(main.Target, "late.txt",
            new("changed", new string('a', 64), "utf-8", false), async token =>
            {
                using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
                var gate = host.AcquireWriteAsync(main.Target.CommonId, main.Target.RootId, main.Target.AdminId, cancelled.Token);
                cancelled.Cancel();
                try { using var unexpected = await gate; throw new Exception("Recheck must hold worktree locks"); }
                catch (OperationCanceledException) { validationCalled = true; }
                return false;
            }, default);
        check(validationCalled && savedUnderLock == null && !File.Exists(Path.Combine(root, "late.txt")),
            "Lock-time target mismatch prevents writing or creating the file");
        var held = linked + ".original";
        Directory.Move(linked, held);
        try
        {
            Directory.CreateDirectory(linked);
            File.Copy(Path.Combine(held, ".git"), Path.Combine(linked, ".git"));
            await File.WriteAllTextAsync(Path.Combine(linked, "stale.txt"), "replacement");
            try
            {
                await editor.ReadAsync(other!.Target, "stale.txt", default);
                throw new Exception("Stale worktree disclosed replacement bytes");
            }
            catch (IOException) { check(true, "Effective-user text access rejects a replaced root"); }
            finally { File.Delete(Path.Combine(linked, "stale.txt")); }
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
        check(await GitFavoriteEndpoints.ListAsync(principal, auth, store, default) is ForbidHttpResult
            && await Remove(favorite.Revision) is ForbidHttpResult
            && await GitFavoriteEndpoints.AddAsync(new(main.Reference, "invalid"), principal, resolver, auth, store, default)
                is ForbidHttpResult, "Expired login cannot list or change favorites");
        check(await resolver.ResolveForOperationAsync(principal, main.Reference, default) == null
            && (await resolver.ResolveAsync(principal, sub, default)).Tree == null,
            "Expired login can neither reuse nor mint a reference");
    }
}
