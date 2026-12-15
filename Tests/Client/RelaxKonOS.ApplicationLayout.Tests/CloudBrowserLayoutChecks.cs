using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.App.Explorer;
using RelaxKonOS.AppSDK;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Apps.Explorer.Views;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Protocol.Workspace;

/// <summary>
/// The cloud workspace composes itself from code and binds through reflection, so its layout is
/// stated by loading the real view with a real account, folder and object in it.
/// </summary>
internal static class CloudBrowserLayoutChecks
{
    public static void Run(Window host, ShellSettings settings, string output, AppearanceService appearance)
    {
        host.Width = 980; host.Height = 640;
        var localization = RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>();
        var view = new CloudBrowserView(localization, LocalizedText.Get, CloudProtocolText.Name, FileTransferMetrics.FormatBytes);
        host.Content = view;

        // The fixture states what the server would have answered: one writable Baidu account, one
        // read-only S3 account, and one folder holding two folders and two objects.
        var accounts = new[]
        {
            new CloudAccountRow(new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Personal", "baidu-netdisk", true), CloudProtocolText.Name, LocalizedText.Get),
            new CloudAccountRow(new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "Team archive", "s3", false), CloudProtocolText.Name, LocalizedText.Get),
        };
        Set(view, "_available", true);
        Set(view, "_accounts", (IReadOnlyList<CloudAccountRow>)accounts);
        var list = view.FindControl<ListBox>("Accounts")!;
        list.ItemsSource = accounts;
        // Selecting a row runs the view's own load path, which clears the listing first.
        list.SelectedItem = accounts[0];
        Pump(host);
        var entries = (ObservableCollection<CloudEntryRow>)Get(view, "_entries")!;
        var folders = (List<CloudEntryDto>)Get(view, "_folders")!;
        // Switching accounts clears the listing, so the fixture states it again whenever the
        // selection moves; the entries themselves are the account's answer, not the view's cache.
        void Fill()
        {
            Set(view, "_hasDirectory", true);
            entries.Clear();
            entries.Add(new(new("ref-photos", "Photos", true, null, null), LocalizedText.Get, FileTransferMetrics.FormatBytes));
            entries.Add(new(new("ref-2026", "2026", true, null, null), LocalizedText.Get, FileTransferMetrics.FormatBytes));
            entries.Add(new(new("ref-report", "annual-report.pdf", false, 2_411_724, DateTimeOffset.UtcNow.AddDays(-2)), LocalizedText.Get, FileTransferMetrics.FormatBytes));
            entries.Add(new(new("ref-design", "design.fig", false, 88_000_000, DateTimeOffset.UtcNow.AddHours(-5)), LocalizedText.Get, FileTransferMetrics.FormatBytes));
            folders.Clear();
            folders.Add(new("ref-2026", "2026", true, null, null));
            Invoke(view, "PresentPath");
            Invoke(view, "UpdateButtons");
        }
        Set(view, "_hasDirectory", true);
        Set(view, "_cursor", "more");
        Invoke(view, "PresentPath");
        Invoke(view, "UpdateButtons");
        Pump(host);
        var pageEmpty = view.FindControl<TextBlock>("PageEmpty")!;
        var folderEmpty = view.FindControl<TextBlock>("FolderEmpty")!;
        Check(pageEmpty.IsEffectivelyVisible && !folderEmpty.IsVisible &&
            view.FindControl<Button>("MoreButton") is { IsEffectivelyVisible: true, IsEnabled: true } &&
            view.FindControl<TextBlock>("EntryCount")!.Text?.Contains("0+") == true,
            "An empty page retains the next cursor without claiming the folder is empty.");
        Set(view, "_cursor", null);
        Invoke(view, "PresentPath");
        Invoke(view, "UpdateButtons");
        Pump(host);
        Check(!pageEmpty.IsVisible && folderEmpty.IsEffectivelyVisible, "Only a complete empty listing shows the empty folder.");
        Fill();
        Pump(host);

        Check(view.Bounds.Width > 300 && view.Bounds.Height > 200, "Cloud workspace loads and measures");
        // Effective visibility, not the local flag: a hidden panel keeps its children's own IsVisible.
        var visible = view.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).ToArray();
        Check(!visible.Any(text => text.Text?.Contains("[missing:") == true), "Cloud workspace resolves every string");
        var emptyTitle = LocalizedText.Get("explorer.cloud.empty_title");
        Check(!visible.Any(text => text.Text == emptyTitle), "A connected workspace never shows the empty state");
        var accountName = accounts[0].Name;
        Check(visible.Any(text => text.Text == accountName), "The account rail names the connected account");
        Check(visible.Any(text => text.Text == accounts[0].KindText), "The account rail names the provider");
        Check(visible.Any(text => text.Text == accounts[0].AccessText), "The account rail states write access");
        Check(visible.Any(text => text.Text == FileTransferMetrics.FormatBytes(2_411_724)),
            "An object states its formatted size");
        var count = view.FindControl<TextBlock>("EntryCount")!;
        Check(count.Text == LocalizedText.Format("explorer.cloud.item_count", 4), "The path band counts the loaded entries");

