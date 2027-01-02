using IBrowserData = RelaxKonOS.AppSDK.IBrowserData;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Apps.Browser;
using RelaxKonOS.App.Browser.ViewModels;
using RelaxKonOS.App.Browser.Views;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.Workspace.SystemStyles;

internal static class BrowserChecks
{
    private static RelaxKonOS.AppSDK.ISystemLanguage Language => (RelaxKonOS.AppSDK.ISystemLanguage)RelaxKonOS.Client.App.Services.GetService(typeof(RelaxKonOS.Client.Services.LocalizationService))!;
    public static void Run(Window host, ShellSettings settings, AppearanceService appearance, string output)
    {
        VerifySessionHandoff();
        VerifyBookmarkUninstall();
        VerifyAddressInput();
        VerifyHistoryGrouping();
        VerifyClearConfirmation();
        foreach (var count in new[] { 1000, 10000 })
        {
            var capacityModel = new BrowserViewModel(new BrowserFixtureClient(count, count), Language);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            capacityModel.LoadAsync().GetAwaiter().GetResult();
            var capacityView = new BrowserMainView { DataContext = capacityModel };
            capacityModel.IsSidebarVisible = true;
            host.Content = capacityView;
            Dispatcher.UIThread.RunJobs();
            timer.Stop();
            Check(capacityModel.Bookmarks.Count == 100 && capacityModel.History.Count == 100, "Large catalogs keep first-screen UI collections bounded");
            Console.WriteLine($"Browser UI fixture {count} rows: first-page load/layout {timer.Elapsed.TotalMilliseconds:F2} ms (in-memory transport)");
            foreach (var history in new[] { false, true })
            {
                if (history) capacityModel.SwitchToHistoryCommand.Execute(null);
                capacityModel.CollectionFilter = history ? "Visit" : "Example";
                Dispatcher.UIThread.RunJobs();
                var list = capacityView.FindControl<ListBox>(history ? "HistoryList" : "BookmarksList")!;
                list.ScrollIntoView(85);
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
                var before = scroll.Offset.Y;
                Check(before > 0 && list.ItemCount == 100, "Filtered results are scrolled before paging.");
                var more = history ? capacityModel.LoadMoreHistoryCommand : capacityModel.LoadMoreBookmarksCommand;
                more.ExecuteAsync(null).GetAwaiter().GetResult();
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                Check(list.ItemCount == 200 && Math.Abs(scroll.Offset.Y - before) < 1,
                    $"Paging filtered {list.Name} should retain {before}, got {scroll.Offset.Y} with {list.ItemCount} items.");
            }
            capacityView.ClosePlatformBrowser();
        }
        var client = new BrowserFixtureClient();
        var model = new BrowserViewModel(client, Language);
        model.LoadAsync().GetAwaiter().GetResult();
        Check(model.Bookmarks.Count == 100 && model.History.Count == 100, "Initial browser collections are paged");
        model.CollectionFilter = "ＥＸＡＭＰＬＥ　.test/１４９";
        Check(model.NoCollectionMatches && model.CanLoadMoreBookmarks, "No loaded match keeps pagination available.");
        model.LoadMoreBookmarksCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(model.VisibleBookmarks.Single().Url.EndsWith("/149") && model.Bookmarks.Count == 150,
            "Loading more reapplies the title and URL filter without changing the underlying list.");
        model.SwitchToHistoryCommand.Execute(null);
        Check(model.CollectionFilter == "", "Switching collections clears the filter.");
        model.CollectionFilter = "Visit .test/128";
        Check(model.Bookmarks.Count == 150 && !model.HasMoreBookmarks, "Second bookmark page is accessible");
        model.LoadMoreHistoryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(model.VisibleHistory.Single().ShowDateHeading && !model.NoCollectionMatches,
            "A filtered visit retains its date heading after paging.");
        model.SwitchToBookmarksCommand.Execute(null);
        model.IsSidebarVisible = false;
        Check(!model.HistoryRows[128].ShowDateHeading, "Clearing the filter restores the complete history grouping.");
        Check(model.History.Count == 130 && !model.HasMoreHistory, "Second history page is accessible");

        // Test navigation without a native adapter: tab selection must not issue a new navigation.
        var navigations = 0;
        model.ViewNavigateRequested = _ => navigations++;
        var first = model.SelectedTab!;
        model.NavigateCommand.ExecuteAsync(client.Bookmarks[^1].Url).GetAwaiter().GetResult();
        model.OnNavigationCompleted(first.Source, true);
        Check(model.IsCurrentBookmarked, "Bookmark lookup works outside the first page");
        model.UpdateNavigationState(true, false);
        model.AddTabCommand.Execute(null);
        var second = model.SelectedTab!;
        Check(!model.HasCurrentPage && !model.CanGoBack && model.AddressText == "", "New tab has independent state");
        model.NavigateCommand.ExecuteAsync("http://example.test").GetAwaiter().GetResult();
        model.OnNavigationCompleted(second.Source, true);
        Check(model.ConnectionSymbol != "◈", "HTTP is not presented as HTTPS");
        model.SelectedTab = first;
        Check(navigations == 2 && model.CanGoBack && model.AddressText == first.Source!.ToString(), "Switching restores tab without reloading");
        model.CloseTabCommand.Execute(second);
        Check(model.Tabs.Count == 1 && model.SelectedTab == first, "Closing an inactive tab preserves selection");
        model.CloseSelectedTab();
        Check(model.Tabs.Count == 1 && !model.HasCurrentPage, "Closing the last tab leaves a usable new tab");
        model.ViewNavigateRequested = null;

        foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
        foreach (var theme in new[] { ThemeKind.Light, ThemeKind.Dark })
        foreach (var width in new[] { 1100, 640, 480, 320 })
        {
            settings.Language = culture;
            appearance.Apply(theme, AppearancePreferencesDto.Default, SystemStyleIds.WindowsLike);
            if (width == 480)
            {
                VerifySettings(host, output, culture, theme);
                VerifyAuthorizationView(host, output, culture, theme, model);
            }
            var browser = new BrowserMainView { DataContext = model };
            host.Width = width; host.Height = 620; host.Content = browser;
            Dispatcher.UIThread.RunJobs();
            model.AddTabCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Check(ReferenceEquals(browser.FindControl<ListBox>("TabStrip")!.SelectedItem, model.SelectedTab), "Tab strip selects the newly created tab");
            model.CloseSelectedTab();
            Dispatcher.UIThread.RunJobs();
            var address = browser.FindControl<TextBox>("AddressBox")!;
            var menu = browser.FindControl<Button>("BrowserMenuButton")!;
            var toolbar = browser.FindControl<Grid>("NavigationToolbar")!;
            Check(address.Bounds.Width > 100, $"Address field remains usable at {width}px");
            var point = menu.TranslatePoint(default, browser)!.Value;
            Check(point.X + menu.Bounds.Width <= browser.Bounds.Width + 1, "Menu fits the viewport");
            Check(toolbar.Bounds.Height <= 40, "Navigation uses a single compact row");
            var action = browser.FindControl<Button>("PageAction")!;
            Check(action.Focus(NavigationMethod.Tab), "Refresh is keyboard accessible");
            var addressBounds = address.Bounds;
            foreach (var loading in new[] { true, false })
            {
                model.IsLoading = loading;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var mark = action.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single(p => p.IsEffectivelyVisible);
                Check(mark.Data != null && mark.Stroke != null && action.IsFocused && address.Bounds == addressBounds &&
                    ReferenceEquals(action.Command, loading ? model.StopCommand : model.RefreshCommand) &&
                    Equals(ToolTip.GetTip(action), model.PageActionLabel) &&
                    Avalonia.Automation.AutomationProperties.GetName(action) == model.PageActionLabel &&
                    !model.PageActionLabel.StartsWith("common."),
                    $"Refresh/stop keeps focus, command, label and address layout at {width} ({culture}, {theme})");
            }
            foreach (var button in browser.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("browser-action")))
                Check(button.HorizontalContentAlignment == Avalonia.Layout.HorizontalAlignment.Center
                    && button.VerticalContentAlignment == Avalonia.Layout.VerticalAlignment.Center, "All browser action icons are centered");
            foreach (var name in new[] { "BrowserMenuButton", "SidebarButton" })
            {
                var button = browser.FindControl<Button>(name)!;
                // The compact bar drops the location toggle, so at the narrowest width there is no
                // glyph on screen to measure; the menu button survives at every width.
                if (!button.IsEffectivelyVisible) continue;
                // The menu button draws its glyph as a Path, and the location toggle draws a Path in
                // its bookmark face but a PathIcon once it switches to history: take whichever one is
                // on screen rather than assuming the first PathIcon is the visible one.
                var icon = button.GetVisualDescendants().OfType<Control>().First(control =>
                    (control is Avalonia.Controls.Shapes.Path or PathIcon) && control.IsEffectivelyVisible);
                var offset = icon.TranslatePoint(default, button)!.Value;
                Check(Math.Abs(offset.X + icon.Bounds.Width / 2 - button.Bounds.Width / 2) < 1
                    && Math.Abs(offset.Y + icon.Bounds.Height / 2 - button.Bounds.Height / 2) < 1,
                    $"More and collection icons are geometrically centered ({name}: icon={icon.Bounds.Width}x{icon.Bounds.Height}"
                    + $" at {offset.X:F1},{offset.Y:F1} inside {button.Bounds.Width}x{button.Bounds.Height})");
            }
            var flyout = (MenuFlyout)menu.Flyout!;
            flyout.ShowAt(menu);
            Dispatcher.UIThread.RunJobs();
            Check(flyout.Items.OfType<MenuItem>().All(item => item.Command is not null), "Browser menu commands inherit their view model");
            flyout.Hide();
            browser.FocusAddressBox();
            Check(address.IsFocused, "Address shortcut focuses the omnibox");
            var currentAddress = model.AddressText;
            var go = browser.FindControl<Button>("GoButton")!;
            var bookmark = browser.FindControl<Button>("BookmarkButton")!;
            address.SetCurrentValue(TextBox.TextProperty, "unfinished query");
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            Check(go.IsEffectivelyVisible && go.Bounds.Width > 0 && !bookmark.IsEffectivelyVisible &&
                address.Bounds.Width > 100 && toolbar.Bounds.Height <= 40, $"Go fits the address row at {width}.");
            if (culture == "zh-CN" && width == 320)
                Capture(browser, width, output, $"Browser-Draft-{theme}-{width}.png");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Check(!go.IsVisible && bookmark.IsVisible == (width >= 520), "Escape restores the original toolbar actions.");
            Check(address.Text == currentAddress && address.IsFocused, "Escape restores the current address without navigation.");
            Check(!browser.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("[missing:") == true), "Browser labels resolve");
            model.SwitchToBookmarksCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            var bookmarkList = browser.FindControl<ListBox>("BookmarksList")!;
            var collectionScroll = bookmarkList.GetVisualDescendants().OfType<ScrollViewer>().First();
            bookmarkList.ScrollIntoView(30);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            var originalOffset = collectionScroll.Offset.Y;
            Check(originalOffset > 0, "Bookmark fixture scrolled before filtering.");
            var filter = browser.FindControl<TextBox>("CollectionSearch")!;
            void Move(Key key, PhysicalKey physical, RawInputModifiers modifiers = default)
            {
                host.KeyPress(key, modifiers, physical, null);
                host.KeyRelease(key, modifiers, physical, null);
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
            }
            void CheckKeyboard(ListBox list, string query)
            {
                filter.Focus();
                filter.SetCurrentValue(TextBox.TextProperty, query);
                Dispatcher.UIThread.RunJobs();
                void CheckRow(int index)
                {
                    var row = list.ContainerFromIndex(index);
                    Check(row?.GetVisualDescendants().OfType<Button>().Any(button =>
                        button.IsFocused && button.Classes.Contains("browser-entry")) == true,
                        $"{list.Name}: expected focus on the open action of row {index}.");
                }
                var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
                int[] VisibleRows() => Enumerable.Range(0, list.ItemCount).Where(i =>
                    list.ContainerFromIndex(i) is { } item && item.TranslatePoint(default, scroll) is { } point &&
                    point.Y >= -1 && point.Y + item.Bounds.Height <= scroll.Viewport.Height + 1).ToArray();
                var visible = VisibleRows();
                Move(Key.PageDown, PhysicalKey.PageDown);
                CheckRow(visible.LastOrDefault());
                var pageTarget = Math.Min(list.ItemCount - 1, visible.LastOrDefault() + Math.Max(1, VisibleRows().Length));
                Move(Key.PageDown, PhysicalKey.PageDown);
                CheckRow(pageTarget);
                var previous = Math.Max(0, pageTarget - Math.Max(1, VisibleRows().Length));
                Move(Key.PageUp, PhysicalKey.PageUp);
                CheckRow(previous);
                Move(Key.F, PhysicalKey.F, RawInputModifiers.Control);
                var firstVisible = VisibleRows().FirstOrDefault();
                Move(Key.PageUp, PhysicalKey.PageUp);
                CheckRow(firstVisible);
                Move(Key.F, PhysicalKey.F, RawInputModifiers.Control);
                Move(Key.Down, PhysicalKey.ArrowDown);
                CheckRow(0);
                Move(Key.Down, PhysicalKey.ArrowDown);
                CheckRow(1);
                Move(Key.End, PhysicalKey.End);
                CheckRow(list.ItemCount - 1);
                var last = list.ContainerFromIndex(list.ItemCount - 1)!;
                var viewport = list.GetVisualDescendants().OfType<ScrollViewer>().First();
                Check(last.TranslatePoint(default, viewport) is { } origin && origin.Y >= -1 &&
                    origin.Y + last.Bounds.Height <= viewport.Viewport.Height + 1, "End reveals the complete final row.");
                if (culture == "zh-CN" && width == 320 && model.IsHistorySidebar)
                    Capture(browser, width, output, $"Browser-Keyboard-{theme}-{width}.png");
                Move(Key.Home, PhysicalKey.Home);
                CheckRow(0);
                Move(Key.Up, PhysicalKey.ArrowUp);
                Check(filter.IsFocused && filter.SelectedText == query, "Up returns to the selected filter.");
                Move(Key.Up, PhysicalKey.ArrowUp);
                CheckRow(list.ItemCount - 1);
                Move(Key.F, PhysicalKey.F, RawInputModifiers.Control);
                Check(filter.IsFocused && filter.SelectedText == query && model.IsSidebarVisible,
                    "Ctrl+F resumes filtering without navigation.");
                list.MaxHeight = 34;
                host.UpdateLayout();
                list.ScrollIntoView(list.ItemCount - 1);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(VisibleRows().Length == 0 && scroll.Offset.Y > 0, "Short sidebar only shows a partial row.");
                Move(Key.PageDown, PhysicalKey.PageDown);
                CheckRow(list.ItemCount - 1);
                list.ClearValue(Avalonia.Layout.Layoutable.MaxHeightProperty);
                host.UpdateLayout();
                Move(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            }
            CheckKeyboard(bookmarkList, "example");
            filter.SetCurrentValue(TextBox.TextProperty, "missing-entry");
            Dispatcher.UIThread.RunJobs();
            Move(Key.Down, PhysicalKey.ArrowDown);
            Check(filter.IsFocused, "An empty result never moves focus to another action.");
            Check(model.NoCollectionMatches && browser.FindControl<Button>("ClearCollectionFilter")!.IsEffectivelyVisible &&
                !browser.FindControl<Button>("CollectionOptions")!.IsVisible, "Filtering hides whole-list actions.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Check(model.IsSidebarVisible && filter.IsFocused && model.CollectionFilter == "", "Escape clears before closing.");
            Check(Math.Abs(originalOffset - collectionScroll.Offset.Y) < 1, "Clearing a filter restores the previous bookmark position.");
            filter.SetCurrentValue(TextBox.TextProperty, "missing-entry");
            Dispatcher.UIThread.RunJobs();
            model.SwitchToHistoryCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            var historyList = browser.FindControl<ListBox>("HistoryList")!;
            var historyScroll = historyList.GetVisualDescendants().OfType<ScrollViewer>().First();
            historyList.ScrollIntoView(45);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            var historyOffset = historyScroll.Offset.Y;
            Check(historyOffset > 0 && model.CollectionFilter == "", "History opens unfiltered.");
            CheckKeyboard(historyList, "visit");
            filter.SetCurrentValue(TextBox.TextProperty, "missing-visit");
            Dispatcher.UIThread.RunJobs();
            model.SwitchToBookmarksCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Check(Math.Abs(originalOffset - collectionScroll.Offset.Y) < 1,
                $"Returning from filtered history restores bookmarks at {originalOffset}, got {collectionScroll.Offset.Y}.");
            model.SwitchToHistoryCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Check(Math.Abs(historyOffset - historyScroll.Offset.Y) < 1,
                "Returning to history restores its own unfiltered position.");
            historyScroll.Offset = default;
            model.SwitchToBookmarksCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            collectionScroll.Offset = default;
            browser.FindControl<Button>("SidebarSelector")!.Focus();
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Check(!model.IsSidebarVisible && (width < 520 ? menu : browser.FindControl<Button>("SidebarButton")!).IsFocused,
                "Escape closes collections and restores focus to the visible toolbar entry.");
            model.SwitchToBookmarksCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            var content = browser.FindControl<Grid>("BrowserContentGrid")!;
            if (width < 480)
            {
                Check(content.ColumnDefinitions[2].ActualWidth >= width - 1 && !browser.FindControl<Grid>("PageContent")!.IsVisible,
                    "Compact collections use the full content area.");
                host.Width = 640;
                Dispatcher.UIThread.RunJobs();
                Check(content.ColumnDefinitions[0].ActualWidth >= 320 && model.IsSidebarVisible,
                    "Resizing restores the split without losing the collection.");
                host.Width = width;
                Dispatcher.UIThread.RunJobs();
            }
            else Check(content.ColumnDefinitions[0].ActualWidth >= width * .5, "Sidebar leaves a usable content area");
            var search = browser.FindControl<Button>("FocusAddressButton")!;
            Check(width < 480 || search.Bounds.Width <= content.ColumnDefinitions[0].ActualWidth && search.Bounds.Width > 80,
                "New tab search must fit next to the collection panel.");
            if (culture == "zh-CN" && width != 480)
            {
                Capture(browser, width, output, $"Browser-Bookmarks-{theme}-{width}.png");
                model.SwitchToHistoryCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                Check(browser.FindControl<ListBox>("HistoryList")!.IsEffectivelyVisible, "History selection displays the grouped list");
                Capture(browser, width, output, $"Browser-History-{theme}-{width}.png");
            }
            if (culture == "zh-CN" && theme == ThemeKind.Light && width == 1100)
            {
                model.SwitchToBookmarksCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                VerifyEntryActions(browser, model, client);
            }
            if (width < 480)
            {
                filter.Focus();
                Move(Key.Down, PhysicalKey.ArrowDown);
                Uri? requested = null;
                model.ViewNavigateRequested = uri => requested = uri;
                if (theme == ThemeKind.Light) Move(Key.Enter, PhysicalKey.Enter);
                else browser.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("browser-entry") && b.IsFocused)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Check(requested is not null && !model.IsSidebarVisible && browser.FindControl<Grid>("PageContent")!.IsVisible,
                    "Opening a compact collection entry returns to the page.");
                var submissions = 0;
                model.ViewNavigateRequested = uri => { requested = uri; submissions++; };
                model.SwitchToBookmarksCommand.Execute(null);
                address.SetCurrentValue(TextBox.TextProperty, "https://example.test/submit");
                Dispatcher.UIThread.RunJobs();
                go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Check(submissions == 1 && requested?.AbsolutePath == "/submit" && !go.IsVisible && !model.IsSidebarVisible,
                    "Go submits the draft once and returns from compact collections to the page.");
                model.AddTabCommand.Execute(null);
                model.ViewNavigateRequested = null;
            }
            else model.ToggleSidebarCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Check(content.ColumnDefinitions[2].ActualWidth == 0, "Closing the sidebar returns its width");
            if (culture == "zh-CN" && width != 480)
            {
                using var bitmap = new RenderTargetBitmap(new PixelSize(width, 620));
                bitmap.Render(browser);
                bitmap.Save(Path.Combine(output, $"Browser-{theme}-{width}.png"), PngBitmapEncoderOptions.Default);
            }
            browser.ClosePlatformBrowser();
        }
        Console.WriteLine("PASS: Browser pagination, tab state and 24 language/theme/width layouts.");
    }

    private static void VerifyAuthorizationView(Window host, string output, string culture, ThemeKind theme, BrowserViewModel model)
    {
        var approval = new BookmarkUninstallAuthorization("uplan-" + new string('1', 32),
            "bkm-" + new string('a', 64), 5, DateTimeOffset.Now.AddMinutes(1));
        var closed = false;
        var view = new BrowserAuthorizationView(approval, () => closed = true, () => true) { DataContext = model };
        host.Width = 500;
        host.Height = 468;
        host.Content = view;
        Dispatcher.UIThread.RunJobs();
        var code = view.FindControl<TextBox>("Code")!;
        var reveal = view.FindControl<CheckBox>("Reveal")!;
        var revoke = view.FindControl<Button>("Revoke")!;
        Check(!code.IsVisible && string.IsNullOrEmpty(code.Text) && code.IsReadOnly, "Code starts hidden.");
        Check(Equals(reveal.Content, model.Text.Get("browser.uninstall.reveal")) &&
            Equals(revoke.Content, model.Text.Get("browser.uninstall.revoke")) &&
            !Equals(revoke.Content, "browser.uninstall.revoke"), "Localized approval controls.");
        using (var bitmap = new RenderTargetBitmap(new PixelSize(500, 468)))
        {
            bitmap.Render(view);
            bitmap.Save(Path.Combine(output, $"Browser-Uninstall-{culture}-{theme}.png"), PngBitmapEncoderOptions.Default);
        }
        reveal.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Check(code.IsEffectivelyVisible && code.Text == approval.AuthorizationId && code.Bounds.Width > 250, "Reveal code.");
        reveal.IsChecked = false;
        Check(!code.IsVisible && string.IsNullOrEmpty(code.Text), "Hiding must clear the field.");
        reveal.IsChecked = true;
        host.Width = 320;
        host.Height = 200;
        Dispatcher.UIThread.RunJobs();
        Check(revoke.IsEffectivelyVisible && revoke.Bounds.Width > 200, "Revocation remains accessible at low height.");
        revoke.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(closed && string.IsNullOrEmpty(code.Text), "Revocation must close and clear.");
        closed = false;
        var revoked = new BrowserAuthorizationView(approval, () => closed = true, () => false) { DataContext = model };
        revoked.FindControl<CheckBox>("Reveal")!.IsChecked = true;
        Check(closed && string.IsNullOrEmpty(revoked.FindControl<TextBox>("Code")!.Text),
            "Revoked session could reveal uninstall authorization.");
    }

    private static void VerifyBookmarkUninstall()
    {
        var data = new BrowserFixtureClient();
        var model = new BrowserViewModel(data, Language);
        model.LoadAsync().GetAwaiter().GetResult();
        void Run() => model.AuthorizeBookmarkUninstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        var allowed = false;
        var prompts = 0;
        var views = 0;
        model.ConfirmClearAsync = (title, message, action) =>
        {
            prompts++;
            Check(title == model.Text.Get("browser.uninstall.title") &&
                message == model.Text.Format("browser.uninstall.confirm", 150) && message.Contains("150") &&
                action == model.Text.Get("browser.uninstall.authorize"), "Confirm all bookmarks before uninstall approval.");
            return Task.FromResult(allowed);
        };
        Run();
        Check(prompts == 0 && data.Approvals == 0, "Missing dialog must prevent authorization.");
        model.ShowUninstallAuthorizationAsync = approval =>
        {
            views++;
            Check(Equals(approval, data.LastApproval), "Unexpected approval.");
            return Task.CompletedTask;
        };
        Run();
        Check(prompts == 1 && data.Approvals == 0 && views == 0, "Cancelled approval submitted.");
        allowed = true;
        Run();
        Check(views == 1 && data.Revocations == 1 && data.Approvals == 1 &&
            model.StatusText.ToString() == model.Text.Get("browser.uninstall.revoked"), "Closing requests revocation.");
        data.Mismatch = true;
        Run();
        Check(views == 1 && data.Revocations == 2, "Mismatched approval should be revoked without display.");
        data.Mismatch = false;
        data.LostRevocation = true;
        Run();
        Check(views == 2 && data.Revocations == 3 && data.RemovalCalls == 0 && data.Bookmarks.Count == 150 &&
            model.StatusText.ToString() == model.Text.Format("browser.uninstall.revoke_unconfirmed", data.LastApproval!.PlanId),
            "Uncertain revocation must not leak the code or erase bookmarks.");
        data.LostRevocation = false;
        model.ConfirmClearAsync = (title, message, _) => Task.FromResult(
            title == model.Text.Get("browser.uninstall.history_title") &&
            message == model.Text.Format("browser.uninstall.history_confirm", 130) && message.Contains("130"));
        var disclosed = false;
        model.ShowUninstallAuthorizationAsync = approval =>
        {
            var dialog = new BrowserAuthorizationView(approval, () => { }, () => true) { DataContext = model };
            disclosed = Equals(approval, data.LastHistoryApproval) &&
                dialog.FindControl<SelectableTextBlock>("LinuxOption")!.Text == "--history-authorization" &&
                dialog.FindControl<SelectableTextBlock>("WindowsOption")!.Text == "-HistoryAuthorization" &&
                string.IsNullOrEmpty(dialog.FindControl<TextBox>("Code")!.Text);
            return Task.CompletedTask;
        };
        model.AuthorizeHistoryUninstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(disclosed && data.Revocations == 4 && data.Approvals == 4 && data.History.Count == 130 &&
            data.Bookmarks.Count == 150 && data.RemovalCalls == 0, "History approval uses its own masked dialog and revocation.");
        data.Mismatch = true;
        disclosed = false;
        model.AuthorizeHistoryUninstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!disclosed && data.Revocations == 5, "Mismatched history scope was shown.");
        Console.WriteLine("PASS Browser uninstall dialog confirmation, masked disclosure, revocation and offline uncertainty.");
    }

    private static void VerifyClearConfirmation()
    {
        var data = new BrowserFixtureClient();
        var model = new BrowserViewModel(data, Language);
        model.LoadAsync().GetAwaiter().GetResult();
        model.ClearBookmarksCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(data.Bookmarks.Count == 150, "No destructive action without a confirmation host.");
        foreach (var bookmarks in new[] { true, false })
        {
            var key = bookmarks ? "bookmarks" : "history";
            var command = bookmarks ? model.ClearBookmarksCommand : model.ClearHistoryCommand;
            var allow = false;
            var prompts = 0;
            model.ConfirmClearAsync = (title, message, action) =>
            {
                prompts++;
                Check(title == model.Text.Get("browser.clear_" + key)
                    && message == (bookmarks ? model.Text.Format("browser.confirm_clear_bookmarks", 150) : model.Text.Format("browser.confirm_clear_history", 130)) && !message.StartsWith("browser.")
                    && action == model.Text.Get("browser.clear"), "Confirmation identifies the collection.");
                return Task.FromResult(allow);
            };
            command.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(bookmarks ? data.Bookmarks.Count == 150 && model.HasMoreBookmarks
                : data.History.Count == 130 && model.HasMoreHistory, "Cancel preserves all pages.");
            allow = true;
            command.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(bookmarks ? data.Bookmarks.Count == 0 && !model.HasBookmarks && !model.HasMoreBookmarks && data.History.Count == 130
                : data.History.Count == 0 && !model.HasHistory && !model.HasMoreHistory, "Clear applies to the confirmed collection.");
            command.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(prompts == 2, "Empty collections have no clear action.");
        }
        var lost = new BrowserFixtureClient(2, 0) { LoseRemovalResponse = true, ReceiptOffline = true };
        var recovering = new BrowserViewModel(lost, Language) { ConfirmClearAsync = (_, _, _) => Task.FromResult(true) };
        recovering.LoadAsync().GetAwaiter().GetResult();
        recovering.ClearBookmarksCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(lost.RemovalCalls == 1 && lost.ReceiptReads == 1 && recovering.CanCheckBookmarkRemoval,
            "A lost reply requires a receipt check without another POST.");
        lost.ReceiptOffline = false;
        var added = lost.AddBookmarkAsync("After", "https://after.example.test/").GetAwaiter().GetResult();
        recovering.CheckBookmarkRemovalCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(lost.RemovalCalls == 1 && lost.ReceiptReads == 2 && !recovering.CanCheckBookmarkRemoval &&
            recovering.Bookmarks.Single().Id == added.Id, "Confirmation must preserve later additions.");
        var visits = new BrowserFixtureClient(1, 130) { LoseRemovalResponse = true, ReceiptOffline = true };
        var historyModel = new BrowserViewModel(visits, Language) { ConfirmClearAsync = (_, _, _) => Task.FromResult(true) };
        historyModel.LoadAsync().GetAwaiter().GetResult();
        historyModel.SwitchToHistoryCommand.Execute(null);
        historyModel.ClearHistoryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(visits.RemovalCalls == 1 && visits.ReceiptReads == 1 && historyModel.CanCheckHistoryRemoval &&
            !historyModel.CanCheckBookmarkRemoval, "History requires its own receipt check.");
        var newer = visits.RecordVisitAsync("After", "https://after.example.test/").GetAwaiter().GetResult();
        visits.History.Add(newer);
        visits.ReceiptOffline = false;
        historyModel.CheckHistoryRemovalCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(visits.RemovalCalls == 1 && visits.ReceiptReads == 2 && !historyModel.CanCheckHistoryRemoval &&
            historyModel.History.Single().Id == newer.Id && visits.Bookmarks.Count == 1,
            "Receipt recovery must preserve new history and bookmarks.");
        Console.WriteLine("PASS: Browser collection clear confirmation, cancellation, pagination and lost response recovery.");
    }

    private static void VerifySessionHandoff()
    {
        var data = new BrowserFixtureClient();
        var browser = new BrowserViewModel(data, Language);
        browser.LoadAsync().GetAwaiter().GetResult();
        browser.LoadMoreBookmarksCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        browser.AddressText = "unfinished draft";
        browser.CollectionFilter = "Example";
        var slow = new TaskCompletionSource<BrowserSettingsDto>();
        data.SettingsReply = slow.Task;
        var first = browser.RefreshWorkspaceAsync(() => true, default);
        data.SettingsReply = null;
        data.Settings = new BrowserSettingsDto("https://updated.example/", BrowserLinkOpenTarget.HostBrowser, false);
        data.Bookmarks.RemoveAt(0);
        data.History.Clear();
        browser.RefreshWorkspaceAsync(() => true, default).GetAwaiter().GetResult();
        slow.SetResult(BrowserSettingsDto.Default);
        Dispatcher.UIThread.RunJobs();
        first.GetAwaiter().GetResult();
        Check(browser.Bookmarks.Count == 100 && browser.Bookmarks[0].Id == data.Bookmarks[0].Id &&
            browser.History.Count == 0 && browser.HomePage?.AbsoluteUri == "https://updated.example/" &&
            browser.AddressText == "unfinished draft" && browser.CollectionFilter == "Example",
            "Reactivation lost local state or accepted earlier workspace data.");
        browser.LoadMoreBookmarksCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(browser.Bookmarks.Count == 149, "Reactivation did not restart the bookmark cursor.");
        browser.RecordBackgroundVisit(new Uri("https://no-history.example/"));
        Check(data.Visits == 0, "History remained enabled after a remote settings change.");

        var current = true;
        using var closed = new CancellationTokenSource();
        var editor = browser.CreateSettingsEditor(_ => throw new InvalidOperationException(), () => current, closed.Token);
        var selected = new TaskCompletionSource<BrowserBackup?>();
        var restore = editor.TransferAsync(null, () => selected.Task);
        current = false;
        selected.SetResult(BrowserFixtureClient.Envelope());
        Dispatcher.UIThread.RunJobs();
        restore.GetAwaiter().GetResult();
        Check(data.Restores == 0 && editor.HasError && !editor.HasMessage, "Late picker restored after losing control.");
        current = true;
        using var target = new MemoryStream([9, 8, 7]);
        var opened = new TaskCompletionSource<Stream>();
        var write = editor.WriteBackupAsync(BrowserFixtureClient.Envelope(), () => opened.Task);
        current = false;
        opened.SetResult(target);
        Dispatcher.UIThread.RunJobs();
        Check(!write.GetAwaiter().GetResult() && target.ToArray().SequenceEqual(new byte[] { 9, 8, 7 }),
            "Late stream open truncated the selected file.");
        current = true;
        var read = new TaskCompletionSource<BrowserSettingsDto>();
        data.SettingsReply = read.Task;
        var save = editor.SaveCommand.ExecuteAsync(null);
        closed.Cancel();
        read.SetResult(data.Settings);
        Dispatcher.UIThread.RunJobs();
        save.GetAwaiter().GetResult();
        Check(data.Saves == 0 && !editor.IsSaving, "Closed owner wrote settings.");
        Console.WriteLine("PASS Browser reactivation, stale refresh, cursor reset, picker handoff, file preservation and owner closure.");
    }

    private static void VerifySettings(Window host, string output, string culture, ThemeKind theme)
    {
        var client = new BrowserFixtureClient(0, 0);
        var browser = new BrowserViewModel(client, Language);
        var pendingRead = new TaskCompletionSource<BrowserSettingsDto>();
        client.SettingsReply = pendingRead.Task;
        var initialLoad = browser.LoadAsync();
        client.SettingsReply = null;
        var initial = browser.HomePage;
        bool? result = null;
        var editor = browser.CreateSettingsEditor(saved => result = saved, () => true, default);
        var view = new BrowserSettingsView { DataContext = editor };
        host.Width = 320;
        host.Height = 200;
        host.Content = view;
        Dispatcher.UIThread.RunJobs();
        var field = view.FindControl<TextBox>("HomePageBox")!;
        var error = view.FindControl<TextBlock>("SettingsError")!;
        var cancel = view.FindControl<Button>("CancelSettings")!;
        var save = view.FindControl<Button>("SaveSettings")!;
        Check(field.IsFocused && field.Bounds.Width > 200, "Settings opens with a usable focused address.");
        Check(Equals(cancel.Content, browser.Text.Get("common.cancel")) && !Equals(cancel.Content, "common.cancel")
            && Equals(save.Content, browser.Text.Get("common.save")), "Settings actions use the workspace language.");
        field.SetCurrentValue(TextBox.TextProperty, "file:///invalid");
        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
        Check(error.IsEffectivelyVisible && error.Text == browser.Text.Get("browser.settings.invalid_home_page")
            && client.Saves == 0 && result is null, "Invalid addresses stay in the dialog without a write.");
        using (var bitmap = new RenderTargetBitmap(new PixelSize(320, 200)))
        {
            bitmap.Render(view);
            bitmap.Save(Path.Combine(output, $"Browser-Settings-{culture}-{theme}.png"), PngBitmapEncoderOptions.Default);
        }
        editor.CancelCommand.Execute(null);
        Check(result == false && browser.HomePage == initial, "Cancel discards the draft.");
        result = null;
        editor = browser.CreateSettingsEditor(saved => result = saved, () => true, default);
        view.DataContext = editor;
        Dispatcher.UIThread.RunJobs();
        Check(field.Text == initial!.AbsoluteUri && !error.IsVisible, "Reopening starts with the saved home page.");
        const string address = "https://example.test/start";
        field.SetCurrentValue(TextBox.TextProperty, address);
        client.SaveReply = Task.FromException<BrowserSettingsDto>(new IOException("offline"));
        editor.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
        Check(error.IsEffectivelyVisible && error.Text!.Contains("offline") && result is null
            && field.Text == address && browser.HomePage == initial, "Failed saves preserve the draft and show a local error.");
        client.Settings = new BrowserSettingsDto(initial.AbsoluteUri, BrowserLinkOpenTarget.HostBrowser);
        view.FindControl<CheckBox>("HistoryToggle")!.SetCurrentValue(CheckBox.IsCheckedProperty, false);
        var reply = new TaskCompletionSource<BrowserSettingsDto>();
        client.SaveReply = reply.Task;
        var saveTask = editor.SaveCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Check(field.IsReadOnly && !save.IsEffectivelyEnabled && !cancel.IsEffectivelyEnabled && !error.IsVisible, "Saving locks edits and commands.");
        Check(client.LastWrite == new BrowserSettingsDto(address, BrowserLinkOpenTarget.HostBrowser, false),
            "Saving the history switch preserves the current link target.");
        reply.SetResult(client.LastWrite!);
        Dispatcher.UIThread.RunJobs();
        Check(saveTask.IsCompletedSuccessfully && result == true && browser.HomePage!.AbsoluteUri == address && client.Saves == 2,
            "A successful retry applies the homepage and closes the dialog.");
        pendingRead.SetResult(BrowserSettingsDto.Default);
        Dispatcher.UIThread.RunJobs();
        Check(initialLoad.IsCompletedSuccessfully && browser.HomePage!.AbsoluteUri == address
            && browser.LinkOpenTarget == BrowserLinkOpenTarget.HostBrowser, "Late initial reads must not roll back saved settings.");
        browser.RecordBackgroundVisit(new Uri("https://private.test/"));
        Check(client.Visits == 0, "Disabled history skips the network call for background tabs.");
        var transfer = browser.CreateSettingsEditor(_ => { }, () => true, default);
        BrowserBackup? savedFile = null;
        transfer.TransferAsync(file => { savedFile = file; return Task.FromResult(true); }, null).GetAwaiter().GetResult();
        Check(savedFile != null && savedFile.Data.SequenceEqual(client.ExportFile.Data) && savedFile.Data != client.ExportFile.Data && transfer.HasMessage && !transfer.HasError, "Backup passes encrypted bytes to the picker.");
        transfer.TransferAsync(null, () => Task.FromResult(savedFile)).GetAwaiter().GetResult();
        Check(transfer.HasMessage && !transfer.HasError && client.Restores == 1 &&
            client.LastRestore?.Data != savedFile!.Data && client.LastRestore!.Data.SequenceEqual(savedFile.Data),
            "The selected backup restores once from a snapshot.");
        foreach (var invalid in new[] { BrowserFixtureClient.Envelope("guardian.workload"),
                     BrowserFixtureClient.Envelope(watermark: 1), new BrowserBackup([1]) })
        {
            client.ExportFile = invalid;
            var prompted = false;
            transfer.TransferAsync(_ => { prompted = true; return Task.FromResult(true); }, null).GetAwaiter().GetResult();
            Check(!prompted && transfer.HasError, "Invalid exports never open the save picker.");
            transfer.TransferAsync(null, () => Task.FromResult<BrowserBackup?>(invalid)).GetAwaiter().GetResult();
            Check(transfer.HasError && client.Restores == 1, "Invalid imports never reach the server.");
        }
        transfer.TransferAsync(null, () => Task.FromResult<BrowserBackup?>(null)).GetAwaiter().GetResult();
        Check(!transfer.HasMessage && !transfer.HasError && client.Restores == 1, "Cancelling never sends a restore.");
    }

    private static void Capture(BrowserMainView browser, int width, string output, string name)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(width, 620));
        bitmap.Render(browser);
        bitmap.Save(Path.Combine(output, name), PngBitmapEncoderOptions.Default);
    }

    private static void VerifyEntryActions(BrowserMainView browser, BrowserViewModel model, BrowserFixtureClient client)
    {
        var more = browser.FindControl<ListBox>("BookmarksList")!.GetVisualDescendants().OfType<Button>().First(button => button.Flyout is MenuFlyout);
        var popup = (MenuFlyout)more.Flyout!;
        popup.ShowAt(more); Dispatcher.UIThread.RunJobs();
        var items = popup.Items.OfType<MenuItem>().ToArray();
        Check(items.All(item => item.DataContext is BookmarkDto), "Row menus inherit their bookmark rather than the browser VM");
        Check(items.Single(item => item.Tag as string == "copy").Header as string == model.Text.Get("browser.copy_link"),
            "The bookmark popup resolves its action labels through the browser workspace.");
        var bookmark = (BookmarkDto)items[0].DataContext!;
        Uri? navigated = null;
        model.ViewNavigateRequested = uri => navigated = uri;
        var tabs = model.Tabs.Count;
        items.Single(item => item.Tag as string == "new-tab").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(model.Tabs.Count == tabs + 1 && navigated?.ToString() == bookmark.Url, "Row action opens the bookmark in a new tab");
        model.CloseSelectedTab();
        items.Single(item => item.Tag as string == "copy").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(TopLevel.GetTopLevel(browser)!.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == bookmark.Url, "Row action copies the complete URL");
        items.Single(item => item.Tag as string == "delete").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(!client.Bookmarks.Any(item => item.Id == bookmark.Id), "Row action deletes the selected bookmark");
        popup.Hide();
        model.SwitchToHistoryCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        more = browser.FindControl<ListBox>("HistoryList")!.GetVisualDescendants().OfType<Button>().First(button => button.Flyout is MenuFlyout);
        popup = (MenuFlyout)more.Flyout!;
        popup.ShowAt(more); Dispatcher.UIThread.RunJobs();
        items = popup.Items.OfType<MenuItem>().ToArray();
        Check(items.All(item => item.DataContext is BrowserHistoryRow), "History row menus inherit their presentation record");
        Check(items.Single(item => item.Tag as string == "delete").Header as string == model.Text.Get("browser.delete_history"),
            "The history popup resolves its action labels through the browser workspace.");
        var history = ((BrowserHistoryRow)items[0].DataContext!).Item;
        tabs = model.Tabs.Count;
        items.Single(item => item.Tag as string == "new-tab").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(model.Tabs.Count == tabs + 1 && navigated?.ToString() == history.Url, "History opens in a new tab");
        model.CloseSelectedTab();
        items.Single(item => item.Tag as string == "copy").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(TopLevel.GetTopLevel(browser)!.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == history.Url, "History copies its complete URL");
        items.Single(item => item.Tag as string == "delete").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(!client.History.Any(item => item.Id == history.Id) && !model.HistoryRows.Any(row => row.Item.Id == history.Id), "Deleting a visit updates the date-grouped list");
        popup.Hide();
        model.ViewNavigateRequested = null;
    }

    private static void VerifyHistoryGrouping()
    {
        var model = new BrowserViewModel(new BrowserFixtureClient(), Language);
        var now = DateTimeOffset.Now;
        for (var i = 0; i < 6; i++)
            model.History.Add(new HistoryEntryDto(Guid.NewGuid(), Guid.NewGuid(), $"Day {i}", $"https://day.test/{i}", 1, now, now.AddDays(-(i / 2))));
        Check(model.HistoryRows.Select(row => row.ShowDateHeading).SequenceEqual(new[] { true, false, true, false, true, false }), "History dates have one heading per contiguous day");
        model.History.RemoveAt(0);
        Check(model.HistoryRows[0].ShowDateHeading && model.HistoryRows[1].ShowDateHeading, "Deleting the first visit preserves date boundaries");
        model.History[1] = model.History[1] with { LastVisitedAt = now };
        Check(!model.HistoryRows[1].ShowDateHeading && model.HistoryRows[2].ShowDateHeading, "Replacing a visit updates its following date boundary");
        model.History.Clear();
        Check(model.HistoryRows.Count == 0 && !model.HasHistory, "Clearing history resets the grouped list and empty state");
        model.SwitchToHistoryCommand.Execute(null);
        Check(model.IsHistoryEmpty && !model.IsBookmarksEmpty, "Only the current category's empty state is shown");
        model.SwitchToBookmarksCommand.Execute(null);
        Check(model.IsBookmarksEmpty && !model.IsHistoryEmpty, "Empty state follows the category selector");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void VerifyAddressInput()
    {
        var model = new BrowserViewModel(new BrowserFixtureClient(), Language);
        Uri? navigated = null;
        model.ViewNavigateRequested = uri => navigated = uri;
        foreach (var (input, expected) in new[]
        {
            (" https://192.168.1.9:5000/ ", "https://192.168.1.9:5000/"),
            ("example.test/path", "https://example.test/path"),
            ("localhost:5000", "http://localhost:5000/"),
            ("127.0.0.1:5000", "http://127.0.0.1:5000/"),
            ("[::1]:5000", "http://[::1]:5000/")
        })
        {
            navigated = null;
            model.NavigateCommand.ExecuteAsync(input).GetAwaiter().GetResult();
            Check(navigated?.AbsoluteUri == expected, $"Address normalizes correctly: {input}");
        }
        foreach (var input in new[] { "search words", "read.example\tmore", "read.example\nmore", "中文搜索" })
        {
            navigated = null;
            model.NavigateCommand.ExecuteAsync(input).GetAwaiter().GetResult();
            Check(navigated?.Host == "www.bing.com" && Uri.UnescapeDataString(navigated.Query) == "?q=" + input,
                "Search text including whitespace is encoded without changing the query");
        }
        var original = model.SelectedTab!.Source;
        foreach (var input in new string?[]
        {
            null, "", " \t\n ", "https://", "https://[broken.example/", "[broken.example",
            "https://example.test:invalid", "example.test:invalid", "localhost:70000", "https://example.test:70000"
        })
        {
            navigated = null;
            model.NavigateCommand.ExecuteAsync(input).GetAwaiter().GetResult();
            Check(navigated is null && model.SelectedTab.Source == original, $"Invalid address is rejected without throwing or replacing the current tab: {input}");
            var expectedStatus = Language.CurrentLanguage.Split('-', 2)[0] switch
            {
                "zh" => "无效地址",
                "ja" => "アドレスが無効です",
                _ => "Invalid address",
            };
            Check(model.StatusText.ToString() == expectedStatus, "Invalid address reports the localized status");
        }
        Console.WriteLine("PASS: Browser malformed-address regression and URL/search normalization.");
    }
}

