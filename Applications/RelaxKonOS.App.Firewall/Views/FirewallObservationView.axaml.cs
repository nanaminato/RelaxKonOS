using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.Firewall.Views;

public partial class FirewallObservationView : UserControl
{
    public FirewallObservationView()
    {
        InitializeComponent();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => (DataContext as FirewallObservationViewModel)?.ExpireReview(DateTimeOffset.UtcNow);
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) => timer.Stop();
    }

    public FirewallObservationView(IServerFirewallObservation client, ISystemLanguage language,
        IExternalServerConnection connection) : this()
    {
        IDisposable? subscription = null;
        void Localize(object? sender, SystemLanguageChangedEventArgs e) =>
            (DataContext as FirewallObservationViewModel)?.RefreshLocalization();

        AttachedToVisualTree += async (_, _) =>
        {
            var model = new FirewallObservationViewModel(client, key => FirewallLocalization.Resolve(language, key, key));
            DataContext = model;
            language.LanguageChanged += Localize;
            subscription = connection.ObserveInvalidation(() => Dispatcher.UIThread.Post(model.Retire));
            if (connection.IsCurrent) await model.RefreshAsync();
            else model.Retire();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            subscription?.Dispose();
            subscription = null;
            language.LanguageChanged -= Localize;
            (DataContext as FirewallObservationViewModel)?.Retire();
            DataContext = null;
        };
    }
}
