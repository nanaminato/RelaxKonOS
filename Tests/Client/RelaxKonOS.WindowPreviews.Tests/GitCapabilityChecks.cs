using RelaxKonOS.Protocol.Workspace;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.App.Git;
using RelaxKonOS.App.Git.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Git;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.Files;

internal static class GitCapabilityChecks
{
    public static async Task RunAsync(ShellSettings settings, ISystemLanguage language)
    {
        var auth = WorkspaceRecoveryChecks.Login();
        var session = (WorkspaceLoginFixture)(object)auth;
        var permissions = new CertificateCapabilityChecks.Permission("relaxkonos.git");
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "git-memory.json"));
        var transport = new GitTransport();
        using var http = new HttpClient(new AuthenticatedHttpHandler(auth) { InnerHandler = transport });
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        windows.Attach(new Canvas { Width = 1280, Height = 900 });
        var navigation = new PackageNavigationProbe(permissions);
        var factory = new ExternalAppContextFactory(permissions, navigation, language, settings, null!, auth, null!,
            windows, null!, new ExplorerClient(http, auth, memory),
            new SshDesktopSession(null!, settings), null!, null!, null!, null!, navigation, memory, null!,
            null!, null!, null!, git: new RemoteGitClient(http, auth));
        using var lifetime = new CancellationTokenSource();
        var manifest = new ApplicationManifest(new AppId("relaxkonos.git"), "Git");
        var context = factory.Create(manifest, lifetime.Token);
        var git = context.Git;

        if ((await context.ServerFiles.GetEntryAsync("/occupied")).Status != AppCapabilityResult.PermissionDenied)
            throw new InvalidOperationException("An app without file read access could look up an entry.");
        permissions.Granted.Add(AppPermissions.ServerFilesRead);
        var files = new RelaxKonOS.App.CodeEditor.SdkEditorWorkspaceFiles(context.ServerFiles, key => key);
        if (!await files.PathExistsAsync("/occupied", default) || await files.PathExistsAsync("/missing", default))
            throw new InvalidOperationException("The editor adapter did not distinguish existing and missing paths.");

        await RejectAsync<UnauthorizedAccessException>(() => git.ResolveWorktreeAsync(new("/private/project")));
        await RejectAsync<UnauthorizedAccessException>(() => git.ListFavoritesAsync());
        permissions.Granted.Add(AppPermissions.ServerGitRead);
        session.Role = DeviceRole.Observer;
        var resolution = await git.ResolveWorktreeAsync(new("/private/project"));
        if (resolution.Worktree is not { HeadKind: GitHeadKind.Unborn } tree ||
            (await git.GetWorktreeAsync(tree.WorktreeRef)).Revision != tree.Revision)
            throw new InvalidOperationException("Read-only worktree resolution or detail failed.");
        if ((await git.ListFavoritesAsync()).Count != 0) throw new InvalidOperationException("Unexpected test repository.");
        await RejectAsync<UnauthorizedAccessException>(() => git.AddFavoriteAsync(new("wt_test", "name")));
        await RejectAsync<UnauthorizedAccessException>(() => git.RemoveFavoriteAsync("fav_test", "revision"));
        await RejectAsync<UnauthorizedAccessException>(() => git.ListBuildHistoryAsync());
        await RejectAsync<UnauthorizedAccessException>(() => git.GetBuildOperationAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => git.ReviewBuildUninstallAsync(null!));
        await RejectAsync<UnauthorizedAccessException>(() => git.AuthorizeBuildUninstallAsync(null!));
        await RejectAsync<UnauthorizedAccessException>(() => git.RevokeBuildUninstallAsync("invalid"));
        await RejectAsync<UnauthorizedAccessException>(() => git.ReviewBuildHistoryRemovalAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => git.ApplyBuildHistoryRemovalAsync(null!));
        await RejectAsync<UnauthorizedAccessException>(() => git.GetBuildHistoryRemovalReceiptAsync("invalid"));
        await RejectAsync<UnauthorizedAccessException>(() => git.ListBuildCredentialsAsync());
        await RejectAsync<UnauthorizedAccessException>(() => git.ReviewBuildCredentialRemovalAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => git.GetBuildCredentialRemovalReceiptAsync("invalid"));
        await RejectAsync<UnauthorizedAccessException>(() => git.ApplyBuildCredentialRemovalAsync(null!));
        await RejectAsync<UnauthorizedAccessException>(() => git.ListCredentialAccountsAsync());
        await RejectAsync<UnauthorizedAccessException>(() => git.DeleteCredentialAccountAsync("account"));
        if (transport.Calls != 5) throw new InvalidOperationException("Denied file or Git operations reached the HTTP client.");

        var reviewed = new GitUnstageRequest(new string('a', 64), ["selected"]);
        await RejectAsync<UnauthorizedAccessException>(() => git.UnstageAsync(tree.WorktreeRef, reviewed));
        permissions.Granted.Add(AppPermissions.ServerGitManage);
        await RejectAsync<UnauthorizedAccessException>(() => git.ListCredentialAccountsAsync());
        await RejectAsync<UnauthorizedAccessException>(() => git.AddFavoriteAsync(new("wt_test", "blocked")));
        session.Role = DeviceRole.Controller;
        session.OnToken = () => session.Role = DeviceRole.Observer;
        await RejectAsync<InvalidOperationException>(() => git.DeleteCredentialAccountAsync("account"));
        session.OnToken = null;
        session.Role = DeviceRole.Controller;
        session.OnToken = () => permissions.Revision++;
        await RejectAsync<UnauthorizedAccessException>(() => git.DeleteCredentialAccountAsync("account"));
        if (transport.Calls != 5) throw new InvalidOperationException("Git dispatch after grant revision change.");
        Console.WriteLine("PASS Git grant changed before credential dispatch.");
        Console.WriteLine("PASS Git observer resolution, controller grant and token-time control loss.");
        if (await git.UnstageAsync(tree.WorktreeRef, reviewed) is not { Success: false, Operation: "status_changed" })
            throw new InvalidOperationException("An index conflict must reach the picker without a retry.");
        if ((await git.ListFavoritesAsync()).Count != 0) throw new InvalidOperationException("Expected empty favorites.");
        var favorite = await git.AddFavoriteAsync(new("wt_test", "name"));
        await git.RemoveFavoriteAsync(favorite.FavoriteId, favorite.Revision);
        await git.DeleteCredentialAccountAsync("account");
        await BuildCredentialsAsync(git, transport);
        await BuildHistoryAsync(git, transport);
        await BuildUninstallAsync(git, transport);
        transport.BeforeResponse = () => permissions.Revision++;
        await RejectAsync<UnauthorizedAccessException>(() => git.ListFavoritesAsync());
        transport.BeforeResponse = null;
        Console.WriteLine("PASS Git SDK discards a result after grant revision changes.");
        transport.DuringRead = token =>
        {
            session.State = AuthSessionState.Unauthenticated;
            session.NotifyStateChanged();
            session.State = AuthSessionState.Authenticated;
            session.NotifyStateChanged();
            if (!token.IsCancellationRequested)
                throw new InvalidOperationException("Git transport survived a lost login.");
        };
        await RejectAsync<OperationCanceledException>(() => git.ListFavoritesAsync());
        transport.DuringRead = null;
        Console.WriteLine("PASS Git SDK cancels an in-flight read even when the same connection returns before delivery.");
        transport.BeforeResponse = () => session.ServiceId = "http://replacement.invalid";
        await RejectAsync<InvalidOperationException>(() => git.ListFavoritesAsync());
        await RejectAsync<InvalidOperationException>(() => git.ListFavoritesAsync());
        lifetime.Cancel();
        await RejectAsync<OperationCanceledException>(() => git.ListFavoritesAsync());
        if (transport.Calls != 13) throw new InvalidOperationException("A stale or cancelled context issued a Git request.");
        Console.WriteLine("Git SDK read/manage grants, authenticated transport, connection binding and cancellation passed.");

        transport.BeforeResponse = null;
        session.ServiceId = "http://fixture.invalid";
        var callsBeforeActivation = transport.Calls;
        var entry = new GitPackageApp();
        var original = settings.Language;
        try
        {
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
                using var resource = GitLocalization.Open($"Git.Localization.{culture}.json");
                using var labels = System.Text.Json.JsonDocument.Parse(resource);
                var strings = labels.RootElement.GetProperty("Strings");
                string Expected(string key) => key.StartsWith("git.", StringComparison.Ordinal)
                    ? strings.GetProperty(key).GetString()! : LocalizedText.Get(key);
                if (!Expected("git.history.confirmBuild").Contains("{4}") || !Expected("git.build.confirm").Contains("{2}") || string.IsNullOrWhiteSpace(Expected("git.build.lookup")))
                    throw new InvalidOperationException($"Missing Git credential labels for {culture}.");
                navigation.Request = null;
                navigation.SettingsApp = null;
                navigation.Accept = false;
                session.State = AuthSessionState.Unauthenticated;
                await entry.ActivateAsync(factory.Create(entry.Manifest));
                var notice = (ScrollViewer)windows.Windows.Single().View.Content!;
                void CheckNotice(string key)
                {
                    notice.Measure(new Avalonia.Size(320, 180));
                    notice.Arrange(new Avalonia.Rect(0, 0, 320, 180));
                    var content = (StackPanel)notice.Content!;
                    var actions = (WrapPanel)content.Children[1];
                    if (actions.Children.Any(b => b.IsVisible && b.Bounds.Right > actions.Bounds.Width + 1))
                        throw new InvalidOperationException("Git activation actions overflow the narrow window.");
                    if (((TextBlock)content.Children[0]).Text != Expected(key) || transport.Calls != callsBeforeActivation)
                        throw new InvalidOperationException($"Unexpected Git access notice or transport call for {key}.");
                }
                void Click(string key)
                {
                    var content = (StackPanel)notice.Content!;
                    var actions = (WrapPanel)content.Children[1];
                    var button = actions.Children.OfType<Button>().Single(b => b.IsVisible && Equals(b.Content, Expected(key)));
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                CheckNotice("git.login_required.message");
                Click("git.log.retry");
                CheckNotice("git.access.retry_failed");
                if (navigation.Request?.Uri != RelaxKonOsActivationUris.LaunchApplication(entry.Manifest.Id)
                    || navigation.Request.SourceAppId != entry.Manifest.Id)
                    throw new InvalidOperationException("Retry must ask the Shell to create a new session-bound Git context.");
                Click("common.close");
                session.State = AuthSessionState.Authenticated;
                session.Server = new ServerDescriptorDto(HostPlatformKind.Linux, []);
                await entry.ActivateAsync(factory.Create(entry.Manifest));
                notice = (ScrollViewer)windows.Windows.Single().View.Content!;
                CheckNotice("git.access.unavailable");
                Click("common.close");
                session.Server = new ServerDescriptorDto(HostPlatformKind.Linux, [ServerCapabilities.Git]);
                navigation.Request = null;
                permissions.Granted.Remove(AppPermissions.ServerGitRead);
                await entry.ActivateAsync(factory.Create(entry.Manifest));
                notice = (ScrollViewer)windows.Windows.Single().View.Content!;
                CheckNotice("git.access.read");
                Click("git.access.permissions");
                Click("git.log.retry");
                if (navigation.SettingsApp != entry.Manifest.Id || navigation.Request != null)
                    throw new InvalidOperationException("Git must open its own permission settings and wait for a grant.");
                permissions.Granted.Add(AppPermissions.ServerGitRead);
                navigation.Accept = true;
                Click("git.log.retry");
                if (windows.Windows.Count != 0 || navigation.Request?.Uri != RelaxKonOsActivationUris.LaunchApplication(entry.Manifest.Id))
                    throw new InvalidOperationException("Retry did not dismiss the notice after the Shell accepted activation.");
            }
        }
        finally { settings.Language = original; }
        Console.WriteLine("Git sign-in, permission navigation and session-bound retry passed in three languages.");
        await entry.ActivateAsync(factory.Create(entry.Manifest));
        var window = windows.Windows.Single();
        if (window.View.Content is not GitClientWorkspace { DataContext: GitClientViewModel { HasLoadedRepositories: true } }
            || transport.Calls != callsBeforeActivation + 2)
            throw new InvalidOperationException("The Git SDK entry did not open its workspace and load repositories.");
        windows.ForceClose(window);
        var before = transport.Calls;
        await RejectAsync<RelaxKonOsAuthException>(() => new RemoteGitClient(http, auth)
            .SaveCredentialAccountAsync(new("example.invalid", "fixture", "fixture")));
        if (transport.Calls != before + 1) throw new InvalidOperationException("Git credential request replayed.");
        Console.WriteLine("PASS Git credential request suppressed diagnostic body and was sent once on 401.");
        Console.WriteLine("Git external activation opened the workspace, probed Git and loaded repositories through the SDK.");
    }

    private static async Task RejectAsync<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static async Task BuildCredentialsAsync(IServerGit git, GitTransport transport)
    {
        var item = new GitBuildCredentialDto(Guid.NewGuid(), "same name");
        var sibling = item with { Id = Guid.NewGuid() };
        var plan = $"uplan-{Guid.NewGuid():N}";
        var review = new GitCredentialRemovalReview(plan, GitCredentialRemovalReview.Target,
            item.Id, DateTimeOffset.UtcNow.AddMinutes(2), "test-proof");
        var offered = review with { CredentialId = sibling.Id };
        var receipt = new GitCredentialRemovalReceipt(plan, review.DataId, item.Id);
        var applies = 0;
        var lookups = 0;
        var confirmations = 0;

        static HttpResponseMessage Ok(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
        transport.BuildRoute = async request =>
        {
            var basePath = GitApiRoutes.BuildCredentials;
            var path = request.RequestUri!.PathAndQuery;
            if (request.Method == HttpMethod.Get && path == basePath) return Ok(new[] { item, sibling });
            if (request.Method == HttpMethod.Post && path == $"{basePath}/{item.Id:D}/removal/review" && request.Content is null)
                return Ok(offered);
            if (request.Method == HttpMethod.Post && path == $"{basePath}/{item.Id:D}/removal/apply")
            {
                var payload = await request.Content!.ReadFromJsonAsync<GitCredentialRemovalRequest>();
                if (payload != new GitCredentialRemovalRequest(review, review.DataId, item.Id))
                    throw new InvalidOperationException("Incorrect approval.");
                applies++;
                return Ok(receipt with { CredentialId = sibling.Id });
            }
            if (request.Method == HttpMethod.Get && path == $"{basePath}/removal/receipts/{plan}")
            {
                lookups++;
                return Ok(receipt);
            }
            throw new InvalidOperationException("Unexpected build credential request.");
        };
        var vm = new GitClientViewModel(git, key => key == "git.build.confirm" ? "{0} {1} {2}" : key);
        var picker = new GitProjectPickerView(vm);
        vm.ShowConfirmAsync = message =>
        {
            if (message != $"{item.Name} {item.Id} {plan}") throw new InvalidOperationException("Wrong confirmation.");
            return Task.FromResult(++confirmations > 1);
        };
        await vm.LoadBuildCredentialsCommand.ExecuteAsync(null);
        if (!vm.BuildCredentials.SequenceEqual([item, sibling])) throw new InvalidOperationException("Wrong credential list.");
        await vm.RemoveBuildCredentialCommand.ExecuteAsync(item);
        if (vm.BuildCredentialMessage != "git.build.invalidReview") throw new InvalidOperationException("Wrong ID accepted.");
        offered = review with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) };
        await vm.RemoveBuildCredentialCommand.ExecuteAsync(item);
        if (confirmations != 0 || vm.BuildCredentialMessage != "git.build.invalidReview")
            throw new InvalidOperationException("Expired or unrelated review reached confirmation.");
        offered = review;
        await vm.RemoveBuildCredentialCommand.ExecuteAsync(item);
        if (confirmations != 1 || applies != 0 || vm.BuildReceiptPlan != "")
            throw new InvalidOperationException("Cancelled confirmation dispatched.");
        await vm.RemoveBuildCredentialCommand.ExecuteAsync(item);
        if (confirmations != 2 || applies != 1 || vm.BuildReceiptPlan != plan || vm.BuildCredentialMessage != "git.build.unknown"
            || vm.BuildCredentials.Count != 2) throw new InvalidOperationException("Mismatched receipt accepted.");
        await vm.LookupBuildReceiptCommand.ExecuteAsync(null);
        if (lookups != 1 || applies != 1 || !vm.BuildCredentials.SequenceEqual([sibling]) || vm.BuildCredentialsBusy
            || vm.BuildCredentialMessage != "git.build.removed") throw new InvalidOperationException("Receipt recovery failed.");
        await RejectAsync<ArgumentException>(() => git.GetBuildCredentialRemovalReceiptAsync(plan + "/invalid"));
        transport.BuildRoute = null;
        Console.WriteLine("PASS Git project picker credential review, cancellation, mismatched receipt, lookup without reapply and same-name isolation");
    }

    private static async Task BuildHistoryAsync(IServerGit git, GitTransport transport)
    {
        var id = Guid.NewGuid();
        var item = new GitBuildOperationDto(id, "https://example.invalid/source.git", "refs/heads/main",
            new string('a', 40), ".", "Dockerfile", "succeeded", null, "image", "id", DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow, ["internal-log"]);
        var plan = $"uplan-{Guid.NewGuid():N}";
        var review = new GitHistoryRemovalReview(plan, GitHistoryRemovalReview.Target, id, DateTimeOffset.UtcNow.AddMinutes(2), "proof");
        var receipt = new GitHistoryRemovalReceipt(plan, review.DataId, id);
        var submits = 0;
        var confirmations = 0;
        var running = true;
        var lookups = 0;
        static HttpResponseMessage Ok(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
        transport.BuildRoute = async request =>
        {
            var builds = GitApiRoutes.Builds;
            var path = request.RequestUri!.PathAndQuery;
            if (request.Method == HttpMethod.Get && path == builds) return Ok(new[] { item });
            if (request.Method == HttpMethod.Get && path == $"{builds}/{id:D}")
                return Ok(running ? item with { State = "running", FinishedAt = null } : item);
            if (request.Method == HttpMethod.Post && path == $"{builds}/{id:D}/removal/review") return Ok(review);
            if (request.Method == HttpMethod.Post && path == $"{builds}/{id:D}/removal/apply")
            {
                var payload = await request.Content!.ReadFromJsonAsync<GitHistoryRemovalRequest>();
                if (payload != new GitHistoryRemovalRequest(review, review.DataId, id))
                    throw new InvalidOperationException("Wrong build history approval.");
                submits++;
                throw new HttpRequestException("Lost response");
            }
            if (request.Method == HttpMethod.Get && path == $"{builds}/history/removal/receipts/{plan}")
            {
                lookups++;
                return Ok(receipt);
            }
            throw new InvalidOperationException("Unexpected build history route.");
        };
        var vm = new GitClientViewModel(git, key => key == "git.history.confirmBuild" ? "{0} {1} {2} {3} {4}" : key);
        vm.ShowConfirmAsync = message =>
        {
            if (message != $"{id} {item.RepositoryUrl} {item.Reference} {item.CommitSha} {plan}")
                throw new InvalidOperationException("Wrong history confirmation.");
            if (++confirmations == 1) vm.BuildOperationId = Guid.NewGuid().ToString();
            return Task.FromResult(true);
        };
        await vm.LoadBuildHistoryCommand.ExecuteAsync(null);
        vm.SelectedBuild = vm.RecentBuilds.Single();
        if (vm.BuildOperationId != id.ToString() || vm.SelectedBuild.Label.Contains("internal-log"))
            throw new InvalidOperationException("Unexpected history list.");
        await vm.RemoveBuildHistoryCommand.ExecuteAsync(null);
        if (confirmations != 0 || submits != 0 || vm.BuildHistoryMessage != "git.history.unavailable")
            throw new InvalidOperationException("Running build reached confirmation.");
        running = false;
        await vm.RemoveBuildHistoryCommand.ExecuteAsync(null);
        if (vm.SelectedBuild != null || confirmations != 1 || submits != 0)
            throw new InvalidOperationException("Target changed while confirming.");
        vm.BuildOperationId = id.ToString();
        await vm.RemoveBuildHistoryCommand.ExecuteAsync(null);
        if (submits != 1 || vm.HistoryReceiptPlan != plan || vm.BuildHistoryMessage != "git.build.unknown")
            throw new InvalidOperationException("Lost history receipt was not recoverable.");
        await vm.LookupHistoryReceiptCommand.ExecuteAsync(null);
        if (lookups != 1 || submits != 1 || vm.RecentBuilds.Count != 0 || vm.BuildOperationId.Length != 0 ||
            vm.BuildHistoryMessage != "git.history.removedBuild" || vm.BuildHistoryBusy)
            throw new InvalidOperationException("Incorrect history receipt recovery.");
        transport.BuildRoute = null;
        Console.WriteLine("PASS Git build history by ID, running or changed target refused and lost receipt recovered without a second apply");
    }

    private static async Task BuildUninstallAsync(IServerGit git, GitTransport transport)
    {
        var credential = new GitBuildCredentialDto(Guid.NewGuid(), "fixture");
        var operation = new GitBuildOperationDto(Guid.NewGuid(), "https://example.invalid/source.git", "refs/heads/main",
            new string('a', 40), ".", "Dockerfile", "succeeded", null, "image", "id", DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow, ["internal-log"]);
        var expected = new GitBuildUninstallTarget[]
        {
            new("git.history", operation.Id), new("git.credentials", credential.Id)
        };
        foreach (var scenario in new[] { "cancel", "invalid", "lost-access", "partial", "revoke-failed", "ok" })
        {
            var reviews = new List<GitBuildUninstallReview>();
            var issued = new List<string>();
            var revoked = new List<string>();
            var shown = 0;
            var current = true;
            var confirmed = false;
            static HttpResponseMessage Ok(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
            transport.BuildRoute = async request =>
            {
                var path = request.RequestUri!.PathAndQuery;
                if (request.Method == HttpMethod.Get && path == GitApiRoutes.Builds)
                    return Ok(new[] { operation, operation with { Id = Guid.NewGuid(), State = "running", FinishedAt = null } });
                if (request.Method == HttpMethod.Get && path == GitApiRoutes.BuildCredentials) return Ok(new[] { credential });
                if (request.Method != HttpMethod.Post) throw new InvalidOperationException();
                if (path == GitApiRoutes.BuildUninstallReview)
                {
                    var target = await request.Content!.ReadFromJsonAsync<GitBuildUninstallTarget>();
                    if (target != expected[reviews.Count]) throw new InvalidOperationException();
                    var review = new GitBuildUninstallReview($"uplan-{Guid.NewGuid():N}", target!,
                        DateTimeOffset.UtcNow.AddMinutes(2), "private-proof");
                    reviews.Add(review);
                    return Ok(scenario == "invalid" ? review with { Target = expected[1] } : review);
                }
                if (path == GitApiRoutes.BuildUninstallAuthorize)
                {
                    var input = await request.Content!.ReadFromJsonAsync<GitBuildUninstallRequest>();
                    if (!confirmed || input!.Review != reviews[issued.Count] || input.ConfirmedTarget != expected[issued.Count])
                        throw new InvalidOperationException();
                    if (scenario == "partial" && issued.Count == 1) throw new HttpRequestException("private-code");
                    var prefix = issued.Count == 0 ? "ghr" : "gcr";
                    var code = $"{prefix}-{input.ConfirmedTarget.RecordId:N}-{new string('c', 64)}";
                    issued.Add(code);
                    return Ok(new GitBuildUninstallAuthorization(input.Review.PlanId, input.ConfirmedTarget, code, input.Review.ExpiresAt));
                }
                if (path != GitApiRoutes.BuildUninstallRevoke) throw new InvalidOperationException();
                revoked.Add((await request.Content!.ReadFromJsonAsync<GitBuildUninstallRevoke>())!.AuthorizationId);
                return new HttpResponseMessage(scenario == "revoke-failed" ? HttpStatusCode.OK : HttpStatusCode.NoContent);
            };
            var vm = new GitClientViewModel(git, key => key)
            {
                CanManageBuildUninstall = () => current,
                PickBuildUninstallAsync = (items, allowed) => Task.FromResult(allowed() && items.Length == 2
                    ? items.Reverse().ToArray() : null),
                ConfirmBuildUninstallAsync = (rows, allowed) =>
                {
                    confirmed = allowed() && rows.Length == 2 && rows[0].Contains(operation.Id.ToString()) &&
                        rows[1].Contains(credential.Id.ToString()) && rows.All(r => !r.Contains("internal-log") && !r.Contains("private-proof"));
                    if (scenario == "lost-access") current = false;
                    return Task.FromResult(confirmed && scenario != "cancel");
                },
                ShowBuildUninstallAsync = (grants, allowed) =>
                {
                    if (allowed() && grants.Select(g => g.Target).SequenceEqual(expected) &&
                        grants.Select(g => g.AuthorizationId).SequenceEqual(issued)) shown++;
                    return Task.CompletedTask;
                }
            };
            await vm.PrepareBuildUninstallCommand.ExecuteAsync(null);
            var count = scenario switch { "partial" => 1, "ok" or "revoke-failed" => 2, _ => 0 };
            var status = scenario switch
            {
                "ok" => "git.uninstall_closed", "cancel" => "", "partial" or "revoke-failed" => "git.uninstall_uncertain",
                _ => "git.uninstall_failed"
            };
            if (reviews.Count != (scenario == "invalid" ? 1 : 2) || confirmed != (scenario != "invalid") ||
                issued.Count != count || shown != (count == 2 ? 1 : 0) || !issued.Order().SequenceEqual(revoked.Order()) ||
                vm.BuildUninstallMessage != status) throw new InvalidOperationException($"Unexpected Git handoff in {scenario}.");
        }
        transport.BuildRoute = null;
        Console.WriteLine("PASS Git uninstall picker, category, scope, cancel, partial issue and revocation outcomes.");
    }

    private sealed class GitTransport : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public Action<CancellationToken>? DuringRead { get; set; }
        public Action? BeforeResponse { get; set; }
        public Func<HttpRequestMessage, Task<HttpResponseMessage>>? BuildRoute { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Host != "fixture.invalid"
                || request.Headers.Authorization is not { Scheme: "Bearer", Parameter: "fixture-token" })
                throw new InvalidOperationException("The Git SDK used an unexpected authenticated connection.");

            var path = request.RequestUri.AbsolutePath;
            if (path == GitApiRoutes.CredentialAccounts && request.Method == HttpMethod.Put)
            {
                if (!request.Options.TryGetValue(RelaxKonOS.Client.Services.Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture,
                    out var skip) || !skip) throw new InvalidOperationException("Git credentials exposed to diagnostics.");
                Calls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }
            if (BuildRoute is not null && path.StartsWith(GitApiRoutes.Builds, StringComparison.Ordinal))
                return BuildRoute(request);
            var snapshot = new GitWorktreeSnapshot("wt_" + new string('a', 48), "/private/project", "project",
                GitHeadKind.Unborn, "main", null, null, new string('c', 64), new string('d', 64),
                [new("read", ActionAvailability.Allowed, null)]);
            var response = (request.Method.Method, path) switch
            {
                ("POST", var route) when route == GitApiRoutes.Unstage.Replace("{id}", snapshot.WorktreeRef) =>
                    new HttpResponseMessage(HttpStatusCode.Conflict),
                ("POST", GitApiRoutes.ResolveWorktree) when request.RequestUri.Query == "" && request.Content != null =>
                    new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = System.Net.Http.Json.JsonContent.Create(new GitResolveResult(GitResolveKind.Worktree,
                            ObservationSummary.Create(DateTimeOffset.UtcNow, [new("git.native", ObservationSourceStatus.Succeeded, [])]),
                            snapshot), options: RelaxKonOsJsonOptions.Default),
                    },
                ("GET", var route) when route == GitApiRoutes.Worktree.Replace("{worktreeRef}", snapshot.WorktreeRef) =>
                    new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = System.Net.Http.Json.JsonContent.Create(snapshot, options: RelaxKonOsJsonOptions.Default),
                    },
                ("POST", GitApiRoutes.Favorites) when request.Content is not null && request.RequestUri.Query == "" =>
                    new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"favoriteId":"fav_test","displayName":"name","pathHint":"/project","revision":"revision"}"""),
                    },
                ("DELETE", GitApiRoutes.Favorites + "/fav_test") when request.RequestUri.Query == "?revision=revision" =>
                    new HttpResponseMessage(HttpStatusCode.NoContent),
                ("GET", GitApiRoutes.Favorites) =>
                    new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
                ("GET", GitApiRoutes.EngineStatus) => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"isAvailable":true,"problemCode":""}"""),
                },
                ("GET", FileApiRoutes.Info) when request.RequestUri.Query.Contains("occupied", StringComparison.Ordinal) =>
                    new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"path":"/occupied","name":"occupied","type":"directory"}"""),
                    },
                ("GET", FileApiRoutes.Info) => new HttpResponseMessage(HttpStatusCode.NotFound),
                ("DELETE", var route) when route == GitApiRoutes.CredentialAccount.Replace("{accountId}", "account") =>
                    new HttpResponseMessage(HttpStatusCode.NoContent),
                _ => throw new InvalidOperationException("Unexpected Git route."),
            };
            Calls++;
            DuringRead?.Invoke(cancellationToken);
            BeforeResponse?.Invoke();
            return Task.FromResult(response);
        }
    }
}
