using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.Tunnels.Views;

public partial class TunnelLoginRequiredView : UserControl
{
    public TunnelLoginRequiredView() => InitializeComponent();

    public TunnelLoginRequiredView(Func<string, string> localize, ISystemLanguage language, string key,
        Action<bool> dismiss, Func<Task>? openPermissions) : this()
    {
        var reason = key;
        PermissionsButton.IsVisible = openPermissions != null;
        CloseButton.IsVisible = openPermissions == null;
        if (openPermissions == null) ReopenButton.Classes.Add("primary");
        Loaded += (_, _) => (openPermissions == null ? ReopenButton : PermissionsButton).Focus();
        ReopenButton.Click += (_, _) => dismiss(true);
        CloseButton.Click += (_, _) => dismiss(false);
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            dismiss(false);
        };
        PermissionsButton.Click += async (_, _) =>
        {
            if (openPermissions == null || !PermissionsButton.IsEnabled) return;
            PermissionsButton.IsEnabled = false;
            try
            {
                await openPermissions();
                reason = key;
            }
            catch (Exception) { reason = "tunnels.permissions_failed"; }
            finally
            {
                PermissionsButton.IsEnabled = true;
                Refresh();
            }
        };

        void Refresh()
        {
            Notice.Text = localize(reason);
            PermissionsButton.Content = localize("tunnels.permissions");
            ReopenButton.Content = localize("tunnels.reopen");
            CloseButton.Content = localize("tunnels.close");
        }

        void LanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
        {
            if (Dispatcher.UIThread.CheckAccess()) Refresh();
            else Dispatcher.UIThread.Post(Refresh);
        }

        Refresh();
        AttachedToVisualTree += (_, _) =>
        {
            language.LanguageChanged += LanguageChanged;
            Refresh();
        };
        DetachedFromVisualTree += (_, _) => language.LanguageChanged -= LanguageChanged;
    }
}
