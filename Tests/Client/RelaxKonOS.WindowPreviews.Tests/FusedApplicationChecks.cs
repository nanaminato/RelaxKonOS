using RelaxKonOS.App.Explorer;
using RelaxKonOS.App.CodeEditor;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using IExternalAppContext = RelaxKonOS.AppSDK.IExternalAppContext;
using RelaxKonOS.WindowPreviews.Tests;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Client.Apps.Explorer.Views;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.Workspace.SystemStyles;
using RelaxKonOS.WindowManager;
using CoreRect = RelaxKonOS.Core.Primitives.Rect;
using WindowManagerService = RelaxKonOS.WindowManager.WindowManager;

internal static class FusedApplicationChecks
{
    private sealed class ArchiveSource : RelaxKonOS.AppSDK.IExplorerArchiveSource
    {
        public int Reads { get; private set; }
        public Task<IReadOnlyList<ArchiveEntryDto>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ArchiveEntryDto>>([new("Docs/Empty/", true, 0), new("Monthly report " + new string('a', 80) + ".txt", false, 12)]);
        public Task<byte[]> ReadEntryAsync(string member, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult("Preview text"u8.ToArray());
        }
    }

    private static void CheckArchiveLayout(string output, string culture, bool dark)
    {
        var source = new ArchiveSource();
        var path = "/" + string.Concat(Enumerable.Repeat("很长的目录名/projects/", 28)) + "report.zip";
        using var view = new ArchiveBrowserView(source, path, key => LocalizedText.Get(key));
        view.LoadAsync().GetAwaiter().GetResult();
        var host = new Window { Width = 840, Height = 420, Content = view };
        host.Show();
        try
        {
            Pump();
            var list = view.GetVisualDescendants().OfType<ListBox>().Single();
            list.SelectedIndex = 1;
            Pump();
            var editor = view.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsReadOnly);
            var filter = view.GetVisualDescendants().OfType<TextBox>().Single(box => !box.IsReadOnly);
            editor.Focus();
            host.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            host.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            Check(filter.IsFocused, "Ctrl+F from the preview should focus the folder filter.");
            filter.Text = "report monthly";
            Pump();
            Check(list.SelectedIndex == 0 && list.Items.Count == 1 && source.Reads == 1 && editor.IsEffectivelyVisible,
                "Keeping a matching preview should not read it again.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump();
            var address = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "report.zip/");
            foreach (var width in new[] { 320, 840 })
            {
                host.Width = width;
                Pump();
                host.UpdateLayout();
                var files = list.TranslatePoint(default, host)!.Value;
                var preview = editor.TranslatePoint(default, host)!.Value;
                Check(address.Bounds.Height < 70 && ToolTip.GetTip(address) as string == path + "/"
                    && list.Bounds.Width >= 270 && editor.Bounds.Width >= 270 && editor.Bounds.Height >= 120
                    && (width == 320 ? preview.Y >= files.Y + list.Bounds.Height : preview.X >= files.X + list.Bounds.Width),
                    $"Archive layout at {width}: address {address.Bounds}, files {list.Bounds}, preview {editor.Bounds}");
                Check(list.SelectedIndex == 1 && source.Reads == 1 && editor.Text == "Preview text",
                    "Archive resize lost the selection or reloaded the preview.");
                var size = list.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == "12 B");
                Check(list.GetVisualDescendants().OfType<RelaxKonOS.UI.Imaging.ExplorerIcon>().Count() == 2 &&
                    size.TranslatePoint(default, list) is { } origin && origin.X + size.Bounds.Width <= list.Bounds.Width,
                    $"Archive type icons and file size must remain visible at {width}.");
                using var bitmap = new RenderTargetBitmap(new PixelSize(width, 420));
                bitmap.Render(host);
                bitmap.Save(Path.Combine(output, $"archive-{culture}-{dark}-{width}.png"), PngBitmapEncoderOptions.Default);
            }
            list.SelectedIndex = 0;
            Pump();
            Check(list.ContainerFromIndex(0)?.Focus() == true, "The archive folder must take focus.");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump();
            host.Width = 320;
            Pump();
            void OpenEmpty()
            {
                list.SelectedIndex = 0;
                Pump();
                list.ContainerFromIndex(0)!.Focus();
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Pump();
            }
            OpenEmpty();
            Check(list.Items.Count == 0 && source.Reads == 1 && view.GetVisualDescendants().OfType<TextBlock>()
                .Any(block => block.Text == LocalizedText.Get("explorer.empty_view")),
                $"Empty archive folder: items={list.Items.Count}, reads={source.Reads}, address={address.Text}.");
            host.KeyPress(Key.Up, RawInputModifiers.Alt, PhysicalKey.ArrowUp, null);
            host.KeyRelease(Key.Up, RawInputModifiers.Alt, PhysicalKey.ArrowUp, null);
            Pump();
            Check(list.Items.Count == 1 && list.SelectedIndex == 0 && source.Reads == 1,
                "Alt+Up restores the empty folder selection without opening the neighboring file.");
            OpenEmpty();
            var parents = view.GetVisualDescendants().OfType<Button>().Single(button => button.Flyout is MenuFlyout);
            var popup = (MenuFlyout)parents.Flyout!;
            var point = parents.TranslatePoint(new Point(10, 10), host)!.Value;
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            Pump();
            Check(popup.IsOpen && popup.Items.Count == 2, "The compact archive parent menu should open.");
            ((MenuItem)popup.Items[0]!).Focus();
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump();
            Check(!popup.IsOpen && !parents.IsVisible && list.Items.Count == 2 && list.SelectedIndex == 0 &&
                list.IsKeyboardFocusWithin && source.Reads == 1, $"Archive root: popup={popup.IsOpen}, parents={parents.IsVisible}, rows={list.Items.Count}, selection={list.SelectedIndex}, focus={host.FocusManager?.GetFocusedElement()}, reads={source.Reads}.");
        }
        finally { host.Close(); }
    }

    private static void CheckEditorSettings(string output, string culture, bool dark)
    {
        var language = RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>();
        using var model = new CodeEditorViewModel(key => CodeEditorLocalization.Resolve(language, key), null);
        model.NewDocumentCommand.Execute(null);
        model.Text = "unsaved";
        var encoding = model.EncodingName;
        var changes = new List<string>();
        model.SaveDefaultEncodingAsync = value => { changes.Add(value); return Task.CompletedTask; };
        var closed = false;
        model.CloseSettingsAction = () => closed = true;
        var view = new CodeEditorSettingsView { DataContext = model };
        var host = new Window { Width = 320, Height = 260, Content = view };
        host.Show();
        try
        {
            Pump();
            var font = view.FindControl<ComboBox>("FontSizePicker")!;
            var wrap = view.FindControl<ToggleSwitch>("WrapSwitch")!;
            var picker = view.FindControl<ComboBox>("DefaultEncodingPicker")!;
            var close = view.FindControl<Button>("CloseSettingsButton")!;
            Check(font.IsKeyboardFocusWithin && Equals(close.Content, model.Labels["common.close"]),
                "Editor settings must focus the first option and localize Close.");
            foreach (var control in new Control[] { font, wrap, picker, close })
            {
                var point = control.TranslatePoint(default, view)!.Value;
                Check(point.X >= 0 && point.X + control.Bounds.Width <= view.Bounds.Width + 1 &&
                    point.Y + control.Bounds.Height <= view.Bounds.Height + 1, "Editor settings overflow the narrow viewport.");
            }
            font.SetCurrentValue(ComboBox.SelectedItemProperty, 18d);
            wrap.SetCurrentValue(ToggleSwitch.IsCheckedProperty, true);
            var next = model.AvailableEncodings.First(value => value != encoding);
            picker.SetCurrentValue(ComboBox.SelectedItemProperty, next);
            Pump();
            Check(model.FontSize == 18 && model.WordWrap && changes.SequenceEqual([next]) &&
                model.EncodingName == encoding && model.Text == "unsaved" && model.HasUnsavedDocuments,
                "Changing defaults must leave the active draft and its encoding intact.");
            using var bitmap = new RenderTargetBitmap(new PixelSize(320, 260));
            bitmap.Render(view);
            bitmap.Save(Path.Combine(output, $"settings-{culture}-{dark}.png"), PngBitmapEncoderOptions.Default);
            host.Height = 160;
            Pump();
            Check(close.TranslatePoint(default, view)!.Value.Y + close.Bounds.Height <= 160,
                "Short settings windows must keep Close available.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Check(closed, "Escape should close immediate editor settings.");
        }
        finally { host.Close(); }
    }

    public static void Run(ShellSettings settings, RelaxKonOS.Client.Services.Theming.AppearanceService appearance)
    {
        var original = settings.ToPreferences();
        var activationManager = new WindowManagerService();
        activationManager.Attach(new Canvas { Width = 1100, Height = 800 });
        activationManager.SetHostBounds(new CoreRect(0, 0, 1100, 800));
        var application = new CodeEditorPackageApp();
        var activationContext = DispatchProxy.Create<IExternalAppContext, ImageViewerPackageFixture>();
        ((ImageViewerPackageFixture)(object)activationContext).Initialize(activationManager,
            RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>(), application.Manifest.Id);
        application.ActivateAsync(activationContext).GetAwaiter().GetResult();
        var activated = activationManager.Windows.Single();
        var activatedView = (CodeEditorView)activated.View.Content!;
        var activatedModel = (CodeEditorViewModel)activatedView.DataContext!;
        Check(activatedModel.ActiveDocument is not null, "Opening the editor did not create an editable document.");
        activatedView.FindControl<AvaloniaEdit.TextEditor>("Editor")!.Text = "first typed draft";
        Check(activatedModel.HasUnsavedDocuments && activatedModel.Text == "first typed draft", "First editor input escaped draft tracking.");
        activationManager.ForceClose(activated);
        var files = DispatchProxy.Create<IExplorerClient, HeaderFiles>();
        var fake = (HeaderFiles)(object)files;
        using var explorer = new ExplorerViewModel(files,
            windowTabs: new ExplorerTabs(LocalizedText.Get, ExplorerBreadcrumb.IsRoot));
        fake.Locations = [new(SpecialFolderKind.Home, "Remote home", "/home"),
            new(SpecialFolderKind.Documents, "My documents", "/home/docs")];
        explorer.LoadRootAsync().GetAwaiter().GetResult();
        fake.Locations = [];
        explorer.NavigateToAsync("/a").GetAwaiter().GetResult();
        var first = explorer.ActiveTab!;
        explorer.NavigateToAsync("/a/child").GetAwaiter().GetResult();
        explorer.SearchText = "note";
        explorer.OpenTabAsync("/b").GetAwaiter().GetResult();
        var second = explorer.ActiveTab!;
        Check(explorer.Tabs.Count == 2 && second.Path == "/b" && explorer.SearchText == "", "New tab did not isolate location/search.");
        explorer.NavigateToAsync("/b/child").GetAwaiter().GetResult();
        explorer.SwitchTabAsync(first).GetAwaiter().GetResult();
        Check(explorer.AddressbarPath == "/a/child" && explorer.SearchText == "note" && explorer.CanGoBack, "Switch lost tab history/search.");
        explorer.GoBackCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(explorer.AddressbarPath == "/a", "Back used another tab's history.");
        fake.FailPath = "/b/child";
        Check(!explorer.SwitchTabAsync(second).GetAwaiter().GetResult() && explorer.ActiveTab == first
            && explorer.AddressbarPath == "/a", "Failed read committed a tab switch.");
        fake.FailPath = "/missing";
        explorer.OpenTabAsync("/missing").GetAwaiter().GetResult();
        Check(explorer.Tabs.Count == 2 && explorer.ActiveTab == first, "Failed new-tab read retained a phantom tab.");
        fake.FailPath = null;
        fake.Pending = new();
        var switchTask = explorer.SwitchTabAsync(second);
        Check(explorer.IsBusy && !explorer.CanChangeTabs, "Read did not lock tab changes.");
        explorer.OpenTabAsync("/late").GetAwaiter().GetResult();
        Check(explorer.Tabs.Count == 2, "Busy navigation created a competing tab.");
        fake.Pending.SetResult(HeaderFiles.Directory("/b/child"));
        fake.Pending = null;
        switchTask.GetAwaiter().GetResult();
        Check(explorer.ActiveTab == second && explorer.AddressbarPath == "/b/child", "Pending navigation did not commit correctly.");
        var code = new CodeEditorViewModel(EditorTestLabels.Editor, ExplorerEditorWorkspaceFiles.Wrap(files));
        code.NewDocumentCommand.Execute(null);
        code.Text = "class Draft {}";
        code.NewDocumentCommand.Execute(null);
        code.OpenDocuments[0].Path = "/workspace/Draft.cs";
        code.ActiveDocument = code.OpenDocuments[0];
        code.RequestDiscardChangesAsync = _ => Task.FromResult(false);
        var canvas = new Canvas();
        var host = new Window { Width = 1100, Height = 800, Content = canvas };
        var manager = new WindowManagerService();
        var codeView = new CodeEditorView { DataContext = code };
        var codeMenu = codeView.FindControl<Menu>("HeaderMenu")!;
        var explorerView = new ExplorerMainView { DataContext = explorer };
        try
        {
            host.Show(); Pump(); manager.Attach(canvas); manager.SetHostBounds(new CoreRect(0, 0, 1100, 800));
            var codeWindow = manager.Create(new WindowCreateOptions(new AppId("test.code"), "Code", codeView, new CoreRect(10, 10, 960, 640)));
            codeView.AttachWindowHeader(codeWindow);
            var explorerWindow = manager.Create(new WindowCreateOptions(new AppId("test.explorer"), "Explorer", explorerView, new CoreRect(10, 10, 960, 640)));
            explorerView.AttachWindowHeader(explorerWindow);
            CheckExplorerMenu(host, explorerView, explorer);
            CheckOverflowFocus(host, explorerView, width =>
            {
                Resize(explorerWindow, width);
                Pump(); host.UpdateLayout(); Pump();
            });
            var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "fused-apps");
            Directory.CreateDirectory(output);
            foreach (var style in new[] { SystemStyleIds.WindowsLike, SystemStyleIds.MacOsLike })
            foreach (var dark in new[] { false, true })
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            foreach (var width in new[] { 960, 640, 320 })
            {
                settings.SystemStyleId = style;
                settings.Appearance = settings.Appearance with { Mode = dark ? ThemeKind.Dark : ThemeKind.Light };
                settings.Language = language;
                code.RefreshLocalization();
                var editorSettingsTitle = language switch
                {
                    "zh-CN" => "代码编辑器设置",
                    "ja-JP" => "コード エディターの設定",
                    _ => "Code Editor settings",
                };
                Check(EditorTestLabels.Editor("code_editor.settings.title") == editorSettingsTitle,
                    $"Editor assembly resources must follow the {language} display language.");
                if (style == SystemStyleIds.WindowsLike && width == 320)
                {
                    CheckEditorSettings(output, language, dark);
                    CheckArchiveLayout(output, language, dark);
                }
                foreach (var (managed, name) in new[] { (codeWindow, "code"), (explorerWindow, "explorer") })
                {
                    codeWindow.View.IsVisible = name == "code";
                    explorerWindow.View.IsVisible = name == "explorer";
                    Resize(managed, width); Pump();
                    var view = managed.View;
                    var controls = Part<Grid>(view, "PART_WindowControls");
                    var tabs = Part<Control>(view, "PART_HeaderTabs");
                    Check(controls.Bounds.Width > 0 && tabs.Bounds.Width > 0, $"{name}/{style}/{width}: header lost controls or tabs.");
                    Check(!Overlap(controls, tabs, view), $"{name}/{style}/{width}: tabs overlap caption controls.");
                    if (name == "code")
                    {
                        if (width == 960)
                            Check(Equals(codeMenu.Items.OfType<MenuItem>().First().Header, EditorTestLabels.Editor("common.file")),
                                $"Code Editor's detached header must refresh its File label in {language}.");
                        var centre = Part<Control>(view, "PART_HeaderCenter");
                        Check(centre.IsVisible && !Overlap(centre, tabs, view), "Document command centre did not coexist with tabs.");
                        Check(Grid.GetRow(tabs) == 1, "Editor tabs did not get their own row.");
                    }
                    else
                    {
                        var toolbar = Part<Control>(view, "PART_HeaderToolbar");
                        Check(toolbar.IsVisible && !Overlap(toolbar, tabs, view) && !Overlap(toolbar, controls, view), "Explorer toolbar overlaps tabs or caption controls.");
                        Check(Grid.GetRow(toolbar) == (style == SystemStyleIds.MacOsLike ? 0 : 2), "Navigation toolbar ignored chrome recipe.");
                        var search = explorerView.FindControl<TextBox>("SearchBox")!;
                        var compactSearch = explorerView.FindControl<Button>("CompactSearchButton")!;
                        Check(toolbar.Bounds.Width < 600 ? compactSearch.IsVisible && compactSearch.Bounds.Width > 0 : search.Bounds.Width > 0,
                            "Folder search disappeared.");
                        CheckOverflow(explorerView, false);
                        var more = explorerView.FindControl<Button>("MoreActionsButton")!;
                        Check(more.TranslatePoint(default, view)!.Value.X + more.Bounds.Width <= view.Bounds.Width,
                            "Narrow command toolbar lost its overflow actions.");
                        var commandBar = explorerView.FindControl<Border>("CommandToolbar")!;
                        var actions = commandBar.GetVisualDescendants().OfType<Button>()
                            .Where(button => button.IsEffectivelyVisible).ToArray();
                        Check(actions.Length >= 4, "Compact command bar lost new, sort, view or overflow.");
                        foreach (var action in actions)
                        {
                            var position = action.TranslatePoint(default, commandBar)!.Value;
                            Check(position.X >= 0 && position.X + action.Bounds.Width <= commandBar.Bounds.Width,
                                $"{language}/{width}: command {action.Name} overflows the toolbar.");
                            Check(Math.Abs(position.Y - actions[0].TranslatePoint(default, commandBar)!.Value.Y) < 1,
                                "The command toolbar wrapped onto another row.");
                        }
                    }
                    if (name == "explorer" && width == 960 && language == "en-US")
                    {
                        var grid = explorerView.FindControl<DataGrid>("EntriesGrid")!;
                        var widths = grid.Columns.Select(column => column.Width).ToArray();
                        var viewport = grid.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.DataGridRowsPresenter>().Single();
                        var horizontal = grid.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
                            .Single(bar => bar.Name == "PART_HorizontalScrollbar");
                        Check(!horizontal.IsEffectivelyVisible &&
                            Math.Abs(explorerView.EntriesTableWidth - Math.Min(748, Math.Floor(viewport.Bounds.Width))) < 0.1 &&
                            grid.Columns.All(column => column.ActualWidth >= column.MinWidth),
                            $"Default columns must fit the viewport: {explorerView.EntriesTableWidth} in {viewport.Bounds}.");
                        var initial = grid.SelectedItem;
                        var originalContrast = appearance.HighContrast;
                        try
                        {
                            foreach (var column in grid.Columns) column.Width = new DataGridLength(column.MinWidth);
                            Resize(explorerWindow, 1000); Pump(); host.UpdateLayout();
                            Check(grid.Columns.All(column => column.Width.Value == column.MinWidth),
                                "Resizing must preserve manually narrowed columns.");
                            Resize(explorerWindow, 960); Pump(); host.UpdateLayout();
                            grid.SelectedItem = explorer.Entries.First();
                            Pump(); host.UpdateLayout();
                            foreach (var contrast in new[] { false, true })
                            {
                                appearance.SetAccessibility(appearance.ReducedMotion, contrast);
                                Pump(); host.UpdateLayout();
                                var rows = grid.GetVisualDescendants().OfType<DataGridRow>().OrderBy(row => row.Bounds.Y).ToArray();
                                var selectedRow = rows.Single(row => ReferenceEquals(row.DataContext, grid.SelectedItem));
                                var other = rows.First(row => row != selectedRow);
                                host.MouseMove(other.TranslatePoint(new Point(40, 12), host)!.Value);
                                Pump(); host.UpdateLayout();
                                Border Frame(DataGridRow row) => row.GetVisualDescendants().OfType<Border>()
                                    .Single(border => border.Name == "RowBorder");
                                var frame = Frame(selectedRow);
                                var outputDir = Path.GetFullPath("artifacts/modern-ui/explorer-grid");
                                Directory.CreateDirectory(outputDir);
                                using var shot = new RenderTargetBitmap(new PixelSize((int)grid.Bounds.Width, (int)grid.Bounds.Height));
                                shot.Render(grid);
                                shot.Save(Path.Combine(outputDir, $"{style}-{dark}-{contrast}.png"));
                                Check(frame.BoxShadow.Count == 1 && Equals(frame.Background, grid.FindResource("SelectionBackgroundBrush")) &&
                                    other.IsPointerOver && Equals(Frame(other).Background, grid.FindResource("SurfaceHoverBrush")),
                                    $"Explorer selection and hover must remain distinct: {frame.Background}, {frame.BoxShadow}, {Frame(other).Background}.");
                                var end = selectedRow.TranslatePoint(new Point(selectedRow.Bounds.Width, 12), grid)!.Value;
                                Check(Math.Abs(end.X - explorerView.EntriesTableWidth) <= 1 && end.X + 24 < grid.Bounds.Width &&
                                    grid.InputHitTest(new Point(end.X + 20, end.Y)) is Visual hit &&
                                    hit.FindAncestorOfType<DataGridRow>(includeSelf: true) == null,
                                    $"Explorer row must end at the last column: {end}, columns={explorerView.EntriesTableWidth}, grid={grid.Bounds}.");
                            }
                        }
                        finally
                        {
                            appearance.SetAccessibility(appearance.ReducedMotion, originalContrast);
                            for (var i = 0; i < widths.Length; i++) grid.Columns[i].Width = widths[i];
                            grid.SelectedItem = initial;
                            Pump(); host.UpdateLayout();
                        }
                    }
                    if (language == "en-US" && width != 640)
                    {
                        using var bitmap = new RenderTargetBitmap(new PixelSize(width + 20, 660));
                        bitmap.Render(host); bitmap.Save(Path.Combine(output, $"{name}-{style}-{(dark ? "dark" : "light")}-{width}.png"), new PngBitmapEncoderOptions());
                    }
                }
            }
            codeWindow.View.IsVisible = true; explorerWindow.View.IsVisible = false;
            Resize(codeWindow, 960); Pump();
            var sidebar = codeView.FindControl<Grid>("EditorContentGrid")!.ColumnDefinitions[1];
            sidebar.Width = new GridLength(340); Pump();
            Resize(codeWindow, 1000); Pump();
            Check(Math.Abs(sidebar.ActualWidth - 340) < 1, "Resizing reset the user's sidebar width.");
            Resize(codeWindow, 320); Pump();
            code.SetStatus("code_editor.status.open_failed", "offline"); Pump();
            var message = codeView.FindControl<TextBlock>("StatusMessage")!;
            Check(message.Bounds.Width >= 280 && codeView.FindControl<WrapPanel>("TextMetrics")!.Bounds.Y >= message.Bounds.Bottom,
                "Narrow editor metrics must leave a full row for status feedback.");
            var folders = codeView.FindControl<Border>("FolderPanel")!;
            var folderToggle = codeView.FindControl<Button>("FolderToggle")!;
            var documentArea = codeView.FindControl<Grid>("DocumentArea")!;
            Check(!folders.IsEffectivelyVisible && documentArea.IsEffectivelyVisible &&
                !codeView.FindControl<GridSplitter>("FolderSplitter")!.IsEffectivelyVisible,
                "Collapsed folder controls must not draw over the first line.");
            var togglePoint = folderToggle.TranslatePoint(new Point(folderToggle.Bounds.Width / 2, folderToggle.Bounds.Height / 2), host)!.Value;
            host.MouseDown(togglePoint, MouseButton.Left); host.MouseUp(togglePoint, MouseButton.Left); Pump();
            Check(folders.IsEffectivelyVisible && folders.Bounds.Width > 200 && !documentArea.IsEffectivelyVisible
                && codeView.FindControl<Button>("AddFolderButton")!.IsFocused, "Compact folders must open as a keyboard-accessible pane.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Check(folderToggle.IsFocused && !folders.IsVisible && documentArea.IsVisible, "Escape restores the editor and folder toggle.");
            code.ToggleSidebarCommand.Execute(null); Pump();
            codeView.CycleDocument(1); Pump();
            Check(!folders.IsVisible && documentArea.IsVisible, "Switching documents must dismiss compact folders.");
            codeView.CycleDocument(-1); Pump();
            Resize(codeWindow, 960); Pump();
            Check(Math.Abs(sidebar.ActualWidth - 340) < 1, "Compact layout lost the user's sidebar width.");
            code.ActiveDocument = code.OpenDocuments.Single(document => !document.IsDirty); Pump();
            var closeDocument = codeWindow.View.HeaderTabs!.GetVisualDescendants().OfType<Button>().Single(button => button.CommandParameter is CodeEditorDocument { IsDirty: false });
            Check(ReferenceEquals(closeDocument.Command, code.CloseDocumentCommand), "Reparenting lost the document close command.");
            closeDocument.Command!.Execute(closeDocument.CommandParameter); Pump();
            Check(code.OpenDocuments.Count == 1 && code.Text == "class Draft {}", $"Closing a fused tab changed draft: count={code.OpenDocuments.Count}, text={code.Text}, active={code.ActiveDocument?.DisplayName}.");
            // The tab row also carries the open-file picker now, so name the tab's own close button.
            var dirtyClose = codeWindow.View.HeaderTabs!.GetVisualDescendants().OfType<Button>()
                .Single(button => button.CommandParameter is CodeEditorDocument);
            dirtyClose.Command!.Execute(dirtyClose.CommandParameter); Pump();
            Check(code.OpenDocuments.Count == 1 && code.HasUnsavedDocuments, "Fused tab bypassed discard guard.");
            var bounds = codeWindow.Info.Bounds;
            var origin = dirtyClose.TranslatePoint(new Point(8, 8), host)!.Value;
            host.MouseDown(origin, MouseButton.Left); host.MouseMove(origin + new Vector(20, 10)); host.MouseUp(origin + new Vector(20, 10), MouseButton.Left); Pump();
            Check(codeWindow.Info.Bounds == bounds, "Tab close button started a window drag.");
            Check(ReferenceEquals(manager.ActiveWindow, codeWindow), "Clicking a child control did not activate its background window.");
            var repeats = new List<bool>();
            codeWindow.KeyDown += (_, e) => repeats.Add(e.IsRepeat);
            codeWindow.View.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.T, KeyModifiers = KeyModifiers.Control });
            host.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.T, Handled = true });
            codeWindow.View.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.T, KeyModifiers = KeyModifiers.Control });
            host.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.T });
            Check(repeats.Count == 2 && repeats.All(repeat => !repeat), "A handled release outside the managed window left its shortcut stuck as a repeat.");
            codeView.FocusFind(); Pump();
            var documentSearch = codeView.GetVisualDescendants().OfType<AvaloniaEdit.Search.SearchPanel>().Single();
            Check(host.FocusManager?.GetFocusedElement() is TextBox, "Find did not focus the search input on first open.");
            documentSearch.SearchPattern = "Draft";
            documentSearch.FindNext(); Pump();
            var editor = codeView.FindControl<AvaloniaEdit.TextEditor>("Editor")!;
            Check(editor.SelectedText == "Draft", "Document find did not select the actual matching text.");
            // Check hit testing as well as commands: a working command does not help when
            // the editor underneath intercepts the pointer before it reaches the button.
            host.UpdateLayout(); Pump();
            host.UpdateLayout();
            host.CaptureRenderedFrame();
            var searchClose = documentSearch.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, AvaloniaEdit.Search.SearchCommands.CloseSearchPanel));
            Check(searchClose.IsVisible && searchClose.Bounds.Width > 0 && searchClose.Bounds.Height > 0,
                "The find panel's close button is not laid out inside the open panel.");
            foreach (var button in documentSearch.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled))
            {
                var centre = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), editor)!.Value;
                var hit = editor.GetVisualAt(centre);
                Check(ReferenceEquals(hit, button) || hit?.GetVisualAncestors().Contains(button) == true,
                    $"The find panel button is covered by {hit?.GetType().Name}.");
            }
            var closePoint = searchClose.TranslatePoint(new Point(searchClose.Bounds.Width / 2, searchClose.Bounds.Height / 2), host)!.Value;
            var closeHit = host.GetVisualAt(closePoint);
            Check(ReferenceEquals(closeHit, searchClose) || closeHit?.GetVisualAncestors().Contains(searchClose) == true,
                $"The find panel close button is covered in the window by {closeHit?.GetType().Name} at {closePoint}.");
            searchClose.Command!.Execute(searchClose.CommandParameter); Pump();
            Check(documentSearch.IsClosed, "The find panel's close command did not close it.");
            for (var index = 0; index < 12; index++) code.NewDocumentCommand.Execute(null);
            codeView.CycleDocument(-1); Pump();
            Check(ReferenceEquals(codeView.FindControl<ListBox>("DocumentTabs")!.SelectedItem, code.ActiveDocument), "Cycling documents lost tab selection.");
            Resize(codeWindow, 320); Pump();
            var selected = codeWindow.View.HeaderTabs!.GetVisualDescendants().OfType<ListBoxItem>().Single(item => ReferenceEquals(item.DataContext, code.ActiveDocument));
            var selectedPoint = selected.TranslatePoint(default, codeWindow.View.HeaderTabs!)!.Value;
            Check(selectedPoint.X >= -1 && selectedPoint.X + selected.Bounds.Width <= codeWindow.View.HeaderTabs!.Bounds.Width + 1,
                $"Overflow document selection did not scroll into view: x={selectedPoint.X}, width={selected.Bounds.Width}, viewport={codeWindow.View.HeaderTabs!.Bounds.Width}.");
            explorerWindow.View.IsVisible = true; codeWindow.View.IsVisible = false;
            Resize(explorerWindow, 960); Pump();
            fake.FailPath = first.Path;
            var folderList = explorerView.FindControl<ListBox>("FolderTabs")!;
            var firstItem = folderList.GetVisualDescendants().OfType<ListBoxItem>().Single(item => ReferenceEquals(item.DataContext, first));
            var tabPoint = firstItem.TranslatePoint(new Point(12, firstItem.Bounds.Height / 2), host)!.Value;
            host.MouseDown(tabPoint, MouseButton.Left); host.MouseUp(tabPoint, MouseButton.Left); Pump();
            Check(explorer.ActiveTab == second && ReferenceEquals(folderList.SelectedItem, second), "Failed pointer tab selection did not restore the prior selected item.");
            fake.FailPath = null;
            explorer.NewTabCommand.ExecuteAsync(null).GetAwaiter().GetResult(); Pump();
            Check(ReferenceEquals(folderList.SelectedItem, explorer.ActiveTab), "Rejecting a pointer tab switch removed the selection binding.");
            explorer.CloseTabCommand.ExecuteAsync(explorer.ActiveTab).GetAwaiter().GetResult(); Pump();
            var closeFolder = explorerWindow.View.HeaderTabs!.GetVisualDescendants().OfType<Button>().First(button => button.CommandParameter == first);
            Check(ReferenceEquals(closeFolder.Command, explorer.CloseTabCommand), "Reparenting lost the folder tab close command.");
            closeFolder.Command!.Execute(first); Pump();
            Check(explorer.Tabs.Count == 1 && explorer.ActiveTab == second, "Closing a background folder tab changed active location.");
            explorer.SelectedEntry = explorer.Entries.Single(entry => entry.Type == FileSystemEntryType.Directory);
            Check(explorer.OpenFolderInTabCommand.CanExecute(null), "Folder context action did not expose new-tab navigation.");
            explorer.OpenFolderInTabCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            explorer.CloseTabCommand.ExecuteAsync(explorer.ActiveTab).GetAwaiter().GetResult(); Pump();
            Check(explorer.Tabs.Count == 1 && explorer.ActiveTab == second && explorer.AddressbarPath == "/b/child", "Closing active folder tab lost its neighbor.");
            Resize(explorerWindow, 640);
            var deepParent = "/project/" + new string('w', 120);
            explorer.OpenTabAsync(deepParent + "/folder/2026").GetAwaiter().GetResult(); Pump();
            var trail = explorerView.FindControl<ScrollViewer>("BreadcrumbScroll")!;
            var crumbs = trail.GetVisualDescendants().OfType<Button>().ToArray();
            var atEnd = trail.Offset.X;
            var trailPoint = trail.TranslatePoint(new Point(20, 12), host)!.Value;
            host.MouseWheel(trailPoint, new Vector(0, 1), RawInputModifiers.None); Pump();
            Check(atEnd > 0 && trail.Offset.X < atEnd, $"Wheel should reveal ancestors: {atEnd} to {trail.Offset.X}.");
            var readsBeforeCrumbs = fake.DirectoryReads;
            void MoveCrumb(Key key, PhysicalKey physical, Button expected)
            {
                host.KeyPress(key, RawInputModifiers.None, physical, null);
                host.KeyRelease(key, RawInputModifiers.None, physical, null); Pump();
                var x = expected.TranslatePoint(default, trail)!.Value.X;
                Check(expected.IsFocused && x >= -1 && x + expected.Bounds.Width <= trail.Viewport.Width + 1 &&
                    fake.DirectoryReads == readsBeforeCrumbs, $"{key} should reveal a breadcrumb without navigation: {x}, {expected.Bounds}, {trail.Viewport}.");
            }
            crumbs[^1].Focus(NavigationMethod.Tab);
            MoveCrumb(Key.Home, PhysicalKey.Home, crumbs[0]);
            MoveCrumb(Key.Right, PhysicalKey.ArrowRight, crumbs[1]);
            MoveCrumb(Key.End, PhysicalKey.End, crumbs[^1]);
            MoveCrumb(Key.Left, PhysicalKey.ArrowLeft, crumbs[^2]);
            MoveCrumb(Key.Left, PhysicalKey.ArrowLeft, crumbs[^3]);
            Check(ToolTip.GetIsOpen(crumbs[^3]) && Equals(ToolTip.GetTip(crumbs[^3]), deepParent), "The long breadcrumb retains its full path.");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Pump();
            Check(explorer.AddressbarPath == deepParent, "Enter must navigate to the focused ancestor.");
            Check(explorerView.FindControl<DataGrid>("EntriesGrid")!.SelectedItem is FileSystemEntryDto returnedFolder &&
                returnedFolder.Path == deepParent + "/folder" && explorer.SelectedEntries.Single() == returnedFolder,
                "A breadcrumb jump highlights the child leading to the original location.");
            explorer.CloseTabCommand.ExecuteAsync(explorer.ActiveTab).GetAwaiter().GetResult(); Pump();
            var closeWindowCalls = 0;
            explorer.CloseAction = () => closeWindowCalls++;
            explorer.CloseTabCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(closeWindowCalls == 1, "Closing last folder tab did not delegate to the window.");
            Resize(explorerWindow, 960); Pump();
            var wideGrid = explorerView.FindControl<DataGrid>("EntriesGrid")!;
            explorer.OpenTabAsync("/long-picker").GetAwaiter().GetResult(); Pump();
            Check(!wideGrid.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
                .Any(bar => bar.Name == "PART_HorizontalScrollbar" && bar.IsEffectivelyVisible),
                "A vertical scrollbar in a long directory must not force horizontal scrolling.");
            var historyTab = explorer.ActiveTab!;
            var bottomRows = explorer.Entries.TakeLast(2).ToArray();
            wideGrid.SelectedItem = bottomRows[0];
            wideGrid.SelectedItems.Add(bottomRows[1]);
            Pump();
            explorer.NavigateToAsync("/a").GetAwaiter().GetResult(); Pump();
            explorer.GoBackCommand.ExecuteAsync(null).GetAwaiter().GetResult(); Pump();
            host.UpdateLayout();
            Check(wideGrid.SelectedItems.Count == 2 && explorer.SelectedEntries.Count == 2 &&
                explorer.SelectedEntries.All(e => wideGrid.SelectedItems.Contains(e) && bottomRows.Any(old => old.Path == e.Path && !ReferenceEquals(old, e))),
                "History must restore only fresh, selected rows in both the grid and the model.");
            Check(wideGrid.GetVisualDescendants().OfType<DataGridRow>().Any(row =>
                row.DataContext == explorer.SelectedEntry && row.TranslatePoint(default, wideGrid) is { } point &&
                point.Y >= 0 && point.Y < wideGrid.Bounds.Height), "Back must reveal the restored selection in a long folder.");
            explorer.SwitchTabAsync(second).GetAwaiter().GetResult(); Pump();
            Check(explorer.SelectedEntries.All(e => !e.Path.StartsWith("/long-picker/")), "Selection leaked across tabs.");
            explorer.SwitchTabAsync(historyTab).GetAwaiter().GetResult(); Pump();
            Check(wideGrid.SelectedItems.Count == 2 && explorer.CanGoForward, "Switching back lost selection or forward history.");
            explorer.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult(); Pump(); host.UpdateLayout();
            Check(wideGrid.SelectedItems.Count == 2 && explorer.SelectedEntries.Count == 2 && explorer.CanGoForward &&
                explorer.SelectedEntries.All(e => wideGrid.SelectedItems.Contains(e) && explorer.Entries.Any(item => ReferenceEquals(item, e))),
                "Refreshing a long folder must preserve visible selection and forward history.");
            wideGrid.ScrollIntoView(explorer.Entries[32], null);
            Pump(); host.UpdateLayout();
            var reading = explorer.CaptureViewportAnchor!();
            explorer.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult(); Pump(); host.UpdateLayout();
            Check(reading != null && explorer.CaptureViewportAnchor!()?.Path == reading.Path && wideGrid.SelectedItems.Count == 2,
                "Refresh jumped back to a selection outside the current viewport.");
            wideGrid.SelectedItems.Clear();
            foreach (var mode in Enum.GetValues<RelaxKonOS.UI.FileBrowser.ExplorerViewMode>())
            {
                explorer.ViewMode = mode;
                Pump(); host.UpdateLayout();
                var icons = explorerView.GetVisualDescendants().OfType<ListBox>()
                    .Single(list => ReferenceEquals(list.ItemsSource, explorer.Entries));
                if (wideGrid.IsVisible) wideGrid.ScrollIntoView(explorer.Entries[0], null);
                else icons.ScrollIntoView(explorer.Entries[0]);
                Pump(); host.UpdateLayout();
                var originalListing = HeaderFiles.Directory("/long-picker");
                var earlier = Enumerable.Range(0, 40).Select(i => originalListing.Directories[0] with
                    { Name = $"added-{i}", Path = $"/long-picker/added-{i}" });
                fake.Pending = new();
                fake.Pending.SetResult(originalListing with { Directories = earlier.Concat(originalListing.Directories).ToArray() });
                explorer.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult(); Pump(); host.UpdateLayout();
                fake.Pending = null;
                Check(explorer.Entries[0].Name.StartsWith("added-") && explorer.CaptureViewportAnchor!() == explorer.Entries[0] &&
                    !explorer.HasSelection, $"Refresh hid new leading entries in {mode}.");
                explorer.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult(); Pump(); host.UpdateLayout();
                var target = explorer.Entries[52];
                if (wideGrid.IsVisible) wideGrid.ScrollIntoView(target, null);
                else icons.ScrollIntoView(target);
                Pump(); host.UpdateLayout();
                var anchor = explorer.CaptureViewportAnchor!();
                explorer.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult(); Pump(); host.UpdateLayout();
                Check(explorer.CaptureViewportAnchor!()?.Path == anchor?.Path && !explorer.HasSelection,
                    $"Manual refresh lost the first visible entry in {mode}.");
                Check(anchor != null && explorer.Entries.IndexOf(anchor) > 0 && !explorer.HasSelection,
                    $"Expected a scrolled folder without selection in {mode}.");
                explorer.SearchText = "report-1";
                Pump(); host.UpdateLayout();
                explorer.SwitchTabAsync(second).GetAwaiter().GetResult(); Pump();
                explorer.SwitchTabAsync(historyTab).GetAwaiter().GetResult(); Pump();
                Check(explorer.SearchText == "report-1", $"Switching tabs lost the filter in {mode}.");
                explorer.SearchText = "no-such-report";
                Pump(); host.UpdateLayout();
                Check(explorer.Entries.Count == 0, "Expected an empty search.");
                explorer.SearchText = string.Empty;
                Pump(); host.UpdateLayout();
                Check(explorer.CaptureViewportAnchor!()?.Path == anchor!.Path && !explorer.HasSelection,
                    $"Clearing the search lost the original reading position in {mode}.");
                explorer.NavigateToAsync("/a").GetAwaiter().GetResult(); Pump(); host.UpdateLayout();
                explorer.GoBackCommand.ExecuteAsync(null).GetAwaiter().GetResult(); Pump(); host.UpdateLayout();
                var restored = explorer.CaptureViewportAnchor!();
                Check(restored?.Path == anchor!.Path && !explorer.HasSelection,
                    $"Expected {anchor.Path} in {mode}, restored {restored?.Path}.");
                explorer.SwitchTabAsync(second).GetAwaiter().GetResult(); Pump(); host.UpdateLayout();
                explorer.SwitchTabAsync(historyTab).GetAwaiter().GetResult(); Pump(); host.UpdateLayout();
                Check(explorer.CaptureViewportAnchor!()?.Path == anchor.Path && !explorer.HasSelection,
                    $"Switching tabs lost the first visible entry in {mode}.");
                explorer.SearchText = "note";
                Pump(); host.UpdateLayout();
                fake.Pending = new();
                fake.Pending.SetResult(originalListing with
                {
                    Files = originalListing.Files.Where(file => file.Path != anchor.Path).ToArray()
                });
                explorer.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult(); Pump();
                fake.Pending = null;
                explorer.SearchText = "";
                Pump(); host.UpdateLayout();
                Check(explorer.Entries.All(row => row.Path != anchor.Path) && !explorer.HasSelection &&
                    explorer.CaptureViewportAnchor!() == explorer.Entries[0],
                    $"A deleted search origin should leave {mode} at the start without selecting a replacement.");
                explorer.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult(); Pump(); host.UpdateLayout();
            }
            explorer.CloseTabCommand.ExecuteAsync(historyTab).GetAwaiter().GetResult(); Pump();
            wideGrid.SelectedItems.Clear();
            foreach (var item in explorer.Entries) wideGrid.SelectedItems.Add(item);
            Check(wideGrid.SelectedItems.Count > 1, "Wide Explorer starts with multiple selections.");
            var selectedBeforeLanguage = wideGrid.SelectedItems.Cast<object>().ToArray();
            var readsBeforeLanguage = fake.DirectoryReads;
            var browserLanguage = settings.Language;
            var rootButton = explorerView.FindControl<ScrollViewer>("BreadcrumbScroll")!
                .GetVisualDescendants().OfType<Button>().First();
            var treeHome = explorer.Nodes.Single(node => node.Path == "/home");
            var treePc = explorer.Nodes.Single(node => node.IsComputer);
            var pathBeforeLanguage = explorer.Breadcrumbs.Select(crumb => crumb.Path).ToArray();
            foreach (var locale in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = locale;
                Pump();
                var labels = explorerView.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToArray();
                var pc = locale switch { "zh-CN" => "此电脑", "ja-JP" => "PC", _ => "This PC" };
                Check(rootButton.IsAttachedToVisualTree() && Equals(rootButton.Content, pc) &&
                    treePc.Label == pc && treeHome.Label == LocalizedText.Get("explorer.home") &&
                    treeHome.Children.Single().Label == "My documents" &&
                    pathBeforeLanguage.SequenceEqual(explorer.Breadcrumbs.Select(crumb => crumb.Path)),
                    $"Explorer must update system labels in place without translating server names ({locale}).");
                Check(labels.Contains(explorer.StatusText.ToString()) && labels.Contains(explorer.SelectionSummary)
                    && wideGrid.Columns.Select(column => column.Header).SequenceEqual(new object[]
                    {
                        explorer.NameColumnHeader, explorer.ModifiedColumnHeader, explorer.TypeColumnHeader, explorer.SizeColumnHeader,
                    }),
                    $"Explorer status, selection and sorted header did not follow {locale}.");
                var cells = wideGrid.GetVisualDescendants().OfType<TextBlock>().ToArray();
                foreach (var entry in explorer.Entries)
                {
                    if (entry.Type == FileSystemEntryType.File)
                    {
                        var size = LocalizedText.Format("explorer.properties.size_bytes", entry.Size);
                        Check(cells.Any(cell => ReferenceEquals(cell.DataContext, entry) && cell.Text == size
                            && Equals(ToolTip.GetTip(cell), size)), $"The file size and tooltip did not follow {locale}.");
                    }
                    var description = ((RelaxKonOS.AppSDK.IExplorerBrowserModel)explorer).DescribeEntry(entry);
                    Check(cells.Any(cell => ReferenceEquals(cell.DataContext, entry) && cell.Text == description),
                        $"The visible type of {entry.Name} did not follow {locale}.");
                }
                Check(wideGrid.SelectedItems.Cast<object>().SequenceEqual(selectedBeforeLanguage)
                    && fake.DirectoryReads == readsBeforeLanguage, "Changing language must preserve selection without reloading.");
            }
            settings.Language = browserLanguage;
            Pump();
            explorerView.FocusSearchBox(); Pump();
            host.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
            host.KeyRelease(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null); Pump();
            Check(wideGrid.IsKeyboardFocusWithin && wideGrid.SelectedItems.Count == 1 &&
                wideGrid.SelectedItem == explorer.Entries.Last() && explorer.SelectedEntries.Count == 1,
                "Entering the last result from the inline filter replaces the previous multi-selection.");
            var readsBeforeEscape = fake.DirectoryReads;
            explorer.SearchText = "o"; Pump();
            wideGrid.SelectAll(); Pump();
            Check(explorer.SelectedEntries.Count > 1, "Escape test needs a multiple selection.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
            Check(explorer.SelectedEntries.Count == 0 && wideGrid.IsKeyboardFocusWithin &&
                explorer.SearchText == "o" && fake.DirectoryReads == readsBeforeEscape,
                "Holding Escape cancels multiple selection without clearing the filter or leaving the list.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
            Check(explorer.SearchText == "" && wideGrid.IsKeyboardFocusWithin, "The next Escape clears the filter.");
            Resize(explorerWindow, 320); Pump();
            explorerView.FocusSearchBox(); Pump();
            var searchBox = explorerView.ActiveSearchBox;
            Check(TopLevel.GetTopLevel(searchBox) is not null, "Compact search did not open a usable popup.");
            searchBox.SetCurrentValue(TextBox.TextProperty, " .TXT　noTE "); Pump();
            searchBox.SelectionStart = 1;
            searchBox.SelectionEnd = 5;
            Resize(explorerWindow, 960); Pump();
            var inlineSearch = explorerView.ActiveSearchBox;
            Check(inlineSearch != searchBox && inlineSearch.IsFocused && inlineSearch.SelectedText == ".TXT",
                "Expanding Explorer should retain the current filter selection.");
            inlineSearch.SelectionStart = 6;
            inlineSearch.SelectionEnd = 10;
            Resize(explorerWindow, 320); Pump();
            Check(searchBox.IsFocused && searchBox.SelectedText == "noTE",
                "Narrowing Explorer should restore the current selection in the popup.");
            Check(explorer.Entries.Count == 1 && explorer.Entries[0].Name == "note.txt" &&
                explorer.SelectedEntries.Count == 0, "Compact search combines extension and name without a hidden selection.");
            searchBox.SetCurrentValue(TextBox.TextProperty, "note"); Pump();
            Check(explorer.SearchText == "note" && explorer.Entries.Count == 1, $"Compact search lost its live filter binding: text={searchBox.Text}, model={explorer.SearchText}, entries={explorer.Entries.Count}, context={ReferenceEquals(searchBox.DataContext, explorer)}.");
            var indicator = explorerView.FindControl<Control>("FilterIndicator")!;
            var clearFilter = explorerView.FindControl<Button>("ClearCompactFilterButton")!;
            Check(indicator.IsVisible && clearFilter.IsVisible, "Compact filter state is hidden.");
            host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null); Pump();
            Check(explorerView.FindControl<Grid>("EntriesScrollViewer")!.IsKeyboardFocusWithin &&
                explorer.SelectedEntry?.Name == "note.txt" && explorer.SearchText == "note",
                "Compact search must enter the filtered file list without opening the file.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
            Check(!indicator.IsVisible && explorer.SearchText == "" && wideGrid.IsKeyboardFocusWithin &&
                fake.DirectoryReads == readsBeforeEscape, "Escape from results restores the directory without a new read.");
            explorerView.FocusSearchBox(); Pump();
            searchBox.SetCurrentValue(TextBox.TextProperty, "note"); Pump();
            clearFilter.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Pump();
            Check(!indicator.IsVisible && explorer.SearchText == "", "Clear did not remove the compact filter.");
            explorerView.FocusSearchBox(); Pump();
            searchBox.SetCurrentValue(TextBox.TextProperty, "note"); Pump();
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
            manager.Focus(explorerWindow);
            explorerView.FocusAddressBox(); Pump();
            var address = explorerView.FindControl<TextBox>("AddressBox")!;
            var addressPoint = address.TranslatePoint(new Point(address.Bounds.Width / 2, address.Bounds.Height / 2), host)!.Value;
            host.MouseDown(addressPoint, MouseButton.Left); host.MouseUp(addressPoint, MouseButton.Left); Pump();
            Check(explorer.IsEditingAddress && ReferenceEquals(host.FocusManager?.GetFocusedElement(), address),
                "Clicking an active window's address input focused the frame and cancelled editing.");
            var committed = explorer.AddressbarPath;
            address.Text = "/draft-folder";
            var beforeDraft = fake.DirectoryReads;
            host.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            host.KeyPress(Key.Escape, RawInputModifiers.Shift, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.Shift, PhysicalKey.Escape, null);
            Pump();
            Check(address.IsFocused && address.Text == "/draft-folder" && explorer.AddressbarPath == committed &&
                fake.DirectoryReads == beforeDraft, "Modified Enter and Escape must preserve the Explorer address draft.");
            void FailAddress(TextBox input, string? correction = null)
            {
                input.Text = "/missing-folder";
                fake.Pending = new();
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Pump();
                Check(input.IsFocused && input.IsReadOnly, "A pending folder lookup must retain address focus.");
                fake.Pending.SetException(new IOException("missing"));
                fake.Pending = null;
                Pump();
                Check(input.IsFocused && !input.IsReadOnly && input.SelectedText == "/missing-folder",
                    "The failed address should be selected for correction.");
                if (correction is not null)
                {
                    input.SelectedText = correction;
                    host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Pump();
                    return;
                }
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Pump();
            }
            explorer.SearchText = "note";
            var priorBack = explorer.GoBackCommand.CanExecute(null);
            var priorForward = explorer.GoForwardCommand.CanExecute(null);
            address.Text = "/delayed-folder";
            var lateDirectory = fake.Pending = new();
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump();
            Check(explorer.IsBusy && address.IsFocused, "Address lookup starts before cancellation.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump();
            fake.Pending = null;
            Check(!explorer.IsBusy && explorer.SearchText == "note" &&
                priorBack == explorer.GoBackCommand.CanExecute(null) && priorForward == explorer.GoForwardCommand.CanExecute(null),
                "Escape unlocks the filtered location before the directory provider replies.");
            lateDirectory.SetResult(HeaderFiles.Directory("/delayed-folder"));
            Pump();
            Check(!explorer.IsBusy && !explorer.IsEditingAddress && explorer.AddressbarPath == committed &&
                explorer.AddressInput == committed, "Escape prevents a delayed address response from replacing the location.");
            explorer.SearchText = "";
            explorerView.FocusAddressBox(); Pump();
            FailAddress(address);
            Check(!explorer.IsEditingAddress && explorer.AddressInput == committed && explorer.AddressbarPath == committed,
                "Escape must restore the committed Explorer path.");
            host.Focus();
            explorer.IsBusy = true; explorer.IsBusy = false; Pump();
            Check(host.FocusManager?.GetFocusedElement() is Control focused && focused.GetVisualAncestors().Contains(explorerView),
                $"Completing navigation did not restore file-view focus: {host.FocusManager?.GetFocusedElement()?.GetType().Name}, active={explorerWindow.IsActive}.");
            foreach (var withDrive in new[] { true, false })
            {
                fake.PendingDrives = new();
                fake.PendingDrives.SetResult(withDrive ? [new DriveDto("/", "/", null, null, true, true)] : []);
                explorer.NavigateToAsync(null).GetAwaiter().GetResult();
                fake.PendingDrives = null;
                Pump(); host.UpdateLayout();
                explorerView.FocusAddressBox(); Pump();
                address.Text = "/draft";
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Pump();
                var overview = explorerView.GetVisualDescendants().OfType<ComputerOverviewView>().Single();
                Check(!explorer.IsEditingAddress && explorer.AddressbarPath == null && overview.IsEffectivelyVisible &&
                    host.FocusManager?.GetFocusedElement() is Button { IsEffectivelyVisible: true } activeButton &&
                    (withDrive ? overview.IsVisualAncestorOf(activeButton) : activeButton.Name == "EditAddressButton"),
                    $"Escape on This PC returns to an available control (drive={withDrive}, focus={host.FocusManager?.GetFocusedElement()}).");
                if (withDrive)
                {
                    fake.PendingDrives = new();
                    fake.PendingDrives.SetResult([new DriveDto("A", "/mnt/data", 2048, 512, true, true),
                        new DriveDto("Z", "/", 4096, 1024, true, true)]);
                    explorer.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult(); Pump();
                    fake.PendingDrives = null;
                    var refreshed = overview.GetVisualDescendants().OfType<Button>().Single(button => button.IsFocused);
                    Check(Avalonia.Automation.AutomationProperties.GetName(refreshed) == "Z" &&
                        Avalonia.Automation.AutomationProperties.GetHelpText(refreshed) == "/",
                        "Refreshing drive capacity and labels retains the focused path after reordering.");
                }
                else
                {
                    Check(overview.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Name == "ComputerEmpty"),
                        "Empty This PC exposes its empty state.");
                    explorerView.SetCloudAccounts([new CloudConnectionDto(Guid.Parse("783d6712-c2b8-4a46-abe0-e5ac3aca9a34"), "Project archive", "WebDAV", false),
                        new CloudConnectionDto(Guid.NewGuid(), "Personal", "WebDAV", true)]);
                    overview.Width = 238;
                    explorer.SearchText = "ＡＲＣＨ project";
                    Pump(); host.UpdateLayout(); Pump();
                    var card = overview.GetVisualDescendants().OfType<Button>().Single();
                    Check(Avalonia.Automation.AutomationProperties.GetName(card) == "Project archive" &&
                        card.Bounds.Width > 0 && card.TranslatePoint(new Point(card.Bounds.Width, 0), overview)!.Value.X <= overview.Bounds.Width,
                        $"Cloud filter and narrow card fit ({card.Bounds}, {overview.Bounds}).");
                    explorerView.FocusSearchBox(); Pump();
                    var cardFilter = explorerView.ActiveSearchBox;
                    for (var repeat = 0; repeat < 2; repeat++)
                        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Check(cardFilter.IsFocused, "Holding Enter in This PC search must not activate a card.");
                    host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Pump();
                    Check(card.IsFocused && !explorerView.IsCloudStorageOpen && explorer.SelectedEntries.Count == 0,
                        "Releasing Enter moves from compact search to the matching account without opening it.");
                    var previewFolder = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "computer"));
                    using (var shot = new RenderTargetBitmap(new PixelSize(238, (int)overview.Bounds.Height)))
                    {
                        shot.Render(overview);
                        shot.Save(Path.Combine(previewFolder.FullName, "cloud.png"), PngBitmapEncoderOptions.Default);
                    }
                    host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
                    Check(explorer.SearchText == "" && overview.IsKeyboardFocusWithin, "Escape on a card clears the filter.");
                    Resize(explorerWindow, 960); Pump();
                    explorerView.FocusSearchBox(); Pump();
                    var inline = explorerView.ActiveSearchBox;
                    host.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
                    host.KeyRelease(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null); Pump();
                    Check(inline != cardFilter && overview.GetVisualDescendants().OfType<Button>().Last().IsFocused,
                        "Up in inline search reaches the last visible card.");
                    explorerView.FocusSearchBox(); Pump();
                    host.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
                    explorerView.SetCloudAccounts([new CloudConnectionDto(Guid.NewGuid(), "Project archive", "WebDAV", false),
                        new CloudConnectionDto(Guid.NewGuid(), "Personal", "WebDAV", true)]);
                    Pump();
                    host.KeyRelease(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null); Pump();
                    Check(inline.IsFocused && !explorerView.IsCloudStorageOpen,
                        "Replacing a same-name cloud account during Enter cancels the pending focus change.");
                    host.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
                    host.KeyRelease(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null); Pump();
                    Check(overview.GetVisualDescendants().OfType<Button>().Last().IsFocused,
                        "A new Shift+Enter targets the current last card.");
                    explorerView.FocusSearchBox(); Pump();
                    explorer.SearchText = "absent"; Pump();
                    host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                    host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null); Pump();
                    Check(inline.IsFocused && inline.SelectedText == "absent", "An empty result selects the query instead of the clear action.");
                    var clearComputer = overview.GetVisualDescendants().OfType<Button>().Single();
                    Check(clearComputer.Name == "ClearComputerFilter", "No matching cloud account offers clear.");
                    clearComputer.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Pump();
                    Check(explorer.SearchText == "" && overview.GetVisualDescendants().OfType<Button>().Count() == 2 &&
                        overview.IsKeyboardFocusWithin, "Clearing restores both accounts and visible focus.");
                    var alpha = new CloudConnectionDto(Guid.NewGuid(), "Media", "WebDAV", false);
                    var beta = alpha with { Id = Guid.NewGuid() };
                    explorerView.SetCloudAccounts([alpha, beta]); Pump();
                    Check(overview.GetVisualDescendants().OfType<Button>().Last().Focus(NavigationMethod.Tab),
                        "The second same-name cloud account accepts keyboard focus.");
                    explorerView.SetCloudAccounts([beta, alpha]); Pump();
                    Check(overview.GetVisualDescendants().OfType<Button>().First().IsFocused,
                        "Reordering same-name accounts preserves focus by connection ID.");
                    Resize(explorerWindow, 320); Pump();
                    Check(overview.GetVisualDescendants().OfType<Button>().First().IsFocused,
                        "Resizing preserves the focused account.");
                    explorerView.SetCloudAccounts([alpha]); Pump();
                    Check(explorerView.FindControl<Button>("EditAddressButton")!.IsFocused,
                        "Removing the focused account never targets its same-name neighbor.");
                    overview.Width = double.NaN;
                    explorerView.SetCloudAccounts(null);
                }
                explorer.NavigateToAsync(committed).GetAwaiter().GetResult(); Pump();
            }
            IReadOnlyList<string>? confirmed = null;
            using (var delayed = new ExplorerViewModel(files, new ExplorerPickerOptions(ExplorerPickerMode.OpenFile),
                       paths => confirmed = paths))
            {
                delayed.NavigateToAsync("/a").GetAwaiter().GetResult();
                var note = delayed.Entries.Single(entry => entry.Name == "note.txt");
                foreach (var change in new[] { "edit", "address", "navigate", "cancel" })
                {
                    fake.PendingInfo = new();
                    delayed.PickerEntryName = "note.txt";
                    var lookup = delayed.ConfirmPickerCommand.ExecuteAsync(null);
                    Check(!lookup.IsCompleted, "Manual path should await file metadata.");
                    if (change == "edit") delayed.PickerEntryName = "new.txt";
                    else if (change == "address")
                    {
                        delayed.AddressInput = "/draft";
                        delayed.CancelAddressEdit();
                    }
                    else if (change == "navigate") delayed.NavigateToAsync("/b").GetAwaiter().GetResult();
                    else delayed.CancelPickerCommand.Execute(null);
                    Pump();
                    var cancelled = fake.InfoToken.IsCancellationRequested;
                    Check(lookup.IsCompletedSuccessfully, $"The picker still waits for a cancelled read after {change}.");
                    var locationBeforeReply = delayed.AddressbarPath;
                    fake.PendingInfo.SetResult(change == "edit"
                        ? note with { Type = FileSystemEntryType.Directory, Path = "/late-folder" }
                        : note);
                    Pump();
                    Check(cancelled && lookup.IsCompletedSuccessfully && confirmed is null && delayed.AddressbarPath == locationBeforeReply,
                        $"A late lookup cannot confirm the previous path after {change}.");
                }
                delayed.PickerEntryName = "next.txt";
                fake.PendingInfo = new();
                Check(delayed.ConfirmPickerCommand.CanExecute(null), "The corrected file name can be submitted.");
                var retry = delayed.ConfirmPickerCommand.ExecuteAsync(null);
                fake.PendingInfo.SetResult(note with { Path = "/b/next.txt", Name = "next.txt" });
                Pump();
                Check(retry.IsCompletedSuccessfully && confirmed is ["/b/next.txt"], "The new lookup returns the corrected path.");
                fake.PendingInfo = null;
            }
            using (var closing = new ExplorerViewModel(files, new ExplorerPickerOptions(), _ => { },
                initialDirectory: "/should-not-open"))
            {
                fake.PendingDrives = new();
                var beforeClose = fake.DirectoryReads;
                var loadingRoot = closing.LoadRootAsync();
                var modal = manager.ShowDialogAsync<string[]>(explorerWindow, "Opening", dialog =>
                {
                    closing.CancelAction = dialog.Cancel;
                    return ServerFilePickerView.ForDialog(closing, dialog.Result);
                }, new CoreRect(0, 0, 480, 420));
                Pump();
                Check(!loadingRoot.IsCompleted && fake.DriveToken.CanBeCanceled && !fake.DriveToken.IsCancellationRequested,
                    "The picker owns the pending drive request.");
                closing.CancelAction!();
                SpinWait.SpinUntil(() => { Pump(); return modal.IsCompleted && fake.DriveToken.IsCancellationRequested; }, 2000);
                Check(modal.IsCompletedSuccessfully && fake.DriveToken.IsCancellationRequested,
                    "Cancelling the picker cancels its pending drive request.");
                var oldStatus = closing.StatusText.ToString();
                fake.PendingDrives.SetResult([]);
                fake.PendingDrives = null;
                Pump();
                Check(loadingRoot.IsCompletedSuccessfully && closing.Nodes.Count == 0 && closing.StatusText.ToString() == oldStatus
                    && fake.DirectoryReads == beforeClose, "Late drives cannot rebuild a closed picker or open its remembered folder.");
            }
            var previousPickerLanguage = settings.Language;
            foreach (var (options, key, expected) in new[]
            {
                (RelaxKonOS.Client.Apps.AppInstaller.AppInstallerApp.ServerPackageOptions,
                    "app_installer.package_file_filter", new[] { "app.roapp" }),
                (RelaxKonOS.Client.Apps.ComponentCenter.ComponentCenterHostWorkspace.ServerPackageOptions,
                    "component_center.download.archive", new[] { "a.zip", "b.tar.gz", "c.gz" }),
            })
            {
                using var packages = new ExplorerViewModel(files, options, _ => throw new Exception("Unexpected package selection."));
                ServerFilePickerView packageView = null!;
                var choice = manager.ShowDialogAsync<string[]>(explorerWindow, "Choose package", dialog =>
                {
                    packages.CancelAction = dialog.Cancel;
                    return packageView = ServerFilePickerView.ForDialog(packages, dialog.Result);
                }, new CoreRect(0, 0, 480, 420));
                var listing = HeaderFiles.Directory("/packages");
                fake.Pending = new();
                fake.Pending.SetResult(listing with
                {
                    Files = new[] { "app.roapp", "a.zip", "b.tar.gz", "c.gz", "notes.txt" }
                        .Select(name => listing.Files[0] with { Name = name, Path = "/packages/" + name }).ToArray()
                });
                packages.NavigateToAsync("/packages").GetAwaiter().GetResult();
                fake.Pending = null;
                Pump();
                var types = packageView.FindControl<ComboBox>("PickerType")!;
                var before = fake.DirectoryReads;
                foreach (var locale in new[] { "en-US", "zh-CN", "ja-JP" })
                {
                    settings.Language = locale;
                    Pump();
                    var label = LocalizedText.Get(key);
                    Check(label != key && types.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                        block.Text == label && block.TextLayout.TextLines.All(line => !line.HasCollapsed)),
                        $"Package filter label unavailable at {locale}: {key}.");
                    Check(packages.AllowMultipleFiles == (key == "app_installer.package_file_filter")
                        && packages.Entries.Where(entry => entry.Type == FileSystemEntryType.File)
                            .Select(entry => entry.Name).Order().SequenceEqual(expected) && fake.DirectoryReads == before,
                        $"Package filter changed its scope at {locale}: {key}.");
                    var counts = packageView.FindControl<TextBlock>("PickerStatus")!;
                    Check(counts.Text == LocalizedText.Format("explorer.status.directory_ready", 1, expected.Length),
                        $"Package count includes files excluded by {key}.");
                    packages.SearchText = expected[0];
                    Pump();
                    Check(counts.Text == LocalizedText.Format("explorer.status.directory_ready", 0, 1),
                        "Search counts only the visible matching package.");
                    packages.SearchText = "";
                    Pump();
                    Check(counts.Text == LocalizedText.Format("explorer.status.directory_ready", 1, expected.Length)
                        && fake.DirectoryReads == before, "Clearing search restores filtered counts locally.");
                }
                fake.Pending = new();
                Check(types.IsEnabled, "The loaded picker allows file type changes.");
                var pendingNavigation = packages.NavigateToAsync("/late-package-list");
                Pump();
                Check(!types.IsEnabled, "A pending directory read locks the file type until the listing is ready.");
                var token = fake.DirectoryToken;
                Check(token.CanBeCanceled && !token.IsCancellationRequested && !pendingNavigation.IsCompleted,
                    "The picker owns the pending directory request.");
                packageView.FindControl<TextBox>("PickerFilter")!.Focus();
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                SpinWait.SpinUntil(() => { Pump(); return choice.IsCompleted && explorerWindow.IsActive; }, 2000);
                Check(choice.IsCompletedSuccessfully && choice.Result is null && explorerWindow.IsActive
                    && explorerWindow.View.IsKeyboardFocusWithin,
                    "Escape cancels the package picker and restores its owner.");
                Pump();
                Check(token.IsCancellationRequested, "Escape cancels the directory read.");
                fake.Pending.SetResult(HeaderFiles.Directory("/late-package-list"));
                fake.Pending = null;
                Pump();
                Check(pendingNavigation.IsCompletedSuccessfully && packages.AddressbarPath == "/packages",
                    "A late directory response cannot change the closed picker location.");
            }
            settings.Language = previousPickerLanguage;
            Pump();
            var suppliedFilter = new ExplorerFileFilter("Project notes (*.txt)", ["*.txt"]);
            var openCommits = 0;
            using var picker = new ExplorerViewModel(files,
                new ExplorerPickerOptions(ExplorerPickerMode.OpenFile, Filters: [suppliedFilter]), _ => openCommits++);
            var pickerView = new ServerFilePickerView { DataContext = picker };
            var pickerResult = manager.ShowDialogAsync<string[]>(explorerWindow, "Choose file", dialog =>
            {
                picker.CancelAction = dialog.Cancel;
                return pickerView;
            }, new CoreRect(0, 0, 640, 480));
            var pickerWindow = manager.Windows.Single(w => w.View.Content == pickerView);
            Pump();
            Check(!pickerWindow.View.HasTitleBarContent && picker.Tabs.Count == 0, "File picker acquired application tabs/chrome.");
            var filter = pickerView.FindControl<TextBox>("PickerFilter")!;
            var pickerAddress = pickerView.FindControl<TextBox>("PickerAddress")!;
            var clear = pickerView.FindControl<Button>("ClearPickerFilter")!;
            void PickerKey(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.Control)
            {
                host.KeyPress(key, modifiers, physical, null);
                host.KeyRelease(key, modifiers, physical, null);
                Pump();
            }
            picker.NavigateToAsync("/a").GetAwaiter().GetResult();
            Pump();
            var openName = pickerView.FindControl<TextBox>("PickerName")!;
            void SubmitName(string name, FileSystemEntryDto? metadata)
            {
                fake.PendingInfo = new();
                fake.PendingInfo.SetResult(metadata);
                openName.Focus();
                openName.SetCurrentValue(TextBox.TextProperty, name);
                Pump();
                PickerKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
                fake.PendingInfo = null;
            }
            var testFolder = new FileSystemEntryDto("/a/folder", "folder", null, FileSystemEntryType.Directory,
                null, null, null, false, false, null);
            SubmitName("missing.txt", null);
            Check(picker.PickerStatusText == LocalizedText.Get("explorer.status.file_not_found") &&
                openName.Text == "missing.txt" && !pickerResult.IsCompleted, $"Missing files keep the entered name for correction: {picker.PickerStatusText}, {picker.PickerEntryName}, {openName.IsFocused}.");
            SubmitName("wrong.png", testFolder with { Name = "wrong.png", Path = "/a/wrong.png", Type = FileSystemEntryType.File });
            Check(picker.PickerStatusText == LocalizedText.Get("explorer.status.file_type_mismatch") &&
                openName.Text == "wrong.png" && !pickerResult.IsCompleted, "A file type mismatch has its own explanation.");
            picker.Filters.Add(ExplorerFileFilter.AllFiles);
            picker.SelectedFilter = ExplorerFileFilter.AllFiles;
            Pump();
            Check(openName.Text == "wrong.png" && picker.CanConfirmPicker && openCommits == 0,
                "Changing file type keeps the manually entered name available for retry.");
            picker.SelectedFilter = suppliedFilter;
            filter.Text = "no-such-entry";
            Pump();
            Check(openName.Text == "wrong.png" && picker.Entries.Count == 0 && openCommits == 0,
                "Filtering the same directory preserves a typed name.");
            filter.Text = "";
            picker.Filters.Remove(ExplorerFileFilter.AllFiles);
            Pump();
            picker.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Pump();
            Check(openName.Text == "wrong.png" && openCommits == 0,
                "A same-directory refresh keeps the typed name without opening it.");
            var noteEntry = picker.Entries.Single(entry => entry.Name == "note.txt");
            picker.UpdatePickerSelection([noteEntry]);
            Pump();
            Check(openName.Text == "\"note.txt\"", "Selecting a file supersedes the typed draft.");
            picker.UpdatePickerSelection([]);
            Pump();
            Check(string.IsNullOrEmpty(openName.Text) && !picker.CanConfirmPicker,
                "Clearing a selection does not resurrect the superseded draft.");
            openName.SetCurrentValue(TextBox.TextProperty, "/a/folder");
            Pump();
            Check(picker.PickerStatusText != LocalizedText.Get("explorer.status.file_type_mismatch"),
                "Editing a rejected name clears its stale diagnostic.");
            fake.FailPath = "/a/folder";
            SubmitName("/a/folder", testFolder);
            fake.FailPath = null;
            Check(picker.AddressbarPath == "/a" && openName.Text == "/a/folder" && openCommits == 0,
                "A failed folder read keeps the loaded directory and typed path.");
            fake.Pending = new();
            SubmitName("/a/folder", testFolder);
            Check(openName.IsReadOnly && picker.IsBusy && openName.Text == "/a/folder" && openCommits == 0,
                "Opening a typed folder protects its name while loading.");
            host.KeyTextInput("late");
            Check(openName.Text == "/a/folder", "Input during the read cannot replace the pending path.");
            fake.Pending.SetResult(HeaderFiles.Directory("/a/folder"));
            fake.Pending = null;
            Pump();
            Check(!openName.IsReadOnly && picker.AddressbarPath == "/a/folder" && string.IsNullOrEmpty(openName.Text) &&
                ReferenceEquals(picker.SelectedFilter, suppliedFilter) && !pickerResult.IsCompleted && openCommits == 0,
                "Entering a folder by name navigates without submitting or changing file types.");
            pickerAddress.Focus();
            var pickerPath = picker.AddressbarPath;
            var lateDrives = fake.PendingDrives = new();
            pickerAddress.Text = "";
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump();
            Check(picker.IsBusy, "Empty picker address starts a drive lookup.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump();
            fake.PendingDrives = null;
            Check(!picker.IsBusy && pickerAddress.IsFocused && picker.AddressInput == pickerPath && !pickerResult.IsCompleted,
                "Cancelling the drive lookup keeps the picker ready for the next address.");
            FailAddress(pickerAddress);
            Check(picker.AddressInput == pickerPath && picker.AddressbarPath == pickerPath && !pickerResult.IsCompleted,
                "Escape in the picker address must restore the path without dismissing the dialog.");
            FailAddress(pickerAddress, "/corrected");
            lateDrives.SetResult([]);
            Pump();
            Check(picker.AddressbarPath == "/corrected" && pickerAddress.IsFocused && !pickerResult.IsCompleted,
                "Correcting the selected address should navigate without accepting the picker.");
            pickerAddress.Text = pickerPath;
            PickerKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
            PickerKey(Key.Escape, PhysicalKey.Escape, RawInputModifiers.Shift);
            Check(picker.AddressbarPath == "/corrected" && pickerAddress.Text == pickerPath && !pickerResult.IsCompleted,
                "Ctrl+Enter and Shift+Escape must leave the pending picker address intact.");
            PickerKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
            PickerKey(Key.F, PhysicalKey.F);
            Check(filter.IsFocused && !clear.IsVisible, "Ctrl+F enters an empty picker filter.");
            filter.Text = "report";
            Pump();
            PickerKey(Key.L, PhysicalKey.L);
            Check(pickerAddress.IsFocused && clear.IsVisible, "Ctrl+L preserves the current filter.");
            var tools = pickerView.GetVisualDescendants().OfType<Button>()
                .Where(b => b.Classes.Contains("header-action") && b.IsEffectivelyVisible).ToArray();
            Check(tools.Length == 5 && tools.All(b => b.Bounds.Width == 32 && b.Bounds.Height == 32
                && b.Content is Avalonia.Controls.Shapes.Path { Data: not null, IsHitTestVisible: false }
                && !string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetName(b))),
                "Picker navigation, refresh and clear use named vector actions with consistent targets.");
            PickerKey(Key.F, PhysicalKey.F);
            Check(filter.SelectedText == "report", "Ctrl+F selects the current filter for replacement.");
            PickerKey(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
            Check(filter.IsFocused && picker.SearchText == "" && !clear.IsVisible && !pickerResult.IsCompleted && manager.Windows.Contains(pickerWindow),
                "Escape clears the filter without dismissing the picker.");
            picker.NavigateToAsync("/long-picker").GetAwaiter().GetResult();
            Pump();
            PickerKey(Key.D, PhysicalKey.D, RawInputModifiers.Alt);
            Check(pickerAddress.IsFocused && pickerAddress.SelectedText == "/long-picker", "Alt+D selects the picker address.");
            var pickerFiles = (HeaderFiles)(object)files;
            var reads = pickerFiles.DirectoryReads;
            PickerKey(Key.F5, PhysicalKey.F5, RawInputModifiers.None);
            PickerKey(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
            Check(picker.AddressbarPath == "/long-picker" && pickerFiles.DirectoryReads == reads,
                "Editing the address must not navigate or refresh.");
            picker.NavigateToAsync("/long-picker/folder").GetAwaiter().GetResult();
            Pump();
            var refreshButton = pickerView.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Command == picker.RefreshCommand);
            void NavigateKey(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.Alt)
            {
                Check(refreshButton.Focus(), "Picker navigation toolbar must accept keyboard focus.");
                PickerKey(key, physical, modifiers);
                Check(!pickerResult.IsCompleted, "Navigation cannot confirm the picker.");
            }
            filter.Focus();
            reads = pickerFiles.DirectoryReads;
            PickerKey(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            PickerKey(Key.F5, PhysicalKey.F5, RawInputModifiers.None);
            Check(filter.IsFocused && pickerFiles.DirectoryReads == reads && picker.AddressbarPath == "/long-picker/folder",
                "Editing the filter must not navigate or refresh.");
            filter.SetCurrentValue(TextBox.TextProperty, "ab");
            filter.SelectionStart = filter.SelectionEnd = filter.CaretIndex = 2;
            PickerKey(Key.Back, PhysicalKey.Backspace, RawInputModifiers.None);
            Check(filter.IsFocused && picker.SearchText == "a" && pickerFiles.DirectoryReads == reads &&
                picker.AddressbarPath == "/long-picker/folder", "Backspace edits the filter without navigating.");
            PickerKey(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
            PickerKey(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
            Check(pickerView.FindControl<Grid>("FileList")!.IsKeyboardFocusWithin, "Down enters the picker list.");
            PickerKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            Check(!pickerResult.IsCompleted && picker.AddressbarPath == "/long-picker/folder" && pickerFiles.DirectoryReads == reads,
                "Shift+Enter must not open a picker entry or accept a file.");
            PickerKey(Key.Back, PhysicalKey.Backspace, RawInputModifiers.None);
            Check(!pickerResult.IsCompleted && picker.AddressbarPath == "/long-picker" && pickerFiles.DirectoryReads == reads + 1,
                "Backspace in the picker list goes back one history entry.");
            NavigateKey(Key.Right, PhysicalKey.ArrowRight);
            Check(picker.AddressbarPath == "/long-picker/folder", "Forward restores the directory after Backspace.");
            filter.Focus();
            PickerKey(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
            PickerKey(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
            Check(!pickerResult.IsCompleted && picker.AddressbarPath == "/long-picker", "Alt+Left goes back in picker history.");
            NavigateKey(Key.Right, PhysicalKey.ArrowRight);
            Check(picker.AddressbarPath == "/long-picker/folder", "Alt+Right goes forward in picker history.");
            NavigateKey(Key.Up, PhysicalKey.ArrowUp);
            Check(picker.AddressbarPath == "/long-picker", "Alt+Up opens the parent directory.");
            reads = pickerFiles.DirectoryReads;
            NavigateKey(Key.F5, PhysicalKey.F5, RawInputModifiers.None);
            Check(pickerFiles.DirectoryReads == reads + 1 && picker.AddressbarPath == "/long-picker",
                "F5 reads the current directory exactly once.");
            var fileList = pickerView.FindControl<Grid>("FileList")!;
            var empty = pickerView.FindControl<TextBlock>("PickerEmpty")!;
            var noMatches = pickerView.FindControl<TextBlock>("PickerNoMatches")!;
            var resetPickerFilter = pickerView.FindControl<Button>("ResetPickerFilter")!;
            foreach (var mode in Enum.GetValues<RelaxKonOS.UI.FileBrowser.ExplorerViewMode>())
            {
                picker.ViewMode = mode;
                Pump();
                const string parent = "/many-folders";
                const string child = parent + "/item-195";
                picker.NavigateToAsync(parent).GetAwaiter().GetResult();
                picker.NavigateToAsync(child).GetAwaiter().GetResult();
                Pump();
                void CheckReturn(string action)
                {
                    Pump();
                    var area = pickerView.FindControl<Grid>("FileList")!;
                    var visible = area.GetVisualDescendants().OfType<Control>().Any(row =>
                        row is DataGridRow or ListBoxItem && row.IsEffectivelyVisible &&
                        row.DataContext is FileSystemEntryDto entry && entry.Path == child &&
                        row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), area) is { } center &&
                        new Rect(area.Bounds.Size).Contains(center));
                    Check(visible && !picker.HasSelection && !picker.CanConfirmPicker && !pickerResult.IsCompleted,
                        $"{mode}: {action} reveals the previous folder without choosing it (visible={visible}).");
                }
                picker.GoBackCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                CheckReturn("Back");
                picker.GoForwardCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Pump();
                picker.GoUpCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                CheckReturn("Up");
                picker.NavigateToAsync("/long-picker").GetAwaiter().GetResult();
                Pump();
                filter.Focus();
                filter.Text = "report-7"; Pump();
                var previousFirst = picker.Entries.First();
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                picker.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult(); Pump();
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Pump();
                Check(!ReferenceEquals(previousFirst, picker.Entries.First()) && filter.IsFocused &&
                    picker.SelectedEntry == null && !pickerResult.IsCompleted,
                    $"{mode}: A refresh cancels a held Enter even for an identical file name.");
                host.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
                filter.Text = "note"; Pump();
                host.KeyRelease(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null); Pump();
                Check(filter.IsFocused && picker.SelectedEntry == null && !pickerResult.IsCompleted,
                    $"{mode}: A changed query cancels a pending jump to the last result.");
                var beforeFilter = pickerFiles.DirectoryReads;
                filter.Text = " ．ＴＸＴ　report－７ ";
                Pump();
                Check(picker.Entries.Count == 11 && picker.Entries.All(e => e.Name.StartsWith("report-7") && e.Name.EndsWith(".txt")),
                    $"{mode}: Only names matching both terms appear.");
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Pump();
                Check(filter.IsFocused && !pickerResult.IsCompleted, $"{mode}: Holding Enter stays in search.");
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Pump();
                Check(fileList.IsKeyboardFocusWithin && picker.SelectedEntry == picker.Entries.First() && !pickerResult.IsCompleted,
                    $"{mode}: Enter locates the first result without opening it.");
                PickerKey(Key.F, PhysicalKey.F);
                PickerKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
                Check(fileList.IsKeyboardFocusWithin && picker.SelectedEntry == picker.Entries.Last() && !pickerResult.IsCompleted,
                    $"{mode}: Shift+Enter locates the final match.");
                PickerKey(Key.F, PhysicalKey.F);
                filter.Text = "note　folder";
                Pump();
                Check(noMatches.IsEffectivelyVisible && !picker.CanConfirmPicker,
                    $"{mode}: Words on different entries do not create a selectable match.");
                filter.SelectionStart = filter.SelectionEnd = 0;
                PickerKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
                Check(filter.IsFocused && filter.SelectedText == filter.Text && !pickerResult.IsCompleted,
                    $"{mode}: Enter selects an unmatched query for replacement.");
                filter.Text = ".TXT　note";
                Pump();
                Check(pickerFiles.DirectoryReads == beforeFilter && !pickerResult.IsCompleted,
                    $"{mode}: Refining a name stays local and leaves the dialog open.");
                PickerKey(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
                Check(fileList.IsKeyboardFocusWithin && picker.SelectedEntry?.Name == "note.txt" &&
                    picker.CanConfirmPicker && !pickerResult.IsCompleted, $"{mode}: Down selects without opening the matching file.");
                PickerKey(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
                Check(filter.IsFocused && picker.SearchText == "" && !picker.CanConfirmPicker && !pickerResult.IsCompleted,
                    $"{mode}: Escape clears the filter and selection without closing the picker.");
                PickerKey(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.None);
                Check(fileList.IsKeyboardFocusWithin && picker.SelectedEntry == picker.Entries.Last(),
                    $"{mode}: Up enters the final visible result.");
                Check(picker.Entries.Count > 60 && fileList.GetVisualDescendants().OfType<Control>().Any(row =>
                    row is DataGridRow or ListBoxItem && row.IsEffectivelyVisible && row.DataContext == picker.SelectedEntry &&
                    row.TranslatePoint(default, fileList) is { } at && at.Y >= 0 && at.Y + row.Bounds.Height <= fileList.Bounds.Height + 1),
                    $"{mode}: the last entry must scroll into view.");
                PickerKey(Key.F, PhysicalKey.F);
                filter.Text = "no-such-entry";
                Pump();
                PickerKey(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
                Check(noMatches.IsEffectivelyVisible && !empty.IsEffectivelyVisible && noMatches.Bounds.Width > 0,
                    $"{mode}: A filter with no results needs a visible explanation.");
                Check(filter.IsFocused && !picker.CanConfirmPicker, $"{mode}: No matches leaves typing focus in the filter.");
                host.UpdateLayout();
                Check(resetPickerFilter.IsEffectivelyVisible && resetPickerFilter.Bounds.Width > 0,
                    $"{mode}: Unmatched names offer a direct reset.");
                var center = resetPickerFilter.TranslatePoint(new Point(resetPickerFilter.Bounds.Width / 2,
                    resetPickerFilter.Bounds.Height / 2), host)!.Value;
                host.MouseDown(center, MouseButton.Left);
                host.MouseUp(center, MouseButton.Left);
                Pump();
                Check(filter.IsFocused && picker.SearchText == "" && !resetPickerFilter.IsEffectivelyVisible &&
                    picker.Entries.Count > 60 && ReferenceEquals(picker.SelectedFilter, suppliedFilter) &&
                    pickerFiles.DirectoryReads == beforeFilter && !picker.CanConfirmPicker && !pickerResult.IsCompleted,
                    $"{mode}: Reset keeps the file type, restores the list and returns focus without reading or selecting.");
                filter.Text = "still-no-such-entry";
                Pump();
                Check(resetPickerFilter.Focus(NavigationMethod.Tab), $"{mode}: Keyboard focus reaches the filter reset.");
                PickerKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
                Check(filter.IsFocused && picker.SearchText == "" && picker.Entries.Count > 60 &&
                    pickerFiles.DirectoryReads == beforeFilter && !pickerResult.IsCompleted,
                    $"{mode}: Enter on reset clears the filter without submitting the picker.");
            }
            picker.NavigateToAsync("/empty").GetAwaiter().GetResult();
            Pump(); host.UpdateLayout();
            Check(empty.IsEffectivelyVisible && !noMatches.IsEffectivelyVisible, "Empty listing differs from no search matches.");
            fake.Pending = new();
            var pendingRefresh = picker.RefreshCommand.ExecuteAsync(null);
            Pump();
            Check(!empty.IsEffectivelyVisible, "A pending refresh must not look like an empty directory.");
            fake.Pending.SetException(new IOException("missing"));
            fake.Pending = null;
            Pump();
            Check(pendingRefresh.IsCompletedSuccessfully && !empty.IsEffectivelyVisible && !noMatches.IsEffectivelyVisible,
                "A failed refresh must not look like an empty directory.");
            picker.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Pump();
            Check(empty.IsEffectivelyVisible, "Retry restores the empty state after a successful read.");
            var pickerLanguage = settings.Language;
            foreach (var (locale, expectedFeedback) in new[]
            {
                ("en-US", "No matching items"), ("zh-CN", "没有匹配的项目"), ("ja-JP", "一致する項目がありません")
            })
            {
                settings.Language = locale;
                filter.Text = "again";
                Pump();
                Check(ReferenceEquals(picker.SelectedFilter, suppliedFilter)
                    && pickerView.FindControl<ComboBox>("PickerType")!.GetVisualDescendants().OfType<TextBlock>()
                        .Any(label => label.Text == "Project notes (*.txt)"),
                    $"Changing to {locale} replaced a caller-supplied filter.");
                Check(noMatches.IsEffectivelyVisible && noMatches.Text == expectedFeedback && !resetPickerFilter.IsEffectivelyVisible,
                    $"Empty directories retain search feedback without offering an ineffective reset in {locale}.");
                pickerAddress.Text = "/draft";
                Pump();
                Check(!noMatches.IsEffectivelyVisible, "An uncommitted path must not show the old filter result.");
                picker.CancelAddressEdit();
                Pump();
            }
            settings.Language = pickerLanguage;
            Pump();
            clear.Focus();
            PickerKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
            Check(filter.IsFocused && picker.SearchText == "" && !clear.IsVisible, "Clear restores picker filter focus.");
            PickerKey(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
            // Modal cleanup is posted by a continuation after the result completes.
            SpinWait.SpinUntil(() => { Pump(); return !manager.Windows.Contains(pickerWindow); }, 2000);
            Check(pickerResult.IsCompletedSuccessfully && pickerResult.Result is null && !manager.Windows.Contains(pickerWindow),
                $"Escape with no filter dismisses the modal picker: {pickerResult.Status}, open={manager.Windows.Contains(pickerWindow)}.");
            Action<string[]>? finishSave = null;
            using var save = new ExplorerViewModel(files,
                new ExplorerPickerOptions(ExplorerPickerMode.SaveFile, DefaultFileName: "report.v2.txt"),
                paths => finishSave!(paths.ToArray()));
            save.NavigateToAsync("/a").GetAwaiter().GetResult();
            var saveView = new ServerFilePickerView { DataContext = save };
            var saveDialog = manager.ShowDialogAsync<string[]>(explorerWindow, "Save as", dialog =>
            {
                finishSave = dialog.Close;
                save.CancelAction = dialog.Cancel;
                return saveView;
            }, new CoreRect(0, 0, 640, 480));
            Pump();
            var nameBox = saveView.FindControl<TextBox>("PickerName")!;
            var confirm = saveView.FindControl<Button>("PickerConfirm")!;
            Check(nameBox.IsFocused && nameBox.SelectedText == "report.v2", "Save as selects only the stem.");
            var saveWindow = manager.Windows.Single(w => w.View.Content == saveView);
            Resize(saveWindow, 320);
            Pump(); host.UpdateLayout();
            var typePicker = saveView.GetVisualDescendants().OfType<ComboBox>().Single();
            Check(nameBox.Bounds.Width >= 150 && !Overlap(nameBox, typePicker, saveView) &&
                saveView.FindControl<Grid>("FileList")!.Bounds.Width >= 260 && nameBox.IsFocused,
                "Narrow save picker keeps the file name, type and entries usable.");
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(AppContext.BaseDirectory, "preview-qa"));
            using (var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(
                (int)saveView.Bounds.Width, (int)saveView.Bounds.Height)))
            {
                frame.Render(saveView);
                frame.Save(System.IO.Path.Combine(AppContext.BaseDirectory, "preview-qa", "save-narrow.png"),
                    new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
            var status = saveView.FindControl<TextBlock>("PickerStatus")!;
            var saveFilter = saveView.FindControl<TextBox>("PickerFilter")!;
            var folderTree = saveView.FindControl<TreeView>("PickerFolders")!;
            var table = saveView.FindControl<DataGrid>("EntriesTable")!;
            foreach (var locale in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = locale;
                foreach (var width in new[] { 320, 480, 530, 960, 320 })
                {
                    Resize(saveWindow, width);
                    Pump(); host.UpdateLayout();
                    Check(Equals(confirm.Content, LocalizedText.Get("common.save"))
                        && Avalonia.Automation.AutomationProperties.GetName(nameBox) == LocalizedText.Get("explorer.picker.file_name_label"),
                        $"Save controls did not follow {locale}.");
                    Check(status.Text == string.Format(LocalizedText.Get("explorer.status.directory_ready"), 1, 1)
                        && status.TextLayout.TextLines.Count == 1
                        && !status.TextLayout.TextLines[0].HasCollapsed,
                        $"Folder and file counts must fit on one line at {locale}/{width}: {status.Text}.");
                    Check(typePicker.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                            label.Text == LocalizedText.Get("explorer.picker.all_files")),
                        $"Default file filter did not follow {locale}.");
                    if (width == 960)
                    {
                        var visibleCells = table.GetVisualDescendants().OfType<TextBlock>().Select(cell => cell.Text).ToArray();
                        Check(visibleCells.Contains(LocalizedText.Get("explorer.entry_type.directory"))
                            && visibleCells.Contains(LocalizedText.Format("explorer.properties.size_bytes", 100)),
                            $"Picker details did not follow {locale}.");
                    }
                    var hint = new TextBlock { Text = saveFilter.PlaceholderText, FontSize = saveFilter.FontSize,
                        FontFamily = saveFilter.FontFamily };
                    hint.Measure(Size.Infinity);
                    Check(!string.IsNullOrWhiteSpace(hint.Text) && hint.DesiredSize.Width + saveFilter.Padding.Left + saveFilter.Padding.Right < saveFilter.Bounds.Width
                        && ToolTip.GetTip(saveFilter)?.ToString()?.Contains("Ctrl+F") == true,
                        $"Filter hint or shortcut unavailable at {locale}/{width}.");
                    Check(!Overlap(nameBox, typePicker, saveView) && nameBox.Bounds.Width >= 140 &&
                        typePicker.Bounds.Width >= 170 && nameBox.IsFocused && nameBox.SelectedText == "report.v2",
                        $"Save fields lost space or selection at {locale}/{width}.");
                    Check(folderTree.IsVisible == (width >= 530) &&
                        (width != 960 || table.Columns.All(column => column.IsVisible)),
                        $"Save picker did not restore navigation and columns at {locale}/{width}.");
                }
            }
            reads = pickerFiles.DirectoryReads;
            PickerKey(Key.F5, PhysicalKey.F5, RawInputModifiers.None);
            PickerKey(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            Check(nameBox.IsFocused && save.AddressbarPath == "/a" && pickerFiles.DirectoryReads == reads &&
                !saveDialog.IsCompleted, "Editing the save name must not navigate, refresh or submit.");
            var saveAddress = saveView.FindControl<TextBox>("PickerAddress")!;
            var go = saveView.FindControl<Button>("PickerGo")!;
            saveAddress.Focus();
            var addressWidth = saveAddress.Bounds.Width;
            saveAddress.Text = "/missing-folder";
            Pump();
            Check(addressWidth > 0 && saveAddress.Bounds.Width == addressWidth && go.Bounds.Width == 32
                && go.Content is Avalonia.Controls.Shapes.Path { Data: not null }
                && !string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetName(go)),
                "Switching from refresh to go preserves the address input width.");
            Check(go.IsEffectivelyVisible && !confirm.IsEffectivelyEnabled && !save.CanConfirmPicker,
                "An uncommitted address cannot save to the previous directory.");
            nameBox.Focus();
            PickerKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
            Check(saveAddress.IsFocused && saveAddress.SelectedText == "/missing-folder" &&
                save.PickerEntryName == "report.v2.txt" && save.AddressbarPath == "/a" &&
                pickerFiles.DirectoryReads == reads && !saveDialog.IsCompleted,
                "Enter on a name with a pending address selects that address without navigating or saving.");
            fake.FailPath = "/missing-folder";
            PickerKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
            fake.FailPath = null;
            Check(status.Text == LocalizedText.Get("explorer.status.load_failed")
                && status.TextLayout.TextLines.Count == 2 && status.TextLayout.TextLines.All(line => !line.HasCollapsed)
                && status.Text == ToolTip.GetTip(status)?.ToString() && table.Bounds.Height > 34,
                "The narrow picker shows the complete Japanese retry message and keeps the file list usable.");
            var retryMessage = status.Text;
            save.SearchText = "note";
            Pump();
            Check(status.Text == retryMessage, "Filtering the old folder cannot hide a failed navigation.");
            save.SearchText = "";
            Check(!confirm.IsEffectivelyEnabled && save.AddressbarPath == "/a" && !saveDialog.IsCompleted,
                "A failed address cannot save to the previous directory.");
            PickerKey(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
            Check(!go.IsVisible && confirm.IsEffectivelyEnabled && saveAddress.Text == "/a",
                "Escape restores the loaded folder and enables saving.");
            saveAddress.Text = "/b";
            Pump();
            go.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
            Check(save.AddressbarPath == "/b" && !go.IsVisible && confirm.IsEffectivelyEnabled && !saveDialog.IsCompleted,
                "Go commits the edited folder without submitting the save dialog.");
            nameBox.Focus();
            var problem = saveView.FindControl<TextBlock>("SaveNameProblem")!;
            nameBox.Text = "bad/name";
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = language;
                foreach (var width in new[] { 960, 320 })
                {
                    Resize(saveWindow, width);
                    Pump(); host.UpdateLayout();
                    Check(problem.IsEffectivelyVisible && problem.Text == LocalizedText.Get("explorer.status.file_name_invalid") &&
                        !Overlap(problem, typePicker, saveView) && !Overlap(problem, nameBox, saveView) &&
                        !Overlap(problem, confirm, saveView) && nameBox.IsFocused && nameBox.Text == "bad/name" &&
                        problem.TextLayout.TextLines.All(line => !line.HasCollapsed) &&
                        confirm.TranslatePoint(new Point(0, confirm.Bounds.Height), saveView)!.Value.Y <= saveView.Bounds.Height + 1,
                        $"Save validation fits at {language}/{width} without losing the draft or focus.");
                }
            }
            PickerKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
            Check(!saveDialog.IsCompleted && !confirm.IsEffectivelyEnabled, "Invalid file names cannot be submitted.");
            nameBox.Text = "new.txt";
            Pump();
            Check(!problem.IsVisible && confirm.IsEffectivelyEnabled, "Correcting the name removes its validation message.");
            save.IsBusy = true;
            PickerKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
            Check(!saveDialog.IsCompleted && !confirm.IsEffectivelyEnabled, "Pending navigation blocks saving to the previous folder.");
            save.IsBusy = false;
            PickerKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
            Check(saveDialog.IsCompletedSuccessfully && saveDialog.Result is ["/b/new.txt"],
                "Enter returns a valid name in the loaded folder to the caller.");
            Console.WriteLine("PASS: Fused editor/explorer across 2 styles, 2 themes, 3 languages, 3 widths; independent tab history, failed/pending reads, close bindings, dirty guards and picker isolation.");
        }
        finally { host.Close(); settings.Apply(original); Pump(); }
    }

    private static void CheckExplorerMenu(Window host, ExplorerMainView view, ExplorerViewModel explorer)
    {
        Pump();
        host.UpdateLayout();
        var grid = view.FindControl<DataGrid>("EntriesGrid")!;
        var directory = grid.GetVisualDescendants().OfType<DataGridRow>()
            .Single(row => row.DataContext is FileSystemEntryDto { Type: FileSystemEntryType.Directory });
        var folderPoint = directory.TranslatePoint(new Point(24, directory.Bounds.Height / 2), host)!.Value;
        var originalPath = explorer.AddressbarPath;
        var doubleTaps = 0;
        void CountTaps(object? sender, TappedEventArgs args) => doubleTaps++;
        grid.DoubleTapped += CountTaps;
        try
        {
            host.MouseDown(folderPoint, MouseButton.Left);
            host.MouseUp(folderPoint, MouseButton.Left);
            host.MouseDown(folderPoint, MouseButton.Left, RawInputModifiers.Control);
            host.MouseUp(folderPoint, MouseButton.Left, RawInputModifiers.Control);
            Pump();
            Check(doubleTaps == 1 && explorer.AddressbarPath == originalPath && !explorer.IsBusy,
                $"Ctrl-clicking a folder again adjusts selection without navigation (taps={doubleTaps}, path={explorer.AddressbarPath}).");
        }
        finally { grid.DoubleTapped -= CountTaps; }
        var menu = grid.ContextMenu!;
        var openWith = menu.Items.OfType<MenuItem>().Single(item => item.Name == "EntryOpenWithItem");
        var terminal = menu.Items.OfType<MenuItem>().Single(item => item.Name == "EntryOpenTerminalItem");
        var layouts = new List<(bool OpenWith, bool Terminal)>();
        void OnOpening(object? sender, System.ComponentModel.CancelEventArgs args)
            => layouts.Add((openWith.IsVisible, terminal.IsVisible));
        menu.Opening += OnOpening;
        try
        {
            foreach (var type in new[] { FileSystemEntryType.Directory, FileSystemEntryType.File })
            {
                var row = grid.GetVisualDescendants().OfType<DataGridRow>()
                    .Single(control => control.DataContext is FileSystemEntryDto entry && entry.Type == type);
                var point = row.TranslatePoint(new Point(24, row.Bounds.Height / 2), host)!.Value;
                host.MouseDown(point, MouseButton.Right);
                host.MouseUp(point, MouseButton.Right);
                Pump();
                Check(menu.IsOpen, $"Right-clicking an Explorer {type} opens the entry menu.");
                menu.Close();
                Pump();
            }
            Check(layouts.SequenceEqual(new[] { (false, true), (true, false) }),
                "The entry menu hides irrelevant items before popup layout on the first and subsequent right-clicks.");
            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                host.KeyPress(key, modifiers, physical, null);
                host.KeyRelease(key, modifiers, physical, null);
                Pump();
            }
            var background = view.FindControl<Grid>("EntriesScrollViewer")!.ContextMenu!;
            grid.Focus();
            grid.SelectedItems.Clear();
            Pump();
            Press(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
            Check(background.IsOpen && !menu.IsOpen, "An empty selection opens folder commands after a file menu.");
            Press(Key.Escape, PhysicalKey.Escape);
            grid.SelectedItem = directory.DataContext;
            Pump();
            Press(Key.Apps, PhysicalKey.ContextMenu);
            Check(menu.IsOpen && !background.IsOpen && terminal.IsVisible && !openWith.IsVisible &&
                menu.Items.OfType<MenuItem>().Any(item => item.IsFocused),
                "The menu key resolves the selected directory after a background menu and focuses a command.");
            Press(Key.Escape, PhysicalKey.Escape);
            Check(!menu.IsOpen && grid.IsKeyboardFocusWithin && grid.SelectedItem == directory.DataContext,
                "Escape restores the list without losing the directory selection.");
        }
        finally { menu.Opening -= OnOpening; }
    }

    private static T Part<T>(Control view, string name) where T : Control => view.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    private static bool Overlap(Control a, Control b, Control root)
    {
        var first = new Rect(a.TranslatePoint(default, root)!.Value, a.Bounds.Size);
        var second = new Rect(b.TranslatePoint(default, root)!.Value, b.Bounds.Size);
        var intersection = first.Intersect(second);
        return intersection.Width > 1 && intersection.Height > 1;
    }
    private static void Resize(ManagedWindow window, double width)
    {
        window.Info.Bounds = new CoreRect(10, 10, width, 640);
        window.View.Width = width;
    }
    private static void Pump() => Dispatcher.UIThread.RunJobs();
    internal static void CheckOverflowFocus(Window host, Control view, Action<int> resize)
    {
        resize(960);
        var refreshAction = view.FindControl<Button>("RefreshButton")!;
        var overflowAction = view.FindControl<Button>("MoreActionsButton")!;
        // Keep the pointer from the previous click test outside the popup during keyboard navigation.
        host.MouseMove(new Point(host.Bounds.Width - 2, host.Bounds.Height - 2)); Pump();
        Check(refreshAction.Focus(), "Could not focus refresh before resizing.");
        resize(320);
        Check(overflowAction.IsFocused, "Hidden refresh lost keyboard focus.");
        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Pump();
        Check(overflowAction.Flyout!.IsOpen && view.FindControl<MenuItem>("OverflowRefresh")!.IsFocused,
            $"Opening overflow should resume at refresh, got {(host.FocusManager?.GetFocusedElement() as Control)?.Name}.");
        resize(960);
        Check(!overflowAction.Flyout.IsOpen && overflowAction.IsFocused,
            "Expanding toolbar left focus inside a stale menu.");
    }

    internal static void CheckOverflow(Control view, bool ssh)
    {
        var more = view.FindControl<Button>("MoreActionsButton")!;
        var menu = (MenuFlyout)more.Flyout!;
        var suffix = ssh ? "Button" : "Action";
        string[] sources = ["NewFolderLabel", "Cut" + suffix, "Copy" + suffix, "Paste" + suffix,
            "Rename" + suffix, "Delete" + suffix, "Rename" + suffix,
            ssh ? "UpButton" : "GoUpButton", "RefreshButton", ssh ? "UpButton" : "GoUpButton"];
        for (var i = 0; i < sources.Length; i++)
            Check(((Control)menu.Items[i]!).IsVisible != view.FindControl<Control>(sources[i])!.IsVisible,
                $"Overflow item {i} duplicates or loses {sources[i]}.");
    }

    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}

public class HeaderFiles : DispatchProxy
{
    public IReadOnlyList<SpecialLocationDto> Locations { get; set; } = [];
    public TaskCompletionSource<IReadOnlyList<DriveDto>>? PendingDrives { get; set; }
    public CancellationToken DirectoryToken { get; private set; }
    public CancellationToken DriveToken { get; private set; }
    public int DirectoryReads { get; private set; }
    public string? FailPath { get; set; }
    public TaskCompletionSource<DirectoryDto>? Pending { get; set; }
    public TaskCompletionSource<FileSystemEntryDto?>? PendingInfo { get; set; }
    public CancellationToken InfoToken { get; private set; }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == nameof(IExplorerClient.GetDirectoryAsync))
        {
            DirectoryReads++;
            DirectoryToken = (CancellationToken)args![1]!;
            var path = (string)args![0]!;
            if (path == "/many-folders")
                return Task.FromResult(Directory(path) with
                {
                    Directories = Enumerable.Range(100, 120).Select(i => new FileSystemEntryDto(
                        $"{path}/item-{i}", $"item-{i}", null, FileSystemEntryType.Directory,
                        null, null, null, false, false, null)).ToArray()
                });
            if (path == "/empty" && Pending is null)
                return Task.FromResult(new DirectoryDto(path, path, FileSystemEntryType.Directory, [], [], null, null));
            return path == FailPath ? Task.FromException<DirectoryDto>(new IOException("Test read failure")) : Pending?.Task ?? Task.FromResult(Directory(path));
        }
        if (method.Name == nameof(IExplorerClient.GetInfoAsync) && PendingInfo is not null)
        {
            InfoToken = (CancellationToken)args![1]!;
            return PendingInfo.Task;
        }
        if (method.Name == nameof(IExplorerClient.GetSpecialLocationsAsync))
            return Task.FromResult(Locations);
        if (method.Name == nameof(IExplorerClient.GetDrivesAsync))
        {
            DriveToken = (CancellationToken)args![0]!;
            return PendingDrives?.Task ?? Task.FromResult<IReadOnlyList<DriveDto>>([]);
        }
        throw new NotSupportedException(method.Name);
    }
    public static DirectoryDto Directory(string path) => new(path, path, FileSystemEntryType.Directory,
        [new(path + "/folder", "folder", null, FileSystemEntryType.Directory, null, null, null, false, false, null)],
        [new(path + "/note.txt", "note.txt", ".txt", 100, null, null, null, false, false, "text/plain"),
         .. Enumerable.Range(0, path == "/long-picker" ? 80 : 0).Select(i =>
            new FileEntryDto($"{path}/report-{i}.txt", $"report-{i}.txt", ".txt", 100, null, null, null, false, false, "text/plain"))], null, null);
}
