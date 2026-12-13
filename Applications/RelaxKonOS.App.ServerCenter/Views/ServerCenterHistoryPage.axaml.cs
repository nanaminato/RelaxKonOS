using Avalonia.Data.Converters;
using Avalonia.Controls;
using Avalonia.Data;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.ServerCenter.Views;

public partial class ServerCenterHistoryPage : UserControl
{
    public ServerCenterHistoryPage(IServerCenterHistoryPresentation presentation)
    {
        InitializeComponent();
        DataContext = presentation;
        AttachedToVisualTree += (_, _) =>
        {
            if (presentation.LoadOperationHistoryCommand.CanExecute(null))
                presentation.LoadOperationHistoryCommand.Execute(null);
        };
        HistoryScroll.SizeChanged += (_, e) =>
        {
            HistoryGrid.MaxHeight = Math.Max(175, e.NewSize.Height - 100);
            var narrow = e.NewSize.Width < 560;
            HistoryGrid.Columns[0].IsVisible = !narrow;
            HistoryGrid.Columns[3].IsVisible = !narrow;
            HistoryGrid.Columns[1].Width = narrow ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(106);
            HistoryGrid.Columns[2].Width = HistoryGrid.Columns[1].Width;
        };
        BindHeader(0, nameof(IServerCenterHistoryPresentation.HistoryTimeHeader));
        BindHeader(1, nameof(IServerCenterHistoryPresentation.HistoryKindHeader));
        BindHeader(2, nameof(IServerCenterHistoryPresentation.HistoryStateHeader));
        BindHeader(3, nameof(IServerCenterHistoryPresentation.HistoryMessageHeader));

        BindLabel(1, "Kind");
        BindLabel(2, "State");

        void BindLabel(int index, string property)
        {
            ((DataGridTextColumn)HistoryGrid.Columns[index]).Binding = new MultiBinding
            {
                Bindings =
                {
                    new Binding(property),
                    new Binding(nameof(IServerCenterHistoryPresentation.HistoryLabels)) { Source = presentation }
                },
                Converter = new FuncMultiValueConverter<object, string>(values =>
                    values.ToArray() is [Enum value, IReadOnlyDictionary<Enum, string> labels]
                        ? labels.GetValueOrDefault(value) ?? value.ToString()
                        : string.Empty)
            };
        }

        void BindHeader(int index, string property) =>
            HistoryGrid.Columns[index].Bind(DataGridColumn.HeaderProperty, new Binding(property) { Source = presentation });
    }
}
