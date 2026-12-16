using System.Globalization;
using static RelaxKonOS.Core.Input.SearchText;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace RelaxKonOS.Shell;

/// <summary>Search and keyboard behavior shared by desktop application launchers.</summary>
public static class LauncherInteraction
{
    public static void AttachSearchShortcut(Control launcher, TextBox search, Func<bool> isOpen)
    {
        // A catalog refresh can turn an empty search into a launchable result mid-press.
        search.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && isOpen())
                SuppressRepeatsUntilRelease(search, Key.Enter);
        }, RoutingStrategies.Tunnel);

        launcher.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Handled || !(e.Key == Key.F3 && e.KeyModifiers == KeyModifiers.None ||
                e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)) return;
            if (!isOpen() || !search.IsEffectivelyVisible || !search.IsEffectivelyEnabled ||
                (!search.IsFocused && !search.Focus(NavigationMethod.Directional))) return;
            search.SelectAll();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    public static void AttachFlyoutNavigation(Button anchor, Flyout flyout, Control content, bool readOnly)
    {
        void Dismiss()
        {
            flyout.Hide();
            anchor.Focus(NavigationMethod.Directional);
        }

        AttachBackNavigation(content, () => flyout.IsOpen, Dismiss);
        if (!readOnly) return;

        // Keep Escape on a read-only message instead of the launcher underneath.
        content.Focusable = true;
        flyout.Opened += (_, _) => content.Focus(NavigationMethod.Directional);
        content.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || !flyout.IsOpen) return;
            e.Handled = true;
            Dismiss();
        }, RoutingStrategies.Tunnel);
    }

    public static void AttachBackNavigation(Control launcher, Func<bool> isOpen, Action back)
    {
        launcher.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.Handled || !isOpen() || e.KeyModifiers != KeyModifiers.None ||
                e.GetCurrentPoint(launcher).Properties.PointerUpdateKind != PointerUpdateKind.XButton1Pressed) return;
            e.Handled = true;
            back();
        }, RoutingStrategies.Tunnel);

        launcher.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Handled || !isOpen() ||
                !(e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt ||
                  e.Key == Key.BrowserBack && e.KeyModifiers == KeyModifiers.None)) return;
            e.Handled = true;
            SuppressRepeatsUntilRelease(launcher, e.Key);
            back();
        }, RoutingStrategies.Tunnel);
    }

    // Do not let a held key act on the new focus target.
    private static void SuppressRepeatsUntilRelease(Control launcher, Key held)
    {
        if (TopLevel.GetTopLevel(launcher) is not { } host) return;
        void IgnoreRepeat(object? sender, KeyEventArgs key)
        {
            if (key.Key == held) key.Handled = true;
        }
        void Release(object? sender, KeyEventArgs key)
        {
            if (key.Key == held) Reset();
        }
        void Cancel(object? sender, EventArgs args) => Reset();
        void Reset()
        {
            host.RemoveHandler(InputElement.KeyDownEvent, IgnoreRepeat);
            host.RemoveHandler(InputElement.KeyUpEvent, Release);
            launcher.DetachedFromVisualTree -= Cancel;
            if (host is Window window) window.Deactivated -= Cancel;
        }
        host.AddHandler(InputElement.KeyDownEvent, IgnoreRepeat, RoutingStrategies.Tunnel);
        host.AddHandler(InputElement.KeyUpEvent, Release, RoutingStrategies.Tunnel, handledEventsToo: true);
        launcher.DetachedFromVisualTree += Cancel;
        if (host is Window window) window.Deactivated += Cancel;
    }

    public static ContextMenu PinMenu(Func<MenuItem> action) => new LauncherPinMenu(action);

    private sealed class LauncherPinMenu : ContextMenu
    {
        protected override Type StyleKeyOverride => typeof(ContextMenu);
        private readonly Func<MenuItem> _action;

        public LauncherPinMenu(Func<MenuItem> action)
        {
            _action = action;
            ContextMenuKeyboard.HandleRelease(this);
            Opening += (_, _) => Populate();
        }

        private void Populate() => ItemsSource = new[] { _action() };

        public void RestoreSearchOnClose(TextBox search)
        {
            void RestoreFocus(object? sender, RoutedEventArgs args)
            {
                Closed -= RestoreFocus;
                // Removing a pin can detach the opener before the popup restores focus.
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (search.IsEffectivelyVisible && TopLevel.GetTopLevel(search) is { } root &&
                        root.FocusManager?.GetFocusedElement() == null)
                        search.Focus(NavigationMethod.Directional);
                });
            }
            Closed += RestoreFocus;
        }

        public void OpenFromKeyboard(Button tile, TextBox search)
        {
            tile.BringIntoView();
            // Open(tile) skips Opening. Resolve the current pin state for every invocation.
            Populate();
            RestoreSearchOnClose(search);
            var previous = Placement;
            Placement = PlacementMode.Bottom;
            try { Open(tile); }
            finally { Placement = previous; }
            Items.OfType<MenuItem>().First().Focus(NavigationMethod.Tab);
        }
    }

    // Search every occurrence: an embedded hit can precede a later word start.
    internal static int FindWordStart(string title, string term, int match)
    {
        for (; match >= 0 && match < title.Length; match = title.IndexOf(term, match + 1, StringComparison.CurrentCultureIgnoreCase))
            if (match == 0 || char.IsWhiteSpace(title[match - 1]) || char.IsPunctuation(title[match - 1]))
                return match;
        return -1;
    }

    /// <summary>Preserves catalog order within each match group and for empty queries.</summary>
    public static IEnumerable<T> Search<T>(IEnumerable<T> apps, string text,
        Func<T, string> name, Func<T, string> id, Func<T, string?> description)
    {
        var terms = FoldWidth(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return apps;
        var query = string.Join(' ', terms);
        const StringComparison localized = StringComparison.CurrentCultureIgnoreCase;
        const StringComparison identifier = StringComparison.OrdinalIgnoreCase;

        int Rank(T app)
        {
            var title = FoldWidth(name(app));
            var key = FoldWidth(id(app));
            if (title.Equals(query, localized) || key.Equals(query, identifier)) return 0;
            if (title.StartsWith(query, localized)) return 1;
            var match = title.IndexOf(query, localized);
            if (FindWordStart(title, query, match) >= 0) return 2;
            if (match >= 0 && terms.Length == 1) return 4;
            if (match < 0 && key.Contains(query, identifier)) return 5;

            // Enter launches the first hit. Prefer complete sets of title word prefixes
            // over incidental substrings, then matches requiring the ID or description.
            var rank = 3;
            string? details = null;
            foreach (var term in terms)
            {
                var index = title.IndexOf(term, localized);
                if (index >= 0)
                {
                    if (rank == 3 && FindWordStart(title, term, index) < 0) rank = match >= 0 ? 4 : 6;
                    continue;
                }
                if (key.Contains(term, identifier)) rank = Math.Max(rank, 7);
                else if ((details ??= FoldWidth(description(app) ?? "")).Contains(term, localized)) rank = 8;
                else return -1;
            }
            return rank;
        }

        return apps.Select(app => (App: app, Rank: Rank(app))).Where(item => item.Rank >= 0)
            .OrderBy(item => item.Rank).Select(item => item.App);
    }

    private static void RevealBeforeActivation(Control items, ScrollViewer scroller)
    {
        // Pointer paging can move a keyboard-focused button completely out of sight.
        Key? revealing = null;
        items.AddHandler(InputElement.LostFocusEvent, (_, _) => revealing = null, RoutingStrategies.Tunnel);
        items.AddHandler(InputElement.KeyUpEvent, (_, e) =>
        {
            if (e.Key != revealing) return;
            revealing = null;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        items.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Enter or Key.Space) ||
                e.Source is not Button { IsFocused: true } button) return;
            if (revealing == e.Key)
            {
                e.Handled = true;
                return;
            }
            if (button.TranslatePoint(default, scroller) is not { } origin) return;
            static bool NeedsScroll(double start, double size, double span, double extent) =>
                extent > span + 0.5 && (size <= span + 0.5
                    ? start < -0.5 || start + size > span + 0.5
                    // An oversized button can never fit. Reveal it once when fully offscreen.
                    : start >= span || start + size <= 0);

            if (!NeedsScroll(origin.Y, button.Bounds.Height, scroller.Viewport.Height, scroller.Extent.Height) &&
                !NeedsScroll(origin.X, button.Bounds.Width, scroller.Viewport.Width, scroller.Extent.Width)) return;
            revealing = e.Key;
            e.Handled = true;
            button.BringIntoView();
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>Move focus along the taskbar without activating a window.</summary>
    public static void AttachTaskbarNavigation(ItemsControl items, ScrollViewer scroller, bool vertical = false)
    {
        // The Dock places default shortcuts beside the running groups in the same strip.
        // Search the whole strip while keeping Home, End and paging scoped to the groups.
        var strip = scroller.Content as Control ?? items;
        KeepFocusVisible(strip, scroller);
        new WindowTitleSearch().AttachButtonSearch(strip, () => NavigableButtons(strip),
            b => AutomationProperties.GetName(b) ?? string.Empty);
        AttachButtonNavigation(items, vertical);
        items.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.PageUp or Key.PageDown) ||
                e.Source is not Button current) return;
            var buttons = NavigableButtons(items);
            var index = Array.IndexOf(buttons, current);
            if (index < 0) return;

            // Keep one button of overlap. A very narrow strip still advances by one.
            var step = e.Key == Key.PageDown ? 1 : -1;
            var span = vertical ? scroller.Viewport.Height : scroller.Viewport.Width;
            var start = current.TranslatePoint(default, items);
            if (start is null || span <= 0) return;
            var target = current;
            for (var i = index + step; i >= 0 && i < buttons.Length; i += step)
            {
                var candidate = buttons[i];
                if (candidate.TranslatePoint(default, items) is not { } point) break;
                var distance = vertical ? Math.Abs(point.Y - start.Value.Y) : Math.Abs(point.X - start.Value.X);
                var end = step > 0 ? candidate : current;
                var extent = distance + (vertical ? end.Bounds.Height : end.Bounds.Width);
                if (extent > span && target != current) break;
                target = candidate;
            }
            e.Handled = true;
            if (target.IsFocused || target.Focus(NavigationMethod.Directional)) target.BringIntoView();
        }, RoutingStrategies.Tunnel);
    }

    private static Button[] NavigableButtons(Control items) => items.GetVisualDescendants().OfType<Button>()
        .Where(button => button.Focusable && button.IsEffectivelyVisible && button.IsEffectivelyEnabled)
        .ToArray();

    /// <summary>Navigate a strip of visible actions without invoking their commands.</summary>
    public static void AttachButtonNavigation(Control items, bool vertical = false, bool arrowsOnly = false)
    {
        items.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Handled || e.Source is not Button current) return;
            if (!arrowsOnly && ContextMenuKeyboard.IsShortcut(e) && current.ContextMenu is TaskbarWindowMenu actions)
            {
                e.Handled = actions.OpenForButton(current);
                return;
            }
            if (e.KeyModifiers != KeyModifiers.None) return;
            // A preview strip may already have handled this key earlier in the tunnel.
            if (!arrowsOnly && e.Key == (vertical ? Key.Right : Key.Up) && current.ContextMenu is TaskbarWindowMenu menu)
            {
                e.Handled = menu.TryOpenGroup(current);
                return;
            }
            var previous = vertical ? Key.Up : Key.Left;
            var next = vertical ? Key.Down : Key.Right;
            if (e.Key != previous && e.Key != next && (arrowsOnly || e.Key is not (Key.Home or Key.End))) return;

            var buttons = NavigableButtons(items);
            var index = Array.IndexOf(buttons, current);
            if (index < 0) return;
            var target = e.Key switch
            {
                Key.Home => buttons[0],
                Key.End => buttons[^1],
                _ => buttons[Math.Clamp(index + (e.Key == next ? 1 : -1), 0, buttons.Length - 1)]
            };
            e.Handled = target.IsFocused || target.Focus(NavigationMethod.Directional);
            if (e.Handled) target.BringIntoView();
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>Reveal focused buttons after layout changes and before keyboard activation.</summary>
    public static void KeepFocusVisible(Control items, ScrollViewer scroller)
    {
        RevealBeforeActivation(items, scroller);
        scroller.ScrollChanged += (_, args) =>
        {
            // Leave deliberate wheel and touch scrolling alone.
            if (args.ExtentDelta == default && args.ViewportDelta == default) return;
            if (items.IsKeyboardFocusWithin && scroller.IsEffectivelyVisible)
                items.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.IsFocused)?.BringIntoView();
        };
    }

    /// <summary>Reveal the newly active group without moving focus or interrupting keyboard navigation.</summary>
    public static void RevealActiveTask(ItemsControl tasks, Func<Button, bool> isActive)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!tasks.IsAttachedToVisualTree() || !tasks.IsEffectivelyVisible ||
                tasks.FindAncestorOfType<ScrollViewer>() is not { IsKeyboardFocusWithin: false }) return;
            tasks.UpdateLayout();
            NavigableButtons(tasks).FirstOrDefault(isActive)?.BringIntoView();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private static void ClipTaskbarEdges(ScrollViewer strip, double slotWidth)
    {
        // Keep every button in layout for paging and keyboard navigation. Only whole
        // buttons inside the viewport should paint or receive pointer actions.
        if (strip.Content is not Control apps) return;
        var width = strip.Viewport.Width;
        if (strip.Extent.Width <= width + 0.5 || width < slotWidth)
        {
            apps.Clip = null;
            return;
        }
        var left = strip.Offset.X;
        var right = left + width;
        var start = left;
        var end = right;
        foreach (var button in apps.GetVisualDescendants().OfType<Button>())
        {
            if (!button.IsEffectivelyVisible || button.TranslatePoint(default, apps) is not { } point) continue;
            var edge = point.X + button.Bounds.Width;
            if (point.X < left - 0.5 && edge > left) start = edge;
            if (edge > right + 0.5 && point.X < right) end = point.X;
        }
        apps.Clip = end - start >= slotWidth - 0.5
            ? new RectangleGeometry(new Rect(start, 0, end - start, apps.Bounds.Height))
            : null;
    }

    /// <summary>Page a horizontal application strip without activating an app or stealing keyboard focus.</summary>
    public static void AttachTaskbarPaging(DockPanel panel, ScrollViewer strip, Button previous, Button next,
        double slotWidth)
    {
        void Page(bool forward)
        {
            // Page to the nearest clipped icon, including shortcuts and gaps between groups.
            var width = strip.Viewport.Width;
            var shift = forward ? strip.Extent.Width - strip.Offset.X - width : -strip.Offset.X;
            foreach (var app in strip.GetVisualDescendants().OfType<Button>())
            {
                if (!app.IsEffectivelyVisible || !app.Focusable ||
                    app.TranslatePoint(default, strip) is not { } point) continue;
                var right = point.X + app.Bounds.Width;
                if (forward && right > width + 0.5 && point.X > 0.5)
                    shift = Math.Min(shift, point.X);
                if (!forward && point.X < -0.5 && right < width - 0.5)
                    shift = Math.Max(shift, right - width);
            }
            strip.Offset = new Vector(strip.Offset.X + shift, 0);
        }
        previous.Click += (_, _) => Page(false);
        next.Click += (_, _) => Page(true);
        void UpdatePages()
        {
            // Measure against the whole strip to keep the arrows from causing their own overflow.
            var minimumArrow = Math.Max(previous.MinWidth, next.MinWidth);
            // Preserve two complete slots when possible, otherwise leave one usable app.
            var slots = panel.Bounds.Width >= 2 * (slotWidth + minimumArrow) ? 2 : 1;
            var spare = panel.Bounds.Width - slots * slotWidth;
            var show = spare >= 2 * minimumArrow && strip.Extent.Width > panel.Bounds.Width + 0.5;
            previous.Width = next.Width = Math.Max(minimumArrow, Math.Min(24, Math.Floor(spare / 2)));
            previous.IsVisible = next.IsVisible = show;
            previous.IsEnabled = strip.Offset.X > 0.5;
            next.IsEnabled = strip.Offset.X + strip.Viewport.Width < strip.Extent.Width - 0.5;
        }
        strip.Background ??= Brushes.Transparent;
        strip.ScrollChanged += (_, _) =>
        {
            UpdatePages();
            ClipTaskbarEdges(strip, slotWidth);
        };
        panel.SizeChanged += (_, _) => UpdatePages();
    }

    /// <summary>Accumulate wheel input by slot. Negative slot sizes follow right-to-left desktop columns.</summary>
    public static void EnableSteppedWheel(ScrollViewer strip, double slot, bool vertical = false)
    {
        double remainder = 0;
        double lastOffset = 0;
        ulong lastTime = 0;
        strip.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Delta.X != 0 || e.Delta.Y == 0)
            {
                remainder = 0;
                return;
            }
            var limit = vertical ? strip.Extent.Height - strip.Viewport.Height : strip.Extent.Width - strip.Viewport.Width;
            var offset = vertical ? strip.Offset.Y : strip.Offset.X;
            var delta = slot < 0 ? e.Delta.Y : -e.Delta.Y;
            if (limit <= 0 || (delta < 0 && offset <= 0) || (delta > 0 && offset >= limit))
            {
                remainder = 0;
                return;
            }
            if (e.Timestamp - lastTime > 500 || lastOffset != offset || remainder * delta < 0)
                remainder = 0;
            lastTime = e.Timestamp;
            lastOffset = offset;
            remainder += delta;
            e.Handled = true;
            var steps = Math.Truncate(remainder + Math.Sign(remainder) * 1e-9);
            if (steps == 0) return;
            lastOffset = Math.Clamp(offset + steps * Math.Abs(slot), 0, limit);
            remainder = lastOffset <= 0 || lastOffset >= limit ? 0 : remainder - steps;
            strip.Offset = vertical ? new Vector(0, lastOffset) : new Vector(lastOffset, 0);
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>Keep the pre-search position only while this launcher is open.</summary>
    public static void PreserveSearchPosition(Control launcher, TextBox search, ScrollViewer results,
        Func<ScrollViewer> currentPage)
    {
        (ScrollViewer Page, Vector Offset)? saved = null;
        launcher.PropertyChanged += (_, change) =>
        {
            if (change.Property != Visual.IsVisibleProperty) return;
            launcher.LayoutUpdated -= Restore;
            saved = null;
            if (launcher.IsVisible) results.Offset = default;
        };
        search.TextChanging += (_, _) =>
        {
            launcher.LayoutUpdated -= Restore;
            if (!launcher.IsVisible) return;
            if (!string.IsNullOrWhiteSpace(search.Text))
            {
                if (saved is null)
                {
                    var page = currentPage();
                    saved = (page, page.Offset);
                }
                results.Offset = default;
            }
            else if (saved.HasValue)
            {
                // The unfiltered list needs its full extent before the old offset can be applied.
                launcher.LayoutUpdated += Restore;
            }
        };

        void Restore(object? sender, EventArgs args)
        {
            launcher.LayoutUpdated -= Restore;
            if (saved is { } position && position.Page.IsEffectivelyVisible)
                position.Page.Offset = position.Offset;
            saved = null;
        }
    }

    public static void AttachClearSearch(TextBox search, Button clear, Action clearQuery)
    {
        AttachQueryEditing(search, clear, button => ReferenceEquals(button, clear));
        clear.Click += (_, _) =>
        {
            clearQuery();
            search.Focus();
        };
    }

    /// <summary>When filtering hides all matches, the settings action occupies the first result slot.</summary>
    public static void AttachFilterAction(TextBox search, Button action)
    {
        AttachQueryEditing(search, action, button => ReferenceEquals(button, action));
        action.LostFocus += (_, _) =>
        {
            // The catalog may change while the filter action has keyboard focus.
            if (!action.IsEffectivelyVisible && search.IsEffectivelyVisible &&
                search.Focus(NavigationMethod.Directional))
                search.SelectAll();
        };
        search.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Down or Key.Up) || e.KeyModifiers != KeyModifiers.None ||
                !action.IsEffectivelyVisible || !action.IsEffectivelyEnabled) return;
            if (!action.Focus(NavigationMethod.Directional)) return;
            action.BringIntoView();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        action.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down && e.KeyModifiers == KeyModifiers.None)
                e.Handled = search.Focus(NavigationMethod.Directional);
        }, RoutingStrategies.Tunnel);
    }

    private static void AttachQueryEditing(TextBox search, Control scope, Func<Button, bool> accepts)
    {
        bool ResumeSearch(object? source)
        {
            if (source is not Button { IsFocused: true } tile || !accepts(tile) ||
                search.IsReadOnly || !search.IsEffectivelyVisible || !search.IsEffectivelyEnabled ||
                !search.Focus(NavigationMethod.Directional)) return false;

            var end = search.Text?.Length ?? 0;
            search.SelectionStart = search.SelectionEnd = search.CaretIndex = end;
            return true;
        }

        // Forward committed text only. Space and Enter still activate the focused button.
        scope.AddHandler(InputElement.TextInputEvent, (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Text) || e.Text.Any(char.IsControl) || !ResumeSearch(e.Source)) return;
            search.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = e.Text });
            e.Handled = true;
        }, RoutingStrategies.Bubble);
        scope.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.A && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
                !string.IsNullOrEmpty(search.Text) && ResumeSearch(e.Source))
            {
                search.SelectAll();
                e.Handled = true;
                return;
            }

            var shortcuts = Application.Current?.PlatformSettings?.HotkeyConfiguration;
            if (shortcuts != null &&
                ((search.CanUndo && shortcuts.Undo.Any(gesture => gesture.Matches(e))) ||
                 (search.CanRedo && shortcuts.Redo.Any(gesture => gesture.Matches(e)))) &&
                ResumeSearch(e.Source))
            {
                search.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent, Key = e.Key, KeyModifiers = e.KeyModifiers
                });
                e.Handled = true;
                return;
            }

            var paste = (e.Key == Key.V && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
                || (e.Key == Key.Insert && e.KeyModifiers == KeyModifiers.Shift);
            if (paste && ResumeSearch(e.Source))
            {
                e.Handled = true;
                search.Paste();
                return;
            }

            if (e.Key == Key.Back && e.KeyModifiers != KeyModifiers.None &&
                e.KeyModifiers == shortcuts?.WholeWordTextActionModifiers &&
                !string.IsNullOrEmpty(search.Text) && ResumeSearch(e.Source))
            {
                // Let the text editor handle word boundaries, selection and undo.
                search.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent, Key = e.Key, KeyModifiers = e.KeyModifiers
                });
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None &&
                search.Text is { Length: > 0 } query && ResumeSearch(e.Source))
            {
                search.SelectionStart = StringInfo.ParseCombiningCharacters(query)[^1];
                search.SelectedText = string.Empty;
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>Expose icon-only app labels and status during keyboard navigation.</summary>
    public static void AttachTaskbarTips(ScrollViewer scroller, bool vertical = false) =>
        AttachKeyboardTips((Control)scroller.Content!, scroller, null, vertical ? PlacementMode.Right : PlacementMode.Top);

    public static void AttachDesktopIcons(Control icons, ScrollViewer scroller)
    {
        KeepFocusVisible(icons, scroller);
        AttachKeyboardTips(icons, scroller, "desktop-shortcut", PlacementMode.Bottom);
    }

    private static void AttachKeyboardTips(Control items, ScrollViewer scroller, string? tileClass, PlacementMode placement)
    {
        // Pointer users already have hover tips. Anchor keyboard tips to the focused
        // tile, even when the pointer is parked on another monitor.
        Button? keyboardTarget = null;
        bool tipOpen = false;
        void ShowKeyboardTip(Button tile, bool show)
        {
            if (tipOpen == show) return;
            tipOpen = show;
            if (show) ToolTip.SetPlacement(tile, placement);
            ToolTip.SetIsOpen(tile, show);
            if (!show) tile.ClearValue(ToolTip.PlacementProperty);
        }
        void CloseKeyboardTip()
        {
            if (keyboardTarget is { } tile) ShowKeyboardTip(tile, false);
            keyboardTarget = null;
        }
        void UpdateKeyboardTip()
        {
            if (keyboardTarget is not { } tile) return;
            if (!tile.IsFocused || !tile.IsEffectivelyVisible || tile.ContextMenu?.IsOpen == true ||
                tile.TranslatePoint(default, scroller) is not { } p ||
                p.X + tile.Bounds.Width <= 0 || p.X >= scroller.Viewport.Width ||
                p.Y + tile.Bounds.Height <= 0 || p.Y >= scroller.Viewport.Height)
            {
                CloseKeyboardTip();
                return;
            }
            ShowKeyboardTip(tile, tileClass == null || tile.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.IsEffectivelyVisible && label.TextLayout.TextLines.Any(line => line.HasCollapsed)));
        }
        items.AddHandler(InputElement.GotFocusEvent, (_, e) =>
        {
            if (e.NavigationMethod is not (NavigationMethod.Tab or NavigationMethod.Directional) ||
                e.Source is not Button tile || (tileClass != null && !tile.Classes.Contains(tileClass)) || ToolTip.GetTip(tile) == null) return;
            CloseKeyboardTip();
            keyboardTarget = tile;
            Avalonia.Threading.Dispatcher.UIThread.Post(UpdateKeyboardTip, Avalonia.Threading.DispatcherPriority.Loaded);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        items.AddHandler(InputElement.LostFocusEvent, (_, _) => CloseKeyboardTip(),
            RoutingStrategies.Bubble, handledEventsToo: true);
        // Keep the shell's existing Escape action (for example clearing a selection).
        items.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None ||
                e.Key == Key.Apps || e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift)
                CloseKeyboardTip();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        items.AddHandler(Control.ContextRequestedEvent, (_, _) => CloseKeyboardTip(),
            RoutingStrategies.Bubble, handledEventsToo: true);
        scroller.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => CloseKeyboardTip(), RoutingStrategies.Tunnel);
        scroller.ScrollChanged += (_, _) => UpdateKeyboardTip();
        items.DetachedFromVisualTree += (_, _) => CloseKeyboardTip();
        items.AddHandler(InputElement.PointerPressedEvent, (_, _) => CloseKeyboardTip(), RoutingStrategies.Tunnel);
    }

    /// <summary>Attach once when creating the launcher's search box and scrollable result list.</summary>
    public static void Attach(TextBox search, Control items, ScrollViewer scroller, string tileClass)
    {
        KeepFocusVisible(items, scroller);
        AttachKeyboardTips(items, scroller, tileClass, PlacementMode.Bottom);
        // A short final row can force focus sideways. Keep the requested column
        // only for consecutive vertical moves within the same layout.
        double? preferredX = null;
        items.LostFocus += (_, _) => preferredX = null;
        items.SizeChanged += (_, _) => preferredX = null;
        items.AddHandler(Control.ContextRequestedEvent, (_, e) =>
        {
            if (e.Source is Visual source && source.GetVisualAncestors().Prepend(source)
                .OfType<Button>().FirstOrDefault()?.ContextMenu is LauncherPinMenu { IsOpen: true } menu)
                menu.RestoreSearchOnClose(search);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        items.AddHandler(InputElement.KeyDownEvent, NavigateTiles, RoutingStrategies.Tunnel);
        AttachQueryEditing(search, items, button => button.Classes.Contains(tileClass));

        // Handle vertical arrows before TextBox collapses a selected query.
        search.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || !scroller.IsEffectivelyVisible) return;
            var target = e.Key switch
            {
                Key.Down => EntryButton(),
                Key.Up => ResultButtons().LastOrDefault(),
                Key.PageUp => VisibleEdge(ResultButtons()),
                Key.PageDown => VisibleEdge(ResultButtons().Reverse()),
                _ => null
            };
            if (target != null) e.Handled = FocusResult(target);
        }, RoutingStrategies.Tunnel);

        IEnumerable<Button> ResultButtons() => items.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Classes.Contains(tileClass));

        Button? EntryButton()
        {
            var buttons = ResultButtons();
            // Ctrl+F selects the entire query so Down can return to the best match.
            if (scroller.Offset.Y <= 0 || (!string.IsNullOrWhiteSpace(search.Text)
                && Math.Abs(search.SelectionEnd - search.SelectionStart) == search.Text.Length))
                return buttons.FirstOrDefault();

            return VisibleEdge(buttons);
        }

        Button? VisibleEdge(IEnumerable<Button> buttons)
        {
            // Prefer a complete row. A very short viewport may show only fragments of two rows.
            Button? mostVisible = null;
            var largest = 0d;
            foreach (var button in buttons)
            {
                if (button.TranslatePoint(default, scroller) is not { } origin) continue;
                var bottom = origin.Y + button.Bounds.Height;
                var visible = Math.Min(bottom, scroller.Viewport.Height) - Math.Max(origin.Y, 0);
                if (visible > 0 && visible >= button.Bounds.Height - 0.5) return button;
                if (visible <= largest) continue;
                largest = visible;
                mostVisible = button;
            }
            return mostVisible ?? buttons.FirstOrDefault();
        }

        static bool FocusResult(Button button)
        {
            if (!button.Focus(NavigationMethod.Directional)) return false;
            button.BringIntoView();
            return true;
        }

        void NavigateTiles(object? sender, KeyEventArgs e)
        {
            if (ContextMenuKeyboard.IsShortcut(e) &&
                ResultButtons().FirstOrDefault(button => button.IsKeyboardFocusWithin) is
                    { ContextMenu: LauncherPinMenu menu } tile)
            {
                e.Handled = true;
                menu.OpenFromKeyboard(tile, search);
                return;
            }
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown))
                return;
            var buttons = ResultButtons().ToArray();
            if (buttons.FirstOrDefault(button => button.IsFocused) is not { } current) return;
            if (e.Key is Key.Home or Key.End)
            {
                preferredX = null;
                e.Handled = FocusResult(e.Key == Key.Home ? buttons[0] : buttons[^1]);
                return;
            }

            // Use arranged tile positions so wrapping, zoom and a partial final row are respected.
            if (current.TranslatePoint(default, items) is not { } origin) return;
            var page = e.Key is Key.PageUp or Key.PageDown;
            var vertical = page || e.Key is Key.Up or Key.Down;
            var direction = e.Key is Key.Up or Key.Left or Key.PageUp ? -1 : 1;
            if (!vertical) preferredX = null;
            var columnX = preferredX ?? origin.X;
            var targetY = page ? direction * scroller.Viewport.Height : 0;
            var next = buttons.Select(button => (Button: button, Point: button.TranslatePoint(default, items)))
                .Where(item => item.Point.HasValue)
                .Select(item => (item.Button, Delta: item.Point!.Value - origin))
                .Where(item => vertical ? item.Delta.Y * direction > 1
                    : Math.Abs(item.Delta.Y) < 1 && item.Delta.X * direction > 1)
                .OrderBy(item => Math.Abs(item.Delta.Y - targetY)).ThenBy(item => Math.Abs(origin.X + item.Delta.X - columnX))
                .FirstOrDefault().Button;
            if (next is not null)
            {
                if (FocusResult(next) && vertical) preferredX = columnX;
            }
            else if (e.Key is Key.Up or Key.Down)
            {
                if (search.Focus(NavigationMethod.Directional))
                {
                    search.SelectAll();
                    SuppressRepeatsUntilRelease(search, e.Key);
                }
            }
            // A wheel or scrollbar can move the focused tile offscreen even at the grid boundary.
            else current.BringIntoView();
            e.Handled = true;
        }
    }
}
