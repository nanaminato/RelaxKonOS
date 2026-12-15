using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Protocol.Desktop;
using Path = System.IO.Path;

internal static class ChoicePaletteChecks
{
    internal static void Run(AppearanceService appearance)
    {
        var output = Path.GetFullPath("artifacts/modern-ui/choices");
        Directory.CreateDirectory(output);
        foreach (var mode in new[] { ThemeKind.Light, ThemeKind.Dark })
        foreach (var (name, palette) in NativeShellScaleChecks.SamplePalettes(mode)
            .Prepend((Name: "default", Preferences: RelaxKonOS.Protocol.Workspace.AppearancePreferencesDto.Default with { Mode = mode })))
        foreach (var contrast in new[] { true, false })
        {
            appearance.SetAccessibility(true, contrast);
            appearance.Apply(mode, palette, "relaxkonos.windows-like");
            var check = new CheckBox { Content = "自动连接", IsChecked = true };
            var radio = new RadioButton { GroupName = "theme", Content = "Light", IsChecked = true };
            var toggle = new ToggleSwitch { IsChecked = true };
            var panel = new StackPanel { Margin = new Thickness(12), Spacing = 4 };
            void Row(params ToggleButton[] controls)
            {
                var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
                foreach (var control in controls) { control.Width = 124; row.Children.Add(control); }
                panel.Children.Add(row);
            }
            Row(check, radio, toggle);
            Row(new CheckBox { Content = "部分选择", IsThreeState = true, IsChecked = null },
                new RadioButton { GroupName = "theme", Content = "Dark" }, new ToggleSwitch());
            Row(new CheckBox { Content = "未选择" }, new RadioButton { Content = "Disabled", IsEnabled = false },
                new ToggleSwitch { IsEnabled = false });
            Row(new CheckBox { Content = "只读", IsChecked = true, IsEnabled = false },
                new RadioButton { GroupName = "locked", Content = "Locked", IsChecked = true, IsEnabled = false },
                new ToggleSwitch { IsChecked = true, IsEnabled = false });
            var input = new TextBox { Text = "项目 / Project 2026" };
            panel.Children.Add(input);
            var surface = new Border { Child = panel };
            var host = new Window { Width = 424, Height = 244, Content = surface };
            host.Show();
            try
            {
                surface.Background = (IBrush)panel.FindResource("SurfaceBrush")!;
                input.Focus(NavigationMethod.Tab);
                input.SelectionStart = 0;
                input.SelectionEnd = 12;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var selection = ((ISolidColorBrush)input.SelectionBrush!).Color;
                var paper = ((ISolidColorBrush)input.Background!).Color;
                var ink = ((ISolidColorBrush)(input.SelectionForegroundBrush ?? input.Foreground)!).Color;
                var edgeRatio = ApplicationReadinessShellChecks.Contrast(selection, paper);
                var textRatio = ApplicationReadinessShellChecks.Contrast(ink, selection);
                if (!input.IsFocused || input.SelectedText != "项目 / Project" || textRatio < 4.5 || contrast && edgeRatio < 3)
                    throw new InvalidOperationException($"{name} {mode} contrast={contrast}: {input.SelectedText}, ink {ink}, selection {selection}, background {paper}, text {textRatio:F2}, edge {edgeRatio:F2}.");
                Console.WriteLine($"PASS: {name} {mode} contrast={contrast} selected text {textRatio:F2}:1, edge {edgeRatio:F2}:1.");
                foreach (var scale in new[] { 1, 2 })
                {
                    using var image = new RenderTargetBitmap(new PixelSize(424 * scale, 244 * scale),
                        new Vector(96 * scale, 96 * scale));
                    image.Render(surface);
                    image.Save(Path.Combine(output, $"{name}-{mode}-{contrast}-{scale}.png"));
                }

                void Expect(IBrush? actual, string key)
                {
                    var expected = (ISolidColorBrush)panel.FindResource(key)!;
                    if (actual is not ISolidColorBrush solid || solid.Color != expected.Color)
                        throw new InvalidOperationException($"{mode} contrast={contrast}: expected {key} {expected}, got {actual}.");
                }
                foreach (var control in panel.GetVisualDescendants().OfType<ToggleButton>())
                {
                    var enabled = control.IsEnabled;
                    var selected = control.IsChecked != false;
                    var label = enabled ? "TextPrimaryBrush" : "TextDisabledBrush";
                    var fill = enabled ? "AccentBrush" : "TextDisabledBrush";
                    var mark = enabled ? "TextOnAccentBrush" : "SurfaceBrush";
                    var edge = enabled ? "TextSecondaryBrush" : "TextDisabledBrush";
                    var parts = control.GetVisualDescendants().OfType<Control>().ToArray();
                    foreach (var text in parts.OfType<TextBlock>()) Expect(text.Foreground, label);
                    Shape Glyph(string name) => parts.OfType<Shape>().Single(part => part.Name == name);
                    Border Frame(string name) => parts.OfType<Border>().Single(part => part.Name == name);
                    switch (control)
                    {
                        case RadioButton:
                            if (selected)
                            {
                                Expect(Glyph("CheckOuterEllipse").Fill, fill);
                                Expect(Glyph("CheckGlyph").Fill, mark);
                            }
                            else Expect(Glyph("OuterEllipse").Stroke, edge);
                            break;
                        case CheckBox:
                            if (selected)
                            {
                                Expect(Frame("NormalRectangle").Background, fill);
                                Expect(Glyph("CheckGlyph").Fill, mark);
                            }
                            else Expect(Frame("NormalRectangle").BorderBrush, edge);
                            break;
                        case ToggleSwitch:
                            if (selected) Expect(Frame("SwitchKnobBounds").Background, fill);
                            else Expect(Frame("OuterBorder").BorderBrush, edge);
                            Expect(Glyph(selected ? "SwitchKnobOn" : "SwitchKnobOff").Fill, selected ? mark : edge);
                            break;
                    }
                }
                void Space(ToggleButton button)
                {
                    var bounds = button.Bounds;
                    button.Focus(NavigationMethod.Tab);
                    host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                    host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                    Dispatcher.UIThread.RunJobs();
                    host.UpdateLayout();
                    if (!button.IsFocused || bounds != button.Bounds)
                        throw new InvalidOperationException("Keyboard activation displaced the focused control.");
                }
                Space(check);
                Space(toggle);
                var other = panel.GetVisualDescendants().OfType<RadioButton>().Single(r => Equals(r.Content, "Dark"));
                Space(other);
                if (check.IsChecked != false || toggle.IsChecked != false || other.IsChecked != true || radio.IsChecked != false)
                    throw new InvalidOperationException("Space failed to change the selected choices.");
                Console.WriteLine($"PASS: {mode} contrast={contrast} choice labels, marks and keyboard activation.");
            }
            finally { host.Close(); }
        }
    }
}
