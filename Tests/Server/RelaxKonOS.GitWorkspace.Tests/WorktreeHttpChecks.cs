using System.Net;
using System.Reflection;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Files;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Git;
using RelaxKonOS.ServerModule.Git.Contracts;

internal static class WorktreeHttpChecks
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string link, string existing, nint reserved);
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "link")]
    private static extern int Link(string existing, string link);

    internal static async Task RunAsync(string root, string sub, ClaimsPrincipal principal,
        IGitRepositoryService git, IGitRepositoryHost host, GitWorktreeResolver resolver, GitWorktreeAuthorization auth,
        IGitFavoriteStore favorites, Guid otherSession, (Guid Login, Guid Workspace) peer, Action<ClaimsPrincipal> expireCurrent, Action<bool, string> check)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddHttpContextAccessor();
        var control = true;
        builder.Services.AddAuthorization(o =>
        {
            RelaxKonOS.Server.Startup.AuthenticationServiceRegistration.AddWorkspacePolicies(o, (_, manage) => !manage || control);
            o.AddPolicy(FileAuthorizationPolicies.Write, p => p.RequireClaim("write"));
            o.AddPolicy(FileAuthorizationPolicies.Manage, p => p.RequireAuthenticatedUser());
        });
        builder.Services.AddSingleton(host);
        builder.Services.AddSingleton(new GitWorktreeSearch(TimeProvider.System));
        var instrumented = DispatchProxy.Create<IGitRepositoryService, GitOperationProbe>();
        var probe = (GitOperationProbe)instrumented;
        probe.Service = git;
        builder.Services.AddSingleton(instrumented);
        builder.Services.AddSingleton(resolver);
        builder.Services.AddSingleton(auth);
        builder.Services.AddSingleton(favorites);
        builder.Services.AddScoped<GitTextEditor>();
        await using var app = builder.Build();
        var activePrincipal = principal;
        app.Use(async (context, next) =>
        {
            context.User = activePrincipal;
            await next();
        });
        app.UseAuthorization();
        app.MapGitEndpoints();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var json = RelaxKonOsJsonOptions.Default;
        var list = new Claim("list", "true");
        var identity = (ClaimsIdentity)principal.Identity!;
        var controller = new Claim("role", "controller");
        identity.AddClaim(controller);
        identity.AddClaim(list);
        identity.AddClaim(new Claim("write", "true"));
        ClaimsPrincipal InPeerWorkspace()
        {
            var copy = identity.Clone();
            copy.RemoveClaim(copy.FindFirst("workspace_id")!);
            copy.RemoveClaim(copy.FindFirst("sid")!);
            copy.AddClaims([new("workspace_id", peer.Workspace.ToString()), new("sid", peer.Login.ToString())]);
            return new(copy);
        }
        async Task<GitDiscoveryPage> DiscoverAsync(GitDiscoverRequest query, int status = 200)
        {
            using var response = await client.PostAsJsonAsync(GitApiRoutes.DiscoverWorktrees, query, json);
            check((int)response.StatusCode == status, $"HTTP discovery expected {status}, got {response.StatusCode}");
            return status == 200 ? (await response.Content.ReadFromJsonAsync<GitDiscoveryPage>(json))! : null!;
        }
        await DiscoverAsync(new([root], 4), 400);
        var dispatch = (GitDispatchProbe)host;
        dispatch.BeforeSearch = () => identity.RemoveClaim(identity.FindFirst("list")!);
        try { await DiscoverAsync(new([root], 0), 403); }
        finally { identity.AddClaim(list); }
        check(dispatch.BeforeSearch == null && dispatch.CompletedSearches == 0,
            "HTTP loss of list permission after root identity prevents native directory enumeration");
        using var retired = await client.PostAsync(GitApiRoutes.Favorites.Replace("/favorites", "/engine/install"), null);
        check(retired.StatusCode == HttpStatusCode.NotFound, "HTTP retired engine install route is absent");
        var exact = await DiscoverAsync(new([root], 0));
        check(exact.Observation.Items.Count == 1 && exact.NextCursor == null, "HTTP marker check at depth limit");
        var searchTree = Directory.CreateTempSubdirectory("git-search-");
        try
        {
            for (var i = 0; i < 51; i++)
            {
                var child = searchTree.CreateSubdirectory($"project{i}");
                await File.WriteAllTextAsync(Path.Combine(child.FullName, ".git"),
                    "gitdir: " + Path.Combine(root, ".git").Replace('\\', '/') + "\n");
            }
            check((await DiscoverAsync(new([searchTree.FullName], 0))).Observation.Items.Count == 0, "HTTP depth boundary");
            var query = new GitDiscoverRequest([searchTree.FullName], 1);
            var page = await DiscoverAsync(query);
            check(page.NextCursor != null && page.Observation.Summary.Outcome == ObservationOutcome.Partial,
                "HTTP discovery returns an incomplete page");
            var workspace = identity.FindFirst("workspace_id")!;
            identity.RemoveClaim(workspace);
            identity.AddClaim(new Claim("workspace_id", Guid.NewGuid().ToString()));
            try { await DiscoverAsync(query with { Cursor = page.NextCursor }, 403); }
            finally
            {
                identity.RemoveClaim(identity.FindFirst("workspace_id")!);
                identity.AddClaim(workspace);
            }
            activePrincipal = InPeerWorkspace();
            try { await DiscoverAsync(query with { Cursor = page.NextCursor }, 409); }
            finally { activePrincipal = principal; }
            var paths = page.Observation.Items.Select(item => item.RootPath).ToList();
            for (var i = 0; i < 20 && page.NextCursor != null; i++)
            {
                var next = query with { Cursor = page.NextCursor };
                await DiscoverAsync(next with { MaxDepth = 2 }, 409);
                page = await DiscoverAsync(next);
                await DiscoverAsync(next, 409);
                paths.AddRange(page.Observation.Items.Select(item => item.RootPath));
            }
            check(page.NextCursor == null && paths.Count == 51 && paths.Distinct().Count() == 51,
                $"HTTP discovery returned {paths.Count} projects across pages");
        }
        finally
        {
            searchTree.Delete(true);
            identity.RemoveClaim(identity.FindFirst("list")!);
        }
        async Task<GitResolveResult> InspectAsync(string path)
        {
            using var response = await client.PostAsJsonAsync(GitApiRoutes.ResolveWorktree, new GitResolveWorktreeRequest(path), json);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<GitResolveResult>(json))!;
        }
        async Task<int> InitializeAsync(string path, string? revision)
        {
            using var response = await client.PostAsJsonAsync(GitApiRoutes.Init, new GitInitRequest(path, revision), json);
            return (int)response.StatusCode;
        }
        var plainRoot = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "git-plain-" + Guid.NewGuid().ToString("N")));
        try
        {
            var parent = plainRoot.FullName;
            var candidate = Directory.CreateDirectory(Path.Combine(parent, "ordinary")).FullName;
            var proof = RelaxKonOS.Protocol.UserExecution.GitDirectoryIdentity.PlainRevision(candidate);
            check(proof.Length == 64, "Ordinary directory has an independently verified native identity");
            var observed = await InspectAsync(candidate);
            check(observed is { Kind: GitResolveKind.PlainDirectory, DirectoryRevision.Length: 64, Worktree: null }
                && !Directory.Exists(Path.Combine(candidate, ".git")), $"HTTP confirms a plain directory without initializing it ({observed.Kind}, {observed.Problem})");
            check(await InitializeAsync(candidate, null) == 428 && await InitializeAsync(candidate, "wrong") == 400,
                "HTTP initialization requires a well-formed precondition");
            Directory.Move(candidate, candidate + "-old");
            Directory.CreateDirectory(candidate);
            check(await InitializeAsync(candidate, observed.DirectoryRevision) == 409
                && !Directory.Exists(Path.Combine(candidate, ".git")), "HTTP rejects directory replacement before initialization");
            var marker = Path.Combine(candidate, ".git");
            await File.WriteAllTextAsync(marker, "gitdir: missing");
            check((await InspectAsync(candidate)).Kind == GitResolveKind.Unavailable
                && await InitializeAsync(candidate, observed.DirectoryRevision) == 409
                && await File.ReadAllTextAsync(marker) == "gitdir: missing", "HTTP never initializes over broken metadata");
            File.Delete(marker);
            var damaged = Directory.CreateDirectory(Path.Combine(parent, "damaged.git")).FullName;
            Directory.CreateDirectory(Path.Combine(damaged, "objects"));
            Directory.CreateDirectory(Path.Combine(damaged, "refs"));
            check((await InspectAsync(damaged)).Kind == GitResolveKind.Unavailable,
                "HTTP never offers initialization for a bare repository missing HEAD");
            var child = await InspectAsync(candidate);
            var outside = await InspectAsync(parent);
            var attempts = await Task.WhenAll(InitializeAsync(parent, outside.DirectoryRevision),
                InitializeAsync(parent, outside.DirectoryRevision));
            check(attempts.Order().SequenceEqual([200, 409]) && (await InspectAsync(parent)).Worktree?.HeadKind == GitHeadKind.Unborn,
                "HTTP competing initialization has one winner and returns an unborn branch on reinspection");
            check(await InitializeAsync(candidate, child.DirectoryRevision) == 409
                && !Directory.Exists(marker) && (await InspectAsync(candidate)).Worktree?.RootPath == parent,
                "HTTP rejects a stale initialization when a parent worktree appears");
        }
        finally { plainRoot.Delete(true); }
        using var resolved = await client.PostAsJsonAsync(GitApiRoutes.ResolveWorktree, new GitResolveWorktreeRequest(sub), json);
        resolved.EnsureSuccessStatusCode();
        var tree = (await resolved.Content.ReadFromJsonAsync<GitResolveResult>(json))!.Worktree!;
        string Route(string pattern) => pattern.Replace("{id}", tree.WorktreeRef);
        check(tree.RootPath == root && (await client.GetFromJsonAsync<GitFavoriteDto[]>(GitApiRoutes.Favorites, json))!.Length == 0,
            "HTTP opens a subdirectory at the worktree root without creating a favorite");
        check((await client.GetAsync(GitApiRoutes.Status.Replace("{id}", Guid.NewGuid().ToString()))).StatusCode == HttpStatusCode.NotFound
            && (await client.GetAsync($"/{RelaxKonOsEndpoints.ApiVersionPrefix}/git/repositories")).StatusCode == HttpStatusCode.NotFound,
            "HTTP rejects old registration identifiers and routes");
        async Task CheckReadBoundaryAsync(string name, Func<Task<HttpResponseMessage>> read, string claim)
        {
            var previous = identity.FindFirst(claim)!;
            var completed = false;
            probe.AfterOperation = () =>
            {
                completed = true;
                identity.RemoveClaim(previous);
                if (claim == "workspace_id") identity.AddClaim(new Claim(claim, Guid.NewGuid().ToString()));
            };
            try
            {
                using var response = await read();
                check(completed && response.StatusCode == HttpStatusCode.Forbidden &&
                    response.Headers.CacheControl?.NoStore == true && (await response.Content.ReadAsByteArrayAsync()).Length == 0,
                    $"HTTP {name} withholds completed native read after {claim} changes");
            }
            finally
            {
                probe.AfterOperation = null;
                if (completed)
                {
                    if (identity.FindFirst(claim) is { } replacement) identity.RemoveClaim(replacement);
                    identity.AddClaim(previous);
                }
            }
            using var restored = await read();
            check(restored.IsSuccessStatusCode && restored.Headers.CacheControl?.NoStore == true,
                $"HTTP {name} recovers under original scope without caching");
        }
        await CheckReadBoundaryAsync("engine", () => client.GetAsync(GitApiRoutes.EngineStatus), "read");
        using var savedAccount = await client.PutAsJsonAsync(GitApiRoutes.CredentialAccounts,
            new GitCredentialAccountRequest("example.invalid", "fixture", Guid.NewGuid().ToString("N")), json);
        savedAccount.EnsureSuccessStatusCode();
        var account = (await savedAccount.Content.ReadFromJsonAsync<GitCredentialAccountDto>(json))!;
        await CheckReadBoundaryAsync("credential accounts", () => client.GetAsync(GitApiRoutes.CredentialAccounts), "workspace_id");
        using var removedAccount = await client.DeleteAsync(GitApiRoutes.CredentialAccount.Replace("{accountId}", Uri.EscapeDataString(account.Id)));
        check(savedAccount.Headers.CacheControl?.NoStore == true && removedAccount.Headers.CacheControl?.NoStore == true
            && removedAccount.StatusCode == HttpStatusCode.NoContent &&
            (await client.GetFromJsonAsync<GitCredentialAccountDto[]>(GitApiRoutes.CredentialAccounts, json))!.Length == 0,
            "HTTP account write and deletion are uncached and remove only the test account");
        await CheckReadBoundaryAsync("status", () => client.GetAsync(Route(GitApiRoutes.Status)), "workspace_id");
        await CheckReadBoundaryAsync("tags", () => client.GetAsync(Route(GitApiRoutes.ListTags)), "read");
        await CheckReadBoundaryAsync("export", () => client.PostAsJsonAsync(Route(GitApiRoutes.ExportPatch),
            new GitPatchRequest(), json), "workspace_id");
        var admin = Path.Combine(root, ".git");
        var displaced = root + "-original-admin";
        probe.AfterOperation = () => Directory.Move(admin, displaced);
        try
        {
            using var replaced = await client.GetAsync(Route(GitApiRoutes.Status));
            check(Directory.Exists(displaced) && replaced.StatusCode == HttpStatusCode.NotFound &&
                (await replaced.Content.ReadAsByteArrayAsync()).Length == 0,
                "HTTP native status withheld when admin directory disappears before response");
        }
        finally
        {
            probe.AfterOperation = null;
            if (Directory.Exists(displaced)) Directory.Move(displaced, admin);
        }
        check((await client.GetAsync(Route(GitApiRoutes.Status))).StatusCode == HttpStatusCode.NotFound,
            "HTTP restored directory cannot revive an invalidated reference");
        tree = (await InspectAsync(sub)).Worktree!;
        var temporaryIdentity = identity.Clone();
        temporaryIdentity.RemoveClaim(temporaryIdentity.FindFirst("sid")!);
        temporaryIdentity.AddClaim(new Claim("sid", otherSession.ToString()));
        activePrincipal = new ClaimsPrincipal(temporaryIdentity);
        try
        {
            using var opened = await client.PostAsJsonAsync(GitApiRoutes.ResolveWorktree, new GitResolveWorktreeRequest(sub), json);
            opened.EnsureSuccessStatusCode();
            var other = (await opened.Content.ReadFromJsonAsync<GitResolveResult>(json))!.Worktree!;
            var otherStatus = GitApiRoutes.Status.Replace("{id}", other.WorktreeRef);
            var reads = 0;
            probe.AfterOperation = () => { reads++; expireCurrent(activePrincipal); };
            using var denied = await client.GetAsync(otherStatus);
            using var retry = await client.GetAsync(otherStatus);
            check(reads == 1 && denied.StatusCode == HttpStatusCode.Forbidden &&
                (await denied.Content.ReadAsByteArrayAsync()).Length == 0 && retry.StatusCode == HttpStatusCode.Forbidden,
                "HTTP logout after native Git status suppresses the result and prevents a second read");
        }
        finally
        {
            probe.AfterOperation = null;
            activePrincipal = principal;
        }
        using var survivor = await client.GetAsync(Route(GitApiRoutes.Status));
        check(survivor.IsSuccessStatusCode, "HTTP independent same-account session still reads its own worktree");

        using var created = await client.PostAsJsonAsync(GitApiRoutes.Favorites, new AddGitFavoriteRequest(tree.WorktreeRef, "test"), json);
        created.EnsureSuccessStatusCode();
        var favorite = (await created.Content.ReadFromJsonAsync<GitFavoriteDto>(json))!;
        using var removed = await client.DeleteAsync(GitApiRoutes.Favorite.Replace("{favoriteId}", favorite.FavoriteId)
            + "?revision=" + favorite.Revision);
        check(removed.StatusCode == HttpStatusCode.NoContent, "HTTP removes only the favorite");
        var file = Path.Combine(sub, "草稿.txt");
        var relative = "child folder/草稿.txt";
        var text = Route(GitApiRoutes.TextFile) + "?path=" + Uri.EscapeDataString(relative);
        await File.WriteAllBytesAsync(file, TextFileCodec.Encode("first", "utf-8", true));
        var original = (await client.GetFromJsonAsync<TextFileDto>(text, json))!;
        check(original.Path == relative && original.Bom && original.Content == "first", "HTTP Git text returns a relative path and preserves BOM");
        var change = new SaveTextFileRequest("second", original.Version, original.Encoding, original.Bom);
        using var saved = await client.PutAsJsonAsync(text, change, json);
        saved.EnsureSuccessStatusCode();
        check(File.ReadAllBytes(file).SequenceEqual(TextFileCodec.Encode("second", "utf-8", true)),
            "HTTP Git conditional save preserves original byte encoding");
        using var stale = await client.PutAsJsonAsync(text, change, json);
        using var missing = await client.PutAsJsonAsync(text, change with { ExpectedVersion = "" }, json);
        check(stale.StatusCode == HttpStatusCode.Conflict && (int)missing.StatusCode == 428
            && File.ReadAllBytes(file).SequenceEqual(TextFileCodec.Encode("second", "utf-8", true)),
            "HTTP stale and missing versions cannot overwrite saved content");
        foreach (var invalid in new[] { "../outside", ".git/config", "nested/.GiT/HEAD", "/absolute", "file:stream" })
        {
            using var refused = await client.GetAsync(Route(GitApiRoutes.TextFile) + "?path=" + Uri.EscapeDataString(invalid));
            check(refused.StatusCode == HttpStatusCode.BadRequest, "HTTP refuses unsafe worktree text paths");
        }
        var alias = Path.Combine(root, "second-name.txt");
        check(OperatingSystem.IsWindows() ? CreateHardLinkW(alias, file, 0) : Link(file, alias) == 0,
            "Created a test-only second link to the edited file");
        var current = (await saved.Content.ReadFromJsonAsync<TextFileDto>(json))!;
        try
        {
            using var linkedRead = await client.GetAsync(text);
            using var linkedWrite = await client.PutAsJsonAsync(text, change with { ExpectedVersion = current.Version, Content = "unsafe" }, json);
            check(linkedRead.StatusCode == HttpStatusCode.Conflict && linkedWrite.StatusCode == HttpStatusCode.Conflict
                && File.ReadAllBytes(alias).SequenceEqual(TextFileCodec.Encode("second", "utf-8", true)),
                "HTTP rejects hard-linked Git text without changing either name");
        }
        finally { File.Delete(alias); }
        await File.WriteAllTextAsync(Path.Combine(root, "http-file.txt"), "fixture");
        async Task<GitOperationPreconditions?> ReviewAsync(params string[] paths) =>
            (await client.GetFromJsonAsync<GitStatusDto>(Route(GitApiRoutes.Status), json))!.Review(paths);
        var stageReview = await ReviewAsync("http-file.txt");
        async Task<int> TryStageAsync(GitOperationPreconditions? expected)
        {
            using var response = await client.PostAsJsonAsync(Route(GitApiRoutes.Stage),
                new GitStageRequest(expected, ["http-file.txt"]), json);
            return (int)response.StatusCode;
        }
        check(await TryStageAsync(null) == 428 && await TryStageAsync(new("bad", [])) == 400,
            "HTTP stage rejects missing or malformed review");
        await File.WriteAllTextAsync(Path.Combine(root, "http-file.txt"), "updated");
        check(await TryStageAsync(stageReview) == 409, "HTTP stale untracked bytes cannot enter index");
        using var stage = await client.PostAsJsonAsync(Route(GitApiRoutes.Stage), new GitStageRequest(await ReviewAsync("http-file.txt"), ["http-file.txt"]), json);
        stage.EnsureSuccessStatusCode();
        var status = await client.GetFromJsonAsync<GitStatusDto>(Route(GitApiRoutes.Status), json);
        check((await stage.Content.ReadFromJsonAsync<GitOperationResult>(json))!.Success
            && status!.Staged.Any(x => x.Path == "http-file.txt"), "HTTP stages and reads through the original reference after unfavoriting");
        var console = (await client.GetFromJsonAsync<GitConsoleEntryDto[]>(Route(GitApiRoutes.Console), json))!;
        check(console.Any(x => x.Command.Contains("http-file.txt", StringComparison.Ordinal)),
            "HTTP console receives native stage output from the current scope");
        activePrincipal = InPeerWorkspace();
        try
        {
            var independent = (await InspectAsync(root)).Worktree!;
            var isolated = GitApiRoutes.Console.Replace("{id}", independent.WorktreeRef);
            check((await client.GetFromJsonAsync<GitConsoleEntryDto[]>(isolated, json))!.Length == 0,
                "HTTP console excludes other workspace history even for same user, device and worktree");
        }
        finally { activePrincipal = principal; }
        const string literal = "http-[a].txt";
        const string neighbor = "http-a.txt";
        await File.WriteAllTextAsync(Path.Combine(root, literal), "selected");
        await File.WriteAllTextAsync(Path.Combine(root, neighbor), "untouched");
        using var commit = await client.PostAsJsonAsync(Route(GitApiRoutes.Commit),
            new GitCommitRequest(await ReviewAsync(literal), "literal selection", [literal]), json);
        commit.EnsureSuccessStatusCode();
        status = await client.GetFromJsonAsync<GitStatusDto>(Route(GitApiRoutes.Status), json);
        check((await commit.Content.ReadFromJsonAsync<GitOperationResult>(json))!.Success
            && status!.Staged.Any(x => x.Path == "http-file.txt")
            && status.Untracked.Any(x => x.Path == neighbor)
            && !status.Untracked.Any(x => x.Path == literal), "HTTP commits only the literal selected file");
        await File.WriteAllTextAsync(Path.Combine(root, literal), "changed");
        var beforeEdit = await ReviewAsync(literal);
        await File.WriteAllTextAsync(Path.Combine(root, literal), "changed again");
        using var staleRestore = await client.PostAsJsonAsync(Route(GitApiRoutes.Restore), new GitRestoreRequest(beforeEdit, [literal]), json);
        using var staleCommit = await client.PostAsJsonAsync(Route(GitApiRoutes.Commit),
            new GitCommitRequest(beforeEdit, "stale", [literal]), json);
        check(staleRestore.StatusCode == HttpStatusCode.Conflict && staleCommit.StatusCode == HttpStatusCode.Conflict
            && await File.ReadAllTextAsync(Path.Combine(root, literal)) == "changed again"
            && !(await client.GetFromJsonAsync<GitStatusDto>(Route(GitApiRoutes.Status), json))!.Staged.Any(x => x.Path == literal),
            "HTTP same-status edits block stale restore and commit before staging");
        using var restore = await client.PostAsJsonAsync(Route(GitApiRoutes.Restore),
            new GitRestoreRequest(await ReviewAsync(literal), [literal]), json);
        restore.EnsureSuccessStatusCode();
        check((await restore.Content.ReadFromJsonAsync<GitOperationResult>(json))!.Success
            && await File.ReadAllTextAsync(Path.Combine(root, literal)) == "selected"
            && await File.ReadAllTextAsync(Path.Combine(root, neighbor)) == "untouched",
            "HTTP restores a bracketed path without wildcard expansion");
        async Task<int> UnstageAsync(string? revision)
        {
            using var response = await client.PostAsJsonAsync(Route(GitApiRoutes.Unstage),
                new GitUnstageRequest(revision, ["http-file.txt"]), json);
            return (int)response.StatusCode;
        }
        check(await UnstageAsync(null) == 428 && await UnstageAsync("bad") == 400,
            "HTTP unstage requires a valid status revision");
        var reviewed = (await client.GetFromJsonAsync<GitStatusDto>(Route(GitApiRoutes.Status), json))!;
        await File.WriteAllTextAsync(Path.Combine(root, "http-file.txt"), "other window");
        using var restage = await client.PostAsJsonAsync(Route(GitApiRoutes.Stage),
            new GitStageRequest(await ReviewAsync("http-file.txt"), ["http-file.txt"]), json);
        restage.EnsureSuccessStatusCode();
        check(await UnstageAsync(reviewed.StatusRevision) == 409, "HTTP rejects an obsolete index blob");
        var latest = (await client.GetFromJsonAsync<GitStatusDto>(Route(GitApiRoutes.Status), json))!;
        check(latest.Staged.Select(x => x.Path).SequenceEqual(reviewed.Staged.Select(x => x.Path)) && latest.StatusRevision != reviewed.StatusRevision
            && await UnstageAsync(latest.StatusRevision) == 200
            && !(await client.GetFromJsonAsync<GitStatusDto>(Route(GitApiRoutes.Status), json))!.Staged.Any()
            && await File.ReadAllTextAsync(Path.Combine(root, "http-file.txt")) == "other window",
            "HTTP fresh unstage preserves working bytes even when displayed paths were identical");
        var pullReview = (await client.GetFromJsonAsync<GitStatusDto>(Route(GitApiRoutes.Status), json))!;
        await File.WriteAllTextAsync(Path.Combine(root, "http-file.txt"), "edited before pull");
        using var stalePull = await client.PostAsJsonAsync(Route(GitApiRoutes.Pull),
            new GitPullRequest(pullReview.WorkspaceRevision, "ff-only", ".", "new-branch"), json);
        using var staleFetch = await client.PostAsJsonAsync(Route(GitApiRoutes.Fetch),
            new GitFetchRequest(new string('a', 64), "."), json);
        check(stalePull.StatusCode == HttpStatusCode.Conflict && staleFetch.StatusCode == HttpStatusCode.Conflict
            && !File.Exists(Path.Combine(root, ".git", "FETCH_HEAD")), "HTTP stale pull and fetch stop before touching FETCH_HEAD");
        var tags = Route(GitApiRoutes.CreateTag);
        using var tagMissing = await client.PostAsJsonAsync(tags, new GitTagCreateRequest("test-review"), json);
        using var tagObsolete = await client.PostAsJsonAsync(tags + "?expectedRevision=" + pullReview.WorkspaceRevision,
            new GitTagCreateRequest("test-review"), json);
        check((int)tagMissing.StatusCode == 428 && tagObsolete.StatusCode == HttpStatusCode.Conflict,
            "HTTP tag creation rejects missing and stale workspace revisions");
        var tagReview = (await client.GetFromJsonAsync<GitStatusDto>(Route(GitApiRoutes.Status), json))!;
        var priorCalls = probe.TagCalls;
        var write = identity.FindFirst("write")!;
        var tagPath = Path.Combine(root, ".git", "refs", "tags", "test-review");
        Task<HttpResponseMessage> TagAsync() => client.PostAsJsonAsync(tags + "?expectedRevision=" + tagReview.WorkspaceRevision,
            new GitTagCreateRequest("test-review"), json);
        identity.RemoveClaim(identity.FindFirst("role")!);
        var observer = new Claim("role", "observer");
        identity.AddClaim(observer);
        await DiscoverAsync(new([root], 0), 403);
        identity.AddClaim(list);
        await DiscoverAsync(new([root], 0));
        identity.RemoveClaim(identity.FindFirst("list")!);
        using var observerStatus = await client.GetAsync(Route(GitApiRoutes.Status));
        using var rejectedTag = await TagAsync();
        using var rejectedAccount = await client.GetAsync(GitApiRoutes.CredentialAccounts);
        using var rejectedFavorite = await client.PostAsJsonAsync(GitApiRoutes.Favorites,
            new AddGitFavoriteRequest(tree.WorktreeRef, "observer"), json);
        check(observerStatus.IsSuccessStatusCode && rejectedTag.StatusCode == HttpStatusCode.Forbidden
            && rejectedAccount.StatusCode == HttpStatusCode.Forbidden && rejectedFavorite.StatusCode == HttpStatusCode.Forbidden
            && probe.TagCalls == priorCalls && !File.Exists(tagPath),
            "HTTP workspace observer can discover and inspect but cannot tag, save favorites or list credentials with file write");
        identity.RemoveClaim(identity.FindFirst("role")!);
        identity.AddClaim(controller);
        identity.RemoveClaim(write);
        using var readOnly = await TagAsync();
        check(readOnly.StatusCode == HttpStatusCode.Forbidden && probe.TagCalls == priorCalls && !File.Exists(tagPath),
            "HTTP read-only login cannot dispatch tag creation");
        identity.AddClaim(write);
        probe.BeforeTag = () => identity.RemoveClaim(write);
        using var revoked = await TagAsync();
        check(revoked.StatusCode == HttpStatusCode.Forbidden && probe.TagCalls == priorCalls + 1 && !File.Exists(tagPath),
            "HTTP write revoked before native lock prevents tag creation");
        probe.BeforeTag = null;
        identity.AddClaim(write);
        dispatch.AfterLock = () => control = false;
        dispatch.AfterCheck = () => control = true;
        using var lostUnderLock = await TagAsync();
        check(dispatch.Triggered && lostUnderLock.StatusCode == HttpStatusCode.Forbidden &&
            control && identity.HasClaim("write", "true") && !File.Exists(tagPath) && lostUnderLock.Headers.CacheControl?.NoStore == true,
            "HTTP temporary revocation before native Git dispatch under lease latches denial and leaves tag absent");
        priorCalls++;
        probe.AfterOperation = () => identity.RemoveClaim(write);
        using var tagCreated = await client.PostAsJsonAsync(tags + "?expectedRevision=" + tagReview.WorkspaceRevision,
            new GitTagCreateRequest("test-review"), json);
        probe.AfterOperation = null;
        identity.AddClaim(write);
        check(probe.TagCalls == priorCalls + 2 && tagCreated.StatusCode == HttpStatusCode.Forbidden && File.Exists(tagPath)
            && tagCreated.Headers.CacheControl?.NoStore == true && (await tagCreated.Content.ReadAsByteArrayAsync()).Length == 0,
            "HTTP write revoked after native tag creation suppresses response without replay");
        using var outdatedBranch = await client.PostAsJsonAsync(Route(GitApiRoutes.Branches) + "?expectedRevision=" + tagReview.WorkspaceRevision,
            new GitBranchCreateRequest("outdated"), json);
        check(outdatedBranch.StatusCode == HttpStatusCode.Conflict && !File.Exists(Path.Combine(root, ".git", "refs", "heads", "outdated")),
            "HTTP changed refs invalidate old branch creation even with unchanged HEAD and files");
        var remotes = Route(GitApiRoutes.Remotes);
        var byName = Route(GitApiRoutes.RemoteByName).Replace("{name}", "review");
        var initial = (await client.GetFromJsonAsync<GitRemoteSnapshot>(remotes, json))!;
        var remote = new GitRemoteRequest("review", "https://example.invalid/original");
        string Version(GitRemoteSnapshot snapshot) => "?expectedConfigVersion=" + snapshot.ConfigVersion;
        using var missingConfig = await client.PostAsJsonAsync(remotes, remote, json);
        using var malformed = await client.DeleteAsync(byName + "?expectedConfigVersion=bad");
        check((int)missingConfig.StatusCode == 428 && malformed.StatusCode == HttpStatusCode.BadRequest,
            "HTTP remote management requires a config revision even for an empty list");
        using var added = await client.PostAsJsonAsync(remotes + Version(initial), remote, json);
        added.EnsureSuccessStatusCode();
        var configured = (await client.GetFromJsonAsync<GitRemoteSnapshot>(remotes, json))!;
        var update = remote with { Url = "https://example.invalid/new" };
        using var changed = await client.PutAsJsonAsync(byName + Version(configured), update, json);
        changed.EnsureSuccessStatusCode();
        using var obsolete = await client.PutAsJsonAsync(byName + Version(configured), remote, json);
        using var remove = await client.DeleteAsync(byName + Version(configured));
        var latestConfig = (await client.GetFromJsonAsync<GitRemoteSnapshot>(remotes, json))!;
        check(obsolete.StatusCode == HttpStatusCode.Conflict && remove.StatusCode == HttpStatusCode.Conflict
            && latestConfig.Items.Single(item => item.Name == "review").FetchUrl == update.Url,
            "HTTP stale edits and deletes preserve another window's remote");
        using var removedRemote = await client.DeleteAsync(byName + Version(latestConfig));
        check(removedRemote.IsSuccessStatusCode && (await client.GetFromJsonAsync<GitRemoteSnapshot>(remotes, json))!
            .Items.All(item => item.Name != "review"), "HTTP reviewed remote removal succeeds");
    }
}

