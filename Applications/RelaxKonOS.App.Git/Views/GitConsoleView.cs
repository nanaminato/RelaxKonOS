using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using System.Text;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.Media;
using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.App.Git.Views;

public sealed class GitConsoleView : UserControl
{
    private readonly TextBox _output;
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _status;
    private readonly Dictionary<Button, string> _toolKeys = [];
    private bool _unavailable;
    private bool _followOnLoad;
    public event EventHandler? ClearRequested;
    private readonly Func<string, string> _localize;

    public GitConsoleView(Func<string, string> localize)
    {
        _localize = localize;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,*") };
        var tools = new StackPanel { Margin = new Thickness(4), Spacing = 4 };
        void Tool(Button button, string geometry, string key, Action action)
        {
            button.Width = button.Height = 32;
            button.MinWidth = button.MinHeight = 0;
            button.Padding = default;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.VerticalContentAlignment = VerticalAlignment.Center;
            button.Content = new Avalonia.Controls.Shapes.Path
            {
                Classes = { "command-mark" }, Data = Geometry.Parse(geometry)
            };
            button.Click += (_, _) => action();
            tools.Children.Add(button);
            _toolKeys[button] = key;
        }
        _output = new TextBox { Name = "GitConsoleOutput", IsReadOnly = true, AcceptsReturn = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            FontFamily = new FontFamily("Cascadia Code,Consolas,Menlo,monospace"), FontSize = 12, Padding = new Thickness(9, 6), TextWrapping = TextWrapping.NoWrap };
        _scroll = new ScrollViewer { Content = _output, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        var wrap = new ToggleButton { Name = "WrapConsole" };
        Tool(wrap, "M 2,3 H 14 M 2,7 H 11 A 3,3 0 0 1 11,13 H 7 M 9,11 L 7,13 9,15 M 2,13 H 4", "git.dock.soft_wrap", () =>
        {
            var enabled = wrap.IsChecked == true;
            _output.TextWrapping = enabled ? TextWrapping.Wrap : TextWrapping.NoWrap;
            _scroll.HorizontalScrollBarVisibility = enabled ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        });
        Tool(new Button { Name = "LatestOutput" }, "M 8,1 V 11 M 3,6 L 8,11 13,6 M 2,15 H 14", "git.dock.scroll_end", _scroll.ScrollToEnd);
        Tool(new Button { Name = "ClearConsole" }, "M 2,4 H 14 M 6,2 H 10 M 4,4 L 5,14 H 11 L 12,4 M 8,7 V 11", "git.dock.clear_console", () =>
        {
            _output.Text = "";
            ClearRequested?.Invoke(this, EventArgs.Empty);
        });
        Loaded += (_, _) => { if (_followOnLoad) FollowLatest(); };
        _status = new TextBlock { Classes = { "subtle" }, Margin = new Thickness(10, 5), FontSize = 11, IsVisible = false };
        Grid.SetColumn(_status, 1); grid.Children.Add(_status);
        var toolScroll = new ScrollViewer { Content = tools, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRowSpan(toolScroll, 2);
        grid.Children.Add(toolScroll);
        Grid.SetColumn(_scroll, 1);
        Grid.SetRow(_scroll, 1);
        grid.Children.Add(_scroll);
        Content = grid;
        RefreshLocalization();
    }
    public void ShowUnavailable(bool unavailable)
    {
        _unavailable = unavailable; _status.IsVisible = unavailable;
        _status.Text = unavailable ? _localize("git.dock.console_unavailable") : "";
    }
    public void RefreshLocalization()
    {
        foreach (var (button, key) in _toolKeys) { ToolTip.SetTip(button, _localize(key)); Avalonia.Automation.AutomationProperties.SetName(button, _localize(key)); }
        _output.PlaceholderText = _localize("git.dock.console_empty");
        ShowUnavailable(_unavailable);
    }
    public void Append(IEnumerable<GitConsoleEntryDto> entries)
    {
        ShowUnavailable(false);
        var caret = _output.CaretIndex;
        var start = _output.SelectionStart;
        var end = _output.SelectionEnd;
        var follow = start == end && _scroll.Offset.Y >= _scroll.Extent.Height - _scroll.Viewport.Height - 1;
        var text = new StringBuilder(_output.Text);
        foreach (var entry in entries)
            text.Append($"[{entry.Timestamp.ToLocalTime():HH:mm:ss}] {entry.Command}\n{entry.Output}{(entry.Output.EndsWith('\n') || entry.Output.Length == 0 ? "" : "\n")}{entry.Error}{(entry.Error.EndsWith('\n') || entry.Error.Length == 0 ? "" : "\n")}[{_localize("git.dock.exit_code")}: {entry.ExitCode}]\n\n");
        var removed = Math.Max(0, text.Length - 256 * 1024);
        if (removed > 0 && char.IsLowSurrogate(text[removed]) && char.IsHighSurrogate(text[removed - 1]))
            removed++;

        // The same scroll offset refers to a different line after removing the prefix.
        var presenter = removed > 0 && !follow && IsLoaded
            ? _output.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() : null;
        var offset = _scroll.Offset;
        var anchor = presenter?.TextLayout.HitTestPoint(new Point(0, Math.Max(0, offset.Y - _output.Padding.Top))).TextPosition ?? 0;
        var delta = presenter is null ? 0 : offset.Y - presenter.TextLayout.HitTestTextPosition(anchor).Y;
        _output.Text = text.ToString(removed, text.Length - removed);
        if (removed > 0) _output.CaretIndex = Math.Max(0, caret - removed);
        if (start != end)
        {
            _output.SelectionStart = Math.Max(0, start - removed);
            _output.SelectionEnd = Math.Max(0, end - removed);
        }
        if (presenter is not null)
        {
            _scroll.UpdateLayout();
            var y = anchor < removed ? 0 : presenter.TextLayout.HitTestTextPosition(anchor - removed).Y + delta;
            // TextBox queues its own caret reveal after replacing the text.
            var snapshot = _output.Text;
            Dispatcher.UIThread.Post(() =>
            {
                if (IsLoaded && ReferenceEquals(snapshot, _output.Text))
                    _scroll.Offset = new Vector(offset.X, Math.Max(0, y));
            }, DispatcherPriority.Background);
        }
        if (follow) FollowLatest();
    }

    private void FollowLatest()
    {
        _followOnLoad = !IsLoaded;
        if (_followOnLoad) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsLoaded || _output.SelectionStart != _output.SelectionEnd) return;
            _scroll.UpdateLayout();
            _scroll.ScrollToEnd();
        }, DispatcherPriority.Loaded);
    }
    public string Text => _output.Text ?? "";
}
