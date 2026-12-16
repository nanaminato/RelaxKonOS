using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using RelaxKonOS.Core.Input;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.EventAlerts;

internal sealed class AlertListView : DockPanel
{
    internal Button RefreshButton { get; } = new();
    internal TextBox Filter { get; } = new() { MinWidth = 0 };
    internal Button Clear { get; } = new()
    {
        Classes = { "icon" },
        Content = new Avalonia.Controls.Shapes.Path { Classes = { "command-mark", "dismiss" } }
    };
    internal ListBox Rows { get; } = new();
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    internal TextBlock Status { get; } = new() { TextWrapping = TextWrapping.Wrap };
    private Dictionary<string, string> _strings = null!;
    private ServerAlertsResult? _result;
    private bool _busy;
    private ServerAlertsSnapshot? Snapshot => _result?.Status == AppCapabilityResult.Succeeded ? _result.Snapshot : null;

    public AlertListView()
    {
        Margin = new Thickness(12);
        var commands = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 4 };
        Grid.SetColumn(Clear, 1);
        Grid.SetColumn(RefreshButton, 2);
        commands.Children.Add(Filter);
        commands.Children.Add(Clear);
        commands.Children.Add(RefreshButton);
        foreach (var item in new Control[] { commands, _summary, Status })
        {
            item.Margin = new Thickness(0, 0, 0, 8);
            SetDock(item, Dock.Top);
            Children.Add(item);
        }
        Children.Add(Rows);
        ScrollViewer.SetHorizontalScrollBarVisibility(Rows, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        AutomationProperties.SetLiveSetting(Status, AutomationLiveSetting.Polite);
        Clear.Click += (_, _) => ClearSearch();
        Filter.TextChanging += (_, _) => UpdateRows();
        Key? returningArrow = null;
        Filter.LostFocus += (_, _) => returningArrow = null;
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key == returningArrow) returningArrow = null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F5 && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                if (!_busy && RefreshButton.IsEnabled && _result?.Status != AppCapabilityResult.PermissionDenied)
                    RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return;
            }
            if (!Filter.IsVisible) return;
            if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                Filter.Focus();
                Filter.SelectAll();
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && !string.IsNullOrEmpty(Filter.Text))
                ClearSearch();
            else if (Filter.IsFocused && e.KeyModifiers == KeyModifiers.None && e.Key is Key.Down or Key.Up or Key.Enter)
            {
                if (e.Key == returningArrow) { e.Handled = true; return; }
                if (Rows.ItemCount == 0) Filter.SelectAll();
                else
                {
                    var index = e.Key == Key.Up ? Rows.ItemCount - 1 : 0;
                    Rows.SelectedIndex = index;
                    Rows.ScrollIntoView(index);
                    Rows.UpdateLayout();
                    Rows.ContainerFromIndex(index)?.Focus(NavigationMethod.Directional);
                }
            }
            else if (e.KeyModifiers == KeyModifiers.None && Rows.IsKeyboardFocusWithin &&
                     (e.Key == Key.Up && Rows.ContainerFromIndex(0)?.IsFocused == true ||
                      e.Key == Key.Down && Rows.ContainerFromIndex(Rows.ItemCount - 1)?.IsFocused == true))
            {
                if (Filter.Focus(NavigationMethod.Directional))
                {
                    returningArrow = e.Key;
                    Filter.SelectAll();
                }
            }
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private void ClearSearch()
    {
        Filter.Text = string.Empty;
        Filter.Focus();
    }

    internal void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateStatus();
    }

    internal void Display(ServerAlertsResult? result, Dictionary<string, string> strings)
    {
        _strings = strings;
        _result = result;
        RefreshButton.Content = strings[result?.Status == AppCapabilityResult.PermissionDenied ? "grant" : "refresh"];
        Filter.PlaceholderText = strings["filter"];
        AutomationProperties.SetName(Filter, strings["filter"]);
        AutomationProperties.SetName(Clear, strings["clear"]);
        ToolTip.SetTip(Clear, strings["clear"]);
        var snapshot = Snapshot;
        _summary.IsVisible = snapshot != null;
        _summary.Text = snapshot == null ? "" : string.Format(strings["summary"],
            snapshot.OpenCount, snapshot.AcknowledgedCount, snapshot.CriticalCount);
        Filter.IsVisible = snapshot?.Alerts.Count > 0;
        if (result?.Status == AppCapabilityResult.PermissionDenied) Filter.Text = "";
        UpdateRows(relabel: true);
    }

    private string Label(string value) => _strings.GetValueOrDefault("alert." + value.ToLowerInvariant(), value);

    private Control CreateRow(ServerAlert alert)
    {
        var row = new StackPanel { Spacing = 3, Margin = new Thickness(0, 4) };
        var title = new TextBlock { Text = Label(alert.Type), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
        ToolTip.SetTip(title, alert.Type);
        row.Children.Add(title);
        var metadata = $"{Label(alert.Severity)} · {Label(alert.Status)}";
        if (alert.OccurrenceCount > 1) metadata += " · " + string.Format(_strings["occurrences"], alert.OccurrenceCount);
        row.Children.Add(new TextBlock { Text = metadata, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        var last = alert.LastOccurredAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", System.Globalization.CultureInfo.InvariantCulture);
        row.Children.Add(new TextBlock
        {
            Text = string.Format(_strings["lastOccurrence"], last), TextWrapping = TextWrapping.Wrap, FontSize = 12
        });
        if (!string.IsNullOrWhiteSpace(alert.ProblemCode) && alert.ProblemCode != title.Text)
            row.Children.Add(new SelectableTextBlock { Text = alert.ProblemCode, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        return row;
    }

    private void UpdateRows(bool relabel = false)
    {
        var terms = SearchText.FoldWidth(Filter.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Clear.IsVisible = Filter.IsVisible && !string.IsNullOrEmpty(Filter.Text);
        var restoreFocus = Rows.IsKeyboardFocusWithin;
        var selected = (Rows.SelectedItem as ServerAlert)?.AlertId;
        if (relabel)
            Rows.ItemTemplate = new FuncDataTemplate<ServerAlert>((alert, _) => alert is null ? null : CreateRow(alert));
        var matches = Snapshot?.Alerts.Where(alert =>
        {
            if (terms.Length == 0) return true;
            var fields = new[] { alert.Type, alert.Severity, alert.Status, alert.ProblemCode,
                Label(alert.Type), Label(alert.Status), Label(alert.Severity) };
            return terms.All(term => fields.Any(field =>
                SearchText.FoldWidth(field).Contains(term, StringComparison.CurrentCultureIgnoreCase)));
        }).ToArray();
        Rows.ItemsSource = matches;
        Rows.SelectedItem = matches?.FirstOrDefault(alert => alert.AlertId == selected);
        Rows.IsVisible = Rows.ItemCount > 0;
        UpdateStatus();
        if (!restoreFocus) return;
        if (Rows.SelectedIndex >= 0)
        {
            Rows.ScrollIntoView(Rows.SelectedIndex);
            Rows.UpdateLayout();
            Rows.ContainerFromIndex(Rows.SelectedIndex)?.Focus(NavigationMethod.Directional);
        }
        else if (Filter.IsVisible) Filter.Focus(NavigationMethod.Directional);
        else RefreshButton.Focus(NavigationMethod.Directional);
    }

    private void UpdateStatus()
    {
        Status.Text = _busy ? _strings["loading"] : _result?.Status switch
        {
            AppCapabilityResult.PermissionDenied => _strings["denied"],
            AppCapabilityResult.Unavailable => _strings["unavailable"],
            AppCapabilityResult.Succeeded when Rows.ItemCount == 0 => _strings[Filter.IsVisible ? "no_match" : "empty"],
            _ => "",
        };
        Status.IsVisible = !string.IsNullOrEmpty(Status.Text);
    }
}
