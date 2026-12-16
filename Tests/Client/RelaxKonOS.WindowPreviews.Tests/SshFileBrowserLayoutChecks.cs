using RelaxKonOS.UI.SshFiles.Views;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using Avalonia;
using RelaxKonOS.AppSDK;
using AppContext = System.AppContext;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.Workspace.SystemStyles;
using RelaxKonOS.WindowManager;
using CoreRect = RelaxKonOS.Core.Primitives.Rect;

internal static class SshFileBrowserLayoutChecks
{
    public static void Run(ShellSettings settings)
    {
        CheckExternalSessionBinding();
        Task.Run(SshExplorerBindingChecks.RunAsync).GetAwaiter().GetResult();
        CheckLateResponses();
        CheckRefreshFailures();
        CheckTabSelection();
        CheckAddressHistory();
        foreach (var picker in new[] { false, true })
            for (var mode = 0; mode < 4; mode++) CheckParentReturn(mode, picker);
        for (var mode = 0; mode < 4; mode++)
        {
            CheckRenameFocus(mode);
            CheckRenameResult(mode);
        }
        var original = settings.ToPreferences();
        var labels = RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>();
        // Disconnected session and local fixtures keep layout checks independent of an SSH host.
        var view = CreateView(new SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!)));
        Set("_path", "/home/demo/workspace");
        Set("_entries", new[] {
            new SshFileEntry("src", "/home/demo/workspace/src", true, false, 0, DateTime.Now, labels),
            new SshFileEntry("photo.png", "/home/demo/workspace/photo.png", false, false, 12345, DateTime.Now, labels),
            new SshFileEntry("app.cs", "/home/demo/workspace/app.cs", false, false, 120, DateTime.Now, labels),
            new SshFileEntry(".hidden", "/home/demo/workspace/.hidden", false, false, 8, DateTime.Now, labels) });
        Invoke("BuildBreadcrumbs"); Invoke("ApplyView");
        var canvas = new Canvas();
        var host = new Window { Width = 1100, Height = 800, Content = canvas };
        var manager = new RelaxKonOS.WindowManager.WindowManager();
        try
        {
            host.Show(); Pump(); manager.Attach(canvas); manager.SetHostBounds(new CoreRect(0, 0, 1100, 800));
            var window = manager.Create(new WindowCreateOptions(new AppId("test.ssh-files"), "SSH files", view, new CoreRect(10, 10, 960, 640)));
            view.AttachWindowHeader(window);
            CheckBreadcrumbs();
            CheckTabs();
            CheckOptimizations();
            foreach (var style in new[] { SystemStyleIds.WindowsLike, SystemStyleIds.MacOsLike, SystemStyleIds.UbuntuLike })
            foreach (var dark in new[] { false, true })
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            foreach (var width in new[] { 960, 760, 620, 480, 320 })
            {
                settings.SystemStyleId = style;
                settings.Appearance = settings.Appearance with { Mode = dark ? ThemeKind.Dark : ThemeKind.Light };
                settings.Language = language;
                if (style == SystemStyleIds.WindowsLike && width == 320)
                    CheckDialogs(host, labels, language, dark);
                window.View.Width = width;
                window.Info.Bounds = new CoreRect(10, 10, width, 640);
                Pump(); host.UpdateLayout(); Pump();
                Check(view.FindControl<TextBlock>("StatusText")!.Text == string.Format(
                    RelaxKonOS.Client.Localization.LocalizedText.Get("ssh_files.cut_ready", "Ready to move: {0}"), 1),
                    "SSH dynamic status retained the previous language.");
                var status = view.FindControl<TextBlock>("StatusText")!;
                var summary = view.FindControl<TextBlock>("SummaryText")!;
                Check(Grid.GetRow(status) == (view.Bounds.Width < 480 ? 1 : 0)
                    && Equals(ToolTip.GetTip(status), status.Text) && Equals(ToolTip.GetTip(summary), summary.Text),
                    "SSH status and counts must remain available when the width or language changes.");
                Check(status.Bounds.Top >= summary.Bounds.Bottom || status.Bounds.Left >= summary.Bounds.Right,
                    "SSH command feedback overlaps the item count.");
                var rows = view.FindControl<DataGrid>("EntriesGrid")!;
                var displayedText = rows.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToArray();
                Check(displayedText.Contains(RelaxKonOS.Client.Localization.LocalizedText.Get("ssh_files.folder", "Folder"))
                    && displayedText.Contains(RelaxKonOS.Client.Localization.LocalizedText.Get("ssh_files.file", "File")),
                    "SSH file type labels retained the previous language.");
                var bar = view.FindControl<Border>("CommandToolbar")!;
                Check(bar.Bounds.Height <= 50 && view.FindControl<Grid>("EntriesHost")!.Bounds.Height > 250,
                    "SSH tabs displaced the command bar or compressed the file list.");
                var actions = bar.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
                foreach (var action in actions)
                {
                    var point = action.TranslatePoint(default, bar)!.Value;
                    Check(point.X >= 0 && point.X + action.Bounds.Width <= bar.Bounds.Width,
                        $"{style}/{language}/{width}: SSH command {action.Name} overflows.");
                    Check(Math.Abs(point.Y - actions[0].TranslatePoint(default, bar)!.Value.Y) < 1, "SSH toolbar wraps.");
                }
                FusedApplicationChecks.CheckOverflow(view, true);
                Check(view.FindControl<Button>("MoreActionsButton")!.IsEffectivelyVisible, "SSH overflow entry disappeared.");
                Check(Equals(ToolTip.GetTip(view.FindControl<Button>("CompactSearchButton")!),
                    labels.Get("ssh_files.search", "Filter this folder")), "SSH toolbar labels retained the previous language.");
                var navigation = view.FindControl<Border>("NavigationToolbar")!;
                Check(view.FindControl<Button>("CompactSearchButton")!.IsVisible == (navigation.Bounds.Width < 600),
                    "SSH search did not adapt to the fused navigation width.");
                Check(view.FindControl<Grid>("FileContentGrid")!.ColumnDefinitions[0].ActualWidth == (view.Bounds.Width < 620 ? 0 : 210),
                    "SSH sidebar did not collapse in a narrow window.");
                Check(navigation.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
                    .Where(path => Math.Abs(path.StrokeThickness - 1.2) < 0.01).All(path => path.Stroke is not null),
                    "Fusing SSH navigation lost toolbar icon strokes.");
                if (width == 960)
                {
                    var inline = view.FindControl<TextBox>("SearchBox")!;
                    inline.SetCurrentValue(TextBox.TextProperty, " .PNG　phoTO "); Pump();
                    inline.Focus();
                    host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                    host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null); Pump();
                    Check(view.FindControl<Grid>("EntriesHost")!.IsKeyboardFocusWithin &&
                        view.FindControl<DataGrid>("EntriesGrid")!.SelectedItem is SshFileEntry { Name: "photo.png" },
                        "The inline SSH filter must focus the first matching entry.");
                    var clearInline = view.FindControl<Button>("ClearFilterButton")!;
                    Check(clearInline.IsEffectivelyVisible && Equals(ToolTip.GetTip(clearInline),
                        labels.Get("ssh_files.clear_filter", "Clear filter")), "Inline clear must follow the workspace language.");
                    var center = clearInline.TranslatePoint(new Point(clearInline.Bounds.Width / 2, clearInline.Bounds.Height / 2), host)!.Value;
                    host.MouseDown(center, MouseButton.Left); host.MouseUp(center, MouseButton.Left); Pump();
                    Check(view.SearchText == "" && !clearInline.IsVisible, "Clicking inline clear must restore the folder.");
                }
                view.SearchText = "missing-file";
                Pump(); host.UpdateLayout();
                var reset = view.FindControl<Button>("ResetEntryFilter")!;
                Check(reset.IsEffectivelyVisible && reset.Bounds.Width > 0 && reset.Bounds.Width <= width &&
                    Equals(reset.Content, labels.Get("ssh_files.clear_filter", "Clear filter")),
                    "The empty SSH list offers a localized filter reset.");
                var resetPoint = reset.TranslatePoint(new Point(reset.Bounds.Width / 2, reset.Bounds.Height / 2), host)!.Value;
                host.MouseDown(resetPoint, MouseButton.Left); host.MouseUp(resetPoint, MouseButton.Left); Pump();
                Check(view.SearchText == "" && !reset.IsEffectivelyVisible &&
                    view.FindControl<DataGrid>("EntriesGrid")!.ItemsSource.Cast<SshFileEntry>().Count() == 3,
                    "Resetting the empty list restores only visible entries.");
                if (style == SystemStyleIds.WindowsLike && language == "en-US" && width is 960 or 320)
                {
                    var directory = Path.Combine(AppContext.BaseDirectory, "preview-qa", "ssh-files");
                    Directory.CreateDirectory(directory);
                    using var rendered = new RenderTargetBitmap(new PixelSize(width + 20, 660));
                    rendered.Render(host);
                    rendered.Save(Path.Combine(directory, $"{(dark ? "dark" : "light")}-{width}.png"), new PngBitmapEncoderOptions());
                }
            }
            FusedApplicationChecks.CheckOverflowFocus(host, view, ResizeSearch);
            ResizeSearch(320);
            view.FocusSearchBox(); Pump();
            var compact = view.FindControl<TextBox>("CompactSearchBox")!;
            Check(ReferenceEquals(host.FocusManager?.GetFocusedElement(), compact), "Compact SSH search did not focus its popup.");
            void ResizeSearch(int width)
            {
                window.View.Width = width;
                window.Info.Bounds = new CoreRect(10, 10, width, 640);
                Pump(); host.UpdateLayout(); Pump();
            }
            compact.SetCurrentValue(TextBox.TextProperty, "photo.png"); Pump();
            compact.SelectionStart = 2;
            compact.SelectionEnd = 5;
            ResizeSearch(960);
            var expanded = view.FindControl<TextBox>("SearchBox")!;
            Check(expanded.IsFocused && expanded.SelectedText == "oto" && view.SearchText == "photo.png",
                "Expanding SSH search should preserve focus and the selected substring.");
            expanded.SelectionStart = 6;
            expanded.SelectionEnd = 9;
            ResizeSearch(320);
            Check(compact.IsFocused && compact.SelectedText == "png" && view.SearchText == "photo.png",
                "Narrowing SSH search should reopen the filter with its selection intact.");
            compact.SetCurrentValue(TextBox.TextProperty, "hidden ．ｈｉｄ"); Pump();
            Check(!view.FindControl<DataGrid>("EntriesGrid")!.ItemsSource.Cast<SshFileEntry>().Any(),
                "A multi-term match cannot expose a hidden SSH entry.");
            compact.SetCurrentValue(TextBox.TextProperty, "photo   .cs"); Pump();
            var indicator = view.FindControl<Control>("FilterIndicator")!;
            var noMatch = view.FindControl<TextBlock>("NoFilterMatches")!;
            var clear = view.FindControl<Button>("ClearCompactFilterButton")!;
            Check(indicator.IsEffectivelyVisible && clear.IsEffectivelyVisible && noMatch.IsEffectivelyVisible,
                "An unmatched SSH filter must remain visible after the file list empties.");
            clear.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Pump();
            Check(view.SearchText == "" && !indicator.IsVisible && !noMatch.IsVisible &&
                view.FindControl<DataGrid>("EntriesGrid")!.ItemsSource.Cast<SshFileEntry>().Count() == 3,
                "Clear must restore visible SSH entries without exposing hidden files.");
            Check(view.FindControl<DataGrid>("EntriesGrid")!.IsKeyboardFocusWithin, "Clear did not return focus to the file grid.");
            view.FocusSearchBox(); Pump();
            compact.SetCurrentValue(TextBox.TextProperty, "．ＰＮＧ　photo"); Pump();
            Check(view.SearchText == "．ＰＮＧ　photo" && RelaxKonOS.UI.FileBrowser.FileName.CreateFilter("photo .png")("ＰＨＯＴＯ．png"),
                "Width matching works both ways without rewriting the SSH query.");
            Check(view.FindControl<DataGrid>("EntriesGrid")!.ItemsSource.Cast<SshFileEntry>().Single().Name == "photo.png",
                "Compact SSH search matches reversed name and extension fragments.");
            compact.SetCurrentValue(TextBox.TextProperty, "missing-photo"); Pump();
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Pump();
            Check(compact.IsFocused && compact.SelectedText == "missing-photo", "SSH compact filter selects unmatched input.");
            compact.SetCurrentValue(TextBox.TextProperty, "photo"); Pump();
            Check(view.SearchText == "photo" && view.FindControl<DataGrid>("EntriesGrid")!.ItemsSource.Cast<SshFileEntry>().Single().Name == "photo.png",
                "Compact SSH search does not filter the same entries as inline search.");
            host.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
            host.KeyRelease(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null); Pump();
            Check(view.FindControl<Grid>("EntriesHost")!.IsKeyboardFocusWithin &&
                view.FindControl<DataGrid>("EntriesGrid")!.SelectedItem is SshFileEntry { Name: "photo.png" } &&
                view.SearchText == "photo", "SSH search enters the last match without opening it.");
            view.FocusSearchBox(); Pump();
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
            Check(view.SearchText == "", "Escape did not clear SSH filtering.");
            var entries = view.FindControl<DataGrid>("EntriesGrid")!;
            entries.SelectedItem = entries.ItemsSource.Cast<SshFileEntry>().First(file => !file.IsDirectory); Pump();
            Check(view.FindControl<MenuItem>("OverflowCopy")!.IsEnabled && view.FindControl<MenuItem>("OverflowRename")!.IsEnabled,
                "Overflow operations did not track the selected SSH file.");
            entries.SelectedItem = null; Pump();
            Check(!view.FindControl<MenuItem>("OverflowCopy")!.IsEnabled && !view.FindControl<MenuItem>("OverflowRename")!.IsEnabled,
                "Overflow operations stayed enabled after clearing selection.");
            var picker = CreateView(new SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!)), selectPackage: _ => { });
            var pickerWindow = manager.Create(new WindowCreateOptions(new AppId("test.ssh-picker"), "Choose package", picker, new CoreRect(0, 0, 320, 480)));
            picker.AttachWindowHeader(pickerWindow); Pump();
            Check(!pickerWindow.View.HasTitleBarContent && !picker.FindControl<StackPanel>("FileActions")!.IsVisible,
                "Package picker acquired app chrome or file mutation buttons.");
            picker.NewTab();
            Check(picker.Tabs.Count == 0 && !picker.FindControl<Grid>("HeaderTabs")!.IsVisible,
                "Package picker acquired multiple tabs.");
            var inventory = typeof(SshFileBrowserView).GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic)!;
            inventory.SetValue(picker, new[] {
                new SshFileEntry(".hidden.zip", "/.hidden.zip", false, false, 8, DateTime.Now, labels),
                new SshFileEntry("notes.txt", "/notes.txt", false, false, 8, DateTime.Now, labels) });
            picker.SearchText = "missing";
            Pump();
            Check(!picker.FindControl<Button>("ResetEntryFilter")!.IsEffectivelyVisible,
                "Hidden and unsupported files cannot offer an ineffective picker reset.");
            picker.SearchText = "";
            var pickedFixture = new SshFileEntry("release.zip", "/release.zip", false, false, 8, DateTime.Now, labels);
            typeof(SshFileBrowserView).GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(picker, new[] { pickedFixture });
            typeof(SshFileBrowserView).GetMethod("ApplyView", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(picker, null);
            var pickerGrid = picker.FindControl<DataGrid>("EntriesGrid")!;
            pickerGrid.SelectedItem = pickedFixture;
            Pump();
            pickerGrid.Focus();
            host.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
            host.KeyRelease(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
            Pump();
            Check(pickerGrid.ContextMenu is { IsOpen: true } pickerMenu &&
                pickerMenu.Items.OfType<Control>().Where(item => item.IsVisible).Select(item => item.Name)
                    .SequenceEqual(["OpenMenuItem", "RefreshMenuItem"]) &&
                picker.FindControl<MenuItem>("OpenMenuItem")!.IsFocused,
                "The SSH package menu should offer only opening the selected bundle and refreshing.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump();
            picker.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F2 });
            picker.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.X, KeyModifiers = KeyModifiers.Control });
            picker.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Delete }); Pump();
            Check(!pickedFixture.IsEditing && pickedFixture.CutOpacity == 1, "SSH package picker allowed rename/cut shortcuts.");
            Check(!picker.CanTransferEntries(view, [pickedFixture], "/target", true), "SSH picker accepted a file drop.");
            Console.WriteLine("PASS: SSH file browser toolbar across styles, themes, languages and 5 widths; compact filtering, icon strokes and picker isolation.");
        }
        finally { host.Close(); settings.Apply(original); Pump(); }

        void Set(string name, object value) => typeof(SshFileBrowserView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(view, value);
        void Invoke(string name) => typeof(SshFileBrowserView).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(view, null);

        void CheckBreadcrumbs()
        {
            var scroll = view.FindControl<ScrollViewer>("BreadcrumbScroll")!;
            var longFolder = new string('w', 120) + "-reports";
            var parent = "/home/demo/workspace/projects/annual/" + longFolder;
            Set("_path", parent + "/archives");
            scroll.Width = 220;
            Invoke("BuildBreadcrumbs"); Pump(); host.UpdateLayout();
            var parts = scroll.GetVisualDescendants().OfType<Button>().ToArray();
            Check(parts.Length >= 6 && scroll.Offset.X > 0 && parts[^1].Focus(), "SSH reveals the current folder.");
            void Move(Key key, PhysicalKey physical)
            {
                host.KeyPress(key, RawInputModifiers.None, physical, null);
                host.KeyRelease(key, RawInputModifiers.None, physical, null);
                Pump(); host.UpdateLayout();
            }
            Move(Key.Home, PhysicalKey.Home);
            Check(parts[0].IsFocused && scroll.Offset.X < 1, "Home reveals the first SSH breadcrumb.");
            Move(Key.Right, PhysicalKey.ArrowRight);
            scroll.Width = 180; Pump(); host.UpdateLayout();
            Check(parts[1].IsFocused && parts[1].TranslatePoint(default, scroll) is { } origin &&
                origin.X >= -1 && origin.X + parts[1].Bounds.Width <= scroll.Viewport.Width + 1,
                "Resizing preserves the focused SSH ancestor.");
            Move(Key.Left, PhysicalKey.ArrowLeft);
            Check(parts[0].IsFocused, "Left returns to the previous SSH breadcrumb.");
            Move(Key.End, PhysicalKey.End);
            Check(parts[^1].IsFocused && scroll.Offset.X > 0, "End returns to the open SSH directory.");
            Move(Key.Left, PhysicalKey.ArrowLeft);
            var folder = parts[^2];
            Check(folder.IsFocused && folder.Bounds.Width <= scroll.Viewport.Width + 1 &&
                Avalonia.Automation.AutomationProperties.GetName(folder) == longFolder &&
                Equals(ToolTip.GetTip(folder), parent) && ToolTip.GetIsOpen(folder),
                "A long SSH folder fits and reveals its full path on keyboard focus.");
            Move(Key.End, PhysicalKey.End);
            Check(!ToolTip.GetIsOpen(folder) && !ToolTip.GetIsOpen(parts[^1]), "A short folder needs no keyboard tip.");
            var end = scroll.Offset.X;
            host.MouseWheel(scroll.TranslatePoint(new Point(80, 12), host)!.Value, new Vector(0, 1));
            Pump();
            Check(scroll.Offset.X < end, "Vertical wheel input scrolls the SSH path horizontally.");
            scroll.ClearValue(ScrollViewer.WidthProperty);
            Set("_path", "/home/demo/workspace"); Invoke("BuildBreadcrumbs"); Pump();
        }

        void CheckOptimizations()
        {
            Pump();
            var originalEntries = (SshFileEntry[])typeof(SshFileBrowserView).GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
            var grid = view.FindControl<DataGrid>("EntriesGrid")!;
            var sort = view.FindControl<ComboBox>("SortBox")!;
            var mode = view.FindControl<ComboBox>("ViewModeBox")!;
            var tabs = view.FindControl<ListBox>("FolderTabs")!;
            var scroller = view.FindControl<ScrollViewer>("TabScroller")!;
            var add = view.FindControl<Button>("NewTabButton")!;
            var left = view.FindControl<Button>("TabScrollLeft")!;
            var right = view.FindControl<Button>("TabScrollRight")!;
            Check(add.Parent is StackPanel row && ReferenceEquals(row.Parent, scroller)
                && ReferenceEquals(row.Children[^1], add), "SSH + does not follow the tabs in their scroll row.");
            Check(add.TranslatePoint(default, scroller) is { } origin && Math.Abs(origin.X - tabs.Bounds.Width - 4) < 1,
                "SSH + is detached from the final tab in a short strip.");
            var savedTabs = view.Tabs.ToArray();
            for (var index = 0; index < 18; index++) view.NewTab();
            Pump();
            Check(view.TabContentWidth == 72 && left.IsVisible && right.IsVisible,
                "Crowded SSH tabs did not stop at the Explorer floor and expose arrows.");
            Check(scroller.Extent.Width > scroller.Viewport.Width && scroller.Offset.X > 0,
                "Crowded SSH tabs did not scroll to their active tab.");
            Check(add.TranslatePoint(default, scroller) is { } crowded
                && crowded.X + add.Bounds.Width <= scroller.Viewport.Width + 1,
                "The final SSH tab left + outside the viewport.");
            var previewDirectory = Path.Combine(AppContext.BaseDirectory, "preview-qa", "ssh-files");
            Directory.CreateDirectory(previewDirectory);
            var tabHeader = view.FindControl<Grid>("HeaderTabs")!;
            using (var rendered = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(tabHeader.Bounds.Width), (int)Math.Ceiling(tabHeader.Bounds.Height))))
            {
                rendered.Render(tabHeader);
                rendered.Save(Path.Combine(previewDirectory, "crowded-tabs.png"), new PngBitmapEncoderOptions());
            }
            view.SwitchTab(view.Tabs[0]); Pump();
            Check(scroller.Offset.X == 0 && !left.IsEnabled && right.IsEnabled,
                "SSH first-tab selection did not reset scroll navigation.");
            Check(view.ScrollTabsBy(1) && scroller.Offset.X > 0 && left.IsEnabled,
                "SSH overflow scrolling did not update arrow states.");
            Check(view.ScrollTabsBy(-1) && scroller.Offset.X == 0, "SSH tabs cannot scroll back.");
            foreach (var tab in view.Tabs.Except(savedTabs).ToArray()) view.CloseTab(tab);
            Pump();
            Check(!left.IsVisible && !right.IsVisible && scroller.Offset.X == 0,
                "SSH tab arrows remained after closing overflow tabs.");

            var fixture = new[] {
                new SshFileEntry("file10.txt", "/demo/file10.txt", false, false, 10, DateTime.Now, labels),
                new SshFileEntry("folder20", "/demo/folder20", true, false, 0, DateTime.Now, labels),
                new SshFileEntry("file2.txt", "/demo/file2.txt", false, false, 2, DateTime.Now, labels),
                new SshFileEntry("folder3", "/demo/folder3", true, false, 0, DateTime.Now, labels) };
            Set("_entries", fixture); view.SearchText = "";
            sort.SelectedIndex = 0; view.FindControl<CheckBox>("DescendingBox")!.IsChecked = false;
            Invoke("ApplyView"); Pump();
            Check(grid.ItemsSource.Cast<SshFileEntry>().Select(entry => entry.Name)
                .SequenceEqual(["folder3", "folder20", "file2.txt", "file10.txt"]),
                "SSH names are not sorted naturally with folders first.");
            grid.SelectedItem = fixture[2];
            sort.SelectedIndex = 3; Pump();
            Check(ReferenceEquals(grid.SelectedItem, fixture[2]), "SSH sorting discarded selection.");
            view.FindControl<CheckBox>("DescendingBox")!.IsChecked = true; Pump();
            Check(grid.ItemsSource.Cast<SshFileEntry>().Take(2).All(entry => entry.IsDirectory),
                "Descending SSH sort moved folders behind files.");
            view.FindControl<Button>("CutButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Pump();
            Check(fixture[2].CutOpacity < 1 && fixture[0].CutOpacity == 1, "SSH cut items did not fade individually.");
            var session = (SshDesktopSession)typeof(SshFileBrowserView).GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
            var sibling = CreateView(session);
            var clipboardProperty = typeof(SshFileBrowserView).GetProperty("Clipboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Check(ReferenceEquals(clipboardProperty.GetValue(view), clipboardProperty.GetValue(sibling)),
                "SSH windows in one session do not share the file clipboard.");
            var isolated = CreateView(new SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!)));
            Check(!ReferenceEquals(clipboardProperty.GetValue(view), clipboardProperty.GetValue(isolated)),
                "SSH clipboard crosses connection boundaries.");
            Check(sibling.CanTransferEntries(view, [fixture[2]], "/elsewhere", true),
                "SSH transfer between windows of the same session was rejected.");
            view.FindControl<Button>("CopyButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Pump();
            Check(fixture[2].CutOpacity == 1, "Copy did not remove SSH cut dimming.");
            foreach (var key in new[] { Key.X, Key.F2, Key.Escape, Key.Delete })
            {
                var chord = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key,
                    KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift };
                view.RaiseEvent(chord); Pump();
                Check(!chord.Handled && !fixture[2].IsEditing && fixture[2].CutOpacity == 1 && grid.SelectedItems.Contains(fixture[2]),
                    $"Ctrl+Shift+{key} must not invoke an SSH file operation or clear selection.");
            }
            foreach (var index in new[] { 0, 1, 2, 3 })
            {
                mode.SelectedIndex = index; Pump();
                grid.SelectedItem = fixture[2];
                view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F2 }); Pump();
                var editor = view.GetVisualDescendants().OfType<TextBox>()
                    .FirstOrDefault(text => text.Classes.Contains("inline-rename") && text.IsEffectivelyVisible
                        && ReferenceEquals(text.DataContext, fixture[2]));
                Check(fixture[2].IsEditing && editor is not null, $"SSH inline rename is missing in view {index}.");
                Check(editor!.SelectionStart == 0 && editor.SelectionEnd == 5, "SSH rename did not preserve the file extension.");
                fixture[2].RenameDraft = "bad/name";
                editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter }); Pump();
                Check(fixture[2].IsEditing, "Invalid SSH rename dismissed its editor.");
                editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape }); Pump();
                Check(!fixture[2].IsEditing && fixture[2].Name == "file2.txt", "Escape did not cancel SSH inline rename.");
            }
            grid.SelectedItem = fixture[2];
            view.FindControl<Button>("CutButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var sharedClipboard = typeof(SshFileBrowserView).GetField("_sessionClipboard", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
            sharedClipboard.GetType().GetMethod("NotifyMoved")!.Invoke(sharedClipboard, [new[] { fixture[2].Path }]); Pump();
            Check(!grid.ItemsSource.Cast<SshFileEntry>().Any(entry => entry.Path == fixture[2].Path),
                "Completed SSH move left the source file visible.");
            Check(((System.Collections.IList)clipboardProperty.GetValue(sibling)!).Count == 0,
                "Completed SSH move left stale cut entries in the shared clipboard.");
            Check(view.CanTransferEntries(view, [fixture[2]], "/elsewhere", false), "Valid SSH move was rejected.");
            Check(!view.CanTransferEntries(view, [fixture[1]], "/demo/folder20/child", true), "SSH allows a folder to be copied into itself.");
            Check(!view.CanTransferEntries(view, [fixture[2]], "/demo", false), "SSH allows a no-op drag move.");
            Check(view.CanTransferEntries(view, [fixture[2]], "/demo", true), "SSH rejects same-folder copy.");
            var other = CreateView(new SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!)));
            Check(!other.CanTransferEntries(view, [fixture[2]], "/elsewhere", true), "SSH drag crosses connection boundaries.");
            Set("_busy", true);
            Check(!view.CanTransferEntries(view, [fixture[2]], "/elsewhere", true), "Busy SSH view accepts drops.");
            Set("_busy", false);
            mode.SelectedIndex = 0; sort.SelectedIndex = 0;
            view.FindControl<CheckBox>("DescendingBox")!.IsChecked = false;
            Set("_entries", originalEntries); view.SearchText = ""; Invoke("ApplyView"); Pump();
            Console.WriteLine("PASS: SSH tab overflow, trailing +, natural sorting, selection retention, cut dimming, inline rename in four views and transfer guards.");
        }

        void CheckTabs()
        {
            var first = view.ActiveTab;
            var history = (List<string>)typeof(SshFileBrowserView).GetField("_history", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
            history.AddRange(["/home/demo", "/home/demo/workspace"]); Set("_historyIndex", 1);
            view.SearchText = "photo";
            view.FindControl<ComboBox>("SortBox")!.SelectedIndex = 3;
            view.FindControl<CheckBox>("DescendingBox")!.IsChecked = true;
            view.FindControl<ComboBox>("ViewModeBox")!.SelectedIndex = 1;
            view.NewTab(); Pump();
            var second = view.ActiveTab;
            Check(view.Tabs.Count == 2 && view.SearchText == "" && second.History.Count == 1,
                "New SSH tab did not start with independent history and filtering.");
            Set("_path", "/var/log");
            history.Clear(); history.Add("/var/log"); Set("_historyIndex", 0);
            view.SearchText = "app";
            view.FindControl<ComboBox>("ViewModeBox")!.SelectedIndex = 0;
            view.SwitchTab(first); Pump();
            Check(view.SearchText == "photo" && first.Path == "/home/demo/workspace"
                && first.History.Count == 2 && first.HistoryIndex == 1
                && view.FindControl<ComboBox>("SortBox")!.SelectedIndex == 3
                && view.FindControl<CheckBox>("DescendingBox")!.IsChecked == true
                && view.FindControl<ComboBox>("ViewModeBox")!.SelectedIndex == 1,
                "Switching SSH tabs lost location, history, filtering or view preferences.");
            view.SwitchTab(second); Pump();
            Check(view.SearchText == "app" && second.Path == "/var/log" && history.SequenceEqual(["/var/log"]),
                "SSH tabs shared navigation history or search text.");
            Set("_busy", true); Invoke("UpdateControls");
            view.NewTab(); view.SwitchTab(first); view.CloseTab(second);
            Check(view.Tabs.Count == 2 && ReferenceEquals(view.ActiveTab, second), "A busy SSH operation allowed tab changes.");
            Set("_busy", false); Invoke("UpdateControls");
            view.SwitchTab(first); view.CloseTab(second); Pump();
            Check(view.Tabs.Count == 1 && ReferenceEquals(view.ActiveTab, first) && view.SearchText == "photo",
                "Closing an inactive tab changed the active SSH location.");
            var closeRequested = false;
            view.CloseAction = () => closeRequested = true;
            view.CloseTab(first);
            Check(closeRequested, "Closing the last SSH tab did not request window closure.");
            view.CloseAction = null;
            view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.T, KeyModifiers = KeyModifiers.Control });
            Check(view.Tabs.Count == 2, "Ctrl+T did not create an SSH tab.");
            view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab, KeyModifiers = KeyModifiers.Control });
            Check(ReferenceEquals(view.ActiveTab, first), "Ctrl+Tab did not cycle SSH tabs.");
            const KeyModifiers reverse = KeyModifiers.Control | KeyModifiers.Shift;
            foreach (var key in new[] { Key.W, Key.T })
            {
                view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = reverse });
                Check(view.Tabs.Count == 2 && ReferenceEquals(view.ActiveTab, first), $"Ctrl+Shift+{key} changed SSH tabs.");
            }
            view.NewTab();
            view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab, KeyModifiers = reverse });
            Check(ReferenceEquals(view.ActiveTab, view.Tabs[1]), "Ctrl+Shift+Tab should select the previous SSH tab.");
            view.CloseTab(view.Tabs[2]);
            view.SwitchTab(first);
            view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.W, KeyModifiers = KeyModifiers.Control });
            Check(view.Tabs.Count == 1 && !ReferenceEquals(view.ActiveTab, first), "Ctrl+W did not close the active SSH tab.");
            // Keep two distinct locations in the layout screenshots.
            view.NewTab();
            Set("_path", "/var/log"); Invoke("BuildBreadcrumbs");
            view.NewTab(); view.CloseTab(view.ActiveTab); Pump();
            view.FindControl<ComboBox>("ViewModeBox")!.SelectedIndex = 0;
        }
    }

    private sealed class ConnectionToken : ISshFileConnection { }

    public class DeferredSession : DispatchProxy
    {
        public ISshFileConnection Endpoint = new ConnectionToken();
        public int RenameCalls;
        public Action<ulong>? Progress;
        public TaskCompletionSource<bool> Upload = new();
        private Task<bool> StartUpload(Action<ulong> progress)
        {
            Progress = progress;
            return Upload.Task;
        }
        public int DirectoryReads;
        private Task<(string, SshDirectoryItem[])> ReadDirectory()
        {
            DirectoryReads++;
            return Read.Task;
        }
        public TaskCompletionSource<bool>? RenameReply;
        private Task<bool> RejectRename()
        {
            RenameCalls++;
            return RenameReply?.Task ?? Task.FromResult(false);
        }
        public TaskCompletionSource<(string, SshDirectoryItem[])> Read = new();
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_Connection" => Endpoint,
            "get_IsConnected" => true,
            "ReadDirectoryAsync" => ReadDirectory(),
            "RenamePathAsync" => RejectRename(),
            "UploadFileAsync" => StartUpload((Action<ulong>)args![3]!),
            _ => throw new NotSupportedException(method?.Name)
        };
    }

    private static void CheckRenameResult(int mode)
    {
        var session = DispatchProxy.Create<ISshFileSession, DeferredSession>();
        var stub = (DeferredSession)session;
        SshDirectoryItem File(string name) => new(name, "/demo/" + name, false, false, 12, DateTime.Now);
        var others = Enumerable.Range(0, 120).Select(i => File($"file{i}.txt")).ToArray();
        stub.Read.SetResult(("/demo", [File("alpha.txt"), .. others]));
        var view = CreateView(session);
        var host = new Window { Content = view, Width = 720, Height = 460 };
        host.Show();
        try
        {
            Pump();
            view.FindControl<ComboBox>("ViewModeBox")!.SelectedIndex = mode;
            Pump(); host.UpdateLayout();
            var grid = view.FindControl<DataGrid>("EntriesGrid")!;
            void Rename(string name)
            {
                view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F2 });
                Pump();
                var editor = view.GetVisualDescendants().OfType<TextBox>()
                    .Single(box => box.Classes.Contains("inline-rename") && box.IsEffectivelyVisible);
                stub.Read = new();
                var source = ((SshFileEntry)grid.SelectedItem!).Path;
                stub.Read.SetResult(("/demo", [File(name), .. others.Where(item => item.Path != source)]));
                stub.RenameReply = new();
                stub.RenameReply.SetResult(true);
                editor.Text = name;
                editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Pump(); host.UpdateLayout();
            }
            grid.SelectedItem = grid.ItemsSource.Cast<SshFileEntry>().Single(f => f.Name == "alpha.txt");
            Rename("zulu.txt");
            Control list = grid.IsVisible ? grid : view.GetVisualDescendants().OfType<ListBox>()
                .Single(item => ReferenceEquals(item.ItemsSource, grid.ItemsSource));
            Check(grid.SelectedItem is SshFileEntry { Name: "zulu.txt" } && list.GetVisualDescendants().OfType<Control>()
                .Any(row => row is DataGridRow or ListBoxItem && ReferenceEquals(row.DataContext, grid.SelectedItem) &&
                    row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), list) is { } center &&
                    new Rect(list.Bounds.Size).Contains(center)), $"Rename lost its sorted result in mode {mode}.");
            view.SearchText = "zulu";
            Pump();
            Rename("final.txt");
            Check(view.SearchText == "zulu" && grid.SelectedItems.Count == 0 &&
                view.FindControl<TextBlock>("StatusText")!.Text?.Contains("final.txt") == true,
                $"A filtered rename must preserve the filter and identify the hidden result in mode {mode}.");
            bool Visible(string name) => list.GetVisualDescendants().OfType<Control>().Any(row =>
                row is DataGridRow or ListBoxItem && row.IsEffectivelyVisible &&
                row.DataContext is SshFileEntry item && item.Name == name &&
                row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), list) is { } center &&
                new Rect(list.Bounds.Size).Contains(center));
            view.SearchText = "";
            Pump(); host.UpdateLayout();
            Check(Visible("final.txt") && grid.SelectedItems.Count == 0 &&
                string.IsNullOrEmpty(view.FindControl<TextBlock>("StatusText")!.Text),
                $"Clearing the SSH filter must reveal the renamed file without selecting it in mode {mode}.");
            grid.SelectedItem = grid.ItemsSource.Cast<SshFileEntry>().Single(item => item.Name == "final.txt");
            Rename(".private");
            Check(!Visible(".private"), "Renaming must not enable hidden files.");
            view.FindControl<CheckBox>("HiddenBox")!.IsChecked = true;
            Pump(); host.UpdateLayout();
            Check(Visible(".private") && grid.SelectedItems.Count == 0,
                $"Showing hidden files must reveal the newly hidden name in mode {mode}.");
            view.SearchText = "file";
            Pump();
            grid.SelectedItem = grid.ItemsSource.Cast<SshFileEntry>().First();
            Rename("z-last.txt");
            var status = view.FindControl<TextBlock>("StatusText")!;
            Check(status.Text?.Contains("z-last.txt") == true, $"Expected a hidden result in mode {mode}: {status.Text}");
            var chosen = grid.ItemsSource.Cast<SshFileEntry>().First();
            if (list is ListBox icons) icons.SelectedItem = chosen;
            else grid.SelectedItem = chosen;
            Pump();
            Check(string.IsNullOrEmpty(status.Text),
                $"A new selection clears the pending SSH result in mode {mode}: {status.Text}, selected={grid.SelectedItems.Count}.");
            view.SearchText = "";
            Pump(); host.UpdateLayout();
            Check(Visible(chosen.Name) && ReferenceEquals(grid.SelectedItem, chosen),
                $"Clearing the filter keeps the user's newer selection in mode {mode}.");
        }
        finally { host.Close(); }
    }

    private static void CheckRenameFocus(int mode)
    {
        var session = DispatchProxy.Create<ISshFileSession, DeferredSession>();
        var stub = (DeferredSession)session;
        stub.Read.SetResult(("/demo", [new SshDirectoryItem("report.txt", "/demo/report.txt", false, false, 10, DateTime.Now)]));
        var browser = CreateView(session);
        var outside = new Button { Content = "Other window" };
        DockPanel.SetDock(outside, Dock.Top);
        var host = new Window { Content = new DockPanel { Children = { outside, browser } }, Width = 960, Height = 640 };
        host.Show();
        try
        {
            Pump(); host.UpdateLayout();
            browser.FindControl<ComboBox>("ViewModeBox")!.SelectedIndex = mode;
            Pump(); host.UpdateLayout();
            var grid = browser.FindControl<DataGrid>("EntriesGrid")!;
            var file = grid.ItemsSource.Cast<SshFileEntry>().Single();
            grid.SelectedItem = file;
            browser.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F2 });
            Pump();
            var editor = browser.GetVisualDescendants().OfType<TextBox>()
                .Single(box => box.Classes.Contains("inline-rename") && box.IsEffectivelyVisible);
            Check(editor.IsFocused, "F2 focuses the SSH filename.");
            var feedback = browser.FindControl<TextBlock>("StatusText")!;
            editor.Text = "changed.txt ";
            Pump();
            Check(feedback.Text == browser.Labels.Get("ssh_files.name_whitespace") && editor.IsFocused &&
                stub.RenameCalls == 0, $"View {mode} explains trailing spaces while typing.");
            editor.Text = "bad/name";
            Pump();
            Check(feedback.Text == browser.Labels.Get("explorer.status.file_name_invalid") && stub.RenameCalls == 0,
                $"View {mode} updates invalid path feedback before submission.");
            editor.Text = "changed.txt";
            Pump();
            Check(!feedback.IsVisible && editor.IsFocused, $"View {mode} removes the warning after correction.");
            Check(outside.Focus(), "The other window can take focus.");
            Pump();
            Check(stub.RenameCalls == 0 && outside.IsFocused && file.IsEditing && file.RenameDraft == "changed.txt",
                "Leaving the SSH browser must not submit or steal focus.");
            editor.Focus();
            editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Pump();
            Check(stub.RenameCalls == 1 && file.IsEditing && editor.IsFocused &&
                feedback.Text == browser.Labels.Get("ssh_files.exists"), "A rejected rename retains the editor.");
            stub.RenameReply = new();
            editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Check(editor.IsReadOnly && feedback.Text == browser.Labels.Get("ssh_files.renaming"),
                $"View {mode} must lock the submitted SSH name and report progress.");
            foreach (var (key, physical) in new[] { (Key.Escape, PhysicalKey.Escape), (Key.Enter, PhysicalKey.Enter) })
            {
                host.KeyPress(key, RawInputModifiers.None, physical, null);
                host.KeyRelease(key, RawInputModifiers.None, physical, null);
                Pump();
            }
            Check(stub.RenameCalls == 2 && file.IsEditing && file.RenameDraft == "changed.txt",
                $"View {mode} must ignore cancel and repeat while the rename is pending.");
            Check(outside.Focus(), "Another window can take focus during a pending rename.");
            stub.RenameReply.SetResult(false);
            Pump();
            Check(stub.RenameCalls == 2 && outside.IsFocused && file.IsEditing && !editor.IsReadOnly,
                "A late refusal must not steal focus or discard the SSH draft.");
            editor.Focus();
            stub.RenameReply = null;
            Check(browser.FindControl<TextBox>("SearchBox")!.Focus(), "The SSH search box can take focus.");
            Pump();
            Check(stub.RenameCalls == 3 && file.IsEditing, "Moving to SSH search commits exactly once.");
            editor.Focus();
            stub.Endpoint = new ConnectionToken();
            editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Pump();
            Check(stub.RenameCalls == 3 && !file.IsEditing, "An old rename must never reach a replacement connection.");

            stub.RenameReply = new();
            grid.SelectedItem = file;
            browser.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F2 });
            Pump();
            editor = browser.GetVisualDescendants().OfType<TextBox>()
                .Single(box => box.Classes.Contains("inline-rename") && box.IsEffectivelyVisible);
            editor.Text = "final.txt";
            editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Check(editor.IsReadOnly && stub.RenameCalls == 4, "The next SSH rename has its own request.");
            var reads = stub.DirectoryReads;
            stub.Endpoint = new ConnectionToken();
            stub.RenameReply.SetResult(true);
            Pump();
            Check(!file.IsEditing && !editor.IsReadOnly && stub.DirectoryReads == reads,
                "Late SSH success cannot refresh the replacement connection or leave an editor locked.");
        }
        finally { host.Close(); }
    }

    private static void CheckParentReturn(int mode, bool picker)
    {
        var session = DispatchProxy.Create<ISshFileSession, DeferredSession>();
        var stub = (DeferredSession)session;
        stub.Read.SetResult(("/demo/folder185", []));
        var selected = false;
        var view = CreateView(session, picker ? _ => selected = true : null);
        var host = new Window { Content = view, Width = 720, Height = 460 };
        host.Show();
        try
        {
            Pump();
            view.FindControl<ComboBox>("ViewModeBox")!.SelectedIndex = mode;
            Pump();
            stub.Read = new();
            var folders = Enumerable.Range(100, 120).Select(i =>
                new SshDirectoryItem($"folder{i}", $"/demo/folder{i}", true, false, 0, DateTime.Now)).ToArray();
            stub.Read.SetResult(("/demo", folders));
            view.FindControl<Button>("UpButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(); host.UpdateLayout();
            var grid = view.FindControl<DataGrid>("EntriesGrid")!;
            Control list = grid.IsVisible ? grid : view.GetVisualDescendants().OfType<ListBox>()
                .Single(item => ReferenceEquals(item.ItemsSource, grid.ItemsSource));
            bool Revealed(string path) => !selected && grid.SelectedItems.Count == 0 &&
                list.GetVisualDescendants().OfType<Control>().Any(row =>
                row is DataGridRow or ListBoxItem && row.IsEffectivelyVisible &&
                row.DataContext is SshFileEntry entry && entry.Path == path &&
                row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), list) is { } center &&
                new Rect(list.Bounds.Size).Contains(center));
            Check(Revealed("/demo/folder185"),
                $"SSH Up must reveal the previous directory without selecting it in mode {mode}, picker={picker}.");
            var address = view.FindControl<TextBox>("AddressBox")!;
            void NewFolder(RawInputModifiers modifiers)
            {
                host.KeyPress(Key.N, modifiers, PhysicalKey.N, null);
                host.KeyRelease(Key.N, modifiers, PhysicalKey.N, null);
                Pump();
            }
            const RawInputModifiers create = RawInputModifiers.Control | RawInputModifiers.Shift;
            view.FindControl<Button>("RefreshButton")!.Focus();
            host.KeyPress(Key.L, RawInputModifiers.Control, PhysicalKey.L, null);
            host.KeyRelease(Key.L, RawInputModifiers.Control, PhysicalKey.L, null);
            Pump();
            Check(address.IsFocused, "Ctrl+L should focus the address editor.");
            NewFolder(create);
            Check(!host.OwnedWindows.Any(), "New folder must not intercept address editing.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump();
            Check(list.IsKeyboardFocusWithin, "Escape should return focus to the file list.");
            NewFolder(RawInputModifiers.Control);
            Check(!host.OwnedWindows.Any(), "Ctrl+N must not start folder creation.");
            NewFolder(create);
            if (picker)
                Check(!host.OwnedWindows.Any(), "Package selection must not allow folder creation.");
            else
            {
                var dialog = host.OwnedWindows.OfType<SshFileNameDialog>().Single();
                Check(dialog.FindControl<TextBox>("NameEditor")!.IsFocused, "New folder should focus its name editor.");
                dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Pump();
                Check(!host.OwnedWindows.Any() && list.IsKeyboardFocusWithin,
                    $"Cancelling new folder must restore list focus in mode {mode}.");
            }
            address.Text = "/demo/folder160/nested";
            stub.Read = new();
            stub.Read.SetResult((address.Text, []));
            address.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Pump();
            Check(!grid.ItemsSource.Cast<SshFileEntry>().Any(), "Nested fixture did not open.");
            stub.Read = new();
            stub.Read.SetResult(("/demo", folders));
            view.FindControl<Button>("BackButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(); host.UpdateLayout();
            Check(Revealed("/demo/folder160"),
                $"SSH Back must reveal the direct child of the destination in mode {mode}, picker={picker}.");
        }
        finally { host.Close(); }
    }

    private static void CheckAddressHistory()
    {
        var session = DispatchProxy.Create<ISshFileSession, DeferredSession>();
        var stub = (DeferredSession)session;
        stub.Read.SetResult(("/demo", []));
        var browser = CreateView(session);
        var host = new Window { Content = browser, Width = 960, Height = 640 };
        host.Show();
        try
        {
            Pump();
            var address = browser.FindControl<TextBox>("AddressBox")!;
            var back = browser.FindControl<Button>("BackButton")!;
            var forward = browser.FindControl<Button>("ForwardButton")!;
            var tab = browser.ActiveTab;
            void KeyPress(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None)
            {
                target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });
                Pump();
            }
            KeyPress(browser, Key.F, KeyModifiers.Control);
            var search = browser.FindControl<TextBox>("SearchBox")!;
            search.Text = "draft";
            search.CaretIndex = 3;
            KeyPress(search, Key.F, KeyModifiers.Control);
            Check(search.IsFocused && search.SelectedText == "draft" && browser.SearchText == "draft",
                "Repeated Ctrl+F selects the current SSH filter without clearing it.");
            KeyPress(search, Key.Escape, KeyModifiers.Shift);
            Check(search.IsFocused && browser.SearchText == "draft", "Shift+Escape preserves the SSH filter.");
            KeyPress(search, Key.Escape);
            KeyPress(browser, Key.L, KeyModifiers.Control);
            address.Text = "/typo";
            address.CaretIndex = 2;
            var readsBeforeReselect = stub.DirectoryReads;
            KeyPress(address, Key.L, KeyModifiers.Control);
            Check(address.IsFocused && address.SelectedText == "/typo" && stub.DirectoryReads == readsBeforeReselect && tab.Path == "/demo",
                "Repeated Ctrl+L selects the SSH path draft without replacing it or navigating.");
            KeyPress(address, Key.Enter, KeyModifiers.Control);
            KeyPress(address, Key.Escape, KeyModifiers.Shift);
            Check(address.IsFocused && address.Text == "/typo" && stub.DirectoryReads == readsBeforeReselect,
                "Modified Enter and Escape leave the SSH address untouched.");
            stub.Read = new();
            KeyPress(address, Key.Enter);
            Check(address.IsReadOnly && !back.IsEnabled, "SSH address must wait for the pending read.");
            stub.Read.SetException(new IOException("missing"));
            Pump();
            Check(address.IsVisible && !address.IsReadOnly && address.SelectedText == "/typo" &&
                tab.Path == "/demo" && !back.IsEnabled, "Failed SSH address should remain selected for correction.");
            KeyPress(address, Key.Escape);
            Check(!address.IsVisible && address.Text == "/demo" && !back.IsEnabled,
                "Escape must discard the failed draft without adding history.");
            KeyPress(browser, Key.L, KeyModifiers.Control);
            address.Text = "/delayed";
            var delayed = stub.Read = new();
            KeyPress(address, Key.Enter);
            Check(address.IsFocused && address.IsReadOnly, "Pending SSH address is keyboard accessible.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump();
            Check(!address.IsVisible && !address.IsReadOnly && address.Text == "/demo" && !back.IsEnabled,
                "Escape releases the SSH address before the server responds.");
            KeyPress(browser, Key.L, KeyModifiers.Control);
            address.Text = "/next";
            stub.Read = new();
            stub.Read.SetResult(("/next", []));
            KeyPress(address, Key.Enter);
            Check(!address.IsVisible && back.IsEnabled && !forward.IsEnabled && tab.Path == "/next",
                "Corrected SSH address should commit once.");
            delayed.SetResult(("/delayed", []));
            Pump();
            Check(tab.Path == "/next" && address.Text == "/next" && tab.HistoryIndex == 1 && !forward.IsEnabled,
                "A cancelled SSH response cannot replace a newer listing or add a history entry.");
            stub.Read = new();
            stub.Read.SetException(new IOException("offline"));
            KeyPress(browser, Key.Left, KeyModifiers.Alt);
            Check(tab.Path == "/next" && back.IsEnabled && !forward.IsEnabled && tab.HistoryIndex == 1,
                "A failed SSH back action moved the history cursor.");
            stub.Read = new();
            stub.Read.SetResult(("/resolved", []));
            KeyPress(browser, Key.Left, KeyModifiers.Alt);
            Check(tab.Path == "/resolved" && tab.HistoryIndex == 0 && !back.IsEnabled && forward.IsEnabled,
                "A resolved SSH path must advance the history cursor.");
            stub.Read = new();
            stub.Read.SetResult(("/next", []));
            KeyPress(browser, Key.Right, KeyModifiers.Alt);
            Check(tab.Path == "/next" && tab.HistoryIndex == 1 && back.IsEnabled && !forward.IsEnabled,
                "SSH forward did not restore the next folder.");
            void SideButton(MouseButton button)
            {
                var point = new Point(host.Bounds.Width / 2, host.Bounds.Height / 2);
                host.MouseDown(point, button);
                host.MouseUp(point, button);
                Pump();
            }
            var reads = stub.DirectoryReads;
            KeyPress(browser, Key.L, KeyModifiers.Control);
            address.Text = "/draft";
            SideButton(MouseButton.XButton1);
            KeyPress(address, Key.BrowserBack);
            Check(stub.DirectoryReads == reads && address.Text == "/draft" && address.IsFocused,
                "SSH history input must leave an address draft untouched.");
            KeyPress(address, Key.Escape);
            back.Focus();
            SideButton(MouseButton.XButton2);
            Check(stub.DirectoryReads == reads, "SSH forward at the end must not read the directory.");
            stub.Read = new();
            SideButton(MouseButton.XButton1);
            SideButton(MouseButton.XButton1);
            KeyPress(browser, Key.BrowserBack);
            Check(stub.DirectoryReads == reads + 1 && tab.Path == "/next",
                "SSH history input started overlapping reads or moved before a reply.");
            stub.Read.SetResult(("/resolved", []));
            Pump();
            Check(tab.Path == "/resolved" && tab.HistoryIndex == 0, "Mouse Back did not commit the prior SSH directory.");
            stub.Read = new();
            stub.Read.SetResult(("/next", []));
            SideButton(MouseButton.XButton2);
            Check(tab.Path == "/next" && tab.HistoryIndex == 1, "Mouse Forward did not restore the SSH directory.");
            stub.Read = new();
            stub.Read.SetResult(("/resolved", []));
            KeyPress(browser, Key.BrowserBack);
            Check(tab.Path == "/resolved", "Browser Back skipped the SSH history.");
            stub.Read = new();
            stub.Read.SetResult(("/next", []));
            KeyPress(browser, Key.BrowserForward);
            Check(tab.Path == "/next" && tab.History.Count == 2 && stub.DirectoryReads == reads + 4,
                "Browser Forward must use the existing SSH history without appending visits.");
        }
        finally { host.Close(); }
    }

    private static void CheckTabSelection()
    {
        var session = DispatchProxy.Create<ISshFileSession, DeferredSession>();
        var stub = (DeferredSession)session;
        stub.Read.SetResult(("/demo", Enumerable.Range(0, 90).Select(i =>
            new SshDirectoryItem($"file{i}", $"/demo/file{i}", false, false, 10, DateTime.Now)).ToArray()));
        var view = CreateView(session);
        var host = new Window { Content = view, Width = 800, Height = 540 };
        host.Show();
        try
        {
            Pump();
            var grid = view.FindControl<DataGrid>("EntriesGrid")!;
            var fixture = grid.ItemsSource.Cast<SshFileEntry>().ToArray();
            grid.SelectedItem = fixture[2];
            var originalTab = view.ActiveTab;
            grid.SelectedItems.Add(fixture[0]);
            view.NewTab(); Pump();
            var duplicate = view.ActiveTab;
            Check(grid.SelectedItems.Count == 0, "A new SSH tab inherited another tab's selection.");
            grid.SelectedItem = fixture[1];
            view.SwitchTab(originalTab); Pump();
            Check(grid.SelectedItems.Count == 2 && grid.SelectedItems.Contains(fixture[0]) && grid.SelectedItems.Contains(fixture[2]),
                "Returning to a shared SSH directory lost its independent multiple selection.");
            view.SwitchTab(duplicate); Pump();
            Check(grid.SelectedItems.Count == 1 && ReferenceEquals(grid.SelectedItem, fixture[1]),
                "SSH tabs at the same path shared a selection.");
            view.CloseTab(duplicate); Pump();
            Check(view.ActiveTab == originalTab && grid.SelectedItems.Count == 2, $"Closing an SSH tab lost the neighbor selection (tabs={view.Tabs.Count}, same={view.ActiveTab == originalTab}, selected={grid.SelectedItems.Count}).");
            grid.SelectedItems.Clear();
            var mode = view.FindControl<ComboBox>("ViewModeBox")!;
            var icons = view.GetVisualDescendants().OfType<ListBox>().Single(list => ReferenceEquals(list.ItemsSource, grid.ItemsSource));
            foreach (var index in new[] { 0, 1, 2, 3 })
            {
                mode.SelectedIndex = index; Pump(); host.UpdateLayout();
                fixture = grid.ItemsSource.Cast<SshFileEntry>().ToArray();
                Control list = grid.IsVisible ? grid : icons;
                view.SearchText = "file1"; Pump();
                var matches = grid.ItemsSource.Cast<SshFileEntry>().ToArray();
                list.Focus();
                grid.SelectedItem = matches[0];
                grid.SelectedItems.Add(matches[1]); Pump();
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
                Check(grid.SelectedItems.Count == 0 && view.SearchText == "file1" && list.IsKeyboardFocusWithin,
                    $"Held Escape should only clear SSH multiple selection in mode {index}.");
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
                Check(view.SearchText == "" && list.IsKeyboardFocusWithin &&
                    grid.ItemsSource.Cast<SshFileEntry>().Count() == fixture.Length,
                    $"Escape should restore the SSH list and keep focus in mode {index}.");
                grid.SelectedItem = fixture[0];
                grid.SelectedItems.Add(fixture[1]);
                Pump();
                var key = index % 2 == 0 ? Key.Apps : Key.F10;
                var physical = key == Key.Apps ? PhysicalKey.ContextMenu : PhysicalKey.F10;
                var modifiers = key == Key.Apps ? RawInputModifiers.None : RawInputModifiers.Shift;
                host.KeyPress(key, modifiers, physical, null);
                host.KeyRelease(key, modifiers, physical, null);
                Pump();
                Check(list.ContextMenu is { IsOpen: true } menu &&
                    menu.Items.OfType<MenuItem>().Any(item => item.IsFocused && item.IsEnabled) &&
                    view.FindControl<MenuItem>("RenameMenuItem") is { IsEnabled: false, IsVisible: false } &&
                    !view.FindControl<MenuItem>("OpenMenuItem")!.IsVisible &&
                    Equals(view.FindControl<MenuItem>("CopyMenuItem")!.InputGesture, KeyGesture.Parse("Ctrl+C")),
                    $"SSH multi-selection menu must focus an available command and disable rename in mode {index}.");
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Pump();
                Check(list.IsKeyboardFocusWithin && grid.SelectedItems.Count == 2 && !list.ContextMenu!.IsOpen,
                    $"SSH menu dismissal lost selection or focus in mode {index}.");
                grid.SelectedItems.Clear();
                Pump();
                host.KeyPress(key, modifiers, physical, null);
                host.KeyRelease(key, modifiers, physical, null);
                Pump();
                Check(list.ContextMenu is { IsOpen: true } emptyMenu &&
                    emptyMenu.Items.OfType<MenuItem>().Where(item => item.IsVisible).Select(item => item.Name)
                        .SequenceEqual(["PasteMenuItem", "NewFolderMenuItem", "UploadMenuItem", "RefreshMenuItem"]),
                    $"SSH background menu retained file commands in mode {index}.");
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Pump();
                var target = fixture.Single(entry => entry.Name == "file65");
                if (grid.IsVisible) grid.ScrollIntoView(target, null);
                else icons.ScrollIntoView(target);
                Pump(); host.UpdateLayout();
                view.NewTab(); Pump();
                var other = view.ActiveTab;
                var anchor = originalTab.ViewportAnchor;
                Check(anchor != null && Array.IndexOf(fixture, anchor) > 0, $"Missing SSH viewport anchor in mode {index}.");
                if (grid.IsVisible) grid.ScrollIntoView(fixture[0], null);
                else icons.ScrollIntoView(fixture[0]);
                Pump(); host.UpdateLayout();
                view.SwitchTab(originalTab); Pump(); host.UpdateLayout();
                view.SwitchTab(other); Pump();
                Check(ReferenceEquals(originalTab.ViewportAnchor, anchor) && grid.SelectedItems.Count == 0,
                    $"SSH tab lost its position or selected a file in mode {index}.");
                view.CloseTab(other); Pump();
                view.SearchText = "file1"; Pump();
                view.NewTab(); Pump();
                Check(view.ActiveTab.FilterOrigin is null, "New SSH tabs do not inherit a search origin.");
                view.CloseTab(view.ActiveTab); Pump();
                view.SearchText = "no-such-entry"; Pump();
                Check(!grid.ItemsSource.Cast<SshFileEntry>().Any(), "Expected an empty SSH filter result.");
                view.SearchText = ""; Pump(); host.UpdateLayout();
                view.NewTab(); Pump();
                Check(ReferenceEquals(originalTab.ViewportAnchor, anchor) && originalTab.Selection.Count == 0,
                    $"Clearing the SSH filter did not restore the unselected reading position in mode {index}.");
                view.CloseTab(view.ActiveTab); Pump();
                var added = Enumerable.Range(0, 35).Select(i =>
                    new SshDirectoryItem($"added{index}-{i}", $"/demo/added{index}-{i}", false, false, 1, DateTime.Now));
                stub.Read = new();
                var refreshed = added.Concat(fixture.Select(entry =>
                    new SshDirectoryItem(entry.Name, entry.Path, entry.IsDirectory, entry.IsLink, 10, DateTime.Now))).ToArray();
                stub.Read.SetResult(("/demo", refreshed));
                view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F5 });
                Pump(); host.UpdateLayout();
                Check(grid.ItemsSource.Cast<SshFileEntry>().Count() == fixture.Length + 35 &&
                    grid.SelectedItems.Count == 0 && list.GetVisualDescendants().OfType<Control>().Any(row =>
                        row is DataGridRow or ListBoxItem && row.DataContext is SshFileEntry fresh &&
                        fresh.Path == anchor!.Path && !ReferenceEquals(fresh, anchor) &&
                        row.TranslatePoint(default, list) is { } point && point.X >= 0 && point.X < list.Bounds.Width &&
                        point.Y >= 0 && point.Y < list.Bounds.Height),
                    $"SSH refresh lost the visible file after insertion in mode {index}.");
                view.SearchText = "file65"; Pump();
                var match = grid.ItemsSource.Cast<SshFileEntry>().Single();
                grid.SelectedItem = match;
                view.SearchText = ""; Pump(); host.UpdateLayout();
                Check(grid.SelectedItems.Count == 1 && ReferenceEquals(grid.SelectedItems[0], match),
                    $"Clearing the SSH filter lost the selected file in mode {index}.");
                Check(list.GetVisualDescendants().OfType<Control>().Any(row =>
                    row is DataGridRow or ListBoxItem && ReferenceEquals(row.DataContext, match) &&
                    row.TranslatePoint(default, list) is { } pos && pos.X >= 0 && pos.X < list.Bounds.Width &&
                    pos.Y >= 0 && pos.Y < list.Bounds.Height),
                    $"Clearing the SSH filter hid the selected result in mode {index}.");
                grid.SelectedItems.Clear();
                var first = grid.ItemsSource.Cast<SshFileEntry>().First();
                if (grid.IsVisible) grid.ScrollIntoView(first, null);
                else icons.ScrollIntoView(first);
                Pump(); host.UpdateLayout();
                var leading = new SshDirectoryItem($"first{4 - index}", $"/demo/first{4 - index}", true, false, 0, DateTime.Now);
                stub.Read = new();
                stub.Read.SetResult(("/demo", [leading, .. refreshed]));
                view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F5 });
                Pump(); host.UpdateLayout();
                Check(list.GetVisualDescendants().OfType<Control>().Any(row =>
                    row is DataGridRow or ListBoxItem && row.DataContext is SshFileEntry fresh &&
                    fresh.Path == leading.Path && row.TranslatePoint(default, list) is { } start &&
                    start.X >= 0 && start.X < list.Bounds.Width && start.Y >= 0 && start.Y < list.Bounds.Height),
                    $"SSH refresh at the top hid a new leading folder in mode {index}.");
            }
        }
        finally { host.Close(); }
    }

    private static void CheckRefreshFailures()
    {
        var session = DispatchProxy.Create<ISshFileSession, DeferredSession>();
        var stub = (DeferredSession)session;
        var item = new SshDirectoryItem("report.txt", "/demo/report.txt", false, false, 10, DateTime.Now);
        stub.Read.SetResult(("/demo", [item]));
        var browser = CreateView(session);
        var host = new Window { Content = browser, Width = 960, Height = 640 };
        host.Show();
        try
        {
            Pump();
            var first = browser.ActiveTab;
            var initialGrid = browser.FindControl<DataGrid>("EntriesGrid")!;
            initialGrid.SelectedItem = initialGrid.ItemsSource.Cast<SshFileEntry>().Single();
            browser.NewTab();
            Pump();
            var grid = browser.FindControl<DataGrid>("EntriesGrid")!;
            grid.SelectedItem = grid.ItemsSource.Cast<SshFileEntry>().Single();
            var status = browser.FindControl<TextBlock>("StatusText")!;
            void Refresh(Exception? error)
            {
                stub.Read = new();
                if (error is null) stub.Read.SetResult(("/demo", [item]));
                else stub.Read.SetException(error);
                var task = (Task)typeof(SshFileBrowserView).GetMethod("RefreshAsync",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(browser, null)!;
                Pump();
                Check(task.IsCompletedSuccessfully, "SSH refresh did not settle.");
            }
            Refresh(new IOException("raw-detail"));
            Check(browser.IsShowingCachedFiles && grid.SelectedItem != null &&
                !string.IsNullOrEmpty(status.Text) && !status.Text.Contains("raw-detail"),
                "A transient SSH failure must keep selection and warn about stale files.");
            Refresh(null);
            Check(!browser.IsShowingCachedFiles && browser.ActiveTab.Entries.Length == 1,
                "Successful SSH refresh must clear the stale marker.");
            item = item with { Size = 15 };
            Refresh(null);
            Check(grid.SelectedItem is SshFileEntry { Size: 15 }, "An updated SSH file should retain selection on the new row.");
            foreach (var replacement in new[] { item with { IsDirectory = true }, item, item with { IsLink = true }, item })
            {
                item = replacement;
                Refresh(null);
                Check(grid.SelectedItem == null && grid.SelectedItems.Count == 0,
                    "A replacement at the same SSH path must not inherit selection across file, directory or link changes.");
                grid.SelectedItem = grid.ItemsSource.Cast<SshFileEntry>().Single();
            }
            Refresh(new SshDirectoryAccessDeniedException(new IOException("raw-detail")));
            Check(browser.Tabs.All(tab => tab.Entries.Length == 0 && tab.Selection.Count == 0) && grid.SelectedItem == null &&
                !string.IsNullOrEmpty(status.Text) && !status.Text.Contains("raw-detail"),
                "Denied SSH refresh must clear same-folder snapshots and selection.");
            browser.SwitchTab(first);
            Pump();
            Check(!grid.ItemsSource.Cast<SshFileEntry>().Any(), "A tab restored revoked SSH files.");
        }
        finally { host.Close(); }
    }

    private static void CheckLateResponses()
    {
        var session = DispatchProxy.Create<ISshFileSession, DeferredSession>();
        var stub = (DeferredSession)session;
        var browser = CreateView(session);
        var host = new Window { Content = browser };
        host.Show();
        Pump();
        var old = stub.Read;
        host.Content = null;
        stub.Read = new();
        host.Content = browser;
        Pump();
        var status = browser.FindControl<TextBlock>("StatusText")!;
        var loading = status.Text;
        old.SetException(new IOException("obsolete"));
        Pump();
        Check(!string.IsNullOrEmpty(loading) && status.Text == loading, "Detached read changed the new loading state.");
        stub.Read.SetException(new IOException("current"));
        Pump();
        var failure = status.Text;
        Check(!string.IsNullOrEmpty(failure) && failure != loading && !failure.Contains("current"), "Reattached browser did not retry the pending read.");
        stub.Read = new();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var generation = typeof(SshFileBrowserView).GetField("_listingGeneration", flags)!.GetValue(browser);
        var refresh = (Task)typeof(SshFileBrowserView).GetMethod("RevalidateDirectoryAsync", flags)!
            .Invoke(browser, ["/", generation])!;
        stub.Endpoint = new ConnectionToken();
        stub.Read.SetException(new SshDirectoryAccessDeniedException(new IOException("obsolete")));
        Pump();
        Check(refresh.IsCompletedSuccessfully && status.Text == failure,
            "A previous connection replaced the current status.");
        host.Close();
    }

    private static SshFileBrowserView CreateView(ISshFileSession session, Action<string>? selectPackage = null)
    {
        var services = RelaxKonOS.Client.App.Services;
        return new(session, services.GetRequiredService<LocalizationService>(),
            new SshTransferPicker(() => UsageMemoryStore.CaptureServices(services)), selectPackage: selectPackage);
    }

    private static void CheckDialogs(Window host, LocalizationService labels, string language, bool dark)
    {
        var path = "/home/demo/" + new string('x', 100) + "/documents";
        var entries = new[]
        {
            new SshFileEntry("documents", path, true, false, 0, DateTime.Now, labels),
            new SshFileEntry("notes.txt", "/home/demo/notes.txt", false, false, 2048, DateTime.Now, labels)
        };
        var directory = Path.Combine(AppContext.BaseDirectory, "preview-qa", "ssh-dialogs");
        Directory.CreateDirectory(directory);
        void Capture(Window dialog, string name)
        {
            Pump();
            dialog.UpdateLayout();
            using var frame = new RenderTargetBitmap(new PixelSize(320, 260));
            frame.Render(dialog);
            frame.Save(Path.Combine(directory, $"{name}-{language}-{(dark ? "dark" : "light")}.png"), PngBitmapEncoderOptions.Default);
        }
        var calls = 0;
        var pending = new TaskCompletionSource<bool>();
        var create = new SshFileNameDialog(path, labels, _ =>
        {
            calls++;
            return calls == 1 ? pending.Task : Task.FromResult(true);
        }) { Width = 320, Height = 260 };
        var created = create.ShowDialog<string?>(host);
        Pump();
        var input = create.FindControl<TextBox>("NameEditor")!;
        var submit = create.FindControl<Button>("CreateButton")!;
        var error = create.FindControl<TextBlock>("ErrorText")!;
        void Enter(KeyModifiers modifiers = KeyModifiers.None)
        {
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = modifiers });
            Pump();
        }
        Check(input.IsFocused && !submit.IsEnabled, "A blank folder name is not submittable.");
        var directoryLabel = create.FindControl<TextBlock>("DirectoryText")!;
        Check(directoryLabel.TextTrimming == Avalonia.Media.TextTrimming.LeadingCharacterEllipsis &&
            Equals(ToolTip.GetTip(directoryLabel), path), "New folder shows the directory tail and retains the full path.");
        foreach (var invalid in new[] { " ", ".", "..", "trailing ", "../wrong" })
        {
            input.Text = invalid;
            Pump();
            Check(input.IsFocused && input.Text == invalid && !submit.IsEnabled && error.IsVisible &&
                error.Text == create.Labels.Get(invalid != invalid.Trim() ? "ssh_files.name_whitespace" : "explorer.status.file_name_invalid"),
                "Invalid names are explained while typing without replacing the draft.");
        }
        Enter();
        Check(calls == 0 && error.IsVisible && !created.IsCompleted, "A path cannot be submitted as a folder name.");
        input.Text = "documents";
        Pump();
        foreach (var modifier in new[] { KeyModifiers.Control, KeyModifiers.Meta, KeyModifiers.Shift, KeyModifiers.Alt })
            Enter(modifier);
        Check(calls == 0 && !error.IsVisible && submit.IsEnabled, "Modified Enter must not create a directory.");
        Enter();
        Check(Equals(submit.Content, create.Labels.Get("ssh_files.creating")), "Waiting for SFTP has visible feedback.");
        Capture(create, "creating");
        Enter();
        create.Close();
        Pump();
        Check(calls == 1 && !input.IsEnabled && !submit.IsEnabled && !created.IsCompleted, "Pending creation blocks repeat submits and title-bar closure.");
        pending.SetResult(false);
        Pump();
        Check(Equals(submit.Content, create.Labels.Get("ssh_files.create")) && error.IsVisible && error.Text == create.Labels.Get("ssh_files.exists") && input.Text == "documents" && input.IsFocused,
            "A duplicate folder retains the draft and restores focus.");
        Capture(create, "create");
        input.Text = "documents 2";
        Pump();
        Enter();
        Check(created.IsCompletedSuccessfully && created.Result == "documents 2" && calls == 2, "Correcting the name completes exactly one retry.");

        foreach (var entry in entries)
        {
            var properties = new SshFilePropertiesDialog(entry, labels) { Width = 320, Height = 260 };
            var closed = properties.ShowDialog(host);
            Capture(properties, entry.IsDirectory ? "directory" : "file");
            Check(properties.FindControl<SelectableTextBlock>("PathText")!.Text == entry.Path &&
                properties.FindControl<SelectableTextBlock>("SizeText")!.IsVisible == !entry.IsDirectory,
                "Properties retain the full path and show size only for files.");
            var copy = properties.FindControl<Button>("CopyPath")!;
            copy.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
            Check(properties.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == entry.Path &&
                Equals(copy.Content, properties.Labels.Get("ssh_files.copied")),
                "The copy action reports success through the headless clipboard.");
            properties.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Pump();
            Check(closed.IsCompletedSuccessfully, "Escape closes the properties window.");
        }
        var link = new SshFileEntry("shortcut", "/home/demo/shortcut", true, true, 0, DateTime.Now, labels);
        foreach (var (target, kind) in new[] { (entries[0], "folder"), (entries[1], "file"), (link, "link") })
        {
            var single = new SshFileDeleteDialog([target], labels) { Width = 320, Height = 260 };
            var cancelled = single.ShowDialog<bool>(host);
            Capture(single, "delete-" + kind);
            var warning = single.FindControl<TextBlock>("DeleteImpact")!.Text!;
            Check(single.FindControl<TextBlock>("PromptText")!.Text == single.Labels.Get("ssh_files.delete_" + kind) &&
                warning.Contains(single.Labels.Get("ssh_files.delete_irreversible")) &&
                warning.Contains(single.Labels.Get("ssh_files.delete_contents")) == (kind == "folder") &&
                warning.Contains(single.Labels.Get("ssh_files.delete_link_note")) == (kind == "link") &&
                single.FindControl<SelectableTextBlock>("TargetPaths")!.Text == target.Path,
                $"{language} {kind} deletion must explain only the applicable consequences.");
            single.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Pump();
            Check(cancelled.IsCompletedSuccessfully && !cancelled.Result, "Escape must cancel single deletion.");
        }
        entries = [.. entries, link];
        var removal = new SshFileDeleteDialog(entries, labels) { Width = 320, Height = 260 };
        var result = removal.ShowDialog<bool>(host);
        Capture(removal, "delete");
        var impact = removal.FindControl<TextBlock>("DeleteImpact")!.Text!;
        Check(removal.FindControl<TextBlock>("PromptText")!.Text == string.Format(removal.Labels.Get("ssh_files.delete_selection"), 3) &&
            new[] { "contents", "link_note", "partial" }.All(key => impact.Contains(removal.Labels.Get("ssh_files.delete_" + key))),
            "Mixed deletion must explain folders, symbolic links and partial completion.");
        var cancel = removal.FindControl<Button>("CancelButton")!;
        Check(cancel.IsFocused && removal.FindControl<SelectableTextBlock>("TargetPaths")!.Text ==
            string.Join(Environment.NewLine, entries.Select(entry => entry.Path)),
            "Permanent removal displays the exact paths and defaults to cancellation.");
        removal.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Pump();
        Check(result.IsCompletedSuccessfully && !result.Result, "Escape must never approve deletion.");
    }

    private static void Pump() => Dispatcher.UIThread.RunJobs();
    private static void CheckExternalSessionBinding()
    {
        var host = new SshDesktopSession(null!, null!);
        var endpointProperty = typeof(SshDesktopSession).GetProperty(nameof(SshDesktopSession.Endpoint))!;
        var endpoint = ServerCenterSshEndpoint.Create("example.test", 22, "user");
        endpointProperty.SetValue(host, endpoint);
        using var lifetime = new CancellationTokenSource();
        var session = new ExternalSshFileSession(host, endpoint, () => true, lifetime.Token);
        var otherSession = new ExternalSshFileSession(host, endpoint, () => true, CancellationToken.None);

        var provider = DispatchProxy.Create<ISshFileSession, DeferredSession>();
        var stub = (DeferredSession)provider;
        var generation = 1;
        var bound = new ExternalSshFileSession(provider, stub.Endpoint, () => generation == 1, lifetime.Token);
        var original = bound.Connection!;
        var read = bound.ReadDirectoryAsync(original, "/");
        stub.RenameReply = new();
        var rename = bound.RenamePathAsync(original, "/a", "/b");
        ulong transferred = 0;
        var upload = bound.UploadFileAsync(original, Stream.Null, "/upload", bytes => transferred = bytes);
        stub.Progress!(10);
        generation++;
        stub.Progress!(20);
        Check(transferred == 10, "Late SSH progress crossed connection generations.");
        stub.Upload.SetResult(true);
        stub.Read.SetResult(("/old", []));
        stub.RenameReply.SetResult(true);
        foreach (var operation in new Task[] { read, rename, upload })
        {
            try { operation.GetAwaiter().GetResult(); throw new Exception("Stale SSH result returned."); }
            catch (OperationCanceledException) { }
        }
        Check(!bound.IsConnected && bound.Connection is null && stub.RenameCalls == 1,
            "A reused endpoint must not revive a previous generation or replay its mutation.");
        var connection = session.Connection!;
        Check(session.IsConnected && connection is not null && !ReferenceEquals(connection, endpoint),
            "External SSH sessions expose an opaque connection reference.");
        try
        {
            _ = otherSession.ReadDirectoryAsync(connection!, "/");
            throw new Exception("A connection reference must be scoped to one external SSH session.");
        }
        catch (InvalidOperationException) { }
        endpointProperty.SetValue(host, endpoint with { });
        Check(!session.IsConnected && session.Connection is null,
            "Reconnecting to the same endpoint invalidates the previous external SSH session.");
        endpointProperty.SetValue(host, endpoint);
        lifetime.Cancel();
        Check(!session.IsConnected && session.Connection is null,
            "Cancelling the package lifetime invalidates its SSH session.");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
