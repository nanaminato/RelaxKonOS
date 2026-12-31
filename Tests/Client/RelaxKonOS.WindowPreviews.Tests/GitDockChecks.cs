using RelaxKonOS.WindowPreviews.Tests;
using RelaxKonOS.App.Git;
using RelaxKonOS.App.Git.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.WindowManager;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Git;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.Desktop;

internal static class GitDockChecks
{
    public static void Run(ShellSettings settings)
    {
        CheckConsoleReading();
        var task = RunAsync(settings); var deadline = DateTime.UtcNow.AddSeconds(45);
        while (!task.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
        if (!task.IsCompleted) throw new TimeoutException("Git dock checks timed out.");
        task.GetAwaiter().GetResult();
    }
    private static void CheckConsoleReading()
    {
        var console = new GitConsoleView(key => EditorTestLabels.Git(key));
        var host = new Window { Width = 320, Height = 180, Content = console };
        GitConsoleEntryDto Entry(int i) => new(i, DateTimeOffset.UtcNow, "git status", $"line {i}", "", 0);
        console.Append(Enumerable.Range(1, 45).Select(Entry));
        host.Show();
        try
        {
            void Pump() { Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); }
            Pump();
            var text = console.GetVisualDescendants().OfType<TextBox>().Single();
            var scroll = text.FindAncestorOfType<ScrollViewer>()!;
            bool Latest() => scroll.Offset.Y > 0 && scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 1;
            Check(Latest(), "A console opened after output arrives shows the latest entry.");
            scroll.Offset = new Vector(0, 100);
            text.SelectionStart = text.Text!.IndexOf("line 3", StringComparison.Ordinal);
            text.SelectionEnd = text.SelectionStart + 6;
            Pump();
            var position = scroll.Offset;
            console.Append([Entry(46)]);
            Pump();
            Check(scroll.Offset == position && text.SelectedText == "line 3", "Incoming output preserves the selection and reading position.");
            text.ClearSelection();
            var tools = console.GetVisualDescendants().OfType<Button>().Where(b => b.Content is Avalonia.Controls.Shapes.Path).ToArray();
            var latest = tools.Single(b => b.Name == "LatestOutput");
            Check(latest.Focus(), "Latest output is keyboard accessible.");
            host.KeyPress(Key.Enter, default, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, default, PhysicalKey.Enter, null);
            Pump();
            Check(Latest(), "Jump to the last entry.");
            console.Append([Entry(47)]);
            Pump();
            Check(Latest(), "New output follows the bottom again.");
            var wrap = (Avalonia.Controls.Primitives.ToggleButton)tools.Single(b => b.Name == "WrapConsole");
            wrap.Focus();
            host.KeyPress(Key.Space, default, PhysicalKey.Space, null);
            host.KeyRelease(Key.Space, default, PhysicalKey.Space, null);
            Pump();
            Check(wrap.IsChecked == true && text.TextWrapping == Avalonia.Media.TextWrapping.Wrap, "Wrap shows the current setting.");
            using var frame = host.CaptureRenderedFrame()!;
            var output = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa"));
            frame.Save(Path.Combine(output.FullName, "git-console.png"), PngBitmapEncoderOptions.Default);

            var block = string.Join("\n", Enumerable.Range(0, 660).Select(i => $"record-{i:D3} " + new string('a', 400)));
            console.Append([Entry(48) with { Output = block }]);
            Pump();
            var presenter = text.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().Single();
            int Marker() => console.Text.IndexOf("record-500", StringComparison.Ordinal);
            double MarkerY() => presenter.TextLayout.HitTestTextPosition(Marker()).Y;
            text.SelectionStart = Marker();
            text.SelectionEnd = Marker() + 10;
            scroll.Offset = new Vector(0, MarkerY() - 24);
            Pump();
            var before = MarkerY() - scroll.Offset.Y;
            console.Append([Entry(49) with { Output = block[..4096] }]);
            Pump();
            Check(console.Text.Length == 256 * 1024 && text.SelectedText == "record-500" &&
                  Math.Abs(MarkerY() - scroll.Offset.Y - before) <= 1,
                "Trimming wrapped output preserves the visible record and selection.");
            text.ClearSelection();
            // Position the buffer boundary between the surrogate pair.
            var trailer = $"\n[{EditorTestLabels.Git("git.dock.exit_code")}: 0]\n\n";
            console.Append([Entry(50) with { Output = "😀" + block[..(256 * 1024 - trailer.Length - 1)] }]);
            Pump();
            Check(console.Text.Length == 256 * 1024 - 1 && console.Text.StartsWith("record-000") && scroll.Offset.Y == 0,
                $"Discarding the entire reading position starts at the first intact character: {console.Text.Length}, {console.Text[..12]}, {scroll.Offset}, {trailer.Length}.");
        }
        finally { host.Close(); }
    }

    private sealed class BranchPresenter(Window host) : IGitDialogPresenter
    {
        public Task<TResult?> ShowDialogAsync<TResult>(ManagedWindow owner, string title,
            Func<ModalDialog<TResult>, Control> content, RelaxKonOS.Core.Primitives.Size preferredSize)
        {
            var manager = new RelaxKonOS.WindowManager.WindowManager();
            manager.Attach(new Canvas { Width = 800, Height = 600 });
            return manager.ShowShellDialogAsync<TResult>(title, dialog =>
            {
                host.Content = content(dialog);
                return new TextBlock();
            }, preferredSize);
        }
    }