internal class GitDispatchProbe : DispatchProxy
{
    internal IGitRepositoryHost Host { get; set; } = null!;
    internal Action? AfterLock { get; set; }
    internal Action? AfterCheck { get; set; }
    internal bool Triggered { get; private set; }
    internal Action? BeforeSearch { get; set; }
    internal int CompletedSearches { get; private set; }
    private bool _leased;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == nameof(IGitRepositoryHost.SearchDirectoryAsync))
        {
            BeforeSearch?.Invoke();
            BeforeSearch = null;
            return SearchAsync((Task<GitDirectoryPage>)targetMethod.Invoke(Host, args)!);
        }
        if (targetMethod.Name == nameof(IGitRepositoryHost.RequireCurrentAsync) && _leased && AfterLock != null)
            return CheckAsync((CancellationToken)args![0]!);
        var result = targetMethod.Invoke(Host, args);
        return result is Task<IDisposable?> lease && AfterLock != null ? TrackAsync(lease) : result;
    }

    private async Task<GitDirectoryPage> SearchAsync(Task<GitDirectoryPage> pending)
    {
        var page = await pending;
        CompletedSearches++;
        return page;
    }

    private async Task<IDisposable?> TrackAsync(Task<IDisposable?> pending)
    {
        var lease = await pending;
        _leased = lease != null;
        return lease;
    }

    private async Task CheckAsync(CancellationToken ct)
    {
        Triggered = true;
        AfterLock!();
        AfterLock = null;
        try { await Host.RequireCurrentAsync(ct); }
        finally { AfterCheck!(); }
    }
}

internal class GitOperationProbe : DispatchProxy
{
    internal IGitRepositoryService Service { get; set; } = null!;
    internal Action? BeforeTag { get; set; }
    internal int TagCalls { get; private set; }
    internal Action? AfterOperation { get; set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == nameof(IGitRepositoryService.CreateTagAsync))
        {
            TagCalls++;
            BeforeTag?.Invoke();
        }
        var result = targetMethod.Invoke(Service, args);
        return result switch
        {
            Task<GitOperationResult> operation => ObserveAsync(operation),
            Task<GitEngineStatusDto> engine => ObserveAsync(engine),
            Task<IReadOnlyList<GitCredentialAccountDto>> accounts => ObserveAsync(accounts),
            Task<GitStatusDto> status => ObserveAsync(status),
            Task<IReadOnlyList<GitTagDto>> tags => ObserveAsync(tags),
            Task<GitPatchDto> patch => ObserveAsync(patch),
            _ => result
        };
    }

    private async Task<T> ObserveAsync<T>(Task<T> read)
    {
        var value = await read;
        AfterOperation?.Invoke();
        return value;
    }
}
