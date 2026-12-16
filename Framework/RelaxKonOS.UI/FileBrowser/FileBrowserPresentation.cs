using RelaxKonOS.UI.Imaging;
using System.Collections;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace RelaxKonOS.UI.FileBrowser;

/// <summary>Shared view layouts and background rubber-band selection for both file browsers.</summary>
public sealed class FileBrowserPresentation
{
    /// <summary>Visible card results, or null when filtering the regular file list.</summary>
    public Func<IReadOnlyList<Control>?>? FilterCards { get; init; }

    private readonly Grid _host;
    private readonly DataGrid _details;
    private readonly Func<bool> _enabled;
    private readonly Func<object, string?>? _describeEntry;
    private readonly Canvas _overlay = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly Border _box = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(40, 60, 140, 220)),
        BorderBrush = new SolidColorBrush(Color.FromRgb(60, 140, 220)), BorderThickness = new Thickness(1),
        IsVisible = false,
    };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly HashSet<object> _initial = [];
    private readonly HashSet<object> _hits = [];
    private readonly Dictionary<object, Rect> _geometry = [];
    private bool _syncing;
    private Point? _start;
    private Point _position;
    private IPointer? _pointer;
    private bool _extend;
    private ExplorerViewMode _mode;

    public ListBox Items { get; } = new()
    {
        IsVisible = false, Focusable = true, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    public FileBrowserPresentation(Grid host, DataGrid details, Func<bool> enabled, Func<object, string?>? describeEntry = null)
    {
        _host = host;
        _details = details;
        _enabled = enabled;
        _describeEntry = describeEntry;
        // Selection belongs to files. Hide the spreadsheet-style cell currency/focus visuals.
        details.Styles.Add(new Style(s => s.OfType<DataGridCell>().Class(":focus").Template().OfType<Grid>().Name("FocusVisual"))
        {
            Setters = { new Setter(Visual.IsVisibleProperty, false) },
        });
        details.Styles.Add(new Style(s => s.OfType<DataGridCell>().Class(":current").Template().OfType<Avalonia.Controls.Shapes.Rectangle>().Name("CurrencyVisual"))
        {
            Setters = { new Setter(Visual.IsVisibleProperty, false) },
        });
        // File selection uses the row highlight alone; no additional focus outline.
        details.Styles.Add(new Style(s => s.OfType<DataGridRow>())
        {
            Setters =
            {
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                new Setter(TemplatedControl.BorderBrushProperty, Brushes.Transparent),
            },
        });
        Items.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        Items.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters = { new Setter(Layoutable.HorizontalAlignmentProperty, HorizontalAlignment.Left) },
        });
        Items.ItemsSource = details.ItemsSource;
        Items.ContextMenu = details.ContextMenu;
        Items.SelectionChanged += (_, _) => SyncSelection(Items.SelectedItems!, details.SelectedItems);
        details.SelectionChanged += (_, _) => SyncSelection(details.SelectedItems, Items.SelectedItems!);
        details.PropertyChanged += (_, e) =>
        {
            if (e.Property == DataGrid.ItemsSourceProperty)
            {
                End();
                _syncing = true;
                try { Items.SelectedItems!.Clear(); Items.ItemsSource = details.ItemsSource; }
                finally { _syncing = false; }
            }
            if (e.Property == DataGrid.SelectionModeProperty) UpdateSelectionMode();
        };
        UpdateSelectionMode();
        host.Children.Add(Items);
        _overlay.Children.Add(_box);
        host.Children.Add(_overlay);
        host.AddHandler(InputElement.PointerPressedEvent, Pressed, RoutingStrategies.Tunnel);
        host.AddHandler(InputElement.PointerMovedEvent, Moved, RoutingStrategies.Tunnel);
        host.AddHandler(InputElement.PointerReleasedEvent, Released, RoutingStrategies.Tunnel);
        host.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || _start is null) return;
            End();
            SetSelection(_initial.ToArray());
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        host.PointerCaptureLost += (_, _) => End();
        host.DetachedFromVisualTree += (_, _) => End();
        _timer.Tick += (_, _) => UpdateBand();
    }

    private void UpdateSelectionMode() => Items.SelectionMode = _details.SelectionMode == DataGridSelectionMode.Single
        ? SelectionMode.Single : SelectionMode.Multiple;

    private void SyncSelection(IList source, IList target)
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            var snapshot = source.Cast<object>().ToArray();
            if (ReferenceEquals(target, _details.SelectedItems) && _details.SelectionMode == DataGridSelectionMode.Single)
            {
                _details.SelectedItem = snapshot.FirstOrDefault();
                return;
            }
            foreach (var item in target.Cast<object>().Except(snapshot).ToArray()) target.Remove(item);
            foreach (var item in snapshot) if (!target.Contains(item)) target.Add(item);
        }
        finally { _syncing = false; }
    }

    public void SetMode(ExplorerViewMode mode)
    {
        End();
        _mode = mode;
        var selection = _details.SelectedItems.Cast<object>().ToArray();
        var list = mode == ExplorerViewMode.List;
        Items.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, list ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
        Items.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, list ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        Items.Styles.Clear();
        Items.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(Layoutable.HorizontalAlignmentProperty, HorizontalAlignment.Left),
                new Setter(TemplatedControl.PaddingProperty, list ? new Thickness(4, 1) : new Thickness(12, 6)),
            },
        });
        Items.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel
        {
            Orientation = list ? Orientation.Vertical : Orientation.Horizontal,
        });
        // Reuse the actual name-cell template, including rename editors, cut opacity and link icons.
        var template = ((DataGridTemplateColumn)_details.Columns[0]).CellTemplate!;
        Items.ItemTemplate = new FuncDataTemplate<object>((entry, _) =>
        {
            var content = template.Build(entry)!;
            content.DataContext = entry;
            var large = mode == ExplorerViewMode.LargeIcons;
            content.Width = mode == ExplorerViewMode.List ? 260 : large ? 128 : 210;
            if (list)
            {
                content.Height = 24;
                content.Margin = new Thickness(0);
            }
            if (large && content is Grid grid)
            {
                // Give every icon the same tile and label area, independent of name length.
                grid.Margin = new Thickness(0);
                grid.Height = 104;
                grid.VerticalAlignment = VerticalAlignment.Top;
                grid.ColumnSpacing = 0;
                grid.RowSpacing = 4;
                grid.ColumnDefinitions = new ColumnDefinitions("*");
                grid.RowDefinitions = new RowDefinitions("64,*");
                foreach (var child in grid.Children)
                {
                    Grid.SetColumn(child, 0);
                    Grid.SetRow(child, child is ExplorerIcon ? 0 : 1);
                    child.HorizontalAlignment = HorizontalAlignment.Center;
                    if (child is ExplorerIcon)
                    {
                        child.Width = child.Height = 48;
                        child.VerticalAlignment = VerticalAlignment.Center;
                    }
                    else
                    {
                        child.HorizontalAlignment = HorizontalAlignment.Stretch;
                        child.VerticalAlignment = VerticalAlignment.Top;
                        child.Margin = new Thickness(4, 0);
                    }
                    if (child is TextBlock text) { text.MaxLines = 2; text.TextWrapping = TextWrapping.Wrap; text.TextAlignment = TextAlignment.Center; }
                }
            }
            if (_describeEntry?.Invoke(entry) is not { } description) return content;

            var capacity = new TextBlock
            {
                Text = description,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = large ? TextAlignment.Center : TextAlignment.Left,
                Margin = large ? new Thickness(4, 0) : new Thickness(list ? 30 : 42, 0, 0, 0),
            };
            ToolTip.SetTip(capacity, capacity.Text);
            return new StackPanel { Width = content.Width, Children = { content, capacity } };
        });
        _details.IsVisible = mode == ExplorerViewMode.Details;
        Items.IsVisible = !_details.IsVisible;
        foreach (var entry in selection) if (!Items.SelectedItems!.Contains(entry)) Items.SelectedItems.Add(entry);
    }

    public void Focus() { if (_details.IsVisible) _details.Focus(); else Items.Focus(); }

    public void AttachSelectionMenu(ContextMenu? entries, ContextMenu? background, Action prepareEntries)
    {
        foreach (var menu in new[] { entries, background }.Distinct())
            menu?.AddHandler(InputElement.KeyUpEvent, (_, e) =>
            {
                if (e.Key == Key.Apps && e.KeyModifiers == KeyModifiers.None) e.Handled = true;
            }, RoutingStrategies.Tunnel);

        _host.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Handled || !(e.Key == Key.Apps && e.KeyModifiers == KeyModifiers.None ||
                e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift)) return;
            if (e.Source is TextBox || e.Source is Visual source && source.FindAncestorOfType<TextBox>() != null) return;
            Control list = _details.IsEffectivelyVisible ? _details : Items;
            if (!list.IsKeyboardFocusWithin || !_enabled()) return;
            var selected = _details.SelectedItems;
            var menu = selected.Count == 0 ? background : entries;
            if (menu is null) return;
            e.Handled = true;
            if (menu.IsOpen) return;
            list.ContextMenu = menu;
            // Open(control) skips the pointer menu's Opening callback.
            if (menu == entries) prepareEntries();
            var anchor = list.GetVisualDescendants().OfType<Control>().FirstOrDefault(row =>
                row is DataGridRow or ListBoxItem && row.IsEffectivelyVisible && selected.Contains(row.DataContext)) ?? list;
            var placement = menu.Placement;
            var previousTarget = menu.PlacementTarget;
            menu.Placement = anchor == list ? PlacementMode.Center : PlacementMode.Bottom;
            menu.PlacementTarget = anchor;
            try { menu.Open(list); }
            finally
            {
                menu.PlacementTarget = previousTarget;
                menu.Placement = placement;
            }
            menu.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsVisible && item.IsEffectivelyEnabled)
                ?.Focus(NavigationMethod.Tab);
        }, RoutingStrategies.Tunnel);
    }

    public static void LayoutCommands(Button more, bool visible, params ReadOnlySpan<(Button Button, MenuItem Item)> commands)
    {
        foreach (var (command, item) in commands)
        {
            if (command.IsVisible == visible) continue;
            if (more.Flyout is { IsOpen: true } menu)
            {
                menu.Hide();
                more.Focus(NavigationMethod.Directional);
            }
            else if (!visible && command.IsKeyboardFocusWithin && more.Focus(NavigationMethod.Directional))
                ResumeInOverflow(more, item);

            command.IsVisible = visible;
        }
    }

    private static void ResumeInOverflow(Button more, MenuItem item)
    {
        var menu = more.Flyout!;
        menu.Opened += OnOpened;
        more.LostFocus += OnLostFocus;
        void Detach()
        {
            menu.Opened -= OnOpened;
            more.LostFocus -= OnLostFocus;
        }
        void OnLostFocus(object? sender, RoutedEventArgs args)
        {
            if (!menu.IsOpen) Detach();
        }
        void OnOpened(object? sender, EventArgs args)
        {
            Detach();
            Dispatcher.UIThread.Post(() =>
            {
                if (menu.IsOpen && item.IsEffectivelyVisible && item.IsEffectivelyEnabled)
                    item.Focus(NavigationMethod.Directional);
            }, DispatcherPriority.Background);
        }
    }

    public static void LayoutSearch(double width, Control inlineHost, TextBox inlineInput,
        Button button, Flyout flyout, TextBox popupInput)
    {
        var compact = width < 600;
        var source = button.IsVisible ? popupInput : inlineInput;
        var transfer = compact != button.IsVisible && source.IsFocused;
        var selection = (source.SelectionStart, source.SelectionEnd);
        if (compact != button.IsVisible) flyout.Hide();
        button.IsVisible = compact;
        inlineHost.IsVisible = !compact;
        inlineInput.Width = Math.Clamp(width * 0.24, 140, 260);
        if (!transfer) return;

        // Wait for the compact button to be arranged before anchoring its popup.
        if (compact)
        {
            if (!button.Focus()) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!button.IsVisible || !button.IsFocused || !button.IsEffectivelyVisible) return;
                flyout.ShowAt(button);
                RestoreSelection(popupInput);
            }, DispatcherPriority.Loaded);
        }
        else RestoreSelection(inlineInput);

        void RestoreSelection(TextBox target)
        {
            if (!target.IsFocused && !target.Focus()) return;
            target.SelectionStart = selection.SelectionStart;
            target.SelectionEnd = selection.SelectionEnd;
        }
    }

    // Register after the marquee handler so a drag can restore its original selection first.
    public void AttachListEscape(Func<bool> editing, Func<bool> filtered, Action<object?, RoutedEventArgs> clearFilter)
    {
        var escaping = false;
        _host.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None ||
                !_enabled() || editing()) return;
            if (!escaping)
            {
                if (_details.SelectedItems.Count > 1) ClearSelection();
                else if (filtered()) clearFilter(_host, e);
                else return;
                escaping = true;
            }
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        _host.AddHandler(InputElement.KeyUpEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) escaping = false;
        }, RoutingStrategies.Tunnel);
        _host.LostFocus += (_, _) => escaping = false;
    }

    public void AttachFilterNavigation(TextBox filter, Action? dismiss = null)
    {
        // Move on release so holding Enter cannot open the newly focused file.
        (bool Last, string? Query, object? Entry)? pending = null;
        filter.LostFocus += (_, _) => pending = null;
        object? Target(bool last)
        {
            if (FilterCards?.Invoke() is { } cards)
                return last ? cards.LastOrDefault() : cards.FirstOrDefault();
            var entries = _details.ItemsSource?.Cast<object>();
            return last ? entries?.LastOrDefault() : entries?.FirstOrDefault();
        }
        filter.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            {
                e.Handled = true;
                var last = e.KeyModifiers == KeyModifiers.Shift;
                if (_enabled()) pending ??= (last, filter.Text, Target(last));
                return;
            }
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Down or Key.Up)) return;
            e.Handled = true;
            if (_enabled()) Navigate(Target(e.Key == Key.Up));
        }, RoutingStrategies.Tunnel);
        filter.AddHandler(InputElement.KeyUpEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || pending is not { } request) return;
            pending = null;
            e.Handled = true;
            // A refresh can replace a file with a new row at exactly the same path.
            if (e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift && _enabled() &&
                filter.Text == request.Query && ReferenceEquals(request.Entry, Target(request.Last)))
                Navigate(request.Entry);
        }, RoutingStrategies.Tunnel);

        void Navigate(object? entry)
        {
            if (entry is null)
            {
                filter.SelectAll();
                return;
            }

            dismiss?.Invoke();
            if (entry is Control card)
            {
                if (card.Focus(NavigationMethod.Directional)) card.BringIntoView();
                return;
            }
            SetSelection([entry]);
            if (_details.IsVisible)
            {
                _details.ScrollIntoView(entry, null);
                _details.Focus(NavigationMethod.Directional);
            }
            else
            {
                var index = Items.SelectedIndex;
                if (index < 0) return;
                Items.ScrollIntoView(index);
                Items.UpdateLayout();
                if (Items.ContainerFromIndex(index)?.Focus(NavigationMethod.Directional) != true)
                    Items.Focus(NavigationMethod.Directional);
            }
        }
    }

    public T? CaptureViewportAnchor<T>() where T : class
    {
        if (!_host.IsEffectivelyVisible) return null;
        Control list = _details.IsVisible ? _details : Items;
        var horizontal = _mode == ExplorerViewMode.List;
        var first = double.PositiveInfinity;
        T? anchor = null;
        foreach (var row in list.GetVisualDescendants().OfType<Control>())
        {
            if (row is not (DataGridRow or ListBoxItem) || !row.IsEffectivelyVisible ||
                row.DataContext is not T entry || row.TranslatePoint(default, list) is not { } point) continue;
            var position = horizontal ? point.X : point.Y;
            if (position < 0 || position >= first || position >= (horizontal ? list.Bounds.Width : list.Bounds.Height)) continue;
            first = position;
            anchor = entry;
        }
        return anchor;
    }

    public void RevealViewportAnchor(object entry)
    {
        if (!_host.IsEffectivelyVisible || Items.Items.Count == 0 ||
            Items.Items[^1] is not { } last || !Items.Items.Contains(entry)) return;
        _host.UpdateLayout();
        // Approach from the end so the saved row or column aligns with the leading edge.
        if (_details.IsVisible)
        {
            _details.ScrollIntoView(last, null);
            _details.ScrollIntoView(entry, null);
        }
        else
        {
            Items.ScrollIntoView(last);
            Items.ScrollIntoView(entry);
        }
    }

    public void ClearSelection() => SetSelection([]);

    private void SetSelection(object[] desired)
    {
        if (_details.SelectionMode == DataGridSelectionMode.Single)
        {
            _details.SelectedItem = desired.FirstOrDefault();
            return;
        }
        foreach (var item in _details.SelectedItems.Cast<object>().Except(desired).ToArray()) _details.SelectedItems.Remove(item);
        foreach (var item in desired) if (!_details.SelectedItems.Contains(item)) _details.SelectedItems.Add(item);
    }

    private void Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_enabled() || !e.GetCurrentPoint(_host).Properties.IsLeftButtonPressed) return;
        for (var visual = e.Source as Visual; visual is not null && visual != _host; visual = visual.GetVisualParent())
            if (visual is DataGridRow or ListBoxItem or DataGridColumnHeader or ScrollBar or TextBox or Button) return;
        _start = _position = e.GetPosition(_host);
        _pointer = e.Pointer;
        _extend = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        _initial.Clear();
        _hits.Clear();
        _geometry.Clear();
        _initial.UnionWith(_details.SelectedItems.Cast<object>());
        if (!_extend) ClearSelection();
        Focus();
        e.Pointer.Capture(_host);
        _timer.Start();
        e.Handled = true;
    }

    private void Moved(object? sender, PointerEventArgs e)
    {
        if (_start is null) return;
        _position = e.GetPosition(_host);
        UpdateBand();
        e.Handled = true;
    }

    private void UpdateBand()
    {
        if (_start is not { } start) return;
        if (!_enabled()) { End(); return; }
        var point = new Point(Math.Clamp(_position.X, 0, _host.Bounds.Width), Math.Clamp(_position.Y, 0, _host.Bounds.Height));
        var bounds = new Rect(start, point).Normalize();
        if (bounds.Width < 5 && bounds.Height < 5) return;
        _box.IsVisible = true;
        Canvas.SetLeft(_box, bounds.X); Canvas.SetTop(_box, bounds.Y);
        _box.Width = bounds.Width; _box.Height = bounds.Height;
        var active = _mode == ExplorerViewMode.Details ? (Control)_details : Items;
        var scroller = active.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (scroller is not null)
        {
            var horizontal = _mode == ExplorerViewMode.List;
            var edge = horizontal ? point.X : point.Y;
            var length = horizontal ? _host.Bounds.Width : _host.Bounds.Height;
            var step = edge < 24 ? -12 : edge > length - 24 ? 12 : 0;
            if (step != 0)
            {
                var old = scroller.Offset;
                scroller.Offset = horizontal
                    ? new Vector(Math.Clamp(old.X + step, 0, Math.Max(0, scroller.Extent.Width - scroller.Viewport.Width)), old.Y)
                    : new Vector(old.X, Math.Clamp(old.Y + step, 0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height)));
                var delta = scroller.Offset - old;
                _start = start - delta;
                foreach (var entry in _geometry.Keys.ToArray())
                {
                    var rect = _geometry[entry];
                    _geometry[entry] = new Rect(rect.Position - delta, rect.Size);
                }
                bounds = new Rect(_start.Value, point).Normalize();
            }
        }
        foreach (var container in active.GetVisualDescendants().OfType<Control>().Where(c => c is DataGridRow or ListBoxItem))
        {
            if (!container.IsVisible || container.DataContext is not { } entry || container.TranslatePoint(default, _host) is not { } origin) continue;
            _geometry[entry] = new Rect(origin, container.Bounds.Size);
        }
        _hits.Clear();
        _hits.UnionWith(_geometry.Where(pair => bounds.Intersects(pair.Value)).Select(pair => pair.Key));
        var desired = (_extend ? _initial.Concat(_hits) : _hits).Distinct().ToArray();
        if (_details.SelectionMode == DataGridSelectionMode.Single) desired = desired.Take(1).ToArray();
        SetSelection(desired);
    }

    private void Released(object? sender, PointerReleasedEventArgs e)
    {
        if (_start is null) return;
        End();
        e.Handled = true;
    }

    private void End()
    {
        _start = null;
        _timer.Stop();
        _box.IsVisible = false;
        var pointer = _pointer;
        _pointer = null;
        if (pointer?.Captured == _host) pointer.Capture(null);
    }
}
