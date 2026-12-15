using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Protocol.Desktop;

internal static class GridPaletteChecks
{
    private sealed record Entry(string Name, string Status);

    internal static void Run(AppearanceService appearance)
    {
        var output = Path.GetFullPath("artifacts/modern-ui/grid-states");
        Directory.CreateDirectory(output);
        foreach (var mode in new[] { ThemeKind.Light, ThemeKind.Dark })
        foreach (var contrast in new[] { true, false })
        {
            appearance.SetAccessibility(true, contrast);
            appearance.Apply(mode, null, "relaxkonos.windows-like");
            var items = new[] { new Entry("文件服务", "Running"), new Entry("Workspace", "Stopped"), new Entry("网络", "Running") };
            var table = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, Classes = { "resource-table" },
                ItemsSource = items, SelectedIndex = 0 };
            table.Columns.Add(new DataGridTextColumn { Header = "名称", Binding = new Binding(nameof(Entry.Name)), Width = new DataGridLength(180) });
            table.Columns.Add(new DataGridTextColumn { Header = "Status", Binding = new Binding(nameof(Entry.Status)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            table.Height = 180;
            var next = new Button { Content = "Refresh" };
            var host = new Window { Width = 360, Height = 232,
                Content = new StackPanel { Children = { table, next } } };
            host.Show();
            try
            {
                void Pump() { Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); }
                table.Focus(NavigationMethod.Tab);
                Pump();
                var rows = table.GetVisualDescendants().OfType<DataGridRow>().OrderBy(row => row.Bounds.Y).ToArray();
                var point = rows[0].TranslatePoint(new Point(32, 14), host)!.Value;
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Pump();
                host.MouseMove(rows[1].TranslatePoint(new Point(30, 15), host)!.Value);
                Pump();
                using var image = new RenderTargetBitmap(new PixelSize(360, 180));
                image.Render(table);
                image.Save(Path.Combine(output, $"{mode}-{contrast}.png"));
                static Border Frame(DataGridRow row) => row.GetVisualDescendants().OfType<Border>()
                    .Single(part => part.Name == "RowBorder");
                void Verify(int index)
                {
                    var frame = Frame(rows[index]);
                    if (table.SelectedIndex != index || frame.BoxShadow.Count != 1 ||
                        frame.BoxShadow[0].Color != ((ISolidColorBrush)table.FindResource("AccentBrush")!).Color ||
                        !Equals(frame.Background, table.FindResource("SelectionBackgroundBrush")) ||
                        rows.Where((_, i) => i != index).Any(row => Frame(row).BoxShadow.Count != 0))
                        throw new InvalidOperationException($"Incorrect selection after moving to row {index}: {table.SelectedIndex}, {frame.BoxShadow}.");
                    foreach (var row in rows)
                        if (row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Rectangle>()
                            .Any(rect => rect.Name == "BackgroundRectangle" && rect.IsEffectivelyVisible))
                            throw new InvalidOperationException("Fluent overlay obscures the palette.");
                }
                Verify(0);
                if (contrast) ListPaletteChecks.CheckHighContrastRow(Frame(rows[0]).Background, Frame(rows[1]).Background,
                    rows[0].GetVisualDescendants().OfType<TextBlock>().First().Foreground,
                    new SolidColorBrush(Frame(rows[0]).BoxShadow[0].Color));
                if (!rows[1].IsPointerOver || !Equals(Frame(rows[1]).Background, table.FindResource("SurfaceHoverBrush")))
                    throw new InvalidOperationException("Hover must be independent of selection.");
                var bounds = rows.Select(row => row.Bounds).ToArray();
                host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                Pump();
                Verify(1);
                next.Focus(NavigationMethod.Tab);
                Pump();
                Verify(1);
                if (!next.IsFocused || !bounds.SequenceEqual(rows.Select(row => row.Bounds)))
                    throw new InvalidOperationException("Leaving the table displaced its rows.");
                Console.WriteLine($"PASS: {mode} contrast={contrast} table selection, hover and keyboard navigation.");
            }
            finally { host.Close(); }
        }
    }
}
