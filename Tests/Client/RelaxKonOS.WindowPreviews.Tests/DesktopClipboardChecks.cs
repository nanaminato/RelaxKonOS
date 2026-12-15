using RelaxKonOS.Client.Localization;
using RelaxKonOS.Runtime;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Shell;
using Avalonia.Input;
using Avalonia.Input.Raw;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.ViewModels.Shell;
using RelaxKonOS.Client.Views.Shell;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Files;

internal static class DesktopClipboardChecks
{
    internal static void CheckIconFocus(Button button, bool selected)
    {
        var presenter = button.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
            .First(p => p.TemplatedParent == button);
        var ring = button.FindResource("FocusRingBrush");
        if (!button.IsFocused || ring is null || !ReferenceEquals(presenter.BorderBrush, ring) ||
            presenter.BorderThickness != new Thickness(1) || presenter.Padding != new Thickness(5) ||
            (selected && !ReferenceEquals(presenter.Background, button.FindResource("DesktopIconSelectedBrush"))))
            throw new Exception($"Desktop focus mark missing or displaced: selected={selected}, border={presenter.BorderBrush}, ring={ring}, padding={presenter.Padding}");
    }

    public static async Task RunAsync(ShellSettings settings, LocalizationService localization, IServiceProvider services)
    {
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS: " + message); }
        var session = DispatchProxy.Create<IAuthSession, DesktopClipboardProxy>();
        bool authenticated = false;
        ((DesktopClipboardProxy)(object)session).Handler = (method, _) => authenticated && method.Name == "get_State" ? AuthSessionState.Authenticated : method.ReturnType != typeof(void) && method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null;
        var diagnostics = DispatchProxy.Create<IAppActivationDiagnostics, DesktopClipboardProxy>();
        var files = DispatchProxy.Create<IExplorerClient, DesktopClipboardProxy>();
        List<string>? propertiesRequests = null;
        var created = new List<string>();
        var remoteCalls = 0;
        ((DesktopClipboardProxy)(object)files).Handler = (method, args) =>
        {
            if (method.Name == nameof(IExplorerClient.CreateDirectoryAsync))
            {
                created.Add((string)args![0]!);
                return Task.FromException<FileSystemEntryDto>(new IOException("Denied"));
            }
            if (method.Name == nameof(IExplorerClient.GetPropertiesAsync) && propertiesRequests is not null)
            {
                propertiesRequests.Add((string)args![0]!);
                return Task.FromResult<FilePropertiesDto?>(null);
            }
            if (method.Name == nameof(IExplorerClient.CopyAsync)) { remoteCalls++; return Task.FromException<FileSystemEntryDto>(new IOException("Stop after route assertion")); }
            throw new Exception("Unexpected desktop file call: " + method.Name);
        };
        var clipboard = new RemoteFileClipboard();
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        var shell = new DesktopShellViewModel(windows, new ApplicationManager(windows, services), settings, localization,
            session, new SshDesktopSession(null!, new ShellSettings(null!)), () => { },
            null!, files, clipboard, null!, null!, diagnostics, null!, null!, null!, null!, null!, null!, null);
        var desktopPath = typeof(DesktopShellViewModel).GetField("_desktopPath", BindingFlags.Instance | BindingFlags.NonPublic)!;
        desktopPath.SetValue(shell, "/desktop");
        var entry = new FileSystemEntryDto("/source/a.bin", "a.bin", 10, FileSystemEntryType.File, null, null, null, false, false, null);
        var icon = new DesktopFileEntryViewModel(entry);
        IReadOnlyList<FileSystemEntryDto>? published = null;
        shell.PublishRemoteFilesAsync = entries => { published = entries; return Task.CompletedTask; };
        await shell.CopyDesktopEntryCommand.ExecuteAsync(icon);
        Check(published?.Single() == entry && clipboard.Operation == RemoteFileClipboardOperation.Copy,
            "Desktop copy publishes the selected file through the system clipboard bridge.");
        published = null;
        await shell.CutDesktopEntryCommand.ExecuteAsync(icon);
        Check(published?.Single() == entry && clipboard.Operation == RemoteFileClipboardOperation.Cut,
            "Desktop cut publishes virtual files and preserves the internal move intent.");
        shell.PublishRemoteFilesAsync = _ => Task.FromException(new IOException("Clipboard is busy"));
        var errors = 0;
        string? title = null, message = null;
        shell.ShowDesktopFileErrorAsync = (action, detail) => { title = action; message = detail; errors++; return Task.CompletedTask; };
        authenticated = true;
        shell.RequestDesktopFolderNameAsync = _ => Task.FromResult<string?>(null);
        await shell.CreateDesktopFolderCommand.ExecuteAsync(null);
        shell.RequestDesktopFolderNameAsync = _ => Task.FromResult<string?>("../outside");
        await shell.CreateDesktopFolderCommand.ExecuteAsync(null);
        shell.RequestDesktopFolderNameAsync = _ => { authenticated = false; return Task.FromResult<string?>("stale"); };
        await shell.CreateDesktopFolderCommand.ExecuteAsync(null);
        Check(created.Count == 0 && errors == 0, "Cancellation, invalid paths and signing out prevent desktop creation.");
        authenticated = true;
        shell.RequestDesktopFolderNameAsync = _ => Task.FromResult<string?>("Projects");
        await shell.CreateDesktopFolderCommand.ExecuteAsync(null);
        Check(created.SequenceEqual(["/desktop/Projects"]) && errors == 1 && message == LocalizedText.Get("shell.desktop.create_folder_failed"),
            "Folder creation targets the desktop and reports permission failures.");
        authenticated = false;
        errors = 0;
        await shell.CopyDesktopEntryCommand.ExecuteAsync(icon);
        Check(errors == 1 && title == LocalizedText.Get("common.copy") && clipboard.Operation == RemoteFileClipboardOperation.Cut,
            "Failed system clipboard publication preserves the previous remote selection and reports the error.");
        await shell.CutDesktopEntryCommand.ExecuteAsync(icon);
        Check(errors == 2 && title == LocalizedText.Get("common.cut"), "Cut failures identify the requested action.");
        shell.DesktopFiles.Add(icon);
        authenticated = true;
        shell.RequestDesktopRenameAsync = _ => Task.FromResult<string?>(null);
        await shell.RenameDesktopEntryCommand.ExecuteAsync(icon);
        Check(errors == 2, "Cancelled rename stays quiet.");
        shell.RequestDesktopRenameAsync = _ => Task.FromResult<string?>("new.txt");
        await shell.RenameDesktopEntryCommand.ExecuteAsync(icon);
        Check(errors == 3 && title == LocalizedText.Get("common.rename") && message == LocalizedText.Get("shell.desktop.rename_failed"), "Rename errors use localized guidance.");
        authenticated = false;
        shell.ShowDesktopPropertiesAsync = _ => Task.CompletedTask;
        await shell.ShowDesktopEntryPropertiesCommand.ExecuteAsync(icon);
        Check(errors == 4 && title == LocalizedText.Get("explorer.properties") && message == LocalizedText.Get("shell.desktop.properties_failed"), "Properties failures are visible.");
        var second = new DesktopFileEntryViewModel(entry with { Path = "/source/b.bin", Name = "b.bin" });
        shell.DesktopFiles.Add(second);
        shell.DesktopItems.Add(icon);
        shell.DesktopItems.Add(second);
        shell.SetDesktopSelection([icon, second]);
        Check(icon.IsDesktopSelected && second.IsDesktopSelected, "Desktop selection accepts multiple files.");
        shell.ToggleDesktopSelection(icon);
        Check(!icon.IsDesktopSelected && second.IsDesktopSelected, "Modifier toggle preserves other selected entries.");
        shell.SetDesktopSelection([icon, second]);
        shell.PublishRemoteFilesAsync = entries => { published = entries; return Task.CompletedTask; };
        await shell.CopyDesktopEntryCommand.ExecuteAsync(icon);
        Check(published?.Count == 2 && clipboard.Entries.Count == 2, "Copy publishes every selected desktop file.");
        await shell.CutDesktopEntryCommand.ExecuteAsync(second);
        Check(published?.Count == 2 && clipboard.Operation == RemoteFileClipboardOperation.Cut, "Cut preserves the complete multi-file move selection.");
        shell.ClearDesktopSelectionCommand.Execute(null);
        Check(!icon.IsDesktopSelected && !second.IsDesktopSelected, "Clear selection clears all desktop files.");
        var hostSource = new LocalUploadSource("host-selection.bin");
        shell.ReadHostFileClipboardAsync = () => Task.FromResult(new HostFileClipboardSnapshot(false, [hostSource]));
        string? target = null;
        IReadOnlyList<LocalUploadSource>? pasted = null;
        shell.PasteHostFilesAsync = (directory, sources) => { target = directory; pasted = sources; return Task.CompletedTask; };
        var folder = new DesktopFileEntryViewModel(entry with { Path = "/desktop/folder", Name = "folder", Type = FileSystemEntryType.Directory });
        foreach (var presentation in new LauncherDesktopShellBase[] { new WindowsLikeDesktopShell(), new MacosLikeDesktopShell(), new UbuntuLikeDesktopShell() })
        {
            var state = new ShellStateStore();
            state.Publish(shell);
            var surfaces = new SelectionSurfaces();
            await presentation.InitializeAsync(new ShellPresentationContext(state, null!, null!, surfaces, null!), CancellationToken.None);
            var host = new Window { Width = 1000, Height = 700, Content = presentation.View };
            host.Show();
            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var buttons = presentation.View.GetVisualDescendants().OfType<Button>().Where(button => button.DataContext is DesktopFileEntryViewModel).ToArray();
            Check(buttons.Length == 2, presentation.Descriptor.Id + ": both file icons are laid out.");
            var points = buttons.Select(button => button.TranslatePoint(default, host)!.Value).ToArray();
            var start = new Point(points.Min(point => point.X) - 5, points.Min(point => point.Y) - 5);
            var end = new Point(points.Max(point => point.X) + 103, points.Max(point => point.Y) + 105);
            host.MouseDown(start, MouseButton.Left);
            host.MouseMove(end);
            host.MouseUp(end, MouseButton.Left);
            Check(icon.IsDesktopSelected && second.IsDesktopSelected, presentation.Descriptor.Id + ": dragging empty space selects multiple icons.");
            shell.ClearDesktopSelectionCommand.Execute(null);
            host.MouseDown(end, MouseButton.Left);
            host.MouseMove(start);
            host.MouseUp(start, MouseButton.Left);
            Check(icon.IsDesktopSelected && second.IsDesktopSelected, presentation.Descriptor.Id + ": reverse marquee uses normalized desktop coordinates.");
            host.KeyTextInput(".bin");
            host.KeyTextInput("👩‍💻");
            Press(Key.Back, PhysicalKey.Backspace, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Check(buttons[0].IsFocused, "A common extension finds the first icon.");
            Press(Key.F3, PhysicalKey.F3, RawInputModifiers.None);
            Check(buttons[1].IsFocused && icon.IsDesktopSelected && second.IsDesktopSelected,
                presentation.Descriptor.Id + ": F3 preserves the marquee.");
            Press(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
            Check(buttons[0].IsFocused, "Shift+F3 returns to the previous desktop match.");
            Press(Key.G, PhysicalKey.G, RawInputModifiers.Control | RawInputModifiers.Alt);
            Check(buttons[0].IsFocused, "Ctrl+Alt+G must not cycle desktop matches.");
            host.KeyTextInput(".bin");
            Press(Key.G, PhysicalKey.G, RawInputModifiers.Control);
            Check(buttons[1].IsFocused && icon.IsDesktopSelected && second.IsDesktopSelected,
                presentation.Descriptor.Id + ": Ctrl+G preserves the marquee.");
            Press(Key.G, PhysicalKey.G, RawInputModifiers.Control | RawInputModifiers.Shift);
            Check(buttons[0].IsFocused && icon.IsDesktopSelected && second.IsDesktopSelected,
                presentation.Descriptor.Id + ": Ctrl+Shift+G returns without changing selection.");
            Press(Key.F3, PhysicalKey.F3, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            CheckIconFocus(buttons[1], true);
            Check(buttons[1].IsFocused && icon.IsDesktopSelected && second.IsDesktopSelected,
                presentation.Descriptor.Id + ": name lookup from the wallpaper preserves the complete marquee.");
            var center = buttons[0].TranslatePoint(new Point(45, 40), host)!.Value;
            host.MouseDown(center, MouseButton.Left, RawInputModifiers.Control);
            host.MouseUp(center, MouseButton.Left, RawInputModifiers.Control);
            Check(!icon.IsDesktopSelected && second.IsDesktopSelected, presentation.Descriptor.Id + ": Ctrl-click toggles only the pointed icon.");
            buttons[1].Focus();
            host.KeyTextInput("A.B");
            Dispatcher.UIThread.RunJobs();
            CheckIconFocus(buttons[0], false);
            Check(buttons[0].IsFocused && !icon.IsDesktopSelected && second.IsDesktopSelected,
                presentation.Descriptor.Id + ": typing an icon name moves focus without changing the selection.");
            host.KeyTextInput("missing");
            Check(buttons[0].IsFocused, "An unmatched desktop query leaves focus in place.");
            void Shortcut(Key key, PhysicalKey physical)
            {
                host.KeyPress(key, RawInputModifiers.Control, physical, null);
                host.KeyRelease(key, RawInputModifiers.Control, physical, null);
                Dispatcher.UIThread.RunJobs();
            }
            buttons[0].Focus();
            host.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            host.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            Dispatcher.UIThread.RunJobs();
            Check(buttons[1].ContextMenu!.IsOpen && !buttons[0].ContextMenu!.IsOpen &&
                !icon.IsDesktopSelected && second.IsDesktopSelected, "Shift+F10 targets the selection, not Ctrl focus.");
            var keyboardMenu = buttons[1].ContextMenu!;
            var hints = keyboardMenu.Items.OfType<MenuItem>().Select(item => item.InputGesture).ToArray();
            Check(new[] { "Ctrl+C", "Ctrl+X", "Delete", "F2", "Alt+Enter" }.All(key =>
                hints.Contains(KeyGesture.Parse(key))), "A file menu advertises clipboard, rename, delete and properties shortcuts.");
            var available = keyboardMenu.Items.OfType<MenuItem>().Where(item => item.IsEffectivelyEnabled && item.IsVisible).ToArray();
            Check(available.Length >= 2 && available[0].IsFocused, $"Shift+F10 focuses the first available command. Count {available.Length}, focus {host.FocusManager?.GetFocusedElement()}");
            host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Dispatcher.UIThread.RunJobs();
            Check(available[1].IsFocused, "Down moves to the next available command.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Check(!keyboardMenu.IsOpen && buttons[0].IsFocused && second.IsDesktopSelected && !icon.IsDesktopSelected,
                "Escape restores the original focus and keeps the selection.");
            host.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
            var openedOnPress = keyboardMenu.IsOpen;
            host.KeyRelease(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
            Dispatcher.UIThread.RunJobs();
            Check(keyboardMenu.IsOpen && !buttons[0].ContextMenu!.IsOpen && second.IsDesktopSelected &&
                keyboardMenu.Items.OfType<MenuItem>().First(item => item.IsEffectivelyEnabled && item.IsVisible).IsFocused,
                $"The menu key targets the selection and focuses its first command. down={openedOnPress}, open={keyboardMenu.IsOpen}, other={buttons[0].ContextMenu!.IsOpen}, selected={second.IsDesktopSelected}, focus={host.FocusManager?.GetFocusedElement()}");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Check(buttons[0].IsFocused && !keyboardMenu.IsOpen, "Escape after the menu key restores independent focus.");
            var renameTargets = new List<FileSystemEntryDto>();
            var deletePrompts = 0;
            shell.RequestDesktopRenameAsync = file => { renameTargets.Add(file); return Task.FromResult<string?>(null); };
            shell.RequestDesktopConfirmAsync = (_, _, _) => { deletePrompts++; return Task.FromResult(false); };
            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers)
            {
                host.KeyPress(key, modifiers, physical, null);
                host.KeyRelease(key, modifiers, physical, null);
                Dispatcher.UIThread.RunJobs();
            }
            published = null;
            var folderPrompts = 0;
            shell.RequestDesktopFolderNameAsync = _ => { folderPrompts++; return Task.FromResult<string?>(null); };
            authenticated = true;
            Press(Key.N, PhysicalKey.N, RawInputModifiers.Control);
            Press(Key.N, PhysicalKey.N, RawInputModifiers.Control | RawInputModifiers.Shift);
            Check(folderPrompts == 1, "Ctrl+Shift+N opens the desktop folder prompt once.");
            Press(Key.F2, PhysicalKey.F2, RawInputModifiers.Control);
            Press(Key.Delete, PhysicalKey.Delete, RawInputModifiers.Shift);
            Press(Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
            Press(Key.X, PhysicalKey.X, RawInputModifiers.Control | RawInputModifiers.Alt);
            Press(Key.A, PhysicalKey.A, RawInputModifiers.Control | RawInputModifiers.Shift);
            Check(renameTargets.Count == 0 && deletePrompts == 0 && published is null &&
                !icon.IsDesktopSelected && second.IsDesktopSelected, "Extra modifiers do not invoke desktop file shortcuts.");
            Press(Key.F2, PhysicalKey.F2, RawInputModifiers.None);
            Press(Key.Delete, PhysicalKey.Delete, RawInputModifiers.None);
            authenticated = false;
            Check(renameTargets.SequenceEqual([second.Entry]) && deletePrompts == 1,
                "Plain F2 and Delete target the selection once even when focus moved.");
            published = null;
            Shortcut(Key.C, PhysicalKey.C);
            Check(published?.Single() == second.Entry && clipboard.Operation == RemoteFileClipboardOperation.Copy,
                presentation.Descriptor.Id + ": Ctrl+C copies the selection even when focus is on an unselected file.");
            published = null;
            Shortcut(Key.X, PhysicalKey.X);
            Check(published?.Single() == second.Entry && clipboard.Operation == RemoteFileClipboardOperation.Cut,
                presentation.Descriptor.Id + ": Ctrl+X cuts the selection without including the focused file.");
            Shortcut(Key.Space, PhysicalKey.Space);
            Check(icon.IsDesktopSelected && second.IsDesktopSelected, "Ctrl+Space adds the focused icon.");
            Shortcut(Key.End, PhysicalKey.End);
            Check(buttons[1].IsFocused && icon.IsDesktopSelected && second.IsDesktopSelected,
                "Ctrl+End moves focus without changing the selection.");
            Shortcut(Key.Space, PhysicalKey.Space);
            Check(icon.IsDesktopSelected && !second.IsDesktopSelected, "Ctrl+Space removes only the focused icon.");
            Shortcut(Key.Up, PhysicalKey.ArrowUp);
            Check(buttons[0].IsFocused && icon.IsDesktopSelected && !second.IsDesktopSelected,
                "Ctrl+Up moves focus independently of the selection.");
            host.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
            host.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
            Check(icon.IsDesktopSelected && second.IsDesktopSelected, presentation.Descriptor.Id + ": Ctrl+A selects every desktop entry.");
            host.KeyPress(Key.Escape, RawInputModifiers.Control, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.Control, PhysicalKey.Escape, null);
            Check(icon.IsDesktopSelected && second.IsDesktopSelected, presentation.Descriptor.Id + ": Ctrl+Escape preserves desktop selection.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Check(!icon.IsDesktopSelected && !second.IsDesktopSelected, presentation.Descriptor.Id + ": Escape clears desktop selection.");
            published = null;
            Shortcut(Key.C, PhysicalKey.C);
            Shortcut(Key.X, PhysicalKey.X);
            Check(published is null, "An empty selection cannot publish the focused file.");
            shell.DesktopItems.Add(folder);
            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var folderButton = presentation.View.GetVisualDescendants().OfType<Button>()
                .Single(b => ReferenceEquals(b.DataContext, folder));
            shell.SetDesktopSelection([folder]);
            buttons[0].Focus();
            target = null;
            Shortcut(Key.V, PhysicalKey.V);
            Check(target == folder.Entry.Path, "Paste targets the sole selected folder even when a file has focus.");
            propertiesRequests = [];
            for (var i = 0; i < 2; i++)
            {
                host.MouseDown(center, MouseButton.Left, RawInputModifiers.Alt);
                host.MouseUp(center, MouseButton.Left, RawInputModifiers.Alt);
            }
            Dispatcher.UIThread.RunJobs();
            Check(propertiesRequests.SequenceEqual([icon.Entry.Path]), "Alt+double-click inspects the clicked file once.");
            propertiesRequests.Clear();
            shell.SetDesktopSelection([folder]);
            var previousErrors = errors;
            void Properties()
            {
                host.KeyPress(Key.Enter, RawInputModifiers.Alt, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.Alt, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
            }
            Properties();
            Check(propertiesRequests.SequenceEqual([folder.Entry.Path]) && errors == previousErrors + 1 &&
                  message == LocalizedText.Get("shell.desktop.missing"), "Alt+Enter checks the selected folder and reports a missing item.");
            folderButton.Focus();
            foreach (var selection in new object[][] { [icon, folder], [icon], [] })
            {
                shell.SetDesktopSelection(selection);
                Properties();
                target = null;
                Shortcut(Key.V, PhysicalKey.V);
                Check(target == "/desktop", "A focused folder cannot redirect paste without an exclusive selection.");
            }
            Check(propertiesRequests.SequenceEqual([folder.Entry.Path, icon.Entry.Path]),
                "Alt+Enter ignores empty and multiple selections and follows single-file selection.");
            var corner = buttons[0].TranslatePoint(new Point(-5, -5), host)!.Value;
            host.MouseDown(corner, MouseButton.Left);
            host.MouseMove(center);
            host.MouseUp(center, MouseButton.Left);
            Properties();
            Check(propertiesRequests.SequenceEqual([folder.Entry.Path, icon.Entry.Path, icon.Entry.Path]),
                "Alt+Enter reads properties immediately after a single-file marquee.");
            host.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            host.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            Dispatcher.UIThread.RunJobs();
            Check(buttons[0].ContextMenu!.IsOpen, "Shift+F10 targets the marquee selection from the wallpaper.");
            buttons[0].ContextMenu!.Close();
            Dispatcher.UIThread.RunJobs();
            host.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
            host.KeyRelease(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
            Dispatcher.UIThread.RunJobs();
            Check(buttons[0].ContextMenu!.IsOpen, "The menu key targets the marquee selection from the wallpaper.");
            buttons[0].ContextMenu!.Close();
            shell.SetDesktopSelection([folder]);
            shell.AreDesktopIconsVisible = false;
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(!folder.IsDesktopSelected, "Hiding desktop icons clears the selected paste destination.");
            shell.SetDesktopSelection([folder]);
            Check(!folder.IsDesktopSelected, "A late selection cannot target hidden icons.");
            var wallpaper = presentation.View.GetVisualDescendants().OfType<Border>()
                .First(border => border.Focusable && border.ContextMenu != null && border.IsEffectivelyVisible);
            Check(wallpaper.Focus(), "The wallpaper remains focusable while icons are hidden.");
            published = null;
            Shortcut(Key.A, PhysicalKey.A);
            Shortcut(Key.C, PhysicalKey.C);
            Shortcut(Key.X, PhysicalKey.X);
            Check(published is null && !shell.DesktopItems.Any(DesktopShellViewModel.IsDesktopItemSelected),
                "Hidden desktop entries cannot be selected, copied or cut.");
            target = null;
            Shortcut(Key.V, PhysicalKey.V);
            Check(target == "/desktop", "Hidden folders do not redirect wallpaper paste.");
            shell.AreDesktopIconsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Check(!folder.IsDesktopSelected, "Showing icons does not revive an old selection.");
            propertiesRequests = null;
            shell.DesktopItems.Remove(folder);
            host.Close();
            await presentation.DisposeAsync();
            shell.ClearDesktopSelectionCommand.Execute(null);
        }
        var errorsBeforePaste = errors;
        await Windows11DesktopChecks.RunAsync();
        InstallerIconChecks.Run();
        await shell.PasteDesktopCommand.ExecuteAsync(null);
        Check(target == "/desktop" && pasted?.Single() == hostSource && remoteCalls == 0,
            "A Windows file selection pastes to the desktop through the shared transfer pipeline.");
        await shell.PasteDesktopCommand.ExecuteAsync(folder);
        Check(target == "/desktop/folder", "Desktop folder paste captures the selected folder as its destination.");
        shell.ReadHostFileClipboardAsync = () => Task.FromResult(new HostFileClipboardSnapshot(false, []));
        await shell.PasteDesktopCommand.ExecuteAsync(null);
        Check(remoteCalls == 0, "A newer Windows text clipboard cannot revive a stale desktop file selection.");
        clipboard.Set([entry], RemoteFileClipboardOperation.Copy);
        shell.ReadHostFileClipboardAsync = () => Task.FromResult(new HostFileClipboardSnapshot(true, []));
        await shell.PasteDesktopCommand.ExecuteAsync(null);
        Check(errors == errorsBeforePaste + 1 && title == LocalizedText.Get("common.paste") && message == LocalizedText.Get("shell.desktop.paste_failed"), "Remote paste reports one failure.");
        Check(remoteCalls == 1, "The active remote file clipboard still routes desktop paste to server-side copy.");
        var replacement = entry with { Name = "new.bin", Path = "/other/new.bin" };
        var requests = new List<(string Method, string Source)>();
        shell.ReadHostFileClipboardAsync = () =>
        {
            clipboard.Set([replacement], RemoteFileClipboardOperation.Cut);
            return Task.FromResult(new HostFileClipboardSnapshot(true, []));
        };
        ((DesktopClipboardProxy)(object)files).Handler = (method, args) =>
        {
            requests.Add((method.Name, (string)args![0]!));
            if (requests.Count == 1) clipboard.Set([replacement], RemoteFileClipboardOperation.Cut);
            return Task.FromResult(entry);
        };
        await shell.PasteDesktopCommand.ExecuteAsync(folder);
        Check(requests.Count == 0, "Replacing the clipboard during host inspection cancels stale paste.");
        shell.ReadHostFileClipboardAsync = () => Task.FromResult(new HostFileClipboardSnapshot(true, []));
        clipboard.Set([entry, second.Entry], RemoteFileClipboardOperation.Copy);
        var beforeTransfer = errors;
        await shell.PasteDesktopCommand.ExecuteAsync(folder);
        Check(requests.SequenceEqual([(nameof(IExplorerClient.CopyAsync), entry.Path), (nameof(IExplorerClient.CopyAsync), second.Entry.Path)])
            && clipboard.Entries.Single() == replacement && clipboard.Operation == RemoteFileClipboardOperation.Cut && errors == beforeTransfer,
            "A newer cut cannot redirect an in-flight copy to move or be cleared by its completion.");

        requests.Clear();
        ((DesktopClipboardProxy)(object)files).Handler = (method, args) =>
        {
            requests.Add((method.Name, (string)args![0]!));
            return requests.Count == 2 ? Task.FromException<FileSystemEntryDto>(new IOException("Move failed")) : Task.FromResult(entry);
        };
        clipboard.Set([entry, second.Entry, replacement], RemoteFileClipboardOperation.Cut);
        await shell.PasteDesktopCommand.ExecuteAsync(folder);
        Check(requests.Count == 2 && requests.All(request => request.Method == nameof(IExplorerClient.MoveAsync))
            && clipboard.Entries.SequenceEqual([second.Entry, replacement]) && errors == beforeTransfer + 1,
            "A failed move retains the failed and untouched cut items without retrying confirmed moves.");
        await shell.PasteDesktopCommand.ExecuteAsync(folder);
        Check(requests.Skip(2).Select(request => request.Source).SequenceEqual([second.Entry.Path, replacement.Path])
            && !clipboard.HasEntries && errors == beforeTransfer + 1, "Successful retry clears only the remaining cut selection.");
        var destinations = new List<string>();
        var reads = 0;
        ((DesktopClipboardProxy)(object)files).Handler = (method, args) =>
        {
            if (method.Name == nameof(IExplorerClient.GetDirectoryAsync))
            {
                reads++;
                var path = (string)args![0]!;
                return Task.FromResult(new DirectoryDto(path, "folder", FileSystemEntryType.Directory,
                    [folder.Entry with { Name = "Project.v2 (2)" }],
                    [new FileEntryDto(path + "/.env (2)", ".env (2)", null, 0, null, null, null, true, false, "")], null, null));
            }
            if (method.Name != nameof(IExplorerClient.CopyAsync)) throw new Exception(method.Name);
            destinations.Add((string)args![1]!);
            return Task.FromResult(entry);
        };
        clipboard.Set([
            entry with { Name = ".env", Path = "/desktop/folder/.env" },
            folder.Entry with { Name = "project.v2", Path = "/desktop/folder/project.v2" },
            entry with { Name = "a.bin", Path = "/desktop/Folder/a.bin" },
            entry with { Name = "archive.tar.gz", Path = "/desktop/folder/archive.tar.gz" }
        ], RemoteFileClipboardOperation.Copy);
        await shell.PasteDesktopCommand.ExecuteAsync(folder);
        Check(reads == 1 && destinations.SequenceEqual(["/desktop/folder/.env (3)", "/desktop/folder/project.v2 (2)",
            "/desktop/folder/a.bin", "/desktop/folder/archive.tar (2).gz"]),
            "One remote listing handles hidden collisions, dotted folders, POSIX case and final file extensions.");
        destinations.Clear();
        var windowsFolder = new DesktopFileEntryViewModel(folder.Entry with { Path = @"C:\Desktop\Folder" });
        clipboard.Set([folder.Entry with { Name = "project.v2", Path = "c:/desktop/folder/project.v2" }], RemoteFileClipboardOperation.Copy);
        await shell.PasteDesktopCommand.ExecuteAsync(windowsFolder);
        Check(reads == 2 && destinations.SequenceEqual([@"C:\Desktop\Folder\project.v2 (3)"]) && errors == beforeTransfer + 1,
            "Windows remote paths normalize separators and ignore case for both the source and occupied names.");

        authenticated = true;
        desktopPath.SetValue(shell, "/desktop");
        FileSystemEntryDto? projects = null;
        ((DesktopClipboardProxy)(object)files).Handler = (method, args) =>
        {
            if (method.Name == nameof(IExplorerClient.CreateDirectoryAsync))
            {
                projects = entry with { Path = (string)args![0]!, Name = "Projects", Type = FileSystemEntryType.Directory };
                return Task.FromResult(projects);
            }
            if (method.Name == nameof(IExplorerClient.GetSpecialLocationsAsync))
                return Task.FromResult<IReadOnlyList<SpecialLocationDto>>([new(SpecialFolderKind.Desktop, "Desktop", "/desktop")]);
            if (method.Name == nameof(IExplorerClient.GetDirectoryAsync) && projects is not null)
                return Task.FromResult(new DirectoryDto("/desktop", "Desktop", FileSystemEntryType.Directory, [projects], [], null, null));
            throw new Exception(method.Name);
        };
        shell.RequestDesktopFolderNameAsync = _ => Task.FromResult<string?>("Projects");
        await shell.CreateDesktopFolderCommand.ExecuteAsync(null);
        Check(projects?.Path == "/desktop/Projects" && shell.DesktopFiles.Any(item => item.Entry == projects),
            "Successful folder creation shows the new desktop directory.");
    }
}
public class DesktopClipboardProxy : DispatchProxy
{
    public Func<MethodInfo, object?[]?, object?> Handler = (_, _) => null;
    protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
}

internal sealed class SelectionSurfaces : IShellSurfaceRegistry
{
    public void Clear() { }
    public void Register(ShellSurfaces surfaces) { }
    public void UpdateWorkArea(RelaxKonOS.Core.Primitives.Rect area) { }
}