internal sealed class BrowserFixtureClient : IBrowserData
{
    private readonly Guid _user = Guid.NewGuid();
    public List<BookmarkDto> Bookmarks { get; }
    public List<HistoryEntryDto> History { get; }
    public BrowserFixtureClient(int bookmarkCount = 150, int historyCount = 130)
    {
        Bookmarks = Enumerable.Range(0, bookmarkCount).Select(i => new BookmarkDto(Guid.NewGuid(), _user, $"Example {i:D3}", $"https://example.test/{i}", DateTimeOffset.UtcNow)).ToList();
        History = Enumerable.Range(0, historyCount).Select(i => new HistoryEntryDto(Guid.NewGuid(), _user, $"Visit {i:D3}", $"https://history.test/{i}", 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(-(i / 3)))).ToList();
    }
    public BrowserSettingsDto Settings { get; set; } = BrowserSettingsDto.Default;
    public BrowserSettingsDto? LastWrite { get; private set; }
    public Task<BrowserSettingsDto>? SettingsReply { get; set; }
    public Task<BrowserSettingsDto>? SaveReply { get; set; }
    public int Saves { get; private set; }
    public Task<BrowserSettingsDto> GetSettingsAsync(CancellationToken ct = default) => SettingsReply ?? Task.FromResult(Settings);
    public Task<BrowserSettingsDto> SaveSettingsAsync(BrowserSettingsDto settings, CancellationToken ct = default)
    {
        Saves++;
        LastWrite = settings;
        return SaveReply ?? Task.FromResult(settings);
    }
    public Task<IReadOnlyList<BookmarkDto>> ListBookmarksAsync(int offset = 0, int limit = BrowserQueryLimits.DefaultPageSize, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<BookmarkDto>>(Bookmarks.Skip(offset).Take(limit).ToArray());
    public Task<BookmarkDto?> FindBookmarkAsync(string url, CancellationToken ct = default) =>
        Task.FromResult(Bookmarks.SingleOrDefault(x => x.Url == url));
    public Task<IReadOnlyList<HistoryEntryDto>> ListHistoryAsync(int offset = 0, int limit = BrowserQueryLimits.DefaultPageSize, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<HistoryEntryDto>>(History.Skip(offset).Take(limit).ToArray());
    public Task<BookmarkDto> AddBookmarkAsync(string title, string url, CancellationToken ct = default)
    {
        var item = new BookmarkDto(Guid.NewGuid(), _user, title, url, DateTimeOffset.UtcNow); Bookmarks.Add(item); return Task.FromResult(item);
    }
    public int Visits { get; private set; }
    public int Restores { get; private set; }
    public Task<HistoryEntryDto> RecordVisitAsync(string title, string url, CancellationToken ct = default)
    {
        Visits++;
        return Task.FromResult(new HistoryEntryDto(Guid.NewGuid(), _user, title, url, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
    }
    public Task DeleteBookmarkAsync(Guid id, CancellationToken ct = default) { Bookmarks.RemoveAll(x => x.Id == id); return Task.CompletedTask; }
    public Task DeleteHistoryAsync(Guid id, CancellationToken ct = default) { History.RemoveAll(x => x.Id == id); return Task.CompletedTask; }
    public int Approvals { get; private set; }
    public int Revocations { get; private set; }
    public bool Mismatch { get; set; }
    public bool LostRevocation { get; set; }
    public BookmarkUninstallAuthorization? LastApproval { get; private set; }
    public Task<BookmarkRemovalReview> ReviewBookmarkUninstallAsync(CancellationToken ct = default) =>
        Task.FromResult(new BookmarkRemovalReview($"uplan-{Guid.NewGuid():N}", BookmarkRemovalReview.Target, Bookmarks.Count,
            DateTimeOffset.UtcNow.AddMinutes(2), "uninstall-proof"));
    public Task<BookmarkUninstallAuthorization> AuthorizeBookmarkUninstallAsync(BookmarkRemovalRequest request, CancellationToken ct = default)
    {
        if (request.ConfirmedDataId != BookmarkRemovalReview.Target || request.Review.Proof != "uninstall-proof")
            throw new InvalidOperationException();
        Approvals++;
        LastApproval = new(request.Review.PlanId, "bkm-" + new string('b', 64), Bookmarks.Count + (Mismatch ? 1 : 0), request.Review.ExpiresAt);
        return Task.FromResult(LastApproval);
    }
    public Task RevokeBookmarkUninstallAsync(string authorizationId, CancellationToken ct = default)
    {
        if (authorizationId != LastApproval?.AuthorizationId) throw new InvalidOperationException();
        Revocations++;
        if (LostRevocation) throw new IOException(authorizationId);
        return Task.CompletedTask;
    }
    public HistoryUninstallAuthorization? LastHistoryApproval { get; private set; }
    public Task<HistoryRemovalReview> ReviewHistoryUninstallAsync(CancellationToken ct = default) =>
        Task.FromResult(new HistoryRemovalReview($"uplan-{Guid.NewGuid():N}", HistoryRemovalReview.Target, History.Count,
            DateTimeOffset.UtcNow.AddMinutes(2), "uninstall-proof"));
    public Task<HistoryUninstallAuthorization> AuthorizeHistoryUninstallAsync(HistoryRemovalRequest request, CancellationToken ct = default)
    {
        if (request.ConfirmedDataId != HistoryRemovalReview.Target || request.Review.Proof != "uninstall-proof")
            throw new InvalidOperationException();
        Approvals++;
        LastHistoryApproval = new(request.Review.PlanId, "hst-" + new string('b', 64), History.Count + (Mismatch ? 1 : 0), request.Review.ExpiresAt);
        return Task.FromResult(LastHistoryApproval);
    }
    public Task RevokeHistoryUninstallAsync(string authorizationId, CancellationToken ct = default)
    {
        if (authorizationId != LastHistoryApproval?.AuthorizationId) throw new InvalidOperationException();
        Revocations++;
        if (LostRevocation) throw new IOException(authorizationId);
        return Task.CompletedTask;
    }
    public Task<BookmarkRemovalReview> ReviewBookmarkRemovalAsync(CancellationToken ct = default) =>
        Task.FromResult(new BookmarkRemovalReview($"uplan-{Guid.NewGuid():N}", BookmarkRemovalReview.Target, Bookmarks.Count,
            DateTimeOffset.UtcNow.AddMinutes(1), "proof"));
    public Task<BookmarkRemovalReceipt> RemoveBookmarksAsync(BookmarkRemovalRequest request, CancellationToken ct = default)
    {
        if (request.ConfirmedDataId != BookmarkRemovalReview.Target || request.Review.Count != Bookmarks.Count)
            throw new InvalidOperationException();
        Bookmarks.Clear();
        LastReceipt = new BookmarkRemovalReceipt(request.Review.PlanId, request.Review.DataId, request.Review.Count);
        RemovalCalls++;
        if (LoseRemovalResponse) throw new IOException("Reply lost");
        return Task.FromResult(LastReceipt);
    }
    public int RemovalCalls { get; private set; }
    public int ReceiptReads { get; private set; }
    public bool LoseRemovalResponse { get; set; }
    public bool ReceiptOffline { get; set; }
    private BookmarkRemovalReceipt? LastReceipt { get; set; }
    public Task<BookmarkRemovalReceipt> GetBookmarkRemovalReceiptAsync(string planId, CancellationToken ct = default)
    {
        ReceiptReads++;
        if (ReceiptOffline) throw new IOException("Offline");
        return Task.FromResult(LastReceipt?.PlanId == planId ? LastReceipt : throw new InvalidOperationException());
    }
    public static BrowserBackup Envelope(string domain = "browser.bookmarks", long watermark = 0) =>
        new(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            Manifest = new RelaxKonOS.Protocol.Stateless.BusinessStateBundleManifest(Guid.NewGuid(), domain,
                Guid.NewGuid().ToString(), Guid.NewGuid(), DateTimeOffset.UtcNow, new string('A', 64), new string('B', 64), watermark, 1),
            Nonce = new byte[12], Tag = new byte[16], Ciphertext = new byte[] { 1 }
        }));
    public BrowserBackup ExportFile { get; set; } = Envelope();
    public BrowserBackup? LastRestore { get; private set; }
    public Task<BrowserBackup> BackupBookmarksAsync(CancellationToken ct = default) => Task.FromResult(ExportFile);
    public Task<BrowserRestoreResult> RestoreBookmarksAsync(BrowserBackup backup, CancellationToken ct = default)
    {
        LastRestore = backup;
        Restores++;
        return Task.FromResult(new BrowserRestoreResult(0, Bookmarks.Count));
    }
    public Task<HistoryRemovalReview> ReviewHistoryRemovalAsync(CancellationToken ct = default) =>
        Task.FromResult(new HistoryRemovalReview($"uplan-{Guid.NewGuid():N}", HistoryRemovalReview.Target, History.Count,
            DateTimeOffset.UtcNow.AddMinutes(1), "proof"));
    public Task<HistoryRemovalReceipt> RemoveHistoryAsync(HistoryRemovalRequest request, CancellationToken ct = default)
    {
        if (request.ConfirmedDataId != HistoryRemovalReview.Target || request.Review.Count != History.Count)
            throw new InvalidOperationException();
        History.Clear();
        LastHistoryReceipt = new HistoryRemovalReceipt(request.Review.PlanId, request.Review.DataId, request.Review.Count);
        RemovalCalls++;
        if (LoseRemovalResponse) throw new IOException("Reply lost");
        return Task.FromResult(LastHistoryReceipt);
    }
    private HistoryRemovalReceipt? LastHistoryReceipt { get; set; }
    public Task<HistoryRemovalReceipt> GetHistoryRemovalReceiptAsync(string planId, CancellationToken ct = default)
    {
        ReceiptReads++;
        if (ReceiptOffline) throw new IOException("Offline");
        return Task.FromResult(LastHistoryReceipt?.PlanId == planId ? LastHistoryReceipt : throw new InvalidOperationException());
    }
}
