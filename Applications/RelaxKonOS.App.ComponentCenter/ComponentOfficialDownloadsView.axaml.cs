using Avalonia.Controls;

namespace RelaxKonOS.App.ComponentCenter;

public partial class ComponentOfficialDownloadsView : UserControl
{
    public ComponentOfficialDownloadsView()
    {
        InitializeComponent();
        SourceFields.SizeChanged += (_, args) =>
        {
            var stack = args.NewSize.Width < 460;
            foreach (var field in new[] { OnlineVersion, ManualVersion })
            {
                Grid.SetColumn(field, stack ? 0 : 1);
                Grid.SetRow(field, stack ? 1 : 0);
                field.Margin = stack ? new Avalonia.Thickness(0, 10, 0, 0) : new Avalonia.Thickness(14, 0, 0, 0);
            }
        };
    }
}
