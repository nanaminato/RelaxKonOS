using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Core.Applications;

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
                CheckInput(host);
                CheckOpenWith(host);
            }
            Console.WriteLine("PASS: Explorer shared dialogs in three languages.");
        }
        finally
        {
            host.Close();
            settings.Language = original;
        }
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
