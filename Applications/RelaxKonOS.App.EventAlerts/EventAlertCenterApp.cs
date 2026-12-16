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
        "Event & Alert Center", "1.0.7", "⚠", "View operational alerts on the connected server",
        [AppPermissions.ServerEventAlertsRead, AppPermissions.ServerLogsTimelineRead], InstancePolicy: ApplicationInstancePolicy.SingleWindow);

    public Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default) =>
        OpenAsync(context, null, cancellationToken);

    public bool CanHandleActivation(Uri uri) => RelaxKonOsActivationUris.TryReadLogsTimeline(uri, out _);

    public Task HandleActivationAsync(IExternalAppContext context, Uri uri, CancellationToken cancellationToken = default) =>
        RelaxKonOsActivationUris.TryReadLogsTimeline(uri, out var target)
            ? OpenAsync(context, target, cancellationToken) : Task.CompletedTask;

    private Task OpenAsync(IExternalAppContext context, LogsTimelineTarget? target, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // A deep link can arrive before the dispatcher clears the closed window's controls.
        if (_tabs is not null && _timeline is { IsClosed: false })
        {
            if (target is null) return Task.CompletedTask;
            _tabs.SelectedIndex = 1;
            return _timeline.OpenAsync(target);
        }
        var root = new AlertListView();
        var refresh = root.RefreshButton;

        var language = context.SystemLanguage;
        var strings = ReadStrings(language.CurrentLanguage);
        var alertTab = new TabItem { Header = strings["alerts"], Content = root };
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

        void UpdateText() => root.Display(current, strings);

        async Task LoadAsync(bool requestPermission)
        {
            if (!refresh.IsEnabled || closed.IsCancellationRequested) return;
            refresh.IsEnabled = false;
            root.SetBusy(true);
            try
            {
                if (requestPermission && current?.Status == AppCapabilityResult.PermissionDenied)
                    await context.Permissions.RequestAsync(AppPermissions.ServerEventAlertsRead, closed);
                current = await context.ServerAlerts.ReadAsync(closed);
                if (closed.IsCancellationRequested) return;
                UpdateText();
            }
            catch (OperationCanceledException) when (closed.IsCancellationRequested) { }
            finally
            {
                root.SetBusy(false);
                refresh.IsEnabled = !closed.IsCancellationRequested;
            }
        }

        void LanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (closed.IsCancellationRequested) return;
                strings = ReadStrings(args.CurrentLanguage);
                window.Window.Title = strings["title"];
                alertTab.Header = strings["alerts"];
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

    internal static Dictionary<string, string> ReadStrings(string culture)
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
