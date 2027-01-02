using RelaxKonOS.App.ProxyManager;
using IServerProxy = RelaxKonOS.AppSDK.IServerProxy;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Apps.Proxy;
using RelaxKonOS.App.ProxyManager.Views;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.Workspace.SystemStyles;

/// <summary>
/// Renders the real proxy workspace from a local fixture and checks the two things a screenshot
/// cannot prove on its own: that every page keeps its navigation state, and that the text roles this
/// workspace relies on clear 4.5:1 in the resolved palette. The screenshots are the visual record.
/// </summary>
internal static class ProxyWorkspaceChecks
{
    public static void Run(ShellSettings settings, LocalizationService localization)
    {
        var original = settings.ToPreferences();
        try
        {
            VerifyTextRoleContrast();
            CheckConnectionIdentity(localization);
            CheckLogReads(localization);
            CheckGroupSelection(localization);
            CheckSettingsDialog(localization);
            CheckSettingsRefresh(localization);
            CheckSubscriptionTarget(localization);
            CheckContentSearch(localization);
            var directory = Path.Combine(AppContext.BaseDirectory, "preview-qa", "proxy-manager");
            Directory.CreateDirectory(directory);

            foreach (var dark in new[] { false, true })
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.SystemStyleId = SystemStyleIds.WindowsLike;
                settings.Appearance = settings.Appearance with { Mode = dark ? ThemeKind.Dark : ThemeKind.Light };
                settings.Language = language;
                Pump();
                var suffix = $"{language}-{(dark ? "dark" : "light")}";
                CheckUninstallPicker(directory, suffix, localization);

                // A fresh workspace per appearance: a window reused across a theme switch can capture
                // its own re-layout, which says nothing about what a user sees.
                const string proxyHost = "gateway.production-long-hostname.example.invalid";
                var model = new ProxyManagerViewModel(new ProxyRepositoryFixture { ProxyHost = proxyHost }, (key, fallback) => ProxyManagerLocalization.Resolve(localization, key, fallback), canManage: true, canManageTun: true);
                model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Check(model.Runtime?.State == ProxyRuntimeState.Running, "The fixture runtime is running, so the overview renders the live state.");
                Check(model.Groups.Count == 2 && model.Subscriptions.Count == 3 && model.Connections.Count == 4, "The fixture exposes groups, subscriptions, connections and logs.");
                model.Groups[0].IsExpanded = true;

                var workspace = new ProxyManagerWorkspace(model);
                var window = new Window { Width = 1180, Height = 760, Content = workspace };
                window.Show();
                Pump();
                Pump();

                foreach (var (section, page, name) in Pages())
                {
                    Select(workspace, section);
                    Pump();
                    Check(ReferenceEquals(workspace.FindControl<ContentControl>("ContentHost")!.Content?.GetType(), page),
                        $"{section}: navigation did not create {page.Name}.");
                    CheckLocalized(workspace, $"{section}/{suffix}");
                    Capture(directory, $"proxy-{name}-{suffix}", window);
                }

                // The overview is a scrolling page; the tall frame is the one that shows all of it.
                window.Height = 1120;
                Pump();
                Select(workspace, "overview");
                Pump();
                Check(CardPairs(workspace).All(pair => pair.ColumnDefinitions.Count == 2),
                    "A wide page keeps the card pairs side by side.");
                Capture(directory, $"proxy-overview-tall-{suffix}", window);

                // The narrow layout drops the rail for a menu; the page itself must keep its width.
                window.Height = 760;
                window.Width = 420;
                Pump();
                Select(workspace, "overview");
                Pump();
                var menu = workspace.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "CompactWorkspaceMenu");
                Check(menu.IsVisible && workspace.Bounds.Width > 300, "A narrow workspace uses the compact page menu instead of clipping the page.");
                menu.Flyout!.ShowAt(menu);
                Pump();
                var pages = ((MenuFlyout)menu.Flyout).Items.OfType<MenuItem>().ToArray();
                Check(pages.Length == 6 && pages.All(item => item.Header is string { Length: > 0 }),
                    "The compact menu still lists every page by its localized label after the rail gained icons.");
                ((MenuFlyout)menu.Flyout).Hide();
                Pump();
                Check(CardPairs(workspace).All(pair => pair.ColumnDefinitions.Count == 1 && pair.RowDefinitions.Count == 2),
                    "A narrow page stacks its card pairs into one column instead of crushing two cards.");
                Capture(directory, $"proxy-overview-compact-{suffix}", window);

                var hero = workspace.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "OverviewHero");
                window.Width = 850;
                Pump();
                Check(hero.ColumnDefinitions.Count == 2 && CardPairs(workspace).All(pair => pair.ColumnDefinitions.Count == 1),
                    $"The runtime control moves beside the facts before card pairs split. Width {hero.Bounds.Width}, columns {hero.ColumnDefinitions.Count}.");
                window.Width = 320;
                Pump();
                Check(hero.ColumnDefinitions.Count == 1, "The runtime control stacks again on a small window.");
                void CheckAddress(Control root, int count)
                {
                    var address = $"http://{proxyHost}:7890";
                    var fields = root.GetVisualDescendants().OfType<SelectableTextBlock>()
                        .Where(field => field.IsEffectivelyVisible && field.Text == address).ToArray();
                    Check(fields.Length == count && fields.All(field => field.Bounds.Width > 0 &&
                        field.TextLayout.Width <= field.Bounds.Width + 1 && field.TextLayout.Height <= field.Bounds.Height + 1 &&
                        field.TextLayout.TextLines.All(line => !line.HasCollapsed)),
                        $"Expected {count} selectable, complete saved addresses in {root.GetType().Name} ({suffix}), found {fields.Length}.");
                    foreach (var field in fields)
                    {
                        var owner = (Window)TopLevel.GetTopLevel(field)!;
                        owner.Clipboard!.ClearAsync().GetAwaiter().GetResult();
                        Check(field.Focus(), "The saved endpoint is keyboard accessible.");
                        owner.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                        owner.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                        owner.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
                        owner.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
                        Pump();
                        Check(owner.Clipboard.TryGetTextAsync().GetAwaiter().GetResult() == address,
                            "Copy preserves the entire saved endpoint without visual line breaks.");
                    }
                }
                Capture(directory, $"proxy-overview-small-{suffix}", window);
                CheckAddress(workspace, 2);
                Select(workspace, "settings");
                Pump();
                var form = workspace.GetVisualDescendants().OfType<ProxySettingsView>().Single();
                CheckAddress(form, 1);
                form.FindControl<ScrollViewer>("FormScroll")!.ScrollToEnd();
                Pump();
                Capture(directory, $"proxy-settings-small-{suffix}", window);
                Select(workspace, "profiles");
                Pump();
                CheckLocalized(workspace, $"subscriptions-small/{suffix}");
                Capture(directory, $"proxy-subscriptions-small-{suffix}", window);
                Select(workspace, "proxies");
                model.IsLatencyTestTargetVisible = true;
                model.Groups[0].Nodes[1].SetDelay(null, true);
                Check(model.Groups[0].TypeLabel == model.Labels("proxy.group_type.select") &&
                    model.Groups[0].Nodes[1].DelayText == model.Labels("proxy.delay_timeout"),
                    "The group type and timeout label use the active language.");
                Pump();
                var groups = workspace.GetVisualDescendants().OfType<ProxyGroupsView>().Single();
                var target = groups.GetVisualDescendants().OfType<TextBox>().First(box => box.IsEffectivelyVisible);
                var nodeButtons = groups.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("node-tile")
                    && button.IsEffectivelyVisible).ToArray();
                Check(target.Bounds.Width > 130 && nodeButtons.Length == 6 &&
                    nodeButtons.All(button => button.TranslatePoint(default, groups)!.Value.X + button.Bounds.Width <= groups.Bounds.Width),
                    "Compact group actions and node buttons fit at 320 DIP.");
                Capture(directory, $"proxy-groups-compact-{suffix}", window);
                model.IsLatencyTestTargetVisible = false;
                window.Width = 420;
                Pump();

                Select(workspace, "connections");
                Pump();
                var connectionPage = workspace.GetVisualDescendants().OfType<ProxyConnectionsView>().Single();
                var table = connectionPage.FindControl<DataGrid>("ConnectionGrid")!;
                connectionPage.FindControl<CheckBox>("AutoRefresh")!.IsChecked = false;
                table.SelectedIndex = 1;
                Pump();
                Check(!model.AutoRefreshConnections && model.SelectedConnection?.Id == "2",
                    "Pausing refresh preserves access to the selected connection.");
                var changes = 0;
                model.Connections.CollectionChanged += (_, _) => changes++;
                model.RefreshConnectionsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Pump();
                Check(changes == 0 && table.SelectedIndex == 1 && connectionPage.FindControl<Button>("CloseConnection")!.IsEffectivelyVisible,
                    "Manual refresh keeps identical rows and their selection intact.");
                Capture(directory, $"proxy-connections-compact-{suffix}", window);
                Select(workspace, "logs");
                Pump();
                var logs = workspace.GetVisualDescendants().OfType<ProxyLogsView>().Single();
                var search = logs.FindControl<TextBox>("FilterInput")!;
                var entries = logs.FindControl<DataGrid>("LogGrid")!;
                Check(!entries.Columns[2].IsVisible, "The compact log detail carries the full timestamp.");
                entries.Focus();
                window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
                window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
                Pump();
                Check(search.IsFocused, "Ctrl+F focuses the log filter.");
                search.Text = "WARN";
                Pump();
                entries.SelectedIndex = 0;
                Pump();
                Check(model.VisibleLogs.Count == 1 && logs.FindControl<SelectableTextBlock>("LogMessage")!.Text == model.Logs[1].Message,
                    "The level filter exposes the selected message in full.");
                Capture(directory, $"proxy-logs-compact-{suffix}", window);
                search.Focus();
                search.CaretIndex = 2;
                model.NavigateCommand.Execute("connections");
                Pump();
                Check(workspace.FindControl<Button>("ConnectionsButton")!.Classes.Contains("nav-selected")
                    && !workspace.FindControl<Button>("OverviewButton")!.Classes.Contains("nav-selected"),
                    "Programmatic navigation selects the actual connections page.");
                model.NavigateCommand.Execute("connections");
                Pump();
                window.KeyPress(Key.Left, RawInputModifiers.Alt, PhysicalKey.ArrowLeft, null);
                window.KeyRelease(Key.Left, RawInputModifiers.Alt, PhysicalKey.ArrowLeft, null);
                Pump();
                Check(workspace.FindControl<Button>("LogsButton")!.Classes.Contains("nav-selected")
                    && search.IsFocused && search.CaretIndex == 2 && model.LogFilter == "WARN" && model.HasSelectedLog,
                    "Back restores the log filter, caret, selection and focus after repeated navigation.");
                model.NavigateCommand.Execute("unknown");
                Pump();
                Check(workspace.FindControl<ContentControl>("ContentHost")!.Content == logs,
                    "Unknown destinations do not reset the current page.");
                search.Text = "unmatched-entry";
                Pump();
                Check(model.LogStatus.Resolve() == model.Labels("proxy.logs_no_match") && !model.HasSelectedLog,
                    "A hidden message is removed from the detail panel.");
                search.Focus();
                window.KeyPress(Key.Escape, default, PhysicalKey.Escape, null);
                window.KeyRelease(Key.Escape, default, PhysicalKey.Escape, null);
                Pump();
                Check(model.VisibleLogs.Count == 5, "Escape clears the filter without reloading.");
                Select(workspace, "settings");
                Pump();
                Capture(directory, $"proxy-settings-compact-{suffix}", window);
                Select(workspace, "overview");
                Pump();

                Select(workspace, "settings");
                Pump();
                Check(workspace.FindControl<Button>("SettingsButton")!.Classes.Contains("nav-selected")
                    && !workspace.FindControl<Button>("OverviewButton")!.Classes.Contains("nav-selected"),
                    "Only the current page carries the selected navigation state.");
                window.Close();
                Pump();


                foreach (var tun in new[] { false, true })
                {
                    // The footer handle is only dereferenced by the save/cancel commands, which this
                    // render does not invoke; the view itself renders from the view model alone.
                    var dialogModel = new ProxyManagerViewModel(new ProxyRepositoryFixture { ProxyHost = proxyHost }, (key, fallback) => ProxyManagerLocalization.Resolve(localization, key, fallback), canManage: true, canManageTun: true);
                    dialogModel.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                    dialogModel.SelectNetworkSettingsPageForDialog(tun);
                    var dialogWindow = new Window { Width = 600, Height = tun ? 700 : 650, Content = new ProxyNetworkSettingsDialogView(dialogModel, null, () => Task.FromResult(false)) };
                    dialogWindow.Show();
                    Pump();
                    Pump();
                    CheckLocalized(dialogWindow, $"network-settings/{suffix}");
                    Capture(directory, $"proxy-network-settings-{(tun ? "tun" : "system")}-{suffix}", dialogWindow);
                    dialogWindow.Width = 320;
                    dialogWindow.Height = 340;
                    Pump();
                    var dialogPage = (ProxyNetworkSettingsDialogView)dialogWindow.Content!;
                    var save = dialogPage.FindControl<Button>("SaveButton")!;
                    Check(!save.IsEnabled && save.TranslatePoint(default, dialogPage)!.Value.Y + save.Bounds.Height <= 340 &&
                        dialogPage.FindControl<ScrollViewer>("FormScroll")!.Bounds.Height > 150,
                        "A compact settings dialog keeps its footer visible and unchanged drafts cannot save.");
                    Capture(directory, $"proxy-network-compact-{(tun ? "tun" : "system")}-{suffix}", dialogWindow);
                    if (!tun) CheckAddress(dialogPage, 1);
                    dialogWindow.Close();
                    Pump();
                }
            }

            Console.WriteLine($"Proxy workspace checks passed; screenshots in {directory}.");
        }
        finally
        {
            settings.Apply(original);
            Pump();
        }
    }

    private static void CheckUninstallPicker(string directory, string suffix, LocalizationService localization)
    {
        string Label(string key) => ProxyManagerLocalization.Resolve(localization, key, key);
        var items = Enumerable.Range(0, 17).Select(i =>
            new ProxyUninstallItem(Guid.NewGuid(), $"Fixture {i + 1}", i % 3 == 0 ? null : Guid.NewGuid(),
                i % 3 == 2, i % 3 == 0 ? 4L : null)).ToArray();
        ProxyUninstallItem[]? submitted = null;
        var panel = ProxyUninstallDialogs.Picker(items, Label, () => true, rows => submitted = rows, () => { });
        var window = new Window { Width = 520, Height = 430, Content = panel };
        try
        {
            window.Show();
            Pump();
            CheckLocalized(panel, $"proxy-uninstall/{suffix}");
            var boxes = panel.GetVisualDescendants().OfType<CheckBox>().ToArray();
            var next = panel.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary"));
            Check(boxes.Length == 17 && !next.IsEnabled, "No proxy records can be preselected.");
            boxes[2].IsChecked = true;
            boxes[0].IsChecked = true;
            Pump();
            Check(((TextBlock)boxes[0].Content!).Text!.StartsWith("2. ", StringComparison.Ordinal) &&
                ((TextBlock)boxes[2].Content!).Text!.StartsWith("1. ", StringComparison.Ordinal), "Missing removal order.");
            Capture(directory, $"proxy-uninstall-{suffix}", window);
            foreach (var box in boxes) box.IsChecked = true;
            Check(!next.IsEnabled, "More than sixteen approvals accepted.");
            boxes[1].IsChecked = false;
            Check(next.IsEnabled, "Sixteen approvals should be allowed.");
            next.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(submitted is { Length: 16 } && submitted[0] == items[2] && submitted[1] == items[0] &&
                !submitted.Contains(items[1]), "Proxy approval order changed.");
        }
        finally { window.Close(); }
        Console.WriteLine($"PASS proxy uninstall picker {suffix}, no defaults, sixteen item limit and explicit order.");
    }

    private static void CheckContentSearch(LocalizationService localization)
    {
        var model = new ProxyManagerViewModel(new ProxyRepositoryFixture(),
            (key, fallback) => ProxyManagerLocalization.Resolve(localization, key, fallback), canManage: false, canManageTun: false);
        model.StartAsync().GetAwaiter().GetResult();
        var manager = new RelaxKonOS.WindowManager.WindowManager();
        var canvas = new Canvas { Width = 1000, Height = 820 };
        manager.Attach(canvas);
        var host = new Window { Width = 1000, Height = 820, Content = canvas };
        host.Show();
        var owner = manager.Create(new RelaxKonOS.WindowManager.WindowCreateOptions(new("test.proxy"), "Proxy", new TextBlock(),
            new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 700)));
        try
        {
            RelaxKonOS.WindowManager.ModalDialog<bool>? handle = null;
            ProxySubscriptionContentDialogView? page = null;
            model.ShowRuntimeSubscriptionWindowAsync = () => manager.ShowDialogAsync<bool>(owner, "Subscription", dialog =>
            {
                handle = dialog;
                return page = new ProxySubscriptionContentDialogView(model, dialog);
            });
            var viewing = model.ViewRuntimeSubscriptionsCommand.ExecuteAsync(null);
            Pump();
            var query = page!.FindControl<TextBox>("Query")!;
            var document = page.FindControl<TextBox>("Document")!;
            void Click(string name) => page.FindControl<Button>(name)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            query.Text = "M";
            Pump();
            Check(document.IsReadOnly && document.SelectedText == "m" && document.SelectionStart == 0, "Find selects the first match without editing the configuration.");
            Click("Previous");
            Check(document.SelectionStart > 0 && document.SelectedText == "m", "Previous wraps to the last match.");
            Click("Next");
            Check(document.SelectionStart == 0, "Next wraps to the first match.");
            query.Text = "not present";
            Pump();
            Check(page.FindControl<TextBlock>("NoMatch")!.IsVisible && !page.FindControl<Button>("Next")!.IsEnabled, "Missing text clears navigation.");
            handle!.Cancel();
            Pump();
            Check(viewing.IsCompletedSuccessfully && model.RuntimeSubscriptionText.Length == 0, "Dialog cancellation clears the subscription text.");
            viewing = model.ViewRuntimeSubscriptionsCommand.ExecuteAsync(null);
            Pump();
            model.InvalidateSession();
            Pump();
            Check(string.IsNullOrEmpty(page.FindControl<TextBox>("Document")!.Text), "Session invalidation clears an open viewer.");
            handle!.Cancel();
            Pump();
        }
        finally
        {
            manager.ForceClose(owner);
            host.Close();
            Pump();
        }
    }

    private static void CheckSubscriptionTarget(LocalizationService localization)
    {
        var repository = new ProxyRepositoryFixture();
        var model = new ProxyManagerViewModel(repository, (key, fallback) => ProxyManagerLocalization.Resolve(localization, key, fallback), canManage: true, canManageTun: true);
        model.StartAsync().GetAwaiter().GetResult();
        var active = model.ActiveSubscription!;
        model.ActivateSubscriptionCommand.ExecuteAsync(model.Subscriptions[1]).GetAwaiter().GetResult();
        model.ViewRuntimeSubscriptionsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(repository.ContentRequested == active.Id, "An unconfirmed switch cannot redirect the active subscription viewer.");
        model.SubscriptionLink = "https://example.test/feed";
        model.RequestSystemProxySubscriptionDownloadAsync = () =>
        {
            model.SubscriptionLink = "https://example.test/next";
            return Task.FromResult(false);
        };
        model.ImportSubscriptionCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(repository.ImportedUrl == "https://example.test/feed" && model.SubscriptionLink.EndsWith("/next", StringComparison.Ordinal)
            && model.Subscriptions.Count == 3, "Import uses its original URL, keeps a newer draft and reconciles repeated IDs.");
        byte[]? saved = null;
        model.SaveSubscriptionFileAsync = backup => { saved = backup.Data; return Task.FromResult(true); };
        model.BackupSubscriptionCommand.ExecuteAsync(active).GetAwaiter().GetResult();
        Check(saved?.SequenceEqual(DefinitionEnvelopeFixture.Subscription) == true, "Backup writes only encrypted bytes.");
        model.OpenSubscriptionFileAsync = () => Task.FromResult<byte[]?>(new byte[ProxySubscriptionBackup.MaximumBytes + 1]);
        model.ConfirmSubscriptionRestoreAsync = () => Task.FromResult<string?>("https://example.test/new");
        void Restore() => model.RestoreSubscriptionCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Restore();
        var prompts = 0;
        model.ConfirmSubscriptionRestoreAsync = () => { prompts++; return Task.FromResult<string?>(null); };
        foreach (var wrong in new[] { DefinitionEnvelopeFixture.Guardian, DefinitionEnvelopeFixture.Create("mihomo.subscription", 1) })
        {
            model.OpenSubscriptionFileAsync = () => Task.FromResult<byte[]?>(wrong);
            Restore();
        }
        Check(prompts == 0, "Wrong subscription files rejected before asking for the source URL.");
        model.OpenSubscriptionFileAsync = () => Task.FromResult(saved);
        model.ConfirmSubscriptionRestoreAsync = () => Task.FromResult<string?>(null);
        Restore();
        model.ConfirmSubscriptionRestoreAsync = () => Task.FromResult<string?>("http://example.test/new");
        Restore();
        Check(repository.RestoreCalls == 0, "Oversize, cancellation and HTTP links never dispatch.");
        model.ConfirmSubscriptionRestoreAsync = () => Task.FromResult<string?>("https://example.test/new");
        Restore();
        Check(repository.RestoreCalls == 1 && model.Subscriptions.Count == 4 && model.ActiveSubscription == active
            && model.Subscriptions.Last() is { IsActive: false, LastUpdatedAt: null }, "Restore creates an inactive subscription.");
        foreach (var code in new[] { ProxyProblemCodes.SubscriptionAuditUnavailable, ProxyProblemCodes.SubscriptionRestoreAuditIncomplete })
        {
            repository.RestoreProblem = code;
            Restore();
            Check(model.StatusText.Resolve() == model.Labels(code.Replace("proxy.", "proxy.problem.")) &&
                model.Subscriptions.Count == 4 && !model.IsBusy, "Audit status must distinguish an already committed import.");
        }
        repository.RestoreProblem = null;
        model.ConfirmSubscriptionRestoreAsync = () => { model.SetPermissions(false, false); return Task.FromResult<string?>("https://example.test/new"); };
        Restore();
        Check(repository.RestoreCalls == 3 && !model.BackupSubscriptionCommand.CanExecute(active), "Revocation stops restore.");
        model.SetPermissions(true, true);
        var restored = model.Subscriptions.Last();
        void Remove() => model.RemoveSubscriptionCommand.ExecuteAsync(restored).GetAwaiter().GetResult();
        Check(!model.RemoveSubscriptionCommand.CanExecute(active), "active removal enabled");
        model.ConfirmSubscriptionRemovalAsync = _ => Task.FromResult(true);
        Remove();
        Check(repository.ApplyCalls == 0, "wrong profile permitted");
        repository.RestoredProfile = restored.ProfileId;
        model.ConfirmSubscriptionRemovalAsync = _ => Task.FromResult(false);
        Remove();
        model.ConfirmSubscriptionRemovalAsync = _ => { model.SetPermissions(false, false); return Task.FromResult(true); };
        Remove();
        Check(repository.ApplyCalls == 0, "cancel or revocation allowed dispatch");
        model.SetPermissions(true, true);
        model.ConfirmSubscriptionRemovalAsync = plan => Task.FromResult(!plan.ProfileMissing);
        repository.LoseResponse = true;
        repository.WrongReceipt = true;
        Remove();
        Check(repository.ApplyCalls == 1 && model.Subscriptions.Contains(restored) &&
            !model.StatusText.Resolve().Contains("sensitive"), "unverified receipt, leaked error or replay");
        repository.WrongReceipt = false;
        Remove();
        Check(repository.ApplyCalls == 2 && !model.Subscriptions.Contains(restored) && model.ActiveSubscription == active,
            "lost response must use the receipt without resubmission");
        repository.LoseResponse = false;
        model.CheckOrphansCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        model.ConfirmSubscriptionRemovalAsync = plan => Task.FromResult(plan.ProfileMissing);
        model.RemoveOrphanCommand.ExecuteAsync(model.OrphanedSubscriptions.Single()).GetAwaiter().GetResult();
        Check(repository.ApplyCalls == 3 && model.OrphanedSubscriptions.Count == 0 &&
            model.Subscriptions.Count == 3 && model.ActiveSubscription == active, "orphan removal affected linked profiles");
        var draft = new ProxyProfileDto(restored.ProfileId, "Draft", "mihomo", false, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        model.Profiles.Add(draft);
        void Prepare() => model.PrepareUninstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        var shown = 0;
        model.OrphanedSubscriptions.Add(repository.Orphan);
        model.SelectUninstallAsync = options =>
        {
            if (options.Any(o => o.Id == active.Id)) throw new InvalidOperationException("Active subscription selected.");
            return Task.FromResult<ProxyUninstallItem[]?>([
                options.Single(o => o.Id == repository.Orphan.SubscriptionId && o.Missing),
                options.Single(o => o.Id == draft.Id && o.IsProfile)]);
        };
        model.ShowAuthorizationsAsync = grants =>
        {
            var panel = ProxyUninstallDialogs.Codes(grants, model.Labels, () => true, () => { });
            var window = new Window { Width = 610, Height = 472, Content = panel };
            window.Show();
            try
            {
                window.UpdateLayout();
                var reveal = panel.GetVisualDescendants().OfType<CheckBox>().Single();
                var code = panel.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                Check(grants.Length == 2 && grants[0].RecordId == repository.Orphan.SubscriptionId &&
                    grants[1].RecordId == draft.Id && !code.IsVisible && string.IsNullOrEmpty(code.Text),
                    "Approvals must start hidden, in selection order.");
                reveal.IsChecked = true;
                Check(code.IsVisible && code.Text == string.Join(",", grants.Select(g => g.AuthorizationId)), "Wrong approval text.");
                window.Content = null;
                Check(string.IsNullOrEmpty(code.Text), "Detached proxy approval still visible.");
                shown++;
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        };
        model.ConfirmUninstallAsync = _ => Task.FromResult(false);
        Prepare();
        model.ConfirmUninstallAsync = _ => { model.SetPermissions(false, false); return Task.FromResult(true); };
        Prepare();
        Check(repository.Issued == 0 && shown == 0, "Cancelled or revoked proxy approval.");
        model.SetPermissions(true, true);
        Check(model.OrphanedSubscriptions.Count == 0, "Revocation must clear orphaned rows.");
        model.CheckOrphansCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        model.ConfirmUninstallAsync = _ => Task.FromResult(true);
        repository.WrongGrant = true;
        Prepare();
        Check(shown == 0 && repository.Issued == 2 && repository.Revoked == 2, $"Malformed grant issued={repository.Issued}, revoked={repository.Revoked}, shown={shown}.");
        repository.WrongGrant = false;
        Prepare();
        Check(shown == 1 && repository.Issued == 4 && repository.Revoked == 4 && !model.IsBusy &&
            model.Profiles.Contains(draft) && model.OrphanedSubscriptions.Count == 1 && repository.ApplyCalls == 3,
            "Proxy uninstall authorization must keep both records and revoke on close.");
        model.OrphanedSubscriptions.Clear();
        Console.WriteLine("PASS proxy uninstall selection, permission loss, malformed batch, hidden codes, detach and revocation.");
        void RemoveDraft() => model.RemoveProfileCommand.ExecuteAsync(draft).GetAwaiter().GetResult();
        model.ConfirmProfileRemovalAsync = _ => Task.FromResult(false);
        RemoveDraft();
        model.ConfirmProfileRemovalAsync = _ => { model.SetPermissions(false, false); return Task.FromResult(true); };
        RemoveDraft();
        Check(repository.ProfileRemovals == 0, "Cancelled or revoked profile removal.");
        model.SetPermissions(true, true);
        model.ConfirmProfileRemovalAsync = _ => Task.FromResult(true);
        repository.WrongReceipt = true;
        RemoveDraft();
        Check(repository.ProfileRemovals == 1 && model.Profiles.Contains(draft), "wrong revision or profile replay");
        repository.WrongReceipt = false;
        RemoveDraft();
        Check(repository.ProfileRemovals == 2 && !model.Profiles.Contains(draft) && model.ActiveSubscription == active,
            "missing profile receipt reconciliation");
        model.Subscriptions.Remove(active);
        Check(!model.ViewRuntimeSubscriptionsCommand.CanExecute(null), "The viewer never substitutes an inactive subscription.");
    }

    private static void CheckSettingsRefresh(LocalizationService localization)
    {
        var repository = new ProxyRepositoryFixture();
        var model = new ProxyManagerViewModel(repository, (key, fallback) => ProxyManagerLocalization.Resolve(localization, key, fallback),
            canManage: true, canManageTun: true);
        model.StartAsync().GetAwaiter().GetResult();
        Check(!model.SaveSettingsCommand.CanExecute(null), "An unchanged form cannot be submitted.");
        model.MixedPort = 8989;
        repository.ServerLogLevel = "debug";
        model.StartAsync().GetAwaiter().GetResult();
        Check(model.MixedPort == 8989 && model.LogLevel == "debug" && model.SavedPort == "7890" && model.SystemProxyEndpoint == "http://127.0.0.1:7890", "Refresh preserves local changes and picks up untouched server fields.");
        repository.Write = Task.FromException(new HttpRequestException("offline"));
        model.ToggleSystemProxyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(repository.LastWrite is { MixedPort: 7890, SystemProxyEnabled: false } && model.SystemProxyEnabled && model.MixedPort == 8989,
            "A failed immediate switch rolls back without submitting pending edits.");
        repository.Write = Task.CompletedTask;
        repository.FailSettingsRead = true;
        model.SelectNetworkSettingsPageForDialog(true);
        model.TunMtu = 1400;
        Check(model.SaveNetworkSettingsAsync().GetAwaiter().GetResult() && repository.LastWrite is { MixedPort: 7890, Tun.Mtu: 1400 }
            && model.MixedPort == 8989 && model.SaveSettingsCommand.CanExecute(null), "A dialog write saves only its own fields and preserves the form across a failed refresh.");
        model.MixedPort = 7890;
        Check(!model.SaveSettingsCommand.CanExecute(null), "Reverting the last form edit clears the dirty state.");
    }

    private static void CheckSettingsDialog(LocalizationService localization)
    {
        foreach (var tun in new[] { false, true })
        {
            var repository = new ProxyRepositoryFixture();
            var model = new ProxyManagerViewModel(repository, (key, fallback) => ProxyManagerLocalization.Resolve(localization, key, fallback),
                canManage: true, canManageTun: true);
            model.StartAsync().GetAwaiter().GetResult();
            model.SelectNetworkSettingsPageForDialog(tun);
            var initial = model.Settings;
            var manager = new RelaxKonOS.WindowManager.WindowManager();
            var canvas = new Canvas { Width = 1000, Height = 820 };
            manager.Attach(canvas);
            var host = new Window { Width = 1000, Height = 820, Content = canvas };
            host.Show();
            var owner = manager.Create(new RelaxKonOS.WindowManager.WindowCreateOptions(new("test.proxy"), "Proxy", new TextBlock(),
                new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 700)));
            var discard = false;
            var prompts = 0;
            RelaxKonOS.WindowManager.ModalDialog<bool>? handle = null;
            ProxyNetworkSettingsDialogView? page = null;
            Task<bool> Open() => manager.ShowDialogAsync<bool>(owner, "Settings", dialog =>
            {
                handle = dialog;
                return page = new ProxyNetworkSettingsDialogView(model, dialog, () => { prompts++; return Task.FromResult(discard); });
            });
            void Edit()
            {
                if (tun) model.TunMtu = 1400;
                else model.SystemProxyGuardEnabled = true;
                Pump();
            }
            try
            {
                var result = Open();
                Pump();
                Edit();
                var draft = model.Settings;
                handle!.Cancel();
                Check(prompts == 1 && !result.IsCompleted && draft != initial && model.Settings == draft,
                    "Keeping network settings retains the edited values.");
                discard = true;
                manager.Close(handle.Window!);
                Pump();
                Check(prompts == 2 && result.IsCompleted && model.Settings == initial && repository.Writes == 0,
                    "Closing and discarding restores the original network settings without a write.");
                result = Open();
                Pump();
                Edit();
                var save = page!.FindControl<Button>("SaveButton")!;
                void Submit() => save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                repository.Write = Task.FromException(new InvalidOperationException("refused"));
                Submit();
                Pump();
                Check(repository.Writes == 1 && !result.IsCompleted && model.Settings == draft && save.IsEnabled &&
                    page.FindControl<ScrollViewer>("SaveError")!.IsVisible, "A refused save keeps the editor and exposes a retry.");
                var pending = new TaskCompletionSource();
                repository.Write = pending.Task;
                Submit();
                Submit();
                handle!.Cancel();
                Check(repository.Writes == 2 && !result.IsCompleted && !save.IsEnabled && prompts == 2,
                    "A pending write prevents duplicate saves and cancellation.");
                repository.FailSettingsRead = true;
                pending.SetResult();
                Pump();
                Check(result.IsCompletedSuccessfully && result.Result && repository.Writes == 2,
                    "An accepted settings write closes even if the follow-up read fails.");
            }
            finally
            {
                manager.ForceClose(owner);
                host.Close();
                Pump();
            }
        }
    }

    private static void CheckGroupSelection(LocalizationService localization)
    {
        var repository = new ProxyRepositoryFixture();
        var model = new ProxyManagerViewModel(repository, (key, fallback) => ProxyManagerLocalization.Resolve(localization, key, fallback),
            canManage: true, canManageTun: false);
        model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        var first = model.Groups[0];
        var other = model.Groups[1];
        var original = first.Nodes[0];
        var target = first.Nodes[1];
        repository.Selection = Task.FromException(new HttpRequestException("refused"));
        model.SelectedOverviewProxyNode = target;
        Check(first.Selected == original.Name && model.SelectedOverviewProxyNode == original && model.SelectedProxy == original.Name,
            "Rejected selections restore the last confirmed node in the group and overview.");
        var pending = new TaskCompletionSource();
        repository.Selection = pending.Task;
        var change = model.SelectProxyNodeCommand.ExecuteAsync(target);
        model.SelectedGroup = other;
        var previous = other.Selected;
        pending.SetResult();
        Pump();
        Check(change.IsCompletedSuccessfully && first.Selected == target.Name && other.Selected == previous &&
            model.SelectedOverviewProxyNode == target, "The receipt updates only the group submitted.");
        model.SetPermissions(false, false);
        model.SelectedOverviewProxyNode = original;
        Check(model.SelectedOverviewProxyNode == target && repository.SelectionCalls == 2,
            "A read-only overview cannot submit a new node.");
        model.SetPermissions(true, false);
        var late = new TaskCompletionSource();
        repository.Selection = late.Task;
        change = model.SelectProxyNodeCommand.ExecuteAsync(original);
        model.InvalidateSession();
        late.SetResult();
        Pump();
        Check(change.IsCompletedSuccessfully && first.Selected == target.Name && model.SelectedOverviewProxyNode is null &&
            model.Groups.Count == 0, "Session invalidation discards a late selection receipt.");
    }

    private static void CheckLogReads(LocalizationService localization)
    {
        var repository = new ProxyRepositoryFixture();
        var model = new ProxyManagerViewModel(repository, (key, fallback) => ProxyManagerLocalization.Resolve(localization, key, fallback),
            canManage: false, canManageTun: false);
        void Read() => model.LoadLogsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Read();
        model.LogFilter = "DNS";
        model.SelectedLog = model.VisibleLogs.Single();
        Read();
        Check(model.SelectedLog == model.Logs[1] && model.Overview is null && model.Settings is null,
            "Refreshing logs preserves the filter and does not load profiles or settings.");
        repository.LogRead = Task.FromException<IReadOnlyList<ProxyLogEntryDto>>(new HttpRequestException("offline"));
        Read();
        Check(model.VisibleLogs.Count == 0 && !model.HasSelectedLog && model.LogStatus.Resolve() == model.Labels("proxy.logs_failed"),
            "Log failure is visible and removes old details.");
        repository.LogRead = Task.FromResult<IReadOnlyList<ProxyLogEntryDto>>([]);
        Read();
        Check(model.LogStatus.Resolve() == model.Labels("proxy.logs_empty"), "Empty logs differ from unavailable logs.");
        var late = new TaskCompletionSource<IReadOnlyList<ProxyLogEntryDto>>();
        repository.LogRead = late.Task;
        var read = model.LoadLogsCommand.ExecuteAsync(null);
        model.InvalidateSession();
        late.SetResult([new(DateTimeOffset.UtcNow, "info", "late")]);
        Pump();
        Check(read.IsCompletedSuccessfully && model.Logs.Count == 0 && model.LogFilter.Length == 0 &&
            !model.LoadLogsCommand.CanExecute(null), "Expired sessions cannot restore filtered logs.");
    }

    private static void CheckConnectionIdentity(LocalizationService localization)
    {
        var repository = new ProxyRepositoryFixture();
        var model = new ProxyManagerViewModel(repository, (key, fallback) => ProxyManagerLocalization.Resolve(localization, key, fallback),
            canManage: true, canManageTun: false);
        model.RefreshConnectionsAsync().GetAwaiter().GetResult();
        var original = model.Connections[0];
        var other = model.Connections[1];
        model.SelectedConnection = original;
        var reused = original with { StartedAt = original.StartedAt.AddMinutes(2) };
        repository.ConnectionRead = Task.FromResult<IReadOnlyList<ProxyConnectionDto>>([reused, other]);
        model.CloseConnectionCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(repository.Closed.Count == 0 && model.SelectedConnection is null && model.Connections[0] == reused,
            "A reused ID is never closed as the previous connection.");
        model.SelectedConnection = reused;
        var pending = new TaskCompletionSource<IReadOnlyList<ProxyConnectionDto>>();
        repository.ConnectionRead = pending.Task;
        var close = model.CloseConnectionCommand.ExecuteAsync(null);
        model.SelectedConnection = other;
        pending.SetResult([other, reused]);
        Pump();
        Check(close.IsCompletedSuccessfully && repository.Closed.Count == 0 && model.SelectedConnection == other,
            "A change of selection while verifying the target cancels the close.");
        model.CloseConnectionCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(repository.Closed.SequenceEqual([other.Id]) && model.Connections.SequenceEqual([reused]) && model.SelectedConnection is null,
            "A verified close removes only the requested connection.");
        model.SelectedConnection = reused;
        repository.ConnectionRead = Task.FromException<IReadOnlyList<ProxyConnectionDto>>(new UnauthorizedAccessException());
        model.RefreshConnectionsAsync().GetAwaiter().GetResult();
        Check(model.Connections.Count == 0 && model.SelectedConnection is null, "Access denial clears the table.");
        repository.ConnectionRead = Task.FromResult<IReadOnlyList<ProxyConnectionDto>>([reused]);
        model.RefreshConnectionsAsync().GetAwaiter().GetResult();
        model.SelectedConnection = reused;
        var late = new TaskCompletionSource<IReadOnlyList<ProxyConnectionDto>>();
        repository.ConnectionRead = late.Task;
        close = model.CloseConnectionCommand.ExecuteAsync(null);
        model.InvalidateSession();
        late.SetResult([reused]);
        Pump();
        Check(close.IsCompletedSuccessfully && repository.Closed.Count == 1 && model.Connections.Count == 0,
            "A late read cannot close a connection or restore rows after session invalidation.");
    }

    private static IEnumerable<(string Section, Type Page, string Name)> Pages() =>
    [
        ("overview", typeof(ProxyOverviewView), "overview"),
        ("profiles", typeof(ProxyProfilesView), "subscriptions"),
        ("proxies", typeof(ProxyGroupsView), "groups"),
        ("connections", typeof(ProxyConnectionsView), "connections"),
        ("logs", typeof(ProxyLogsView), "logs"),
        ("settings", typeof(ProxySettingsView), "settings"),
    ];

    private static IEnumerable<Grid> CardPairs(Control view) =>
    [
        view.GetVisualDescendants().OfType<Grid>().First(grid => grid.Name == "OverviewPairSubscriptions"),
        view.GetVisualDescendants().OfType<Grid>().First(grid => grid.Name == "OverviewPairNetwork"),
        view.GetVisualDescendants().OfType<Grid>().First(grid => grid.Name == "OverviewPairFacts"),
    ];

    private static void Select(ProxyManagerWorkspace workspace, string section)
    {
        var button = workspace.GetVisualDescendants().OfType<Button>().First(candidate => candidate.Tag as string == section);
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }

    /// <summary>The headless compositor is the same frame a user sees, including text options.</summary>
    private static void Capture(string directory, string name, Window window)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame()
            ?? throw new InvalidOperationException($"{name}: the headless window produced no frame.");
        frame.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    /// <summary>No visible label may fall back to its resource key.</summary>
    private static void CheckLocalized(Control view, string where)
    {
        foreach (var text in view.GetVisualDescendants().OfType<TextBlock>().Where(candidate => candidate.IsEffectivelyVisible))
        {
            if (string.IsNullOrEmpty(text.Text)) continue;
            Check(!System.Text.RegularExpressions.Regex.IsMatch(text.Text, @"\b(?:proxy|common)\.[a-zA-Z0-9_]"),
                $"{where}: unresolved resource key '{text.Text}'.");
        }
    }

    /// <summary>
    /// The workspace states measured facts in the secondary role and pill labels in the primary role.
    /// Both choices exist because the accent-on-tint and tertiary combinations they replaced sat under
    /// the 4.5:1 floor; this keeps that decision from silently regressing in any built-in palette.
    /// </summary>
    private static void VerifyTextRoleContrast()
    {
        foreach (var dark in new[] { false, true })
        {
            var palette = ThemePaletteDefaults.Resolve(AppearancePreferencesDto.Default, dark);
            var mode = dark ? "dark" : "light";
            foreach (var (foreground, background) in new[]
            {
                ("TextSecondary", "SurfaceRaised"), ("TextSecondary", "SurfaceSunken"),
                ("TextPrimary", "SelectionBackground"), ("TextPrimary", "SuccessMuted"),
                ("TextPrimary", "WarningMuted"), ("TextPrimary", "AccentMuted"),
                ("TextOnAccent", "Accent"), ("Danger", "SurfaceRaised"),
            })
            {
                var ratio = Contrast(palette[foreground], palette[background]);
                Check(ratio >= 4.5, $"{mode}: {foreground} on {background} is only {ratio:0.00}:1.");
            }

            // The rejected combination stays measured so the reason for the new roles is recorded.
            var accentOnTint = Contrast(palette["Accent"], palette["SelectionBackground"]);
            Console.WriteLine($"{mode}: accent on its own selection tint is {accentOnTint:0.00}:1, which is why selected navigation text uses TextPrimary.");
        }
    }

    private static double Contrast(string first, string second)
    {
        static double Luminance(string color)
        {
            static double Channel(string hex)
            {
                var value = Convert.ToInt32(hex, 16) / 255d;
                return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Channel(color[^6..^4]) + 0.7152 * Channel(color[^4..^2]) + 0.0722 * Channel(color[^2..]);
        }

        var a = Luminance(first);
        var b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static void Pump() => Dispatcher.UIThread.RunJobs();

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    /// <summary>Local fixture: real contract records, no server and no host mutation.</summary>
    internal sealed class ProxyRepositoryFixture : IServerProxy
    {
        private static readonly DateTimeOffset Now = DateTimeOffset.Now;
        private static readonly Guid ProfileId = Guid.NewGuid();

        private static readonly ProxyEngineCapabilities Engine = new(true, true, true, true, true, true);
        private static readonly ProxyPlatformCapabilities Platform = new(true, true, false, true, true, false,
            new ProxySystemProxyCapabilities(true, true, false, true));
        private static readonly ProxyRuntimeDto Runtime = new("mihomo", ProxyRuntimeMode.Managed, ProxyRuntimeState.Running,
            "1.19.2", "1.19.1", true, false);
        private static readonly ProxyHealthDto Healthy = new(ProxyRuntimeState.Running, ProxyTunState.Disabled,
            ProxyHealthState.Healthy, true, true, true);

        private static readonly ProxySubscriptionDto[] SubscriptionList =
        [
            new(Guid.NewGuid(), "机场 · 主订阅", ProfileId, true, Now.AddMinutes(-12), Now.AddDays(-90), Now.AddMinutes(-12)),
            new(Guid.NewGuid(), "备用线路", ProfileId, false, Now.AddDays(-3), Now.AddDays(-40), Now.AddDays(-3)),
            new(Guid.NewGuid(), "实验节点", ProfileId, false, Now.AddDays(-9), Now.AddDays(-20), Now.AddDays(-9)),
        ];

        public Task<ProxyOverviewDto> GetOverviewAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyOverviewDto("mihomo", Engine, Platform, Runtime, Healthy, ProxyOperatingMode.ListenerOnly,
                new ProxyProfileDto(ProfileId, "默认档案", "mihomo", true, 12, Now.AddDays(-90), Now.AddMinutes(-12)),
                18, new ProxyRecoveryStatusDto(false, false, null), "Windows 11 Pro 24H2 · 26100.2314"));

        public Task<IReadOnlyList<ProxyProfileDto>> ListProfilesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProxyProfileDto>>(
            [
                new(ProfileId, "默认档案", "mihomo", true, 12, Now.AddDays(-90), Now.AddMinutes(-12)),
                new(Guid.NewGuid(), "实验档案", "mihomo", false, 4, Now.AddDays(-30), Now.AddDays(-2)),
            ]);

        public Task<IReadOnlyList<ProxySubscriptionDto>> ListSubscriptionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProxySubscriptionDto>>(SubscriptionList);

        public Task<ProxySubscriptionDownloadOptionsDto> GetSubscriptionDownloadOptionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxySubscriptionDownloadOptionsDto(true));

        public Task<ProxySubscriptionDto> ImportSubscriptionAsync(ImportProxySubscriptionRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(RecordImport(request));

        public string? ImportedUrl { get; private set; }
        public Guid? ContentRequested { get; private set; }
        private ProxySubscriptionDto RecordImport(ImportProxySubscriptionRequest request)
        {
            ImportedUrl = request.Url;
            return SubscriptionList[0];
        }

        public int RestoreCalls { get; private set; }
        public string? RestoreProblem { get; set; }
        public Task<ProxySubscriptionBackup> BackupSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxySubscriptionBackup(DefinitionEnvelopeFixture.Subscription));

        public Task<ProxySubscriptionDto> RestoreSubscriptionAsync(RestoreProxySubscriptionRequest request, CancellationToken cancellationToken = default)
        {
            RestoreCalls++;
            if (RestoreProblem != null) throw new RelaxKonOS.AppSDK.ProxyRequestException(RestoreProblem, 503);
            if (!request.Confirmed || request.SourceUrl != "https://example.test/new" || !request.Data.SequenceEqual(DefinitionEnvelopeFixture.Subscription))
                throw new InvalidDataException();
            return Task.FromResult(SubscriptionList[1] with { Id = Guid.NewGuid(), ProfileId = Guid.NewGuid(), LastUpdatedAt = null });
        }

        public OrphanedProxySubscription Orphan { get; } = new(Guid.NewGuid(), Guid.NewGuid());
        public Guid RestoredProfile { get; set; }
        public int ApplyCalls { get; private set; }
        public bool LoseResponse { get; set; }
        public bool WrongReceipt { get; set; }
        private SubscriptionRemovalReceipt? _receipt;

        public Task<IReadOnlyList<OrphanedProxySubscription>> ListOrphanedSubscriptionsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OrphanedProxySubscription>>([Orphan]);

        public int Issued;
        public int Revoked;
        public bool WrongGrant;
        public Task<SubscriptionRemovalReview> ReviewSubscriptionUninstallAsync(Guid subscriptionId, CancellationToken cancellationToken = default)
            => ReviewSubscriptionRemovalAsync(subscriptionId, cancellationToken);
        public Task<ProfileRemovalReview> ReviewProfileUninstallAsync(Guid profileId, CancellationToken cancellationToken = default)
            => ReviewProfileRemovalAsync(profileId, cancellationToken);
        public Task<ProxyUninstallAuthorization> AuthorizeSubscriptionUninstallAsync(Guid subscriptionId, SubscriptionRemovalRequest request, CancellationToken cancellationToken = default)
        {
            Check(request.ConfirmedSubscriptionId == subscriptionId, "wrong subscription uninstall confirmation");
            Issued++;
            return Task.FromResult(new ProxyUninstallAuthorization(request.Review.PlanId, "proxy.subscriptions", subscriptionId,
                $"sub-{subscriptionId:N}-" + new string('a', 64), request.Review.ExpiresAt));
        }
        public Task<ProxyUninstallAuthorization> AuthorizeProfileUninstallAsync(Guid profileId, ProfileRemovalRequest request, CancellationToken cancellationToken = default)
        {
            Check(request.ConfirmedProfileId == profileId, "wrong profile uninstall confirmation");
            Issued++;
            return Task.FromResult(new ProxyUninstallAuthorization(WrongGrant ? "incorrect" : request.Review.PlanId,
                "proxy.profiles", profileId, $"prf-{profileId:N}-" + new string('b', 64), request.Review.ExpiresAt));
        }
        public Task RevokeUninstallAuthorizationAsync(string authorizationId, CancellationToken cancellationToken = default)
        {
            Revoked++;
            return Task.CompletedTask;
        }

        public Task<SubscriptionRemovalReview> ReviewSubscriptionRemovalAsync(Guid subscriptionId, CancellationToken cancellationToken = default)
        {
            var missing = subscriptionId == Orphan.SubscriptionId;
            return Task.FromResult(new SubscriptionRemovalReview("uplan-" + Guid.NewGuid().ToString("N"), subscriptionId,
                missing ? Orphan.ProfileId : RestoredProfile, missing, DateTimeOffset.UtcNow.AddMinutes(2), "proof"));
        }

        public Task<SubscriptionRemovalReceipt> RemoveSubscriptionAsync(Guid subscriptionId, SubscriptionRemovalRequest request,
            CancellationToken cancellationToken = default)
        {
            ApplyCalls++;
            Check(request.ConfirmedSubscriptionId == subscriptionId && request.Review.SubscriptionId == subscriptionId,
                "wrong confirmation");
            _receipt = new(request.Review.PlanId, subscriptionId, request.Review.ProfileId,
                request.Review.ProfileMissing, DateTimeOffset.UtcNow);
            if (LoseResponse) throw new IOException("sensitive transport detail");
            return Task.FromResult(_receipt);
        }

        public Task<SubscriptionRemovalReceipt> GetSubscriptionRemovalReceiptAsync(string planId, CancellationToken cancellationToken = default)
        {
            Check(_receipt?.PlanId == planId, "queried another plan");
            return Task.FromResult(WrongReceipt ? _receipt! with { ProfileId = Guid.NewGuid() } : _receipt!);
        }

        public Task<ProxySubscriptionContentDto> GetSubscriptionContentAsync(Guid subscriptionId, CancellationToken cancellationToken = default)
        {
            ContentRequested = subscriptionId;
            return Task.FromResult(new ProxySubscriptionContentDto(subscriptionId, "mixed-port: 7890\nmode: rule", Now));
        }

        public Task<ProxyOperationAcceptedDto> RefreshAllSubscriptionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyOperationAcceptedDto(Guid.NewGuid()));

        public Task<ProxyOperationAcceptedDto> ActivateSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyOperationAcceptedDto(Guid.NewGuid()));

        public Task<IReadOnlyList<ProxyGroupDto>> ListGroupsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProxyGroupDto>>(
            [
                new("节点选择", "select", "香港 01", ["香港 01", "香港 02", "日本 03", "新加坡 04", "美国 05", "德国 06"]),
                new("自动选择", "url-test", "日本 03", ["香港 01", "香港 02", "日本 03", "新加坡 04"]),
            ]);

        public Task<ProxyControllerConfigurationDto> GetControllerConfigurationAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyControllerConfigurationDto(new ProxyRoutingModeDto(ProxyRoutingMode.Rule),
                new ProxyDnsStatusDto(true, false, "fake-ip")));

        public Task SetRoutingModeAsync(ProxyRoutingMode mode, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<ProxyDelayDto> TestProxyDelayAsync(string groupName, string proxyName, TestProxyDelayRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyDelayDto(proxyName, 42, false));

        public Task<IReadOnlyList<ProxyConnectionDto>>? ConnectionRead { get; set; }
        public List<string> Closed { get; } = [];
        public Task<IReadOnlyList<ProxyConnectionDto>> ListConnectionsAsync(CancellationToken cancellationToken = default) =>
            ConnectionRead ?? Task.FromResult<IReadOnlyList<ProxyConnectionDto>>(
            [
                new("1", "tcp", "127.0.0.1:51322", "api.github.com:443", "Match", "节点选择 → 香港 01", Now.AddMinutes(-1)),
                new("2", "tcp", "127.0.0.1:51401", "cdn.jsdelivr.net:443", "Match", "节点选择 → 香港 01", Now.AddMinutes(-2)),
                new("3", "udp", "127.0.0.1:51402", "1.1.1.1:53", "DNS", "DIRECT", Now.AddMinutes(-3)),
                new("4", "tcp", "127.0.0.1:51488", "packages.microsoft.com:443", "Match", "自动选择 → 日本 03", Now.AddMinutes(-4)),
            ]);

        public Task<ProxyTrafficDto> GetTrafficAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyTrafficDto(1_240_000, 8_460_000, 3_180_000_000, 41_600_000_000, 96_400_000));

        public Task<IReadOnlyList<ProxyLogEntryDto>>? LogRead { get; set; }
        public Task<IReadOnlyList<ProxyLogEntryDto>> ListLogsAsync(int limit = 200, CancellationToken cancellationToken = default) =>
            LogRead ?? Task.FromResult<IReadOnlyList<ProxyLogEntryDto>>(
            [
                new(Now.AddSeconds(-4), "info", "Rule matched: Match → 节点选择[香港 01]"),
                new(Now.AddSeconds(-9), "warning", "DNS query exceeded 2000ms for example.org, falling back to DIRECT"),
                new(Now.AddSeconds(-15), "info", "Tunnel connection established to api.github.com:443"),
                new(Now.AddSeconds(-22), "error", "Controller request failed once; retrying with the configured backoff"),
                new(Now.AddSeconds(-30), "info", "Subscription refresh completed"),
            ]);

        public string ProxyHost { get; init; } = "127.0.0.1";
        public string ServerLogLevel { get; set; } = "warning";
        public UpdateProxySettingsRequest? LastWrite { get; private set; }
        public bool FailSettingsRead { get; set; }
        public Task<ProxySettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default) =>
            FailSettingsRead ? Task.FromException<ProxySettingsDto>(new HttpRequestException("offline")) :
            Task.FromResult(new ProxySettingsDto(true, false, true, false, true, ServerLogLevel, 7890, false, ProxyHost,
                ProxyTunSettingsDto.Default, ProxySystemProxyOptionsDto.Default));

        public int Writes { get; private set; }
        public Task Write { get; set; } = Task.CompletedTask;
        public Task UpdateSettingsAsync(UpdateProxySettingsRequest request, CancellationToken cancellationToken = default)
        {
            LastWrite = request;
            Writes++;
            return Write;
        }

        public Task<RuntimeResourceSnapshot> GetResourcesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new RuntimeResourceSnapshot(Guid.NewGuid(),
            [
                new RuntimeResourceObservation("geoip.metadb", RuntimeResourceState.Verified, 8_912_384, "0F1E2D"),
                new RuntimeResourceObservation("geosite.dat", RuntimeResourceState.Verified, 4_112_640, "3A4B5C"),
            ]));

        public Task<RuntimeResourceReport> PrepareResourcesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new RuntimeResourceReport(Guid.NewGuid(), []));

        public Task<ProxyRuntimeDto> GetRuntimeAsync(CancellationToken cancellationToken = default) => Task.FromResult(Runtime);

        public Task<ProxyOperationDto?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult<ProxyOperationDto?>(null);

        public Task<ProxyOperationAcceptedDto> LifecycleAsync(ProxyLifecycleAction action, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyOperationAcceptedDto(Guid.NewGuid()));

        public Task<ProxyOperationAcceptedDto> EnableTunAsync(Guid profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyOperationAcceptedDto(Guid.NewGuid()));

        public Task<ProxyOperationAcceptedDto> DisableTunAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyOperationAcceptedDto(Guid.NewGuid()));

        public Task<ProxyOperationAcceptedDto> EmergencyDisableTunAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyOperationAcceptedDto(Guid.NewGuid()));

        public Task<ProxyProfileDto> CreateProfileAsync(string name, string engineId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyProfileDto(Guid.NewGuid(), name, engineId, false, 1, Now, Now));

        public int ProfileRemovals;
        private ProfileRemovalReceipt? _profileReceipt;
        public Task<ProfileRemovalReview> ReviewProfileRemovalAsync(Guid profileId, CancellationToken cancellationToken = default)
            => Task.FromResult(new ProfileRemovalReview("uplan-" + Guid.NewGuid().ToString("N"), profileId, "Draft",
                1, DateTimeOffset.UtcNow.AddMinutes(2), "proof"));
        public Task<ProfileRemovalReceipt> RemoveProfileAsync(Guid profileId, ProfileRemovalRequest request,
            CancellationToken cancellationToken = default)
        {
            ProfileRemovals++;
            Check(request.ConfirmedProfileId == profileId && request.Review.ProfileId == profileId, "wrong profile confirmation");
            _profileReceipt = new(request.Review.PlanId, profileId, request.Review.Revision, DateTimeOffset.UtcNow);
            throw new IOException("sensitive transport detail");
        }
        public Task<ProfileRemovalReceipt> GetProfileRemovalReceiptAsync(string planId, CancellationToken cancellationToken = default)
        {
            Check(_profileReceipt?.PlanId == planId, "queried another profile plan");
            return Task.FromResult(WrongReceipt ? _profileReceipt! with { Revision = 2 } : _profileReceipt!);
        }

        public Task<ProxyProfileDto> ActivateProfileAsync(Guid profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyProfileDto(profileId, "默认档案", "mihomo", true, 13, Now.AddDays(-90), Now));

        public Task Selection { get; set; } = Task.CompletedTask;
        public int SelectionCalls { get; private set; }
        public Task SelectGroupAsync(string groupName, string proxy, CancellationToken cancellationToken = default)
        {
            SelectionCalls++;
            return Selection;
        }

        public Task CloseConnectionAsync(string connectionId, CancellationToken cancellationToken = default)
        {
            Closed.Add(connectionId);
            return Task.CompletedTask;
        }
    }
}
