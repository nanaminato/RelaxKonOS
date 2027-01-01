using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Controls.Primitives;
using Avalonia.Automation;
using Avalonia.Threading;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Observability;

namespace RelaxKonOS.App.EventAlerts;

internal sealed class LogsTimelineView : DockPanel
{
    private readonly Func<LogsTimelineQuery, bool, CancellationToken, Task<LogsTimelineResult>> _read;
    private readonly Expander _filters = new()
    {
        IsExpanded = true,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };
    private readonly ScrollViewer _fields = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly ScrollViewer _feedback = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly CancellationToken _closed;
    internal bool IsClosed => _closed.IsCancellationRequested;
    private readonly TextBox _from = new();
    private readonly TextBox _to = new();
    private readonly Button _query = new();
    private readonly Button _older = new();
    private readonly Button _cancel = new();
    private LogsTimelinePage? _renderedPage;
    private readonly CheckBox _live = new();
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _rows = new();
    private readonly Dictionary<LogsTimelineSource, (TextBlock Label, TextBox Input)> _sources = [];
    private readonly TextBlock _fromLabel = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _toLabel = new() { TextWrapping = TextWrapping.Wrap };
    private IReadOnlyDictionary<string, string> _strings;
    private CancellationTokenSource? _reading;
    private LogsTimelineQuery? _lastQuery;
    private LogsTimelinePage? _lastPage;
    private string? _statusKey;
    private bool _applyingTarget;
    private bool _following;

    internal LogsTimelineView(IExternalAppContext context, CancellationToken closed, IReadOnlyDictionary<string, string> strings)
        : this(async (query, requestPermission, token) =>
        {
            if (requestPermission && !context.Permissions.IsGranted(AppPermissions.ServerLogsTimelineRead))
                await context.Permissions.RequestAsync(AppPermissions.ServerLogsTimelineRead, token);
            token.ThrowIfCancellationRequested();
            return await context.ServerAlerts.QueryTimelineAsync(query, token);
        }, closed, strings)
    {
        var connection = context.ServerConnection.ObserveInvalidation(() => Dispatcher.UIThread.Post(() =>
        {
            if (_closed.IsCancellationRequested) return;
            InvalidateQuery();
            ShowStatus("timeline.unavailable");
        }));
        closed.Register(connection.Dispose);
    }

    internal LogsTimelineView(Func<LogsTimelineQuery, bool, CancellationToken, Task<LogsTimelineResult>> read,
        CancellationToken closed, IReadOnlyDictionary<string, string> strings)
    {
        _read = read;
        _closed = closed;
        _strings = strings;
        Margin = new Thickness(16);
        var filters = new WrapPanel { ItemSpacing = 12, LineSpacing = 6 };
        foreach (var source in Enum.GetValues<LogsTimelineSource>())
        {
            var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var input = new TextBox { Width = 235, MaxLength = 128 };
            input.TextChanging += (_, _) => InvalidateQuery();
            filters.Children.Add(new StackPanel { Width = 235, Spacing = 3, Children = { label, input } });
            _sources.Add(source, (label, input));
        }
        var dates = new WrapPanel { ItemSpacing = 12, LineSpacing = 6 };
        _from.Width = _to.Width = 235;
        _from.Text = DateTimeOffset.UtcNow.AddHours(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        _to.PlaceholderText = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        dates.Children.Add(new StackPanel { Width = 235, Spacing = 3, Children = { _fromLabel, _from } });
        dates.Children.Add(new StackPanel { Width = 235, Spacing = 3, Children = { _toLabel, _to } });
        _from.TextChanging += (_, _) => InvalidateQuery();
        _to.TextChanging += (_, _) => InvalidateQuery();
        var buttons = new WrapPanel { ItemSpacing = 10, LineSpacing = 6, Children = { _query, _older, _cancel, _live } };
        _fields.Content = new StackPanel { Spacing = 7, Children = { filters, dates, _notice } };
        _filters.Content = _fields;
        _filters.Padding = new Thickness(4);
        _feedback.Content = _status;
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        ScrollViewer.SetHorizontalScrollBarVisibility(_rows, ScrollBarVisibility.Disabled);
        var controls = new StackPanel { Spacing = 7, Children = { _filters, buttons, _feedback } };
        SetDock(controls, Dock.Top);
        Children.Add(controls);
        Children.Add(_rows);
        SizeChanged += (_, e) =>
        {
            SizeFields(e.NewSize.Height);
            _feedback.MaxHeight = e.NewSize.Height * 0.18;
        };
        _fields.AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || e.Source is not TextBox || !_query.IsEnabled) return;
            e.Handled = true;
            await StartAsync(requestPermission: true);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _query.Click += async (_, _) => await StartAsync(requestPermission: true);
        _older.Click += async (_, _) => await ReadOlderAsync();
        _cancel.Click += (_, _) =>
        {
            if (_statusKey != "timeline.loading") return;
            Stop();
            _live.IsChecked = false;
            (_older.IsEnabled ? _older : _query).Focus(NavigationMethod.Directional);
        };
        _live.IsCheckedChanged += async (_, _) =>
        {
            if (_live.IsChecked == true)
            {
                if (_lastPage != null && _reading == null)
                    await StartAsync(requestPermission: false, keepPage: true);
                return;
            }
            StopFollowing();
            if (_statusKey == "timeline.liveEnd") ShowStatus(null);
        };
        Localize(strings);
        _older.IsEnabled = false;
    }

