using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using RelaxKonOS.App.Explorer;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Protocol.Files;

public class WorkspaceHistoryChecks : DispatchProxy
{
    private readonly Button _browser = new() { Content = "Files" };
    private ExplorerViewModel _model = null!;
    private bool _cloud;
    private bool _editing;

    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        "get_Browser" => _browser,
        "get_IsCloudStorageOpen" => _cloud,
        "get_IsTextEditing" => _editing,
        "get_IsBusy" => _model.IsBusy,
        "get_GoBack" => _model.GoBackCommand,
        "get_GoForward" => _model.GoForwardCommand,
        _ => throw new NotSupportedException(method?.Name),
    };

    internal static void Run(Action<bool, string> check)
    {
        var files = Create<IExplorerClient, ExplorerFake>();
        var presentation = Create<IExplorerWindowPresentation, WorkspaceHistoryChecks>();
        var state = (WorkspaceHistoryChecks)presentation;
        using var model = new ExplorerViewModel(files);
        state._model = model;
        model.NavigateToAsync("/a").GetAwaiter().GetResult();
        var prior = model.Entries.Last();
        model.SelectedEntry = prior;
        model.NavigateToAsync("/b").GetAwaiter().GetResult();
        model.UpdatePickerSelection(model.Entries.ToArray());
        var host = new Window { Width = 480, Height = 320, Content = new ExplorerWorkspaceView(presentation) };
        host.Show();
        try
        {
            host.UpdateLayout();
            state._browser.Focus();
            void Side(MouseButton button)
            {
                var point = state._browser.TranslatePoint(new Point(10, 10), host)!.Value;
                host.MouseDown(point, button);
                host.MouseUp(point, button);
                Dispatcher.UIThread.RunJobs();
            }
            void Press(Key key, PhysicalKey physical)
            {
                host.KeyPress(key, RawInputModifiers.None, physical, null);
                host.KeyRelease(key, RawInputModifiers.None, physical, null);
                Dispatcher.UIThread.RunJobs();
            }
            state._cloud = true;
            Side(MouseButton.XButton1);
            state._cloud = false;
            state._editing = true;
            Press(Key.BrowserBack, PhysicalKey.BrowserBack);
            state._editing = false;
            check(model.AddressbarPath == "/b", "Cloud and editing preserve local history");
            Side(MouseButton.XButton1);
            check(model.AddressbarPath == "/a" && model.CanGoForward, $"Mouse Back uses Explorer history ({model.AddressbarPath}, busy={model.IsBusy}, back={model.CanGoBack})");
            check(model.SelectedEntry?.Path == prior.Path && !ReferenceEquals(model.SelectedEntry, prior)
                && model.SelectedEntries.Single() == model.Entries.Last(), "Back selects the fresh row at the original path");
            Side(MouseButton.XButton2);
            check(model.SelectedEntries.SequenceEqual(model.Entries), "Forward restores this visit's multiple selection");
            var beforeRefresh = model.SelectedEntries.ToArray();
            model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            check(model.SelectedEntries.Count == 2 && model.SelectedEntries.SequenceEqual(model.Entries) &&
                model.SelectedEntries.Zip(beforeRefresh).All(pair => !ReferenceEquals(pair.First, pair.Second)),
                "Manual refresh restores multiple selection using fresh entries");
            check(model.AddressbarPath == "/b", "Mouse Forward returns to the next folder");
            Press(Key.BrowserBack, PhysicalKey.BrowserBack);
            check(model.AddressbarPath == "/a", "Browser Back uses the same history");
            Press(Key.BrowserForward, PhysicalKey.BrowserForward);
            check(model.AddressbarPath == "/b" && !model.CanGoForward, "Browser Forward restores the latest folder");
            var fake = (ExplorerFake)files;
            fake.Denied = "/a";
            Side(MouseButton.XButton1);
            check(model.AddressbarPath == "/b" && model.CanGoBack && !model.CanGoForward,
                "A denied side-button navigation keeps the committed history");
            fake.Pending = new TaskCompletionSource<DirectoryDto>();
            var loading = model.NavigateToAsync("/slow");
            Side(MouseButton.XButton1);
            Press(Key.BrowserBack, PhysicalKey.BrowserBack);
            check(model.IsBusy && model.AddressbarPath == "/b", "History input leaves pending navigation alone");
            fake.Pending.SetResult(ExplorerFake.Directory("/slow"));
            Dispatcher.UIThread.RunJobs();
            check(loading.IsCompletedSuccessfully && model.AddressbarPath == "/slow", "Pending navigation commits once");
            var listing = ExplorerFake.Directory("/slow");
            model.UpdatePickerSelection([model.Entries.First()]);
            fake.Pending = new TaskCompletionSource<DirectoryDto>();
            var pendingRefresh = model.RefreshCommand.ExecuteAsync(null);
            check(model.IsBusy && !pendingRefresh.IsCompleted, "Manual refresh waits for the remote directory");
            model.UpdatePickerSelection([model.Entries.Last()]);
            fake.Pending.SetResult(listing);
            Dispatcher.UIThread.RunJobs();
            check(pendingRefresh.IsCompletedSuccessfully && model.SelectedEntries.Single().Path == "/slow/note.txt" &&
                ReferenceEquals(model.SelectedEntry, model.Entries.Last()), "Refresh respects selection changed during the read");
            model.UpdatePickerSelection(model.Entries.ToArray());
            fake.Pending = new TaskCompletionSource<DirectoryDto>();
            var refresh = model.RefreshCommand.ExecuteAsync(null);
            fake.Pending.SetResult(listing with { Files = [] });
            Dispatcher.UIThread.RunJobs();
            check(refresh.IsCompletedSuccessfully && model.SelectedEntries.Single().Path == "/slow/folder" &&
                model.SelectedEntry == model.Entries.Single(), "Manual refresh drops removed selections");
            fake.Pending = new TaskCompletionSource<DirectoryDto>();
            fake.Pending.SetResult(listing);
            model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            model.UpdatePickerSelection(model.Entries.ToArray());
            model.NavigateToAsync("/b").GetAwaiter().GetResult();
            var original = ExplorerFake.Directory("/slow");
            fake.Pending = new TaskCompletionSource<DirectoryDto>();
            fake.Pending.SetResult(original with
            {
                Files = [],
                Directories = [original.Directories.Single() with { Path = "/slow/note.txt", Name = "note.txt" }]
            });
            Side(MouseButton.XButton1);
            check(model.AddressbarPath == "/slow" && model.Entries.Count == 1 && !model.HasSelection,
                "Removed entries and same-path type changes are not reselected");
            model.SelectedEntry = model.Entries.Single();
            Side(MouseButton.XButton2);
            model.FileListCacheScope = () => "second workspace";
            Side(MouseButton.XButton1);
            check(model.AddressbarPath == "/slow" && !model.HasSelection,
                "A workspace change drops saved selections even at matching paths");
            model.CaptureViewportAnchor = () => model.Entries.FirstOrDefault();
            FileSystemEntryDto? revealed = null;
            model.RevealViewportAnchor = entry => revealed = entry;
            Side(MouseButton.XButton2);
            fake.Pending = new TaskCompletionSource<DirectoryDto>();
            fake.Pending.SetResult(original);
            Side(MouseButton.XButton1);
            check(revealed is null && !model.HasSelection, "A replaced anchor never targets a different entry type");
            Side(MouseButton.XButton2);
            fake.Pending = new TaskCompletionSource<DirectoryDto>();
            fake.Pending.SetResult(original with { Directories = [original.Directories.Single() with
                { Path = "/slow/added", Name = "added" }, original.Directories.Single()] });
            revealed = null;
            Side(MouseButton.XButton1);
            check(revealed?.Path == "/slow/folder" && model.Entries.IndexOf(revealed) == 1 && !model.HasSelection,
                "A new preceding row does not move the viewport anchor or select the file");
        }
        finally { host.Close(); }
    }
}
