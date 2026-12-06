using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Observability;
using Rect = RelaxKonOS.Core.Primitives.Rect;

namespace RelaxKonOS.App.EventAlerts;

public sealed class EventAlertCenterApp : IExternalRemoteApplication, IExternalAppActivationHandler
{
    private LogsTimelineView? _timeline;
    private TabControl? _tabs;
    public ApplicationManifest Manifest { get; } = new(new AppId("relaxkonos.event-alerts"),
        "Event & Alert Center", "1.0.0", "⚠", "View operational alerts on the connected server",
        [AppPermissions.ServerEventAlertsRead, AppPermissions.ServerLogsTimelineRead], InstancePolicy: ApplicationInstancePolicy.SingleWindow);

    public Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default) =>
        OpenAsync(context, null, cancellationToken);

    public bool CanHandleActivation(Uri uri) => RelaxKonOSActivationUris.TryReadLogsTimeline(uri, out _);

    public Task HandleActivationAsync(IExternalAppContext context, Uri uri, CancellationToken cancellationToken = default) =>
        RelaxKonOSActivationUris.TryReadLogsTimeline(uri, out var target)
            ? OpenAsync(context, target, cancellationToken) : Task.CompletedTask;

    private Task OpenAsync(IExternalAppContext context, LogsTimelineTarget? target, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_tabs is not null && _timeline is not null)
        {
            if (target is null) return Task.CompletedTask;
            _tabs.SelectedIndex = 1;
            return _timeline.OpenAsync(target);
        }
        var root = new DockPanel { Margin = new Thickness(18) };
        var refresh = new Button { HorizontalAlignment = HorizontalAlignment.Right };
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold,
            FontSize = 18, Margin = new Thickness(0, 0, 0, 12) };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        var list = new ListBox();
        DockPanel.SetDock(refresh, Dock.Top);
        DockPanel.SetDock(summary, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(refresh);
        root.Children.Add(summary);
        root.Children.Add(status);
        root.Children.Add(list);

        var language = context.SystemLanguage;
        var strings = ReadStrings(language.CurrentLanguage);
        var alertTab = new TabItem { Header = strings["title"], Content = root };
        var timelineTab = new TabItem { Header = strings["timeline.title"] };
        var tabs = new TabControl { ItemsSource = new[] { alertTab, timelineTab }, SelectedIndex = target is null ? 0 : 1 };
        var window = context.Windows.ShowWindow(strings["title"], tabs, new Rect(100, 75, 950, 640), Manifest.IconGlyph);
        var closed = window.Closed;
        var timeline = new LogsTimelineView(context, closed, strings);
        timelineTab.Content = timeline;
        void WindowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(window.Window.IsActive) && !window.Window.IsActive)
                timeline.StopFollowing();
        }
        window.Window.PropertyChanged += WindowChanged;
        _tabs = tabs;
        _timeline = timeline;
        ServerAlertsResult? current = null;
        tabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, tabs)) return;
            if (tabs.SelectedIndex != 1) timeline.Stop();
            if (tabs.SelectedIndex == 0 && current is null && refresh.IsEnabled)
                _ = LoadAsync(requestPermission: false);
        };

        void UpdateText()
        {
            refresh.Content = current?.Status == AppCapabilityResult.PermissionDenied ? strings["grant"] : strings["refresh"];
            var snapshot = current?.Snapshot;
            summary.Text = snapshot is null ? "" : string.Format(strings["summary"],
                snapshot.OpenCount, snapshot.AcknowledgedCount, snapshot.CriticalCount);
            status.Text = current?.Status switch
            {
                AppCapabilityResult.PermissionDenied => strings["denied"],
                AppCapabilityResult.Unavailable => strings["unavailable"],
                AppCapabilityResult.Succeeded when snapshot?.Alerts.Count == 0 => strings["empty"],
                _ => "",
            };
        }

        async Task LoadAsync(bool requestPermission)
        {
            refresh.IsEnabled = false;
            try
            {
                if (requestPermission && current?.Status == AppCapabilityResult.PermissionDenied)
                    await context.Permissions.RequestAsync(AppPermissions.ServerEventAlertsRead, closed);
                current = await context.ServerAlerts.ReadAsync(closed);
                if (closed.IsCancellationRequested) return;
                list.ItemsSource = current.Snapshot?.Alerts.Select(alert =>
                    $"[{alert.Severity}] {alert.Type} — {alert.ProblemCode} — {alert.Status} ({alert.OccurrenceCount})").ToArray();
                UpdateText();
            }
            catch (OperationCanceledException) when (closed.IsCancellationRequested) { }
            finally { refresh.IsEnabled = !closed.IsCancellationRequested; }
        }

        void LanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (closed.IsCancellationRequested) return;
                strings = ReadStrings(args.CurrentLanguage);
                window.Window.Title = strings["title"];
                alertTab.Header = strings["title"];
                timelineTab.Header = strings["timeline.title"];
                timeline.Localize(strings);
                UpdateText();
            });
        }

        language.LanguageChanged += LanguageChanged;
        closed.Register(() =>
        {
            window.Window.PropertyChanged -= WindowChanged;
            language.LanguageChanged -= LanguageChanged;
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_tabs, tabs)) return;
                _tabs = null;
                _timeline = null;
            });
        });
        refresh.Click += async (_, _) => await LoadAsync(requestPermission: true);
        UpdateText();
        return target is null ? LoadAsync(requestPermission: false) : timeline.OpenAsync(target);
    }

    private static Dictionary<string, string> ReadStrings(string culture)
    {
        var language = culture.Split('-', 2)[0].ToLowerInvariant() switch
        {
            "ja" => "ja-JP",
            "zh" => "zh-CN",
            _ => "en-US",
        };
        using var stream = typeof(EventAlertCenterApp).Assembly.GetManifestResourceStream($"EventAlerts.Localization.{language}.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }
}
