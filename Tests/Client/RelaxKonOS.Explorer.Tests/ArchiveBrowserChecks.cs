using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.App.Explorer;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Files;

public static class ArchiveBrowserChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        var fake = new ArchiveClientFake();
        using var source = new ExplorerArchiveSource(fake, "/private/test.7z", (_, _) => Task.FromResult<string?>(null));
        using var view = new ArchiveBrowserView(source, "/private/test.7z", key => LocalizedText.Get(key));
        await view.LoadAsync();
        var root = (Grid)view.Content!;
        var panes = (Grid)root.Children[1];
        var list = (ListBox)panes.Children[0];
        var preview = (ContentControl)panes.Children[1];
        var up = (Button)((DockPanel)root.Children[0]).Children[0];
        check(!up.IsEnabled && Avalonia.Automation.AutomationProperties.GetName(up) == LocalizedText.Get("explorer.up"),
            "Archive root disables and labels the parent command");
        check(list.Items.Count == 3 && list.Items[0]!.ToString()!.Contains("folder"), "Archive browser synthesizes parent directories and sorts them first");
        var filter = root.Children.OfType<TextBox>().Single();
        filter.Text = "missing";
        check(list.Items.Count == 0 && preview.Content is TextBlock empty && empty.Text == LocalizedText.Get("explorer.no_matches"),
            "An unmatched filter is distinct from an empty archive folder");
        filter.Text = "ＦＯＬ";
        check(list.Items.Count == 1 && list.SelectedIndex == -1 && fake.Reads.Count == 0, "Filtering never previews a member");
        list.SelectedItem = list.Items[0];
        list.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        check(list.Items.Count == 1 && list.Items[0]!.ToString()!.Contains("note.txt"), "Enter opens an archive directory without navigating the host filesystem");
        list.SelectedItem = list.Items[0];
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        check(fake.Reads.SequenceEqual(new[] { "folder/note.txt" }) && preview.Content is TextBox { IsReadOnly: true, Text: "<script>plain text</script>" }, "Archive text is shown read-only without executing markup");
        check(up.IsEnabled, "Archive parent command becomes available inside a folder");
        up.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(filter.Text == "ＦＯＬ" && list.Items.Count == 1 && list.SelectedIndex == 0, "Returning restores the parent query and folder");
        var escape = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
        list.RaiseEvent(escape);
        check(escape.Handled && string.IsNullOrEmpty(filter.Text), "Escape clears the current filter");
        check(list.Items.Count == 3 && list.SelectedIndex == 0 && !up.IsEnabled, "Archive parent restores the previous folder");
        foreach (var (key, modifiers) in new[] { (Key.Back, KeyModifiers.None), (Key.Up, KeyModifiers.Alt) })
        {
            list.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            check(up.IsEnabled && list.SelectedIndex == -1, "Opening a folder does not fetch the first member");
            var back = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };
            list.RaiseEvent(back);
            check(back.Handled && !up.IsEnabled && list.SelectedIndex == 0 && fake.Reads.Count == 1,
                $"{key} restores the archive folder without fetching any member");
        }
        list.SelectedItem = list.Items.Cast<object>().Single(item => item.ToString()!.Contains("large.txt"));
        check(fake.Reads.Count == 1, "Oversize archive entries are rejected before requesting content");
        list.SelectedItem = list.Items.Cast<object>().Single(item => item.ToString()!.Contains("app.exe"));
        check(fake.Reads.Count == 1, "Unsupported archive members are never executed or fetched for preview");
        using var nestedSource = new ExplorerArchiveSource(new ArchiveClientFake { Nested = true }, "/deep.zip",
            (_, _) => Task.FromResult<string?>(null));
        using var nested = new ArchiveBrowserView(nestedSource, "/deep.zip", key => LocalizedText.Get(key));
        await nested.LoadAsync();
        var nestedRoot = (Grid)nested.Content!;
        var parents = (Button)((DockPanel)nestedRoot.Children[0]).Children[1];
        var members = (ListBox)((Grid)nestedRoot.Children[1]).Children[0];
        void EnterFolder()
        {
            members.SelectedIndex = 0;
            members.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        }
        EnterFolder();
        check(!parents.IsVisible, "Single-level archive folders need only the Up button");
        EnterFolder();
        EnterFolder();
        var choices = ((MenuFlyout)parents.Flyout!).Items.OfType<MenuItem>().ToArray();
        check(parents.IsVisible && choices.Select(item => ((TextBlock)item.Header!).Text)
            .SequenceEqual(["deep.zip", "docs", "drafts"]), "Archive parents run from the root to the immediate parent");
        choices[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        check(members.SelectedItem?.ToString() == "drafts" && !parents.IsVisible,
            "Jumping to an ancestor selects its child folder");
        EnterFolder();
        members.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Home, KeyModifiers = KeyModifiers.Alt });
        check(members.SelectedItem?.ToString() == "docs" && !parents.IsVisible, "Alt+Home restores the root selection");

        var encrypted = new EncryptedClientFake();
        var prompts = new List<bool>();
        using var encryptedSource = new ExplorerArchiveSource(encrypted, "/locked.7z",
            (invalid, _) => { prompts.Add(invalid); return Task.FromResult<string?>(invalid ? "correct" : "wrong"); });
        using var lockedView = new ArchiveBrowserView(encryptedSource, "/locked.7z", key => LocalizedText.Get(key));
        await lockedView.LoadAsync();
        check(prompts.SequenceEqual(new[] { false, true }) && encrypted.Attempts.SequenceEqual(new string?[] { null, "wrong", "correct" }),
            "Archive browser prompts and retries incorrect passwords");
        lockedView.Dispose();
        var requests = 0;
        using var cancelledSource = new ExplorerArchiveSource(new EncryptedClientFake(), "/locked.7z",
            (_, _) => Task.FromResult<string?>(++requests == 1 ? null : "correct"));
        using var cancelledView = new ArchiveBrowserView(cancelledSource, "/locked.7z", key => LocalizedText.Get(key));
        await cancelledView.LoadAsync();
        var cancelledPanes = (Grid)((Grid)cancelledView.Content!).Children[1];
        static Button Retry(ContentControl pane) =>
            ((StackPanel)((ScrollViewer)pane.Content!).Content!).Children.OfType<Button>().Single();
        var retry = Retry((ContentControl)cancelledPanes.Children[1]);
        check(((ListBox)cancelledPanes.Children[0]).Items.Count == 0 && requests == 1 &&
            Equals(retry.Content, LocalizedText.Get("explorer.archive.password_retry")),
            "Cancelled decryption waits for an explicit password retry");
        retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(requests == 2 && ((ListBox)cancelledPanes.Children[0]).Items.Count == 1,
            "Retry lists the same archive once without reopening it");

        list.SelectedIndex = 0;
        list.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        fake.FailNext = true;
        list.SelectedIndex = 0;
        var retryEntry = Retry(preview);
        retryEntry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(fake.Reads.Count == 3 && list.SelectedIndex == 0 && preview.Content is TextBox { IsReadOnly: true },
            "Retry preserves the selected member and reads it once");
        list.SelectedIndex = -1;
        fake.FailNext = true;
        list.SelectedIndex = 0;
        var stale = Retry(preview);
        list.SelectedIndex = -1;
        stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(fake.Reads.Count == 4 && preview.Content is TextBlock, "An old retry cannot reopen a deselected member");
    }

    private sealed class EncryptedClientFake : IArchiveClient
    {
        public List<string?> Attempts { get; } = [];
        public Task<IReadOnlyList<ArchiveEntryDto>> ListArchiveAsync(string path, ArchiveCredentials? credentials, CancellationToken ct)
        {
            Attempts.Add(credentials?.Password);
            if (credentials?.Password == "correct") return Task.FromResult<IReadOnlyList<ArchiveEntryDto>>([new("note.txt", false, 1)]);
            var code = credentials is null ? "archive-password-required" : "archive-password-invalid";
            return Task.FromException<IReadOnlyList<ArchiveEntryDto>>(new RelaxKonOS.Client.Services.Auth.RelaxKonOsAuthException(
                new RelaxKonOS.Protocol.Common.ProblemDetails("https://relaxkonos.app/problems/" + code, code, 422, code, null)));
        }
        public Task<byte[]> ReadArchiveEntryAsync(string path, string entryName, ArchiveCredentials? credentials, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class ArchiveClientFake : IArchiveClient
    {
        public bool Nested { get; init; }
        public bool FailNext { get; set; }
        public List<string> Reads { get; } = [];
        public Task<IReadOnlyList<ArchiveEntryDto>> ListArchiveAsync(string path, ArchiveCredentials? credentials, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ArchiveEntryDto>>(Nested ? [new("docs/drafts/current/note.txt", false, 1)] : [
                new("folder/note.txt", false, 27), new("large.txt", false, ArchivePreviewLimits.MaximumBytes + 1), new("app.exe", false, 5)]);
        public Task<byte[]> ReadArchiveEntryAsync(string path, string entryName, ArchiveCredentials? credentials, CancellationToken ct)
        {
            Reads.Add(entryName);
            if (FailNext)
            {
                FailNext = false;
                throw new IOException("Read interrupted");
            }
            return Task.FromResult(System.Text.Encoding.UTF8.GetBytes("<script>plain text</script>"));
        }
    }
}
