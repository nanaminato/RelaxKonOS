using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.UI.Themes;
using Avalonia.Media.Imaging;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Protocol.Desktop;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Examples.HelpCenter.Controls;
using RelaxKonOS.Examples.HelpCenter.Services;
using RelaxKonOS.Examples.HelpCenter.Views;

internal static class HelpCenterChecks
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hwnd, uint message, nuint key, nint flags);

    internal static async Task VerifyNativeAsync()
    {
        using var appearance = new AppearanceService(Application.Current!, new SystemStyleRegistry());
        var settings = new ShellSettings(appearance);
        var preferences = new DesktopDevicePreferences(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "device.json"));
        using var accessibility = new DesktopAccessibilityService(Application.Current!, preferences, appearance);
        var model = new HelpCenterViewModel(HelpContentCatalog.Load(), "en-US");
        var view = new HelpCenterView(model);
        var scaled = new LayoutTransformControl { Child = view };
        ThemeResources.Bind(scaled, LayoutTransformControl.LayoutTransformProperty, "DesktopInterfaceTransform");
        var host = new Window { Title = "Help Center · layout check", Width = 920, Height = 560, Content = scaled };
        host.Show();
        try
        {
            await Task.Delay(200);
            var hwnd = host.TryGetPlatformHandle()!.Handle;
            if (OperatingSystem.IsLinux())
            {
                X11PreviewInput.Activate(hwnd);
                X11PreviewInput.ParkPointer(hwnd);
            }
            async Task Press(uint key)
            {
                if (OperatingSystem.IsLinux()) X11PreviewInput.Press(hwnd, key);
                else
                {
                    SendMessageW(hwnd, 0x100, key, 1);
                    SendMessageW(hwnd, 0x101, key, unchecked((int)0xc0000001));
                }
                await Task.Delay(35);
            }
            Console.WriteLine($"Native screen count={host.Screens.All.Count}, render scale={host.RenderScaling}");
            var search = view.GetVisualDescendants().OfType<TextBox>().Single(box => box.PlaceholderText == model.Labels.Search);
            var document = view.GetVisualDescendants().OfType<MarkdownDocumentView>().Single();
            var scroll = document.GetVisualAncestors().OfType<ScrollViewer>().First();
            search.Focus(NavigationMethod.Tab);
            foreach (var language in new[] { "en-US", "zh-CN", "ja-JP" })
            foreach (var mode in new[] { ThemeKind.Light, ThemeKind.Dark })
            {
                model.SelectLanguage(language);
                settings.Appearance = settings.Appearance with { Mode = mode };
                foreach (var scale in DesktopDevicePreferences.ScaleChoices)
                {
                    preferences.Update(p => p with { InterfaceScale = scale, ReducedMotion = true, HighContrast = scale == 200 });
                    await Task.Delay(80);
                    var label = $"{language} {mode} {scale}%";
                    Check(Math.Abs(view.Bounds.Width - host.ClientSize.Width * 100 / scale) < 2, label + " uses device scale");
                    if (!search.IsFocused) await Press(0x75); // F6
                    var query = language switch { "zh-CN" => "靠右排列", "ja-JP" => "右に配置", _ => "Snap right" };
                    search.Text = query;
                    await Task.Delay(60);
                    await Press(0x0d);
                    var step = document.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("searchMatch"));
                    var top = step.TranslatePoint(default, scroll)!.Value.Y;
                    Check(scroll.IsFocused && model.CurrentDocument?.Route == "desktop/windows" &&
                        step.Text!.Contains(query) && top >= -1 && top + step.Bounds.Height <= scroll.Viewport.Height + 1 &&
                        scroll.Extent.Width <= scroll.Viewport.Width + 1, label + " shows the complete snap command");
                    if (scale == 200)
                    {
                        var output = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "preview-qa", "help-snap"));
                        using var bitmap = new RenderTargetBitmap(new PixelSize((int)host.Bounds.Width, (int)host.Bounds.Height));
                        bitmap.Render(host);
                        bitmap.Save(Path.Combine(output.FullName, $"{language}-{mode}.png"), PngBitmapEncoderOptions.Default);
                    }
                    await Press(0x75);
                    Check(search.IsFocused && search.Text == query, label + " returns to window search");
                    search.Text = "Docker";
                    await Task.Delay(35);
                    Check(search.IsFocused && search.Bounds.Width > 100, label + " search remains accessible");
                    await Press(0x28); // Down
                    await Press(0x26); // Up
                    Check(search.IsFocused && search.SelectedText == "Docker", label + " return from first result");
                    await Press(0x0d); // Enter
                    Check(scroll.IsFocused && scroll.IsEffectivelyVisible && scroll.Viewport.Width > 0 &&
                        scroll.Extent.Width <= scroll.Viewport.Width + 1, label + " reader fits the viewport");
                    Check(model.CurrentDocument is { } guide && Avalonia.Automation.AutomationProperties.GetName(scroll) == guide.Title,
                        label + " reader exposes the active guide title");
                    await Press(0x23); // End
                    Check(scroll.Offset.Y > 0 && scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 1,
                        label + " last line reachable");
                    await Press(0x75);
                    Check(search.IsFocused && search.Text == "Docker", label + " filter retained");
                    await Press(0x75);
                    Check(scroll.IsFocused && scroll.Offset.Y > 0, label + " reading position retained");
                    await Press(0x24); // Home
                    Check(scroll.Offset.Y == 0, label + " returns to first line");
                }
            }
        }
        finally { host.Close(); }
    }

    public static void Render(ShellSettings settings, string output)
    {
        Directory.CreateDirectory(output);
        var original = settings.Appearance;
        try
        {
            foreach (var language in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                var model = new HelpCenterViewModel(HelpContentCatalog.Load(), language);
                var view = new HelpCenterView(model);
                var host = new Window { Content = view, Width = 920, Height = 560 };
                host.Show();
                try
                {
                    foreach (var mode in new[] { ThemeKind.Light, ThemeKind.Dark })
                    {
                        settings.Appearance = original with { Mode = mode };
                        host.Width = 920;
                        host.Height = 560;
                        Dispatcher.UIThread.RunJobs();
                        var search = view.GetVisualDescendants().OfType<TextBox>().Single(box => box.PlaceholderText == model.Labels.Search);
                        search.Focus(NavigationMethod.Tab);
                        search.Clear();
                        void Capture(string name)
                        {
                            Dispatcher.UIThread.RunJobs();
                            host.UpdateLayout();
                            var document = view.GetVisualDescendants().OfType<MarkdownDocumentView>().Single();
                            if (document.IsEffectivelyVisible)
                            {
                                var scroll = document.GetVisualAncestors().OfType<ScrollViewer>().First();
                                Check(scroll.Viewport.Width > 0 && scroll.Extent.Width <= scroll.Viewport.Width + 1,
                                    $"{language} {mode} {name} fits the reading column");
                            }
                            using var bitmap = new RenderTargetBitmap(new PixelSize((int)host.Width, (int)host.Height));
                            bitmap.Render(host);
                            bitmap.Save(Path.Combine(output, $"{language}-{mode}-{name}.png"));
                        }
                        model.Navigate(new Uri("help://guide/desktop/windows"));
                        Capture("wide");
                        host.Width = 400;
                        host.Height = 320;
                        Dispatcher.UIThread.RunJobs();
                        Capture("contents");
                        void Press(Key key, PhysicalKey physical)
                        {
                            host.KeyPress(key, RawInputModifiers.None, physical, null);
                            host.KeyRelease(key, RawInputModifiers.None, physical, null);
                            Dispatcher.UIThread.RunJobs();
                        }
                        Press(Key.Down, PhysicalKey.ArrowDown); // Desktop category
                        Press(Key.Down, PhysicalKey.ArrowDown); // First guide
                        Press(Key.Enter, PhysicalKey.Enter);
                        var reader = view.GetVisualDescendants().OfType<MarkdownDocumentView>().Single();
                        Check(reader.IsEffectivelyVisible && model.CurrentDocument?.Route == "desktop/windows",
                            $"{language} {mode} opens the first guide from contents");
                        Capture("windows");
                        Press(Key.F6, PhysicalKey.F6);
                        search.Text = language switch { "zh-CN" => "靠右排列", "ja-JP" => "右に配置", _ => "Snap right" };
                        Dispatcher.UIThread.RunJobs();
                        var step = language switch { "zh-CN" => "选择“靠右排列”", "ja-JP" => "「右に配置」を選び", _ => "choose Snap right" };
                        Check(view.GetVisualDescendants().OfType<TextBlock>().Any(b =>
                            b.Name == "GuideExcerpt" && b.IsEffectivelyVisible && b.Text!.Contains(search.Text)),
                            $"{language} {mode} shows the matching command in the excerpt");
                        Press(Key.Enter, PhysicalKey.Enter);
                        Check(reader.IsEffectivelyVisible && reader.GetVisualDescendants().OfType<TextBlock>()
                            .Any(b => b.Classes.Contains("searchMatch") && b.Text!.Contains(step)),
                            $"{language} {mode} opens the matching window command");
                        Capture("snap");
                        Press(Key.F6, PhysicalKey.F6);
                        search.Text = "Ctrl+Shift+N";
                        Dispatcher.UIThread.RunJobs();
                        Press(Key.Enter, PhysicalKey.Enter);
                        Check(model.CurrentDocument?.Route == "desktop/folders" && reader.GetVisualDescendants().OfType<TextBlock>()
                            .Any(b => b.Classes.Contains("searchMatch") && b.Text!.Contains("Ctrl+Shift+N")),
                            $"{language} {mode} opens the desktop folder shortcut");
                        Capture("folders");
                        Press(Key.F6, PhysicalKey.F6);
                        search.Text = "Docker";
                        Capture("search");
                        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        Capture("reader");
                    }
                }
                finally { host.Close(); }
            }
        }
        finally { settings.Appearance = original; }
    }

    public static void Run()
    {
        var model = new HelpCenterViewModel(HelpContentCatalog.Load(), "en-US");
        var view = new HelpCenterView(model);
        foreach (var (language, keyword) in new[] { ("en", "Snap right"), ("zh-CN", "靠右排列"), ("ja-JP", "右に配置") })
        {
            model.SelectLanguage(language);
            Check(model.Search("Ｃｔｒｌ＋Ｓｈｉｆｔ＋Ｎ").Single().Document?.Route == "desktop/folders" &&
                model.Search("F2").Single().Document?.Route == "desktop/folders", $"{language} desktop folder shortcut search");
            Check(model.CurrentDocument?.Route == "desktop/windows" &&
                model.Search(keyword).Single().Document == model.CurrentDocument, $"{language} window guide and command search");
        }
        model.Navigate(new Uri("help://guide/docker/install?lang=en"));
        var host = new Window { Content = view, Width = 400, Height = 320 };
        host.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var tree = view.GetVisualDescendants().OfType<TreeView>().Single();
            var search = view.GetVisualDescendants().OfType<TextBox>().Single(box => box.PlaceholderText == model.Labels.Search);
            var reader = view.GetVisualDescendants().OfType<MarkdownDocumentView>().Single();
            Check(reader.IsEffectivelyVisible && !tree.IsEffectivelyVisible, "compact reader");
            var scroll = reader.GetVisualAncestors().OfType<ScrollViewer>().First();
            var sections = view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "GuideSections");
            var outline = (MenuFlyout)sections.Flyout!;
            Check(sections.IsEffectivelyVisible && Equals(ToolTip.GetTip(sections), model.Labels.Sections),
                "The reader exposes a localized guide outline.");
            var sectionPoint = sections.TranslatePoint(new Point(15, 15), host)!.Value;
            host.MouseDown(sectionPoint, MouseButton.Left);
            host.MouseUp(sectionPoint, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            var linux = outline.Items.OfType<MenuItem>().Single(item => ((TextBlock)item.Header!).Text == "Linux");
            MenuItem CurrentSection() => ((MenuFlyout)sections.Flyout!).Items.OfType<MenuItem>().Single(item => item.IsChecked);
            Check(CurrentSection() == outline.Items[0], "The outline marks only the first section at the top.");
            Check(outline.IsOpen && linux.Focus(), "The current guide exposes its Linux section.");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            var heading = reader.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == "Linux");
            Check(!outline.IsOpen && scroll.IsFocused && !model.CanGoBack && scroll.Offset.Y > 0 &&
                heading.TranslatePoint(default, scroll) is { Y: >= 0 and < 60 },
                "Choosing a section focuses its reading position without adding a history entry.");
            void CheckSection(MenuItem expected, string reason)
            {
                var flyout = (MenuFlyout)sections.Flyout!;
                flyout.ShowAt(sections);
                Dispatcher.UIThread.RunJobs();
                Check(flyout.IsOpen && CurrentSection() == expected, reason);
                flyout.Hide();
                Dispatcher.UIThread.RunJobs();
            }
            CheckSection(linux, "Reopening the outline marks the section reached by keyboard.");
            scroll.Offset = new Vector(0, scroll.Extent.Height);
            Dispatcher.UIThread.RunJobs();
            CheckSection(outline.Items.OfType<MenuItem>().Last(), "Scrolling to the end marks the final section.");
            scroll.Offset = new Vector(0, 140);
            Dispatcher.UIThread.RunJobs();
            var saved = scroll.Offset;
            Check(saved.Y > 0, "the initial guide scrolls");
            void Resize(double width)
            {
                host.Width = width;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            }
            scroll.Focus(NavigationMethod.Tab);
            var blocks = (StackPanel)reader.Content!;
            var anchorIndex = Enumerable.Range(1, blocks.Children.Count - 1)
                .First(i => blocks.Children[i].Bounds.Y > 200 && blocks.Children[i].Bounds.Height > 10);
            var anchor = blocks.Children[anchorIndex];
            scroll.Offset = new Vector(0, reader.Margin.Top + anchor.Bounds.Y + 3);
            Dispatcher.UIThread.RunJobs();
            model.Navigate(new Uri("help://guide/docker/uninstall"));
            Dispatcher.UIThread.RunJobs();
            Resize(920);
            Check(model.MoveInHistory(false), "Back opens the previously narrow guide.");
            Dispatcher.UIThread.RunJobs();
            Check(Math.Abs(scroll.Offset.Y - reader.Margin.Top - blocks.Children[anchorIndex].Bounds.Y) <= 6,
                "Wide reader preserves the current paragraph.");
            scroll.Focus(NavigationMethod.Tab);
            Resize(400);
            Check(Math.Abs(scroll.Offset.Y - reader.Margin.Top - blocks.Children[anchorIndex].Bounds.Y) <= 6,
                "Narrow reader preserves the current paragraph.");
            Check(reader.IsEffectivelyVisible && scroll.IsFocused, "Resizing keeps the reader active.");
            scroll.Offset = saved;
            Dispatcher.UIThread.RunJobs();
            host.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            Dispatcher.UIThread.RunJobs();
            Check(search.IsFocused && tree.IsEffectivelyVisible, "Ctrl+F opens contents");
            Resize(920);
            Resize(400);
            Check(search.IsFocused && !reader.IsEffectivelyVisible, "Resizing while searching keeps compact contents active.");
            host.KeyPress(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
            host.KeyRelease(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
            Dispatcher.UIThread.RunJobs();
            Check(scroll.IsFocused && Math.Abs(scroll.Offset.Y - saved.Y) <= 1,
                $"Reading position after resizing contents: {scroll.Offset.Y} instead of {saved.Y}.");
            host.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            host.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            Dispatcher.UIThread.RunJobs();
            var initialGuide = model.CurrentDocument;
            host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Dispatcher.UIThread.RunJobs();
            Check(tree.IsKeyboardFocusWithin && tree.SelectedItem == tree.Items[0], "Down enters unfiltered contents");
            host.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
            Dispatcher.UIThread.RunJobs();
            Check(search.IsFocused && model.CurrentDocument == initialGuide, "Up returns from contents without opening a guide");
            search.Text = "Docker absent";
            Dispatcher.UIThread.RunJobs();
            Check(tree.ItemCount == 0 && view.GetVisualDescendants().OfType<TextBlock>()
                .Any(b => b.IsEffectivelyVisible && b.Text == model.Labels.NoMatches), "empty search");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Check(string.IsNullOrEmpty(search.Text) && search.IsFocused, "Escape clears search");
            search.Text = " Docker   UNINSTALL ";
            Dispatcher.UIThread.RunJobs();
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Check(model.CurrentDocument?.Route == "docker/uninstall" && reader.IsEffectivelyVisible, "Enter opens match");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Check(search.Text == " Docker   UNINSTALL ", "reading does not clear a hidden filter");
            Check(scroll.Offset.Y == 0, "new guide starts at the top");
            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                host.KeyPress(key, modifiers, physical, null);
                host.KeyRelease(key, modifiers, physical, null);
                Dispatcher.UIThread.RunJobs();
            }
            Check(scroll.IsFocused, "opening a match focuses the guide");
            var readingQuery = search.Text;
            Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            Check(scroll.IsFocused && search.Text == readingQuery, "Undo while reading leaves the guide and query alone.");
            Press(Key.PageDown, PhysicalKey.PageDown);
            Check(scroll.Offset.Y > 0, "Page Down advances the guide");
            Press(Key.PageUp, PhysicalKey.PageUp);
            Check(scroll.Offset.Y == 0, "Page Up returns to the previous page");
            Press(Key.End, PhysicalKey.End);
            var bottom = scroll.Offset;
            Press(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
            Check(scroll.Offset.Y == 0, "Ctrl+Home reaches the first line");
            Press(Key.End, PhysicalKey.End, RawInputModifiers.Control);
            Check(scroll.Offset == bottom, "Ctrl+End reaches the last line");
            Press(Key.F6, PhysicalKey.F6, RawInputModifiers.Shift);
            Check(search.IsFocused, "Shift+F6 returns to compact search");
            Press(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
            Check(search.CaretIndex == 0, "Ctrl+Home moves the search caret");
            Press(Key.F6, PhysicalKey.F6, RawInputModifiers.Shift);
            Check(scroll.IsFocused && scroll.Offset == bottom, "Editing the query leaves the reader position intact");
            Resize(920);
            Resize(400);
            Check(scroll.Offset == bottom, "The last line stays visible after reflowing back to one column.");
            Check(bottom.Y > 0 && bottom.Y >= scroll.Extent.Height - scroll.Viewport.Height - 1, "End reaches the final line");
            Press(Key.F6, PhysicalKey.F6);
            Check(search.IsFocused && search.Text == " Docker   UNINSTALL ", "F6 restores compact search without clearing the filter");
            Press(Key.F6, PhysicalKey.F6);
            Check(scroll.IsFocused && scroll.Offset == bottom, "F6 resumes compact reading at the same position");
            var contentsButton = view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "GuideContents");
            void ToggleContents()
            {
                var pt = contentsButton.TranslatePoint(new Point(12, 14), host)!.Value;
                host.MouseDown(pt, MouseButton.Left);
                host.MouseUp(pt, MouseButton.Left);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            }
            Check(Equals(ToolTip.GetTip(contentsButton), model.Labels.Search), "Contents advertises guide search.");
            ToggleContents();
            Check(search.IsFocused && search.SelectedText == " Docker   UNINSTALL " &&
                Avalonia.Automation.AutomationProperties.GetName(contentsButton) == model.Labels.Read,
                "The compact contents button selects the existing search and offers a return to reading.");
            ToggleContents();
            Check(scroll.IsFocused && scroll.Offset == bottom, "Returning from contents keeps the final line visible.");
            var back = view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "GuideBack");
            var forward = view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "GuideForward");
            Check(back.IsEnabled && !forward.IsEnabled, "New guide can go back only.");
            host.KeyPress(Key.Left, RawInputModifiers.Alt, PhysicalKey.ArrowLeft, null);
            host.KeyRelease(Key.Left, RawInputModifiers.Alt, PhysicalKey.ArrowLeft, null);
            Dispatcher.UIThread.RunJobs();
            Check(scroll.Offset == saved && scroll.IsFocused && forward.IsEnabled, $"Back restores the previous guide and offset. {scroll.Offset} vs {saved} focus={scroll.IsFocused} forward={forward.IsEnabled}");
            forward.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Check(scroll.Offset == bottom && scroll.IsFocused && !forward.IsEnabled, "Forward restores the final line.");
            Press(Key.Home, PhysicalKey.Home);
            Check(scroll.Offset.Y == 0, "Home returns to the beginning");
            scroll.Offset = new Vector(0, 80);
            Dispatcher.UIThread.RunJobs();
            var secondPosition = scroll.Offset;
            Check(secondPosition.Y > 0, "second guide scrolls independently");
            var historyQuery = search.Text;
            void SideButton(MouseButton button)
            {
                var target = scroll.TranslatePoint(new Point(40, 40), host)!.Value;
                host.MouseDown(target, button);
                host.MouseUp(target, button);
                Dispatcher.UIThread.RunJobs();
            }
            SideButton(MouseButton.XButton1);
            Check(scroll.Offset == saved && scroll.IsFocused && !back.IsEnabled, "Mouse Back restores the first guide.");
            SideButton(MouseButton.XButton1);
            Check(scroll.Offset == saved && forward.IsEnabled, "Back at the start keeps forward history.");
            SideButton(MouseButton.XButton2);
            Check(scroll.Offset == secondPosition && scroll.IsFocused && !forward.IsEnabled, "Mouse Forward restores the second guide.");
            Press(Key.BrowserBack, PhysicalKey.BrowserBack);
            Check(scroll.Offset == saved && !back.IsEnabled, "Browser Back restores the first guide.");
            Press(Key.BrowserForward, PhysicalKey.BrowserForward);
            Check(scroll.Offset == secondPosition && !forward.IsEnabled && search.Text == historyQuery,
                "Browser Forward restores the second guide without changing the search.");
            var languages = view.GetVisualDescendants().OfType<ComboBox>().Single();
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            Check(languages.IsEffectivelyVisible, "Search opens the contents pane with language selection.");
            languages.Focus();
            languages.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            Press(Key.BrowserBack, PhysicalKey.BrowserBack);
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            Check(languages.IsDropDownOpen && !forward.IsEnabled && !search.IsFocused && !scroll.IsEffectivelyVisible,
                "Guide shortcuts leave the open language picker in control.");
            languages.IsDropDownOpen = false;
            Dispatcher.UIThread.RunJobs();
            Press(Key.F6, PhysicalKey.F6);
            model.Navigate(new Uri("help://guide/docker/install"));
            Dispatcher.UIThread.RunJobs();
            Check(scroll.Offset == saved, "opening another guide preserves the first reading position");
            model.Navigate(new Uri("help://guide/docker/uninstall"));
            Dispatcher.UIThread.RunJobs();
            Check(scroll.Offset == secondPosition, "returning restores the second guide's reading position");
            search.Text = " UNINSTALL ";
            Dispatcher.UIThread.RunJobs();
            host.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            Dispatcher.UIThread.RunJobs();
            host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Dispatcher.UIThread.RunJobs();
            Check(tree.IsKeyboardFocusWithin, "Down enters filtered results");
            host.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
            Dispatcher.UIThread.RunJobs();
            Check(search.IsFocused && search.SelectedText == " UNINSTALL ", "Up selects the full query for editing");
            host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Dispatcher.UIThread.RunJobs();
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Check(search.IsFocused && string.IsNullOrEmpty(search.Text), "clearing results restores typing focus");
            Press(Key.Escape, PhysicalKey.Escape);
            Check(scroll.IsFocused && scroll.Offset == secondPosition && !tree.IsEffectivelyVisible,
                "Escape resumes compact reading at the saved position.");
            Press(Key.Home, PhysicalKey.Home);
            Check(scroll.Offset.Y == 0, "Reading keys work immediately after leaving contents.");
            scroll.Offset = secondPosition;
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Meta);
            Check(search.IsFocused && tree.IsEffectivelyVisible && !sections.IsEffectivelyVisible,
                "Command+F opens compact contents without the reader outline.");
            var previousGuide = model.CurrentDocument;
            var previousLanguage = model.SelectedLanguage;
            var previousHistory = (model.CanGoBack, model.CanGoForward);
            search.Text = "docker";
            Dispatcher.UIThread.RunJobs();
            model.Navigate(new Uri("help://guide/absent?lang=ja-JP"));
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var dismissError = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DismissGuideStatus");
            Check(dismissError.IsEffectivelyVisible && model.Status == model.Labels.Unavailable &&
                model.CurrentDocument == previousGuide && model.SelectedLanguage == previousLanguage &&
                previousHistory == (model.CanGoBack, model.CanGoForward) && tree.IsEffectivelyVisible && search.Text == "docker",
                "A missing translated guide leaves compact contents, language, history and filter intact.");
            dismissError.Focus();
            dismissError.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(!dismissError.IsEffectivelyVisible && search.IsFocused && search.Text == "docker" && model.Status == "",
                "Dismissing a broken link returns to the current search.");
            search.Clear();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var emptySearchWidth = search.Bounds.Width;
            search.Text = "dock";
            Dispatcher.UIThread.RunJobs();
            Press(Key.Down, PhysicalKey.ArrowDown);
            Check(tree.IsKeyboardFocusWithin, "A partial search allows result navigation.");
            host.KeyTextInput("er");
            Dispatcher.UIThread.RunJobs();
            Check(search.IsFocused && search.Text == "docker", "Typing in results continues the guide search.");
            Press(Key.Down, PhysicalKey.ArrowDown);
            Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            Check(search.IsFocused && search.Text == "dock", "Undo from results restores the previous guide query.");
            Press(Key.Down, PhysicalKey.ArrowDown);
            Press(Key.Y, PhysicalKey.Y, RawInputModifiers.Control);
            Check(search.IsFocused && search.Text == "docker", "Redo from results restores the edited guide query.");
            Press(Key.Down, PhysicalKey.ArrowDown);
            Press(Key.Y, PhysicalKey.Y, RawInputModifiers.Control);
            Check(tree.IsKeyboardFocusWithin && search.Text == "docker", "Unavailable Redo keeps focus in results.");
            Press(Key.Down, PhysicalKey.ArrowDown);
            Press(Key.Back, PhysicalKey.Backspace);
            Check(search.IsFocused && search.Text == "docke", "Backspace in results edits the guide query.");
            Press(Key.Down, PhysicalKey.ArrowDown);
            Press(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            Check(search.IsFocused && search.SelectedText == "docke", "Select all targets the active query.");
            void PasteSuffix(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
            {
                e.Handled = true;
                search.SelectedText = "r";
            }
            search.PastingFromClipboard += PasteSuffix;
            Press(Key.Down, PhysicalKey.ArrowDown);
            Press(Key.Insert, PhysicalKey.Insert, RawInputModifiers.Shift);
            search.PastingFromClipboard -= PasteSuffix;
            Check(search.IsFocused && search.Text == "docker", "Paste appends to the query from results.");
            Press(Key.Down, PhysicalKey.ArrowDown);
            Press(Key.Back, PhysicalKey.Backspace, OperatingSystem.IsMacOS() ? RawInputModifiers.Alt : RawInputModifiers.Control);
            Check(search.IsFocused && string.IsNullOrEmpty(search.Text), "Word deletion uses the search editor.");
            var beforeMiss = model.CurrentDocument;
            search.Text = "docker";
            Dispatcher.UIThread.RunJobs();
            const string noMatch = "no-such-guide-7842";
            foreach (var (key, physical) in new[] { (Key.Down, PhysicalKey.ArrowDown), (Key.Up, PhysicalKey.ArrowUp) })
            {
                void NavigateImmediately()
                {
                    search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, PhysicalKey = physical });
                    search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, PhysicalKey = physical });
                }
                search.Text = noMatch;
                NavigateImmediately();
                Check(search.IsFocused && tree.ItemCount == 0 && model.CurrentDocument == beforeMiss,
                    "Arrow navigation never focuses a previous query's result.");
                search.Text = "docker";
                NavigateImmediately();
                Check(tree.ItemCount > 1 && tree.ContainerFromIndex(key == Key.Down ? 0 : tree.ItemCount - 1) is TreeViewItem { IsFocused: true },
                    "Immediate arrow navigation reaches the correct end of the new results.");
                Press(key == Key.Down ? Key.Up : Key.Down,
                    key == Key.Down ? PhysicalKey.ArrowUp : PhysicalKey.ArrowDown);
                Check(search.IsFocused, "Navigation returns to the search field.");
            }
            search.Text = noMatch;
            Press(Key.Enter, PhysicalKey.Enter);
            Check(tree.ItemCount == 0 && search.IsFocused && search.SelectedText == noMatch &&
                model.CurrentDocument == beforeMiss, "Submitting a new unmatched query never opens a stale guide.");
            host.KeyTextInput("docker");
            Dispatcher.UIThread.RunJobs();
            Check(search.Text == "docker" && tree.ItemCount > 1, "Typing replaces the failed query without leaving search.");
            var clear = view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ClearGuideSearch");
            Check(search.Bounds.Width == emptySearchWidth && clear.TranslatePoint(default, search)!.Value.X >=
                search.Bounds.Width - search.Padding.Right, "The clear action fits inside the stable search field.");
            var clearPoint = clear.TranslatePoint(new Point(12, 12), host)!.Value;
            host.MouseDown(clearPoint, MouseButton.Left);
            host.MouseUp(clearPoint, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Check(!clear.IsVisible && search.IsFocused && string.IsNullOrEmpty(search.Text) && tree.ItemCount > 0,
                "clear restores the directory and typing focus");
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
            Check(scroll.Offset == secondPosition, "reopening the same guide retains its position");
            model.SelectLanguage("zh-CN");
            Dispatcher.UIThread.RunJobs();
            Check(scroll.Offset.Y == 0, "a translation starts at its own reading position");
            Check(!ReferenceEquals(outline, sections.Flyout) && Equals(ToolTip.GetTip(sections), "本文章节") &&
                ((MenuFlyout)sections.Flyout!).Items.OfType<MenuItem>().Any(item => ((TextBlock)item.Header!).Text == "移除引擎"),
                "Changing the guide and language replaces the section menu.");
            CheckSection(((MenuFlyout)sections.Flyout!).Items.OfType<MenuItem>().First(),
                "The translated guide starts with its own first section marked.");
            Check(model.CurrentDocument?.Title == "卸载 Docker" && model.Labels.Title == "帮助中心", "translated route");
            host.Width = 920;
            Dispatcher.UIThread.RunJobs();
            Check(tree.IsEffectivelyVisible && reader.IsEffectivelyVisible && string.IsNullOrEmpty(search.Text), "wide layout");
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            search.Text = "Docker";
            Dispatcher.UIThread.RunJobs();
            var reading = model.CurrentDocument;
            Check(tree.ItemCount == 2 && tree.SelectedItem == tree.Items[0] &&
                ((HelpTreeNode)tree.Items[0]!).Document != reading, "Search highlights the Enter target without replacing the reader.");
            Press(Key.Up, PhysicalKey.ArrowUp);
            Check(tree.IsKeyboardFocusWithin && tree.SelectedItem == tree.Items[1] && model.CurrentDocument == reading,
                "Up enters the last matching guide without opening it.");
            foreach (var (arrow, physical) in new[] { (Key.Down, PhysicalKey.ArrowDown), (Key.Up, PhysicalKey.ArrowUp) })
            {
                for (var repeat = 0; repeat < 3; repeat++)
                {
                    host.KeyPress(arrow, RawInputModifiers.None, physical, null);
                    Dispatcher.UIThread.RunJobs();
                    Check(search.IsFocused && search.SelectedText == "Docker" && model.CurrentDocument == reading,
                        $"Holding {arrow} at the result boundary returns to the query once without opening a guide.");
                }
                host.KeyRelease(arrow, RawInputModifiers.None, physical, null);
                Press(arrow, physical);
                Check(tree.IsKeyboardFocusWithin && tree.SelectedItem == tree.Items[arrow == Key.Down ? 0 : 1],
                    $"Releasing {arrow} enables a fresh result jump.");
            }
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            Check(search.IsFocused && tree.SelectedItem == tree.Items[0] && model.CurrentDocument == reading,
                "Returning to search highlights the first match again.");
            Check(clear.Focus(), "Clear search accepts keyboard focus.");
            Press(Key.Escape, PhysicalKey.Escape);
            Check(search.IsFocused && string.IsNullOrEmpty(search.Text), "Escape on Clear keeps search active.");
            Press(Key.Down, PhysicalKey.ArrowDown);
            Check(tree.IsKeyboardFocusWithin, "The unfiltered tree accepts focus.");
            Press(Key.Escape, PhysicalKey.Escape);
            Check(scroll.IsFocused && tree.IsEffectivelyVisible, "Escape resumes reading with wide contents still visible.");
            var install = tree.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Text == "安装 Docker");
            install.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            var point = install.TranslatePoint(new Point(4, install.Bounds.Height / 2), host)!.Value;
            Check((host.InputHitTest(point) as Control)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)
                ?.DataContext is HelpTreeNode { Document.Route: "docker/install" },
                "The scrolled guide row is reachable by pointer.");
            host.MouseMove(point);
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Check(model.CurrentDocument?.Route == "docker/install", "One click opens a partially visible guide.");
            var other = tree.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Text == "在桌面新建文件夹");
            var startDrag = other.TranslatePoint(new Point(4, other.Bounds.Height / 2), host)!.Value;
            var endDrag = startDrag + new Point(24, 0);
            host.MouseDown(startDrag, MouseButton.Left);
            host.MouseMove(endDrag);
            host.MouseUp(endDrag, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Check(tree.SelectedItem is HelpTreeNode { Document.Route: "desktop/folders" } &&
                model.CurrentDocument?.Route == "docker/install", "Dragging across a title does not open another guide.");
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            point = install.TranslatePoint(new Point(4, install.Bounds.Height / 2), host)!.Value;
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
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
            Check(scroll.IsFocused && Avalonia.Automation.AutomationProperties.GetName(scroll) == model.CurrentDocument?.Title,
                "wide reader exposes the translated guide title after Enter");
            Press(Key.F6, PhysicalKey.F6);
            Check(search.IsFocused && reader.IsEffectivelyVisible, "F6 reaches search without hiding the wide reader");
            Press(Key.F6, PhysicalKey.F6);
            Check(scroll.IsFocused && tree.IsEffectivelyVisible, "F6 returns to the wide reader");
            search.Text = "安装 Ｄｏｃｋｅｒ";
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            Check(tree.ItemCount == 2 && tree.Items[0] is HelpTreeNode { Document.Route: "docker/install" } &&
                tree.Items[1] is HelpTreeNode { Document.Route: "docker/uninstall" } && tree.SelectedItem == tree.Items[0],
                "A title match stays first without hiding another guide's matching passage.");
            var excerpt = tree.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "GuideExcerpt");
            Check(excerpt.IsEffectivelyVisible && excerpt.MaxLines == 2 && excerpt.Text!.Contains("重新安装"),
                "Only the body match shows a short excerpt containing the search term.");
            search.Focus();
            Press(Key.Up, PhysicalKey.ArrowUp);
            Press(Key.Enter, PhysicalKey.Enter);
            Check(model.CurrentDocument?.Route == "docker/uninstall" && reader.GetVisualDescendants().OfType<TextBlock>()
                .Any(block => block.Classes.Contains("searchMatch") && block.Text!.Contains("重新安装")),
                "Opening the secondary match highlights the passage shown in the results.");
            search.Text = "DOCKER　卸载";
            Dispatcher.UIThread.RunJobs();
            Check(tree.ItemCount == 1 && tree.Items[0] is HelpTreeNode { Document.Route: "docker/uninstall" },
                "Reordered title terms support full-width spaces and ignore case.");
            Dispatcher.UIThread.RunJobs();
            model.Navigate(new Uri("help://guide/docker/install"));
            Dispatcher.UIThread.RunJobs();
            Check(string.IsNullOrEmpty(search.Text) && tree.SelectedItem is HelpTreeNode { Document.Route: "docker/install" },
                "external navigation clears conflicting filter");
            back.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Check(model.CurrentDocument?.Route == "docker/uninstall" && forward.IsEnabled, "Back follows deep links.");
            model.Open(model.CurrentDocument!);
            Check(forward.IsEnabled, "Reopening the same guide preserves forward navigation.");
            model.Navigate(new Uri("help://guide/docker/install"));
            Dispatcher.UIThread.RunJobs();
            Check(!forward.IsEnabled && back.IsEnabled, "Opening a guide after Back replaces the forward branch.");
            model.Navigate(new Uri("help://guide/docker/uninstall"));
            var openedRoutes = new List<string?>();
            model.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(HelpCenterViewModel.CurrentDocument))
                    openedRoutes.Add(model.CurrentDocument?.Route);
            };
            model.Navigate(new Uri("help://guide/docker/install?lang=ja-JP"));
            Check(openedRoutes is ["docker/install"], "Language deep links must render only their final guide.");
            Dispatcher.UIThread.RunJobs();
            Check(tree.SelectedItem is HelpTreeNode { Document.Route: "docker/install" } &&
                search.PlaceholderText == "ガイドを検索", "deep link selection");
            Check(!back.IsEnabled && !forward.IsEnabled && Avalonia.Automation.AutomationProperties.GetName(back) == "戻る",
                "Switching languages resets and translates guide history.");
            Check(model.Search("アンインストール Ｄｏｃｋｅｒ").Single().Document?.Route == "docker/uninstall",
                "Japanese title terms match in reverse order.");
            model.Navigate(new Uri("help://guide/absent"));
            Check(model.Status == "ガイドが見つかりません", "localized missing guide");

            model.SelectLanguage("en-US");
            model.Navigate(new Uri("help://guide/docker/install"));
            scroll.Focus();
            Press(Key.Home, PhysicalKey.Home);
            search.Focus();
            Check(model.Search("bash").Count == 0, "Hidden code fence labels are not results.");
            Check(model.Search("##").Count == 0 && model.Search("# Docker").Count == 0,
                "Formatting markers cannot return a guide without a readable match.");
            Check(model.Search("workloads").Single().Document?.Route == "docker/uninstall",
                "List item text remains searchable after removing its marker.");
            Check(model.Search("ｄｏｃｋｅｒ　－－ｎｏｗ").Any(row => row.Document?.Route == "docker/install"),
                "Full-width command flags locate the original code.");
            search.Text = "Ｄｏｃｋｅｒ　ＳＹＳＴＥＭＣＴＬ enable";
            Dispatcher.UIThread.RunJobs();
            Check(tree.ItemCount == 1 && scroll.Offset.Y == 0, "Filtering leaves reading position unchanged.");
            Press(Key.Enter, PhysicalKey.Enter);
            var hit = reader.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("searchMatch"));
            Check(hit.Text!.Contains("systemctl enable") && scroll.Offset.Y > 0 && scroll.IsFocused,
                "Opening a body result reveals the code block in the current guide.");
            var command = (SelectableTextBlock)hit;
            Check(command.Focus() && command.Background != null, "Search highlights the selectable command.");
            Press(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            Check(command.SelectedText == "sudo systemctl enable --now docker",
                "Select all is scoped to the command without Markdown fences.");
            command.SelectionStart = 5;
            command.SelectionEnd = 14;
            Press(Key.C, PhysicalKey.C, RawInputModifiers.Control);
            Check(host.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == "systemctl",
                "Copy sends only the selected command fragment to the headless clipboard.");
            Press(Key.Escape, PhysicalKey.Escape);
            Check(scroll.IsFocused && string.IsNullOrEmpty(command.SelectedText) && hit.Classes.Contains("searchMatch"),
                "Escape leaves command selection without dismissing passage navigation.");
            var codeLayout = (Grid)command.Parent!;
            var copyCode = codeLayout.Children.OfType<Button>().Single();
            var feedback = codeLayout.Children.OfType<TextBlock>().Single(item => item != command);
            Resize(340);
            var copyPoint = copyCode.TranslatePoint(new Point(copyCode.Bounds.Width / 2, copyCode.Bounds.Height / 2), host)!.Value;
            host.MouseDown(copyPoint, MouseButton.Left);
            host.MouseUp(copyPoint, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            Check(feedback.Text == model.Labels.Copied && host.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == command.Text &&
                feedback.Bounds.Right <= copyCode.Bounds.Left && copyCode.Bounds.Bottom <= command.Bounds.Top &&
                hit.Classes.Contains("searchMatch"), "Copy code copies the whole block and preserves the compact passage highlight.");
            scroll.Focus();
            var position = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "GuideMatchPosition");
            var earlier = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PreviousGuideMatch");
            var later = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NextGuideMatch");
            Resize(340);
            void ClickMatch(Button button, string expected)
            {
                host.UpdateLayout();
                var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host)!.Value;
                host.MouseDown(center, MouseButton.Left);
                host.MouseUp(center, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Check(position.IsEffectivelyVisible && position.Text == expected && button.IsFocused &&
                    center.X + button.Bounds.Width / 2 <= host.ClientSize.Width,
                    $"Compact match navigation keeps focus and displays {expected}.");
            }
            Check(position.Text == "3 / 3", "The best passage is numbered in document order.");
            ClickMatch(later, "1 / 3");
            ClickMatch(earlier, "3 / 3");
            Press(Key.Home, PhysicalKey.Home);
            Check(scroll.Offset.Y == 0 && earlier.IsFocused, "Match controls retain keyboard scrolling.");
            ClickMatch(later, "1 / 3");
            ClickMatch(earlier, "3 / 3");
            Press(Key.F6, PhysicalKey.F6);
            Check(!position.IsEffectivelyVisible, "Compact contents hide passage controls.");
            Press(Key.F6, PhysicalKey.F6);
            Check(position.IsEffectivelyVisible && scroll.IsFocused, "Returning to the guide restores passage controls.");
            var codeOffset = scroll.Offset.Y;
            Press(Key.F3, PhysicalKey.F3);
            var previous = reader.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("searchMatch"));
            Check(position.Text == "1 / 3" && previous != hit && previous.Text!.Contains("enable them") && scroll.Offset.Y < codeOffset,
                "F3 wraps from the strongest code match to the first matching paragraph.");
            Press(Key.F3, PhysicalKey.F3);
            Check(reader.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("searchMatch"))
                .Text!.Contains("enable it at boot"), "F3 follows document order across sections.");
            Press(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
            Press(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
            Check(hit.Classes.Contains("searchMatch") && !previous.Classes.Contains("searchMatch") &&
                Math.Abs(scroll.Offset.Y - codeOffset) <= 1 && scroll.IsFocused,
                "Shift+F3 wraps back to the code without losing reader focus.");
            var retainedQuery = search.Text;
            Check(later.Focus(), "Match navigation can receive keyboard focus.");
            Press(Key.Escape, PhysicalKey.Escape);
            Check(scroll.IsFocused && !position.IsEffectivelyVisible && !hit.Classes.Contains("searchMatch") &&
                search.Text == retainedQuery && Math.Abs(scroll.Offset.Y - codeOffset) <= 1,
                "Escape dismisses passage controls without losing the query or reading position.");
            Press(Key.F6, PhysicalKey.F6);
            Press(Key.Enter, PhysicalKey.Enter);
            Check(hit.Classes.Contains("searchMatch") && position.IsEffectivelyVisible,
                "Reopening the retained result restores passage navigation.");
            search.Clear();
            Dispatcher.UIThread.RunJobs();
            Press(Key.F3, PhysicalKey.F3);
            Check(!position.IsEffectivelyVisible && !reader.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Classes.Contains("searchMatch")) &&
                Math.Abs(scroll.Offset.Y - codeOffset) <= 1, "Clearing search drops passage navigation and keeps the reading position.");
            Press(Key.F6, PhysicalKey.F6);
            search.Text = "systemctl";
            Dispatcher.UIThread.RunJobs();
            Press(Key.Enter, PhysicalKey.Enter);
            Check(scroll.IsFocused && hit.Classes.Contains("searchMatch") && !position.IsEffectivelyVisible,
                "A single matching passage needs no navigation buttons.");
            Press(Key.Escape, PhysicalKey.Escape);
            Check(scroll.IsFocused && !hit.Classes.Contains("searchMatch") && search.Text == "systemctl",
                "Escape dismisses a single highlight without clearing the filter.");
            Press(Key.F3, PhysicalKey.F3);
            Check(hit.Classes.Contains("searchMatch") && scroll.IsFocused && search.Text == "systemctl",
                "F3 resumes the retained single passage without reopening contents.");
            Press(Key.F6, PhysicalKey.F6);
            search.Text = "Ｄｏｃｋｅｒ";
            Dispatcher.UIThread.RunJobs();
            Press(Key.Enter, PhysicalKey.Enter);
            Press(Key.Home, PhysicalKey.Home);
            Check(!position.IsEffectivelyVisible, "A title result opens without forcing a body jump.");
            Press(Key.F3, PhysicalKey.F3);
            Check(position.IsEffectivelyVisible && scroll.IsFocused && scroll.Offset.Y > 0,
                $"F3 finds the next passage below the title with a full-width query ({position.Text}, {scroll.IsFocused}, {scroll.Offset}, {search.Text}, {model.CurrentDocument?.Route}, {scroll.Extent}, {scroll.Viewport}).");
            Press(Key.Escape, PhysicalKey.Escape);
            Press(Key.Home, PhysicalKey.Home);
            Press(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
            var counter = position.Text?.Split(" / ");
            Check(position.IsEffectivelyVisible && counter is [var number, var count] && number == count &&
                int.Parse(count) > 1, "Reverse search from the top wraps to the last passage.");
        }
        finally { host.Close(); }
    }

    private static void Check(bool passed, string name)
    {
        if (!passed) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }
}
