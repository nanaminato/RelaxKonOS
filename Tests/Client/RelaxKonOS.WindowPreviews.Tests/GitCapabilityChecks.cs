using System.Net;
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
        var auth = DispatchProxy.Create<IAuthSession, DesktopDistributionAuth>();
        var session = (DesktopDistributionAuth)(object)auth;
        var permissions = new CertificateCapabilityChecks.Permission("relaxkonos.git");
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "git-memory.json"));
        var transport = new GitTransport();
        using var http = new HttpClient(transport);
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
        var resolution = await git.ResolveWorktreeAsync(new("/private/project"));
        if (resolution.Worktree is not { HeadKind: GitHeadKind.Unborn } tree ||
            (await git.GetWorktreeAsync(tree.WorktreeRef)).Revision != tree.Revision)
            throw new InvalidOperationException("Read-only worktree resolution or detail failed.");
        if ((await git.ListFavoritesAsync()).Count != 0) throw new InvalidOperationException("Unexpected test repository.");
        await RejectAsync<UnauthorizedAccessException>(() => git.AddFavoriteAsync(new("wt_test", "name")));
        await RejectAsync<UnauthorizedAccessException>(() => git.RemoveFavoriteAsync("fav_test", "revision"));
        await RejectAsync<UnauthorizedAccessException>(() => git.ListCredentialAccountsAsync());
        await RejectAsync<UnauthorizedAccessException>(() => git.DeleteCredentialAccountAsync("account"));
        if (transport.Calls != 5) throw new InvalidOperationException("Denied file or Git operations reached the HTTP client.");

        var reviewed = new GitUnstageRequest(new string('a', 64), ["selected"]);
        await RejectAsync<UnauthorizedAccessException>(() => git.UnstageAsync(tree.WorktreeRef, reviewed));
        permissions.Granted.Add(AppPermissions.ServerGitManage);
        if (await git.UnstageAsync(tree.WorktreeRef, reviewed) is not { Success: false, Operation: "status_changed" })
            throw new InvalidOperationException("An index conflict must reach the picker without a retry.");
        if ((await git.ListFavoritesAsync()).Count != 0) throw new InvalidOperationException("Expected empty favorites.");
        var favorite = await git.AddFavoriteAsync(new("wt_test", "name"));
        await git.RemoveFavoriteAsync(favorite.FavoriteId, favorite.Revision);
        await git.DeleteCredentialAccountAsync("account");
        transport.BeforeResponse = () => session.ServiceId = "http://replacement.invalid";
        await RejectAsync<InvalidOperationException>(() => git.ListFavoritesAsync());
        await RejectAsync<InvalidOperationException>(() => git.ListFavoritesAsync());
        lifetime.Cancel();
        await RejectAsync<OperationCanceledException>(() => git.ListFavoritesAsync());
        if (transport.Calls != 11) throw new InvalidOperationException("A stale or cancelled context issued a Git request.");
        Console.WriteLine("Git SDK read/manage grants, authenticated transport, connection binding and cancellation passed.");

        transport.BeforeResponse = null;
        session.ServiceId = "http://fixture.invalid";
        var entry = new GitPackageApp();
        var original = settings.Language;
        try
        {
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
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
                    if (((TextBlock)content.Children[0]).Text != LocalizedText.Get(key) || transport.Calls != 11)
                        throw new InvalidOperationException($"Unexpected Git access notice or transport call for {key}.");
                }
                void Click(string key)
                {
                    var content = (StackPanel)notice.Content!;
                    var actions = (WrapPanel)content.Children[1];
                    var button = actions.Children.OfType<Button>().Single(b => b.IsVisible && Equals(b.Content, LocalizedText.Get(key)));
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
            || transport.Calls != 13)
            throw new InvalidOperationException("The Git SDK entry did not open its workspace and load repositories.");
        windows.ForceClose(window);
        Console.WriteLine("Git external activation opened the workspace, probed Git and loaded repositories through the SDK.");
    }

    private static async Task RejectAsync<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private sealed class GitTransport : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public Action? BeforeResponse { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Host != "fixture.invalid"
                || request.Headers.Authorization is not { Scheme: "Bearer", Parameter: "fixture-token" })
                throw new InvalidOperationException("The Git SDK used an unexpected authenticated connection.");

            var path = request.RequestUri.AbsolutePath;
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
            BeforeResponse?.Invoke();
            return Task.FromResult(response);
        }
    }
}
