using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Protocol.Desktop;

internal static class ComboBoxPaletteChecks
{
    internal static void Run(AppearanceService appearance)
    {
        foreach (var mode in new[] { ThemeKind.Light, ThemeKind.Dark })
        foreach (var contrast in new[] { true, false })
        {
            appearance.SetAccessibility(true, contrast);
            appearance.Apply(mode, null, "relaxkonos.windows-like");
            var rows = new[] { new ComboBoxItem { Content = "跟随系统" }, new ComboBoxItem { Content = "Windows" },
                new ComboBoxItem { Content = "Unavailable", IsEnabled = false } };
            var picker = new ComboBox { ItemsSource = rows, SelectedIndex = 1, Width = 240 };
            var locked = new ComboBox { ItemsSource = new[] { "Unavailable" }, SelectedIndex = 0, Width = 240, IsEnabled = false };
            var panel = new StackPanel { Children = { picker, locked }, Spacing = 12 };
            var host = new Window { Width = 360, Height = 320, Content = panel };
            host.Show();
            try
            {
                void Pump() { Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); }
                void Capture(Control control, string state)
                {
                    var output = Path.GetFullPath("artifacts/modern-ui/combobox");
                    Directory.CreateDirectory(output);
                    using var image = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(control.Bounds.Width),
                        (int)Math.Ceiling(control.Bounds.Height)));
                    image.Render(control);
                    image.Save(Path.Combine(output, $"{mode}-{contrast}-{state}.png"));
                }
                panel.Background = (IBrush)picker.FindResource("SurfaceBrush")!;
                picker.Focus(NavigationMethod.Tab);
                Pump();
                Capture(panel, "closed");
                Expect(picker.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Windows").Foreground,
                    "TextPrimaryBrush");
                Expect(locked.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Unavailable").Foreground,
                    "TextDisabledBrush");
                picker.IsDropDownOpen = true;
                Pump();
                var popup = rows[1].GetVisualAncestors().OfType<Border>().First(b => b.Background != null);
                Capture(popup, "open");
                foreach (var row in rows)
                {
                    var text = row.GetVisualDescendants().OfType<TextBlock>().First();
                    var key = !row.IsEnabled ? "TextDisabledBrush" : row.IsSelected ? "SelectionForegroundBrush" : "TextPrimaryBrush";
                    Expect(text.Foreground, key);
                    var presenter = row.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                        .First(part => part.TemplatedParent == row);
                    if (presenter.BorderThickness != new Thickness(3, 0, 0, 0))
                        throw new InvalidOperationException("Selection rail must reserve equal space for each row.");
                    if (row.IsSelected)
                    {
                        Expect(presenter.Background, "SelectionBackgroundBrush");
                        if (contrast) ListPaletteChecks.CheckHighContrastRow(presenter.Background,
                            (IBrush)picker.FindResource("SurfaceHoverBrush")!, text.Foreground, presenter.BorderBrush);
                        Expect(presenter.BorderBrush, "AccentBrush");
                    }
                }
                Expect(popup.Background, "SurfaceRaisedBrush");
                void Expect(IBrush? actual, string key)
                {
                    var expected = (ISolidColorBrush)picker.FindResource(key)!;
                    if (actual is not ISolidColorBrush solid || solid.Color != expected.Color)
                        throw new InvalidOperationException($"{mode} contrast={contrast} expected {key} {expected}, got {actual}.");
                }
                if (!picker.IsDropDownOpen || picker.SelectedIndex != 1)
                    throw new InvalidOperationException("Opening the picker changed the selection.");
                void Press(Key key, PhysicalKey physical)
                {
                    host.KeyPress(key, RawInputModifiers.None, physical, null);
                    host.KeyRelease(key, RawInputModifiers.None, physical, null);
                    Pump();
                }
                Press(Key.Escape, PhysicalKey.Escape);
                if (picker.IsDropDownOpen || !picker.IsFocused || picker.SelectedIndex != 1)
                    throw new InvalidOperationException("Escape must return to the unchanged picker.");
                Press(Key.Up, PhysicalKey.ArrowUp);
                if (picker.SelectedIndex != 0)
                    throw new InvalidOperationException("The focused picker must accept keyboard selection.");
                picker.IsDropDownOpen = true;
                Pump();
                Expect(rows[0].BorderBrush, "AccentBrush");
                if (rows[1].IsSelected || rows[1].BorderBrush is not ISolidColorBrush old || old.Color.A != 0)
                    throw new InvalidOperationException("The old selection must lose its accent rail.");
                picker.IsDropDownOpen = false;
                Console.WriteLine($"PASS: {mode} contrast={contrast} popup, disabled row, Escape and keyboard selection.");
            }
            finally { host.Close(); }
        }
    }
}
