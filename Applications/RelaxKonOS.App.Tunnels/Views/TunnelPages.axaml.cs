using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.App.Tunnels;
using RelaxKonOS.Protocol.Tunnels;

namespace RelaxKonOS.App.Tunnels.Views;

public partial class TunnelOverviewView : UserControl
{
    public TunnelOverviewView() => InitializeComponent();
    public Action<string>? Navigate { get; init; }
    private void OpenSection(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string section }) Navigate?.Invoke(section);
    }
}
public partial class TunnelDefinitionsView : UserControl
{
    public TunnelDefinitionsView()
    {
        InitializeComponent();
        DefinitionsGrid.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key != Avalonia.Input.Key.Enter || args.KeyModifiers != Avalonia.Input.KeyModifiers.None ||
                DataContext is not TunnelManagerViewModel model || !model.EditTunnelCommand.CanExecute(null)) return;
            args.Handled = true;
            model.EditTunnelCommand.Execute(null);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var stateColumn = DefinitionsGrid.Columns.OfType<DataGridTextColumn>()
            .Single(column => column.SortMemberPath == nameof(TunnelDefinitionDto.State));
        stateColumn.Binding = new Avalonia.Data.Binding(nameof(TunnelDefinitionDto.State))
        {
            Converter = new TunnelEnumTextConverter(key => (DataContext as TunnelObservableObject)?.Labels(key) ?? key),
        };
    }
}
public partial class TunnelServersView : UserControl
{
    public TunnelServersView()
    {
        InitializeComponent();
        ServersGrid.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key != Avalonia.Input.Key.Enter || args.KeyModifiers != Avalonia.Input.KeyModifiers.None ||
                DataContext is not TunnelManagerViewModel model) return;
            var command = model.CanManage ? model.EditProfileCommand : model.OpenLogsCommand;
            if (!command.CanExecute(null)) return;
            args.Handled = true;
            command.Execute(null);
        }, RoutingStrategies.Tunnel);
        var mode = ServersGrid.Columns.OfType<DataGridTextColumn>().Single(c => c.SortMemberPath == "RuntimeMode");
        mode.Binding = new Avalonia.Data.Binding(nameof(TunnelServerProfileDto.RuntimeMode))
        {
            Converter = new Avalonia.Data.Converters.FuncValueConverter<TunnelRuntimeMode, string>(value =>
                (DataContext as TunnelObservableObject)?.Labels($"tunnels.option.{value}") ?? value.ToString())
        };
    }
}
public partial class TunnelRuntimeView : UserControl { public TunnelRuntimeView() => InitializeComponent(); }
public partial class TunnelManagedFrpsView : UserControl { public TunnelManagedFrpsView() => InitializeComponent(); }
public partial class TunnelManagedFrpsConfigurationView : UserControl
{
    public Action? CloseAction { get; set; }
    public TunnelManagedFrpsConfigurationView()
    {
        InitializeComponent();
        SizeChanged += (_, args) =>
        {
            var narrow = args.NewSize.Width < 540;
            ArrangeFields(NetworkFields, narrow);
            ArrangeFields(DashboardFields, narrow);
        };
    }

    private static void ArrangeFields(Grid grid, bool narrow)
    {
        int columns = narrow ? 1 : 2;
        if (grid.ColumnDefinitions.Count == columns) return;
        grid.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "*,*");
        grid.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", (grid.Children.Count + columns - 1) / columns)));
        for (int i = 0; i < grid.Children.Count; i++)
        {
            Grid.SetRow(grid.Children[i], i / columns);
            Grid.SetColumn(grid.Children[i], i % columns);
            Grid.SetColumnSpan(grid.Children[i], i == 4 ? columns : 1);
        }
    }
    private void CloseButton_Click(object? sender, RoutedEventArgs e) => CloseAction?.Invoke();
}
public partial class TunnelManagedFrpsDiagnosticsView : UserControl
{
    public Action? CloseAction { get; set; }
    public TunnelManagedFrpsDiagnosticsView() => InitializeComponent();
    private void CloseButton_Click(object? sender, RoutedEventArgs e) => CloseAction?.Invoke();
}
public partial class TunnelProfileEditorView : UserControl
{
    public TunnelProfileEditorView()
    {
        InitializeComponent();
        TunnelEditorLayout.Install(Fields);
        foreach (var box in new[] { RuntimeModesBox, AuthKindsBox, TlsModesBox })
        {
            box.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Enum>((value, _) =>
            {
                var label = new TextBlock();
                label.Bind(TextBlock.TextProperty, LocExtension.CreateBinding(this, $"tunnels.option.{value}"));
                return label;
            });
        }
    }
}
public partial class TunnelDefinitionEditorView : UserControl
{
    public TunnelDefinitionEditorView()
    {
        InitializeComponent();
        TunnelEditorLayout.Install(Fields);
    }
}

internal static class TunnelEditorLayout
{
    public static void Install(Grid fields)
    {
        fields.SizeChanged += (_, args) =>
        {
            var narrow = args.NewSize.Width < 460;
            var columns = narrow ? 1 : 2;
            if (fields.ColumnDefinitions.Count == columns) return;
            fields.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "*,*");
            fields.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto,Auto,Auto,Auto,Auto,Auto" : "Auto,Auto,Auto,Auto");
            for (var i = 0; i < fields.Children.Count; i++)
            {
                var field = fields.Children[i];
                Grid.SetRow(field, i / columns);
                Grid.SetColumn(field, i % columns);
                Grid.SetColumnSpan(field, i == fields.Children.Count - 1 ? columns : 1);
            }
        };
    }
}
public partial class TunnelLogWindowView : UserControl { public TunnelLogWindowView() => InitializeComponent(); }
