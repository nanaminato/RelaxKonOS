using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.UI.Imaging;
using RelaxKonOS.UI.FileBrowser;

namespace RelaxKonOS.App.Explorer;

/// <summary>Read-only archive navigation. A member name is never passed to a host file opener.</summary>
public sealed class ArchiveBrowserView : UserControl, IExplorerArchiveView
{
    private readonly IExplorerArchiveSource _source;
    private readonly Func<string, string> _label;
    private readonly string _archivePath;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _preview;
    private readonly Button _up = new()
    {
        Content = new PathIcon { Data = Geometry.Parse("M11 20 V6.5 L6.7 10.8 L5.3 9.4 L12 2.7 L18.7 9.4 L17.3 10.8 L13 6.5 V20 Z"), Width = 16, Height = 16 },
        Margin = new Thickness(0, 0, 8, 0), IsEnabled = false
    };
    private readonly Button _parents = new()
    {
        Content = new PathIcon { Data = Geometry.Parse("M2 6 L8 12 L14 6 L13 5 L8 10 L3 5 Z"), Width = 12, Height = 8 },
        Margin = new Thickness(0, 0, 8, 0), IsVisible = false
    };
    private readonly ListBox _list = new()
    {
        ItemTemplate = new FuncDataTemplate<Row>((row, _) =>
        {
            if (row is null) return null;
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("20,*,Auto"), ColumnSpacing = 8 };
            line.Children.Add(new ExplorerIcon
            {
                EntryType = row.Directory ? FileSystemEntryType.Directory : FileSystemEntryType.File,
                FileName = row.Name, Width = 20, Height = 20
            });
            var name = new TextBlock
            {
                Text = row.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(name, 1);
            line.Children.Add(name);
            if (!row.Directory)
            {
                var size = new TextBlock
                {
                    Text = row.DisplaySize, FontSize = 12, VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(size, 2);
                line.Children.Add(size);
            }
            ToolTip.SetTip(line, row.ToString());
            AutomationProperties.SetName(line, row.ToString());
            return line;
        })
    };
    private readonly TextBlock _address = new() { VerticalAlignment = VerticalAlignment.Center, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap };
    private readonly ContentControl _content = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private IReadOnlyList<ArchiveEntryDto> _entries = [];
    private readonly TextBox _filter = new() { IsEnabled = false };
    private readonly Dictionary<string, string> _queries = new(StringComparer.Ordinal);
    private Row[] _rows = [];
    private bool _updating;
    private string _prefix = "";
    private IDisposable? _image;
    private bool _disposed;
    Control IExplorerArchiveView.Content => this;
    private sealed record Row(string Path, string Name, bool Directory, long Size)
    {
        public string DisplaySize => Size switch
        {
            >= 1L << 40 => $"{Size / (double)(1L << 40):0.#} TiB",
            >= 1L << 30 => $"{Size / (double)(1L << 30):0.#} GiB",
            >= 1L << 20 => $"{Size / (double)(1L << 20):0.#} MiB",
            >= 1024 => $"{Size / 1024d:0.#} KiB",
            _ => $"{Size} B"
        };
        public override string ToString() => Directory ? Name : $"{Name} ({Size:N0} B)";
    }

    public ArchiveBrowserView(IExplorerArchiveSource source, string archivePath, Func<string, string> label)
    {
        _source = source;
        _archivePath = archivePath;
        _label = label;
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), Margin = new Thickness(12), RowSpacing = 8 };
        var header = new DockPanel { LastChildFill = true };
        var upLabel = _label("explorer.up");
        AutomationProperties.SetName(_up, upLabel);
        ToolTip.SetTip(_up, upLabel);
        _up.Click += (_, _) => GoUp();
        var parentsLabel = _label("explorer.archive.parents");
        AutomationProperties.SetName(_parents, parentsLabel);
        ToolTip.SetTip(_parents, parentsLabel);
        header.Children.Add(_up); header.Children.Add(_parents); header.Children.Add(_address); root.Children.Add(header);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        var panes = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 12, RowSpacing = 12 };
        panes.SizeChanged += (_, e) =>
        {
            var stacked = e.NewSize.Width < 560 && e.NewSize.Height >= 240;
            if (stacked == (Grid.GetRow(_content) == 1)) return;
            panes.ColumnDefinitions = new ColumnDefinitions(stacked ? "*" : "2*,3*");
            panes.RowDefinitions = new RowDefinitions(stacked ? "2*,3*" : "*");
            Grid.SetColumn(_content, stacked ? 0 : 1);
            Grid.SetRow(_content, stacked ? 1 : 0);
        };
        panes.Children.Add(_list); Grid.SetColumn(_content, 1); panes.Children.Add(_content);
        Grid.SetRow(panes, 2); root.Children.Add(panes);
        _filter.PlaceholderText = _label("explorer.filter_folder");
        AutomationProperties.SetName(_filter, _filter.PlaceholderText);
        var clear = new Button { Content = "×", IsVisible = false, MinWidth = 32 };
        AutomationProperties.SetName(clear, _label("explorer.clear_filter"));
        ToolTip.SetTip(clear, _label("explorer.clear_filter"));
        clear.Click += (_, _) => { _filter.Clear(); _filter.Focus(); };
        _filter.InnerRightContent = clear;
        _filter.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            clear.IsVisible = !string.IsNullOrEmpty(_filter.Text);
            if (!_updating) ApplyFilter();
        };
        Grid.SetRow(_filter, 1);
        root.Children.Add(_filter);
        Content = root;
        _list.DoubleTapped += (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.None && e.Source is Control { DataContext: Row { Directory: true } row })
                Navigate(row.Path + "/");
        };
        root.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && _filter.IsEnabled)
            {
                _filter.Focus();
                _filter.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && !string.IsNullOrEmpty(_filter.Text))
            {
                _filter.Clear();
                _filter.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.None && _filter.IsKeyboardFocusWithin && _list.Items.Count > 0)
            {
                if (_list.SelectedIndex < 0) _list.SelectedIndex = 0;
                FocusSelection();
                e.Handled = true;
            }
            else if (e.Key == Key.Home && e.KeyModifiers == KeyModifiers.Alt && _up.IsEnabled)
            {
                ReturnTo(0);
                e.Handled = true;
            }
            else if (e.Key == Key.Up && e.KeyModifiers == KeyModifiers.Alt && _up.IsEnabled)
            {
                GoUp();
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Back && _up.IsEnabled)
            {
                GoUp();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && _list.SelectedItem is Row { Directory: true } row)
            { Navigate(row.Path + "/"); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.SelectionChanged += async (_, _) =>
        {
            if (_updating) return;
            if (_list.SelectedItem is Row { Directory: false } row) await PreviewAsync(row);
            else { _preview?.Cancel(); ClearImage(); ShowSelectionHint(); }
        };
    }

    public async Task LoadAsync()
    {
        UpdateAddress();
        _content.Content = Message("explorer.archive.loading");
        try
        {
            _entries = await _source.ListAsync(_lifetime.Token);
            if (!_lifetime.IsCancellationRequested) Navigate("");
        }
        catch (Exception ex)
        {
            if (!_lifetime.IsCancellationRequested) ShowReadFailure(ex, LoadAsync);
        }
    }

    private void UpdateAddress()
    {
        var path = _archivePath + "/" + _prefix;
        var archive = _archivePath[(Math.Max(_archivePath.LastIndexOf('/'), _archivePath.LastIndexOf('\\')) + 1)..];
        var folder = _prefix.TrimEnd('/');
        var separator = folder.LastIndexOf('/');
        _address.Text = separator < 0
            ? archive + "/" + _prefix
            : archive + "/…/" + folder[(separator + 1)..] + "/";
        ToolTip.SetTip(_address, path);
        AutomationProperties.SetName(_address, path);
        _parents.IsVisible = separator >= 0;
        _parents.Flyout = separator < 0 ? null : ParentFolders(archive, folder);
    }

    private MenuFlyout ParentFolders(string archive, string folder)
    {
        var menu = new MenuFlyout();
        var start = 0;
        var caption = archive;
        while (true)
        {
            var offset = start;
            var item = new MenuItem
            {
                Header = new TextBlock { Text = caption, MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            AutomationProperties.SetName(item, caption);
            ToolTip.SetTip(item, caption);
            item.Click += (_, _) =>
            {
                if (_disposed || !ReferenceEquals(_parents.Flyout, menu)) return;
                menu.Hide();
                ReturnTo(offset);
            };
            menu.Items.Add(item);
            var end = folder.IndexOf('/', start);
            if (end < 0) break;
            caption = folder[start..end];
            start = end + 1;
        }
        return menu;
    }

    private void GoUp()
    {
        if (_prefix.Length == 0) return;
        var child = _prefix.TrimEnd('/');
        ReturnTo(child.LastIndexOf('/') + 1);
    }

    private void ReturnTo(int offset)
    {
        var child = _prefix[.._prefix.IndexOf('/', offset)];
        Navigate(_prefix[..offset]);
        _list.SelectedItem = _list.Items.OfType<Row>().FirstOrDefault(row => row.Directory && row.Path == child);
        FocusSelection();
    }

    private void FocusSelection()
    {
        if (_list.SelectedIndex >= 0) _list.ScrollIntoView(_list.SelectedIndex);
        _list.Focus();
        var selected = _list.SelectedItem;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && selected is not null && ReferenceEquals(selected, _list.SelectedItem) &&
                _list.IsEffectivelyVisible && _list.ContainerFromIndex(_list.SelectedIndex) is { } container)
                container.Focus(NavigationMethod.Directional);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void Navigate(string path)
    {
        _preview?.Cancel(); ClearImage();
        _up.IsEnabled = path.Length > 0;
        if (path.StartsWith(_prefix, StringComparison.Ordinal) && path.Length > _prefix.Length &&
            !string.IsNullOrWhiteSpace(_filter.Text)) _queries[_prefix] = _filter.Text;
        _prefix = path;
        UpdateAddress();
        var rows = new Dictionary<string, Row>(StringComparer.Ordinal);
        foreach (var entry in _entries.Where(e => e.Name.StartsWith(_prefix, StringComparison.Ordinal)))
        {
            var relative = entry.Name[_prefix.Length..]; if (relative.Length == 0) continue;
            var slash = relative.IndexOf('/');
            var name = slash < 0 ? relative : relative[..slash];
            var directory = slash >= 0 || entry.IsDirectory;
            rows[name] = new Row(_prefix + name, name, directory, directory ? 0 : entry.Size);
        }
        _rows = rows.Values.OrderByDescending(r => r.Directory).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        _filter.IsEnabled = rows.Count > 0;
        _updating = true;
        _filter.Text = _queries.GetValueOrDefault(path, "");
        _queries.Remove(path);
        foreach (var key in _queries.Keys.Where(key => key.StartsWith(path, StringComparison.Ordinal)).ToArray())
            _queries.Remove(key);
        _updating = false;
        ApplyFilter(resetSelection: true);
        if (rows.Count == 0 && _up.IsEnabled) _up.Focus(NavigationMethod.Directional);
    }

    private void ApplyFilter(bool resetSelection = false)
    {
        var selected = resetSelection ? null : _list.SelectedItem as Row;
        var matches = FileName.CreateFilter(_filter.Text);
        var visible = string.IsNullOrWhiteSpace(_filter.Text) ? _rows : _rows.Where(row => matches(row.Name)).ToArray();
        _updating = true;
        try
        {
            _list.ItemsSource = visible;
            _list.SelectedItem = selected != null && visible.Contains(selected) ? selected : null;
        }
        finally { _updating = false; }
        if (_list.SelectedItem is Row { Directory: false }) return;
        _preview?.Cancel();
        ClearImage();
        ShowSelectionHint();
    }

    private void ShowSelectionHint() =>
        _content.Content = Message(_rows.Length == 0 ? "explorer.empty_view" :
            _list.Items.Count == 0 ? "explorer.no_matches" : "explorer.archive.preview_hint");

    private async Task PreviewAsync(Row row)
    {
        _preview?.Cancel(); _preview?.Dispose();
        _preview = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = _preview.Token;
        ClearImage();
        if (row.Size > ArchivePreviewLimits.MaximumBytes) { _content.Content = Message("explorer.archive.preview_too_large"); return; }
        var extension = Path.GetExtension(row.Name).ToLowerInvariant();
        var isImage = extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".ico";
        var isText = extension is ".txt" or ".md" or ".json" or ".xml" or ".yaml" or ".yml" or ".csv" or ".log" or ".cs" or ".js" or ".ts" or ".html" or ".css" or ".sh" or ".ini" or ".toml";
        if (!isImage && !isText) { _content.Content = Message("explorer.archive.preview_unsupported"); return; }
        _content.Content = Message("explorer.archive.loading");
        try
        {
            var bytes = await _source.ReadEntryAsync(row.Path, token);
            token.ThrowIfCancellationRequested();
            if (isImage)
            {
                var decoded = ImageDecoder.Load(row.Name, bytes);
                _image = decoded as IDisposable;
                _content.Content = new ScrollViewer { Content = new Image { Source = decoded, Stretch = Stretch.Uniform } };
            }
            else
            {
                // Plain text only: never execute HTML, scripts or archive content.
                using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
                var text = await reader.ReadToEndAsync(token);
                token.ThrowIfCancellationRequested();
                _content.Content = new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) ShowReadFailure(ex, () => PreviewAsync(row));
        }
    }

    private TextBlock Message(string key) => new() { Text = _label(key), TextWrapping = TextWrapping.Wrap };

    private void ShowReadFailure(Exception error, Func<Task> retry)
    {
        var cancelled = error is OperationCanceledException;
        var action = new Button
        {
            Content = _label(cancelled ? "explorer.archive.password_retry" : "explorer.operations.retry"),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var panel = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Spacing = 8,
                Children = { cancelled ? Message("explorer.archive.password_cancelled") : Error(error), action }
            }
        };
        action.Click += async (_, _) =>
        {
            if (_disposed || !action.IsEnabled || !ReferenceEquals(_content.Content, panel)) return;
            action.IsEnabled = false;
            await retry();
        };
        _content.Content = panel;
    }

    private TextBlock Error(Exception error) => new()
    {
        Text = string.Format(CultureInfo.CurrentCulture, _label("explorer.archive.failed"), error.Message),
        TextWrapping = TextWrapping.Wrap,
    };

    private void ClearImage() { _content.Content = null; _image?.Dispose(); _image = null; }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        _lifetime.Cancel(); _preview?.Cancel(); _preview?.Dispose(); _lifetime.Dispose(); ClearImage();
    }
}