    private static async Task CheckBranchDialogsAsync(ShellSettings settings)
    {
        var host = new Window { Width = 320, Height = 200 };
        var original = settings.Language;
        var dialogs = new GitClientDialogs(new BranchPresenter(host), EditorTestLabels.Git);
        var vm = new GitClientViewModel(DispatchProxy.Create<IServerGit, DockGitClient>(), EditorTestLabels.Git);
        vm.Branches.Add(new("main", "a", IsCurrent: true));
        vm.Branches.Add(new("feature", "b"));
        void Enter()
        {
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        }
        try
        {
            host.Show();
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
                var worktree = dialogs.ShowWorkspaceInputAsync(null!, "git.workspace.new_worktree",
                    [new("git.workspace.destination"), new("git.workspace.reference", "HEAD"), new("git.workspace.new_branch_optional", "", false)]);
                Dispatcher.UIThread.RunJobs();
                var workForm = (Grid)host.Content!;
                var workFields = workForm.GetVisualDescendants().OfType<TextBox>().ToArray();
                var createTree = workForm.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("primary"));
                Check(workFields[0].IsFocused && !createTree.IsEnabled &&
                    workFields.All(box => !string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetName(box))),
                    "Worktree opens in the required destination with named fields.");
                workFields[0].Text = "relative";
                Enter();
                Check(workFields[0].IsFocused && !createTree.IsEnabled &&
                    Avalonia.Automation.AutomationProperties.GetHelpText(workFields[0]) == EditorTestLabels.Git("git.dialog.register.absolute"),
                    "The server path error stays with the invalid field.");
                workFields[0].Text = "/srv/Project A";
                Enter();
                Check(workFields[1].IsFocused && workFields[1].SelectedText == "HEAD", "Enter selects the default revision.");
                workFields[1].Text = "--invalid";
                Check(!createTree.IsEnabled, "Options are rejected as revisions.");
                workFields[1].Text = " main ";
                Enter();
                workFields[2].Text = "bad..name";
                Check(!createTree.IsEnabled && workFields[2].IsFocused, "Invalid optional branch names cannot be submitted.");
                workFields[2].Text = "";
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(!worktree.IsCompleted && createTree.IsFocused && createTree.IsEnabled &&
                    createTree.TranslatePoint(default, host) is { } workPoint && workPoint.Y >= 0 &&
                    workPoint.Y + createTree.Bounds.Height <= host.ClientSize.Height,
                    "Holding Enter reaches the visible worktree action without submitting.");
                Enter();
                Check(worktree.IsCompleted && (await worktree)!.SequenceEqual(new[] { "/srv/Project A", "main", "" }),
                    "A new Enter submits the trimmed values and preserves the empty optional branch.");
                foreach (var mode in new[] { "mixed", "soft", "cancel" })
                {
                    var reset = dialogs.ShowResetDialogAsync(null!);
                    Dispatcher.UIThread.RunJobs();
                    var formRoot = (Grid)host.Content!;
                    var reference = formRoot.GetVisualDescendants().OfType<TextBox>().Single();
                    var choices = formRoot.GetVisualDescendants().OfType<RadioButton>().ToArray();
                    var review = formRoot.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary"));
                    Check(reference.IsFocused && reference.SelectedText == "HEAD" &&
                        choices[0].IsChecked == true && choices[1].IsChecked != true, "Reset starts with HEAD selected and mixed mode.");
                    foreach (var invalid in new[] { " ", "--hard", new string('a', 1025) })
                    {
                        reference.Text = invalid;
                        Enter();
                        Check(!review.IsEnabled && !reset.IsCompleted, "Invalid reset input cannot advance to confirmation.");
                    }
                    reference.Text = " HEAD~2 ";
                    if (mode == "soft")
                    {
                        choices[1].Focus();
                        host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                        host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                        Dispatcher.UIThread.RunJobs();
                        Check(choices[1].IsChecked == true && choices[0].IsChecked == false, "Space selects only the soft reset option.");
                    }
                    host.UpdateLayout();
                    var action = mode == "cancel" ? formRoot.GetVisualDescendants().OfType<Button>()
                        .Single(button => Equals(button.Content, EditorTestLabels.Git("common.cancel"))) : review;
                    Check(action.Focus() && action.TranslatePoint(default, host) is { } pos && pos.X >= 0 && pos.Y >= 0 &&
                        pos.X + action.Bounds.Width <= host.ClientSize.Width && pos.Y + action.Bounds.Height <= host.ClientSize.Height,
                        "Reset actions remain visible at 320 by 200.");
                    Enter();
                    Check(reset.IsCompleted && (mode == "cancel" ? await reset is null :
                        await reset == ("HEAD~2", mode == "soft")), "Reset returns the explicit choice for " + mode);
                }
                var known = new GitProjectItem("known", "Shared project", @"D:\Work\Shared");
                vm.Repositories.Add(known);
                GitProjectItem? openedProject = null;
                vm.OpenEditorProjectAsync = item => { openedProject = item; return Task.FromResult(false); };
                vm.ShowFavoriteDialogAsync = () => dialogs.ShowFavoriteDialogAsync(null!, vm);
                vm.RepositoryPathComparison = StringComparison.Ordinal;
                var opening = vm.AddFavoriteCommand.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();
                var registrationForm = (Grid)host.Content!;
                var inputs = registrationForm.GetVisualDescendants().OfType<TextBox>().ToArray();
                var primary = registrationForm.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("primary"));
                inputs[1].Text = "Draft name";
                inputs[0].Text = "D:/work/shared/";
                Check(inputs[1].IsVisible, "Case-sensitive server paths do not collapse distinct names.");
                vm.RepositoryPathComparison = StringComparison.OrdinalIgnoreCase;
                inputs[0].Text = "D:/work/shared";
                Check(!inputs[1].IsVisible && Equals(primary.Content, EditorTestLabels.Git("git.dialog.register.open")),
                    "A registered server path offers Open instead of creating another project.");
                inputs[0].Text = "D:/work/new";
                Check(inputs[1].IsVisible && inputs[1].Text == "Draft name", "Editing away from a match restores the name draft.");
                inputs[0].Text = "D:/work/shared/";
                vm.Repositories.Clear();
                Enter();
                Check(!opening.IsCompleted && inputs[1].IsVisible, "A stale Open cannot silently register a repository.");
                vm.Repositories.Add(known);
                Enter();
                Check(!opening.IsCompleted && !inputs[1].IsVisible, "A stale Register cannot silently switch to Open.");
                Enter();
                Check(opening.IsCompleted && openedProject == known, "Open reuses the registered repository with server path comparison.");
                await opening;
                vm.Repositories.Clear();
                vm.RepositoryPathComparison = StringComparison.Ordinal;
                foreach (var location in new[] { "/srv/" + new string('p', 100) + "/项目 A/", @"D:\work\项目 A\", @"\\host\share\项目 A" })
                {
                    var registering = dialogs.ShowFavoriteDialogAsync(null!, vm);
                    Dispatcher.UIThread.RunJobs();
                    var registration = (Grid)host.Content!;
                    var boxes = registration.GetVisualDescendants().OfType<TextBox>().ToArray();
                    var path = boxes[0];
                    var title = boxes[1];
                    var register = registration.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("primary"));
                    Check(path.IsFocused && !register.IsEnabled, "Registration begins in the server path.");
                    path.Text = "relative/project";
                    Enter();
                    Check(!register.IsEnabled && !registering.IsCompleted && registration.GetVisualDescendants().OfType<TextBlock>()
                        .Any(block => block.IsEffectivelyVisible && block.Text == EditorTestLabels.Git("git.dialog.register.absolute")),
                        "A relative repository path shows an inline explanation.");
                    path.Text = location;
                    host.UpdateLayout();
                    Check(register.IsEnabled && title.PlaceholderText == "项目 A" && register.TranslatePoint(default, host) is { } origin &&
                        origin.Y + register.Bounds.Height <= host.ClientSize.Height && register.Bounds.Right <= host.ClientSize.Width,
                        "Registration suggests the final directory and keeps its action visible.");
                    title.Text = " Custom ";
                    path.Text = "/tmp/other";
                    Check(title.Text == " Custom " && title.PlaceholderText == "other", "Changing the path preserves a custom name.");
                    path.Text = location;
                    if (location.StartsWith('/')) title.Text = "";
                    Enter();
                    Check(registering.IsCompleted && await registering == new GitFavoriteInput(
                        location.StartsWith('/') ? "项目 A" : "Custom", location), "Registration keeps the exact server path and uses the chosen name.");
                }
                foreach (var selected in new[] { vm.Branches[1] with { Tracking = "team/ui" }, new GitBranchDto("team/feature/ui", "c", IsRemote: true) })
                {
                    var pulling = dialogs.ShowPullDialogAsync(null!, vm, selected);
                    Dispatcher.UIThread.RunJobs();
                    var pullForm = (Grid)host.Content!;
                    var options = pullForm.GetVisualDescendants().OfType<ComboBox>().Single();
                    var go = pullForm.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("primary"));
                    Check(options.IsVisible == selected.IsRemote && pullForm.GetVisualDescendants().OfType<TextBlock>()
                        .Any(text => text.Text?.Contains(selected.IsRemote ? "team/feature/ui" : "team/ui") == true &&
                            text.Text.Contains(selected.IsRemote ? "main" : "feature")),
                        "Pull names both endpoints and limits inactive branches to fast-forward.");
                    if (selected.IsRemote) options.SelectedIndex = 1;
                    Check(go.Focus() && go.TranslatePoint(default, host) is { } pos && pos.Y + go.Bounds.Height <= host.ClientSize.Height,
                        "Pull remains reachable at 320 by 200.");
                    Enter();
                    Check(pulling.IsCompleted && (await pulling)?.Strategy == (selected.IsRemote ? "rebase" : "ff-only"),
                        "Pull submits the applicable strategy.");
                }
                foreach (var mode in new[] { "merge", "no-ff", "ff-only", "squash", "cancel" })
                {
                    var merging = dialogs.ShowMergeDialogAsync(null!, vm.Branches[1], vm);
                    Dispatcher.UIThread.RunJobs();
                    var mergeForm = (Grid)host.Content!;
                    var strategy = mergeForm.GetVisualDescendants().OfType<ComboBox>().Single();
                    var skip = mergeForm.GetVisualDescendants().OfType<CheckBox>().Single();
                    var draft = mergeForm.GetVisualDescendants().OfType<TextBox>().Single(box => box.AcceptsReturn);
                    var action = mergeForm.GetVisualDescendants().OfType<Button>().Single(button =>
                        Equals(button.Content, EditorTestLabels.Git(mode == "cancel" ? "git.dialog.merge.cancel" : "git.dialog.merge.merge_btn")));
                    draft.Text = " summary ";
                    skip.IsChecked = true;
                    Check(!draft.IsEffectivelyVisible, "Skipping a merge commit hides its message.");
                    strategy.SelectedIndex = 2;
                    Check(!skip.IsEffectivelyVisible && !draft.IsEffectivelyVisible, "Fast-forward hides commit options.");
                    strategy.SelectedIndex = 1;
                    skip.IsChecked = false;
                    Check(draft.IsEffectivelyVisible && draft.Text == " summary ", "Changing strategies preserves the message draft.");
                    strategy.SelectedIndex = mode switch { "no-ff" => 1, "ff-only" => 2, "squash" => 3, _ => 0 };
                    host.UpdateLayout();
                    Check(action.TranslatePoint(default, host) is { } location && location.Y >= 0 &&
                        location.Y + action.Bounds.Height <= host.ClientSize.Height && action.Focus(),
                        "Merge actions remain reachable at 320 by 200.");
                    Enter();
                    Check(merging.IsCompleted && await merging == (mode == "cancel" ? null :
                        new GitMergeRequest("feature", mode, mode == "squash", mode is "merge" or "no-ff" ? "summary" : null)),
                        "The merge dialog only submits applicable options for " + mode);
                }
                var tracked = vm.Branches[1] with { Tracking = "team/topic/ui" };
                vm.Remotes.Add(new("origin", "/origin"));
                vm.Remotes.Add(new("team", "/team"));
                var setting = dialogs.ShowSetTrackingDialogAsync(null!, tracked, vm);
                Dispatcher.UIThread.RunJobs();
                var form = (Grid)host.Content!;
                var remoteChoice = form.GetVisualDescendants().OfType<ComboBox>().Single();
                var target = form.GetVisualDescendants().OfType<TextBox>().Single(box => box.Parent is StackPanel);
                var apply = form.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary"));
                Check(Equals(remoteChoice.SelectedItem, "team") && target.Text == "topic/ui" && !apply.IsEnabled,
                    "Tracking retains the actual remote and nested branch and rejects unchanged input.");
                target.Text = "bad..name";
                target.Focus();
                Enter();
                Check(!apply.IsEnabled && !setting.IsCompleted, "Invalid tracking input stays open.");
                target.Text = "topic/new";
                host.UpdateLayout();
                Check(apply.IsEnabled && apply.TranslatePoint(default, host) is { } offset &&
                    offset.Y >= 0 && offset.Y + apply.Bounds.Height <= host.ClientSize.Height,
                    "Tracking actions stay inside the compact window.");
                Enter();
                Check(setting.IsCompleted && await setting is { Remote: "team", Branch: "topic/new" },
                    "Tracking submits the selected remote and nested branch.");
                vm.Remotes.Clear();
                setting = dialogs.ShowSetTrackingDialogAsync(null!, tracked, vm);
                Dispatcher.UIThread.RunJobs();
                form = (Grid)host.Content!;
                var remove = form.GetVisualDescendants().OfType<CheckBox>().Single();
                apply = form.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary"));
                Check(!apply.IsEnabled && remove.IsFocused, "Missing remotes cannot assign an implicit origin.");
                remove.IsChecked = true;
                apply.Focus();
                Enter();
                Check(setting.IsCompleted && await setting == new GitBranchTrackingRequest(),
                    "An explicit unset remains available after the remote disappears.");
                var renaming = dialogs.ShowRenameBranchDialogAsync(null!, vm.Branches[1], vm);
                Dispatcher.UIThread.RunJobs();
                var renameRoot = (Grid)host.Content!;
                var edit = renameRoot.GetVisualDescendants().OfType<TextBox>().Single();
                var rename = renameRoot.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary"));
                Check(edit.IsFocused && edit.SelectedText == "feature" && !rename.IsEnabled,
                    "Rename starts with the original name selected and requires a change.");
                foreach (var invalid in new[] { " ", " feature ", "bad..ref", "main" })
                {
                    edit.Text = invalid;
                    Enter();
                    Check(!rename.IsEnabled && !renaming.IsCompleted, "Invalid or unchanged names cannot submit.");
                }
                edit.Text = " feature/ui ";
                Enter();
                Check(renaming.IsCompleted && await renaming == "feature/ui", "Enter submits the trimmed branch name.");
                var creating = dialogs.ShowCreateBranchDialogAsync(null!, vm, new GitBranchDto("origin/feature", "b", IsRemote: true));
                Dispatcher.UIThread.RunJobs();
                var root = (Grid)host.Content!;
                var name = root.GetVisualDescendants().OfType<TextBox>().Single();
                var overwrite = root.GetVisualDescendants().OfType<CheckBox>().Last();
                var submit = root.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary"));
                Check(name.IsFocused && name.SelectedText == "feature" && overwrite.IsVisible && !submit.IsEnabled,
                    "A suggested tracking name does not implicitly overwrite a local branch.");
                overwrite.IsChecked = true;
                Check(submit.IsEnabled && Equals(submit.Content, EditorTestLabels.Git("git.dialog.new_branch.overwrite")),
                    "Explicit overwrite changes the action label.");
                foreach (var invalid in new[] { "main", "  ", "bad name", "-option", "ref..name" })
                {
                    name.Text = invalid;
                    Enter();
                    Check(!submit.IsEnabled && !creating.IsCompleted && overwrite.IsChecked == false,
                        "Changing the target clears overwrite and rejects invalid or current names.");
                }
                name.Text = "feature/new";
                Enter();
                Check(await creating is { Name: "feature/new", Track: true, Checkout: true, ResetExisting: false, StartPoint: "origin/feature" },
                    "Enter creates the requested tracking branch without overwriting.");
                var confirming = dialogs.ShowConfirmAsync(null!, new string('W', 260));
                Dispatcher.UIThread.RunJobs();
                root = (Grid)host.Content!;
                var scroll = root.Children.OfType<ScrollViewer>().Single();
                var no = root.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, EditorTestLabels.Git("git.dialog.confirm.no")));
                Check(no.IsFocused && scroll.Extent.Height > scroll.Viewport.Height &&
                    no.TranslatePoint(default, root)!.Value.Y + no.Bounds.Height <= root.Bounds.Height + 1,
                    "Long Git confirmations scroll while No remains focused and visible.");
                Enter();
                Check(!await confirming, "Enter declines a Git confirmation by default.");
            }
        }
        finally { host.Close(); settings.Language = original; }
    }

    private static async Task CheckCommitToolAsync(ShellSettings settings)
    {
        var original = settings.Language;
        var host = new Window { Width = 250, Height = 440 };
        void Layout() { Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); }
        try
        {
            host.Show();
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
                var api = DispatchProxy.Create<IServerGit, DockGitClient>();
                var fake = (DockGitClient)(object)api;
                var repo = new GitProjectItem("one", "One", "/one");
                var vm = new GitClientViewModel(api, EditorTestLabels.Git) { SelectedRepository = repo };
                var view = new GitCommitToolView { DataContext = vm };
                host.Content = view;
                var message = view.FindControl<TextBox>("CommitMessageInput")!;
                var commit = view.FindControl<Button>("CommitButton")!;
                var push = view.FindControl<Button>("PushButton")!;
                var status = new GitStatusDto(new string('a', 64), "main", [new("work.cs", Staged: true, ContentRevision: new string('b', 64))], [new("work.cs", ContentRevision: new string('b', 64))],
                    [new("src/" + new string('w', 90))], [], "v") { WorkspaceRevision = new string('c', 64) };
                fake.ReadStatus = () => Task.FromResult(status);
                await vm.RefreshChangesCommand.ExecuteAsync(null);
                Layout();
                message.Text = "  ";
                vm.Changes[0].IsSelected = true;
                Check(!commit.IsEffectivelyEnabled && !push.IsEffectivelyEnabled, "Blank messages cannot open a second commit form.");
                message.Text = "Fix the editor";
                await vm.RefreshChangesCommand.ExecuteAsync(null);
                Layout();
                Check(vm.SelectedCount == 1 && commit.IsEffectivelyEnabled && push.IsEffectivelyEnabled &&
                    vm.CommitMessage == message.Text, "Refresh retains the draft and one selection for a partially staged file.");
                foreach (var button in new[] { commit, push })
                {
                    var pos = button.TranslatePoint(default, host)!.Value;
                    Check(pos.X >= 0 && pos.X + button.Bounds.Width <= 250 && pos.Y + button.Bounds.Height <= 440,
                        "Both commit actions fit a 250 DIP sidebar.");
                }
                var folder = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "git-dock");
                Directory.CreateDirectory(folder);
                using var image = new RenderTargetBitmap(new PixelSize(250, 440));
                image.Render(host);
                image.Save(Path.Combine(folder, "commit-" + culture + ".png"), new PngBitmapEncoderOptions());
                host.Height = 190;
                Layout();
                var scroller = view.FindControl<ScrollViewer>("PanelScroll")!;
                scroller.Offset = new Vector(0, scroller.Extent.Height);
                Layout();
                var bottom = push.TranslatePoint(default, host)!.Value.Y;
                Check(bottom >= 0 && bottom + push.Bounds.Height <= 190, "Short sidebars can scroll to both submit actions.");
                host.Height = 440;
                Layout();
                fake.ReadStatus = () => Task.FromException<GitStatusDto>(new IOException("offline"));
                await vm.RefreshChangesCommand.ExecuteAsync(null);
                Check(vm.ChangesReadError?.Contains("offline") == true && vm.SelectedCount == 1 && !vm.ShowCleanWorkingTree &&
                    !vm.CommitCommand.CanExecute(null), "A failed refresh keeps visible choices without submitting stale data.");
                fake.ReadStatus = () => Task.FromResult(status);
                await vm.RefreshChangesCommand.ExecuteAsync(null);
                Check(vm.ChangesReadError == null && vm.CommitCommand.CanExecute(null), "A successful refresh revalidates the selection.");
                vm.AmendCommit = true;
                vm.ShowConfirmAsync = _ => Task.FromResult(false);
                await vm.CommitCommand.ExecuteAsync(null);
                Check(fake.CommitRequests.Count == 0 && vm.SelectedCount == 1, "Amend requires explicit confirmation.");
                vm.AmendCommit = false;
                var pending = new TaskCompletionSource<bool>();
                vm.PrepareEditorOperationAsync = () => pending.Task;
                var save = vm.CommitCommand.ExecuteAsync(null);
                Check(!vm.IsBusy && !vm.CommitAndPushCommand.CanExecute(null) && !commit.IsEffectivelyEnabled,
                    "Preparing the editor blocks duplicate submission without locking file saves.");
                vm.SelectedRepository = new("two", "Two", "/two");
                Check(string.IsNullOrEmpty(vm.CommitMessage) && vm.SelectedCount == 0 && !vm.AmendCommit, "Another project starts with its own draft.");
                vm.SelectedRepository = repo;
                await vm.RefreshChangesCommand.ExecuteAsync(null);
                pending.SetResult(true);
                await save;
                Check(fake.CommitRequests.Count == 0 && vm.CommitMessage == "Fix the editor", "Switching away during save cancels submission and preserves the draft.");
                vm.PrepareEditorOperationAsync = null;
                await vm.RefreshChangesCommand.ExecuteAsync(null);
                vm.Changes[0].IsSelected = true;
                var previews = 0;
                vm.ShowPushDialogAsync = () => { previews++; return Task.FromResult(false); };
                await vm.CommitCommand.ExecuteAsync(null);
                Check(fake.CommitRequests.Count == 1 && vm.SelectedCount == 1 && vm.CommitMessage == "Fix the editor" && previews == 0,
                    "Commit failure retains the selection and message.");
                fake.CommitSuccess = true;
                await vm.CommitCommand.ExecuteAsync(null);
                Check(fake.CommitRequests.Count == 2 && fake.CommitRequests[1].Paths is ["work.cs"] &&
                    vm.CommitMessage == "" && vm.SelectedCount == 0 && previews == 0, "Plain commit clears only after success and never opens push.");
                vm.CommitMessage = "Amend";
                vm.AmendCommit = true;
                vm.ShowConfirmAsync = _ => Task.FromResult(true);
                vm.Changes[0].IsSelected = true;
                await vm.CommitAndPushCommand.ExecuteAsync(null);
                Check(fake.CommitRequests is [_, _, { Amend: true }] && previews == 1 && !vm.AmendCommit &&
                    fake.Pushes.Count == 0, "Commit and push opens a single preview without sending a push.");
            }
        }
        finally { host.Close(); settings.Language = original; }
    }

    private static async Task CheckPushPreviewAsync(ShellSettings settings)
    {
        var original = settings.Language;
        var host = new Window { Width = 320, Height = 360 };
        var dialogs = new GitClientDialogs(new BranchPresenter(host), EditorTestLabels.Git);
        void Layout() { Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); }
        try
        {
            host.Show();
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
                var api = DispatchProxy.Create<IServerGit, DockGitClient>();
                var fake = (DockGitClient)(object)api;
                var vm = new GitClientViewModel(api, EditorTestLabels.Git)
                {
                    SelectedRepository = new("repo", "Repo", "/repo"),
                    Status = new(new string('a', 64), "main", [], [], [], [], "v") { WorkspaceRevision = new string('c', 64) }
                };
                var late = new TaskCompletionSource<GitPushPreviewDto>();
                fake.Preview = () => late.Task;
                var load = vm.PreparePushPreviewAsync();
                var result = dialogs.ShowPushDialogAsync(null!, vm);
                Layout();
                var root = (UserControl)host.Content!;
                var submit = root.FindControl<Button>("PushButton")!;
                var cancel = root.FindControl<Button>("CancelButton")!;
                var retry = root.FindControl<Button>("Retry")!;
                var pages = root.FindControl<ComboBox>("PreviewPage")!;
                var list = root.FindControl<ListBox>("CommitList")!;
                var files = root.FindControl<Border>("FilesPane")!;
                Check(!submit.IsEnabled && cancel.IsEnabled && vm.PushIsLoading, "Preview waits without blocking cancellation.");
                var target = "feature/" + new string('x', 90);
                vm.PushSelectedBranch = target;
                var preview = new GitPushPreviewDto(new string('a', 64), "main", "origin", target, true, 122, [DockGitClient.Commits[0]]);
                fake.Preview = () => Task.FromResult(preview);
                await vm.LoadPushPreviewAsync();
                late.SetException(new IOException("old"));
                await load;
                Layout();
                Check(vm.PushCommitCount == 122 && vm.PushScopeLabel.Contains("122") && submit.IsEnabled && !retry.IsVisible && vm.PushFileCount == 4,
                    "A stale failure cannot replace the new destination or its uncapped total.");
                Check(pages.IsEffectivelyVisible && list.IsEffectivelyVisible && list.Bounds.Width > 260 && !files.IsVisible,
                    "Compact push preview gives the commit list a full pane.");
                list.SelectedIndex = 0;
                Layout();
                Check(files.IsEffectivelyVisible && files.Bounds.Width > 260 && vm.PushHasSelectedCommit,
                    "Selecting a commit opens its files at narrow widths.");
                var folder = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "git-dock");
                Directory.CreateDirectory(folder);
                using var image = new RenderTargetBitmap(new PixelSize(320, 360));
                image.Render(host);
                image.Save(Path.Combine(folder, "push-" + culture + ".png"), new PngBitmapEncoderOptions());
                host.Width = 850;
                Layout();
                Check(files.IsEffectivelyVisible && list.IsEffectivelyVisible && !pages.IsVisible && list.SelectedIndex == 0,
                    "Widening restores the two panes and selection.");
                host.Width = 320;
                Layout();
                fake.Preview = () => Task.FromResult(preview with { RemoteBranch = "wrong" });
                await vm.LoadPushPreviewAsync();
                Check(!vm.CanConfirmPush && !await vm.ExecutePushFromDialogAsync(null), "A mismatched preview cannot authorize a push.");
                fake.Preview = () => Task.FromException<GitPushPreviewDto>(new IOException("offline"));
                await vm.LoadPushPreviewAsync();
                Layout();
                Check(retry.IsEffectivelyVisible && !submit.IsEnabled && vm.PushSelectedBranch == target,
                    "Preview failure retains the target and offers retry.");
                fake.Preview = () => Task.FromResult(preview with { AheadCount = 0, Commits = [] });
                retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout();
                Check(!submit.IsEnabled && !retry.IsVisible, "Existing up-to-date branches have nothing to push.");
                fake.Preview = () => Task.FromResult(preview with { RemoteBranchExists = false, AheadCount = 0, Commits = [] });
                await vm.LoadPushPreviewAsync();
                Layout();
                Check(submit.IsEnabled, "A missing remote branch can be created even with no new commits.");
                fake.PendingPush = new();
                submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout();
                Check(!submit.IsEnabled && !cancel.IsEnabled && !result.IsCompleted && !await vm.ExecutePushFromDialogAsync(null)
                    && fake.Pushes.Count == 1 && fake.Pushes[0].RemoteBranch == target, "In-flight push is single-shot and cannot be dismissed.");
                fake.PendingPush.SetResult(new GitOperationResult(false, Message: "offline"));
                Layout();
                Check(cancel.IsEnabled && submit.IsEnabled && vm.PushStatusMessage.Contains("offline"), "Failed push keeps the target for retry.");
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!await result, "Cancellation closes the idle push dialog.");
                vm.SelectedRepository = new("two", "Other", "/two");
                Check(!vm.CanConfirmPush && !await vm.ExecutePushFromDialogAsync(null), "Project changes invalidate the confirmation.");
                vm.Status = new(new string('a', 64), "main", [], [], [], [], "v") { WorkspaceRevision = new string('c', 64) };
                var delayed = new TaskCompletionSource<GitPushPreviewDto>();
                fake.Preview = () => delayed.Task;
                vm.ShowPushDialogAsync = () => dialogs.ShowPushDialogAsync(null!, vm);
                var opening = vm.PushCommand.ExecuteAsync(null);
                Layout();
                root = (UserControl)host.Content!;
                Check(vm.PushIsLoading && !opening.IsCompleted, "The preview window opens before the response arrives.");
                root.FindControl<Button>("CancelButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await opening;
                delayed.SetResult(preview with { RemoteBranch = "main" });
                Layout();
                Check(!vm.IsBusy && !vm.CanConfirmPush && vm.PushCommits.Count == 0 && fake.Pushes.Count == 1,
                    "Closing a pending preview discards late data without pushing.");
            }
        }
        finally { host.Close(); settings.Language = original; }
    }

    private static async Task CheckPushTargetAsync(ShellSettings settings)
    {
        var original = settings.Language;
        var host = new Window { Width = 320, Height = 240 };
        var dialogs = new GitClientDialogs(new BranchPresenter(host), EditorTestLabels.Git);
        void Layout() { Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); }
        try
        {
            host.Show();
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
                var api = DispatchProxy.Create<IServerGit, DockGitClient>();
                var fake = (DockGitClient)(object)api;
                var vm = new GitClientViewModel(api, EditorTestLabels.Git) { SelectedRepository = new("repo", "Repo", "/repo") };
                vm.Remotes.Add(new("origin", "a"));
                vm.Remotes.Add(new("fork", "b"));
                fake.ReadBranches = () => Task.FromException<IReadOnlyList<GitBranchDto>>(new IOException());
                var result = dialogs.ShowRemoteBranchPickerDialogAsync(null!, "origin", "main", vm);
                Layout();
                var root = (UserControl)host.Content!;
                var remote = root.FindControl<ComboBox>("RemoteBox")!;
                var branch = root.FindControl<ComboBox>("BranchBox")!;
                var confirm = root.FindControl<Button>("ConfirmButton")!;
                var failure = root.FindControl<StackPanel>("Failure")!;
                Check(failure.IsVisible && branch.Text == "main" && confirm.IsEnabled, "Failed suggestions allow a manual push target.");
                var pending = new TaskCompletionSource<IReadOnlyList<GitBranchDto>>();
                fake.ReadBranches = () => pending.Task;
                failure.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                branch.Text = "feature/draft";
                remote.SelectedItem = "fork";
                Check(!confirm.IsEnabled && string.IsNullOrEmpty(branch.Text), "A new remote requires an explicit branch.");
                branch.Text = "my/new-target";
                pending.SetResult([new("origin/main", "a", IsRemote: true), new("fork/release/v1", "b", IsRemote: true),
                    new("fork/HEAD", "b", IsRemote: true), new("forked/no", "c", IsRemote: true), new("fork/local", "d")]);
                Layout();
                Check(branch.Items.Cast<string>().SequenceEqual(["release/v1"]) && branch.Text == "my/new-target" &&
                    !failure.IsVisible && vm.Branches.Count == 0, "Late suggestions respect the new remote and preserve its draft.");
                remote.SelectedItem = "origin";
                Layout();
                Check(branch.Text == "feature/draft" && branch.Items.Cast<string>().SequenceEqual(["main"]),
                    "Returning to a remote restores its own draft and suggestions.");
                foreach (var invalid in new[] { "", "bad name", "bad:ref", ".hidden/main", "bad.lock", "HEAD", "a..b", "-x" })
                {
                    branch.Text = invalid;
                    Check(!confirm.IsEnabled, "Invalid push targets cannot be submitted.");
                }
                remote.SelectedItem = "fork";
                Layout();
                var pos = confirm.TranslatePoint(default, host)!.Value;
                Check(pos.Y >= 0 && pos.Y + confirm.Bounds.Height <= 240 && confirm.IsEnabled, "Short dialogs keep confirmation reachable.");
                var folder = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "git-dock");
                Directory.CreateDirectory(folder);
                using var image = new RenderTargetBitmap(new PixelSize(320, 240));
                image.Render(host);
                image.Save(Path.Combine(folder, "target-" + culture + ".png"), new PngBitmapEncoderOptions());
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(await result == ("fork", "my/new-target"), "Confirmation returns the displayed remote and branch.");
                var selected = dialogs.ShowRemoteBranchPickerDialogAsync(null!, "fork", "draft", vm);
                Layout();
                root = (UserControl)host.Content!;
                branch = root.FindControl<ComboBox>("BranchBox")!;
                branch.SelectedIndex = 0;
                Layout();
                Check(branch.Text == "release/v1", "Choosing a suggested branch replaces the manual draft.");
                branch.Focus();
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Layout();
                Check(selected.IsCompleted && await selected == ("fork", "release/v1"), "Enter confirms the selected suggestion.");
                var cancelled = dialogs.ShowRemoteBranchPickerDialogAsync(null!, "gone", "old", vm);
                Layout();
                root = (UserControl)host.Content!;
                Check(!root.FindControl<Button>("ConfirmButton")!.IsEnabled, "A missing remote is never silently replaced.");
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Layout();
                Check(cancelled.IsCompleted && await cancelled == null, "Escape cancels the target picker.");
            }
        }
        finally { host.Close(); settings.Language = original; }
    }

    private static async Task CheckRemotesAsync(ShellSettings settings)
    {
        var original = settings.Language;
        var host = new Window { Width = 320, Height = 390 };
        void Layout() { Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); }
        try
        {
            host.Show();
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
                var api = DispatchProxy.Create<IServerGit, DockGitClient>();
                var fake = (DockGitClient)(object)api;
                var first = new GitProjectItem("one", "One", "/one");
                var vm = new GitClientViewModel(api, EditorTestLabels.Git) { SelectedRepository = first };
                var view = new GitRemotesView(vm);
                host.Content = view;
                var list = view.FindControl<ListBox>("CompactRemotes")!;
                var grid = view.FindControl<DataGrid>("RemoteGrid")!;
                Task Refresh() => vm.RefreshRemotesCommand.ExecuteAsync(null);
                await Refresh();
                Layout();
                Check(vm.ShowEmptyRemotes && !vm.FetchSelectedRemoteCommand.CanExecute(null), "Empty remote list disables fetch.");
                var origin = new GitRemoteDto("origin", "https://example.invalid/one");
                var upstream = new GitRemoteDto("upstream", "https://example.invalid/" + new string('a', 130), "ssh://example.invalid/repo");
                fake.ListRemotes = () => Task.FromResult<IReadOnlyList<GitRemoteDto>>([origin, upstream]);
                await Refresh();
                Layout();
                list.SelectedItem = upstream;
                await Refresh();
                Layout();
                Check(list.IsEffectivelyVisible && list.SelectedItem == upstream && vm.SelectedRemote == upstream &&
                    vm.FetchSelectedRemoteCommand.CanExecute(null), "Refresh preserves the selected remote in compact mode.");
                var buttons = view.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible &&
                    (b.CommandParameter is GitRemoteDto || b.Parent is WrapPanel)).ToArray();
                Check(buttons.Any(b => b.Command == vm.EditRemoteCommand && b.CommandParameter == origin) &&
                    buttons.Any(b => b.Command == vm.RemoveRemoteCommand && b.CommandParameter == upstream) &&
                    buttons.All(b => b.TranslatePoint(default, host) is { } pos && pos.X >= 0 && pos.X + b.Bounds.Width <= 320),
                    "Compact remote actions fit and target their own rows.");
                using var image = new RenderTargetBitmap(new PixelSize(320, 390));
                image.Render(host);
                var folder = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "git-dock");
                Directory.CreateDirectory(folder);
                image.Save(Path.Combine(folder, "remotes-" + culture + ".png"), new PngBitmapEncoderOptions());
                host.Width = 1000;
                Layout();
                Check(grid.IsEffectivelyVisible && grid.SelectedItem == upstream, "Wide remote table keeps the same selection.");
                host.Width = 320;
                Layout();
                fake.ListRemotes = () => Task.FromException<IReadOnlyList<GitRemoteDto>>(new IOException("offline"));
                await Refresh();
                Check(vm.RemoteLoadError != null && !vm.ShowEmptyRemotes && vm.SelectedRemote == upstream,
                    "Read failures retain the last remote list with a distinct error.");
                var pending = new TaskCompletionSource<IReadOnlyList<GitRemoteDto>>();
                fake.ListRemotes = () => pending.Task;
                var late = Refresh();
                Check(vm.IsReadingRemotes && vm.RemoteLoadError == null, "Retry clears the earlier error.");
                var confirm = new TaskCompletionSource<bool>();
                vm.ShowConfirmAsync = _ => confirm.Task;
                var remove = vm.RemoveRemoteCommand.ExecuteAsync(upstream);
                vm.SelectedRepository = new("two", "Two", "/two");
                vm.SelectedRepository = first;
                confirm.SetResult(true);
                await remove;
                pending.SetResult([origin]);
                await late;
                Check(fake.RemoteWrites.Count == 0 && vm.Remotes.Count == 0 && !vm.IsReadingRemotes,
                    "Project switches invalidate both delayed confirmations and reads, even on return.");
                var dialog = new TaskCompletionSource<GitRemoteRequest?>();
                vm.ShowRemoteDialogAsync = _ => dialog.Task;
                var add = vm.AddRemoteCommand.ExecuteAsync(null);
                vm.SelectedRepository = new("two", "Two", "/two");
                dialog.SetResult(new("origin", origin.FetchUrl));
                await add;
                Check(fake.RemoteWrites.Count == 0 && !vm.IsWritingRemote, "Add never writes to a different project.");
                fake.ListRemotes = () => Task.FromResult<IReadOnlyList<GitRemoteDto>>([origin, upstream]);
                await Refresh();
                var renamed = upstream with { Name = "fork" };
                vm.ShowRemoteDialogAsync = remote => Task.FromResult<GitRemoteRequest?>(
                    remote == upstream ? new(renamed.Name, renamed.FetchUrl, renamed.PushUrl) : null);
                fake.ListRemotes = () => Task.FromResult<IReadOnlyList<GitRemoteDto>>([origin, renamed]);
                await vm.EditRemoteCommand.ExecuteAsync(upstream);
                Layout();
                Check(vm.SelectedRemote == renamed && fake.RemoteWrites is ["two"], "A renamed remote stays selected.");
                vm.ShowConfirmAsync = _ => Task.FromResult(false);
                await vm.RemoveRemoteCommand.ExecuteAsync(renamed);
                Check(fake.RemoteWrites.Count == 1 && vm.SelectedRemote == renamed, "Cancelled removal keeps the selected remote.");
                vm.ShowConfirmAsync = _ => Task.FromResult(true);
                fake.ListRemotes = () => Task.FromResult<IReadOnlyList<GitRemoteDto>>([origin]);
                await vm.RemoveRemoteCommand.ExecuteAsync(renamed);
                Check(fake.RemoteWrites is ["two", "two"] && vm.SelectedRemote == origin, "Confirmed removal selects a surviving remote.");
            }
        }
        finally { host.Close(); settings.Language = original; }
    }

    private static async Task CheckPickerAsync(ShellSettings settings)
    {
        var original = settings.Language;
        var host = new Window { Width = 320, Height = 320 };
        void Layout() { Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); }
        void Press(Key key, PhysicalKey physical)
        {
            host.KeyPress(key, RawInputModifiers.None, physical, null);
            host.KeyRelease(key, RawInputModifiers.None, physical, null);
            Layout();
        }
        try
        {
            host.Show();
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
                var api = DispatchProxy.Create<IServerGit, DockGitClient>();
                var fake = (DockGitClient)(object)api;
                GitProjectItem? opened = null;
                var vm = new GitClientViewModel(api, EditorTestLabels.Git) { IsStarting = false };
                vm.OpenEditorProjectAsync = repo => { opened = repo; return Task.FromResult(false); };
                var view = new GitProjectPickerView(vm);
                host.Content = view;
                bool Visible(string name) => view.FindControl<Control>(name)!.IsEffectivelyVisible;
                var pending = new TaskCompletionSource<IReadOnlyList<GitFavoriteDto>>();
                fake.ListProjects = () => pending.Task;
                var load = vm.RefreshRepositoriesAsync();
                Layout();
                Check(Visible("Loading") && !Visible("Empty"), "Picker waits for the server.");
                pending.SetException(new IOException("offline"));
                await load;
                Layout();
                Check(Visible("Retry") && !Visible("Empty") && !Visible("Loading"), "Failure offers retry.");
                fake.ListProjects = () => Task.FromResult<IReadOnlyList<GitFavoriteDto>>([]);
                view.FindControl<Button>("Retry")!.Focus();
                Press(Key.Enter, PhysicalKey.Enter);
                Check(Visible("Empty") && !Visible("Retry"), "Retry can return an empty catalog.");
                var delayed = new TaskCompletionSource<GitDiscoveryPage>();
                vm.ShowRemotePathPickerAsync = () => Task.FromResult<string?>("/chosen");
                fake.Discover = query => query is { Roots: ["/chosen"], MaxDepth: 3, Cursor: null }
                    ? delayed.Task : throw new InvalidOperationException();
                var discovery = vm.SearchWorktreesCommand.ExecuteAsync(null);
                Check(vm.IsSearching && !discovery.IsCompleted, "Search only starts for an explicitly selected folder.");
                vm.CancelDiscoveryCommand.Execute(null);
                var result = new GitDiscoveryPage(new(
                    RelaxKonOS.Protocol.Common.ObservationSummary.Create(DateTimeOffset.UtcNow,
                        [new("git.search", RelaxKonOS.Protocol.Common.ObservationSourceStatus.Succeeded, [])]),
                    [new("/chosen/project", "project")]), null);
                delayed.SetResult(result);
                await discovery;
                Check(!vm.IsSearching && vm.DiscoveryResults.Count == 0, "Ignore cancelled discovery replies.");
                fake.Discover = _ => Task.FromResult(result);
                await vm.SearchWorktreesCommand.ExecuteAsync(null);
                Check(vm.DiscoveryResults.Count == 1 && vm.PickerProjects.Count == 0, "Discovery never favorites candidates.");
                vm.CancelDiscoveryCommand.Execute(null);
                vm.ShowRemotePathPickerAsync = null;
                var favorite = new GitFavoriteDto("one", "Alpha" + new string('a', 80), "/workspace/" + new string('b', 130), "revision");
                var repo = GitProjectItem.FromFavorite(favorite);
                fake.ListProjects = () => Task.FromResult<IReadOnlyList<GitFavoriteDto>>([favorite, new("two", "Beta", "/two", "revision")]);
                await vm.RefreshRepositoriesAsync();
                Layout();
                var search = view.FindControl<TextBox>("Search")!;
                search.Focus();
                Press(Key.Enter, PhysicalKey.Enter);
                Check(opened == null, "Ambiguous search never opens a project.");
                search.Text = "absent";
                Layout();
                Check(Visible("NoMatches") && !Visible("Empty"), "Unmatched search retains the catalog.");
                search.Text = " WORKSPACE ";
                await vm.RefreshRepositoriesAsync();
                Layout();
                var card = view.GetVisualDescendants().OfType<Button>().Single(b => b.CommandParameter is GitProjectItem && b.Command == vm.OpenProjectCommand);
                Check(card.Command == vm.OpenProjectCommand && card.IsEffectivelyEnabled && Equals(card.CommandParameter, repo) && ReferenceEquals(card.CommandParameter, vm.PickerProjects.Single()),
                    "Filtered project action targets the matching path after refresh.");
                Press(Key.Enter, PhysicalKey.Enter);
                Check(opened?.Path == repo.Path && opened.Id.StartsWith("wt_"), "Enter resolves the only match.");
                Press(Key.Escape, PhysicalKey.Escape);
                Check(vm.PickerProjects.Count == 2, "Escape restores all projects.");
                search.Text = "alpha";
                Layout();
                Check(vm.PickerProjects is [var match] && match == repo, "Search also matches names.");
                foreach (var name in new[] { "OpenFolder", "Register" })
                {
                    var button = view.FindControl<Button>(name)!;
                    var pos = button.TranslatePoint(default, host)!.Value;
                    Check(pos.X >= 0 && pos.X + button.Bounds.Width <= 320 && pos.Y + button.Bounds.Height <= 320,
                        "Picker footer fits at 320px.");
                }
                var folder = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "git-dock");
                Directory.CreateDirectory(folder);
                using var image = new RenderTargetBitmap(new PixelSize(320, 320));
                image.Render(host);
                image.Save(Path.Combine(folder, "picker-" + culture + ".png"), new PngBitmapEncoderOptions());
                vm.SelectedRepository = repo;
                var overview = new GitOverviewView(vm);
                host.Content = overview;
                Layout();
                var changes = overview.FindControl<Border>("Changes")!;
                var tracking = overview.FindControl<TextBlock>("Tracking")!;
                Check(!changes.IsEffectivelyVisible, "Unknown working tree counts stay hidden.");
                vm.Status = new(new string('a', 64), "feature/" + new string('c', 90), [], [], [], [], "v", Upstream: "origin/" + new string('d', 110)) { WorkspaceRevision = new string('c', 64) };
                Layout();
                var body = overview.FindControl<ScrollViewer>("Body")!;
                Check(changes.IsEffectivelyVisible && tracking.IsEffectivelyVisible && body.Extent.Width <= body.Viewport.Width,
                    "Long tracking names wrap in the narrow overview.");
                vm.Status = vm.Status with { Upstream = null };
                Layout();
                Check(!tracking.IsEffectivelyVisible && changes.IsEffectivelyVisible, "Local branches omit tracking counts.");
            }
        }
        finally { host.Close(); settings.Language = original; }
    }

    private static async Task CheckHistoryAsync(ShellSettings settings)
    {
        var original = settings.Language;
        var api = DispatchProxy.Create<IServerGit, DockGitClient>();
        var fake = (DockGitClient)(object)api;
        var repo = new GitProjectItem("one", "First", "/one");
        var vm = new GitClientViewModel(api, EditorTestLabels.Git) { SelectedRepository = repo };
        await vm.RefreshCommand.ExecuteAsync(null);
        var first = vm.Commits[0];
        var second = vm.Commits[1] = vm.Commits[1] with { Body = "" };
        var log = new GitLogView(vm);
        var host = new Window { Width = 960, Height = 580, Content = log };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            var expand = log.FindControl<Button>("ExpandFilesButton")!;
            var collapse = log.FindControl<Button>("CollapseFilesButton")!;
            var body = log.FindControl<SelectableTextBlock>("CommitBody")!;
            var pending = new TaskCompletionSource<GitCommitDetailDto>();
            fake.DetailRead = _ => pending.Task;
            vm.SelectedCommit = first;
            Check(vm.IsLoadingCommit && vm.CommitDetail is null, "No file count is inferred while the detail request is pending.");
            Dispatcher.UIThread.RunJobs();
            Check(!expand.IsEnabled && !collapse.IsEnabled, "Pending history does not offer empty tree actions.");
            fake.DetailRead = null;
            vm.SelectedCommit = second;
            vm.SelectedCommit = first;
            pending.SetException(new IOException("old request"));
            Dispatcher.UIThread.RunJobs();
            Check(vm.CommitDetail?.Sha == first.Sha && vm.DetailFailure is null && vm.CommitChangedFiles.Count > 0,
                "A late error cannot replace a newer result for the same commit.");
            Check(body.IsEffectivelyVisible && body.Text == first.Body && expand.IsEnabled && collapse.IsEnabled,
                "Commit notes and folder controls are available when populated.");
            var metadata = log.FindControl<ScrollViewer>("MetadataScroll")!;
            vm.Commits[0] = first with { Body = string.Join("\n", Enumerable.Repeat("Long note", 40)) };
            Dispatcher.UIThread.RunJobs();
            vm.SelectedCommit = vm.Commits[0];
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            metadata.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            Check(metadata.Offset.Y > 0, "Long commit notes can be read to the end.");
            vm.Commits[1] = second with { Body = string.Join("\n", Enumerable.Repeat("Next note", 40)) };
            Dispatcher.UIThread.RunJobs();
            vm.SelectedCommit = vm.Commits[1];
            Dispatcher.UIThread.RunJobs();
            Check(metadata.Offset.Y == 0 && body.Text == vm.Commits[1].Body,
                "A new commit starts at the subject even after long notes.");
            vm.Commits[0] = first;
            vm.Commits[1] = second;
            Dispatcher.UIThread.RunJobs();
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = language;
                vm.SelectedCommit = null;
                fake.DetailRead = _ => Task.FromException<GitCommitDetailDto>(new IOException("offline"));
                vm.SelectedCommit = second;
                Dispatcher.UIThread.RunJobs();
                Check(!body.IsEffectivelyVisible && !expand.IsEnabled && !collapse.IsEnabled,
                    "Empty notes and unavailable file trees leave no stale actions.");
                var retry = log.FindControl<Button>("DetailRetry")!;
                var count = log.FindControl<TextBlock>("CommitFileCount")!;
                Check(retry.IsEffectivelyVisible && string.IsNullOrEmpty(count.Text) &&
                    log.FindControl<SelectableTextBlock>("DetailError")!.Text?.Contains("offline") == true &&
                    log.FindControl<SelectableTextBlock>("CommitHash")!.Text == second.Sha,
                    "A failed detail read keeps selectable commit metadata and offers retry instead of zero files.");
                fake.DetailRead = sha => Task.FromResult(new GitCommitDetailDto(sha, "author", "date", "subject", [], []));
                await vm.RetryCommitDetailCommand.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();
                Check(!retry.IsEffectivelyVisible && count.Text == string.Format(EditorTestLabels.Git("git.log.file_count_format"), 0) &&
                      vm.SelectedCommit == second && !expand.IsEnabled && !collapse.IsEnabled, "Successful retry reports an actual empty file list without changing selection.");
            }
            vm.Status = await fake.ReadStatus();
            await vm.RevertCommand.ExecuteAsync(second);
            Check(fake.Reverted.Count == 0, "Revert requires explicit confirmation.");
            var confirmation = new TaskCompletionSource<bool>();
            vm.ShowConfirmAsync = message =>
            {
                Check(message.Contains(second.ShortSha) && message.Contains(second.Subject), "Revert confirmation identifies the commit.");
                return confirmation.Task;
            };
            var reverting = vm.RevertCommand.ExecuteAsync(second);
            vm.SelectedRepository = new("two", "Second", "/two");
            vm.Commits.Add(second);
            vm.Status = await fake.ReadStatus();
            confirmation.SetResult(true);
            await reverting;
            Check(fake.Reverted.Count == 0, "A different repository cannot inherit the revert confirmation.");
            vm.PrepareEditorOperationAsync = () => Task.FromResult(false);
            await vm.RevertCommand.ExecuteAsync(second);
            Check(fake.Reverted.Count == 0, "Cancelling draft preparation prevents revert.");
            vm.PrepareEditorOperationAsync = () => Task.FromResult(true);
            await vm.RevertCommand.ExecuteAsync(second);
            Check(fake.Reverted.Single() == ("two", second.Sha), "The confirmed revert submits the selected full SHA once.");
        }
        finally { host.Close(); settings.Language = original; }
    }

    private static async Task CheckDiffLayoutAsync(ShellSettings settings)
    {
        var original = settings.Language;
        var host = new Window { Width = 320, Height = 210 };
        var dialogs = new GitClientDialogs(new BranchPresenter(host), EditorTestLabels.Git);
        var vm = new GitClientViewModel(null!, EditorTestLabels.Git);
        try
        {
            host.Show();
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            foreach (var kind in new[] { "binary", "empty", "stats", "text" })
            {
                settings.Language = culture;
                var patch = kind switch
                {
                    "stats" => new string('W', 140) + " | 100 +++++",
                    "text" => "--- a/a.cs\n+++ b/a.cs\n@@ -1 +1 @@\n-old\n+new\n",
                    _ => ""
                };
                var diff = new GitDiffDto(new string('X', 120) + ".cs", "v1", "old.cs", patch,
                    1234567, 1234567, kind == "binary", kind == "stats");
                var result = dialogs.ShowFileDiffAsync(null!, diff, vm);
                Dispatcher.UIThread.RunJobs();
                var root = (UserControl)host.Content!;
                var pane = root.GetVisualDescendants().OfType<GitDiffPane>().Single();
                var data = (GitDiffPresentation)pane.DataContext!;
                var close = root.FindControl<Button>("CloseAction")!;
                var path = pane.FindControl<SelectableTextBlock>("PathLabel")!;
                Check(path.Bounds.Width > 220 && path.Text == "old.cs → " + diff.Path &&
                    close.TranslatePoint(default, root) is { } point && point.X + close.Bounds.Width <= 321 &&
                    point.Y + close.Bounds.Height <= 211, "Long renamed paths and Close fit the narrow diff dialog.");
                Check(data.IsBinary == (kind == "binary") && data.IsEmpty == (kind == "empty") &&
                    data.HasTextPatch == (kind == "text") && data.IsTruncated == (kind == "stats") &&
                    (kind != "stats" || pane.FindControl<SelectableTextBlock>("Statistics")!.Text == patch),
                    "Text patches, binary files, empty changes and large-file statistics have distinct presentations.");
                close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(await result, "The modal diff can be dismissed.");
            }
        }
        finally { host.Close(); settings.Language = original; }
    }

    private static async Task CheckConflictLayoutAsync(ShellSettings settings)
    {
        var original = settings.Language;
        var host = new Window { Width = 1100, Height = 720 };
        var dialogs = new GitClientDialogs(new BranchPresenter(host), EditorTestLabels.Git);
        var folder = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "git-conflicts");
        Directory.CreateDirectory(folder);
        try
        {
            host.Show();
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = language;
                var api = DispatchProxy.Create<IServerGit, DockGitClient>();
                var fake = (DockGitClient)(object)api;
                fake.ConflictState = new("rebase", ["src/" + new string('W', 130) + ".cs", "binary.bin"]);
                fake.ReadConflict = path => Task.FromResult(path == "binary.bin"
                    ? new GitConflictFileDto(path, "2", null, null, null, null, false)
                    : new GitConflictFileDto(path, "1", "base", "var a = 1;", "var a = 2;",
                        "<<<<<<< HEAD\nvar a = 1;\n=======\nvar a = 2;\n>>>>>>> topic\n", true));
                var vm = new GitClientViewModel(api, EditorTestLabels.Git) { SelectedRepository = new("repo", "Repo", "/repo") };
                await vm.RefreshCommand.ExecuteAsync(null);
                var shown = dialogs.ShowConflictResolutionDialogAsync(null!, vm);
                Dispatcher.UIThread.RunJobs();
                var root = (UserControl)host.Content!;
                var view = root.GetVisualDescendants().OfType<GitConflictResolutionView>().Single();
                var version = view.FindControl<ComboBox>("Version")!;
                var files = view.FindControl<ComboBox>("Files")!;
                var editor = view.FindControl<TextBox>("ResultBox")!;
                var later = root.FindControl<Button>("Later")!;
                var scroll = view.FindControl<ScrollViewer>("Body")!;
                foreach (var width in new[] { 1100, 320, 1100, 320 })
                {
                    host.Width = width;
                    host.Height = width == 320 ? 430 : 720;
                    Dispatcher.UIThread.RunJobs();
                    Check(version.IsEffectivelyVisible == (width == 320) && editor.IsEffectivelyVisible &&
                          editor.Bounds.Width > 230 && scroll.Extent.Width <= scroll.Viewport.Width + 1 &&
                          later.TranslatePoint(default, root)!.Value.Y + later.Bounds.Height <= root.Bounds.Height + 1,
                          "Conflict comparison adapts to the viewport and retains a reachable close action.");
                    var save = view.FindControl<Button>("Save")!;
                    if (width == 1100)
                        Check(save.TranslatePoint(default, scroll)!.Value.Y + save.Bounds.Height <= scroll.Viewport.Height + 1,
                            "Save fits above the fold in the wide conflict resolver.");
                    using var image = new RenderTargetBitmap(new PixelSize(width, (int)host.Height));
                    image.Render(host);
                    image.Save(Path.Combine(folder, $"{language}-{width}.png"), new PngBitmapEncoderOptions());
                }
                editor.Text = "manual resolution";
                foreach (var index in new[] { 0, 2, 1 })
                {
                    version.SelectedIndex = index;
                    Dispatcher.UIThread.RunJobs();
                    Check(editor.IsEffectivelyVisible == (index == 1) && vm.ConflictResult == "manual resolution",
                          "Changing versions preserves the edited result.");
                }
                files.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
                Check(!editor.IsEffectivelyVisible && !view.FindControl<Button>("Save")!.IsEffectivelyVisible &&
                    vm.ResolveConflictCommand.CanExecute("theirs"), "Binary files offer whole-file decisions only.");
                files.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                vm.ConflictBusy = true;
                later.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!later.IsEffectivelyEnabled && !shown.IsCompleted, "A pending resolution blocks dismissal.");
                vm.ConflictBusy = false;
                later.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await shown;
                Check(vm.ConflictResult == "manual resolution", "Resolve later keeps the draft in the current workspace.");
                host.Content = null;
            }
        }
        finally { host.Close(); settings.Language = original; }
    }

    private static async Task CheckConflictsAsync()
    {
        var api = DispatchProxy.Create<IServerGit, DockGitClient>();
        var fake = (DockGitClient)(object)api;
        var first = new GitProjectItem("one", "First", "/one");
        var second = new GitProjectItem("two", "Second", "/two");
        var vm = new GitClientViewModel(api, EditorTestLabels.Git) { SelectedRepository = first };
        fake.ConflictState = new("merge", ["a", "b"]);
        var pending = new TaskCompletionSource<GitConflictFileDto>();
        fake.ReadConflict = path => pending.Task;
        var refresh = vm.RefreshCommand.ExecuteAsync(null);
        Check(vm.ReadingConflict && fake.ConflictReads == 1, "Selecting the first conflict starts exactly one read.");
        GitConflictFileDto File(string name) => new(name, "revision", "base", "mine", "other",
            "<<<<<<< HEAD\nmine\n=======\nother\n>>>>>>> feature\n", true);
        fake.ReadConflict = path => Task.FromResult(File(path));
        vm.SelectedConflictPath = "b";
        pending.SetResult(File("a"));
        await refresh;
        Check(vm.ConflictDetail?.Path == "b" && vm.HasConflictMarkers && !vm.SaveConflictCommand.CanExecute(null),
            "A late read cannot replace the active conflict or enable staging unresolved markers.");
        vm.ApplyConflictBlockCommand.Execute("both");
        Check(vm.ConflictResult == "mine\nother\n" && vm.SaveConflictCommand.CanExecute(null),
            "Applying both sides removes the marker block and enables staging.");
        vm.ConflictResult = "draft b";
        vm.SelectedConflictPath = "a";
        vm.ConflictResult = "draft a";
        vm.SelectedConflictPath = "b";
        Check(vm.ConflictResult == "draft b", "Switching files restores independent conflict drafts.");
        vm.ShowConfirmAsync = _ => Task.FromResult(true);
        fake.ReadConflict = _ => Task.FromException<GitConflictFileDto>(new IOException("offline"));
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Check(vm.ConflictResult == "draft b" && vm.ConflictError == "offline" && vm.ReloadConflictCommand.CanExecute(null),
            "Failed reload leaves the draft intact and supports retry.");
        fake.ReadConflict = path => Task.FromResult(File(path));
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Check(vm.ConflictError.Length == 0 && vm.HasConflictMarkers, "A successful retry replaces only the confirmed draft.");
        vm.SelectedConflictPath = "a";
        var confirm = new TaskCompletionSource<bool>();
        vm.ShowConfirmAsync = message =>
        {
            Check(message == string.Format(EditorTestLabels.Git("git.conflicts.confirm_delete"), "a"), "Whole-file decisions identify their target.");
            return confirm.Task;
        };
        var decision = vm.ResolveConflictCommand.ExecuteAsync("delete");
        await vm.SaveConflictCommand.ExecuteAsync(null);
        Check(vm.ConflictBusy && fake.Resolutions.Count == 0, "Pending confirmation locks other conflict actions.");
        vm.SelectedRepository = second;
        confirm.SetResult(true);
        await decision;
        Check(vm.ConflictDetail is null && vm.ConflictResult == "" && fake.Resolutions.Count == 0,
            "Changing repository clears the editor and invalidates the pending decision.");
        await vm.RefreshCommand.ExecuteAsync(null);
        Check(vm.HasConflictMarkers, "Same-named conflicts in different repositories do not share edits.");
        vm.ConflictResult = "draft in second repository";
        vm.SelectedRepository = first;
        await vm.RefreshCommand.ExecuteAsync(null);
        Check(vm.ConflictResult == "draft a", "Returning to the original repository restores its own draft.");
        await vm.ContinueConflictCommand.ExecuteAsync(null);
        Check(fake.OperationWrites == 0, "Direct continue cannot bypass unresolved files.");
        await vm.SaveConflictCommand.ExecuteAsync(null);
        Check(fake.Resolutions.Single() is { Path: "a", Revision: "revision", Content: "draft a", Choice: "edited" } &&
            vm.ConflictResult == "draft a", "A failed stage preserves text and submits the original revision.");
        fake.ConflictState = new("merge", []);
        fake.ResolveSuccess = true;
        await vm.SaveConflictCommand.ExecuteAsync(null);
        Check(vm.CanContinueConflict && vm.ConflictDetail is null, "Resolving the last file enables Continue.");
        fake.ConflictState = new(null, []);
        await vm.ContinueConflictCommand.ExecuteAsync(null);
        Check(fake.OperationWrites == 1 && !vm.ShowConflictPage, "A successful continue finishes the active operation.");
        vm.SelectedRepository = second;
        fake.ConflictState = new("merge", ["a"]);
        await vm.RefreshCommand.ExecuteAsync(null);
        Check(vm.ConflictResult == "draft in second repository", "Completing another operation does not clear unrelated drafts.");
    }

    private static async Task CheckBranchTargetsAsync()
    {
        var api = DispatchProxy.Create<IServerGit, DockGitClient>();
        var remote = (DockGitClient)(object)api;
        var repo = new GitProjectItem("one", "First", "/one");
        var other = new GitProjectItem("two", "Second", "/two");
        var vm = new GitClientViewModel(api, EditorTestLabels.Git) { SelectedRepository = repo };
        var branch = new GitBranchDto("feature", "abc");
        vm.Branches.Add(branch);
        vm.Status = await remote.ReadStatus();
        await vm.RenameBranchCommand.ExecuteAsync(branch);
        await vm.SetUpstreamBranchCommand.ExecuteAsync(branch);
        Check(remote.BranchWrites == 0, "Missing editors never imply a new name or an upstream.");
        var rename = new TaskCompletionSource<string?>();
        vm.ShowRenameBranchDialogAsync = _ => rename.Task;
        var renaming = vm.RenameBranchCommand.ExecuteAsync(branch);
        vm.Branches[0] = branch with { Sha = "moved" };
        rename.SetResult("feature/ui");
        await renaming;
        Check(remote.BranchWrites == 0, "Rename cannot follow a changed tip.");
        vm.Branches[0] = branch;
        var tracking = new TaskCompletionSource<GitBranchTrackingRequest?>();
        vm.ShowSetTrackingDialogAsync = _ => tracking.Task;
        var setting = vm.SetUpstreamBranchCommand.ExecuteAsync(branch);
        vm.SelectedRepository = other;
        vm.Branches.Add(branch);
        vm.Status = await remote.ReadStatus();
        tracking.SetResult(new(Remote: "upstream", Branch: "feature"));
        await setting;
        Check(remote.BranchWrites == 0, "Tracking cannot follow a repository switch.");
        vm.SelectedRepository = repo;
        vm.Branches.Add(branch);
        vm.Status = await remote.ReadStatus();
        await vm.DeleteBranchCommand.ExecuteAsync(branch);
        Check(remote.BranchWrites == 0, "Deletion requires a confirmation handler.");
        var confirmation = new TaskCompletionSource<bool>();
        vm.ShowConfirmAsync = _ => confirmation.Task;
        var deleting = vm.DeleteBranchCommand.ExecuteAsync(branch);
        vm.Branches[0] = branch with { Sha = "changed" };
        confirmation.SetResult(true);
        await deleting;
        Check(remote.BranchWrites == 0, "A changed tip cancels the pending branch deletion.");
        vm.Branches[0] = branch;
        confirmation = new();
        deleting = vm.DeleteBranchCommand.ExecuteAsync(branch);
        vm.SelectedRepository = other;
        vm.Branches.Add(branch);
        vm.Status = await remote.ReadStatus();
        confirmation.SetResult(true);
        await deleting;
        Check(remote.BranchWrites == 0, "A matching branch in another repository cannot inherit confirmation.");
        var preparation = new TaskCompletionSource<bool>();
        vm.PrepareEditorOperationAsync = () => preparation.Task;
        var switching = vm.CheckoutCommand.ExecuteAsync(branch);
        vm.SelectedRepository = repo;
        vm.Branches.Add(branch);
        vm.Status = await remote.ReadStatus();
        preparation.SetResult(true);
        await switching;
        Check(remote.BranchWrites == 0, "Checkout rechecks its repository after the draft prompt.");
        var creation = new TaskCompletionSource<GitBranchCreateRequest?>();
        vm.ShowCreateBranchDialogAsync = _ => creation.Task;
        var creating = vm.CreateBranchCommand.ExecuteAsync(null);
        vm.SelectedRepository = other;
        vm.Branches.Add(branch);
        vm.Status = await remote.ReadStatus();
        creation.SetResult(new("new"));
        await creating;
        Check(remote.BranchWrites == 0, "A new branch cannot be created in a replacement repository.");
        creation = new();
        creating = vm.CreateBranchCommand.ExecuteAsync(null);
        vm.Branches[0] = branch with { Sha = "moved" };
        creation.SetResult(new("feature", ResetExisting: true));
        await creating;
        Check(remote.BranchWrites == 0, "An overwrite decision cannot follow a changed branch tip.");
        vm.Branches[0] = branch;
        await vm.DeleteBranchCommand.ExecuteAsync(branch);
        Check(remote.BranchWrites == 1, "An explicitly confirmed local branch deletion submits once.");
        vm.ShowRenameBranchDialogAsync = _ => Task.FromResult<string?>("feature/new");
        await vm.RenameBranchCommand.ExecuteAsync(vm.Branches.First(item => item.IsCurrent));
        Check(remote.BranchWrites == 2, "An explicit new name submits once for the current local branch.");
        vm.ShowSetTrackingDialogAsync = _ => Task.FromResult<GitBranchTrackingRequest?>(new(Remote: "origin", Branch: "main"));
        await vm.SetUpstreamBranchCommand.ExecuteAsync(vm.Branches.First(item => item.IsCurrent));
        Check(remote.BranchWrites == 3, "An explicitly chosen upstream submits once.");
        var source = vm.Branches.Single(item => item.Name == "feature/ui");
        await vm.MergeBranchCommand.ExecuteAsync(source);
        Check(remote.BranchWrites == 3, "A missing merge dialog never implies consent.");
        vm.ShowMergeDialogAsync = item => Task.FromResult<GitMergeRequest?>(new(item.Name));
        var ready = new TaskCompletionSource<bool>();
        vm.PrepareEditorOperationAsync = () => ready.Task;
        var merge = vm.MergeBranchCommand.ExecuteAsync(source);
        var destination = vm.Branches.Single(item => item.IsCurrent);
        vm.Branches[vm.Branches.IndexOf(destination)] = destination with { Sha = "advanced" };
        ready.SetResult(true);
        await merge;
        Check(remote.BranchWrites == 3, "A merge stops if the destination changes during editor preparation.");
        await vm.MergeBranchCommand.ExecuteAsync(source);
        Check(remote.BranchWrites == 4, "A newly confirmed merge submits exactly once.");
        var mergeSources = new List<string>();
        vm.ShowMergeDialogAsync = item =>
        {
            mergeSources.Add(item.Name);
            return Task.FromResult<GitMergeRequest?>(new(item.Name));
        };
        foreach (var reference in new[] { "main", "feature/ui", "v1.0", DockGitClient.C })
        {
            vm.ShowWorkspaceInputAsync = (_, _) => Task.FromResult<string[]?>([reference]);
            await vm.MergeIntoHeadCommand.ExecuteAsync(null);
        }
        Check(mergeSources.SequenceEqual(new[] { "feature/ui", "refs/tags/v1.0", DockGitClient.C }) &&
            remote.BranchWrites == 7, "Workspace merge confirms branch, tag and commit but skips the current branch.");
        var revisionRead = new TaskCompletionSource<GitCommitDetailDto>();
        remote.DetailRead = _ => revisionRead.Task;
        var resolving = vm.MergeIntoHeadCommand.ExecuteAsync(null);
        var current = vm.Branches.Single(item => item.IsCurrent);
        vm.Branches[vm.Branches.IndexOf(current)] = current with { Sha = "advanced" };
        revisionRead.SetResult(new(DockGitClient.C, "Author", "date", "subject", [], []));
        await resolving;
        remote.DetailRead = null;
        Check(mergeSources.Count == 3 && remote.BranchWrites == 7,
            "A changed destination discards a late revision lookup before confirmation.");
        vm.Branches[vm.Branches.IndexOf(vm.Branches.Single(item => item.IsCurrent))] = current;
        var latest = DockGitClient.Commits[0];
        var older = DockGitClient.Commits[1];
        vm.Commits.Clear();
        vm.Commits.Add(older);
        var prompts = new List<string>();
        vm.ShowConfirmAsync = message => { prompts.Add(message); return Task.FromResult(true); };
        await vm.UndoCommitCommand.ExecuteAsync(older);
        Check(prompts.Count == 0 && remote.Resets.Count == 0, "Filtered log order never authorizes an undo of another commit.");
        vm.ShowConfirmAsync = null;
        await vm.ResetToCommitCommand.ExecuteAsync(older);
        await vm.CheckoutCommitCommand.ExecuteAsync(older);
        await vm.UndoCommitCommand.ExecuteAsync(latest);
        Check(remote.Resets.Count == 0 && remote.BranchWrites == 7, "History changes require an explicit confirmation handler.");
        var waiting = new TaskCompletionSource<bool>();
        vm.ShowConfirmAsync = _ => waiting.Task;
        var resetting = vm.ResetToCommitCommand.ExecuteAsync(older);
        vm.Branches[vm.Branches.IndexOf(current)] = current with { Sha = "advanced" };
        waiting.SetResult(true);
        await resetting;
        Check(remote.Resets.Count == 0, "Reset rechecks the branch tip after confirmation.");
        vm.Branches[vm.Branches.IndexOf(vm.Branches.Single(item => item.IsCurrent))] = current;
        vm.ShowConfirmAsync = message => { prompts.Add(message); return Task.FromResult(true); };
        await vm.UndoCommitCommand.ExecuteAsync(latest);
        Check(remote.Resets.Single() == new GitResetRequest("HEAD^", "soft", latest.Sha, "main") &&
            prompts.Single().Contains("main"), "Undo confirms the actual branch and submits the observed HEAD.");
        await vm.ResetToCommitCommand.ExecuteAsync(older);
        Check(remote.Resets.Last() == new GitResetRequest(older.Sha, "mixed", latest.Sha, "main"),
            "Mixed reset identifies the selected commit and the confirmed starting point.");
        vm.ShowResetDialogAsync = () => Task.FromResult<(string, bool)?>(("HEAD~2", true));
        vm.ShowConfirmAsync = _ => Task.FromResult(false);
        await vm.ResetHeadCommand.ExecuteAsync(null);
        Check(remote.Resets.Count == 2, "Continuing from reset options still requires final confirmation.");
        vm.ShowConfirmAsync = _ => Task.FromResult(true);
        await vm.ResetHeadCommand.ExecuteAsync(null);
        Check(remote.Resets.Count == 3 && remote.Resets.Last() == new GitResetRequest("HEAD~2", "soft", latest.Sha, "main"),
            "The workspace preserves the chosen reset mode through confirmation.");
        vm.ShowPullDialogAsync = _ => Task.FromResult<GitPullRequest?>(new(null, "rebase"));
        vm.PrepareEditorOperationAsync = () => Task.FromResult(false);
        await vm.PullBranchCommand.ExecuteAsync(vm.Branches.Single(item => item.Name == "feature/ui"));
        Check(remote.Pulls.Single() is { Branch: "feature/ui", Strategy: "ff-only" },
            "Updating an inactive branch does not interrupt an unrelated editor draft.");
        vm.PrepareEditorOperationAsync = () => Task.FromResult(true);
        await vm.PullBranchCommand.ExecuteAsync(vm.Branches.Single(item => item.IsRemote));
        Check(remote.Pulls.Count == 2 && remote.Pulls.Last() is { Remote: "origin", Refspec: "main", Strategy: "rebase" },
            "Pull from a remote branch retains the chosen source and strategy.");
        var prompt = new TaskCompletionSource<GitPullRequest?>();
        vm.ShowPullDialogAsync = _ => prompt.Task;
        var pulling = vm.PullCommand.ExecuteAsync(null);
        Check(!pulling.IsCompleted && ReferenceEquals(vm.SelectedRepository, other), "Pull waits for a strategy in the second repository.");
        vm.SelectedRepository = repo;
        prompt.SetResult(new(null));
        await pulling;
        Check(remote.Pulls.Count == 2, "A repository switch cancels a pending pull.");
    }

    public static async Task RunAsync(ShellSettings settings)
    {
        var api = DispatchProxy.Create<IServerGit, DockGitClient>();
        var remote = (DockGitClient)(object)api;
        await CheckConflictsAsync();
        await CheckConflictLayoutAsync(settings);
        await CheckDiffLayoutAsync(settings);
        await CheckCommitToolAsync(settings);
        await CheckPushPreviewAsync(settings);
        await CheckPushTargetAsync(settings);
        await CheckRemotesAsync(settings);
        await CheckPickerAsync(settings);
        await CheckHistoryAsync(settings);
        await CheckBranchDialogsAsync(settings);
        await CheckBranchTargetsAsync();
        var files = DispatchProxy.Create<IExplorerClient, ProjectFiles>();
        ((ProjectFiles)(object)files).Directories.Add("/dock");
        var vm = new GitClientViewModel(api, EditorTestLabels.Git) { IsStarting = false, HasLoadedRepositories = true };
        using var project = new ProjectEditorViewModel(vm, api, ExplorerEditorWorkspaceFiles.Wrap(files), true, pathExistsAsync: async (path, token) => await files.GetInfoAsync(path, token) is not null);
        var view = GitClientWorkspace.Create(vm, project);
        var host = new Window { Width = 1475, Height = 670, Content = view };
        host.Show(); Dispatcher.UIThread.RunJobs();
        var commitStateChanges = 0;
        var pushCommitStateChanges = 0;
        vm.CommitCommand.CanExecuteChanged += (_, _) => commitStateChanges++;
        vm.CommitAndPushCommand.CanExecuteChanged += (_, _) => pushCommitStateChanges++;
        Check(!vm.CommitCommand.CanExecute(null) && !vm.CommitAndPushCommand.CanExecute(null), "Commit requires an open repository.");
        var repo = new GitProjectItem("dock", "Workspace", "/dock");
        vm.Repositories.Add(repo); await vm.OpenProjectCommand.ExecuteAsync(repo);
        Check(!vm.CommitCommand.CanExecute(null) && !vm.CommitAndPushCommand.CanExecute(null),
            "An empty repository cannot submit a commit.");
        remote.ReadStatus = () => Task.FromResult(new GitStatusDto(new string('a', 64), "main", [], [new("work.cs", ContentRevision: new string('b', 64))], [], [], "v") { WorkspaceRevision = new string('c', 64) });
        await vm.RefreshChangesCommand.ExecuteAsync(null);
        vm.SelectAllChangesCommand.Execute(null);
        vm.CommitMessage = "Ready";
        Check(vm.CommitCommand.CanExecute(null) && vm.CommitAndPushCommand.CanExecute(null),
            "Both actions become available for a valid selection and message.");
        vm.IsBusy = true;
        Check(!vm.CommitCommand.CanExecute(null) && !vm.CommitAndPushCommand.CanExecute(null),
            "Both commit commands disable during repository operations.");
        vm.IsBusy = false;
        Check(vm.CommitCommand.CanExecute(null) && vm.CommitAndPushCommand.CanExecute(null),
            "Both commit commands recover after a repository operation finishes.");
        Check(commitStateChanges >= 3 && pushCommitStateChanges >= 3,
            "Repository and busy changes notify the bound commit buttons to re-evaluate availability.");
        view.ToggleGitTool(); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var primary = view.SelectedGitTab!;
        Check(primary.View is GitLogView && primary.Session == vm, "The primary log remains a real log view.");
        var optionsMenu = (MenuFlyout)view.FindControl<Button>("GitDockOptionsButton")!.Flyout!;
        optionsMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "overview")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(view.SelectedGitTab?.View is GitOverviewView, "Management tabs use their distinct view instead of reusing the log content.");
        var branches = new GitBranchesView(vm);
        var branchGrid = branches.FindControl<DataGrid>("BranchGrid")!;
        var branchHost = new Window { Content = branches, Width = 320, Height = 300 };
        branchHost.Show();
        Dispatcher.UIThread.RunJobs();
        Check(Equals(branchGrid.Columns[0].Header, EditorTestLabels.Git("git.branches.col_name")),
            "The application-owned branch page localizes its grid headers.");
        var checkoutButton = branches.FindControl<Button>("Checkout")!;
        var renameButton = branches.FindControl<Button>("Rename")!;
        var trackingButton = branches.FindControl<Button>("Tracking")!;
        var deleteButton = branches.FindControl<Button>("Delete")!;
        branchGrid.SelectedItem = vm.Branches.Single(branch => branch.IsCurrent);
        Dispatcher.UIThread.RunJobs();
        Check(renameButton.IsEffectivelyEnabled && trackingButton.IsEffectivelyEnabled, "Current branch allows rename and upstream settings.");
        Check(!checkoutButton.IsEffectivelyEnabled && !deleteButton.IsEffectivelyEnabled, "A current branch cannot be checked out or deleted.");
        branchGrid.SelectedItem = vm.Branches.Single(branch => branch.IsRemote);
        Dispatcher.UIThread.RunJobs();
        Check(!renameButton.IsEffectivelyEnabled && !trackingButton.IsEffectivelyEnabled, "Remote branches disable local edits.");
        Check(checkoutButton.IsEffectivelyEnabled && !deleteButton.IsEffectivelyEnabled, "Remote branches allow checkout but not local deletion.");
        branchGrid.SelectedItem = vm.Branches.Single(branch => branch.Name == "feature/ui");
        Dispatcher.UIThread.RunJobs();
        Check(checkoutButton.IsEffectivelyEnabled && deleteButton.IsEffectivelyEnabled, "Local non-current branches enable both actions.");
        await vm.RefreshCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Check(branchGrid.SelectedItem is GitBranchDto { Name: "feature/ui" } && vm.SelectedBranch?.Name == "feature/ui",
            "Refreshing a bound grid preserves the selected branch.");
        foreach (var button in branches.GetVisualDescendants().OfType<Button>().Where(button => button.Command is not null))
            Check(button.TranslatePoint(default, branches) is { } point && point.X >= 0 &&
                  point.X + button.Bounds.Width <= branches.Bounds.Width + 1, "Branch commands wrap inside a narrow host.");
        var branchLanguage = settings.Language;
        var originalHeader = branchGrid.Columns[0].Header;
        try
        {
            settings.Language = Equals(originalHeader, "名前") ? "en-US" : "ja-JP";
            Dispatcher.UIThread.RunJobs();
            project.RefreshLocalization();
            Dispatcher.UIThread.RunJobs();
            Check(!Equals(branchGrid.Columns[0].Header, originalHeader)
                && Equals(branchGrid.Columns[0].Header, EditorTestLabels.Git("git.branches.col_name")),
                "An open branch page refreshes its grid headers when the host language changes.");
        }
        finally
        {
            settings.Language = branchLanguage;
            Dispatcher.UIThread.RunJobs();
            project.RefreshLocalization();
            branchHost.Close();
        }
        var remoteVm = new GitClientViewModel(api, EditorTestLabels.Git);
        remoteVm.Remotes.Add(new("origin", "https://example.invalid/repo.git"));
        var remotePage = new GitRemotesView(remoteVm);
        var remoteHost = new Window { Width = 1000, Height = 400, Content = remotePage };
        remoteHost.Show();
        Dispatcher.UIThread.RunJobs();
        remoteHost.UpdateLayout();
        Check(remotePage.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == EditorTestLabels.Git("git.remotes.edit")),
            "The remote row template resolves action labels from the application view model.");
        remoteHost.Close();
        vm.NavigateToCommand.Execute(GitClientPage.Log);
        Check(view.SelectedGitTab == primary, "Existing page navigation selects the corresponding tab in the new dock.");
        var second = await view.NewLogTabAsync();
        second.Session!.SelectedLogBranch = second.Session.LogBranchOptions.Single(option => option.Value == "feature/ui");
        await second.Session.ApplyLogFiltersCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check((((GitLogView)second.View).FindControl<TreeView>("BranchTree")!.SelectedItem as BranchTreeNode)?.Branch?.Name == "feature/ui", "The branch tree highlights the independent tab's selected branch filter.");
        Check(second.Session.Commits.Select(commit => commit.Sha).SequenceEqual(new[] { DockGitClient.B, DockGitClient.D }) && vm.Commits.Count == DockGitClient.Commits.Length,
            "Two log tabs contain different real query results without sharing collections or filters.");
        var secondView = (GitLogView)second.View;
        var branchTree = secondView.FindControl<TreeView>("BranchTree")!;
        var previousRename = second.Session.ShowRenameBranchDialogAsync;
        var renameTargets = new List<string>();
        second.Session.ShowRenameBranchDialogAsync = branch =>
        {
            renameTargets.Add(branch.Name);
            return Task.FromResult<string?>(null);
        };
        void TreeKey(TreeView tree, Key key, KeyModifiers modifiers)
        {
            tree.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });
            Dispatcher.UIThread.RunJobs();
        }
        TreeKey(branchTree, Key.F2, KeyModifiers.Control);
        TreeKey(branchTree, Key.F2, KeyModifiers.None);
        Check(renameTargets.SequenceEqual(new[] { "feature/ui" }), "F2 targets the active log's local branch once.");
        var branchPopup = new GitHeaderBranchPopup();
        var dismissals = 0;
        branchPopup.Configure(second.Session, () => dismissals++, _ => { }, () => { });
        var headerTree = branchPopup.FindControl<TreeView>("HeaderBranchList")!;
        foreach (var branch in second.Session.Branches)
        {
            var node = new GitHeaderBranchNode(branch.Name, branch);
            branchPopup.Nodes.Add(node);
            headerTree.SelectedItem = node;
            TreeKey(headerTree, Key.F2, KeyModifiers.None);
        }
        Check(dismissals == 2 && renameTargets.Skip(1).SequenceEqual(new[] { "main", "feature/ui" }),
            "The header opens Rename for local branches only, including the current branch.");
        second.Session.ShowRenameBranchDialogAsync = previousRename;
        secondView.FindControl<CheckBox>("AuthorsOption")!.IsChecked = false;
        var copied = await view.NewLogTabAsync(duplicate: true);
        Dispatcher.UIThread.RunJobs();
        Check(copied.Session != second.Session && copied.Session!.SelectedLogBranch?.Value == "feature/ui" && !((GitLogView)copied.View).ShowAuthors,
            "Duplicating a log copies filters and presentation into a separate session.");
        view.SelectGitTab(primary); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var log = (GitLogView)primary.View;
        Check(log.FindControl<ListBox>("CommitList")!.ContainerFromItem(log.LogRows.First())!.Bounds.Height == 26, "Commit rows are exactly 26 DIP so graph edges connect without gaps.");
        Check(view.FindControl<Button>("ProjectSwitcher")!.Bounds.Width > 70 && view.FindControl<Button>("BranchBadge")!.Bounds.Width > 60,
            "Project and branch header buttons size to their labels instead of inheriting icon-button width.");
        Check(log.LogRows.Count == DockGitClient.Commits.Length && log.LogRows[0].Graph.Edges.Count(edge => !edge.Incoming && !edge.Through && !edge.Cut) == 2
            && log.LogRows.Any(row => row.Graph.Lane > 0), "Graph rows use actual merge parents and distinct branch lanes.");
        Check(log.LogRows.First().References.Any(reference => reference.Name == "main") && log.LogRows.Any(row => row.References.Any(reference => reference.Name == "v1.0")),
            "Branch and tag labels attach to matching commit SHAs.");
        var revisions = log.FindControl<ListBox>("CommitList")!;
        revisions.SelectedItem = log.LogRows.First();
        var selectedRevision = (ListBoxItem)revisions.ContainerFromIndex(0)!;
        selectedRevision.Focus();
        var copyKeys = RawInputModifiers.Control | RawInputModifiers.Shift | RawInputModifiers.Alt;
        host.KeyPress(Key.C, copyKeys, PhysicalKey.C, null);
        host.KeyRelease(Key.C, copyKeys, PhysicalKey.C, null);
        Dispatcher.UIThread.RunJobs();
        Check(await host.Clipboard!.TryGetTextAsync() == log.LogRows[0].Commit.Sha,
            "The advertised shortcut copies the selected full revision from the log window.");
        foreach (var index in new[] { 1, 0 })
        {
            var container = (ListBoxItem)revisions.ContainerFromIndex(1)!;
            var menu = container.ContextMenu!;
            menu.Open(container);
            Dispatcher.UIThread.RunJobs();
            var item = menu.Items.OfType<MenuItem>().ElementAt(index);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            Dispatcher.UIThread.RunJobs();
            var commit = log.LogRows[1].Commit;
            Check(await host.Clipboard.TryGetTextAsync() == (index == 1 ? commit.ShortSha : commit.Sha),
                "The context command copies the targeted row's " + (index == 1 ? "short" : "full") + " revision.");
        }
        log.FindControl<ListBox>("CommitList")!.SelectedItem = log.LogRows.First();
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(!log.FindControl<Button>("CherryPickButton")!.IsEnabled, "Cherry-pick toolbar is disabled for a commit already reachable from HEAD.");
        Check(vm.SelectedCommit?.Sha == DockGitClient.A && log.CommitFileTreeRoots.Sum(node => node.FileCount) == 4,
            "Selecting a commit loads its own hierarchical changed files and details.");
        var fileNode = Leaves(log.CommitFileTreeRoots).First();
        log.FindControl<TreeView>("ChangedFileTree")!.SelectedItem = fileNode;
        Check(!vm.IsInlineDiffOpen && project.Editor.OpenDocuments.Count == 0, "A single file click selects it without opening an editor or diff.");
        var changedFiles = log.FindControl<TreeView>("ChangedFileTree")!;
        TreeKey(changedFiles, Key.D, KeyModifiers.Control | KeyModifiers.Shift);
        Check(!vm.IsInlineDiffOpen, "Modified diff shortcuts leave the file selection alone.");
        TreeKey(changedFiles, Key.D, KeyModifiers.Control);
        var comparison = project.Editor.ActiveDocument;
        Check(comparison?.ComparisonKey == $"{vm.SelectedRepository!.Id}:{DockGitClient.A}:{fileNode.File!.Path}" &&
              !vm.IsInlineDiffOpen, "Ctrl+D opens the selected commit and file in an editor comparison.");
        await project.Editor.CloseDocumentCommand.ExecuteAsync(comparison);
        var openComparison = vm.OpenEditorDiffAsync;
        vm.OpenEditorDiffAsync = null;
        TreeKey(changedFiles, Key.D, KeyModifiers.Control);
        Check(vm.IsInlineDiffOpen && vm.FileDiff?.Path == fileNode.File!.Path, "Ctrl+D uses inline diff without an editor.");
        vm.OpenEditorDiffAsync = openComparison;
        vm.CloseInlineDiffCommand.Execute(null);
        var preview = log.FindControl<Avalonia.Controls.Primitives.ToggleButton>("DiffPreviewToggle")!;
        preview.IsChecked = true; preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(vm.IsInlineDiffOpen && vm.FileDiff?.Path == fileNode.File!.Path, "The diff preview toggle opens the selected file's actual patch.");
        vm.CloseInlineDiffCommand.Execute(null); preview.IsChecked = false;
        view.SelectGitTab(second); view.SelectGitTab(primary); Dispatcher.UIThread.RunJobs();
        Check(log.FindControl<TreeView>("ChangedFileTree")!.SelectedItem is CommitFileTreeNode keptFile && keptFile.File?.Path == fileNode.File!.Path,
            "Switching away and back retains the selected changed file.");
        Check(vm.SelectedCommit?.Sha == DockGitClient.A && second.Session.SelectedLogBranch?.Value == "feature/ui" && log.ShowAuthors,
            "Switching tabs preserves commit selection, filters and presentation independently.");
        var history = await view.NewLogTabAsync(path: "Client/Views/Workspace.axaml");
        Check(history.Kind == "history" && history.Session!.LogPathFilter == "Client/Views/Workspace.axaml" && history.Session.Commits.Count == 2,
            "A history tab queries its own path and has different content from log and console tabs.");
        remote.PendingCheckout = new();
        var checkout = second.Session.CheckoutBranchCommand.ExecuteAsync(second.Session.Branches.Single(branch => branch.Name == "feature/ui"));
        Check(vm.IsBusy && project.Editor.IsReadOnly && copied.Session!.IsBusy, "A mutation in a secondary log locks the shared repository and editor.");
        view.CloseGitTab(second); Check(view.GitTabs.Contains(second), "A running Git operation cannot be abandoned by closing its log.");
        remote.PendingCheckout.SetResult(new(true)); await checkout; remote.PendingCheckout = null;
        Dispatcher.UIThread.RunJobs();
        Check(!vm.IsBusy && !second.Session.IsBusy, "Completing a secondary log operation releases the shared busy state.");
        view.SelectGitTab(copied);
        remote.PendingLog = new(); copied.Session!.CommitSearchText = "slow";
        var delayed = copied.Session.ApplyLogFiltersCommand.ExecuteAsync(null);
        view.CloseGitTab(copied); var selectedAfterClose = view.SelectedGitTab;
        remote.PendingLog.SetResult([DockGitClient.Commits[0]]); await delayed; remote.PendingLog = null;
        Check(!view.GitTabs.Contains(copied) && view.SelectedGitTab == selectedAfterClose, "A late response cannot reopen a closed log or switch the active tab.");
        remote.ConsoleEntries.Add(new(1, DateTimeOffset.UtcNow, "git checkout feature/ui", "Switched to branch 'feature/ui'\n", "", 0));
        await view.RefreshGitConsoleAsync();
        var console = view.GitTabs.Single(tab => tab.Kind == "console");
        Check(console.View is GitConsoleView output && output.Text.Contains("git checkout feature/ui") && view.SelectedGitTab == selectedAfterClose,
            "Real transcript records create a separate console without stealing the selected log.");
        view.SelectGitTab(console); Dispatcher.UIThread.RunJobs();
        var clear = console.View.GetVisualDescendants().OfType<Button>().Single(button => Equals(ToolTip.GetTip(button), EditorTestLabels.Git("git.dock.clear_console")));
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await view.RefreshGitConsoleAsync();
        Check(((GitConsoleView)console.View).Text.Length == 0, "Clearing the console does not replay already consumed records.");
        remote.PendingConsole = new(); var pendingConsole = view.RefreshGitConsoleAsync(); view.CloseGitTab(console);
        remote.PendingConsole.SetResult([new(2, DateTimeOffset.UtcNow, "git fetch origin", "Fetched\n", "", 0)]); await pendingConsole; remote.PendingConsole = null;
        Check(view.GitTabs.All(tab => tab.Kind != "console"), "Closing the console discards an in-flight transcript without reopening it.");
        view.SelectGitTab(primary); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var max = view.FindControl<Button>("MaximizeGitButton")!;
        max.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(!view.FindControl<Grid>("MainWorkspace")!.IsVisible && view.FindControl<Border>("GitToolHost")!.Bounds.Height > 600,
            "The Git dock maximizes to the available workspace height.");
        view.ToggleGitTool(); view.ToggleGitTool(); Dispatcher.UIThread.RunJobs();
        Check(view.SelectedGitTab == primary && vm.SelectedCommit?.Sha == DockGitClient.A, "Hiding and restoring the dock preserves tabs and selection.");
        var outputDir = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "git-dock"); Directory.CreateDirectory(outputDir);
        var oldLanguage = settings.Language; var oldAppearance = settings.Appearance;
        try
        {
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" }) foreach (var dark in new[] { false, true })
            {
                settings.Language = language; settings.Appearance = settings.Appearance with { Mode = dark ? ThemeKind.Dark : ThemeKind.Light };
                project.RefreshLocalization();
                remote.ConsoleEntries.Add(new(remote.ConsoleEntries.Count + 10, DateTimeOffset.UtcNow, "git fetch origin", "From /server/remote\nAlready up to date.\n", "", 0));
                await view.RefreshGitConsoleAsync();
                view.SelectGitTab(primary); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                using var bitmap = new RenderTargetBitmap(new PixelSize(1475, 670)); bitmap.Render(host);
                bitmap.Save(Path.Combine(outputDir, $"git-log-{language}-{(dark ? "dark" : "light")}.png"), new PngBitmapEncoderOptions());
                var dock = view.FindControl<Border>("GitToolHost")!;
                using var dockBitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(dock.Bounds.Width), (int)Math.Ceiling(dock.Bounds.Height)));
                dockBitmap.Render(dock);
                dockBitmap.Save(Path.Combine(outputDir, $"git-toolwindow-{language}-{(dark ? "dark" : "light")}.png"), new PngBitmapEncoderOptions());
                var consoleTab = view.GitTabs.Single(tab => tab.Kind == "console"); view.SelectGitTab(consoleTab); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                using var consoleBitmap = new RenderTargetBitmap(new PixelSize(1475, 670)); consoleBitmap.Render(host);
                consoleBitmap.Save(Path.Combine(outputDir, $"git-console-{language}-{(dark ? "dark" : "light")}.png"), new PngBitmapEncoderOptions());
            }
        }
        finally { settings.Language = oldLanguage; settings.Appearance = oldAppearance; project.RefreshLocalization(); }
        view.SelectGitTab(primary); max.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(view.FindControl<Grid>("MainWorkspace")!.IsVisible, "Restoring Git dock size returns to the editor.");
        host.Width = 1475; Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); await Task.Delay(120);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var filterGroups = new[]
        {
            log.FindControl<Control>("SearchFilterGroup")!, log.FindControl<Control>("BranchFilterGroup")!,
            log.FindControl<Control>("AuthorFilterGroup")!, log.FindControl<Control>("DateFilterGroup")!,
            log.FindControl<Control>("PathFilterGroup")!
        };
        var filterStrip = log.FindControl<StackPanel>("FilterStrip")!;
        var filterStripHost = log.FindControl<Grid>("FilterStripHost")!;
        var overflowPanel = log.FindControl<StackPanel>("FilterOverflowPanel")!;
        var overflowButton = log.FindControl<Button>("FilterOverflowButton")!;
        var overflowDot = log.FindControl<Border>("FilterOverflowDot")!;
        Check(!overflowButton.IsVisible && filterStrip.Children.Count == filterGroups.Length,
            "A wide log toolbar keeps every filter inline and hides the overflow entry.");
        foreach (var width in new[] { 1385, 860, 640, 320 })
        {
            host.Width = width; Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); await Task.Delay(60); Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            using var frame = host.CaptureRenderedFrame();
            using (var narrow = new RenderTargetBitmap(new PixelSize(width, 670))) { narrow.Render(host); narrow.Save(Path.Combine(outputDir, $"narrow-{width}.png")); }
            var inline = filterStrip.Children.OfType<Control>().ToArray();
            var folded = overflowPanel.Children.OfType<Control>().ToArray();
            Check(inline.Length + folded.Length == filterGroups.Length
                && filterGroups.All(group => inline.Contains(group) != folded.Contains(group)),
                $"At {width} DIP every filter is either inline or in the overflow flyout, never both.");
            Check(overflowButton.IsVisible == (folded.Length > 0) && ReferenceEquals(overflowPanel.DataContext, vm),
                $"At {width} DIP the overflow entry only appears with folded filters and keeps the active session.");
            Check(inline.Length == 0 || inline.Sum(group => group.Bounds.Width) + filterStrip.Spacing * (inline.Length - 1) <= filterStripHost.Bounds.Width + 1,
                $"At {width} DIP the inline filters fit the strip without horizontal clipping.");
            if (width == 320)
            {
                var backdrop = view.FindControl<Border>("SidebarBackdrop")!;
                var sidebar = view.FindControl<Border>("SidebarHost")!;
                project.Editor.IsSidebarVisible = true;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(backdrop.IsEffectivelyVisible && sidebar.IsEffectivelyVisible, "Narrow project tree overlays the editor.");
                var outside = backdrop.TranslatePoint(new Point(backdrop.Bounds.Width - 8, 30), host)!.Value;
                host.MouseDown(outside, MouseButton.Left);
                host.MouseUp(outside, MouseButton.Left);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(!sidebar.IsVisible && view.EditorView.IsEffectivelyVisible && view.EditorView.IsEffectivelyEnabled && project.IsGitVisible,
                    "Clicking outside the sidebar restores the editor without closing Git.");
                max.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                view.ToggleCommitTool();
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(sidebar.IsEffectivelyVisible && project.IsCommitVisible, "Commit tool restores a maximized workspace.");
                view.FindControl<Button>("CommitToolButton")!.Focus();
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(!sidebar.IsVisible && !project.IsCommitVisible && project.IsGitVisible, "Escape dismisses just the compact sidebar.");
                view.ToggleProjectTool();
                project.Editor.NewDocumentCommand.Execute(null);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(!sidebar.IsVisible && view.EditorView.IsEffectivelyVisible && view.EditorView.IsEffectivelyEnabled, "Opening a document reveals the narrow editor.");
                var pages = log.FindControl<ComboBox>("CompactPage")!;
                var activeCommit = vm.SelectedCommit;
                var activeFile = vm.SelectedCommitFile;
                Check(pages.IsEffectivelyVisible && pages.SelectedIndex == 0 &&
                      log.FindControl<ListBox>("CommitList")!.Bounds.Width >= 250, "Narrow logs give commits the full workspace width.");
                Check(inline.Length == 1 && inline[0] == filterGroups[0] && inline[0].Bounds.Width >= 120 &&
                      folded.Length == filterGroups.Length - 1, "Single-pane history keeps search accessible and folds secondary filters.");
                pages.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
                Check(log.FindControl<TreeView>("BranchTree")!.IsEffectivelyVisible, "Compact navigation exposes the branch tree.");
                log.SetBranchesVisible(false);
                Check(pages.SelectedIndex == 0, "The branch back action returns to the log.");
                pages.SelectedIndex = 2;
                Dispatcher.UIThread.RunJobs();
                Check(log.FindControl<TreeView>("ChangedFileTree")!.IsEffectivelyVisible &&
                      vm.SelectedCommit == activeCommit && vm.SelectedCommitFile == activeFile,
                      "Switching compact panes preserves commit and file selection.");
                await vm.PreviewLogFileDiffAsync(vm.CommitChangedFiles.First());
                Dispatcher.UIThread.RunJobs();
                Check(pages.SelectedIndex == 3 && log.FindControl<Border>("InlinePane")!.Bounds.Width >= 250,
                    "Opening a compact diff uses the full workspace width.");
                vm.CloseInlineDiffCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                Check(pages.SelectedIndex == 2 && vm.SelectedCommit == activeCommit, "Closing a compact diff returns to its files.");
                pages.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
            }
            if (width == 860)
            {
                overflowButton.Flyout!.ShowAt(overflowButton); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var pathButton = log.FindControl<Button>("PathFilterGroup")!;
                var pathFlyout = (Flyout)pathButton.Flyout!;
                Check(folded.Contains(pathButton), "The path filter is folded at a width where it cannot sit beside search.");
                pathFlyout.ShowAt(pathButton); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(pathFlyout.IsOpen && ((Flyout)overflowButton.Flyout).IsOpen,
                    "The path filter stays usable when it is opened from inside the overflow flyout.");
                pathFlyout.Hide(); overflowButton.Flyout.Hide(); Dispatcher.UIThread.RunJobs();
            }
            if (width == 640)
            {
                var originalDate = vm.SelectedLogDate;
                vm.SelectedLogDate = vm.LogDateOptions.Single(option => option.Value == "month");
                Dispatcher.UIThread.RunJobs();
                Check(folded.Contains(log.FindControl<Control>("DateFilterGroup")) && overflowDot.IsVisible,
                    "An active filter hidden by the collapse marks the overflow entry.");
                overflowButton.Flyout!.ShowAt(overflowButton); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(overflowPanel.Children.OfType<Control>().All(group => group.Bounds.Width > 0 && group.Bounds.Height > 0),
                    "Folded filters keep their real, usable controls inside the flyout.");
                var popupRoot = TopLevel.GetTopLevel(overflowPanel)!;
                popupRoot.UpdateLayout();
                using (var popup = new RenderTargetBitmap(new PixelSize(
                    (int)Math.Ceiling(popupRoot.Bounds.Width), (int)Math.Ceiling(popupRoot.Bounds.Height))))
                {
                    popup.Render(popupRoot);
                    popup.Save(Path.Combine(outputDir, $"filter-overflow-{width}.png"), new PngBitmapEncoderOptions());
                }
                overflowButton.Flyout.Hide();
                var appearance = settings.Appearance;
                settings.Appearance = appearance with { Mode = ThemeKind.Dark };
                project.RefreshLocalization(); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                overflowButton.Flyout.ShowAt(overflowButton); Dispatcher.UIThread.RunJobs();
                var darkPopup = TopLevel.GetTopLevel(overflowPanel)!; darkPopup.UpdateLayout();
                using (var popup = new RenderTargetBitmap(new PixelSize(
                    (int)Math.Ceiling(darkPopup.Bounds.Width), (int)Math.Ceiling(darkPopup.Bounds.Height))))
                {
                    popup.Render(darkPopup);
                    popup.Save(Path.Combine(outputDir, $"filter-overflow-{width}-dark.png"), new PngBitmapEncoderOptions());
                }
                overflowButton.Flyout.Hide();
                settings.Appearance = appearance; project.RefreshLocalization(); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                vm.SelectedLogDate = originalDate; Dispatcher.UIThread.RunJobs();
            }
            foreach (var button in new[] { view.FindControl<Button>("NewGitLogButton")!, view.FindControl<Button>("MaximizeGitButton")!, view.FindControl<Button>("HideGitButton")! })
            {
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host)!.Value;
                Check(point.X >= 0 && point.X < width && host.InputHitTest(point) is Visual hit && (hit == button || hit.GetVisualAncestors().Contains(button)),
                    $"Git dock controls remain reachable at {width} DIP.");
            }
        }
        host.Width = 1475; Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); await Task.Delay(120);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Check(!overflowButton.IsVisible && filterStrip.Children.Count == filterGroups.Length,
            "Widening the log toolbar restores every folded filter instead of latching the overflow entry.");
        view.CloseGitTab(second);
        Check(!view.GitTabs.Contains(second), "An idle secondary log can be closed independently.");
        max.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        project.Editor.NewDocumentCommand.Execute(null); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(view.FindControl<Grid>("MainWorkspace")!.IsVisible, "Opening an editor document restores it from a maximized Git dock.");
        host.Close(); Console.WriteLine("Git dock multi-tab behavior and populated previews passed.");
    }
    private static IEnumerable<CommitFileTreeNode> Leaves(IEnumerable<CommitFileTreeNode> nodes)
        => nodes.SelectMany(node => node.IsFile ? new[] { node } : Leaves(node.Children));
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS GIT DOCK: " + message); }
}

