using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Observability;

namespace RelaxKonOS.App.EventAlerts;

internal sealed class LogsTimelineView : DockPanel
{
    private readonly IExternalAppContext _context;
    private readonly CancellationToken _closed;
    private readonly TextBox _from = new();
    private readonly TextBox _to = new();
    private readonly Button _query = new();
    private readonly Button _older = new();
    private readonly CheckBox _live = new();
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _rows = new();
    private readonly Dictionary<LogsTimelineSource, (TextBlock Label, TextBox Input)> _sources = [];
    private readonly TextBlock _fromLabel = new();
    private readonly TextBlock _toLabel = new();
    private IReadOnlyDictionary<string, string> _strings;
    private CancellationTokenSource? _reading;
    private LogsTimelineQuery? _lastQuery;
    private LogsTimelinePage? _lastPage;
    private string? _statusKey;
    private bool _applyingTarget;
    private bool _following;

    internal LogsTimelineView(IExternalAppContext context, CancellationToken closed, IReadOnlyDictionary<string, string> strings)
    {
        _context = context;
        _closed = closed;
        _strings = strings;
        Margin = new Thickness(16);
        var filters = new WrapPanel { ItemSpacing = 12, LineSpacing = 6 };
        foreach (var source in Enum.GetValues<LogsTimelineSource>())
        {
            var label = new TextBlock();
            var input = new TextBox { Width = 235, MaxLength = 128 };
            input.TextChanged += (_, _) => InvalidateQuery();
            filters.Children.Add(new StackPanel { Spacing = 3, Children = { label, input } });
            _sources.Add(source, (label, input));
        }
        var dates = new WrapPanel { ItemSpacing = 12, LineSpacing = 6 };
        _from.Width = _to.Width = 235;
        _from.Text = DateTimeOffset.UtcNow.AddHours(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        _to.PlaceholderText = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        dates.Children.Add(new StackPanel { Spacing = 3, Children = { _fromLabel, _from } });
        dates.Children.Add(new StackPanel { Spacing = 3, Children = { _toLabel, _to } });
        _from.TextChanged += (_, _) => InvalidateQuery();
        _to.TextChanged += (_, _) => InvalidateQuery();
        var buttons = new WrapPanel { ItemSpacing = 10, LineSpacing = 6, Children = { _query, _older, _live } };
        var controls = new StackPanel { Spacing = 7, Children = { _notice, filters, dates, buttons, _status } };
        SetDock(controls, Dock.Top);
        Children.Add(controls);
        Children.Add(_rows);
        var connection = context.ServerConnection.ObserveInvalidation(() => Dispatcher.UIThread.Post(() =>
        {
            if (_closed.IsCancellationRequested) return;
            Stop();
            _lastQuery = null;
            _lastPage = null;
            _rows.ItemsSource = null;
            ShowStatus("timeline.unavailable");
        }));
        closed.Register(connection.Dispose);
        _query.Click += async (_, _) => await StartAsync(requestPermission: true);
        _older.Click += async (_, _) => await ReadOlderAsync();
        _live.IsCheckedChanged += (_, _) => { if (_live.IsChecked != true) Stop(); };
        Localize(strings);
        _older.IsEnabled = false;
    }

    internal void Localize(IReadOnlyDictionary<string, string> strings)
    {
        _strings = strings;
        foreach (var (source, (label, _)) in _sources)
            label.Text = Label("timeline.source." + source);
        _notice.Text = Label("timeline.notice");
        _fromLabel.Text = Label("timeline.from");
        _toLabel.Text = Label("timeline.to");
        _query.Content = Label("timeline.query");
        _older.Content = Label("timeline.older");
        _live.Content = Label("timeline.live");
        Render();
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
        var reading = _reading;
        _reading = null;
        _following = false;
        reading?.Cancel();
    }

    internal void StopFollowing()
    {
        if (!_following) return;
        _live.IsChecked = false;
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

    private Task StartAsync(bool requestPermission)
    {
        Stop();
        _lastQuery = null;
        _lastPage = null;
        _rows.ItemsSource = null;
        var targets = _sources.Select(pair => new LogsTimelineTarget(pair.Key, pair.Value.Input.Text?.Trim() ?? ""))
            .Where(target => target.ResourceId.Length != 0).ToArray();
        var follow = _live.IsChecked == true;
        var now = DateTimeOffset.UtcNow;
        var end = now;
        if (targets.Length == 0 || !ReadDate(_from.Text, out var start)
            || (!string.IsNullOrWhiteSpace(_to.Text) && !ReadDate(_to.Text, out end))
            || start >= end || end - start > TimeSpan.FromDays(31) || follow && !string.IsNullOrWhiteSpace(_to.Text))
        {
            ShowStatus("timeline.invalid");
            return Task.CompletedTask;
        }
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
            if (requestPermission && !_context.Permissions.IsGranted(AppPermissions.ServerLogsTimelineRead))
                await _context.Permissions.RequestAsync(AppPermissions.ServerLogsTimelineRead, token);
            if (!ReferenceEquals(_reading, reading)) return;
            _following = follow;
            while (!token.IsCancellationRequested)
            {
                var result = await _context.ServerAlerts.QueryTimelineAsync(query, token);
                if (!ReferenceEquals(_reading, reading) || token.IsCancellationRequested) return;
                _lastQuery = query;
                _lastPage = result.Page;
                ShowStatus(result.InvalidQuery ? "timeline.invalid" : result.Status switch
                {
                    AppCapabilityResult.PermissionDenied => "timeline.denied",
                    AppCapabilityResult.Succeeded when result.Page?.Entries.Count == 0 => "timeline.empty",
                    AppCapabilityResult.Succeeded => null,
                    _ => "timeline.unavailable"
                });
                if (!follow || result.Status != AppCapabilityResult.Succeeded) return;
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
            }
        }
    }

    private void ShowStatus(string? key)
    {
        _statusKey = key;
        Render();
    }

    private void Render()
    {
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
        _rows.ItemsSource = _lastPage?.Entries.Select(row => new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = $"{row.OriginalTimestamp}  ·  {Label("timeline.source." + row.Target.Source)} {row.Target.ResourceId}" +
                $"  ·  {Label("timeline.kind." + row.Kind)}" +
                (row.Channel is { } channel ? $"  ·  {channel}" : "") + $"\n{row.Message}" +
                (row.Truncated ? $"  [{Label("timeline.truncated")}]" : "")
        }).ToArray();
        _older.IsEnabled = _lastPage?.Next is not null;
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
