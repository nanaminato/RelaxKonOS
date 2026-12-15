using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.Firewall.Views;

public partial class FirewallObservationView : UserControl
{
    public FirewallObservationView() => InitializeComponent();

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
