using RelaxKonOS.ServerModule.Git;
using RelaxKonOS.ServerModule.Git.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Claims;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.UserExecution;

public static class GitRegistrationChecks
{
    public static async Task RunAsync(string root)
    {
        var user = Guid.NewGuid();
        var identity = new UserExecutionIdentity(HostPlatformKind.Linux, "1000", "nanami", "/home/nanami");
        using var services = new ServiceCollection()
            .AddSingleton<IUserExecutionContextResolver>(new Resolver(new(user, identity)))
            .BuildServiceProvider();
        var options = new DbContextOptionsBuilder<RelaxKonOsDbContext>()
            .UseSqlite($"Data Source={Path.Combine(root, "registration.sqlite")};Pooling=False").Options;
        var factory = new Factory(options);
        await using (var db = factory.CreateDbContext()) await db.Database.EnsureCreatedAsync();
        var transport = new Transport();
        var protection = new EphemeralDataProtectionProvider();
        var service = new LocalGitRepositoryService(new(() => new HostGitCredentialStore(factory, new Microsoft.AspNetCore.Http.HttpContextAccessor())), new ForbiddenServiceGit(), protection, NullLogger<LocalGitRepositoryService>.Instance,
            new HostGitRepositoryAccess(services.GetRequiredService<IServiceScopeFactory>(), transport, new HelperMode(), new UserExecutionBackendSelection(UserExecutionBackend.Helper), new FixtureAccessor { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("sub", user.ToString())], "test")) } }));
        // Deliberately unavailable to the Server process; only the execution transport can inspect it.
        var path = Path.GetFullPath(Path.Combine(root, "private-user-home", "repository"));
        Assert(!Directory.Exists(path), "Fixture must be invisible to service-side directory checks");
        var native = await service.DiscoverAsync(path, user, default);
        Assert(native.Tree?.Root == path && transport.Requests.All(r => r.Identity == identity && r.Path == path
            && r.Operation == UserExecutionOperationKind.GitExecute), "Discovery uses the authenticated user identity");
        var engine = await service.GetEngineStatusAsync();
        Assert(engine.IsAvailable && engine.Version == "test-helper" && engine.ExecutablePath is null
            && transport.Requests.Last().Path == identity.HomeDirectory,
            "Helper engine probing uses the target user's home and never probes the service PATH");
        Assert((await service.DiscoverAsync(path, user, default)).Tree is not null,
            "Repository probing also uses the effective identity without a service-side existence check");

        // Failure must prevent init without disclosing the private path or Git's suggested commands.
        transport.Failure = "dubious-ownership";
        var refused = await service.DiscoverAsync(path, user, default);
        Assert(refused.Tree is null && refused.Problem == "git.discovery_failed",
            "A refused work tree reports a stable problem without raw stderr");
        transport.Failure = null;

        // init must reach the same identity as registration: an existence check here would run as the
        // Server account and refuse every path inside a 0700 home that the user can open perfectly well.
        Assert(!Directory.Exists(path), "Fixture stays invisible to service-side existence checks");
        transport.Plain = true;
        var revision = await service.InspectPlainAsync(path, user, default);
        Assert(revision != null && (await service.InitRepositoryAsync(new(path, revision), user)).Success,
            "Initialising does not depend on the Server account being able to see the directory");
        Assert(transport.Requests.Last().GitArguments!.SequenceEqual(["init"]) && transport.Requests.Last().Path == path,
            "Initialisation runs Git under the authenticated user identity");
        transport.Missing = true;
        Assert(await service.InspectPlainAsync(Path.Combine(root, "absent"), user, default) is null,
            "A missing directory never receives an initialization revision");
        transport.Missing = false;
        transport.Plain = false;

        // In system mode Git runs as the effective user, so the Server cannot apply a credential itself.
        // It has to travel through the closed user-execution contract instead of being refused there.
        var admin = "fixture:" + Path.Combine(path, ".git");
        var repoId = new GitWorktreeTarget(user, path, "fixture:" + path, admin, admin);
        transport.ReplaceDirectory = path;
        var drifted = await service.CreateTagAsync(repoId, new string('a', 64), user, new("must-not-write"));
        Assert(!drifted.Success && drifted.Operation == "worktree_changed"
            && !transport.Requests.Any(r => r.GitArguments?[0] == "tag"),
            "An entity replacement during lock acquisition prevents the Git mutation");
        transport.ReplaceDirectory = null;
        transport.PushUrls["origin"] = "https://github.com/owner/repo.git";
        async Task<string?> PushRevision(string remote) =>
            (await service.GetPushPreviewAsync(repoId, user, "main", remote, "main")).Revision;
        var credentialed = await service.PushAsync(repoId, user, new(await PushRevision("origin"), LocalBranch: "main", Remote: "origin", RemoteBranch: "main",
            Credentials: new("octocat", "token-value", false), SaveCredentials: false));
        Assert(credentialed.Success, "A credentialed push is accepted instead of being refused in system mode");
        Assert(transport.Requests.Last().GitCredentials is { Username: "octocat", Password: "token-value" },
            "Explicit credentials travel with the Git request that needs them");
        Assert(transport.Requests.Last().Operation == UserExecutionOperationKind.GitExecute
            && transport.Requests.Last().GitArguments!.SequenceEqual(["push", "origin", new string('a', 40) + ":refs/heads/main"]),
            "A credentialed push still runs the closed push refspec");
        Assert(transport.Requests.Last().GitCredentials!.Password == "token-value",
            "The contract carries the secret itself rather than a path to it");
        await service.PushAsync(repoId, user, new(await PushRevision("origin"), LocalBranch: "main", Remote: "origin", RemoteBranch: "main"));
        Assert(transport.Requests.Last().GitCredentials is null,
            "A push that supplies no credential carries no credential field");
        Assert(!UserExecutionRequestPolicy.IsValid(new UserExecutionRequest(identity, UserExecutionOperationKind.FileRead,
                Path: "/home/nanami/x", Offset: 0, ExpectedBytes: 1, OperationId: Guid.NewGuid(),
                GitCredentials: new("octocat", "token-value")), false)
            && !UserExecutionRequestPolicy.IsValid(new UserExecutionRequest(identity, UserExecutionOperationKind.GitExecute,
                Path: "/home/nanami/repository", GitArguments: ["push"], OperationId: Guid.NewGuid(),
                GitCredentials: new("", "token-value")), false)
            && UserExecutionRequestPolicy.IsValid(new UserExecutionRequest(identity, UserExecutionOperationKind.GitExecute,
                Path: "/home/nanami/repository", GitArguments: ["push"], OperationId: Guid.NewGuid(),
                GitCredentials: new("octocat", "token-value")), false),
            "Credentials are closed to GitExecute and must be a complete username/password pair");

        transport.FetchUrls["origin"] = "https://read.example.invalid/project";
        transport.PushUrls["origin"] = "https://write.example.invalid/project";
        transport.PushUrls["seed"] = transport.FetchUrls["origin"];
        await service.PushAsync(repoId, user, new(await PushRevision("seed"), LocalBranch: "main", Remote: "seed", RemoteBranch: "main",
            Credentials: new("read-user", "read-token")));
        await service.PushAsync(repoId, user, new(await PushRevision("origin"), LocalBranch: "main", Remote: "origin", RemoteBranch: "main",
            Credentials: new("write-user", "write-token")));
        await service.FetchAsync(repoId, user, new((await service.ListRemotesAsync(repoId, user)).ConfigVersion));
        Assert(transport.Requests.Last(request => request.GitArguments![0] == "fetch").GitCredentials is { Password: "read-token" },
            "Fetch reuses the saved credential for the fetch URL, never remote.pushurl");
        await service.PullAsync(repoId, user, new((await service.GetStatusAsync(repoId, user)).WorkspaceRevision, "ff-only", Remote: "origin"));
        Assert(transport.Requests.Last(request => request.GitArguments![0] == "pull").GitCredentials is { Password: "read-token" },
            "Pull reuses the credential saved by a previous push to the same HTTPS authority");
        transport.Configuration["branch.main.remote"] = "upstream";
        transport.FetchUrls["upstream"] = "https://write.example.invalid/another-project";
        await service.FetchAsync(repoId, user, new((await service.ListRemotesAsync(repoId, user)).ConfigVersion));
        Assert(transport.Requests.Last(request => request.GitArguments![0] == "fetch").GitCredentials is { Password: "write-token" },
            "Fetch selects the current branch remote instead of assuming origin");
        await service.PullAsync(repoId, user, new((await service.GetStatusAsync(repoId, user)).WorkspaceRevision, "ff-only", Remote: "https://read.example.invalid/explicit"));
        Assert(transport.Requests.Last(request => request.GitArguments![0] == "pull").GitCredentials is { Password: "read-token" },
            "An explicit HTTPS pull URL uses only that authority's saved credential");
        transport.Configuration["branch.topic.remote"] = "origin";
        transport.Configuration["branch.topic.merge"] = "refs/heads/topic";
        await service.PullAsync(repoId, user, new((await service.GetStatusAsync(repoId, user)).WorkspaceRevision, "ff-only", Branch: "topic"));
        Assert(transport.Requests.Last(request => request.GitArguments![0] == "fetch").GitCredentials is { Password: "read-token" },
            "Updating a non-checked-out branch also supplies the saved fetch credential");
        transport.FetchUrls["https://read.example.invalid/rewritten"] = "https://other.example.invalid/actual";
        foreach (var remote in new[] { "https://other.example.invalid/repo", "https://read.example.invalid:8443/repo",
            "http://read.example.invalid/repo", "ssh://read.example.invalid/repo", ".", "https://read.example.invalid/rewritten" })
        {
            await service.PullAsync(repoId, user, new((await service.GetStatusAsync(repoId, user)).WorkspaceRevision, "ff-only", Remote: remote));
            Assert(transport.Requests.Last(request => request.GitArguments![0] == "pull").GitCredentials is null,
                "Pull never forwards a saved token to a different authority, SSH, or local transport");
        }
        var otherUser = Guid.NewGuid();
        using var otherServices = new ServiceCollection()
            .AddSingleton<IUserExecutionContextResolver>(new Resolver(new(otherUser, identity)))
            .BuildServiceProvider();
        using var otherService = new LocalGitRepositoryService(new(() => new HostGitCredentialStore(factory, new Microsoft.AspNetCore.Http.HttpContextAccessor())), new ForbiddenServiceGit(), protection,
            NullLogger<LocalGitRepositoryService>.Instance, new HostGitRepositoryAccess(otherServices.GetRequiredService<IServiceScopeFactory>(),
                transport, new HelperMode(), new UserExecutionBackendSelection(UserExecutionBackend.Helper),
                new FixtureAccessor { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(
                    new ClaimsIdentity([new Claim("sub", otherUser.ToString())], "test")) } }));
        var fetchCount = transport.Requests.Count(request => request.GitArguments![0] == "fetch");
        await otherService.FetchAsync(repoId with { SubjectId = otherUser }, otherUser, new((await otherService.ListRemotesAsync(repoId with { SubjectId = otherUser }, otherUser)).ConfigVersion));
        Assert(transport.Requests.Count(request => request.GitArguments![0] == "fetch") == fetchCount + 1 &&
            transport.Requests.Last(request => request.GitArguments![0] == "fetch").GitCredentials is null,
            "Another repository owner cannot reuse the first user's saved token");
        Assert(UserExecutionGitPolicy.IsAllowed(["ls-remote", "--get-url", "https://example.invalid/repo"])
            && !UserExecutionGitPolicy.IsAllowed(["ls-remote", "https://example.invalid/repo"])
            && !UserExecutionGitPolicy.IsAllowed(["ls-remote", "--upload-pack=evil", "repo"]),
            "Helper permits only offline URL expansion, never network ls-remote or command injection");


        // Persistent multi-account workflow, including selection through the effective URL.
        var first = await service.SaveCredentialAccountAsync(user, new("GITLAB.example.invalid:8443", "first", "first-secret"));
        var second = await service.SaveCredentialAccountAsync(user, new("https://gitlab.example.invalid:8443/", "second", "second-secret"));
        var accounts = await service.ListCredentialAccountsAsync(user);
        Assert(accounts.Count(x => x.Host == first.Host) == 2 && accounts.Single(x => x.Id == second.Id).IsDefault
            && !accounts.Single(x => x.Id == first.Id).IsDefault, "A host retains both accounts and exactly one default");
        Assert((await service.ListCredentialAccountsAsync(otherUser)).Count == 0
            && !await service.DeleteCredentialAccountAsync(otherUser, first.Id), "Account listing and deletion enforce the authenticated user");
        Assert(!JsonSerializer.Serialize(accounts).Contains("secret", StringComparison.Ordinal), "Account metadata never returns a token");
        await using (var db = factory.CreateDbContext())
            Assert((await db.AppSettings.Where(x => x.UserId == user).ToListAsync()).All(x => !x.ValueJson.Contains("first-secret") && !x.ValueJson.Contains("second-secret") && x.Key.Length <= 64),
                "Tokens are protected at rest and setting keys fit the storage contract");
        transport.FetchUrls["multi"] = "https://gitlab.example.invalid:8443/group/repo";
        await service.FetchAsync(repoId, user, new((await service.ListRemotesAsync(repoId, user)).ConfigVersion, "multi"));
        Assert(transport.Requests.Last().GitCredentials is { Username: "second", Password: "second-secret" }, "Explicit remote fetch uses the host default account");
        await service.SaveCredentialAccountAsync(user, new(first.Host, first.Username, IsDefault: true));
        await service.FetchAsync(repoId, user, new((await service.ListRemotesAsync(repoId, user)).ConfigVersion, "multi"));
        Assert(transport.Requests.Last().GitCredentials is { Username: "first", Password: "first-secret" }, "Changing the default preserves the existing encrypted token");
        transport.FetchUrls["multi"] = "https://second@gitlab.example.invalid:8443/group/repo";
        await service.FetchAsync(repoId, user, new((await service.ListRemotesAsync(repoId, user)).ConfigVersion, "multi"));
        Assert(transport.Requests.Last().GitCredentials is { Username: "second", Password: "second-secret" }, "A URL username selects a non-default account");
        transport.FetchUrls["multi"] = "https://missing@gitlab.example.invalid:8443/group/repo";
        await service.FetchAsync(repoId, user, new((await service.ListRemotesAsync(repoId, user)).ConfigVersion, "multi"));
        Assert(transport.Requests.Last().GitCredentials is null, "An unknown URL username never falls back to another account");
        transport.FetchUrls["multi"] = "https://gitlab.example.invalid/group/repo";
        await service.FetchAsync(repoId, user, new((await service.ListRemotesAsync(repoId, user)).ConfigVersion, "multi"));
        Assert(transport.Requests.Last().GitCredentials is null, "Credentials do not cross ports");
        transport.FetchUrls["multi"] = "https://gitlab.example.invalid:8443/group/repo";
        await service.FetchAsync(repoId, user, new((await service.ListRemotesAsync(repoId, user)).ConfigVersion, "multi", new("once", "transient-secret", false)));
        Assert(transport.Requests.Last().GitCredentials is { Password: "transient-secret" }
            && !(await service.ListCredentialAccountsAsync(user)).Any(x => x.Username == "once"), "Unsaved fetch credentials only apply to the current operation");
        await service.PullAsync(repoId, user, new((await service.GetStatusAsync(repoId, user)).WorkspaceRevision, Remote: "multi", Credentials: new("third", "third-secret")));
        Assert((await service.ListCredentialAccountsAsync(user)).Any(x => x.Username == "third" && x.IsDefault), "Successful pull can save a new account");
        await service.PullAsync(repoId, user, new((await service.GetStatusAsync(repoId, user)).WorkspaceRevision, Branch: "topic", Credentials: new("topic-user", "topic-secret")));
        Assert((await service.ListCredentialAccountsAsync(user)).Any(x => x.Username == "topic-user"), "Non-current branch fetch can save its supplied credential");
        await service.SaveCredentialAccountAsync(user, new(second.Host, second.Username, "rotated-secret", true));
        var restarted = new LocalGitRepositoryService(new(() => new HostGitCredentialStore(factory, new Microsoft.AspNetCore.Http.HttpContextAccessor())), new ForbiddenServiceGit(), protection, NullLogger<LocalGitRepositoryService>.Instance,
            new HostGitRepositoryAccess(services.GetRequiredService<IServiceScopeFactory>(), transport, new HelperMode(), new UserExecutionBackendSelection(UserExecutionBackend.Helper), new FixtureAccessor { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", user.ToString())], "test")) } }));
        await restarted.FetchAsync(repoId, user, new((await restarted.ListRemotesAsync(repoId, user)).ConfigVersion, "multi"));
        Assert(transport.Requests.Last().GitCredentials is { Password: "rotated-secret" }, "A fresh service resolves the rotated token from persistent protected storage");
        Assert(await service.DeleteCredentialAccountAsync(user, second.Id), "A saved account can be deleted");
        Assert((await service.ListCredentialAccountsAsync(user)).Count(x => x.Host == first.Host && x.IsDefault) == 1, "Deleting a default promotes one remaining account");
        Assert(!await service.DeleteCredentialAccountAsync(user, second.Id), "Deleting an absent account reports not found");
        foreach (var remote in new[] { "ssh://gitlab.example.invalid:8443/repo", "http://gitlab.example.invalid:8443/repo", "." })
        {
            await service.PullAsync(repoId, user, new((await service.GetStatusAsync(repoId, user)).WorkspaceRevision, Remote: remote, Credentials: new("explicit", "must-not-forward", false)));
            Assert(transport.Requests.Last(request => request.GitArguments![0] == "pull").GitCredentials is null, "Explicit HTTPS credentials are not attached to SSH, HTTP or local operations");
        }
        foreach (var host in new[] { "http://example.invalid", "https://example.invalid/repo", "user@example.invalid", "example.invalid?token=x", "example.invalid#fragment" })
        {
            try { await service.SaveCredentialAccountAsync(user, new(host, "user", "token")); throw new Exception("Invalid account host accepted"); }
            catch (ArgumentException) { }
        }
        var noSaveUrl = "https://temporary.example.invalid/repo";
        transport.PushUrls["no-save"] = noSaveUrl;
        await service.PushAsync(repoId, user, new(await PushRevision("no-save"), Remote: "no-save", LocalBranch: "main", Credentials: new("once", "push-once", false)));
        Assert(!(await service.ListCredentialAccountsAsync(user)).Any(x => x.Host == "temporary.example.invalid"), "Push respects the nested credential save opt-out");
        transport.PushUrls["unknown"] = "";
        await service.PushAsync(repoId, user, new(await PushRevision("unknown"), Remote: "unknown", LocalBranch: "main"));
        Assert(transport.Requests.Last().GitCredentials is null, "An unresolved push remote cannot borrow another remote's token");
        transport.PushUrls["multi-push"] = "https://read.example.invalid/one\nhttps://write.example.invalid/two";
        var priorPushes = transport.Requests.Count(x => x.GitArguments![0] == "push");
        var refusedPush = await service.PushAsync(repoId, user, new(await PushRevision("multi-push"), Remote: "multi-push", LocalBranch: "main", Credentials: new("explicit", "never-send", false)));
        Assert(!refusedPush.Success && transport.Requests.Count(x => x.GitArguments![0] == "push") == priorPushes,
            "A multi-push remote cannot send one token to different authorities");
        transport.PushUrls["multi-push"] = "https://read.example.invalid/one\nhttps://read.example.invalid/two";
        await service.PushAsync(repoId, user, new(await PushRevision("multi-push"), Remote: "multi-push", LocalBranch: "main"));
        Assert(transport.Requests.Last().GitCredentials is { Password: "topic-secret" }, "Same-identity push URLs can reuse their host credential");
        transport.NetworkAuthenticationFails = true;
        var failedFetch = await service.FetchAsync(repoId, user, new((await service.ListRemotesAsync(repoId, user)).ConfigVersion, "multi", new("failed-user", "failed-secret")));
        Assert(!failedFetch.Success && failedFetch.RequiresCredentials && failedFetch.CredentialHost == "gitlab.example.invalid:8443"
            && !(await service.ListCredentialAccountsAsync(user)).Any(x => x.Username == "failed-user"), "Failed authentication reports the actual host and never persists its supplied token");
        transport.NetworkAuthenticationFails = false;
        var cloneTarget = "https://read.example.invalid/clone-rewrite";
        transport.FetchUrls[cloneTarget] = "https://gitlab.example.invalid:8443/actual";
        var cloneRequestPath = Path.Combine(root, "helper-cloned");
        var cloned = await service.CloneAsync(new(cloneTarget, cloneRequestPath, new("clone-user", "clone-secret")), user);
        Assert(cloned.Result.Success && (await service.ListCredentialAccountsAsync(user)).Any(x => x.Host == "gitlab.example.invalid:8443" && x.Username == "clone-user"),
            "Clone persists its credential against Git's rewritten HTTPS authority");
        Assert(cloned.DestinationPath == cloneRequestPath, "Clone returns its destination without registration");
        foreach (var account in (await service.ListCredentialAccountsAsync(user)).Where(x => x.Host == "gitlab.example.invalid:8443"))
            await service.DeleteCredentialAccountAsync(user, account.Id);
        Assert(!(await service.ListCredentialAccountsAsync(user)).Any(x => x.Host == "gitlab.example.invalid:8443"), "Deleting the last host account removes its saved document");
        Console.WriteLine("Git multi-host account persistence and credential isolation checks passed.");

        foreach (var failure in new[] { "not-worktree", "inaccessible" })
        {
            transport.Failure = failure;
            Assert((await service.DiscoverAsync(path, user, default)).Tree is null, "Failed native query cannot open a worktree");
        }
        transport.Failure = null;
        var calls = transport.Requests.Count;
        Assert((await service.DiscoverAsync("relative/repository", user, default)).Tree is null, "Relative path rejected");
        Assert(transport.Requests.Count == calls, "Relative paths are rejected before user execution");
        Console.WriteLine("Git worktree identity checks passed.");
    }

    internal static async Task<GitWorktreeTarget> BindAsync(IGitRepositoryService service, string path, Guid user)
    {
        var tree = (await service.DiscoverAsync(path, user, default)).Tree ?? throw new Exception("Missing test worktree");
        return new(user, tree.Root, GitDirectoryIdentity.Read(tree.Root), GitDirectoryIdentity.Read(tree.GitDirectory),
            GitDirectoryIdentity.Read(tree.CommonDirectory));
    }

    private static void Assert(bool condition, string message)
    { if (!condition) throw new Exception(message); }
    private sealed class Factory(DbContextOptions<RelaxKonOsDbContext> options) : IDbContextFactory<RelaxKonOsDbContext>
    { public RelaxKonOsDbContext CreateDbContext() => new(options); }
    private sealed class ForbiddenServiceGit : IHostGitCli
    { public string? ResolveGitPath() => throw new Exception("Helper operations must not resolve Git as the Server account."); }
    private sealed class HelperMode : IServerModeResolver
    {
        public ServerMode Mode => ServerMode.System;
        public ServerCapabilitiesDto Describe() => throw new NotSupportedException();
        public bool Supports(ServerHostFeature feature) => true;
    }
    private sealed class FixtureAccessor : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }
    private sealed class Resolver(UserExecutionContext context) : IUserExecutionContextResolver
    { public UserExecutionContext Resolve(ClaimsPrincipal principal) => context; }
    private sealed class Transport : IUserExecutionTransport
    {
        public List<UserExecutionRequest> Requests { get; } = [];
        public string? Failure { get; set; }
        public Dictionary<string, string> Configuration { get; } = new();
        public Dictionary<string, string> FetchUrls { get; } = new();
        public Dictionary<string, string> PushUrls { get; } = new();
        /// <summary>Simulates a working directory the effective identity cannot enter at all.</summary>
        public bool Plain { get; set; }
        public bool Missing { get; set; }
        public string? ReplaceDirectory { get; set; }
        private int _matchingReads;
        public bool NetworkAuthenticationFails { get; set; }
        public Task<UserExecutionResult> ExecuteAsync(UserExecutionRequest request, CancellationToken cancellationToken = default)
        {
            if (request.Operation == UserExecutionOperationKind.GitDirectoryIdentity)
            {
                Assert(request.Identity.StableIdentity == "1000" && request.Path is not null && request.GitArguments is null,
                    "Directory locks must use the effective identity without Git arguments");
                return Task.FromResult(new UserExecutionResult(true, Convert.ToBase64String(
                    JsonSerializer.SerializeToUtf8Bytes(request.Path == ReplaceDirectory && ++_matchingReads > 1
                        ? "fixture:replaced" : "fixture:" + request.Path))));
            }
            if (request.Operation == UserExecutionOperationKind.GitPlainRevision)
                return Task.FromResult(new UserExecutionResult(true, Convert.ToBase64String(
                    JsonSerializer.SerializeToUtf8Bytes(new string('a', 64)))));
            Requests.Add(request);
            if (Plain && request.GitArguments![0] == "rev-parse" && !Missing)
                return Task.FromResult(new UserExecutionResult(true, Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(
                    new { Success = false, ExitCode = 128, Output = "", Error = "no repository" }, RelaxKonOsJsonOptions.Default))));
            if (Missing) return Task.FromResult(new UserExecutionResult(false, null, "path not found", UserExecutionProblemCode.NotFound));
            if (Failure == "inaccessible") return Task.FromResult(new UserExecutionResult(false));
            if (Failure == "dubious-ownership")
            {
                // What Git 2.35+ prints for a work tree owned by another account.
                var refused = new
                {
                    Success = false,
                    ExitCode = 128,
                    Output = "",
                    Error = "fatal: detected dubious ownership in repository at '/home/nanami/repository'\nTo add an exception for this directory, call:\n\n\tgit config --global --add safe.directory /home/nanami/repository\n",
                };
                return Task.FromResult(new UserExecutionResult(true, Convert.ToBase64String(
                    JsonSerializer.SerializeToUtf8Bytes(refused, RelaxKonOsJsonOptions.Default))));
            }
            if (NetworkAuthenticationFails && request.GitArguments![0] is "fetch" or "pull" or "push" or "clone")
                return Task.FromResult(new UserExecutionResult(true, Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(
                    new { Success = false, ExitCode = 128, Output = "", Error = "fatal: Authentication failed" }, RelaxKonOsJsonOptions.Default))));
            var isWorktree = request.GitArguments!.SequenceEqual(["rev-parse", "--is-inside-work-tree"]);
            var arguments = request.GitArguments!;
            string? configured = null;
            if (arguments is ["rev-parse", "--is-inside-work-tree", "--is-bare-repository"]) configured = Failure == "not-worktree" ? "false\nfalse\n" : "true\nfalse\n";
            else if (arguments is ["rev-parse", "--path-format=absolute", "--show-toplevel", "--absolute-git-dir", "--git-common-dir"])
                configured = $"{request.Path}\n{request.Path}/.git\n{request.Path}/.git\n";
            else if (arguments is ["symbolic-ref", "--quiet", "HEAD"]) configured = "refs/heads/main";
            else if (arguments[0] == "symbolic-ref") configured = "main";
            else if (arguments is ["config", "--get", var key]) Configuration.TryGetValue(key, out configured);
            else if (arguments[0] == "remote" && arguments.Count > 1 && arguments[1] == "get-url")
                (arguments.Contains("--push") ? PushUrls : FetchUrls).TryGetValue(arguments[^1], out configured);
            else if (arguments is ["remote"]) configured = string.Join('\n', FetchUrls.Keys);
            else if (arguments is ["ls-remote", "--get-url", var fetchRemote])
                configured = FetchUrls.TryGetValue(fetchRemote, out var fetchUrl) ? fetchUrl : fetchRemote;
            else if (arguments[0] == "rev-list") configured = "0";
            else if (arguments[0] == "rev-parse" && !isWorktree) configured = new string('a', 40);
            var result = new { Success = true, ExitCode = 0, Output = request.GitArguments!.SequenceEqual(["--version"])
                ? "git version test-helper\n" : isWorktree && Failure == null ? "true\n" : configured ?? "", Error = "" };
            return Task.FromResult(new UserExecutionResult(true, Convert.ToBase64String(
                JsonSerializer.SerializeToUtf8Bytes(result, RelaxKonOsJsonOptions.Default))));
        }
    }
}
