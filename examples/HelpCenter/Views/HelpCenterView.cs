using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using RelaxKonOS.UI.Themes;
using RelaxKonOS.Examples.HelpCenter.Controls;
using RelaxKonOS.Examples.HelpCenter.Services;

namespace RelaxKonOS.Examples.HelpCenter.Views;

/// <summary>Two-pane help UI: language-aware tree on the left and a read-only Markdown renderer on the right.</summary>
public sealed class HelpCenterView : UserControl
{
    private readonly HelpCenterViewModel _viewModel;
    private readonly TreeView _tree;
    private readonly MarkdownDocumentView _document;
    private readonly TextBlock _status;

    public HelpCenterView(HelpCenterViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        ThemeResources.Bind(this, BackgroundProperty, "SurfaceSunkenBrush");
        ThemeResources.Bind(this, ForegroundProperty, "TextPrimaryBrush");

        var languagePicker = new ComboBox
        {
            ItemsSource = viewModel.Languages,
            SelectedItem = viewModel.SelectedLanguage,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new FuncDataTemplate<HelpLanguage>((language, _) => new TextBlock { Text = language.DisplayName }),
        };
        languagePicker.SelectionChanged += (_, _) =>
        {
            if (languagePicker.SelectedItem is HelpLanguage language)
                _viewModel.SelectLanguage(language.Code);
        };

        _tree = new TreeView
        {
            ItemsSource = viewModel.Tree,
            Margin = new Thickness(0, 14, 0, 0),
            ItemTemplate = new FuncTreeDataTemplate<HelpTreeNode>((node, _) =>
            {
                var title = new TextBlock { Text = node.Title, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 4) };
                if (node.Passage == null) return title;
                var excerpt = new TextBlock
                {
                    Name = "GuideExcerpt", Text = node.Passage, FontSize = 12, MaxLines = 2,
                    TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(2, 0, 2, 4)
                };
                ThemeResources.Bind(excerpt, TextBlock.ForegroundProperty, "TextSecondaryBrush");
                return new StackPanel { Children = { title, excerpt } };
            }, node => node.Children),
        };
        _tree.Styles.Add(new Style(x => x.OfType<TreeViewItem>())
        {
            Setters = { new Setter(TreeViewItem.IsExpandedProperty, true) }
        });
        var left = new DockPanel { Margin = new Thickness(16), LastChildFill = true };
        DockPanel.SetDock(languagePicker, Dock.Top);
        left.Children.Add(languagePicker);
        var search = new TextBox { MinHeight = 36, VerticalContentAlignment = VerticalAlignment.Center };
        var glyph = new Avalonia.Controls.Shapes.Path
        {
            Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeThickness = 1.6,
            Data = Geometry.Parse("M17,10 A7,7 0 1 1 3,10 A7,7 0 1 1 17,10 M15,15 L21,21"),
            Margin = new Thickness(10, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        };
        ThemeResources.Bind(glyph, Avalonia.Controls.Shapes.Path.StrokeProperty, "TextSecondaryBrush");
        ThemeResources.Bind(search, TextBox.PlaceholderForegroundProperty, "TextPrimaryBrush");
        var clear = new Button
        {
            Name = "ClearGuideSearch", Width = 32, Height = 30, Padding = default,
            Content = new PathIcon { Width = 14, Height = 14, Data = Geometry.Parse(
                "M1 0 L7 6 L13 0 L14 1 L8 7 L14 13 L13 14 L7 8 L1 14 L0 13 L6 7 L0 1 Z") },
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 3, 0), BorderThickness = default, Background = Brushes.Transparent
        };
        var searchRow = new Grid { Margin = new Thickness(0, 10, 0, 0), Children = { search, glyph, clear } };
        void ClearSearch()
        {
            search.Focus();
            search.Clear();
        }
        clear.Click += (_, _) => ClearSearch();
        var empty = new TextBlock { Margin = new Thickness(0, 12), TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(searchRow, Dock.Top);
        AutomationProperties.SetLiveSetting(empty, AutomationLiveSetting.Polite);
        DockPanel.SetDock(empty, Dock.Top);
        left.Children.Add(searchRow);
        left.Children.Add(empty);
        left.Children.Add(_tree);

        _document = new MarkdownDocumentView { Margin = new Thickness(30, 24) };
        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        var dismiss = NavigationButton("DismissGuideStatus", "M2,1 L8,7 14,1 15,2 9,8 15,14 14,15 8,9 2,15 1,14 7,8 1,2 Z");
        var feedback = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(16, 4) };
        Grid.SetColumn(dismiss, 1);
        feedback.Children.Add(_status);
        feedback.Children.Add(dismiss);
        ThemeResources.Bind(_status, TextBlock.ForegroundProperty, "DangerBrush");
        void UpdateStatus()
        {
            _status.Text = viewModel.Status;
            feedback.IsVisible = !string.IsNullOrWhiteSpace(viewModel.Status);
        }
        UpdateStatus();
        var right = new DockPanel { LastChildFill = true };
        ThemeResources.Bind(right, Panel.BackgroundProperty, "SurfaceBrush");
        DockPanel.SetDock(feedback, Dock.Bottom);
        var reader = new ScrollViewer { Focusable = true, Content = _document, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        right.Children.Add(reader);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("280,*"), RowDefinitions = new RowDefinitions("*") };
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        var readingPositions = new Dictionary<HelpDocument, MarkdownDocumentView.ReadingPosition>();
        var displayed = viewModel.CurrentDocument;
        var changingDocument = false;
        reader.ScrollChanged += (_, change) =>
        {
            if (changingDocument || displayed is null || !reader.IsEffectivelyVisible) return;
            if ((change.ViewportDelta != default || change.ExtentDelta != default) &&
                readingPositions.TryGetValue(displayed, out var position))
                _document.Restore(reader, position);
            else SaveReadingPosition();
        };
        void SaveReadingPosition()
        {
            if (displayed is not null && reader.IsEffectivelyVisible && reader.Extent.Height > reader.Viewport.Height)
                readingPositions[displayed] = _document.Capture(reader);
        }
        var compact = false;
        var browsing = false;
        static Button NavigationButton(string name, string path) => new()
        {
            Name = name, Width = 36, Height = 36, Padding = default,
            Content = new PathIcon { Width = 16, Height = 16, Data = Geometry.Parse(path) }
        };
        var back = NavigationButton("GuideBack", "M 8,1 L 9,2 3.75,7.25 15,7.25 15,8.75 3.75,8.75 9,14 8,15 1,8 Z");
        var forward = NavigationButton("GuideForward", "M 8,1 L 7,2 12.25,7.25 1,7.25 1,8.75 12.25,8.75 7,14 8,15 15,8 Z");
        var searchIcon = new Avalonia.Controls.Shapes.Path
        {
            Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeThickness = 1.6,
            Data = glyph.Data, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        };
        ThemeResources.Bind(searchIcon, Avalonia.Controls.Shapes.Path.StrokeProperty, "TextPrimaryBrush");
        var toggleLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var toggle = new Button
        {
            Name = "GuideContents", MinHeight = 36,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6, Children = { searchIcon, toggleLabel }
            }
        };
        var sections = NavigationButton("GuideSections",
            "M0 1 H3 V4 H0 Z M5 1 H16 V4 H5 Z M0 7 H3 V10 H0 Z M5 7 H16 V10 H5 Z M0 13 H3 V16 H0 Z M5 13 H16 V16 H5 Z");
        var previousMatch = NavigationButton("PreviousGuideMatch", "M1,10 L8,3 15,10 14,11 8,5 2,11 Z");
        var nextMatch = NavigationButton("NextGuideMatch", "M1,5 L8,12 15,5 14,4 8,10 2,4 Z");
        var progress = new TextBlock { Name = "GuideMatchPosition", VerticalAlignment = VerticalAlignment.Center };
        var matches = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Children = { previousMatch, progress, nextMatch }
        };
        void UpdateMatches()
        {
            matches.IsVisible = right.IsVisible && _document.MatchCount > 1;
            progress.Text = matches.IsVisible ? $"{_document.MatchNumber} / {_document.MatchCount}" : null;
        }
        void MoveMatch(bool previous)
        {
            if (_document.MoveMatch(reader, previous)) UpdateMatches();
        }
        previousMatch.Click += (_, _) => MoveMatch(true);
        nextMatch.Click += (_, _) => MoveMatch(false);
        var navigation = new WrapPanel
        {
            Margin = new Thickness(12, 8, 12, 0), ItemSpacing = 4, Children = { back, forward, toggle, sections, matches }
        };
        DockPanel.SetDock(navigation, Dock.Top);
        Content = new DockPanel { Children = { navigation, feedback, grid } };
        dismiss.Click += (_, _) =>
        {
            viewModel.DismissStatus();
            if (left.IsVisible && (!right.IsVisible || !string.IsNullOrEmpty(search.Text)))
                search.Focus(NavigationMethod.Directional);
            else reader.Focus(NavigationMethod.Directional);
        };
        void UpdateHistory()
        {
            back.IsEnabled = viewModel.CanGoBack;
            forward.IsEnabled = viewModel.CanGoForward;
        }
        void Move(bool next)
        {
            if (viewModel.MoveInHistory(next)) FocusReader();
        }
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (languagePicker.IsDropDownOpen || e.KeyModifiers != KeyModifiers.None) return;
            var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
            if (kind is not (PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton2Pressed)) return;
            e.Handled = true;
            Move(kind == PointerUpdateKind.XButton2Pressed);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        back.Click += (_, _) => Move(false);
        forward.Click += (_, _) => Move(true);
        UpdateHistory();
        void ShowContents(bool show, bool resizing = false)
        {
            if (!resizing && compact && show && !browsing) SaveReadingPosition();
            browsing = show;
            toggle.IsVisible = compact;
            searchIcon.IsVisible = !show;
            toggleLabel.Text = show ? viewModel.Labels.Read : viewModel.Labels.Contents;
            AutomationProperties.SetName(toggle, toggleLabel.Text);
            AutomationProperties.SetHelpText(toggle, show ? "F6" : viewModel.Labels.Search);
            ToolTip.SetTip(toggle, show ? $"{toggleLabel.Text} (F6)" : viewModel.Labels.Search);
            left.IsVisible = !compact || show;
            right.IsVisible = !compact || !show;
            sections.IsVisible = right.IsVisible && _document.Headings.Count > 1;
            UpdateMatches();
        }
        void FocusReader()
        {
            ShowContents(false);
            reader.Focus(NavigationMethod.Directional);
        }
        void UpdateSections()
        {
            sections.Flyout?.Hide();
            sections.IsVisible = right.IsVisible && _document.Headings.Count > 1;
            var menu = new MenuFlyout();
            foreach (var heading in _document.Headings)
            {
                var item = new MenuItem
                {
                    ToggleType = MenuItemToggleType.CheckBox,
                    Header = new TextBlock { Text = heading.Text, MaxWidth = 230, TextWrapping = TextWrapping.Wrap }
                };
                AutomationProperties.SetName(item, heading.Text);
                item.Click += (_, _) =>
                {
                    if (!ReferenceEquals(sections.Flyout, menu)) return;
                    menu.Hide();
                    FocusReader();
                    reader.Offset = new Vector(0, heading.Bounds.Y);
                };
                menu.Items.Add(item);
            }
            menu.Opening += (_, _) =>
            {
                // Use the same document coordinates as the jump above. Reflow can move every heading.
                var bottom = reader.Extent.Height - reader.Viewport.Height;
                var atEnd = bottom > 1 && reader.Offset.Y >= bottom - 1;
                var active = 0;
                for (var i = 1; i < _document.Headings.Count; i++)
                {
                    if (!atEnd && _document.Headings[i].Bounds.Y > reader.Offset.Y + 1) break;
                    active = i;
                }
                var index = 0;
                foreach (var entry in menu.Items.OfType<MenuItem>())
                    entry.IsChecked = index++ == active;
            };
            sections.Flyout = menu;
        }
        string[] PassageTerms(HelpDocument document, bool includeTitle)
        {
            var title = HelpCenterViewModel.FoldWidth(document.Title);
            var terms = HelpCenterViewModel.SearchTerms(search.Text);
            var body = terms.Where(term => !title.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
            return includeTitle && body.Length == 0 ? terms : body;
        }

        void OpenResult(HelpDocument document, bool keyboard = true)
        {
            viewModel.Open(document);
            if (keyboard || compact) FocusReader();
            var terms = PassageTerms(document, includeTitle: false);
            if (terms.Length == 0) return;
            reader.UpdateLayout();
            _document.RevealMatch(reader, terms);
            SaveReadingPosition();
            UpdateMatches();
        }
        static HelpTreeNode? Row(object? source) =>
            (source as Control)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext as HelpTreeNode;

        // Focusing a clipped row can scroll it away from the original hit point before release.
        (HelpTreeNode Row, Point Start)? pressed = null;
        _tree.AddHandler(PointerPressedEvent, (_, e) =>
        {
            pressed = e.Pointer.Type == PointerType.Mouse &&
                e.GetCurrentPoint(_tree).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed &&
                Row(e.Source) is { Document: not null } row ? (row, e.GetPosition(_tree)) : null;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _tree.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            var click = pressed;
            pressed = null;
            if (click is not { } origin || e.Pointer.Type != PointerType.Mouse ||
                e.InitialPressMouseButton != MouseButton.Left || !ReferenceEquals(_tree.SelectedItem, origin.Row) ||
                ((Vector)(e.GetPosition(_tree) - origin.Start)).Length > 4) return;
            OpenResult(origin.Row.Document!, keyboard: false);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _tree.Tapped += (_, e) =>
        {
            if (e.Pointer.Type != PointerType.Mouse && Row(e.Source)?.Document is { } document)
                OpenResult(document, keyboard: false);
        };

        void Translate()
        {
            var labels = viewModel.Labels;
            AutomationProperties.SetName(dismiss, labels.Dismiss);
            ToolTip.SetTip(dismiss, labels.Dismiss);
            AutomationProperties.SetName(sections, labels.Sections);
            ToolTip.SetTip(sections, labels.Sections);
            AutomationProperties.SetName(back, labels.Back);
            AutomationProperties.SetName(forward, labels.Forward);
            ToolTip.SetTip(back, $"{labels.Back} (Alt+←)");
            ToolTip.SetTip(forward, $"{labels.Forward} (Alt+→)");
            AutomationProperties.SetName(previousMatch, labels.PreviousMatch);
            AutomationProperties.SetName(nextMatch, labels.NextMatch);
            ToolTip.SetTip(previousMatch, $"{labels.PreviousMatch} (Shift+F3)");
            ToolTip.SetTip(nextMatch, $"{labels.NextMatch} (F3)");
            search.PlaceholderText = labels.Search;
            AutomationProperties.SetName(search, labels.Search);
            AutomationProperties.SetName(clear, labels.ClearSearch);
            ToolTip.SetTip(clear, labels.ClearSearch);
            AutomationProperties.SetName(languagePicker, labels.Language);
            empty.Text = labels.NoMatches;
            ShowContents(browsing);
        }
        string? filteredQuery = null;
        void Filter()
        {
            filteredQuery = search.Text;
            _document.ClearMatch();
            UpdateMatches();
            clear.IsVisible = !string.IsNullOrEmpty(search.Text);
            search.Padding = new Thickness(34, 0, clear.IsVisible ? 38 : 8, 0);
            var nodes = viewModel.Search(search.Text);
            _tree.ItemsSource = nodes;
            _tree.SelectedItem = string.IsNullOrWhiteSpace(search.Text)
                ? FindDocument(nodes, viewModel.CurrentDocument) : nodes.FirstOrDefault();
            empty.IsVisible = nodes.Count == 0;
        }
        // TextChanged can still be queued when a keyboard command arrives.
        IReadOnlyList<HelpTreeNode> Results()
        {
            if (filteredQuery != search.Text) Filter();
            return (IReadOnlyList<HelpTreeNode>)_tree.ItemsSource!;
        }
        search.TextChanged += (_, _) =>
        {
            if (filteredQuery != search.Text) Filter();
        };
        search.GotFocus += (_, _) =>
        {
            // Enter in the search field opens the first match, even after reading another result.
            if (!string.IsNullOrWhiteSpace(search.Text) && _tree.ItemCount > 0)
                _tree.SelectedItem = _tree.Items[0];
        };
        bool CanForwardQueryEdit(KeyEventArgs e)
        {
            if (!_tree.IsKeyboardFocusWithin) return false;
            if (e.Key == Key.Back)
                return e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Alt : KeyModifiers.Control);

            var shortcuts = Application.Current?.PlatformSettings?.HotkeyConfiguration;
            if (shortcuts is null) return false;
            return (search.CanUndo && shortcuts.Undo.Any(gesture => gesture.Matches(e))) ||
                   (search.CanRedo && shortcuts.Redo.Any(gesture => gesture.Matches(e)));
        }

        bool ResumeQuery()
        {
            if (!_tree.IsKeyboardFocusWithin || string.IsNullOrWhiteSpace(search.Text) ||
                !search.Focus(NavigationMethod.Directional)) return false;
            search.SelectionStart = search.SelectionEnd = search.CaretIndex = search.Text.Length;
            return true;
        }
        _tree.AddHandler(TextInputEvent, (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Text) || e.Text.Any(char.IsControl) || !ResumeQuery()) return;
            search.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = e.Text });
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        void FindGuide()
        {
            ShowContents(true);
            search.Focus();
            search.SelectAll();
        }
        toggle.Click += (_, _) =>
        {
            if (browsing) FocusReader();
            else FindGuide();
        };
        Key? returningArrow = null;
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (returningArrow == e.Key) returningArrow = null;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        search.LostFocus += (_, _) => returningArrow = null;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (languagePicker.IsDropDownOpen) return;
            if (returningArrow == e.Key && search.IsFocused && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                FindGuide();
            }
            else if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Left or Key.Right)
            {
                Move(e.Key == Key.Right);
            }
            else if (e.Key == Key.F3 && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift &&
                     reader.IsEffectivelyVisible)
            {
                var previous = e.KeyModifiers == KeyModifiers.Shift;
                if (!_document.MoveMatch(reader, previous))
                {
                    if (!reader.IsKeyboardFocusWithin || string.IsNullOrWhiteSpace(search.Text) ||
                        viewModel.CurrentDocument is not { } guide ||
                        !Results().Any(result => result.Document == guide) ||
                        !_document.ResumeMatch(reader, PassageTerms(guide, includeTitle: true), previous)) return;
                }
                // Showing the match counter can wrap the toolbar and resize the viewport.
                // Restore the new match, not the reading position from before the jump.
                SaveReadingPosition();
                FocusReader();
            }
            else if (e.Key == Key.A && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && ResumeQuery())
            {
                search.SelectAll();
            }
            else if (((e.Key == Key.V && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta) ||
                      (e.Key == Key.Insert && e.KeyModifiers == KeyModifiers.Shift)) && ResumeQuery())
            {
                search.Paste();
            }
            else if (CanForwardQueryEdit(e) && ResumeQuery())
            {
                search.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = KeyDownEvent, Key = e.Key, KeyModifiers = e.KeyModifiers
                });
            }
            else if (e.Key == Key.F6 && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            {
                if (reader.IsKeyboardFocusWithin || matches.IsKeyboardFocusWithin || (compact && !browsing))
                {
                    ShowContents(true);
                    search.Focus(NavigationMethod.Directional);
                }
                else FocusReader();
            }
            else if ((reader.IsKeyboardFocusWithin || matches.IsKeyboardFocusWithin || (toggle.IsFocused && !browsing))
                     && ((e.KeyModifiers == KeyModifiers.None && e.Key is Key.PageUp or Key.PageDown) ||
                         (e.KeyModifiers is KeyModifiers.None or KeyModifiers.Control && e.Key is Key.Home or Key.End)))
            {
                var page = Math.Max(1, reader.Viewport.Height - 24);
                var bottom = Math.Max(0, reader.Extent.Height - reader.Viewport.Height);
                var offset = e.Key switch
                {
                    Key.Home => 0,
                    Key.End => bottom,
                    Key.PageUp => reader.Offset.Y - page,
                    _ => reader.Offset.Y + page,
                };
                reader.Offset = new Vector(reader.Offset.X, Math.Clamp(offset, 0, bottom));
            }
            else if (e.KeyModifiers != KeyModifiers.None) return;
            else if (e.Key is Key.BrowserBack or Key.BrowserForward)
            {
                Move(e.Key == Key.BrowserForward);
            }
            else if (e.Key == Key.Back && search.Text is { Length: > 0 } query && ResumeQuery())
            {
                search.SelectionStart = System.Globalization.StringInfo.ParseCombiningCharacters(query)[^1];
                search.SelectedText = string.Empty;
            }
            else if (search.IsFocused &&
                     (e.Key == Key.Down || (e.Key == Key.Up && !string.IsNullOrWhiteSpace(search.Text))))
            {
                var results = Results();
                if (results.Count == 0) return;
                var index = e.Key == Key.Down ? 0 : results.Count - 1;
                // A queued TextChanged may leave the previous query's containers in the tree.
                if (!ReferenceEquals(_tree.ContainerFromIndex(index)?.DataContext, results[index])) _tree.UpdateLayout();
                if (_tree.ContainerFromIndex(index) is not TreeViewItem target || !ReferenceEquals(target.DataContext, results[index])) return;
                _tree.SelectedItem = results[index];
                target.Focus(NavigationMethod.Directional);
                target.BringIntoView();
            }
            else if ((e.Key == Key.Up && _tree.ContainerFromIndex(0) is TreeViewItem { IsFocused: true }) ||
                     (e.Key == Key.Down && !string.IsNullOrWhiteSpace(search.Text) && _tree.ItemCount > 0 &&
                      _tree.ContainerFromIndex(_tree.ItemCount - 1) is TreeViewItem { IsFocused: true }))
            {
                if (search.Focus(NavigationMethod.Directional))
                {
                    returningArrow = e.Key;
                    search.SelectAll();
                }
            }
            else if (e.Key == Key.Escape && e.Source is SelectableTextBlock code && reader.IsKeyboardFocusWithin)
            {
                code.ClearSelection();
                FocusReader();
            }
            else if (e.Key == Key.Escape && _document.MatchCount > 0 &&
                     (reader.IsKeyboardFocusWithin || matches.IsKeyboardFocusWithin))
            {
                reader.Focus(NavigationMethod.Directional);
                _document.ClearMatch();
                UpdateMatches();
            }
            else if (e.Key == Key.Escape && (searchRow.IsKeyboardFocusWithin || _tree.IsKeyboardFocusWithin))
            {
                if (string.IsNullOrEmpty(search.Text)) FocusReader();
                else ClearSearch();
            }
            else if (e.Key == Key.Escape && compact && browsing)
            {
                FocusReader();
            }
            else if (_tree.IsKeyboardFocusWithin && e.Key == Key.Enter
                     && _tree.SelectedItem is HelpTreeNode { Document: { } selected })
            {
                OpenResult(selected);
            }
            else if (search.IsFocused && e.Key == Key.Enter && !string.IsNullOrWhiteSpace(search.Text))
            {
                if (Results().FirstOrDefault()?.Document is { } match) OpenResult(match);
                else search.SelectAll();
            }
            else return;
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 640;
            if (compact == narrow) return;
            compact = narrow;
            grid.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "280,*");
            Grid.SetColumn(right, narrow ? 0 : 1);
            _document.Margin = narrow ? new Thickness(16) : new Thickness(30, 24);
            var restoreFocus = toggle.IsFocused;
            ShowContents(narrow && left.IsKeyboardFocusWithin, resizing: true);
            if (restoreFocus) search.Focus(NavigationMethod.Directional);
        };
        Loaded += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null)
            {
                if (compact) toggle.Focus();
                else search.Focus();
            }
        };
        Translate();
        Filter();

        viewModel.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(HelpCenterViewModel.SelectedLanguage))
            {
                Translate();
                search.Clear();
                Filter();
                languagePicker.SelectedItem = viewModel.SelectedLanguage;
            }
            if (change.PropertyName == nameof(HelpCenterViewModel.CurrentDocument))
            {
                SaveReadingPosition();
                UpdateHistory();
                if (compact && browsing)
                {
                    ShowContents(false);
                    toggle.Focus();
                }
                AutomationProperties.SetName(reader, viewModel.CurrentDocument?.Title ?? viewModel.Labels.Read);
                var current = FindDocument(_tree.ItemsSource!.Cast<HelpTreeNode>(), viewModel.CurrentDocument);
                if (current is null && !string.IsNullOrEmpty(search.Text))
                {
                    search.Clear();
                    Filter();
                }
                else _tree.SelectedItem = current;
                if (displayed != viewModel.CurrentDocument)
                {
                    changingDocument = true;
                    try
                    {
                        displayed = viewModel.CurrentDocument;
                        _document.SetDocument(displayed, viewModel.Labels);
                        UpdateSections();
                        UpdateMatches();
                        reader.UpdateLayout();
                        _document.Restore(reader, displayed is null ? default : readingPositions.GetValueOrDefault(displayed));
                    }
                    finally { changingDocument = false; }
                }
            }
            if (change.PropertyName == nameof(HelpCenterViewModel.Status))
                UpdateStatus();
        };
        AutomationProperties.SetName(reader, viewModel.CurrentDocument?.Title ?? viewModel.Labels.Read);
        _document.SetDocument(viewModel.CurrentDocument, viewModel.Labels);
        UpdateSections();
    }

    private static HelpTreeNode? FindDocument(IEnumerable<HelpTreeNode> nodes, HelpDocument? document)
    {
        foreach (var node in nodes)
        {
            if (document is not null && node.Document == document) return node;
            if (FindDocument(node.Children, document) is { } found) return found;
        }
        return null;
    }
}