    internal void Localize(IReadOnlyDictionary<string, string> strings)
    {
        _strings = strings;
        foreach (var (source, (label, _)) in _sources)
            label.Text = Label("timeline.source." + source);
        _filters.Header = Label("timeline.filters");
        foreach (var (label, input) in _sources.Values)
            AutomationProperties.SetName(input, label.Text!);
        AutomationProperties.SetName(_from, Label("timeline.from"));
        AutomationProperties.SetName(_to, Label("timeline.to"));
        _notice.Text = Label("timeline.notice");
        _fromLabel.Text = Label("timeline.from");
        _toLabel.Text = Label("timeline.to");
        _query.Content = Label("timeline.query");
        _cancel.Content = Label("timeline.cancel");
        _live.Content = Label("timeline.live");
        Render(relabel: true);
    }

    internal Task OpenAsync(LogsTimelineTarget target)
    {
        _applyingTarget = true;
        try
        {
            foreach (var (source, (_, input)) in _sources)
                input.Text = source == target.Source || (source is LogsTimelineSource.Website or LogsTimelineSource.Deployment
                    && target.Source is LogsTimelineSource.Website or LogsTimelineSource.Deployment) ? target.ResourceId : null;
            _from.Text = DateTimeOffset.UtcNow.AddHours(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            _to.Text = null;
        }
        finally { _applyingTarget = false; }
        return StartAsync(requestPermission: false);
    }

    internal void Stop()
    {
        var wasFollowing = _following;
        CancelRead();
        if (wasFollowing) _live.IsChecked = false;
    }

    private void CancelRead()
    {
        var reading = _reading;
        _reading = null;
        _following = false;
        reading?.Cancel();
        if (_statusKey == "timeline.loading") ShowStatus(null);
    }

    internal void StopFollowing()
    {
        if (_following) Stop();
    }

    private void InvalidateQuery()
    {
        if (_applyingTarget) return;
        Stop();
        _lastQuery = null;
        _lastPage = null;
        _rows.ItemsSource = null;
        ShowStatus(null);
    }

    private Task StartAsync(bool requestPermission, bool keepPage = false)
    {
        CancelRead();
        if (!keepPage)
        {
            _lastQuery = null;
            _lastPage = null;
            _rows.ItemsSource = null;
        }
        var targets = _sources.Select(pair => new LogsTimelineTarget(pair.Key, pair.Value.Input.Text?.Trim() ?? ""))
            .Where(target => target.ResourceId.Length != 0).ToArray();
        var follow = _live.IsChecked == true;
        var now = DateTimeOffset.UtcNow;
        var end = now;
        Task Invalid(TextBox field, string key)
        {
            if (keepPage) _live.IsChecked = false;
            _filters.IsExpanded = true;
            ShowStatus(key);
            UpdateLayout();
            field.Focus(NavigationMethod.Directional);
            field.SelectAll();
            field.BringIntoView();
            return Task.CompletedTask;
        }

        if (targets.Length == 0) return Invalid(_sources.Values.First().Input, "timeline.missingSource");
        if (targets.Any(target => target.Source == LogsTimelineSource.DockerContainer &&
            !RelaxKonOS.Protocol.Docker.DockerResourceCatalog.IsFullId(target.ResourceId)))
            return Invalid(_sources[LogsTimelineSource.DockerContainer].Input, "timeline.invalidContainer");
        if (!ReadDate(_from.Text, out var start)) return Invalid(_from, "timeline.invalidStart");
        var hasEnd = !string.IsNullOrWhiteSpace(_to.Text);
        if (follow && hasEnd) return Invalid(_to, "timeline.liveEnd");
        if (hasEnd && !ReadDate(_to.Text, out end)) return Invalid(_to, "timeline.invalidEnd");
        if (start >= end) return Invalid(hasEnd ? _to : _from, "timeline.order");
        if (end - start > TimeSpan.FromDays(31)) return Invalid(_from, "timeline.range");
        return ReadAsync(new LogsTimelineQuery(targets, start, end), follow, requestPermission);
    }

    private Task ReadOlderAsync()
    {
        if (_lastQuery is not { } query || _lastPage?.Next is not { } older) return Task.CompletedTask;
        Stop();
        _live.IsChecked = false;
        return ReadAsync(query with { Before = older }, follow: false, requestPermission: false);
    }

    private async Task ReadAsync(LogsTimelineQuery query, bool follow, bool requestPermission)
    {
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(_closed);
        _reading = reading;
        var token = reading.Token;
        ShowStatus("timeline.loading");
        try
        {
            _following = follow;
            while (!token.IsCancellationRequested)
            {
                var result = await _read(query, requestPermission, token);
                requestPermission = false;
                if (!ReferenceEquals(_reading, reading) || token.IsCancellationRequested) return;
                if (result.Status == AppCapabilityResult.Unavailable && !result.InvalidQuery && query.Before != null)
                {
                    ShowStatus("timeline.retryOlder");
                    return;
                }
                _lastPage = result.Status == AppCapabilityResult.Succeeded && !result.InvalidQuery ? result.Page : null;
                _lastQuery = _lastPage is null ? null : query;
                if (_lastPage != null && _statusKey == "timeline.loading") _filters.IsExpanded = false;
                ShowStatus(result.InvalidQuery ? "timeline.invalid" : result.Status switch
                {
                    AppCapabilityResult.PermissionDenied => "timeline.denied",
                    AppCapabilityResult.Succeeded when result.Page?.Entries.Count == 0 => "timeline.empty",
                    AppCapabilityResult.Succeeded => null,
                    _ => "timeline.unavailable"
                });
                if (!follow || _lastPage is null) return;
                await Task.Delay(TimeSpan.FromSeconds(4), token);
                var now = DateTimeOffset.UtcNow;
                var from = now - query.From > TimeSpan.FromDays(31) ? now.AddDays(-31) : query.From;
                query = query with { From = from, To = now };
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_reading, reading))
            {
                _reading = null;
                _following = false;
                if (follow) _live.IsChecked = false;
            }
        }
    }

