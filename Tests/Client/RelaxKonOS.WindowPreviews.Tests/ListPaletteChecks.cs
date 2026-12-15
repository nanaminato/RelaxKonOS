using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Protocol.Desktop;

internal static class ListPaletteChecks
{
    internal static void CheckHighContrastRow(IBrush? selected, IBrush? hover, IBrush? text, IBrush? indicator)
    {
        static Color Solid(IBrush? brush) => brush is ISolidColorBrush solid && solid.Color.A == 255 && solid.Opacity == 1
            ? solid.Color : throw new InvalidOperationException($"Expected an opaque row brush, got {brush}.");
        var fill = Solid(selected);
        var edge = ApplicationReadinessShellChecks.Contrast(fill, Solid(hover));
        var ink = ApplicationReadinessShellChecks.Contrast(fill, Solid(text));
        var rail = ApplicationReadinessShellChecks.Contrast(fill, Solid(indicator));
        if (edge < 3 || ink < 4.5 || rail < 3)
            throw new InvalidOperationException($"Selection {fill}: hover {edge:F2}, text {ink:F2}, indicator {rail:F2}.");
        Console.WriteLine($"PASS: High contrast selection vs hover {edge:F2}:1, text {ink:F2}:1, indicator {rail:F2}:1.");
    }

    internal static void Run(AppearanceService appearance)
    {
        var output = Path.GetFullPath("artifacts/modern-ui/list-states");
        Directory.CreateDirectory(output);
        foreach (var mode in new[] { ThemeKind.Light, ThemeKind.Dark })
        foreach (var contrast in new[] { true, false })
        {
            appearance.SetAccessibility(true, contrast);
            appearance.Apply(mode, null, "relaxkonos.windows-like");
            var tabs = new ListBox
            {
                Classes = { "title-tabs" }, SelectedIndex = 0,
                ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal }),
                ItemsSource = new[] { "Documents", "下载" }.Select(title =>
                    new ListBoxItem { Content = title, Width = 140, Height = 32 }).ToArray()
            };
            var rows = new[] { new ListBoxItem { Content = "自动连接" }, new ListBoxItem { Content = "Workspace" },
                new ListBoxItem { Content = "Unavailable", IsEnabled = false } };
            var list = new ListBox { ItemsSource = rows, SelectedIndex = 0 };
            var panel = new StackPanel { Children = { tabs, list }, Spacing = 12, Margin = new Thickness(12) };
            var surface = new Border { Child = panel };
            var host = new Window { Width = 320, Height = 210, Content = surface };
            host.Show();
            try
            {
                void Pump() { Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); }
                static ContentPresenter Content(ListBoxItem item) => item.GetVisualDescendants()
                    .OfType<ContentPresenter>().Single(part => part.TemplatedParent == item);
                static void Require(bool valid, string state)
                {
                    if (!valid) throw new InvalidOperationException(state);
                }
                surface.Background = (IBrush)panel.FindResource("SurfaceBrush")!;
                Pump();
                var tab = (ListBoxItem)tabs.ContainerFromIndex(0)!;
                tab.Focus(NavigationMethod.Tab);
                Pump();
                Require(Equals(rows[2].GetVisualDescendants().OfType<TextBlock>().Single().Foreground,
                    list.FindResource("TextDisabledBrush")), "Disabled row must use the current palette.");
                var tabFocus = Content(tab).BoxShadow;
                var bounds = rows.Select(row => row.Bounds).ToArray();
                rows[0].Focus(NavigationMethod.Tab);
                host.MouseMove(rows[1].TranslatePoint(new Point(40, 12), host)!.Value);
                Pump();
                if (contrast) CheckHighContrastRow(Content(rows[0]).Background, Content(rows[1]).Background,
                    rows[0].GetVisualDescendants().OfType<TextBlock>().Single().Foreground,
                    new SolidColorBrush(Content(rows[0]).BoxShadow[0].Color));
                using var image = new RenderTargetBitmap(new PixelSize(320, 210));
                image.Render(surface);
                image.Save(Path.Combine(output, $"{mode}-{contrast}.png"));
                Require(tabFocus.Count == 2 && Content(tab).BoxShadow.Count == 1 &&
                    Content(tab).BoxShadow[0].OffsetY < 0, $"Title tab needs an underline and independent focus: {tabFocus}.");
                Require(rows[1].IsPointerOver && Content(rows[1]).BoxShadow.Count == 0 &&
                    Content(rows[0]).BoxShadow.Count == 2, "Hover must not replace the selected row or keyboard outline.");
                host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                Pump();
                Require(list.SelectedIndex == 1 && rows[1].IsFocused && Content(rows[1]).BoxShadow.Count == 2 &&
                    Content(rows[0]).BoxShadow.Count == 0 && bounds.SequenceEqual(rows.Select(row => row.Bounds)),
                    $"Arrow navigation {list.SelectedIndex}, focus={rows[1].IsFocused}, marks={Content(rows[0]).BoxShadow.Count}/{Content(rows[1]).BoxShadow.Count}, stable={bounds.SequenceEqual(rows.Select(row => row.Bounds))}.");
                tab.Focus(NavigationMethod.Tab);
                Pump();
                var rail = Content(rows[1]).BoxShadow;
                Require(rail.Count == 1 && rail[0].OffsetX > 0 &&
                    rail[0].Color == ((ISolidColorBrush)list.FindResource("AccentBrush")!).Color,
                    "The selected row retains its accent after focus leaves.");
                Console.WriteLine($"PASS: {mode} contrast={contrast} list and title tab focus, hover and selection.");
            }
            finally { host.Close(); }
        }
    }
}
