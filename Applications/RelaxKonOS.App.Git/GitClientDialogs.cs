using Avalonia;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Git;

public sealed partial class GitClientDialogs(IGitDialogPresenter presenter, Func<string, string> localize)
{
    public void Configure(ManagedWindow window, GitClientViewModel vm)
    {
        vm.ShowResetDialogAsync = () => ShowResetDialogAsync(window);
        vm.ShowWorkspaceInputAsync = (key, fields) => ShowWorkspaceInputAsync(window, key, fields);
        vm.ShowCreateBranchDialogAsync = source => ShowCreateBranchDialogAsync(window, vm, source);
        vm.ShowPullDialogAsync = branch => ShowPullDialogAsync(window, vm, branch);
        vm.ShowConflictResolutionDialogAsync = owner => ShowConflictResolutionDialogAsync(owner ?? window, vm);
        vm.ShowPushRejectedDialogAsync = owner => ShowPushRejectedDialogAsync(owner ?? window);
        vm.ShowFavoriteDialogAsync = () => ShowFavoriteDialogAsync(window, vm);
        string Label(string key) => localize("git." + key);
        vm.PickBuildUninstallAsync = (items, current) =>
            presenter.ShowDialogAsync<GitClientViewModel.BuildRemovalItem[]?>(window, Label("uninstall_title"),
                dialog => Shared.UninstallDialogs.Picker(items, item => item.Label, Label, current,
                    selected => dialog.Close(selected), () => dialog.Cancel()), new(640, 480));
        vm.ConfirmBuildUninstallAsync = async (rows, current) =>
            await presenter.ShowDialogAsync<bool?>(window, Label("uninstall_title"),
                dialog => Shared.UninstallDialogs.Confirm(rows, Label, current,
                    accepted => dialog.Close(accepted), () => dialog.Cancel()), new(620, 440)) == true;
        vm.ShowBuildUninstallAsync = (grants, current) =>
            presenter.ShowDialogAsync<bool?>(window, Label("uninstall_title"),
                dialog => Shared.UninstallDialogs.Codes(grants.Min(g => g.ExpiresAt),
                    "Linux    --git-authorizations\nWindows    -GitAuthorizations",
                    grants.Select((g, i) => $"{i + 1}.  {g.Target.DataId}  {g.Target.RecordId:D}\n{g.PlanId}"),
                    () => string.Join(",", grants.Select(g => g.AuthorizationId)), Label, current, () => dialog.Close(true)),
                new(640, 480));
        vm.ShowConfirmAsync = message => ShowConfirmAsync(window, message);
        vm.ShowMessageAsync = message => ShowMessageAsync(window, message);
        vm.ShowGitUnavailableAsync = async () =>
        {
            await ShowGitUnavailableAsync(window, vm);
        };

        vm.ShowInitConfirmAsync = path => ShowInitConfirmAsync(window, path);
        vm.ShowRemoteDialogAsync = existing => ShowRemoteDialogAsync(window, existing);
        vm.ShowRenameBranchDialogAsync = branch => ShowRenameBranchDialogAsync(window, branch, vm);
        vm.ShowMergeDialogAsync = branch => ShowMergeDialogAsync(window, branch, vm);
        vm.ShowSetTrackingDialogAsync = branch => ShowSetTrackingDialogAsync(window, branch, vm);
        vm.ShowPushDialogAsync = () => ShowPushDialogAsync(window, vm);
        vm.ShowFileDiffAsync = (owner, diff) => ShowFileDiffAsync(owner ?? window, diff, vm);
        vm.ShowCredentialAccountsAsync = () => ShowCredentialAccountsAsync(window, vm);
        vm.ShowGitCredentialsDialogAsync = (owner, host) => ShowGitCredentialsDialogAsync(owner ?? window, host);
        vm.ShowRemoteBranchPickerDialogAsync = (owner, remote, branch) => ShowRemoteBranchPickerDialogAsync(owner ?? window, remote, branch, vm);
        vm.ConfigureLogSession = log =>
        {
            log.ShowCredentialAccountsAsync = () => ShowCredentialAccountsAsync(window, log);
            log.ShowPushDialogAsync = () => ShowPushDialogAsync(window, log);
            log.ShowCreateBranchDialogAsync = branch => ShowCreateBranchDialogAsync(window, log, branch);
            log.ShowPullDialogAsync = branch => ShowPullDialogAsync(window, log, branch);
            log.ShowRenameBranchDialogAsync = branch => ShowRenameBranchDialogAsync(window, branch, log);
            log.ShowMergeDialogAsync = branch => ShowMergeDialogAsync(window, branch, log);
            log.ShowSetTrackingDialogAsync = branch => ShowSetTrackingDialogAsync(window, branch, log);
            log.ShowConflictResolutionDialogAsync = owner => ShowConflictResolutionDialogAsync(owner ?? window, log);
            log.ShowRemoteBranchPickerDialogAsync = (owner, remote, branch) => ShowRemoteBranchPickerDialogAsync(owner ?? window, remote, branch, log);
        };
    }