    private void ShowStatus(string? key)
    {
        _statusKey = key;
        Render();
    }

    private void SizeFields(double height)
    {
        _fields.MaxHeight = _lastPage is null && _statusKey is null
            ? Math.Max(height * 0.36, height - 150)
            : height * 0.36;
    }

    private void Render(bool relabel = false)
    {
        SizeFields(Bounds.Height);
        _rows.IsVisible = _lastPage?.Entries.Count > 0;
        var lines = new List<string>();
        if (_statusKey is not null) lines.Add(Label(_statusKey));
        if (_lastPage is { } page)
        {
            foreach (var source in page.Sources)
            {
                var detail = source.Reason is { } reason ? $" · {Label("timeline.reason." + reason)}" : "";
                var before = source.UnverifiedBefore is { } time
                    ? $" · {Label("timeline.before")} {time:O}" : "";
                lines.Add($"{Label("timeline.source." + source.Target.Source)} {source.Target.ResourceId}: " +
                    $"{Label("timeline.coverage." + source.Coverage)}{detail}{before}");
            }
        }
        _status.Text = string.Join(Environment.NewLine, lines);
        _feedback.IsVisible = lines.Count > 0;
        _feedback.Offset = default;
        var loading = _statusKey == "timeline.loading";
        var returnFocus = !loading && _cancel.IsFocused;
        _cancel.IsVisible = loading;
        _query.IsVisible = _older.IsVisible = _query.IsEnabled = !loading;
        _live.IsEnabled = _query.IsEnabled;
        _older.IsEnabled = _query.IsEnabled && _lastPage?.Next is not null;
        _older.Content = Label(_statusKey == "timeline.retryOlder" ? "timeline.retry" : "timeline.older");
        if (returnFocus) _query.Focus(NavigationMethod.Directional);
        // Keep the existing controls and their text selection while paging or cancelling.
        if (!relabel && ReferenceEquals(_lastPage, _renderedPage)) return;
        _renderedPage = _lastPage;
        _rows.ItemsSource = _lastPage?.Entries.Select(row => new SelectableTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = $"{row.OriginalTimestamp}  ·  {Label("timeline.source." + row.Target.Source)} {row.Target.ResourceId}" +
                $"  ·  {Label("timeline.kind." + row.Kind)}" +
                (row.Channel is { } channel ? $"  ·  {channel}" : "") + $"\n{row.Message}" +
                (row.Truncated ? $"  [{Label("timeline.truncated")}]" : "")
        }).ToArray();
    }

    private static bool ReadDate(string? text, out DateTimeOffset date)
    {
        var input = text?.Trim();
        date = default;
        return input is { Length: >= 20 } && input.Contains('T')
            && (input.EndsWith('Z') || input[^6] is '+' or '-')
            && DateTimeOffset.TryParse(input, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out date);
    }

    private string Label(string key) => _strings.TryGetValue(key, out var value) ? value : key;
}
