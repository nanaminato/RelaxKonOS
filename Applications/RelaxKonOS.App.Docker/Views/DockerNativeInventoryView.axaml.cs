using Avalonia.Controls;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.Docker.Views;

public partial class DockerNativeInventoryView : UserControl
{
    public DockerNativeInventoryView(IServerDockerResources resources, ISystemLanguage language,
        IServerFiles? files = null, IExternalAppWindowHandle? owner = null) : this()
    {
        void Localize(object? sender, SystemLanguageChangedEventArgs e) =>
            (DataContext as DockerNativeInventoryViewModel)?.RefreshLocalization();

        AttachedToVisualTree += async (_, _) =>
        {
            var model = new DockerNativeInventoryViewModel(resources, DockerLocalization.ForLanguage(language), files, owner);
            DataContext = model;
            language.LanguageChanged += Localize;
            await model.RefreshAsync();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            language.LanguageChanged -= Localize;
            (DataContext as DockerNativeInventoryViewModel)?.Retire();
            DataContext = null;
        };
    }

    public DockerNativeInventoryView()
    {
        InitializeComponent();
        var expiry = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        expiry.Tick += (_, _) => (DataContext as DockerNativeInventoryViewModel)?.ExpireReview(DateTimeOffset.UtcNow);
        AttachedToVisualTree += (_, _) => expiry.Start();
        DetachedFromVisualTree += (_, _) => expiry.Stop();
        SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 660;
            Columns.ColumnDefinitions = new ColumnDefinitions(compact ? "*" : "*,*");
            Columns.RowDefinitions = new RowDefinitions(compact ? "*,*" : "*");
            Columns.RowSpacing = compact ? 12 : 0;
            Grid.SetColumn(ProjectsPane, compact ? 0 : 1);
            Grid.SetRow(ProjectsPane, compact ? 1 : 0);
        };
    }
}
