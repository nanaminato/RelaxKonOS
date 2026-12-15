using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.WindowManager;
using WindowManagerService = RelaxKonOS.WindowManager.WindowManager;

internal static class ExplorerDialogChecks
{
    public static void Run(ShellSettings settings)
    {
        var original = settings.Language;
        var host = new Window { Width = 320, Height = 180 };
        try
        {
            host.Show();
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
                CheckConfirmation(host);
                CheckDelete(host, culture);
                CheckInput(host);
                CheckOpenWith(host);
                CheckProperties(host);
            }
            CheckPropertyGuards();
            Console.WriteLine("PASS: Explorer shared dialogs in three languages.");
        }
        finally
        {
            host.Close();
            settings.Language = original;
        }
    }

    private static void CheckProperties(Window host)
    {
        var name = new string('W', 180);
        var entry = new FilePropertiesDto("/project/" + name, name, FileSystemEntryType.Directory,
            null, null, null, null, "0755", "Directory", 493, 0, 0);
        var model = new FilePropertiesDialogViewModel(entry, (_, _) => Task.FromResult(entry),
            () => { }, (_, _, _) => Task.FromResult(entry));
        var view = new FilePropertiesDialogView { DataContext = model };
        host.Content = view;
        var body = view.FindControl<ScrollViewer>("Body")!;
        foreach (var width in new[] { 320, 720, 320 })
        {
            host.Width = width;
            host.Height = width == 320 ? 240 : 620;
            Dispatcher.UIThread.RunJobs();
            Check(view.FindControl<UniformGrid>("Metadata")!.Columns == (width == 320 ? 1 : 2) &&
                  view.FindControl<UniformGrid>("Rights")!.Columns == (width == 320 ? 1 : 3) &&
                  body.Extent.Width <= body.Viewport.Width + 1 && body.Extent.Height > body.Viewport.Height &&
                  Fits(view.FindControl<Button>("CloseAction")!, view), "Properties layout at " + width);
        }
        var warning = view.FindControl<TextBlock>("RecursiveWarning")!;
        Check(!warning.IsEffectivelyVisible, "Hide inactive recursion warning");
        model.RecursivePermissions = true;
        var octal = view.FindControl<TextBox>("Octal")!;
        octal.Text = "888";
        Dispatcher.UIThread.RunJobs();
        Check(warning.IsEffectivelyVisible && model.HasPermissionOctalError &&
              !model.SavePermissionsCommand.CanExecute(null), "Invalid recursive permissions");
        octal.Text = "700";
        Dispatcher.UIThread.RunJobs();
        Check(!model.GroupRead && model.SavePermissionsCommand.CanExecute(null), "Corrected permissions");
        host.Height = 180;
    }

    private static void CheckDelete(Window host, string culture)
    {
        var paths = Enumerable.Range(1, 120).Select(i => $"/data/{i}/same.txt").ToArray();
        paths[1] = "/data/" + new string('x', 120) + "/same.txt";
        var answers = new List<bool>();
        var view = new DeleteConfirmationView(paths, answers.Add);
        host.Content = view;
        void Pump() { Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); }
        Pump();
        var cancel = view.FindControl<Button>("Cancel")!;
        var delete = view.FindControl<Button>("Delete")!;
        var scroll = view.FindControl<ScrollViewer>("PathScroll")!;
        var rows = view.FindControl<ItemsControl>("Paths")!;
        Check(cancel.IsFocused && Fits(cancel, view) && Fits(delete, view) && delete.Classes.Contains("danger"),
            "Permanent deletion starts on Cancel with both actions visible.");
        Check(rows.ItemCount == paths.Length && scroll.Viewport.Height >= 24 && scroll.Extent.Width <= scroll.Viewport.Width + 1,
            "All selected paths are available without horizontal scrolling.");
        using var frame = host.CaptureRenderedFrame()!;
        var output = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa"));
        frame.Save(Path.Combine(output.FullName, $"delete-{culture}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        host.KeyPress(Key.End, default, PhysicalKey.End, null);
        host.KeyRelease(Key.End, default, PhysicalKey.End, null);
        Pump();
        Check(rows.GetVisualDescendants().OfType<TextBlock>().Any(item => item.Text == paths[^1]) &&
            scroll.Offset.Y > 0 && cancel.IsFocused && answers.Count == 0, "End reveals the last path without confirming.");
        PressEnter(host);
        delete.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(answers.SequenceEqual([false]), "A late activation cannot reverse cancellation.");
    }

    private static void CheckConfirmation(Window host)
    {
        bool? decision = null;
        var view = new ConfirmDialogView { DataContext = new ConfirmDialogViewModel(new string('x', 2000), value => decision = value) };
        host.Content = view;
        Dispatcher.UIThread.RunJobs();
        var cancel = view.FindControl<Button>("Cancel")!;
        var confirm = view.FindControl<Button>("Confirm")!;
        var scroll = view.FindControl<ScrollViewer>("MessageScroll")!;
        Check(scroll.Extent.Height > scroll.Viewport.Height && Fits(cancel, view) && Fits(confirm, view),
            "The message scrolls independently of the action buttons.");
        Check(cancel.IsFocused, "Confirmation starts on the safe action.");
        PressEnter(host);
        Check(decision == false, "Enter cannot accidentally confirm a destructive operation.");
        confirm.Focus();
        PressEnter(host);
        Check(decision == true, "Explicit confirmation succeeds.");
        view = new ConfirmDialogView { DataContext = new ConfirmDialogViewModel("Done", _ => { }, showCancel: false) };
        host.Content = view;
        Dispatcher.UIThread.RunJobs();
        Check(!view.FindControl<Button>("Cancel")!.IsVisible && view.FindControl<Button>("Confirm")!.IsFocused,
            "Informational messages have one dismissal action.");
    }

    private static void CheckInput(Window host)
    {
        var calls = new List<string?>();
        var model = new TextInputDialogViewModel("Name", "original", calls.Add,
            validate: name => name.Contains('/') ? "Invalid name" : null);
        var view = new TextInputDialogView { DataContext = model };
        host.Content = view;
        Dispatcher.UIThread.RunJobs();
        var input = view.FindControl<TextBox>("InputBox")!;
        var confirm = view.FindControl<Button>("Confirm")!;
        Check(input.IsFocused && input.SelectedText == "original", "Input starts selected for direct replacement.");
        input.Text = "   ";
        Dispatcher.UIThread.RunJobs();
        Check(!confirm.IsEffectivelyEnabled, "Whitespace alone cannot submit.");
        input.Text = "a/b";
        PressEnter(host);
        Check(calls.Count == 0 && input.Text == "a/b" && model.ErrorMessage == "Invalid name" &&
            view.FindControl<TextBlock>("Problem")!.IsEffectivelyVisible && Fits(confirm, view),
            "Enter validates without losing the draft or hiding actions.");
        input.Text = "corrected";
        Dispatcher.UIThread.RunJobs();
        Check(model.ErrorMessage is null, "Editing clears obsolete validation feedback.");
        PressEnter(host);
        Check(calls.SequenceEqual(["corrected"]), "Enter submits exactly one corrected value.");

        foreach (var (name, type, expected) in new[]
        {
            ("archive.tar.gz", FileSystemEntryType.File, "archive.tar"),
            (".profile", FileSystemEntryType.File, ".profile"),
            ("project.v2", FileSystemEntryType.Directory, "project.v2")
        })
        {
            var entry = new FileSystemEntryDto("/desktop/" + name, name, 0, type, null, null, null, false, false, null);
            calls.Clear();
            model = TextInputDialogViewModel.ForRename(entry, calls.Add);
            host.Content = view = new TextInputDialogView { DataContext = model };
            Dispatcher.UIThread.RunJobs();
            input = view.FindControl<TextBox>("InputBox")!;
            Check(input.IsFocused && input.SelectedText == expected, $"Rename selects {expected} in {name}.");
            input.Text = "../invalid";
            PressEnter(host);
            Check(input.IsFocused && input.Text == "../invalid" && calls.Count == 0 && !string.IsNullOrEmpty(model.ErrorMessage),
                "Invalid rename keeps the draft and focus without submitting.");
            input.Text = "valid:posix";
            PressEnter(host);
            Check(calls.SequenceEqual(["valid:posix"]), "Corrected POSIX name submits once.");
            calls.Clear();
            model = TextInputDialogViewModel.ForRename(entry with { Path = @"C:\Desktop\" + name }, calls.Add);
            model.Input = "CON.txt";
            model.ConfirmCommand.Execute(null);
            Check(calls.Count == 0 && !string.IsNullOrEmpty(model.ErrorMessage), "Windows rename rejects reserved names.");
        }
    }

    private static void CheckOpenWith(Window host)
    {
        host.Height = 260;
        var calls = new List<OpenWithChoice?>();
        ApplicationInfo[] apps = [new(new AppId("first"), "First"), new(new AppId("second"), new string('x', 180))];
        var vm = new OpenWithDialogViewModel(apps, ".txt", calls.Add);
        var view = new OpenWithDialogView { DataContext = vm };
        host.Content = view;
        Dispatcher.UIThread.RunJobs();
        var list = view.FindControl<ListBox>("Choices")!;
        var useDefault = view.FindControl<CheckBox>("UseDefault")!;
        Check(list.IsKeyboardFocusWithin && list.Bounds.Height >= 60 && vm.DefaultLabel.Contains(".txt") &&
            Fits(useDefault, view) && Fits(view.FindControl<Button>("Open")!, view),
            "Open With focuses the list and shows the extension and actions.");
        host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        useDefault.IsChecked = true;
        PressEnter(host);
        Check(calls.Count == 1 && calls[0] == new OpenWithChoice("second", true),
            "Down and Enter open the selected application once with the requested association.");
        var first = list.ContainerFromIndex(0)!;
        var point = first.TranslatePoint(new Point(20, first.Bounds.Height / 2), host)!.Value;
        for (var click = 0; click < 2; click++)
        {
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        Check(calls.Count == 2 && calls.Last() == new OpenWithChoice("first", true),
            "Double click opens the clicked row exactly once.");
        vm = new OpenWithDialogViewModel(apps, "", calls.Add) { SetAsDefault = true };
        view.DataContext = vm;
        Dispatcher.UIThread.RunJobs();
        Check(!useDefault.IsVisible, "Files without extensions have no default association action.");
        vm.OpenCommand.Execute(null);
        Check(calls.Last() is { SetAsDefault: false }, "No default is persisted without an extension.");
        vm.SelectedApplication = null;
        Check(!vm.OpenCommand.CanExecute(null), "Opening requires a selection.");
        host.Height = 180;
    }

    private static void CheckPropertyGuards()
    {
        var manager = new WindowManagerService();
        manager.Attach(new Canvas { Width = 1000, Height = 700 });
        var owner = manager.Create(new WindowCreateOptions(new AppId("test.explorer"), "Files", new TextBlock(),
            new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 520)));
        foreach (var desktop in new[] { false, true })
        {
            var entry = new FilePropertiesDto("/file", "file", FileSystemEntryType.File, 42, null, null, null, "0644", "", 420, 0, 0);
            var write = new TaskCompletionSource<FilePropertiesDto>();
            Control Create(ModalDialog<bool> dialog) => FilePropertiesDialogView.Create(dialog,
                new FilePropertiesDialogViewModel(entry, (_, _) => write.Task, dialog.Cancel, null));
            var result = desktop
                ? manager.ShowShellDialogAsync<bool>("Properties", Create, new RelaxKonOS.Core.Primitives.Size(720, 620))
                : manager.ShowDialogAsync<bool>(owner, "Properties", Create);
            var window = manager.Windows.Last();
            var vm = (FilePropertiesDialogViewModel)((Control)window.View.Content!).DataContext!;
            vm.PermissionOctalInput = "600";
            vm.CloseCommand.Execute(null);
            var confirmation = (ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!;
            confirmation.NoCommand.Execute(null);
            Check(SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return manager.Windows.Count == 2; }, 2000) &&
                vm.PermissionOctalInput == "600" && !result.IsCompleted, "Keep editing retains the permission draft.");
            var save = vm.SavePermissionsCommand.ExecuteAsync(null);
            manager.Close(window);
            Check(!result.IsCompleted && manager.Windows.Count == 2, "Chrome cannot close a pending properties write.");
            write.SetResult(entry with { UnixMode = 384 });
            Check(SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return save.IsCompletedSuccessfully; }, 2000),
                "Permission update completes.");
            manager.Close(window);
            Check(SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return result.IsCompleted && manager.Windows.Count == 1; }, 2000),
                "Saved properties close without a discard prompt.");
        }
        manager.Close(owner);
    }

    private static void PressEnter(Window host)
    {
        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static bool Fits(Control action, Control view) =>
        action.TranslatePoint(default, view) is { } p && p.X >= 0 && p.Y >= 0 &&
        action.Bounds.Width > 0 && p.X + action.Bounds.Width <= view.Bounds.Width + 1 &&
        p.Y + action.Bounds.Height <= view.Bounds.Height + 1;

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