    private string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, localize(key), arguments);

    public Task<GitBranchCreateRequest?> ShowCreateBranchDialogAsync(ManagedWindow owner,
        GitClientViewModel vm, GitBranchDto? sourceBranch = null) =>
        presenter.ShowDialogAsync<GitBranchCreateRequest?>(owner,
            sourceBranch is null
                ? localize("git.dialog.new_branch.title")
                : Format("git.dialog.new_branch.from_title_format", sourceBranch.Name),
            dialog => BuildCreateBranchDialog(dialog, sourceBranch, vm.Branches.ToArray()),
            new RelaxKonOS.Core.Primitives.Size(460, 300));

    public Task<GitPullRequest?> ShowPullDialogAsync(ManagedWindow owner, GitClientViewModel vm, GitBranchDto? branch) =>
        presenter.ShowDialogAsync<GitPullRequest?>(owner, localize("git.dialog.pull.title"),
            dialog => BuildPullDialog(vm, branch, dialog),
            new RelaxKonOS.Core.Primitives.Size(420, 240));

    /// <summary>Prompts for the integration strategy after a non-fast-forward push rejection.</summary>
    public Task<GitPullRequest?> ShowPushRejectedDialogAsync(ManagedWindow owner) =>
        presenter.ShowDialogAsync<GitPullRequest?>(owner, localize("git.dialog.push_rejected.title"),
            BuildPushRejectedDialog,
            new RelaxKonOS.Core.Primitives.Size(500, 250));

    /// <summary>Hosts the multi-file three-way resolver as a modal child of the Git window.</summary>
    public async Task ShowConflictResolutionDialogAsync(ManagedWindow owner, GitClientViewModel vm)
    {
        _ = await presenter.ShowDialogAsync<bool>(owner, localize("git.dialog.conflicts.title"),
            dialog => new Views.GitConflictResolutionDialog(vm, dialog),
            new RelaxKonOS.Core.Primitives.Size(1120, 740));
    }

    public Task<GitFavoriteInput?> ShowFavoriteDialogAsync(ManagedWindow owner, GitClientViewModel vm) =>
        presenter.ShowDialogAsync<GitFavoriteInput?>(owner, localize("git.dialog.register.title"),
            dialog => BuildRegisterDialog(vm, dialog),
            new RelaxKonOS.Core.Primitives.Size(500, 260));

    public async Task<bool> ShowConfirmAsync(ManagedWindow owner, string message)
    {
        var result = await presenter.ShowDialogAsync<bool?>(owner, localize("git.dialog.confirm"),
            dialog => BuildConfirmDialog(message, dialog),
            message.Contains('\n') ? new RelaxKonOS.Core.Primitives.Size(540, 320) : new RelaxKonOS.Core.Primitives.Size(400, 180));
        return result ?? false;
    }

    /// <summary>Single-button modal notice. Use this for validation/errors that must grab the user's
    /// attention (e.g. "commit message required", "commit failed: …") instead of writing to StatusText.</summary>
    public async Task ShowMessageAsync(ManagedWindow owner, string message)
    {
        _ = await presenter.ShowDialogAsync<bool?>(owner, localize("git.dialog.notice"),
            dialog => BuildMessageDialog(message, dialog),
            new RelaxKonOS.Core.Primitives.Size(420, 200));
    }

    /// <summary>Shows the "Git engine unavailable" dialog. Installation belongs to Component Center,
    /// so this only explains the state and offers a re-check or exit.</summary>
    public Task<bool> ShowGitUnavailableAsync(ManagedWindow owner, GitClientViewModel vm) =>
        presenter.ShowDialogAsync<bool>(owner, localize("git.dialog.git_unavailable.title"),
            dialog => BuildGitUnavailableDialog(vm, dialog),
            new RelaxKonOS.Core.Primitives.Size(520, 300));

    // ── 项目选择 / 探测 / 远程管理 ──

    /// <summary>Confirms whether to initialize a Git repository at the supplied path.</summary>
    public async Task<bool> ShowInitConfirmAsync(ManagedWindow owner, string path)
    {
        var result = await presenter.ShowDialogAsync<bool?>(owner, localize("git.dialog.init.title"),
            dialog => BuildInitConfirmDialog(path, dialog),
            new RelaxKonOS.Core.Primitives.Size(440, 220));
        return result ?? false;
    }

    /// <summary>Prompts the user for a new/edited remote. <paramref name="existing"/> null = add; non-null = edit.</summary>
    public Task<GitRemoteRequest?> ShowRemoteDialogAsync(ManagedWindow owner, GitRemoteDto? existing)
        => presenter.ShowDialogAsync<GitRemoteRequest?>(owner,
            existing is null ? localize("git.dialog.add_remote.title")
                             : Format("git.dialog.edit_remote.title_format", existing.Name),
            dialog => BuildRemoteDialog(existing, dialog),
            new RelaxKonOS.Core.Primitives.Size(480, 240));

    /// <summary>Prompts for a new branch name when renaming. Returns null on cancel.</summary>
    public Task<string?> ShowRenameBranchDialogAsync(ManagedWindow owner, GitBranchDto branch, GitClientViewModel vm)
        => presenter.ShowDialogAsync<string?>(owner, Format("git.dialog.rename_branch.title_format", branch.Name),
            dialog => BuildRenameBranchDialog(branch, vm, dialog),
            new RelaxKonOS.Core.Primitives.Size(420, 220));

    /// <summary>Prompts for merge strategy (merge/no-ff/ff-only/squash) + optional message. Returns null on cancel.</summary>
    public Task<GitMergeRequest?> ShowMergeDialogAsync(ManagedWindow owner, GitBranchDto sourceBranch, GitClientViewModel vm)
        => presenter.ShowDialogAsync<GitMergeRequest?>(owner, localize("git.dialog.merge.merge_btn"),
            dialog => BuildMergeDialog(sourceBranch, vm, dialog),
            new RelaxKonOS.Core.Primitives.Size(460, 340));

    /// <summary>Prompts for an upstream (remote/branch) to track, or choose "Unset". Returns null on cancel.</summary>
    public Task<GitBranchTrackingRequest?> ShowSetTrackingDialogAsync(ManagedWindow owner, GitBranchDto localBranch, GitClientViewModel vm)
        => presenter.ShowDialogAsync<GitBranchTrackingRequest?>(owner, Format("git.dialog.set_tracking.title_format", localBranch.Name),
            dialog => BuildSetTrackingDialog(localBranch, vm, dialog),
            new RelaxKonOS.Core.Primitives.Size(460, 340));

    public Task<(string Reference, bool KeepIndex)?> ShowResetDialogAsync(ManagedWindow owner) =>
        presenter.ShowDialogAsync<(string Reference, bool KeepIndex)?>(owner, localize("git.dialog.reset.title"), dialog =>
        {
            var reference = new TextBox { Text = "HEAD" };
            var issue = new TextBlock { Text = localize("git.dialog.reset.invalid"), TextWrapping = TextWrapping.Wrap };
            RadioButton Choice(string key) => new()
            {
                Content = new TextBlock { Text = localize(key), TextWrapping = TextWrapping.Wrap },
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            var mixed = Choice("git.dialog.reset.mixed");
            var soft = Choice("git.dialog.reset.soft");
            mixed.IsChecked = true;
            var review = new Button { Content = localize("git.dialog.reset.review") };
            review.Classes.Add("primary");
            var cancel = new Button { Content = localize("common.cancel") };
            void Update()
            {
                var value = reference.Text?.Trim() ?? "";
                issue.IsVisible = InvalidReference(value);
                review.IsEnabled = value.Length > 0 && !issue.IsVisible;
            }
            void Review()
            {
                if (review.IsEnabled) dialog.Close((reference.Text!.Trim(), soft.IsChecked == true));
            }
            reference.TextChanging += (_, _) => Update();
            reference.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
                e.Handled = true;
                Review();
            };
            review.Click += (_, _) => Review();
            cancel.Click += (_, _) => dialog.Cancel();
            Update();
            var layout = DialogLayout(new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = localize("git.workspace.reference"), TextWrapping = TextWrapping.Wrap },
                    reference, issue, mixed, soft
                }
            }, review, cancel);
            layout.Loaded += (_, _) => { reference.Focus(); reference.SelectAll(); };
            return layout;
        }, new RelaxKonOS.Core.Primitives.Size(440, 280));

    public Task<string[]?> ShowWorkspaceInputAsync(ManagedWindow owner, string titleKey, IReadOnlyList<GitInputField> fields)
        => presenter.ShowDialogAsync<string[]?>(owner, localize(titleKey), dialog =>
        {
            var panel = new StackPanel { Spacing = 6 };
            var boxes = new List<TextBox>();
            var issues = new List<TextBlock>();
            var advancing = false;
            var action = titleKey switch
            {
                "git.workspace.merge" or "git.workspace.rebase" => localize("git.dialog.reset.review"),
                "git.workspace.checkout_revision" => localize("git.branches.checkout"),
                _ => localize(titleKey).TrimEnd('…')
            };
            var submit = new Button { Content = action };
            submit.Classes.Add("primary");
            var cancel = new Button { Content = localize("common.cancel") };
            string? Problem(int i)
            {
                var value = boxes[i].Text?.Trim() ?? "";
                if (value.Length == 0) return null;
                return fields[i].LabelKey switch
                {
                    "git.workspace.destination" or "git.workspace.patch_server_path"
                        when !ServerPath(value).Absolute => "git.dialog.register.absolute",
                    "git.workspace.reference" when InvalidReference(value) => "git.dialog.reset.invalid",
                    "git.workspace.new_branch_optional" when !IsValidBranchName(value) => "git.dialog.new_branch.invalid",
                    _ => null
                };
            }
            bool Valid(int i) => !issues[i].IsVisible && (!fields[i].Required || !string.IsNullOrWhiteSpace(boxes[i].Text));
            void Validate()
            {
                for (var i = 0; i < boxes.Count; i++)
                {
                    var problem = Problem(i);
                    issues[i].Text = problem is null ? null : localize(problem);
                    issues[i].IsVisible = problem is not null;
                    Avalonia.Automation.AutomationProperties.SetHelpText(boxes[i], issues[i].Text ?? "");
                }
                submit.IsEnabled = Enumerable.Range(0, boxes.Count).All(Valid);
            }
            void FocusField(int i)
            {
                var box = boxes[i];
                if (box.Focus(NavigationMethod.Tab)) box.SelectAll();
            }
            foreach (var field in fields)
            {
                var label = localize(field.LabelKey);
                var box = new TextBox { Text = field.Value };
                Avalonia.Automation.AutomationProperties.SetName(box, label);
                var issue = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var index = boxes.Count;
                boxes.Add(box);
                issues.Add(issue);
                panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(box);
                panel.Children.Add(issue);
                box.TextChanging += (_, _) => Validate();
                box.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
                    e.Handled = true;
                    advancing = true;
                    if (!Valid(index)) return;
                    if (index + 1 < boxes.Count) FocusField(index + 1);
                    else if (submit.IsEnabled) submit.Focus(NavigationMethod.Tab);
                    else FocusField(Enumerable.Range(0, boxes.Count).First(i => !Valid(i)));
                };
            }
            submit.Click += (_, _) =>
            {
                if (submit.IsEnabled) dialog.Close(boxes.Select(box => box.Text?.Trim() ?? "").ToArray());
            };
            cancel.Click += (_, _) => dialog.Cancel();
            Validate();
            var layout = DialogLayout(panel, submit, cancel);
            // A held Enter must not move through the form and submit it.
            layout.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (advancing && e.Key == Key.Enter) e.Handled = true;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            layout.AddHandler(InputElement.KeyUpEvent, (_, e) =>
            {
                if (e.Key == Key.Enter) advancing = false;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            layout.LostFocus += (_, _) => { if (!layout.IsKeyboardFocusWithin) advancing = false; };
            layout.Loaded += (_, _) => { if (boxes.Count > 0) FocusField(0); };
            return layout;
        }, new RelaxKonOS.Core.Primitives.Size(480, 140 + fields.Count * 78));

    private static bool InvalidReference(string value) =>
        value.StartsWith('-') || value.Length > 1024 || value.Any(char.IsControl);

    // Interpret server paths independently of the desktop operating system.
    private static (bool Absolute, string Folder) ServerPath(string value)
    {
        var drive = value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '/' or '\\';
        var unc = value.StartsWith(@"\\", StringComparison.Ordinal);
        var normalized = drive || unc ? value.Replace('\\', '/') : value;
        var absolute = value.StartsWith('/') || drive ||
            (unc && normalized.Split('/', StringSplitOptions.RemoveEmptyEntries).Length >= 2);
        var folder = normalized.TrimEnd('/').Split('/').Last();
        return (absolute, !absolute || folder is "." or ".." || (drive && normalized.TrimEnd('/').Length == 2)
            ? "" : folder.Trim());
    }

    // ── Dialog builders (programmatic — no separate AXAML files needed) ──

    private Control BuildInitConfirmDialog(string path, ModalDialog<bool?> dialog)
    {
        var msg = new TextBlock
        {
            Text = Format("git.dialog.init.message_format", path),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
        };
        var initBtn = new Button { Content = localize("git.dialog.init.confirm"), Background = RelaxKonOS.UI.Themes.ThemeResources.Brush("AccentBrush"), Foreground = RelaxKonOS.UI.Themes.ThemeResources.Brush("TextOnAccentBrush"), Padding = new Thickness(14, 6) };
        initBtn.Click += (_, _) => dialog.Close(true);
        var cancelBtn = new Button { Content = localize("git.dialog.init.cancel"), Padding = new Thickness(14, 6), Margin = new Thickness(8, 0, 0, 0) };
        cancelBtn.Click += (_, _) => dialog.Close(false);
        return new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                msg,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { initBtn, cancelBtn },
                },
            },
        };
    }

    private Control BuildPushRejectedDialog(ModalDialog<GitPullRequest?> dialog)
    {
        var message = new TextBlock
        {
            Text = localize("git.dialog.push_rejected.message"),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
        };
        var detail = new TextBlock
        {
            Text = localize("git.dialog.push_rejected.detail"),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = RelaxKonOS.UI.Themes.ThemeResources.Brush("TextSecondaryBrush"),
        };
        var merge = new Button
        {
            Content = localize("git.dialog.push_rejected.merge"),
            Background = RelaxKonOS.UI.Themes.ThemeResources.Brush("AccentBrush"),
            Foreground = RelaxKonOS.UI.Themes.ThemeResources.Brush("TextOnAccentBrush"),
            Padding = new Thickness(14, 6),
        };
        merge.Click += (_, _) => dialog.Close(new GitPullRequest(null, "merge"));
        var rebase = new Button { Content = localize("git.dialog.push_rejected.rebase"), Padding = new Thickness(14, 6), Margin = new Thickness(8, 0, 0, 0) };
        rebase.Click += (_, _) => dialog.Close(new GitPullRequest(null, "rebase"));
        var cancel = new Button { Content = localize("git.dialog.push_rejected.cancel"), Padding = new Thickness(14, 6), Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => dialog.Cancel();
        return new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 14,
            Children =
            {
                message,
                detail,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { merge, rebase, cancel },
                },
            },
        };
    }

    private Control BuildRemoteDialog(GitRemoteDto? existing, ModalDialog<GitRemoteRequest?> dialog)
    {
        var nameBox = new TextBox
        {
            PlaceholderText = localize("git.dialog.remote.name_placeholder"),
            Text = existing?.Name ?? string.Empty,
        };
        var urlBox = new TextBox
        {
            PlaceholderText = localize("git.dialog.remote.url_placeholder"),
            Text = existing?.FetchUrl ?? string.Empty,
        };
        var pushBox = new TextBox
        {
            PlaceholderText = localize("git.dialog.remote.push_placeholder"),
            Text = existing?.PushUrl ?? string.Empty,
        };

        var saveBtn = new Button
        {
            Content = existing is null ? localize("git.dialog.remote.add") : localize("git.dialog.remote.save"),
            Background = RelaxKonOS.UI.Themes.ThemeResources.Brush("AccentBrush"),
            Foreground = RelaxKonOS.UI.Themes.ThemeResources.Brush("TextOnAccentBrush"),
            Padding = new Thickness(14, 6),
        };
        saveBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text) || string.IsNullOrWhiteSpace(urlBox.Text)) return;
            dialog.Close(new GitRemoteRequest(
                nameBox.Text!.Trim(),
                urlBox.Text!.Trim(),
                string.IsNullOrWhiteSpace(pushBox.Text) ? null : pushBox.Text!.Trim()));
        };

        var cancelBtn = new Button { Content = localize("git.dialog.remote.cancel"), Padding = new Thickness(14, 6), Margin = new Thickness(8, 0, 0, 0) };
        cancelBtn.Click += (_, _) => dialog.Cancel();

        return new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = localize("git.dialog.remote.name_label"), FontSize = 13 },
                nameBox,
                new TextBlock { Text = localize("git.dialog.remote.fetch_url_label"), FontSize = 13 },
                urlBox,
                new TextBlock { Text = localize("git.dialog.remote.push_url_label"), FontSize = 13 },
                pushBox,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { saveBtn, cancelBtn },
                },
            },
        };
    }

    // ── Dialog builders (programmatic — no separate AXAML files needed) ──

    private static Grid DialogLayout(Control body, params Button[] buttons)
    {
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 6 };
        foreach (var button in buttons) footer.Children.Add(button);
        Grid.SetRow(footer, 1);
        body.Margin = new Thickness(0, 0, 12, 0);
        return new Grid
        {
            Margin = new Thickness(16), RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 10,
            Children =
            {
                new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
                footer
            }
        };
    }

    private Control BuildCreateBranchDialog(ModalDialog<GitBranchCreateRequest?> dialog, GitBranchDto? sourceBranch,
        IReadOnlyList<GitBranchDto> branches)
    {
        string Label(string key) => localize("git.dialog.new_branch." + key);
        var suggested = sourceBranch?.Name ?? "";
        if (sourceBranch?.IsRemote == true) suggested = suggested[(suggested.IndexOf('/') + 1)..];
        var name = new TextBox { PlaceholderText = Label("name_placeholder"), Text = suggested };
        Avalonia.Automation.AutomationProperties.SetName(name, Label("name_label"));
        var checkout = new CheckBox { Content = Label("checkout"), IsChecked = true };
        var overwrite = new CheckBox
        {
            Content = new TextBlock { Text = Label("reset_existing"), TextWrapping = TextWrapping.Wrap }
        };
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        var submit = new Button();
        submit.Classes.Add("primary");
        var cancel = new Button { Content = Label("cancel") };
        void Update()
        {
            var value = name.Text?.Trim() ?? "";
            var existing = branches.FirstOrDefault(b => !b.IsRemote && b.Name == value);
            var invalid = value.Length > 0 && !IsValidBranchName(value);
            overwrite.IsVisible = existing is { IsCurrent: false };
            problem.Text = invalid ? Label("invalid") : existing?.IsCurrent == true ? Label("current") : null;
            problem.IsVisible = problem.Text is not null;
            var replacing = overwrite.IsVisible && overwrite.IsChecked == true;
            submit.Content = Label(replacing ? "overwrite" : "create");
            submit.IsEnabled = value.Length > 0 && !problem.IsVisible && (existing is null || replacing);
        }
        void Submit()
        {
            if (!submit.IsEnabled || string.IsNullOrWhiteSpace(name.Text)) return;
            dialog.Close(new GitBranchCreateRequest(name.Text.Trim(), sourceBranch?.Name,
                Track: sourceBranch?.IsRemote == true, Checkout: checkout.IsChecked == true,
                ResetExisting: overwrite.IsVisible && overwrite.IsChecked == true));
        }
        name.TextChanging += (_, _) => { overwrite.IsChecked = false; Update(); };
        overwrite.IsCheckedChanged += (_, _) => Update();
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (overwrite.IsVisible) overwrite.Focus();
            else Submit();
        };
        submit.Click += (_, _) => Submit();
        cancel.Click += (_, _) => dialog.Cancel();
        Update();
        var layout = DialogLayout(new StackPanel
        {
            Spacing = 6,
            Children = { new TextBlock { Text = Label("name_label") }, name, problem, checkout, overwrite }
        }, submit, cancel);
        layout.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        return layout;
    }

    private Control BuildPullDialog(GitClientViewModel vm, GitBranchDto? branch, ModalDialog<GitPullRequest?> dialog)
    {
        var current = vm.Branches.FirstOrDefault(item => item.IsCurrent);
        var target = branch is { IsRemote: false } ? branch : current;
        var destination = target?.Name ?? vm.Status?.Branch;
        var source = branch is { IsRemote: true } ? branch.Name : target?.Tracking;
        var fastForwardOnly = branch is { IsRemote: false, IsCurrent: false };
        if (!fastForwardOnly) source ??= vm.Status?.Upstream;
        var strategy = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { localize("git.dialog.pull.merge"), localize("git.dialog.pull.rebase"), localize("git.dialog.merge.ff_only") },
            SelectedIndex = 0, IsVisible = !fastForwardOnly
        };
        var pull = new Button { Content = localize("git.dialog.pull.pull_btn"), IsEnabled = !string.IsNullOrWhiteSpace(destination) };
        pull.Classes.Add("primary");
        pull.Click += (_, _) => dialog.Close(new GitPullRequest(null, fastForwardOnly || strategy.SelectedIndex == 2
            ? "ff-only" : strategy.SelectedIndex == 1 ? "rebase" : "merge"));
        var cancel = new Button { Content = localize("git.dialog.pull.cancel") };
        cancel.Click += (_, _) => dialog.Cancel();
        var layout = DialogLayout(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = Format("git.dialog.pull.target", source ?? localize("git.dialog.tracking.not_set"),
                    destination ?? localize("git.dialog.merge.unknown_branch")), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = localize(fastForwardOnly ? "git.dialog.merge.ff_only" : "git.dialog.pull.strategy") },
                strategy
            }
        }, pull, cancel);
        layout.Loaded += (_, _) => { if (fastForwardOnly || !pull.IsEnabled) cancel.Focus(); else strategy.Focus(); };
        return layout;
    }

    private Control BuildRegisterDialog(GitClientViewModel vm, ModalDialog<GitFavoriteInput?> dialog)
    {
        var path = new TextBox { PlaceholderText = localize("git.dialog.register.path_placeholder") };
        var name = new TextBox();
        var issue = new TextBlock { Text = localize("git.dialog.register.absolute"), TextWrapping = TextWrapping.Wrap };
        var register = new Button { Content = localize("git.dialog.register.register_btn") };
        register.Classes.Add("primary");
        var cancel = new Button { Content = localize("git.dialog.register.cancel") };
        var nameLabel = new TextBlock { Text = localize("git.dialog.register.name_label") };
        var match = new TextBlock { TextWrapping = TextWrapping.Wrap };
        GitProjectItem? existing = null;
        string suggestedName = "";
        string EffectiveName() => string.IsNullOrWhiteSpace(name.Text) ? suggestedName : name.Text.Trim();
        void Update()
        {
            var value = path.Text ?? "";
            var (absolute, folder) = ServerPath(value);
            suggestedName = folder;
            name.PlaceholderText = suggestedName;
            issue.IsVisible = !absolute && !string.IsNullOrWhiteSpace(value);
            existing = absolute ? vm.FindRegisteredProject(value) : null;
            nameLabel.IsVisible = name.IsVisible = existing is null;
            match.IsVisible = existing is not null;
            match.Text = existing is null ? null : Format("git.vm.project_exists_format", existing.Name);
            register.Content = localize(existing is null ? "git.dialog.register.register_btn" : "git.dialog.register.open");
            register.IsEnabled = absolute && (existing is not null || EffectiveName().Length > 0);
        }
        void Submit()
        {
            var previous = existing;
            Update();
            if (register.IsEnabled && previous == existing)
                dialog.Close(new GitFavoriteInput(existing?.Name ?? EffectiveName(), path.Text!));
        }
        foreach (var box in new[] { path, name })
        {
            box.TextChanging += (_, _) => Update();
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
                e.Handled = true;
                if (register.IsEnabled) Submit();
                else if (box == path && !issue.IsVisible && !string.IsNullOrWhiteSpace(path.Text)) name.Focus();
            };
        }
        register.Click += (_, _) => Submit();
        cancel.Click += (_, _) => dialog.Cancel();
        Update();
        var layout = DialogLayout(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = localize("git.dialog.register.path_label") }, path, issue,
                match, nameLabel, name
            }
        }, register, cancel);
        layout.Loaded += (_, _) => path.Focus();
        return layout;
    }

    private Control BuildConfirmDialog(string message, ModalDialog<bool?> dialog)
    {
        var yesBtn = new Button { Content = localize("git.dialog.confirm.yes"), HorizontalAlignment = HorizontalAlignment.Right };
        yesBtn.Click += (_, _) => dialog.Close(true);

        var noBtn = new Button { Content = localize("git.dialog.confirm.no") };
        noBtn.Click += (_, _) => dialog.Close(false);
        var layout = DialogLayout(new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, yesBtn, noBtn);
        layout.Loaded += (_, _) => noBtn.Focus();
        return layout;
    }

    private Control BuildMessageDialog(string message, ModalDialog<bool?> dialog)
    {
        var okBtn = new Button
        {
            Content = localize("git.dialog.notice.ok"),
            Background = RelaxKonOS.UI.Themes.ThemeResources.Brush("AccentBrush"),
            Foreground = RelaxKonOS.UI.Themes.ThemeResources.Brush("TextOnAccentBrush"),
            Padding = new Thickness(20, 6),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        okBtn.Click += (_, _) => dialog.Close(true);

        return new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 16,
            Children =
            {
                new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 14,
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { okBtn },
                },
            },
        };
    }

    private Control BuildGitUnavailableDialog(GitClientViewModel vm, ModalDialog<bool> dialog)
    {
        var header = new TextBlock
        {
            Text = localize("git.dialog.unavailable.message"),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            FontSize = 14,
        };

        var refreshBtn = new Button { Content = localize("git.dialog.unavailable.refresh") };
        refreshBtn.Click += async (_, _) =>
        {
            await vm.RefreshEngineStatusCommand.ExecuteAsync(null);
            if (vm.IsGitAvailable) dialog.Close(true);
        };

        var cancelBtn = new Button { Content = localize("git.dialog.unavailable.exit"), Margin = new Thickness(8, 0, 0, 0) };
        cancelBtn.Click += (_, _) => dialog.Close(false);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { refreshBtn, cancelBtn },
            Spacing = 8,
        };
        return new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children = { header, footer }
        };
    }

    // ── 分支管理对话框构建器 ──

    private Control BuildRenameBranchDialog(GitBranchDto branch, GitClientViewModel vm, ModalDialog<string?> dialog)
    {
        var name = new TextBox { Text = branch.Name };
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        var submit = new Button { Content = localize("git.dialog.rename.rename_btn") };
        submit.Classes.Add("primary");
        var cancel = new Button { Content = localize("git.dialog.rename.cancel") };
        void Update()
        {
            var value = name.Text?.Trim() ?? "";
            var changed = value.Length > 0 && value != branch.Name;
            problem.Text = !changed ? null :
                !IsValidBranchName(value) ? localize("git.dialog.new_branch.invalid") :
                vm.Branches.Any(b => !b.IsRemote && b.Name == value) ? localize("git.dialog.rename.exists") : null;
            problem.IsVisible = problem.Text is not null;
            submit.IsEnabled = changed && !problem.IsVisible;
        }
        void Submit()
        {
            Update();
            if (submit.IsEnabled) dialog.Close(name.Text!.Trim());
        }
        name.TextChanging += (_, _) => Update();
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            Submit();
        };
        submit.Click += (_, _) => Submit();
        cancel.Click += (_, _) => dialog.Cancel();
        Update();
        var layout = DialogLayout(new StackPanel
        {
            Spacing = 6,
            Children = { new TextBlock { Text = localize("git.dialog.rename.new_name_label") }, name, problem }
        }, submit, cancel);
        layout.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        return layout;
    }

    private Control BuildMergeDialog(GitBranchDto sourceBranch, GitClientViewModel vm, ModalDialog<GitMergeRequest?> dialog)
    {
        var destination = vm.Branches.FirstOrDefault(b => b.IsCurrent)?.Name ?? vm.Status?.Branch;
        var strategies = new[] { "merge", "no-ff", "ff-only", "squash" };
        var strategy = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "merge_default", "no_ff", "ff_only", "squash" }
                .Select(key => localize("git.dialog.merge." + key)).ToArray(),
            SelectedIndex = 0
        };
        var noCommit = new CheckBox { Content = localize("git.dialog.merge.no_commit") };
        var message = new TextBox { MinHeight = 70, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        var editor = new StackPanel
        {
            Spacing = 4,
            Children = { new TextBlock { Text = localize("git.dialog.merge.message_label"), TextWrapping = TextWrapping.Wrap }, message }
        };
        var submit = new Button { Content = localize("git.dialog.merge.merge_btn") };
        submit.Classes.Add("primary");
        var cancel = new Button { Content = localize("git.dialog.merge.cancel") };
        void Update()
        {
            noCommit.IsVisible = strategy.SelectedIndex is 0 or 1;
            editor.IsVisible = noCommit.IsVisible && noCommit.IsChecked != true;
            submit.IsEnabled = strategy.SelectedIndex >= 0 && !string.IsNullOrWhiteSpace(destination) && !sourceBranch.IsCurrent;
        }
        strategy.SelectionChanged += (_, _) => Update();
        noCommit.IsCheckedChanged += (_, _) => Update();
        submit.Click += (_, _) =>
        {
            if (!submit.IsEnabled) return;
            dialog.Close(new GitMergeRequest(sourceBranch.Name, strategies[strategy.SelectedIndex],
                NoCommit: strategy.SelectedIndex == 3 || (noCommit.IsVisible && noCommit.IsChecked == true),
                Message: editor.IsVisible && !string.IsNullOrWhiteSpace(message.Text) ? message.Text.Trim() : null));
        };
        cancel.Click += (_, _) => dialog.Cancel();
        Update();
        var layout = DialogLayout(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock
                {
                    Text = Format("git.dialog.merge.title_format_v2", sourceBranch.Name,
                        destination ?? localize("git.dialog.merge.unknown_branch")),
                    TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold
                },
                new TextBlock { Text = localize("git.dialog.merge.strategy_label") },
                strategy, noCommit, editor
            }
        }, submit, cancel);
        layout.Loaded += (_, _) => strategy.Focus();
        return layout;
    }

    private Control BuildSetTrackingDialog(GitBranchDto localBranch, GitClientViewModel vm, ModalDialog<GitBranchTrackingRequest?> dialog)
    {
        var tracking = localBranch.Tracking;
        var hasTracking = !string.IsNullOrWhiteSpace(tracking);
        var remotes = vm.Remotes.Select(r => r.Name).ToArray();
        var currentRemote = remotes.OrderByDescending(r => r.Length)
            .FirstOrDefault(r => tracking?.StartsWith(r + "/", StringComparison.Ordinal) == true);
        var remote = new ComboBox
        {
            ItemsSource = remotes, HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = localize("git.dialog.tracking.remote_placeholder"),
            SelectedItem = currentRemote ?? (remotes.Length == 1 ? remotes[0] : null)
        };
        var name = new TextBox
        {
            Text = currentRemote is null ? localBranch.Name : tracking![(currentRemote.Length + 1)..],
            PlaceholderText = localize("git.dialog.tracking.branch_placeholder")
        };
        var issue = new TextBlock { Text = localize("git.dialog.new_branch.invalid"), TextWrapping = TextWrapping.Wrap };
        var unset = new CheckBox { Content = localize("git.dialog.tracking.unset"), IsVisible = hasTracking };
        var fields = new StackPanel
        {
            Spacing = 6, IsVisible = remotes.Length > 0,
            Children =
            {
                new TextBlock { Text = localize("git.dialog.tracking.remote_label") }, remote,
                new TextBlock { Text = localize("git.dialog.tracking.branch_label") }, name, issue
            }
        };
        var submit = new Button();
        submit.Classes.Add("primary");
        var cancel = new Button { Content = localize("git.dialog.tracking.cancel") };
        void Update()
        {
            var remove = unset.IsChecked == true;
            var value = name.Text?.Trim() ?? "";
            fields.IsVisible = !remove && remotes.Length > 0;
            issue.IsVisible = value.Length > 0 && !IsValidBranchName(value);
            submit.Content = localize(remove ? "git.dialog.tracking.unset" : "git.dialog.tracking.set_btn");
            submit.IsEnabled = remove || (remote.SelectedItem is string selected &&
                value.Length > 0 && !issue.IsVisible && $"{selected}/{value}" != tracking &&
                vm.Remotes.Any(r => r.Name == selected));
        }
        void Submit()
        {
            Update();
            if (!submit.IsEnabled) return;
            dialog.Close(unset.IsChecked == true ? new GitBranchTrackingRequest() :
                new GitBranchTrackingRequest(Remote: (string)remote.SelectedItem!, Branch: name.Text!.Trim()));
        }
        remote.SelectionChanged += (_, _) => Update();
        unset.IsCheckedChanged += (_, _) => Update();
        name.TextChanging += (_, _) => Update();
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            Submit();
        };
        submit.Click += (_, _) => Submit();
        cancel.Click += (_, _) => dialog.Cancel();
        Update();
        var layout = DialogLayout(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = Format("git.dialog.tracking.current_tracking_format",
                    hasTracking ? tracking! : localize("git.dialog.tracking.not_set")), TextWrapping = TextWrapping.Wrap },
                unset,
                new TextBlock { Text = localize("git.remotes.empty"), IsVisible = remotes.Length == 0, TextWrapping = TextWrapping.Wrap },
                fields
            }
        }, submit, cancel);
        layout.Loaded += (_, _) =>
        {
            if (remotes.Length > 0) remote.Focus();
            else if (hasTracking) unset.Focus();
            else cancel.Focus();
        };
        return layout;
    }

    // ── Push dialog ──

    public Task<bool> ShowPushDialogAsync(ManagedWindow owner, GitClientViewModel vm)
        => presenter.ShowDialogAsync<bool>(owner,
            Format("git.dialog.push.title", vm.SelectedRepository?.Name ?? string.Empty),
            dialog => new Views.GitPushDialog(vm, dialog),
            new RelaxKonOS.Core.Primitives.Size(820, 580));

    /// <summary>Shows a native, read-only unified diff for a file selected from workspace, history, or push preview.</summary>
    public Task<bool> ShowFileDiffAsync(ManagedWindow owner, GitDiffDto diff, GitClientViewModel vm)
        => presenter.ShowDialogAsync<bool>(owner,
            Format("git.dialog.diff.title_format", diff.Path),
            dialog => new Views.GitDiffDialog(diff, vm, dialog),
            new RelaxKonOS.Core.Primitives.Size(980, 680));

    /// <summary>Prompts for a HTTPS username and personal access token as a child of the push preview dialog.
    /// The dialog returns the secret to the active request only; it is never stored in the client.</summary>
    public Task<GitCredentialRequest?> ShowGitCredentialsDialogAsync(ManagedWindow owner, string? host)
        => presenter.ShowDialogAsync<GitCredentialRequest?>(owner,
            localize("git.dialog.credentials.title"),
            dialog => BuildGitCredentialsDialog(dialog, host),
            new RelaxKonOS.Core.Primitives.Size(480, 380));

    private Control BuildGitCredentialsDialog(ModalDialog<GitCredentialRequest?> dialog, string? host)
    {
        var notice = new TextBlock
        {
            Text = (string.IsNullOrEmpty(host) ? "" : host + "\n") + localize("git.dialog.credentials.notice"),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = RelaxKonOS.UI.Themes.ThemeResources.Brush("TextTertiaryBrush"),
        };
        var username = new TextBox { PlaceholderText = localize("git.dialog.credentials.username_placeholder") };
        var password = new TextBox
        {
            PasswordChar = '•',
            PlaceholderText = localize("git.dialog.credentials.token_placeholder"),
        };
        var remember = new CheckBox
        {
            Content = localize("git.dialog.credentials.remember"),
            IsChecked = true,
        };
        var save = new Button
        {
            Content = localize("git.dialog.credentials.confirm"),
            Background = RelaxKonOS.UI.Themes.ThemeResources.Brush("AccentBrush"),
            Foreground = RelaxKonOS.UI.Themes.ThemeResources.Brush("TextOnAccentBrush"),
            Padding = new Thickness(14, 6),
        };
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(username.Text) || string.IsNullOrWhiteSpace(password.Text)) return;
            dialog.Close(new GitCredentialRequest(username.Text.Trim(), password.Text, remember.IsChecked == true));
        };
        var cancel = new Button
        {
            Content = localize("git.dialog.credentials.cancel"),
            Padding = new Thickness(14, 6),
            Margin = new Thickness(8, 0, 0, 0),
        };
        cancel.Click += (_, _) => dialog.Cancel();

        return new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 10,
            Children =
            {
                notice,
                new TextBlock { Text = localize("git.dialog.credentials.username"), FontSize = 13 },
                username,
                new TextBlock { Text = localize("git.dialog.credentials.token"), FontSize = 13 },
                password,
                remember,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { save, cancel },
                },
            },
        };
    }

    // ── Remote / Branch picker dialog ──

    internal static bool IsValidBranchName(string name) =>
        name.Length > 0 && name != "HEAD" && !name.StartsWith('-') && !name.EndsWith('.') &&
        !name.Contains("..", StringComparison.Ordinal) && !name.Contains("@{", StringComparison.Ordinal) &&
        !name.Any(c => c <= ' ' || c == 127 || "~^:?*[\\".Contains(c)) &&
        name.Split('/').All(part => part.Length > 0 && !part.StartsWith('.') && !part.EndsWith(".lock", StringComparison.Ordinal));

    public Task<(string Remote, string Branch)?> ShowRemoteBranchPickerDialogAsync(
        ManagedWindow owner, string? currentRemote, string? currentBranch, GitClientViewModel vm)
        => presenter.ShowDialogAsync<(string Remote, string Branch)?>(owner,
            localize("git.dialog.push.target_title"),
            dialog => new Views.GitRemoteBranchPickerDialog(vm, dialog, currentRemote, currentBranch),
            new RelaxKonOS.Core.Primitives.Size(460, 320));
}