        // The read-only account must not offer the actions that would fail on it.
        list.SelectedItem = accounts[1];
        Pump(host);
        Check(view.FindControl<Button>("UploadButton")!.IsVisible == false,
            "A read-only account hides the upload action");
        Check(view.FindControl<Button>("CreateFolderButton")!.IsVisible == false,
            "A read-only account hides the new-folder action");
        Check(!view.FindControl<Button>("UploadFolderButton")!.IsVisible
            && !view.FindControl<Button>("CutButton")!.IsVisible
            && !view.FindControl<Button>("DeleteButton")!.IsVisible,
            "A read-only account hides directory upload and mutation actions");
        list.SelectedItem = accounts[0];
        Pump(host);
        Check(view.FindControl<Button>("UploadButton")!.IsVisible == false,
            "Upload stays hidden until the host picker and file task center are available");
        Fill();
        using var http = new HttpClient();
        var source = new ExplorerCloudSource(new ExplorerClient(http, null!, null!), new ExpiredCloudScope());
        AssertScopeRejected(() => source.CloudConnectionsAsync(default));
        AssertScopeRejected(() => source.RevokeCloudConnectionAsync(Guid.NewGuid(), default));
        Set(view, "_client", source);
        var createFolder = view.FindControl<Button>("CreateFolderButton")!;
        var editor = (Flyout)createFolder.Flyout!;
        editor.ShowAt(createFolder);
        Pump(host);
        var nameField = view.FindControl<TextBox>("FolderName")!;
        var create = view.FindControl<Button>("SubmitFolder")!;
        var problem = view.FindControl<TextBlock>("FolderProblem")!;
        Check(editor.IsOpen && nameField.IsFocused && !create.IsEnabled, "New cloud folder starts with an empty focused field");
        foreach (var invalid in new[] { "  ", ".", "..", "a/b", "a\\b", new string('a', 4097) })
        {
            nameField.Text = invalid;
            Pump(host);
            Check(!create.IsEnabled && problem.IsVisible, "Cloud folder names cannot be paths, blank or oversized");
        }
        nameField.Text = "Reports 2026";
        Pump(host);
        Check(create.IsEnabled && !problem.IsVisible, "A corrected folder name clears validation feedback");
        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Pump(host);
        Check(editor.IsOpen && problem.IsVisible && nameField.IsFocused && nameField.Text == "Reports 2026" &&
            create.IsEnabled, "A rejected create keeps the cloud name ready for correction");
        host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Pump(host);
        Check(!editor.IsOpen && string.IsNullOrEmpty(nameField.Text), "Escape discards the cloud folder draft");
        editor.ShowAt(createFolder);
        Pump(host);
        Check(!problem.IsVisible && !create.IsEnabled && nameField.IsFocused, "Reopening starts with a clean folder editor");
        editor.Hide();
        Pump(host);
        var prompts = new List<string>();
        var approval = new TaskCompletionSource<bool>();
        view.RequestConfirmAsync = (_, message, _) => { prompts.Add(message); return approval.Task; };
        ExplorerCloudFilePickRequest? picked = null;
        StartFileOperationRequest? submitted = null;
        view.PickHostFiles = options =>
        {
            picked = options;
            return Task.FromResult<string[]?>(options.Mode switch
            {
                ServerFilePickerMode.SaveFile => ["/server/downloads/annual-report.pdf"],
                ServerFilePickerMode.SelectFolder => ["/server/docs"],
                _ => ["/server/docs/a.txt", "/server/docs/b.txt"],
            });
        };
        view.SubmitTransfer = (request, _, _) =>
        {
            submitted = request;
            return Task.CompletedTask;
        };
        Invoke(view, "UpdateButtons");
        Check(Equals(view.FindControl<Button>("UploadButton")!.Content, LocalizedText.Get("common.upload"))
            && Equals(view.FindControl<Button>("DownloadButton")!.Content, LocalizedText.Get("common.download")),
            "Cloud transfer buttons use concise labels");
        view.FindControl<Button>("UploadButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(picked is { Mode: ServerFilePickerMode.OpenFile, AllowMultiple: true }
            && submitted is { Kind: FileOperationKind.CloudUpload, Cloud: { Reference: "ref-2026" } }
            && submitted.Cloud.ConnectionId == accounts[0].Id
            && submitted.Items.Select(item => item.SourcePath).SequenceEqual(["/server/docs/a.txt", "/server/docs/b.txt"]),
            "Cloud upload submits host-picker paths and the current cloud directory");
        view.FindControl<DataGrid>("CloudEntries")!.SelectedItem = entries[2];
        view.FindControl<Button>("DownloadButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(picked is { Mode: ServerFilePickerMode.SaveFile, SuggestedFileName: "annual-report.pdf" }
            && submitted is { Kind: FileOperationKind.CloudDownload, Cloud: { Reference: "ref-report" } }
            && submitted.Cloud.ConnectionId == accounts[0].Id
            && submitted.Items.Single().DestinationPath == "/server/downloads/annual-report.pdf",
            "Cloud download submits a cloud object reference and the selected host destination");
        var grid = view.FindControl<DataGrid>("CloudEntries")!;
        var filter = view.FindControl<TextBox>("EntryFilter")!;
        grid.Focus();
        host.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        host.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        Pump(host);
        Check(filter.IsFocused, "Ctrl+F enters the loaded cloud item filter.");
        filter.Text = "ＰＤＦ annual";
        Pump(host);
        Check(count.Text == "1 / 4" && grid.ItemsSource.Cast<CloudEntryRow>().Single() == entries[2] &&
            grid.SelectedItem == entries[2], "Cloud filtering preserves a matching download target across width folding.");
        filter.Text = "missing";
        Pump(host);
        Check(view.FindControl<TextBlock>("FilterEmpty")!.IsVisible && !view.FindControl<TextBlock>("FolderEmpty")!.IsVisible &&
            grid.SelectedItem is null && !view.FindControl<Button>("DownloadButton")!.IsEnabled,
            "No loaded matches hides the old download target without claiming the folder is empty.");
        filter.CaretIndex = 2;
        host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Check(filter.IsFocused && filter.CaretIndex == 2, "An unmatched arrow key preserves the correction point.");
        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Check(filter.IsFocused && filter.SelectedText == "missing" && grid.SelectedItem is null,
            "Enter selects the unmatched cloud query without opening a stale selection.");
        Set(view, "_cursor", "next");
        Invoke(view, "PresentPath");
        Invoke(view, "UpdateButtons");
        Check(view.FindControl<Button>("LoadFilteredPage")!.IsEffectivelyVisible && count.Text == "0 / 4+",
            "An unmatched query keeps paging available beside the partial count.");
        var pages = new PageSource();
        Set(view, "_client", pages);
        var load = view.FindControl<Button>("LoadFilteredPage")!;
        var notice = view.FindControl<TextBlock>("Status")!;
        void RequestPage()
        {
            load.Focus(NavigationMethod.Tab);
            load.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(host);
            Check(!load.IsEnabled && filter.IsFocused, "Paging keeps keyboard focus on the editable filter.");
        }
        RequestPage();
        var cancelledByKey = pages.Pending;
        host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Pump(host);
        Check(load.IsEnabled && filter.IsFocused && filter.Text == "missing" && count.Text == "0 / 4+" &&
            !notice.IsVisible, "Holding Escape cancels only the pending page and preserves the filter.");
        cancelledByKey.SetResult(new([new("ref-cancelled", "missing-cancelled.txt", false, 1, null)], null));
        Pump(host);
        Check(entries.Count == 4 && load.IsEnabled, "A page cancelled by keyboard cannot replace the listing.");
        RequestPage();
        var latePage = pages.Pending;
        var cancelRead = view.FindControl<Button>("StopLoadingButton")!;
        Check(cancelRead.Focus(NavigationMethod.Tab), "The pending page exposes a keyboard cancel action.");
        cancelRead.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump(host);
        Check(load.IsEnabled && filter.IsFocused && filter.Text == "missing" && !notice.IsVisible, "Cancelling a page leaves the filter ready.");
        RequestPage();
        latePage.SetResult(new([new("ref-stale", "missing-stale.txt", false, 1, null)], null));
        Pump(host);
        Check(entries.Count == 4 && !load.IsEnabled && count.Text == "0 / 4+" &&
            notice.Text == LocalizedText.Get("explorer.cloud.loading"), "A cancelled cloud page cannot overwrite the next request.");
        pages.Pending.SetException(new IOException());
        Pump(host);
        Check(load.IsEnabled && Equals(load.Content, LocalizedText.Get("explorer.operations.retry")) &&
            notice.Text == LocalizedText.Get("explorer.cloud.page_failed") && filter.Text == "missing" &&
            count.Text == "0 / 4+" && entries.Count == 4, "Page failure keeps loaded entries and offers a direct retry.");
        RequestPage();
        filter.Text = "later";
        pages.Pending.SetResult(new([new("ref-later", "later.txt", false, 100, null)], null));
        Pump(host);
        Check(pages.Requests.Count == 4 && pages.Requests.All(request => request == (accounts[0].Id, "ref-2026", "next")) &&
            count.Text == "1 / 5" && grid.ItemsSource.Cast<CloudEntryRow>().Single() == entries[4] &&
            !load.IsVisible && filter.IsFocused && !notice.IsVisible,
            "Retry reads the same cloud page once and applies the latest filter without stealing focus.");
        Set(view, "_client", source);
        entries.RemoveAt(4);
        filter.Text = "design";
        Pump(host);
        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Pump(host);
        Check(grid.IsKeyboardFocusWithin && grid.SelectedItem == entries[3], "Enter selects a cloud match without opening it.");
        host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Pump(host);
        Check(!filter.IsEffectivelyVisible && grid.SelectedItem == entries[3] && grid.ItemsSource.Cast<object>().Count() == 4,
            "Escape restores all loaded entries and keeps the selected cloud match.");
        view.FindControl<Button>("UploadFolderButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(picked is { Mode: ServerFilePickerMode.SelectFolder }
            && submitted is { Kind: FileOperationKind.CloudUpload, Cloud: { Reference: "ref-2026", Directory: true } }
            && submitted.Items.Single().SourcePath == "/server/docs",
            "Cloud directory upload submits the selected host directory as a directory task");
        grid.SelectedItem = entries[0];
        view.FindControl<Button>("DownloadButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(picked is { Mode: ServerFilePickerMode.SelectFolder }
            && submitted is { Kind: FileOperationKind.CloudDownload, Cloud: { Directory: true } }
            && submitted.Cloud.Reference == entries[0].Reference
            && submitted.Items.Single().DestinationPath == "/server/docs",
            "Cloud directory download submits the selected cloud folder and host parent");
        grid.SelectedItem = entries[3];
        Pump(host);
        var reportRow = grid.GetVisualDescendants().OfType<DataGridRow>()
            .Single(row => ReferenceEquals(row.DataContext, entries[2]));
        reportRow.RaiseEvent(new Avalonia.Input.ContextRequestedEventArgs
        {
            RoutedEvent = Avalonia.Input.InputElement.ContextRequestedEvent,
        });
        var menu = grid.ContextMenu!;
        submitted = null;
        Check(menu.IsOpen && ReferenceEquals(grid.SelectedItem, entries[2])
            && Equals(((MenuItem)menu.Items[0]!).Header, LocalizedText.Get("common.download")),
            "Cloud row context menu selects the requested file and offers download");
        ((MenuItem)menu.Items[0]!).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Check(submitted?.Cloud?.Reference == "ref-report", "Cloud context download uses the requested row");
        menu.Close();
        Pump(host);
        var delete = view.FindControl<Button>("DeleteButton")!;
        var remove = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, LocalizedText.Get("common.delete")));
        remove.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        delete.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(prompts.Count == 1 && prompts[0].Contains(accountName) && prompts[0].Contains(entries[2].Name) &&
            !delete.IsEnabled, "Cloud deletion opens a single confirmation for the selected file and account");
        approval.SetResult(false);
        Pump(host);
        Check(delete.IsEnabled && entries.Count == 4, "Cancelling a cloud deletion retains the entries");
        approval = new TaskCompletionSource<bool>();
        grid.SelectedItem = entries[0];
        delete.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(prompts.Count == 2 && prompts[1] == string.Format(LocalizedText.Get("explorer.cloud.confirm_delete_tree"),
            entries[0].Name, accountName), "Deleting a cloud folder warns about its contents");
        grid.SelectedItem = entries[2];
        approval.SetResult(true);
        Pump(host);
        Check(entries.Count == 4 && string.IsNullOrEmpty(view.FindControl<TextBlock>("Status")!.Text),
            "A changed selection invalidates cloud deletion approval");
        var cache = Get(view, "_directoryCache")!;
        void Seed(string folder, CloudDirectoryDto page) =>
            cache.GetType().GetMethod("Put")!.Invoke(cache, [accounts[0].Id, folder, page]);
        // A different folder with the same display name now occupies the old row index.
        var parent = entries.Select(row => row.Entry).ToArray();
        parent[1] = parent[1] with { Name = parent[0].Name };
        (parent[0], parent[1]) = (parent[1], parent[0]);
        Seed("ref-2026", new(parent[..1], "second"));
        cache.GetType().GetMethod("Append")!.Invoke(cache,
            [accounts[0].Id, "ref-2026", "second", new CloudDirectoryDto(parent[1..], "third")]);
        Seed("ref-photos", new([new("ref-child", "child.txt", false, 8, null)], null));
        var trail = view.FindControl<ScrollViewer>("CrumbScroll")!;
        var longFolder = new string('W', 150);
        folders.Add(new("ref-photos", longFolder, true, null, null));
        folders.Add(new("ref-nested", "2026", true, null, null));
        Invoke(view, "PresentPath");
        Pump(host);
        var crumbs = trail.GetVisualDescendants().OfType<Button>().ToArray();
        var endOffset = trail.Offset.X;
        Check(endOffset > 0 && crumbs[^1].TranslatePoint(default, trail)!.Value.X + crumbs[^1].Bounds.Width <= trail.Viewport.Width + 1,
            "A long cloud path opens at the current folder");
        host.MouseWheel(trail.TranslatePoint(new Point(32, 12), host)!.Value, new Vector(0, 1), RawInputModifiers.None);
        Pump(host);
        Check(trail.Offset.X < endOffset, "The wheel reveals cloud ancestors");
        void TrailKey(Key key, PhysicalKey physical)
        {
            host.KeyPress(key, RawInputModifiers.None, physical, null);
            host.KeyRelease(key, RawInputModifiers.None, physical, null);
            Pump(host);
        }
        crumbs[^1].Focus(NavigationMethod.Tab);
        TrailKey(Key.Home, PhysicalKey.Home);
        Check(crumbs[0].IsFocused && trail.Offset.X <= 1, "Home reveals the cloud account");
        TrailKey(Key.End, PhysicalKey.End);
        TrailKey(Key.Left, PhysicalKey.ArrowLeft);
        Check(crumbs[^2].IsFocused && crumbs[^2].Bounds.Width <= trail.Viewport.Width + 1 &&
            ToolTip.GetIsOpen(crumbs[^2]) && Equals(ToolTip.GetTip(crumbs[^2]), $"{accountName} › 2026 › {longFolder}"),
            "Keyboard focus on a clipped cloud folder reveals its path from the account");
        Check(Avalonia.Automation.AutomationProperties.GetHelpText(crumbs[1]) == $"{accountName} › 2026" &&
            Avalonia.Automation.AutomationProperties.GetHelpText(crumbs[^1]) == $"{accountName} › 2026 › {longFolder} › 2026",
            "Repeated cloud folder names have distinct accessible paths");
        TrailKey(Key.Left, PhysicalKey.ArrowLeft);
        var offsetBeforeRefresh = trail.Offset;
        Invoke(view, "PresentPath");
        Pump(host);
        Check(crumbs[1].IsFocused && trail.Offset == offsetBeforeRefresh && folders.Count == 3,
            "Refreshing an unchanged cloud path keeps keyboard focus and position");
        TrailKey(Key.Enter, PhysicalKey.Enter);
        Check(folders.Count == 1 && folders[0].Reference == "ref-2026", "Enter opens the chosen cloud ancestor");
        Check(grid.IsKeyboardFocusWithin && grid.SelectedItem is CloudEntryRow { Reference: "ref-photos" },
            "Jumping across levels returns keyboard focus to the exact second-page folder despite its changed name");
        TrailKey(Key.Enter, PhysicalKey.Enter);
        Check(folders.Count == 2 && entries.Single().Reference == "ref-child",
            "Enter immediately reopens the restored cloud folder");
        foreach (var (key, physical, modifiers) in new[]
        {
            (Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt),
            (Key.Back, PhysicalKey.Backspace, RawInputModifiers.None)
        })
        {
            var currentCrumb = trail.GetVisualDescendants().OfType<Button>().Last();
            Check(currentCrumb.Focus(NavigationMethod.Tab), "Cloud path accepts keyboard navigation");
            host.KeyPress(key, modifiers, physical, null);
            host.KeyRelease(key, modifiers, physical, null);
            Pump(host);
            Check(folders.Count == 1 && grid.IsKeyboardFocusWithin &&
                grid.SelectedItem is CloudEntryRow { Reference: "ref-photos" },
                $"{key} from the path returns to the exact folder in the table");
            TrailKey(Key.Enter, PhysicalKey.Enter);
            Check(folders.Count == 2, "The returned folder can immediately reopen");
        }
        var upButton = view.FindControl<Button>("UpButton")!;
        upButton.Focus(NavigationMethod.Tab);
        TrailKey(Key.Enter, PhysicalKey.Enter);
        Check(grid.IsKeyboardFocusWithin && grid.SelectedItem is CloudEntryRow { Reference: "ref-photos" },
            "The Up button returns focus to the restored cloud folder");
        view.FindControl<Button>("FindEntries")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        filter.Text = "ＰＨＯ tos";
        Pump(host);
        Check(grid.SelectedItem is CloudEntryRow { Reference: "ref-photos" } && count.Text == "2 / 4+",
            "Two cloud folders match the original query and the selected reference survives.");
        var selectedFolder = grid.SelectedItem;
        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Pump(host);
        Check(grid.IsKeyboardFocusWithin && grid.SelectedIndex == 0 && folders.Count == 1 && filter.Text == "ＰＨＯ tos",
            "Holding Enter from the filter focuses the first matching folder without opening it.");
        grid.SelectedItem = selectedFolder;
        TrailKey(Key.Enter, PhysicalKey.Enter);
        Check(!filter.IsEffectivelyVisible && string.IsNullOrEmpty(filter.Text) && entries.Single().Reference == "ref-child",
            "A child folder starts unfiltered.");
        view.FindControl<Button>("FindEntries")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        filter.Text = "child";
        Pump(host);
        upButton.Focus(NavigationMethod.Tab);
        TrailKey(Key.Enter, PhysicalKey.Enter);
        Check(filter.IsEffectivelyVisible && filter.Text == "ＰＨＯ tos" && count.Text == "2 / 4+" &&
            grid.IsKeyboardFocusWithin && grid.SelectedIndex == 1 && grid.SelectedItem is CloudEntryRow { Reference: "ref-photos" },
            "Up restores the parent query, partial count and exact same-name folder without retaining the child query.");
        TrailKey(Key.Escape, PhysicalKey.Escape);
        Check(!filter.IsEffectivelyVisible && grid.SelectedItem is CloudEntryRow { Reference: "ref-photos" },
            "Escape clears the restored filter and retains its folder.");
        Seed("ref-photos", new([new("ref-nested", "Nested", true, null, null)], null));
        Seed("ref-nested", new([], null));
        view.FindControl<Button>("FindEntries")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        filter.Text = "Photos";
        grid.Focus();
        TrailKey(Key.Enter, PhysicalKey.Enter);
        Check(!filter.IsEffectivelyVisible && entries.Single().Reference == "ref-nested",
            "Reopening a child does not revive its abandoned query.");
        grid.SelectedItem = entries[0];
        TrailKey(Key.Enter, PhysicalKey.Enter);
        Check(folders.Count == 3, "A nested folder opens from the unfiltered child.");
        var ancestor = trail.GetVisualDescendants().OfType<Button>().ElementAt(1);
        ancestor.Focus(NavigationMethod.Tab);
        TrailKey(Key.Enter, PhysicalKey.Enter);
        Check(folders.Count == 1 && filter.Text == "Photos" && grid.IsKeyboardFocusWithin &&
            grid.SelectedItem is CloudEntryRow { Reference: "ref-photos" }, "A breadcrumb jump restores only the destination filter.");
        TrailKey(Key.Escape, PhysicalKey.Escape);
        Seed("ref-photos", new([new("ref-child", "child.txt", false, 8, null)], null));
        TrailKey(Key.Enter, PhysicalKey.Enter);
        var refreshButton = view.FindControl<Button>("RefreshButton")!;
        refreshButton.Focus(NavigationMethod.Tab);
        upButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump(host);
        Check(folders.Count == 1 && refreshButton.IsFocused, "Parent navigation preserves focus outside its initiator");
        Fill();
        Pump(host);
        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Check(grid.IsKeyboardFocusWithin, $"Cloud table has keyboard focus before {key}");
            host.KeyPress(key, modifiers, physical, null);
            host.KeyRelease(key, modifiers, physical, null);
            Pump(host);
        }
        grid.SelectedItem = entries[0];
        grid.Focus();
        foreach (var (shortcut, code, mods) in new[]
        {
            (Key.Apps, PhysicalKey.ContextMenu, RawInputModifiers.None),
            (Key.F10, PhysicalKey.F10, RawInputModifiers.Shift)
        })
        {
            Press(shortcut, code, mods);
            Check(grid.ContextMenu is { IsOpen: true, PlacementTarget: DataGridRow anchor } popup &&
                ReferenceEquals(anchor.DataContext, entries[0]) &&
                popup.Items.OfType<MenuItem>().First() is { IsFocused: true, InputGesture.Key: Key.Enter } &&
                popup.Items.OfType<MenuItem>().Any(item => Equals(item.InputGesture, KeyGesture.Parse("Ctrl+X"))),
                "Keyboard cloud actions should open beside the selected folder and focus Open");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(host);
            Check(grid.ContextMenu == null && grid.IsKeyboardFocusWithin && grid.SelectedIndex == 0,
                "Escape should return to the selected cloud folder");
        }
        Press(Key.X, PhysicalKey.X, RawInputModifiers.Control);
        var paste = view.FindControl<Button>("PasteButton")!;
        var cancelCut = view.FindControl<Button>("CancelCutButton")!;
        var summary = view.FindControl<TextBlock>("CutSummary")!;
        Check(!paste.IsEnabled && cancelCut.IsVisible && summary.IsVisible && summary.Text!.Contains("Photos"),
            "The source directory shows the cut item without permitting a redundant move");
        Press(Key.Escape, PhysicalKey.Escape);
        Check(!cancelCut.IsVisible && !summary.IsVisible && grid.SelectedIndex == 0, "Escape cancels only the cloud cut");
        Press(Key.X, PhysicalKey.X, RawInputModifiers.Control);
        Press(Key.Delete, PhysicalKey.Delete, RawInputModifiers.Shift);
        Check(prompts.Count == 2, "Modified Delete cannot submit a cloud action");
        approval = new TaskCompletionSource<bool>();
        Press(Key.Delete, PhysicalKey.Delete);
        Check(prompts.Count == 3 && !delete.IsEnabled, "Delete opens the same cloud confirmation as the toolbar");
        approval.SetResult(false);
        Pump(host);
        foreach (var (key, physical, modifiers) in new[]
        {
            (Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt),
            (Key.Back, PhysicalKey.Backspace, RawInputModifiers.None)
        })
        {
            Press(Key.Enter, PhysicalKey.Enter);
            Check(entries.Count == 1 && entries[0].Reference == "ref-child" && folders.Count == 2,
                "Enter opens only the selected cloud directory");
            Check(!paste.IsEnabled && summary.IsVisible && summary.Text!.Contains("Photos"),
                "A cut folder cannot move into itself");
            folders.Add(new CloudEntryDto("nested", "Nested", true, null, null));
            Invoke(view, "UpdateButtons");
            Check(!paste.IsEnabled, "A cut folder cannot move into its descendants");
            folders.RemoveAt(folders.Count - 1);
            if (key == Key.Back)
            {
                cancelCut.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Check(!cancelCut.IsVisible && grid.IsKeyboardFocusWithin, "Cancelling a cut restores table focus");
                grid.SelectedItem = entries[0];
                Press(Key.X, PhysicalKey.X, RawInputModifiers.Control);
            }
            Press(key, physical, modifiers);
            Check(folders.Count == 1 && grid.SelectedItem is CloudEntryRow { Reference: "ref-photos" },
                "Cloud parent navigation restores the folder by reference");
            Check(entries.Count == parent.Length && grid.SelectedIndex == 1 &&
                view.FindControl<Button>("MoreButton") is { IsVisible: true, IsEnabled: true } &&
                Equals(Get(view, "_cursor"), "third"), "A second-page folder retains its position and the next cloud cursor");
        }
        Check(paste.IsEnabled && summary.IsVisible && summary.Text!.Contains("child.txt"),
            "Returning to a different directory keeps the pending file visible and enables paste");
        grid.SelectedItem = entries[2];
        var refreshCrumb = trail.GetVisualDescendants().OfType<Button>().Last();
        refreshCrumb.Focus(NavigationMethod.Tab);
        var feedback = view.FindControl<TextBlock>("Status")!;
        feedback.Text = "";
        TrailKey(Key.F5, PhysicalKey.F5);
        Check(refreshCrumb.IsFocused && !string.IsNullOrWhiteSpace(feedback.Text) &&
            grid.SelectedItem is CloudEntryRow { Reference: "ref-report" },
            "F5 from the cloud path reports a failed refresh without moving focus or selection");
        feedback.Text = "";
        grid.Focus();
        Press(Key.F5, PhysicalKey.F5);
        Check(grid.SelectedItem is CloudEntryRow { Reference: "ref-report" } && entries.Count == 4 &&
            !string.IsNullOrWhiteSpace(view.FindControl<TextBlock>("Status")!.Text),
            "A cancelled refresh shows feedback without discarding the current listing or selection");
        view.FindControl<TextBlock>("Status")!.Text = "";
        Press(Key.V, PhysicalKey.V, RawInputModifiers.Control | RawInputModifiers.Shift);
        Check(string.IsNullOrEmpty(view.FindControl<TextBlock>("Status")!.Text),
            "Ctrl+Shift+V does not start a cloud move");
        Press(Key.V, PhysicalKey.V, RawInputModifiers.Control);
        Check(!string.IsNullOrWhiteSpace(view.FindControl<TextBlock>("Status")!.Text) &&
            view.FindControl<Button>("PasteButton")!.IsEnabled && entries.Count == 4 &&
            grid.SelectedItem is CloudEntryRow { Reference: "ref-report" },
            "A rejected cloud paste retains the cut item and current selection");
        Set(view, "_client", null);
        view.FindControl<TextBlock>("Status")!.Text = "";
        Fill();
        grid.SelectedItem = entries[2];
        Pump(host);

        var selector = view.FindControl<ComboBox>("CompactAccounts")!;
        void CheckCompact(string language)
        {
            host.Width = 320;
            host.Height = 360;
            Pump(host);
            Check(selector.IsEffectivelyVisible && selector.Bounds.Width >= 90 && selector.SelectedItem == list.SelectedItem &&
                !list.IsEffectivelyVisible && grid.Bounds.Width >= 300 && grid.Bounds.Height >= 120,
                $"Narrow cloud layout: selector {selector.Bounds}, table {grid.Bounds}");
            Check(grid.SelectedItem is CloudEntryRow { Reference: "ref-report" }, "Resizing preserves the cloud selection");
            createFolder.BringIntoView();
            Pump(host);
            editor.ShowAt(createFolder);
            Pump(host);
            Check(nameField.IsFocused && nameField.Bounds.Width >= 180 && create.Bounds.Width > 0 &&
                TopLevel.GetTopLevel(nameField)!.Bounds.Width <= host.Bounds.Width,
                $"The {language} cloud folder editor must fit a compact window");
            editor.Hide();
            Pump(host);
            grid.Focus();
            Press(Key.X, PhysicalKey.X, RawInputModifiers.Control);
            Check(cancelCut.IsEffectivelyVisible && summary.IsEffectivelyVisible &&
                summary.Text == string.Format(LocalizedText.Get("explorer.cloud.cut_entry"), "annual-report.pdf") &&
                summary.Bounds.Width >= 80 && cancelCut.Bounds.Width >= 44,
                $"Compact pending move: {summary.Bounds}, cancel: {cancelCut.Bounds}");
            cancelCut.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(host);
            Check(grid.Columns.Count(column => column.IsVisible) == 1 &&
                grid.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == entries[2].Summary)
                && view.FindControl<TextBlock>("AccountSummary")!.IsEffectivelyVisible, "Narrow layout keeps metadata and access visible");
            var selectedRow = grid.GetVisualDescendants().OfType<DataGridRow>().Single(row => row.DataContext == grid.SelectedItem);
            var top = selectedRow.TranslatePoint(default, grid)!.Value.Y;
            Check(top >= 33 && top + selectedRow.Bounds.Height <= grid.Bounds.Height + 1,
                $"Selected cloud row is clipped at {top} in {grid.Bounds}");
            using var image = new RenderTargetBitmap(new PixelSize(320, 360));
            image.Render(view);
            image.Save(Path.Combine(output, $"CloudBrowser-compact-{language}.png"), PngBitmapEncoderOptions.Default);
            view.FindControl<Button>("FindEntries")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            filter.Text = "report";
            Pump(host);
            Check(filter.IsFocused && filter.Bounds.Width > 160 && count.Text == "1 / 4+" &&
                view.FindControl<Button>("LoadFilteredPage") is { IsEffectivelyVisible: true, IsEnabled: true } && grid.SelectedItem == entries[2],
                $"Compact {language} filtering keeps the selection and next page accessible.");
            using var filtered = new RenderTargetBitmap(new PixelSize(320, 360));
            filtered.Render(view);
            filtered.Save(Path.Combine(output, $"CloudBrowser-filter-{language}.png"), PngBitmapEncoderOptions.Default);
            view.FindControl<Button>("ClearEntryFilter")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(host);
            Check(grid.IsKeyboardFocusWithin && grid.SelectedItem == entries[2] && !filter.IsEffectivelyVisible,
                "Clearing the compact filter restores the cloud table.");
            var actions = view.FindControl<ScrollViewer>("EntryActions")!;
            var upload = view.FindControl<Button>("UploadFolderButton")!;
            Check(upload.Focus(), "The last cloud upload action accepts keyboard focus");
            Pump(host);
            var actionTop = upload.TranslatePoint(default, actions)!.Value.Y;
            Check(actionTop >= 0 && actionTop + upload.Bounds.Height <= actions.Bounds.Height + 1,
                $"Focused command lies outside the action band at {actionTop} in {actions.Bounds}");
            grid.Focus();
            actions.ScrollToHome();
            host.Width = 980;
            host.Height = 640;
            Pump(host);
            Check(!selector.IsEffectivelyVisible && list.IsEffectivelyVisible && grid.SelectedItem is CloudEntryRow { Reference: "ref-report" },
                "Restoring the account rail preserves the selected file");
        }

        // Every language must render the composed strings, not just the bound ones.
        foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
        {
            settings.Language = language;
            Pump(host);
            Check(grid.SelectedItem is CloudEntryRow { Reference: "ref-report" },
                "Cloud selection survives a language change");
            CheckCompact(language);
            var localized = view.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).ToArray();
            if (localized.Any(text => text.Text?.Contains("[missing:") == true))
                throw new Exception("Cloud workspace has missing translations: " + language);
            if (!localized.Any(text => text.Text == LocalizedText.Get("explorer.cloud.accounts")))
                throw new Exception("The account rail header is not resolved: " + language);
            using var bitmap = new RenderTargetBitmap(new PixelSize(980, 640));
            bitmap.Render(view);
            bitmap.Save(Path.Combine(output, "CloudBrowser-" + language + ".png"), PngBitmapEncoderOptions.Default);
        }
        settings.Language = "zh-CN";

        appearance.Apply(ThemeKind.Dark, AppearancePreferencesDto.Default, RelaxKonOS.Protocol.Workspace.SystemStyles.SystemStyleIds.WindowsLike);
        Pump(host);
        using (var bitmap = new RenderTargetBitmap(new PixelSize(980, 640)))
        {
            bitmap.Render(view);
            bitmap.Save(Path.Combine(output, "CloudBrowser-dark.png"), PngBitmapEncoderOptions.Default);
        }
        CheckCompact("dark");
        host.Width = 320;
        host.Height = 360;
        Pump(host);
        selector.SelectedIndex = 1;
        Pump(host);
        Check(list.SelectedIndex == 1 && !view.FindControl<Button>("UploadButton")!.IsVisible &&
            entries.Count == 0, "Compact account selection clears stale rows and hides write actions");
        host.Width = 980;
        host.Height = 640;
        Pump(host);
        Check(list.SelectedIndex == 1 && list.IsEffectivelyVisible, "The rail keeps the account chosen in compact mode");
        appearance.Apply(ThemeKind.Light, AppearancePreferencesDto.Default, RelaxKonOS.Protocol.Workspace.SystemStyles.SystemStyleIds.WindowsLike);
        Pump(host);

        var form = new CloudConnectionView();
        Invoke(form, "Initialize", new ExplorerClient(http, null!, null!), null, false);
        host.Content = form;
        Pump(host);
        Check(form.Bounds.Width > 300 && form.Bounds.Height > 200, "The cloud connection form measures independently");
        Check(form.FindControl<TextBlock>("ProtocolHint")!.Text?.Length > 0, "The form states what the chosen provider needs");
        using (var bitmap = new RenderTargetBitmap(new PixelSize(980, 640)))
        {
            bitmap.Render(form);
            bitmap.Save(Path.Combine(output, "CloudBrowser-form.png"), PngBitmapEncoderOptions.Default);
        }

        // An OAuth provider states authorization instead of an endpoint, and keeps the write switch
        // reachable — the authorization request already carries it.
        var protocol = form.FindControl<ComboBox>("Protocol")!;
        protocol.SelectedIndex = 2;
        Pump(host);
        Check(form.FindControl<Border>("ServerSection")!.IsVisible == false,
            "An OAuth provider removes the endpoint group instead of leaving an empty frame");
        Check(form.FindControl<CheckBox>("EnableWrites")!.IsVisible,
            "Write access stays reachable outside the credentials group");
        Check(form.FindControl<Button>("AuthorizeButton")!.IsVisible,
            "An OAuth provider offers authorization instead of a stored password");
        Check(form.FindControl<TextBlock>("FooterHint")!.IsVisible,
            "The footer states where the connection comes from while authorization owns the action");
        using (var bitmap = new RenderTargetBitmap(new PixelSize(980, 640)))
        {
            bitmap.Render(form);
            bitmap.Save(Path.Combine(output, "CloudBrowser-form-baidu.png"), PngBitmapEncoderOptions.Default);
        }
        host.Width = 320;
        host.Height = 280;
        Pump(host);
        var authorize = form.FindControl<Button>("AuthorizeButton")!;
        authorize.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump(host);
        var name = form.FindControl<TextBox>("ConnectionName")!;
        Check(name.IsFocused && form.FindControl<TextBlock>("Status")!.Text == LocalizedText.Get("explorer.cloud.auth_name_required"),
            "Missing cloud name focuses the field before starting authorization");
        name.Text = "Personal";
        foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
        {
            settings.Language = language;
            Pump(host);
            Invoke(form, "ShowAuthorization");
            Invoke(form, "SetAuthorizationLink", new Uri("https://example.invalid/authorization"));
            Pump(host);
            var cancel = form.FindControl<Button>("AuthorizationCancel")!;
            var scroll = form.FindControl<ScrollViewer>("AuthorizationScroll")!;
            Check(cancel.IsFocused && !authorize.IsEffectivelyVisible && scroll.Bounds.Height > 150 &&
                cancel.TranslatePoint(default, form)!.Value.Y + cancel.Bounds.Height <= form.Bounds.Height,
                "Authorization isolates its cancel action from the connection form");
            var link = form.FindControl<TextBox>("AuthorizationLink")!;
            link.Focus();
            Pump(host);
            Check(link.IsFocused && link.TranslatePoint(default, scroll)!.Value.Y + link.Bounds.Height <= scroll.Bounds.Height + 1,
                "Authorization link scrolls into view");
            using var image = new RenderTargetBitmap(new PixelSize(320, 280));
            image.Render(form);
            image.Save(Path.Combine(output, $"CloudBrowser-authorization-{language}.png"), PngBitmapEncoderOptions.Default);
            var copy = form.FindControl<Button>("CopyAuthorizationLink")!;
            copy.Focus();
            Pump(host);
            var position = copy.TranslatePoint(default, scroll)!.Value;
            Check(copy.IsFocused && position.X >= 0 && position.X + copy.Bounds.Width <= scroll.Bounds.Width &&
                position.Y >= 0 && position.Y + copy.Bounds.Height <= scroll.Bounds.Height + 1,
                "Copy link is reachable without horizontal scrolling");
            if (language == "zh-CN") cancel.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            else
            {
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            }
            Pump(host);
            Check(!cancel.IsEffectivelyVisible && authorize.IsFocused && name.Text == "Personal" && string.IsNullOrEmpty(link.Text),
                "Cancellation clears the temporary link and restores the authorization command and draft");
        }
        TextBox Field(string id) => form.FindControl<TextBox>(id)!;
        CloudConnectionRequest? Request() => (CloudConnectionRequest?)typeof(CloudConnectionView)
            .GetMethod("BuildRequest", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(form, null);
        void Invalid(string id, string message)
        {
            form.FindControl<Button>("SaveButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(host);
            var field = Field(id);
            var fields = form.FindControl<ScrollViewer>("FormFields")!;
            var top = field.TranslatePoint(default, fields)!.Value.Y;
            Check(field.IsFocused && top >= -1 && top + field.Bounds.Height <= fields.Bounds.Height + 1 &&
                form.FindControl<TextBlock>("Status")!.Text == LocalizedText.Get("explorer.cloud." + message),
                $"Cloud correction must reveal {id} at {top} within {fields.Bounds}");
        }
        protocol.SelectedIndex = 1;
        Pump(host);
        foreach (var language in new[] { "en-US", "zh-CN", "ja-JP" })
        {
            settings.Language = language;
            Pump(host);
            name.Text = new string('a', 101);
            Invalid("ConnectionName", "invalid_name");
            name.Text = "Personal";
            Field("Endpoint").Text = "https://example.invalid/path";
            Invalid("Endpoint", "invalid_s3_endpoint");
        }
        Field("Endpoint").Text = "https://example.invalid";
        Invalid("Region", "invalid_region");
        Field("Region").Text = "us-west-1";
        Invalid("Bucket", "invalid_bucket");
        Field("Bucket").Text = "reports";
        Invalid("UserName", "invalid_user");
        Field("UserName").Text = "sample";
        Invalid("Secret", "invalid_secret");
        Field("Secret").Text = "sample-s3";
        Field("SessionToken").Text = "sample-session";
        protocol.SelectedIndex = 0;
        Pump(host);
        Check(string.IsNullOrEmpty(Field("Secret").Text) && string.IsNullOrEmpty(Field("Endpoint").Text),
            "WebDAV starts without the S3 endpoint and secret");
        Field("Endpoint").Text = "http://example.invalid/";
        Invalid("Endpoint", "invalid_endpoint");
        Field("Endpoint").Text = "https://example.invalid/files";
        Field("UserName").Text = "sample-dav";
        Field("Secret").Text = "sample-dav-secret";
        Check(Request() is { Protocol: "webdav", Region: null, Bucket: null, Prefix: null, SessionToken: null },
            "A WebDAV request excludes all hidden S3 fields");
        protocol.SelectedIndex = 2;
        form.FindControl<CheckBox>("ManualAuthorization")!.IsChecked = true;
        Pump(host);
        Invalid("UserName", "invalid_client_id");
        Field("UserName").Text = "sample-client";
        Invalid("Secret", "invalid_client_secret");
        Field("Secret").Text = "sample-client-secret";
        Invalid("RefreshToken", "invalid_refresh_token");
        Field("RefreshToken").Text = "sample-refresh";
        Check(Request() is { Endpoint: "", Region: null, Bucket: null, SessionToken: "sample-refresh" },
            "Manual authorization excludes the previous provider endpoint and uses the refresh token");
        protocol.SelectedIndex = 1;
        Check(Request() is { Bucket: "reports", Secret: "sample-s3", SessionToken: "sample-session" },
            "Switching back restores the original S3 draft");
        Invoke(form, "Stop");
        Check(((System.Collections.IDictionary)Get(form, "_drafts")!).Count == 0 &&
            new[] { "Secret", "RefreshToken", "SessionToken", "ProviderClientSecret" }
                .All(id => string.IsNullOrEmpty(Field(id).Text)), "Closing clears all provider drafts and credential fields");
        host.Content = null;
        Console.WriteLine("PASS: Cloud storage renders accounts, path, entries and the connection form in three languages and both appearances.");
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
    }

    private static object? Get(object target, string field) => target.GetType()
        .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);

    private static void Set(object target, string field, object? value) => target.GetType()
        .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static void AssertScopeRejected(Func<Task> operation)
    {
        try
        {
            operation().GetAwaiter().GetResult();
            throw new InvalidOperationException("An expired cloud browser scope still permitted a request.");
        }
        catch (OperationCanceledException) { }
    }

    private sealed class PageSource : IExplorerCloudSource
    {
        public List<(Guid, string?, string?)> Requests { get; } = [];
        public TaskCompletionSource<CloudDirectoryDto> Pending { get; private set; } = new();

        public Task<CloudDirectoryDto> CloudEntriesAsync(Guid id, string? reference, string? cursor, CancellationToken cancellationToken)
        {
            Requests.Add((id, reference, cursor));
            Pending = new();
            return Pending.Task;
        }

        public Task<IReadOnlyList<CloudConnectionDto>?> CloudConnectionsAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task CreateCloudFolderAsync(Guid id, string? reference, string name, CancellationToken ct) => throw new NotSupportedException();
        public Task MoveCloudEntryAsync(Guid id, string reference, CloudMoveRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteCloudEntryAsync(Guid id, string reference, CancellationToken ct) => throw new NotSupportedException();
        public Task RevokeCloudConnectionAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class ExpiredCloudScope : IUsageMemoryScope
    {
        public bool IsCurrent => false;
        public string? Directory(string purpose, bool remote) => throw new NotSupportedException();
        public void RememberDirectory(string purpose, bool remote, string? directory) => throw new NotSupportedException();
    }

    private static void Invoke(object target, string method, params object?[] arguments) => target.GetType()
        .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, arguments);

    private static void Pump(Window host)
    {
        Dispatcher.UIThread.RunJobs();
        host.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