public class DockGitClient : DispatchProxy
{
    public const string A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", B = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", C = "cccccccccccccccccccccccccccccccccccccccc", D = "dddddddddddddddddddddddddddddddddddddddd";
    private static readonly GitCommitDto[] InitialCommits = [new(A, "aaaaaaa", "nanaminato", "dev@example.invalid", "2026-10-24T12:13:00+09:00", "Merge feature/ui into main", "Merge the independent Git log tabs.\nPreserve each tab's filters and selection."), new(B, "bbbbbbb", "nanaminato", "dev@example.invalid", "2026-10-24T11:35:00+09:00", "Add independent log, history and console tabs"), new(C, "ccccccc", "nanami", "dev@example.invalid", "2026-10-24T11:27:00+09:00", "Refine the file tree and commit details"), new(D, "ddddddd", "nanami", "dev@example.invalid", "2026-10-23T23:57:00+09:00", "Initial workspace")];
    private static string ExtraSha(int index) => (index + 100).ToString("x40");
    public static readonly GitCommitDto[] Commits = InitialCommits.Concat(Enumerable.Range(0, 20).Select(index => new GitCommitDto(ExtraSha(index), ExtraSha(index)[..7], index % 3 == 0 ? "nanami" : "nanaminato", "dev@example.invalid", $"2026-10-{23 - index / 8:00}T{23 - index % 8:00}:15:00+09:00", new[] { "Refine the project file tree and context actions", "Add localization for editor commands", "Keep unsaved document buffers during checkout", "Render Git history with parent connections", "Update workspace documentation" }[index % 5]))).ToArray();
    public TaskCompletionSource<IReadOnlyList<GitCommitDto>>? PendingLog;
    public GitConflictStateDto ConflictState = new(null, []);
    public Func<string, Task<GitConflictFileDto>>? ReadConflict;
    public int ConflictReads;
    public int OperationWrites;
    public bool ResolveSuccess;
    public List<GitResolveRequest> Resolutions { get; } = [];
    public Func<string, Task<GitCommitDetailDto>>? DetailRead;
    public List<(string Repo, string Sha)> Reverted { get; } = [];
    public List<GitResetRequest> Resets { get; } = [];
    public int BranchWrites;
    public TaskCompletionSource<GitOperationResult>? PendingCheckout;
    public TaskCompletionSource<IReadOnlyList<GitConsoleEntryDto>>? PendingConsole;
    public Func<Task<IReadOnlyList<GitFavoriteDto>>>? ListProjects;
    private async Task<GitRemoteSnapshot> ReadRemotesAsync() => new(new string('a', 64), await ListRemotes());
    public Func<Task<IReadOnlyList<GitRemoteDto>>> ListRemotes = () => Task.FromResult<IReadOnlyList<GitRemoteDto>>([]);
    public List<GitPullRequest> Pulls { get; } = [];
    public Func<Task<IReadOnlyList<GitBranchDto>>>? ReadBranches;
    public Func<Task<GitPushPreviewDto>>? Preview;
    public TaskCompletionSource<GitOperationResult>? PendingPush;
    public Func<Task<GitStatusDto>> ReadStatus = () => Task.FromResult(new GitStatusDto(new string('a', 64), "main", [], [], [], [], "v") { WorkspaceRevision = new string('c', 64) });
    public List<GitCommitRequest> CommitRequests { get; } = [];
    public bool CommitSuccess;
    public List<GitPushRequest> Pushes { get; } = [];
    public List<string> RemoteWrites { get; } = [];
    public List<GitConsoleEntryDto> ConsoleEntries { get; } = [];
    public Func<GitDiscoverRequest, Task<GitDiscoveryPage>>? Discover { get; set; }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case nameof(IServerGit.ResolveWorktreeAsync):
                var selected = ((GitResolveWorktreeRequest)args![0]!).Path;
                return Task.FromResult(new GitResolveResult(GitResolveKind.Worktree,
                    RelaxKonOS.Protocol.Common.ObservationSummary.Create(DateTimeOffset.UtcNow,
                        [new("git.native", RelaxKonOS.Protocol.Common.ObservationSourceStatus.Succeeded, [])]),
                    new("wt_" + new string('a', 48), selected, "selected", GitHeadKind.Unborn, "main", null, null,
                        new string('b', 64), new string('c', 64), [])));
            case nameof(IServerGit.DiscoverWorktreesAsync): return Discover!((GitDiscoverRequest)args![0]!);
            case nameof(IServerGit.ListFavoritesAsync): return ListProjects!();
            case nameof(IServerGit.GetStatusAsync): return ReadStatus();
            case nameof(IServerGit.CommitAsync):
                CommitRequests.Add((GitCommitRequest)args![1]!);
                return Task.FromResult(new GitOperationResult(CommitSuccess, Message: "test"));
            case nameof(IServerGit.ListBranchesAsync): return ReadBranches?.Invoke() ?? Task.FromResult<IReadOnlyList<GitBranchDto>>([new("main", A, IsCurrent: true), new("feature/ui", B), new("origin/main", A, IsRemote: true)]);
            case nameof(IServerGit.GetGraphAsync): return Task.FromResult<IReadOnlyList<GitGraphCommitDto>>(new GitGraphCommitDto[] { new(A, [B, C], true), new(B, [D], false), new(C, [D], false), new(D, [ExtraSha(0)], false) }.Concat(Enumerable.Range(0, 20).Select(index => new GitGraphCommitDto(ExtraSha(index), index == 19 ? [] : [ExtraSha(index + 1)], false))).ToArray());
            case nameof(IServerGit.ListTagsAsync): return Task.FromResult<IReadOnlyList<GitTagDto>>([new("v1.0", D)]);
            case nameof(IServerGit.ListRemotesAsync): return ReadRemotesAsync();
            case nameof(IServerGit.AddRemoteAsync):
            case nameof(IServerGit.UpdateRemoteAsync):
            case nameof(IServerGit.RemoveRemoteAsync):
                if ((string)args![^2]! != new string('a', 64)) throw new Exception("Missing reviewed remote configuration.");
                RemoteWrites.Add((string)args![0]!);
                return Task.FromResult(new GitOperationResult(true));
            case nameof(IServerGit.GetConflictStateAsync): return Task.FromResult(ConflictState);
            case nameof(IServerGit.GetConflictAsync):
                ConflictReads++;
                return ReadConflict!((string)args![1]!);
            case nameof(IServerGit.ResolveConflictsAsync):
                Resolutions.Add((GitResolveRequest)args![1]!);
                return Task.FromResult(new GitOperationResult(ResolveSuccess));
            case nameof(IServerGit.ConflictOperationAsync):
                OperationWrites++;
                return Task.FromResult(new GitOperationResult(true));
            case nameof(IServerGit.GetConsoleAsync): return PendingConsole?.Task ?? Task.FromResult<IReadOnlyList<GitConsoleEntryDto>>(ConsoleEntries.Where(entry => entry.Sequence > (long)args![1]!).ToArray());
            case nameof(IServerGit.GetLogAsync):
                var query = args![3] as GitLogQuery;
                if (query?.Search == "slow" && PendingLog is not null) return PendingLog.Task;
                return Task.FromResult<IReadOnlyList<GitCommitDto>>(query?.Path is { Length: > 0 } ? [Commits[2], Commits[3]] : query?.Reference == "feature/ui" ? [Commits[1], Commits[3]] : Commits);
            case nameof(IServerGit.RevertAsync):
                if ((string)args![^2]! != new string('c', 64)) throw new Exception("Revert lost its reviewed revision.");
                Reverted.Add(((string)args![0]!, ((GitRevertRequest)args[1]!).Sha));
                return Task.FromResult(new GitOperationResult(true));
            case nameof(IServerGit.GetCommitDetailAsync):
                if (DetailRead is not null) return DetailRead((string)args![1]!);
                var commit = Commits.Single(commit => commit.Sha == (string)args![1]!);
                return Task.FromResult(new GitCommitDetailDto(commit.Sha, commit.Author, commit.AuthorDate, commit.Subject, [B, C], [new("Client/Views/Workspace.axaml"), new("Client/Views/Workspace.axaml.cs"), new("Client/ViewModels/GitLog.cs"), new("docs/Git.md")], commit.Body));
            case nameof(IServerGit.GetDiffAsync): return Task.FromResult(new GitDiffDto((string)args![1]!, "v", Patch: "diff --git a/file b/file\n--- a/file\n+++ b/file\n@@ -1 +1 @@\n-old\n+new\n"));
            case nameof(IServerGit.PushAsync):
                Pushes.Add((GitPushRequest)args![1]!);
                return PendingPush!.Task;
            case nameof(IServerGit.GetPushPreviewAsync): return Preview?.Invoke() ?? Task.FromResult(new GitPushPreviewDto(new string('a', 64), "main", "origin", "main", true, 1, [Commits[0]]));
            case nameof(IServerGit.PullAsync):
                Pulls.Add((GitPullRequest)args![1]!);
                return Task.FromResult(new GitOperationResult(true));
            case nameof(IServerGit.ResetAsync):
                Resets.Add((GitResetRequest)args![1]!);
                return Task.FromResult(new GitOperationResult(true));
            case nameof(IServerGit.MergeBranchAsync):
            case nameof(IServerGit.RenameBranchAsync):
            case nameof(IServerGit.SetBranchTrackingAsync):
            case nameof(IServerGit.DeleteBranchAsync):
            case nameof(IServerGit.CreateBranchAsync):
            case nameof(IServerGit.CheckoutAsync):
                BranchWrites++;
                return PendingCheckout?.Task ?? Task.FromResult(new GitOperationResult(true));
            default: throw new NotSupportedException(method.Name);
        }
    }
}
