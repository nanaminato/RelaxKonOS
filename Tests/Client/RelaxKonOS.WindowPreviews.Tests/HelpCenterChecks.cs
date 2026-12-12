using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Examples.HelpCenter.Controls;
using RelaxKonOS.Examples.HelpCenter.Services;
using RelaxKonOS.Examples.HelpCenter.Views;

internal static class HelpCenterChecks
{
    public static void Run()
    {
        var model = new HelpCenterViewModel(HelpContentCatalog.Load(), "en-US");
        var view = new HelpCenterView(model);
        var host = new Window { Content = view, Width = 400, Height = 320 };
        host.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var tree = view.GetVisualDescendants().OfType<TreeView>().Single();
            var search = view.GetVisualDescendants().OfType<TextBox>().Single(box => box.PlaceholderText == model.Labels.Search);
            var reader = view.GetVisualDescendants().OfType<MarkdownDocumentView>().Single();
            Check(reader.IsEffectivelyVisible && !tree.IsEffectivelyVisible, "compact reader");
            host.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            Dispatcher.UIThread.RunJobs();
            Check(search.IsFocused && tree.IsEffectivelyVisible, "Ctrl+F opens contents");
            search.Text = "absent";
            Dispatcher.UIThread.RunJobs();
            Check(tree.ItemCount == 0 && view.GetVisualDescendants().OfType<TextBlock>()
                .Any(b => b.IsEffectivelyVisible && b.Text == model.Labels.NoMatches), "empty search");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Check(string.IsNullOrEmpty(search.Text) && search.IsFocused, "Escape clears search");
            search.Text = " UNINSTALL ";
            Dispatcher.UIThread.RunJobs();
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Check(model.CurrentDocument?.Route == "docker/uninstall" && reader.IsEffectivelyVisible, "Enter opens match");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Check(search.Text == " UNINSTALL ", "reading does not clear a hidden filter");
            host.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            Dispatcher.UIThread.RunJobs();
            host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Dispatcher.UIThread.RunJobs();
            Check(tree.IsKeyboardFocusWithin, "Down enters filtered results");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Check(search.IsFocused && string.IsNullOrEmpty(search.Text), "clearing results restores typing focus");
            search.Text = "docker";
            Dispatcher.UIThread.RunJobs();
            for (var step = 0; step < 2; step++)
            {
                host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                Dispatcher.UIThread.RunJobs();
            }
            Check(tree.SelectedItem == tree.Items[1], "Down selects the next matching guide");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Check(reader.IsEffectivelyVisible && model.CurrentDocument == ((HelpTreeNode)tree.Items[1]!).Document,
                "Enter reads the chosen result");
            model.Navigate(new Uri("help://guide/docker/uninstall"));
            model.SelectLanguage("zh-CN");
            Check(model.CurrentDocument?.Title == "卸载 Docker" && model.Labels.Title == "帮助中心", "translated route");
            host.Width = 920;
            Dispatcher.UIThread.RunJobs();
            Check(tree.IsEffectivelyVisible && reader.IsEffectivelyVisible && string.IsNullOrEmpty(search.Text), "wide layout");
            var install = tree.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Text == "安装 Docker");
            var point = install.TranslatePoint(new Point(4, 5), host)!.Value;
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Check(model.CurrentDocument?.Route == "docker/install", "pointer opens guide");
            host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Dispatcher.UIThread.RunJobs();
            host.Width = 400;
            Dispatcher.UIThread.RunJobs();
            Check(tree.IsKeyboardFocusWithin && !reader.IsEffectivelyVisible, "narrow layout preserves contents focus");
            host.Width = 920;
            Dispatcher.UIThread.RunJobs();
            Check(tree.SelectedItem is HelpTreeNode { Document.Route: "docker/uninstall" }
                && model.CurrentDocument?.Route == "docker/install", "arrow previews selection");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Check(model.CurrentDocument?.Route == "docker/uninstall", "Enter opens tree selection");
            search.Text = "卸载";
            Dispatcher.UIThread.RunJobs();
            model.Navigate(new Uri("help://guide/docker/install"));
            Dispatcher.UIThread.RunJobs();
            Check(string.IsNullOrEmpty(search.Text) && tree.SelectedItem is HelpTreeNode { Document.Route: "docker/install" },
                "external navigation clears conflicting filter");
            model.Navigate(new Uri("help://guide/docker/install?lang=ja-JP"));
            Dispatcher.UIThread.RunJobs();
            Check(tree.SelectedItem is HelpTreeNode { Document.Route: "docker/install" } &&
                search.PlaceholderText == "ガイドを検索", "deep link selection");
            model.Navigate(new Uri("help://guide/absent"));
            Check(model.Status == "ガイドが見つかりません", "localized missing guide");
        }
        finally { host.Close(); }
    }

    private static void Check(bool passed, string name)
    {
        if (!passed) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }
}
