using Avalonia.Headless;
using Avalonia.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RelaxKonOS.App.Docker;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.ImageMirrors;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Apps.Docker;
using RelaxKonOS.App.Docker.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.ComponentCenter;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.WindowManager;
using System.Reflection;
using WindowManagerService = RelaxKonOS.WindowManager.WindowManager;

internal static class ModalCancellationChecks
{
    // The dialog result completes before WindowManager posts removal of its modal session.
    private static bool WaitForDialogClosed(WindowManagerService manager, Task result) =>
        SpinWait.SpinUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return result.IsCompletedSuccessfully && manager.Windows.Count == 1;
        }, 2000);

    public static void RunDocker(ShellSettings settings, ISystemLanguage language)
    {
        var manager = new WindowManagerService();
        var canvas = new Canvas { Width = 1100, Height = 800 };
        manager.Attach(canvas);
        var auth = DispatchProxy.Create<IAuthSession, EventAlertsAuthFixture>();
        using var http = new HttpClient();
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "docker-dialog-memory.json"));
        var navigation = new PackageNavigationProbe(new CertificateCapabilityChecks.Permission("relaxkonos.docker")) { Accept = true };
        var factory = new ExternalAppContextFactory(null!, null!, language, settings, null!, auth,
            null!, manager, null!, new ExplorerClient(http, auth, memory), new SshDesktopSession(null!, settings),
            null!, null!, null!, null!, navigation, memory, null!, null!, null!, null!);
        var application = new DockerPackageApp();
        var session = (EventAlertsAuthFixture)(object)auth;
        var originalLanguage = settings.Language;
        try
        {
            session.State = default;
            var noticeHost = new Window { Width = 1100, Height = 800, Content = canvas };
            noticeHost.Show();
            try
            {
                foreach (var (locale, label) in new[] { ("en-US", "Reopen"), ("zh-CN", "重新打开"), ("ja-JP", "開き直す") })
                {
                    settings.Language = locale;
                    application.ActivateAsync(factory.Create(application.Manifest)).GetAwaiter().GetResult();
                    Dispatcher.UIThread.RunJobs();
                    noticeHost.UpdateLayout();
                    var page = (DockerLoginRequiredView)manager.Windows.Single().View.Content!;
                    var retry = page.FindControl<Button>("ReopenButton")!;
                    var close = page.FindControl<Button>("CloseButton")!;
                    Check(retry.IsFocused && Equals(retry.Content, label) && retry.Bounds.Width > 0 &&
                        close.TranslatePoint(default, page) is { } at && at.X + close.Bounds.Width <= page.Bounds.Width &&
                        at.Y + close.Bounds.Height <= page.Bounds.Height, $"Docker sign-in actions in {locale}.");
                    if (locale == "zh-CN") close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else
                    {
                        noticeHost.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                        noticeHost.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    }
                    Dispatcher.UIThread.RunJobs();
                    Check(manager.Windows.Count == 0 && navigation.Request == null, "Dismissal must not relaunch Docker.");
                }
            }
            finally { noticeHost.Content = null; noticeHost.Close(); }
            settings.Language = "en-US";
            application.ActivateAsync(factory.Create(application.Manifest)).GetAwaiter().GetResult();
            var signIn = manager.Windows.Single();
            Check(signIn.Title == "Docker Manager" && signIn.View.Content is DockerLoginRequiredView,
                "The package opens a localized sign-in window without server access.");
            settings.Language = "ja-JP";
            Dispatcher.UIThread.RunJobs();
            Check(signIn.Title == "Docker マネージャー", "The open sign-in window follows the workspace language.");
            var notice = (DockerLoginRequiredView)signIn.View.Content!;
            var reopen = notice.FindControl<Button>("ReopenButton")!;
            session.State = AuthSessionState.Authenticated;
            reopen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Check(manager.Windows.Count == 0 && navigation.Request?.Uri == RelaxKonOsActivationUris.LaunchApplication(application.Manifest.Id),
                "Reopen closes the stale Docker window before requesting a fresh activation.");
            navigation.Request = null;
            reopen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(navigation.Request == null, "A closed notice cannot relaunch Docker again.");
            application.ActivateAsync(factory.Create(application.Manifest)).GetAwaiter().GetResult();
            var workspace = manager.Windows.Single();
            Check(workspace.Title == "Docker マネージャー" && workspace.View.Content is DockerManagerWorkspace
                && workspace.View.HeaderCenter is TextBlock { Text: "Docker マネージャー" },
                "Authenticated package activation opens and localizes the Docker workspace.");
            manager.Close(workspace);
        }
        finally
        {
            settings.Language = originalLanguage;
        }
        var context = factory.Create(application.Manifest);
        var owner = context.Windows.ShowWindow("Docker", new TextBlock());
        Check(context.ComponentDependencies?.CreateSettingsView(owner) is ComponentDependencySettingsView
            { DataContext: ComponentDependencySettingsViewModel { HasComponents: true } },
            "Docker can display its host-provided component dependency settings.");
        var model = new DockerManagerViewModel(context.DockerResources, DockerLocalization.ForLanguage(language));
        model.SelectedContainer = new("1", "one", "image", "running", "ok");
        model.ContainerDetails = new("1", "one", "image", "", "", "", "", "", "", [], [], [], [], new Dictionary<string, string>());
        var opened = false;
        model.ShowContainerDetailsAsync = () => { opened = true; return Task.CompletedTask; };
        model.IsDockerAvailable = false;
        model.LoadSelectedContainerDetailsAsync().GetAwaiter().GetResult();
        Check(!opened, "An unavailable Docker service must not reopen the previous inspection.");
        try
        {
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
                foreach (var container in new[] { true, false })
                {
                    var details = container ? DockerManagerDialogs.ShowContainerDetailsAsync(owner, model)
                                            : DockerManagerDialogs.ShowResourceDetailsAsync(owner, model);
                    var view = (UserControl)manager.Windows.Last().View.Content!;
                    foreach (var width in new[] { 320, 720 })
                    {
                        view.Measure(new Avalonia.Size(width, 260));
                        view.Arrange(new Avalonia.Rect(0, 0, width, 260));
                        Dispatcher.UIThread.RunJobs();
                        if (container)
                        {
                            var grid = view.FindControl<Grid>("PropertiesGrid")!;
                            Check(grid.ColumnDefinitions.Count == (width == 320 ? 1 : 2),
                                "Container properties must stack only at compact widths.");
                        }
                    }
                    var copy = view.FindControl<Button>("CopyAll")!;
                    copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var feedback = view.FindControl<TextBlock>("CopyStatus")!;
                    Check(copy.IsEnabled && feedback.IsVisible && feedback.Text == model.Labels.Get("docker.details.copy_failed"),
                        "A failed copy must report the problem and leave retry available.");
                    view.FindControl<Button>("CloseDetails")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return details.IsCompleted && manager.Windows.Count == 1; }, 2000), "Read-only details close without a draft prompt.");
                }
            }
        }
        finally { settings.Language = originalLanguage; }
        Console.WriteLine("Docker inspection dialog checks passed.");
        var client = DispatchProxy.Create<IRemoteDockerClient, DockerSubmissionStub>();
        var stub = (DockerSubmissionStub)(object)client;
        var tableModel = new DockerManagerViewModel(client, model.Labels) { IsDockerAvailable = true };
        var containers = new DockerContainersView(() => Task.CompletedTask) { DataContext = tableModel };
        foreach (var width in new[] { 320, 720 })
        {
            containers.Measure(new Avalonia.Size(width, 480));
            containers.Arrange(new Avalonia.Rect(0, 0, width, 480));
            Dispatcher.UIThread.RunJobs();
            var actions = containers.FindControl<StackPanel>("Actions")!;
            Check(Grid.GetRow(actions) == (width == 320 ? 1 : 0) && actions.DesiredSize.Width <= width - 24,
                "Container commands must remain accessible at compact widths.");
        }
        var table = containers.FindControl<DataGrid>("ContainerTable")!;
        tableModel.Containers.Add(new("selected", "app", "image", "running", "ok"));
        tableModel.SelectedContainer = tableModel.Containers[0];
        table.RaiseEvent(new Avalonia.Input.KeyEventArgs
        {
            RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter
        });
        Check(stub.Inspected.SequenceEqual(["selected"]), "Enter inspects the selected container exactly once.");
        var renameModel = new DockerManagerViewModel(client, model.Labels)
        {
            RequestContainerConfirmationAsync = (_, _) => Task.FromResult(true),
            IsDockerAvailable = true, ContainerName = "create-draft", SelectedContainer = model.SelectedContainer
        };
        var renameResult = DockerManagerDialogs.ShowEditContainerAsync(owner, renameModel);
        var renameWindow = manager.Windows.Last();
        var renameView = (UserControl)renameWindow.View.Content!;
        var input = renameView.FindControl<TextBox>("NewName")!;
        var rename = renameView.FindControl<Button>("Rename")!;
        Check(input.Text == "one" && !rename.IsEnabled, "Unchanged name cannot be saved.");
        input.Text = " ";
        Dispatcher.UIThread.RunJobs();
        Check(!rename.IsEnabled, "Blank container name cannot be saved.");
        input.Text = " two ";
        Dispatcher.UIThread.RunJobs();
        manager.Close(renameWindow);
        var discardRename = (ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!;
        discardRename.NoCommand.Execute(null);
        SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return manager.Windows.Count == 2; }, 2000);
        renameModel.SelectedContainer = new("2", "another", "image", "running", "ok");
        rename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        rename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        manager.Close(renameWindow);
        Check(!renameResult.IsCompleted && !input.IsEnabled && stub.Renames.SequenceEqual([("1", "two")]),
            "Rename pins the original target, trims the name and blocks duplicate submission and close.");
        stub.RenameResult.SetResult(new(false, "docker.test_refused"));
        SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return rename.IsEnabled; }, 2000);
        Check(!renameResult.IsCompleted && input.Text == " two " && rename.IsEnabled &&
            renameView.FindControl<TextBlock>("Failure")!.IsVisible, "A refused rename keeps the input and permits retry.");
        stub.RenameResult = new();
        rename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        stub.RenameResult.SetResult(new(true, ""));
        Check(WaitForDialogClosed(manager, renameResult)
            && renameModel.ContainerName == "create-draft" && stub.Renames.Count == 2,
            "Successful retry closes the dialog without changing the create draft.");
        Console.WriteLine("Docker rename dialog checks passed.");
        var host = new Window { Width = 1100, Height = 800, Content = canvas };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = culture;
                CheckDockerFailures(manager, owner, new DockerManagerViewModel(client, model.Labels), stub);
                CheckDockerMirrors(canvas, model.Labels);
                CheckDockerProxy(canvas, new DockerProxyStatusViewModel(client, model.Labels), stub);
                CheckComposeEditor(manager, owner, new DockerManagerViewModel(client, model.Labels) { IsDockerAvailable = true }, stub, settings);
                CheckResourceTables(canvas, new DockerManagerViewModel(client, model.Labels) { IsDockerAvailable = true }, stub, settings);
                CheckResourceDialogs(manager, owner, new DockerManagerViewModel(client, model.Labels) { IsDockerAvailable = true }, stub);
            }
        }
        finally { settings.Language = originalLanguage; host.Close(); }
        CheckContainerCreation(manager, owner, new DockerManagerViewModel(client, model.Labels) { IsDockerAvailable = true }, stub);
        var result = DockerManagerDialogs.ShowDeployStackAsync(owner, model);
        var draft = manager.Windows.Last();
        model.ComposeYaml = "services: {}";
        model.IsLoading = true;
        manager.Close(draft);
        Check(manager.Windows.Count == 2 && !result.IsCompleted, "A busy Docker Compose draft ignores cancel.");
        model.IsLoading = false;

        manager.Close(draft);
        Check(manager.Windows.Count == 3 && !result.IsCompleted, "Cancel opens a nested confirmation for the Docker Compose draft.");
        var confirm = (ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!;
        confirm.NoCommand.Execute(null);
        SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return manager.Windows.Count == 2; }, 2000);
        Check(!result.IsCompleted && model.ComposeYaml == "services: {}", "Keeping the Docker Compose draft retains its YAML.");

        manager.Close(draft);
        Check(manager.Windows.Count == 3, "The Docker Compose draft can request confirmation again.");
        confirm = (ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!;
        confirm.YesCommand.Execute(null);
        SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return manager.Windows.Count == 1; }, 2000);
        Check(WaitForDialogClosed(manager, result) &&
            manager.Windows.Count == 1 && !model.HasStackPreview && model.ComposeYaml == "" && model.StackName == "",
            "Discarding closes both modals and clears the Compose draft.");
        manager.Close(owner.Window);
        Console.WriteLine("Docker Compose modal cancellation checks passed.");
    }

    private static void CheckDockerFailures(WindowManagerService manager, IExternalAppWindowHandle owner,
        DockerManagerViewModel vm, DockerSubmissionStub stub)
    {
        var failure = DockerManagerDialogs.ShowErrorDialogAsync(owner, vm.Labels, new string('x', 2000));
        var window = manager.Windows.Last();
        window.View.Width = 320;
        window.View.Height = 180;
        Dispatcher.UIThread.RunJobs();
        var view = (UserControl)window.View.Content!;
        var details = view.FindControl<SelectableTextBlock>("Details")!;
        var close = view.FindControl<Button>("CloseError")!;
        Check(details.Text?.Length == 2000 && details.Bounds.Width <= view.Bounds.Width &&
            close.TranslatePoint(default, view)!.Value.Y + close.Bounds.Height <= view.Bounds.Height,
            "Long errors remain selectable with a visible close action.");
        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(WaitForDialogClosed(manager, failure),
            "Error dialog closes.");
        vm.IsLoading = true;
        vm.StatusText = "original failure";
        stub.StatusReads = 0;
        stub.StatusCheck = new();
        var result = DockerManagerDialogs.ShowDockerUnavailableAsync(owner, vm);
        view = (UserControl)manager.Windows.Last().View.Content!;
        var refresh = view.FindControl<Button>("Refresh")!;
        refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(stub.StatusReads == 1 && !refresh.IsEnabled, "Busy operation permits a single independent engine check.");
        stub.StatusCheck.SetResult(new(false, "docker.not_installed", null, null, null));
        Check(SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return refresh.IsEnabled; }, 2000) &&
            !result.IsCompleted && view.FindControl<SelectableTextBlock>("Problem")!.Text == vm.Labels.Get("docker.problem.not_installed"),
            "Unavailable engine reports the localized reason and allows retry.");
        stub.StatusCheck = new();
        refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        stub.StatusCheck.SetResult(new(true, "", "27", "Linux", "amd64"));
        Check(WaitForDialogClosed(manager, result) &&
            vm.IsDockerAvailable && vm.StatusText.Resolve() == "original failure" && vm.IsLoading,
            "Successful check closes without overwriting the pending operation.");
        stub.StatusCheck = new();
        result = DockerManagerDialogs.ShowDockerUnavailableAsync(owner, vm);
        view = (UserControl)manager.Windows.Last().View.Content!;
        view.FindControl<Button>("Refresh")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        manager.Close(manager.Windows.Last());
        Check(WaitForDialogClosed(manager, result), "Close during probe is allowed.");
        stub.StatusCheck.SetResult(new(false, "docker.unavailable", null, null, null));
        Dispatcher.UIThread.RunJobs();
        Check(vm.IsDockerAvailable, "Closed dialog ignores a late result.");
        stub.StatusCheck = null;
    }

    private sealed class MirrorFixture : IServerDockerImageMirrors
    {
        public int Reads, Writes, Deletes;
        public bool Offline;
        public Guid? Selected;
        public Task<IReadOnlyList<ImageMirrorDto>> ListAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            if (Offline) throw new IOException("offline");
            return Task.FromResult<IReadOnlyList<ImageMirrorDto>>([new(Guid.Empty, ImageMirrorTarget.Docker, "default", "", true)]);
        }

        public Task<ImageMirrorDto> CreateAsync(CreateImageMirrorRequest request, CancellationToken cancellationToken = default)
        {
            Writes++;
            return Task.FromResult(new ImageMirrorDto(Guid.NewGuid(), ImageMirrorTarget.Docker, request.Name, "mirror.example.com", false));
        }

        public Task SelectAsync(Guid? mirrorId, CancellationToken cancellationToken = default)
        {
            Selected = mirrorId;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            Deletes++;
            return Task.CompletedTask;
        }
    }

    private static void CheckDockerMirrors(Canvas canvas, DockerText labels)
    {
        var client = new MirrorFixture();
        var vm = new DockerImageMirrorsViewModel(client, labels);
        var view = new DockerImageMirrorsView(vm) { Width = 320 };
        canvas.Children.Add(view);
        vm.LoadAsync().GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
        var add = view.FindControl<Button>("Add")!;
        Check(!add.IsEnabled, "Mirror creation requires a name and host.");
        vm.NewName = "test";
        vm.NewEndpoint = "https://user@example.com/path";
        vm.AddCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(client.Writes == 0 && vm.AddFeedback == labels.Get("docker.mirrors.invalid_host"), "Reject credentials and paths locally.");
        vm.NewEndpoint = "https://mirror.example.com";
        client.Offline = true;
        vm.LoadAsync().GetAwaiter().GetResult();
        Check(!vm.CanEdit && vm.NewName == "test" && vm.NewEndpoint.Contains("mirror.example.com"),
            "Failed reload retains the draft and disables stale actions.");
        client.Offline = false;
        vm.LoadAsync().GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
        Check(add.IsEnabled, "Refresh allows retry.");
        add.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check(client.Writes == 1 && client.Reads == 3 && vm.Mirrors.Count == 2 && vm.NewEndpoint == "" &&
            vm.Mirrors[1].Endpoint == "mirror.example.com", "Creation uses the normalized receipt without a second read.");
        var custom = vm.Mirrors[1];
        var radio = view.GetVisualDescendants().OfType<RadioButton>().Single(b => b.DataContext == custom);
        radio.Command!.Execute(radio.CommandParameter);
        Dispatcher.UIThread.RunJobs();
        Check(client.Selected == custom.Id && radio.IsChecked == true, "Selecting the row commits the correct mirror.");
        var remove = view.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext == custom && b.Command == vm.RemoveCommand);
        Check(remove.TranslatePoint(default, view)!.Value.X + remove.Bounds.Width <= 320, "Mirror deletion fits the compact layout.");
        string prompt = "";
        vm.ConfirmRemovalAsync = value => { prompt = value; return Task.FromResult(false); };
        remove.Command!.Execute(remove.CommandParameter);
        Check(client.Deletes == 0 && custom.IsSelected && prompt.Contains(custom.Endpoint) && prompt.Contains("Docker Hub"),
            "Cancelling deletion preserves the selection and the prompt identifies the fallback.");
        vm.ConfirmRemovalAsync = _ => Task.FromResult(true);
        remove.Command.Execute(remove.CommandParameter);
        Check(client.Deletes == 1 && vm.Mirrors.Single().IsSelected, "Confirmed removal restores the default selection.");
        canvas.Children.Remove(view);
    }

    private static void CheckDockerProxy(Canvas canvas, DockerProxyStatusViewModel vm, DockerSubmissionStub stub)
    {
        stub.ProxyReads = 0;
        stub.Proxy = new();
        var view = new DockerProxyView(vm) { Width = 320 };
        canvas.Children.Add(view);
        var refresh = view.FindControl<Button>("Refresh")!;
        Dispatcher.UIThread.RunJobs();
        refresh.Command!.Execute(null);
        _ = vm.LoadAsync();
        Dispatcher.UIThread.RunJobs();
        Check(vm.IsLoading && !refresh.IsEffectivelyEnabled && stub.ProxyReads == 1, "Proxy refresh is single-flight.");
        var status = new DockerProxyStatusDto(new(true, DockerProxySource.Custom, "", "", "", true, false, false, false),
            [], "http://relay.invalid:3128", "https://user:secret@proxy.invalid:8443", "localhost,127.0.0.1",
            "", false, "windows", new string('A', 64), new("manual", "http://upstream.invalid", "", "localhost", new string('A', 160)));
        stub.Proxy.SetResult(status);
        Check(SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return !vm.IsLoading; }, 2000),
            "Proxy refresh completed.");
        foreach (var (field, value) in new[] { ("EffectiveHttp", status.EffectiveHttpProxy),
            ("EffectiveHttps", "https://proxy.invalid:8443"), ("EffectiveBypass", status.EffectiveNoProxy),
            ("DesktopBypass", "localhost"), ("DesktopSettingsPath", status.DesktopProxy!.SettingsPath) })
        {
            var label = view.FindControl<SelectableTextBlock>(field + "Value")!;
            Check(label.IsEffectivelyVisible && label.Text == value && label.Bounds.Width > 0 &&
                label.TranslatePoint(default, view)!.Value.X + label.Bounds.Width <= 320, $"Proxy field {field} fits and omits credentials.");
        }
        stub.Proxy = new();
        stub.Proxy.SetException(new IOException("offline"));
        vm.LoadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
        Check(vm.HasProblem && !vm.HasStatus && vm.EffectiveHttp == "" && refresh.IsEffectivelyEnabled,
            "Failed refresh hides outdated proxy values and permits retry.");
        stub.Proxy = new();
        stub.Proxy.SetResult(status with { DesktopProxy = null, EffectiveHttpsProxy = "" });
        refresh.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check(!vm.HasProblem && vm.HasStatus && !vm.HasDesktopProxy && stub.ProxyReads == 3 &&
            !view.FindControl<SelectableTextBlock>("EffectiveHttpsValue")!.IsEffectivelyVisible,
            "Successful retry only shows currently reported protocols.");
        canvas.Children.Remove(view);
    }

    private static void CheckComposeEditor(WindowManagerService manager, IExternalAppWindowHandle owner, DockerManagerViewModel vm, DockerSubmissionStub stub, ShellSettings settings)
    {
        vm.StackName = "existing";
        vm.ComposeYaml = string.Join(Environment.NewLine, Enumerable.Repeat("# long line " + new string('x', 200), 80));
        var edit = DockerManagerDialogs.ShowEditStackAsync(owner, vm);
        var window = manager.Windows.Last();
        var view = (UserControl)window.View.Content!;
        var name = view.FindControl<TextBox>("ProjectName")!;
        var yaml = view.FindControl<TextBox>("Yaml")!;
        foreach (var (width, height) in new[] { (320, 260), (760, 620) })
        {
            window.View.Width = width;
            window.View.Height = height;
            Dispatcher.UIThread.RunJobs();
            Check(name.IsReadOnly && name.Text == "existing" && yaml.Bounds.Height >= 120 && yaml.Bounds.Height <= height,
                $"Existing project stays fixed and YAML scrolls inside the editor at {width}: {yaml.Bounds}.");
            foreach (var key in new[] { "Validate", "Deploy", "Cancel" })
            {
                var button = view.FindControl<Button>(key)!;
                var origin = button.TranslatePoint(default, view)!.Value;
                Check(button.IsEffectivelyEnabled == (key != "Deploy") && button.Bounds.Width > 0 && origin.X >= 0 && origin.Y >= 0 &&
                    origin.X + button.Bounds.Width <= view.Bounds.Width && origin.Y + button.Bounds.Height <= view.Bounds.Height,
                    $"Compose {key} action fits at {width}.");
            }
        }
        view.FindControl<Button>("Validate")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(vm.HasStackPreview, "Validating an existing project exposes feedback.");
        window.View.Width = 320;
        window.View.Height = 260;
        Dispatcher.UIThread.RunJobs();
        var feedback = view.FindControl<SelectableTextBlock>("Preview")!;
        var scroll = feedback.GetVisualAncestors().OfType<ScrollViewer>().First();
        var before = stub.Submissions;
        var document = vm.ComposeYaml;
        var deployButton = view.FindControl<Button>("Deploy")!;
        stub.Pending = new();
        deployButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(vm.IsLoading && !yaml.IsEffectivelyEnabled && !deployButton.IsEffectivelyEnabled &&
            stub.Submissions == before + 1, "Compose submission locks the editor until the host responds.");
        stub.Pending.SetException(new DockerStackRequestException("docker.stack_invalid_compose"));
        Dispatcher.UIThread.RunJobs();
        stub.Pending = new();
        var top = feedback.TranslatePoint(default, scroll)!.Value.Y;
        Check(!edit.IsCompleted && yaml.IsEffectivelyEnabled && !deployButton.IsEffectivelyEnabled &&
            vm.ComposeYaml == document && feedback.Text == vm.StackPreviewText &&
            vm.StackPreviewText.Contains(vm.Labels.Get("docker.problem.stack_invalid_compose")) &&
            top >= -1 && top < scroll.Bounds.Height - 12, $"Rejection keeps YAML and exposes the error at {top}.");
        var originalLanguage = settings.Language;
        void ChangeLanguage(string language)
        {
            settings.Language = language;
            vm.RefreshLocalization();
            Dispatcher.UIThread.RunJobs();
        }
        var alternate = originalLanguage == "ja-JP" ? "en-US" : "ja-JP";
        var refusal = feedback.Text;
        ChangeLanguage(alternate);
        Check(feedback.Text != refusal && feedback.Text!.Contains(vm.Labels.Get("docker.problem.stack_invalid_compose")) &&
            yaml.Text == document, "A visible rejection follows the language without changing YAML.");
        ChangeLanguage(originalLanguage);
        stub.PendingPreview = new();
        stub.PendingPreview.SetException(new IOException("private provider detail"));
        view.FindControl<Button>("Validate")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(feedback.Text == vm.Labels.Get("docker.stack.validation_failed") && vm.ComposeYaml == document,
            "Validation connection failure keeps the draft and hides provider details.");
        deployButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(feedback.Text == vm.Labels.Get("docker.stack.validation_failed") && stub.Submissions == before + 1,
            "A failed preflight sends no deployment.");
        stub.PendingPreview = null;
        view.FindControl<Button>("Validate")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(deployButton.Focus(), "Keyboard users can reach Deploy after preflight recovery.");
        deployButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        stub.Pending.SetException(new IOException("private provider detail"));
        Dispatcher.UIThread.RunJobs();
        stub.Pending = new();
        Check(feedback.Text == vm.Labels.Get("docker.stack.receipt_unknown") && !edit.IsCompleted &&
            Equals(view.FindControl<Button>("SubmissionHistory")!.Content, vm.Labels.Get("docker.stack.verify")) &&
            vm.ComposeYaml == document && !vm.IsLoading && stub.Submissions == before + 2,
            "A lost receipt directs the user to operation history without retrying.");
        var historyButton = view.FindControl<Button>("SubmissionHistory")!;
        Check(historyButton.IsFocused && !deployButton.IsVisible, "Focus follows Deploy to the read-only review action.");
        window.View.Width = 320;
        window.View.Height = 260;
        Dispatcher.UIThread.RunJobs();
        var historyAt = historyButton.TranslatePoint(default, view)!.Value;
        Check(historyButton.IsEffectivelyVisible && historyAt.X >= 0 && historyAt.Y >= 0 &&
            historyAt.X + historyButton.Bounds.Width <= view.Bounds.Width &&
            historyAt.Y + historyButton.Bounds.Height <= view.Bounds.Height && !deployButton.IsEffectivelyEnabled,
            "The narrow editor exposes recent operations before a second submission.");
        deployButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(stub.Submissions == before + 2 && !vm.IsLoading, "A second click cannot repeat an unverified deployment.");
        var oldHistory = stub.History;
        stub.History = _ => Task.FromException<IReadOnlyList<DockerStackOperationDto>>(new IOException("private detail"));
        historyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(feedback.Text == vm.Labels.Get("docker.stack.history_failed") && !deployButton.IsEffectivelyEnabled &&
            vm.ComposeYaml == document, "Failed history reads keep the draft and the retry guard.");
        var operationId = Guid.NewGuid();
        var entry = new DockerStackOperationDto(operationId, "existing", DockerStackOperationKind.Deploy,
            DockerStackOperationState.Succeeded, default, null, null, "test", DateTimeOffset.UtcNow, null, null, false, []);
        var unrelated = entry with { ProjectName = "other", OperationId = Guid.NewGuid() };
        var historyReads = 0;
        var pendingHistory = new TaskCompletionSource<IReadOnlyList<DockerStackOperationDto>>();
        stub.History = project => { if (project == "existing") historyReads++; return pendingHistory.Task; };
        historyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        historyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(historyReads == 1 && vm.IsLoading, "Recent operations use a single read for the submitted project.");
        pendingHistory.SetResult([unrelated, entry]);
        Dispatcher.UIThread.RunJobs();
        Check(feedback.Text!.Contains(operationId.ToString("D")) && !feedback.Text.Contains(unrelated.OperationId.ToString("D"))
            && !deployButton.IsEffectivelyEnabled && vm.ComposeYaml == document && !edit.IsCompleted &&
            stub.Submissions == before + 2, "Reading history preserves the draft and never assumes a matching receipt.");
        stub.History = _ => Task.FromResult<IReadOnlyList<DockerStackOperationDto>>([]);
        historyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(feedback.Text!.Contains(vm.Labels.Get("docker.stack.operations_empty")) &&
            feedback.Text.Contains(vm.Labels.Get("docker.stack.history_notice")) &&
            stub.Submissions == before + 2 && !edit.IsCompleted, "An empty history does not prove deployment failure.");
        stub.History = oldHistory;
        stub.PendingPreview = new();
        stub.PendingPreview.SetResult(new("existing", new string('c', 64), [],
            Enumerable.Range(1, 80).Select(i => $"volume-{i}").ToArray(), []));
        view.FindControl<Button>("Validate")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        stub.PendingPreview = null;
        top = feedback.TranslatePoint(default, scroll)!.Value.Y;
        Check(feedback.Bounds.Height > scroll.Bounds.Height && Math.Abs(top) <= 1 &&
            feedback.Text!.Contains(new string('c', 12)) && stub.Submissions == before + 2,
            $"Retry shows the start of a long Compose preview without deploying again (top {top}).");
        var preview = feedback.Text;
        ChangeLanguage(alternate);
        Check(feedback.Text != preview && feedback.Text!.StartsWith(vm.Labels.Get("docker.stack.preview_version")) &&
            feedback.Text.Contains("volume-80") && yaml.Text == document && stub.Submissions == before + 2,
            "Changing language keeps the validated definition and its preview data.");
        ChangeLanguage(originalLanguage);
        manager.Close(window);
        Check(WaitForDialogClosed(manager, edit)
            && !vm.HasStackPreview && !vm.HasStackInput, "Unchanged edit closes without leaving a preview.");
        var deploy = DockerManagerDialogs.ShowDeployStackAsync(owner, vm);
        window = manager.Windows.Last();
        view = (UserControl)window.View.Content!;
        Dispatcher.UIThread.RunJobs();
        Check(!view.FindControl<TextBox>("ProjectName")!.IsReadOnly && !view.FindControl<Button>("Deploy")!.IsEnabled &&
            !view.FindControl<Button>("Validate")!.IsEnabled && vm.ComposeYaml == "", "New deployment starts blank.");
        window.View.Width = 320;
        window.View.Height = 260;
        Dispatcher.UIThread.RunJobs();
        var recent = view.FindControl<Button>("SubmissionHistory")!;
        var submit = view.FindControl<Button>("Deploy")!;
        vm.ComposeYaml = "services: {}";
        void LoseReceipt(string project)
        {
            vm.StackName = project;
            Dispatcher.UIThread.RunJobs();
            Check(!submit.IsEffectivelyEnabled, "Changing project requires review.");
            view.FindControl<Button>("Validate")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Check(!recent.IsVisible && submit.IsEffectivelyEnabled, "A new project does not inherit another project's history.");
            stub.Pending = new();
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            stub.Pending.SetException(new IOException("lost receipt"));
            Dispatcher.UIThread.RunJobs();
            Check(recent.IsVisible && !submit.IsEnabled, "A lost receipt guards the submitted project.");
        }
        LoseReceipt("alpha");
        var alphaKey = stub.DeploymentKey;
        LoseReceipt("beta");
        var betaKey = stub.DeploymentKey;
        vm.StackName = " alpha ";
        Dispatcher.UIThread.RunJobs();
        Check(recent.IsVisible && !submit.IsEnabled && vm.StackPreviewText == vm.Labels.Get("docker.stack.receipt_unknown"),
            "Returning to the first project restores its own review reminder.");
        string? inspectedProject = null;
        stub.History = project =>
        {
            inspectedProject = project;
            return Task.FromResult<IReadOnlyList<DockerStackOperationDto>>([]);
        };
        recent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(inspectedProject == "alpha" && !submit.IsEffectivelyEnabled, "History reads the trimmed active project.");
        vm.StackName = "beta";
        Dispatcher.UIThread.RunJobs();
        Check(!submit.IsEnabled && recent.IsVisible && stub.Submissions == before + 4,
            "Reviewing alpha does not release beta or submit another deployment.");
        string? checkedKey = null;
        var beta = entry with { ProjectName = "beta", State = DockerStackOperationState.Running };
        stub.Lookup = key => { checkedKey = key; return beta; };
        recent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(checkedKey == betaKey && betaKey != alphaKey && !submit.IsEnabled &&
            vm.StackPreviewText.Contains(beta.OperationId.ToString("D")) &&
            vm.StackPreviewText.Contains(vm.Labels.Get("docker.stack.this_deployment")) &&
            inspectedProject == "alpha", "Exact lookup identifies a running deployment without consulting unrelated history.");
        vm.ComposeYaml += "\n# updated draft";
        Dispatcher.UIThread.RunJobs();
        Check(!submit.IsVisible && recent.IsVisible && vm.StackPreviewText.Contains(beta.OperationId.ToString("D")) &&
            vm.StackPreviewText.Contains(vm.Labels.Get("docker.stack.state.running")) &&
            !vm.StackPreviewText.Contains(vm.Labels.Get("docker.stack.receipt_unknown")),
            "Editing YAML must not turn a verified running operation back into a missing receipt.");
        view.FindControl<Button>("Validate")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var reviewAt = recent.TranslatePoint(default, view)!.Value;
        Check(reviewAt.X >= 0 && reviewAt.X + recent.Bounds.Width <= view.Bounds.Width &&
            reviewAt.Y + recent.Bounds.Height <= view.Bounds.Height, "The running review action fits the narrow editor.");
        Check(vm.StackPreviewText.StartsWith(vm.Labels.Get("docker.stack.preview_version")) &&
            recent.Content?.ToString()?.Contains(vm.Labels.Get("docker.stack.state.running")) == true && !submit.IsVisible,
            "A new document preview leaves the active operation visible at the review action.");
        ChangeLanguage(alternate);
        Check(recent.Content?.ToString()?.Contains(vm.Labels.Get("docker.stack.state.running")) == true,
            "The review action follows the current language while a preview is shown.");
        ChangeLanguage(originalLanguage);
        vm.ComposeYaml = "services: {}";
        stub.Lookup = _ => unrelated;
        recent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(!submit.IsEnabled && vm.StackPreviewText == vm.Labels.Get("docker.stack.history_failed"),
            "A mismatched deployment cannot be presented as the receipt.");
        stub.Lookup = _ => beta with { State = DockerStackOperationState.Succeeded };
        recent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(submit.IsVisible && !submit.IsEnabled && vm.StackPreviewText.Contains(beta.OperationId.ToString("D")) &&
            stub.Submissions == before + 4, "The terminal receipt can be inspected without submitting again.");
        stub.Lookup = _ => null;
        stub.Pending = new();
        view.FindControl<Button>("Validate")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(stub.DeploymentKey != betaKey && stub.Submissions == before + 5,
            "An explicit deployment after a terminal receipt must not replay the completed operation.");
        stub.Pending.SetException(new DockerStackRequestException("docker.test_refused"));
        Dispatcher.UIThread.RunJobs();
        vm.StackName = "alpha";
        Dispatcher.UIThread.RunJobs();
        stub.Pending = new();
        view.FindControl<Button>("Validate")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(stub.DeploymentKey == alphaKey && stub.Submissions == before + 6,
            "An identical retry with no receipt reuses its original request key across project switches.");
        stub.Pending.SetException(new DockerStackRequestException("docker.test_refused"));
        Dispatcher.UIThread.RunJobs();
        stub.History = oldHistory;
        stub.Pending = new();
        vm.StackName = vm.ComposeYaml = string.Empty;
        manager.Close(window);
        Check(WaitForDialogClosed(manager, deploy) && !vm.ShowSubmissionHistory,
            "Blank deployment closes without a discard prompt.");
    }

    private static void CheckResourceTables(Canvas canvas, DockerManagerViewModel vm, DockerSubmissionStub stub, ShellSettings settings)
    {
        vm.Networks.Add(new("net-id", "net", "bridge", "local"));
        vm.Volumes.Add(new("vol", "local", "/data"));
        foreach (var page in new UserControl[] { new DockerImagesView(() => Task.CompletedTask),
            new DockerNetworksView(() => Task.CompletedTask), new DockerVolumesView(() => Task.CompletedTask),
            new DockerStacksView(() => Task.CompletedTask) })
        {
            page.DataContext = vm;
            page.Height = 360;
            canvas.Children.Add(page);
            foreach (var width in new[] { 320, 720 })
            {
                page.Width = width;
                Dispatcher.UIThread.RunJobs();
                var actions = page.FindControl<StackPanel>("Actions")!;
                var position = actions.TranslatePoint(default, page)!.Value;
                Check(Grid.GetRow(actions) == (width == 320 ? 1 : 0) && position.X >= 0 && actions.Bounds.Width > 0 &&
                    position.X + actions.Bounds.Width <= width, $"Resource toolbar must fit at {width}.");
            }
            if (page is DockerStacksView)
            {
                var firstId = Guid.NewGuid();
                var secondId = Guid.NewGuid();
                var previousHistory = stub.History;
                stub.History = name => Task.FromResult<IReadOnlyList<DockerStackOperationDto>>(
                    new[] { firstId, secondId }.Select(id => new DockerStackOperationDto(id, name,
                        DockerStackOperationKind.Deploy, DockerStackOperationState.Succeeded, default,
                        null, null, "test", DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow, false, [])).ToArray());
                var opens = 0;
                const string folder = "/srv/compose/a-very-long-directory-name-for-a-project-with-multiple-services";
                vm.TryOpenFileBrowser = path => path == folder && ++opens == 2;
                vm.Stacks.Add(new("project", "running", "", folder));
                page.FindControl<DataGrid>("ProjectTable")!.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                var services = page.FindControl<DataGrid>("ServicesTable")!;
                var operations = page.FindControl<DataGrid>("OperationsTable")!;
                Check(services.IsEffectivelyVisible && operations.IsEffectivelyVisible &&
                    Equals(services.Columns[0].Header, vm.Labels.Get("docker.table.service")) &&
                    Equals(operations.Columns[0].Header, vm.Labels.Get("docker.table.operation")),
                    $"Selected project exposes localized columns: {services.Columns[0].Header}, {operations.Columns[0].Header}.");
                canvas.Children.Remove(page);
                page.Width = page.Height = double.NaN;
                var viewport = new ScrollViewer
                {
                    Width = 320, Height = 260, Content = page,
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
                };
                canvas.Children.Add(viewport);
                Dispatcher.UIThread.RunJobs();
                var open = page.FindControl<Button>("OpenSource")!;
                var folderHost = (Window)TopLevel.GetTopLevel(page)!;
                void OpenFolder()
                {
                    folderHost.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    folderHost.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Dispatcher.UIThread.RunJobs();
                }
                open.Focus();
                open.BringIntoView();
                Dispatcher.UIThread.RunJobs();
                OpenFolder();
                var pathBox = page.FindControl<TextBox>("SourcePath")!;
                var bottom = pathBox.TranslatePoint(default, viewport)!.Value.Y + pathBox.Bounds.Height;
                Check(open.IsFocused && open.TranslatePoint(default, viewport)!.Value.Y >= 0 &&
                    Equals(open.Content, vm.Labels.Get("docker.stack.retry_source")) &&
                    pathBox.IsEffectivelyVisible && pathBox.IsReadOnly && pathBox.Text == folder && bottom <= viewport.Height,
                    $"Folder failure and retry must fit together at 320 DIP, bottom {bottom}, opens {opens}.");
                OpenFolder();
                Check(opens == 2 && !pathBox.IsEffectivelyVisible && open.IsFocused,
                    "Enter retries the same project folder and keeps focus on success.");
                operations.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                var receipt = page.FindControl<TextBox>("ReceiptId")!;
                Check(receipt.IsEffectivelyVisible && receipt.IsReadOnly && receipt.Text == firstId.ToString("D") &&
                    receipt.TranslatePoint(default, page)!.Value.X + receipt.Bounds.Width <= viewport.Width,
                    $"Selected operation shows its full receipt in a narrow layout: {receipt.Text}.");
                operations.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
                operations.Focus();
                var host = (Window)TopLevel.GetTopLevel(page)!;
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
                var top = receipt.TranslatePoint(default, viewport)!.Value.Y;
                Check(top >= 0 && top + receipt.Bounds.Height <= viewport.Height &&
                    receipt.IsFocused && receipt.SelectedText == secondId.ToString("D"),
                    "Enter selects the second operation ID for copying.");
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Dispatcher.UIThread.RunJobs();
                Check(operations.IsKeyboardFocusWithin, "Escape returns to the operations table.");
                var selected = vm.StackOperations[1];
                var previousKind = selected.Operation;
                var previousState = selected.Result;
                var language = settings.Language;
                settings.Language = language == "ja-JP" ? "en-US" : "ja-JP";
                vm.RefreshLocalization();
                Dispatcher.UIThread.RunJobs();
                Check(ReferenceEquals(operations.SelectedItem, selected) && receipt.Text == secondId.ToString("D") &&
                    selected.Operation != previousKind && selected.Result != previousState &&
                    operations.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == selected.Operation),
                    "History relabels visible rows without replacing the selected receipt.");
                settings.Language = language;
                vm.RefreshLocalization();
                Dispatcher.UIThread.RunJobs();
                var retry = page.FindControl<Button>("RefreshDetails")!;
                var failed = page.FindControl<TextBlock>("DetailsFailure")!;
                var empty = page.FindControl<TextBlock>("EmptyOperations")!;
                stub.History = _ => Task.FromException<IReadOnlyList<DockerStackOperationDto>>(new IOException("private detail"));
                vm.LoadStackServicesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Dispatcher.UIThread.RunJobs();
                Check(failed.IsEffectivelyVisible && vm.ShowPreviousDetails && operations.IsEffectivelyVisible &&
                    !empty.IsEffectivelyVisible && Equals(retry.Content, vm.Labels.Get("docker.stack.retry")) &&
                    !vm.StatusText.Resolve().Contains("private detail"), "A failed refresh identifies previous results and offers retry.");
                vm.Stacks.Add(new("next", "running", "", ""));
                page.FindControl<DataGrid>("ProjectTable")!.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
                Check(!receipt.IsEffectivelyVisible && string.IsNullOrEmpty(receipt.Text),
                    "Changing project clears the previous receipt.");
                Check(failed.IsEffectivelyVisible && !vm.ShowPreviousDetails && !empty.IsEffectivelyVisible &&
                    !services.IsEffectivelyVisible && !operations.IsEffectivelyVisible,
                    $"Failed read: {vm.SelectedStack?.Name}, failure={failed.IsEffectivelyVisible}, previous={vm.ShowPreviousDetails}, empty={empty.IsEffectivelyVisible}, tables={services.IsEffectivelyVisible}/{operations.IsEffectivelyVisible}.");
                var pending = new TaskCompletionSource<IReadOnlyList<DockerStackOperationDto>>();
                stub.History = _ => pending.Task;
                Check(retry.Focus(), "Retry is keyboard reachable.");
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
                Check(vm.LoadingStackDetails && !retry.IsEffectivelyEnabled && !failed.IsEffectivelyVisible &&
                    !empty.IsEffectivelyVisible, "Retry suppresses empty and error messages until the read completes.");
                pending.SetResult([]);
                Dispatcher.UIThread.RunJobs();
                Check(!vm.LoadingStackDetails && retry.IsEffectivelyEnabled && services.IsEffectivelyVisible &&
                    !operations.IsEffectivelyVisible && empty.IsEffectivelyVisible &&
                    empty.Text == vm.Labels.Get("docker.stack.operations_empty") &&
                    Equals(retry.Content, vm.Labels.Get("docker.stack.refresh_details")),
                    "Empty recent operations replace the blank table after retry.");
                stub.EmptyServices = true;
                vm.LoadStackServicesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Dispatcher.UIThread.RunJobs();
                var noServices = page.FindControl<TextBlock>("EmptyServices")!;
                Check(noServices.IsEffectivelyVisible && noServices.Text == vm.Labels.Get("docker.stack.services_empty") &&
                    empty.IsEffectivelyVisible && !services.IsEffectivelyVisible && !operations.IsEffectivelyVisible,
                    "A successful read with no services or operations shows two localized empty states.");
                stub.EmptyServices = false;
                stub.History = previousHistory;
                canvas.Children.Remove(viewport);
                continue;
            }
            if (page is DockerNetworksView or DockerVolumesView)
            {
                var network = page is DockerNetworksView;
                var table = page.FindControl<DataGrid>(network ? "NetworkTable" : "VolumeTable")!;
                table.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                stub.Inspected.Clear();
                table.RaiseEvent(new Avalonia.Input.KeyEventArgs
                {
                    RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter
                });
                Check(stub.Inspected.SequenceEqual([network ? "net-id" : "vol"]), "Enter inspects the selected resource once.");
            }
            canvas.Children.Remove(page);
        }
    }

    private static void CheckResourceDialogs(WindowManagerService manager, IExternalAppWindowHandle owner,
        DockerManagerViewModel vm, DockerSubmissionStub stub)
    {
        foreach (var kind in new[] { "network", "volume", "image" })
        {
            stub.ResourceRequests.Clear();
            stub.ResourceResult = new();
            var result = kind switch
            {
                "network" => DockerManagerDialogs.ShowCreateNetworkAsync(owner, vm),
                "volume" => DockerManagerDialogs.ShowCreateVolumeAsync(owner, vm),
                _ => DockerManagerDialogs.ShowPullImageAsync(owner, vm)
            };
            var window = manager.Windows.Last();
            var view = (UserControl)window.View.Content!;
            window.View.Width = 320;
            window.View.Height = 220;
            Dispatcher.UIThread.RunJobs();
            var input = view.FindControl<TextBox>("ValueField")!;
            var submit = view.FindControl<Button>("Submit")!;
            var driver = view.FindControl<ComboBox>("Driver")!;
            var feedback = view.FindControl<TextBlock>("Feedback")!;
            Check(!submit.IsEnabled, "Empty resource names cannot be submitted.");
            foreach (var action in new[] { submit, view.FindControl<Button>("Cancel")! })
            {
                var origin = action.TranslatePoint(default, view)!.Value;
                Check(view.Bounds.Width is > 0 and <= 320 && action.Bounds.Width > 0 && action.Bounds.Height > 0 &&
                    origin.X >= 0 && origin.Y >= 0 && origin.X + action.Bounds.Width <= view.Bounds.Width &&
                    origin.Y + action.Bounds.Height <= view.Bounds.Height,
                    $"Compact {kind} action {action.Content} must fit inside {view.Bounds} at {origin}, {action.Bounds}.");
            }
            if (kind == "network")
            {
                driver.SelectedItem = "overlay";
                manager.Close(window);
                var discard = (ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!;
                discard.NoCommand.Execute(null);
                SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return manager.Windows.Count == 2; }, 2000);
                Check(!result.IsCompleted && (string?)driver.SelectedItem == "overlay", "Changing only the driver creates a draft.");
            }
            if (kind == "image") Check(!view.FindControl<StackPanel>("DriverGroup")!.IsVisible, "Image pull has no driver.");
            if (kind == "volume")
            {
                var plugin = view.FindControl<TextBox>("VolumeDriver")!;
                Check(!driver.IsVisible && plugin.IsVisible && plugin.Text == "local", "Volumes default to the local driver.");
                plugin.Text = "rkfixture";
            }
            input.Text = "  demo  ";
            Dispatcher.UIThread.RunJobs();
            void CreationDecision(bool allow, int submitted)
            {
                Check(SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return manager.Windows.Count == 3; }, 2000)
                    && stub.ResourceRequests.Count == submitted, "Creation must wait for a reviewed creation confirmation.");
                var confirmation = (ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!;
                if (kind == "volume")
                    Check(confirmation.Message.Contains("rkfixture") &&
                        confirmation.Message.Contains(vm.Labels.Get("docker.volume.plugin_warning")),
                        "Plugin creation must show the actual driver and cross-host risk.");
                if (allow) confirmation.YesCommand.Execute(null); else confirmation.NoCommand.Execute(null);
                Check(SpinWait.SpinUntil(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return manager.Windows.Count == 2 && (allow ? stub.ResourceRequests.Count == submitted + 1 : submit.IsEnabled);
                }, 2000), "Network decision did not return to the editor.");
            }
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CreationDecision(false, 0);
            Check(input.Text == "  demo  " && stub.ResourceRequests.Count == 0, "Cancelled creation discarded the draft or wrote a resource.");
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CreationDecision(true, 0);
            manager.Close(window);
            Check(!input.IsEnabled && !result.IsCompleted && feedback.IsVisible && stub.ResourceRequests.Count == 1,
                "Pending request remains visible and ignores duplicate submission and close.");
            Check(kind switch
            {
                "network" => stub.ResourceRequests[0] is DockerNetworkCreateRequest { Name: "demo", Driver: "overlay" },
                "volume" => stub.ResourceRequests[0] is DockerVolumeChange { Action: "create", Name: "demo", Driver: "rkfixture" },
                _ => stub.ResourceRequests[0] is DockerImageOperationRequest { ImageReference: "demo" }
            }, "Submit trims the input and includes the selected driver.");
            stub.ResourceResult.SetResult(new(false, "docker.test_refused"));
            Check(SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return submit.IsEnabled; }, 2000)
                && !result.IsCompleted && input.Text == "  demo  " && feedback.Text == vm.StatusText.Resolve(),
                "Failure preserves the input and exposes the reason.");
            stub.ResourceResult = new();
            Guid? Proof() => kind switch
            {
                "network" => stub.CreationProof?.OperationId,
                "volume" => stub.VolumeProof?.OperationId,
                _ => stub.ImagePullProof?.OperationId
            };
            var priorProof = Proof();
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CreationDecision(true, 1);
            Check(Proof() != priorProof, "A new attempt must acquire a new review.");
            var lookups = stub.PullLookups;
            if (kind == "image") stub.ResourceResult.SetException(new TimeoutException());
            else stub.ResourceResult.SetResult(new(true, ""));
            Check(WaitForDialogClosed(manager, result)
                && stub.ResourceRequests.Count == 2 && stub.ResourceRequests[0].Equals(stub.ResourceRequests[1]),
                "Retry uses the same inputs and closes on success.");
            Check(stub.PullLookups == lookups + (kind == "image" ? 1 : 0),
                "A lost pull response must query the original operation exactly once.");
        }
        Console.WriteLine("Docker network, volume and image dialog checks passed.");
    }

    private static void CheckContainerCreation(WindowManagerService manager, IExternalAppWindowHandle owner,
        DockerManagerViewModel vm, DockerSubmissionStub stub)
    {
        var result = DockerManagerDialogs.ShowCreateContainerAsync(owner, vm);
        var window = manager.Windows.Last();
        var view = (UserControl)window.View.Content!;
        var create = view.FindControl<Button>("Create")!;
        var ports = view.FindControl<TextBox>("PortsField")!;
        var mounts = view.FindControl<TextBox>("MountsField")!;
        foreach (var width in new[] { 320, 720 })
        {
            view.Measure(new Avalonia.Size(width, 260));
            view.Arrange(new Avalonia.Rect(0, 0, width, 260));
            Dispatcher.UIThread.RunJobs();
            foreach (var group in new[] { "Identity", "Runtime", "Connectivity" })
                Check(view.FindControl<Avalonia.Controls.Primitives.UniformGrid>(group)!.Columns == (width == 320 ? 1 : 2),
                    "Create fields must stack on compact windows.");
        }
        Check(!create.IsEnabled && ports.AcceptsReturn && mounts.AcceptsReturn, "Require both identifiers and accept multiple mappings.");
        view.FindControl<TextBox>("NameField")!.Text = " app ";
        view.FindControl<TextBox>("ImageField")!.Text = " image:v1 ";
        ports.Text = "8080:80\n8081:81";
        mounts.Text = "first:/data\nsecond:/config";
        view.FindControl<TextBox>("EnvironmentField")!.Text = "OPTION=yes";
        Dispatcher.UIThread.RunJobs();
        Check(create.IsEnabled, "Valid container draft enables creation.");
        void Decide(bool allow, int previous)
        {
            Check(SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return manager.Windows.Count == 3; }, 2000)
                && stub.Created.Count == previous, "Container write preceded confirmation.");
            var prompt = (ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!;
            if (allow) prompt.YesCommand.Execute(null); else prompt.NoCommand.Execute(null);
            Check(SpinWait.SpinUntil(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return manager.Windows.Count == 2 && (allow ? stub.Created.Count == previous + 1 : create.IsEnabled);
            }, 2000), "Creation confirmation failed to return to draft.");
        }
        create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Decide(false, 0);
        Check(stub.Created.Count == 0 && vm.ContainerEnvironment == "OPTION=yes", "Cancellation must keep the draft.");
        create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Decide(true, 0);
        manager.Close(window);
        Check(!result.IsCompleted && !create.IsEnabled && stub.Created.Count == 1 &&
            stub.Created[0] is { Name: "app", Image: "image:v1", Ports: ["8080:80", "8081:81"],
                Mounts: ["first:/data", "second:/config"], Environment: ["OPTION=yes"] },
            "Creation sends all lines exactly once and guards closure while pending.");
        stub.CreateResult.SetResult(new(false, "docker.test_refused"));
        Check(SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return create.IsEnabled; }, 2000) &&
            view.FindControl<TextBlock>("Failure")!.IsVisible && vm.ContainerEnvironment == "OPTION=yes",
            "Rejected creation exposes the failure and preserves all options.");
        manager.Close(window);
        var confirm = (ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!;
        confirm.NoCommand.Execute(null);
        SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return manager.Windows.Count == 2; }, 2000);
        Check(!result.IsCompleted && vm.ContainerName == " app ", "Keep editing preserves the original input.");
        stub.CreateResult = new();
        create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Decide(true, 1);
        stub.CreateResult.SetResult(new(true, ""));
        Check(WaitForDialogClosed(manager, result)
            && stub.Created.Count == 2 && vm.ContainerEnvironment == "" && vm.ContainerName == "",
            "A successful retry closes the editor and clears its draft.");
        result = DockerManagerDialogs.ShowCreateContainerAsync(owner, vm);
        vm.ContainerArguments = "changed";
        manager.Close(manager.Windows.Last());
        confirm = (ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!;
        confirm.YesCommand.Execute(null);
        Check(WaitForDialogClosed(manager, result)
            && vm.ContainerArguments == "", "Discard restores optional fields even if required fields were untouched.");
        Console.WriteLine("Docker container creation checks passed.");
    }

    internal static void CheckTabCycle(Window host, ManagedWindow dialog, Control start, Control? required = null)
    {
        foreach (var reverse in new[] { false, true })
        {
            var modifiers = reverse ? RawInputModifiers.Shift : RawInputModifiers.None;
            var visited = required is null;
            var returned = false;
            for (var step = 0; step < 24; step++)
            {
                host.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
                host.KeyRelease(Key.Tab, modifiers, PhysicalKey.Tab, null);
                Dispatcher.UIThread.RunJobs();
                Check(dialog.View.IsKeyboardFocusWithin, $"Tab left {dialog.Title} (reverse={reverse}).");
                if (required?.IsFocused == true) visited = true;
                if (start.IsFocused) { returned = true; break; }
            }
            Check(visited && returned, $"Incomplete Tab cycle in {dialog.Title} (reverse={reverse}).");
        }
        Console.WriteLine($"PASS: {dialog.Title} contains forward and reverse Tab navigation.");
    }

    private static void CheckFocusReturn()
    {
        var manager = new WindowManagerService();
        var canvas = new Canvas();
        var host = new Window { Width = 1000, Height = 700, Content = canvas };
        host.Show();
        try
        {
            manager.Attach(canvas);
            var model = new RelaxKonOS.App.Browser.ViewModels.BrowserViewModel(
                DispatchProxy.Create<IBrowserData, HeaderPreviewPermissions>());
            var browser = new RelaxKonOS.App.Browser.Views.BrowserMainView { DataContext = model };
            var bounds = new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 520);
            var owner = manager.Create(new WindowCreateOptions(new AppId("test.browser"), "Browser", browser, bounds));
            var other = manager.Create(new WindowCreateOptions(new AppId("test.other"), "Other", new TextBox(), bounds));
            manager.Focus(owner);
            Dispatcher.UIThread.RunJobs();
            var menu = browser.FindControl<Button>("BrowserMenuButton")!;
            Check(menu.Focus(), "Browser menu can open settings.");
            var first = new TextBox();
            var second = new TextBox();
            var form = new StackPanel { Children =
            {
                new TextBox { IsVisible = false }, new TextBox { IsEnabled = false }, first, second
            } };
            ModalDialog<bool>? editor = null;
            manager.ShowDialogAsync<bool>(owner, "Form", dialog =>
            {
                editor = dialog;
                return new ScrollViewer { Content = form };
            });
            Dispatcher.UIThread.RunJobs();
            Check(first.IsFocused, "Owned form skips hidden and disabled fields.");
            editor!.Cancel();
            Check(WaitForFocus(menu), "Form dismissal restores its opener.");

            var preferred = new TextBox();
            manager.ShowDialogAsync<bool>(owner, "Preferred", dialog =>
            {
                editor = dialog;
                return new StackPanel { Children = { new TextBox(), preferred } };
            });
            preferred.Loaded += (_, _) => preferred.Focus();
            Dispatcher.UIThread.RunJobs();
            Check(preferred.IsFocused, "Deferred focus preserves an application-selected field.");
            editor!.Cancel();
            Check(WaitForFocus(menu), "Custom focus preserves the opener.");

            var destructive = new Button { Content = "Delete" };
            manager.ShowDialogAsync<bool>(owner, "Confirm", dialog =>
            {
                editor = dialog;
                return destructive;
            });
            Dispatcher.UIThread.RunJobs();
            Check(!destructive.IsFocused, "Opening a confirmation must not arm its first button.");
            editor!.Cancel();
            Check(WaitForFocus(menu), "Confirmation dismissal restores its opener.");

            ModalDialog<bool>? settings = null;
            var result = manager.ShowDialogAsync<bool>(owner, "Settings", dialog =>
            {
                settings = dialog;
                return new RelaxKonOS.App.Browser.Views.BrowserSettingsView
                    { DataContext = model.CreateSettingsEditor(dialog.Close, () => true, default) };
            });
            Dispatcher.UIThread.RunJobs();
            var field = ((Control)settings!.Window!.View.Content!).FindControl<TextBox>("HomePageBox")!;
            Check(field.IsFocused, "The hosted settings editor focuses the home page.");
            var cancel = ((Control)settings.Window.View.Content!).FindControl<Button>("CancelSettings")!;
            CheckTabCycle(host, settings.Window, field, cancel);
            ModalDialog<bool>? nested = null;
            manager.ShowDialogAsync<bool>(settings.Window, "Nested", dialog =>
            {
                nested = dialog;
                return new Button();
            });
            nested!.Cancel();
            Check(WaitForFocus(field), "Nested dialog returns focus to settings.");
            settings.Cancel();
            Check(WaitForFocus(menu) && result.IsCompleted && owner.IsActive,
                "Settings returns focus to the browser menu even with a newer application open.");

            ModalDialog<bool>? background = null;
            manager.ShowDialogAsync<bool>(owner, "Background", dialog =>
            {
                background = dialog;
                return new TextBox();
            });
            manager.Focus(other);
            background!.Cancel();
            Check(SpinWait.SpinUntil(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return manager.Windows.Count == 2;
            }, 2000) && other.IsActive && !menu.IsFocused, "Background dialog does not steal focus.");
        }
        finally { host.Close(); }

        static bool WaitForFocus(Control target) => SpinWait.SpinUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return target.IsFocused;
        }, 2000);
    }

    public static void Run()
    {
        CheckFocusReturn();
        var manager = new WindowManagerService();
        manager.Attach(new Canvas { Width = 1000, Height = 700 });
        var owner = manager.Create(new WindowCreateOptions(
            new RelaxKonOS.Core.Applications.AppId("test.modal"), "Owner", new TextBlock(),
            new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 520)));
        ModalDialog<bool>? dialog = null;
        var result = manager.ShowDialogAsync<bool>(owner, "Draft", handle =>
        {
            dialog = handle;
            return new TextBox { Text = "unsaved" };
        });
        dialog!.CanCancelAsync = () => Task.FromResult(false);
        manager.Close(dialog.Window!);
        Check(!result.IsCompleted && manager.Windows.Count == 2, "Denied chrome close retains the draft window.");
        dialog.Cancel();
        Check(!result.IsCompleted, "Denied cancel button retains the draft.");

        var confirmation = new TaskCompletionSource<bool>();
        var calls = 0;
        dialog.CanCancelAsync = () => { calls++; return confirmation.Task; };
        var cancel = dialog.CancelAsync();
        dialog.Cancel();
        manager.Close(dialog.Window!);
        Check(calls == 1, "Repeated gestures share one pending cancellation check.");
        confirmation.SetResult(true);
        Dispatcher.UIThread.RunJobs();
        Check(cancel.IsCompletedSuccessfully && result.IsCompleted, "Confirmed cancellation completes the dialog.");
        // Modal cleanup is posted from a continuation on the thread pool.
        SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return manager.Windows.Count == 1; }, 2000);
        Check(manager.Windows.Count == 1, "Confirmed cancellation removes the window and blocker.");

        var draft = manager.ShowDialogAsync<bool>(owner, "Dirty", handle =>
        {
            dialog = handle;
            RelaxKonOS.Client.Services.Dialogs.DraftDialogGuard.Attach(handle, () => false, () => true);
            return new TextBox { Text = "keep me" };
        });
        dialog!.Cancel();
        Check(manager.Windows.Count == 3 && !draft.IsCompleted, "Dirty cancellation opens an owned confirmation.");
        var confirmationVm = (RelaxKonOS.Client.Apps.Explorer.Dialogs.ConfirmDialogViewModel)
            ((Control)manager.Windows.Last().View.Content!).DataContext!;
        confirmationVm.NoCommand.Execute(null);
        SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return manager.Windows.Count == 2; }, 2000);
        Check(!draft.IsCompleted && manager.Windows.Count == 2, "Keeping changes returns to the editor.");
        dialog.Cancel();
        confirmationVm = (RelaxKonOS.Client.Apps.Explorer.Dialogs.ConfirmDialogViewModel)
            ((Control)manager.Windows.Last().View.Content!).DataContext!;
        confirmationVm.YesCommand.Execute(null);
        SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return manager.Windows.Count == 1; }, 2000);
        Check(draft.IsCompleted && manager.Windows.Count == 1, "Discarding changes closes the editor and both modal layers.");

        manager.ShowDialogAsync<bool>(owner, "Busy", handle =>
        {
            dialog = handle;
            handle.CanCancelAsync = () => Task.FromResult(false);
            return new TextBlock();
        });
        manager.Close(owner);
        Check(dialog!.Result.IsCompleted, "Owner teardown cancels even a busy dialog without prompting.");
        SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return manager.Windows.Count == 0; }, 2000);
        Check(manager.Windows.Count == 0, "Owner teardown releases the modal chain.");

        // A handler can await network work between the click and the dialog request, so the
        // owner may already be gone. That must resolve to the default result, not throw:
        // the caller is an async-void click handler whose exception would end the process.
        var created = 0;
        var orphaned = manager.ShowDialogAsync<bool>(owner, "Orphan", _ =>
        {
            created++;
            return new TextBlock();
        });
        Check(orphaned.IsCompletedSuccessfully && orphaned.Result == false,
            "A dialog requested for a closed owner resolves to the default result.");
        Check(created == 0 && manager.Windows.Count == 0,
            "A dialog requested for a closed owner creates no window and no blocker.");
        Console.WriteLine("Modal cancellation checks passed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
