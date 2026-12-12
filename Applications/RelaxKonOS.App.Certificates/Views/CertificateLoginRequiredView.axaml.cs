using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.Certificates.Views;

public partial class CertificateLoginRequiredView : UserControl
{
    public CertificateLoginRequiredView(ISystemLanguage language)
    {
        InitializeComponent();
        DataContext = language;
        ShowReason("certificates.login_required");
        Loaded += (_, _) => (SettingsButton.IsVisible ? SettingsButton : RetryButton).Focus();
    }

    private IDisposable? _message;

    internal void ShowReason(string key)
    {
        _message?.Dispose();
        _message = Notice.Bind(TextBlock.TextProperty, (Binding)new LocExtension(key).ProvideValue(null!));
        SettingsButton.IsVisible = key is "certificates.permission.read_required" or "certificates.access.settings_failed";
    }

    internal void Configure(IExternalAppContext context, IExternalAppWindowHandle owner, Func<Task> retry)
    {
        var closed = owner.Closed;
        void Close() => owner.Window.CloseCommand.Execute(null);
        CloseButton.Click += (_, _) => Close();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        SettingsButton.Click += async (_, _) =>
        {
            SettingsButton.IsEnabled = false;
            try { await context.Permissions.OpenSettingsAsync(); }
            catch (Exception) { if (!closed.IsCancellationRequested) ShowReason("certificates.access.settings_failed"); }
            finally { SettingsButton.IsEnabled = true; }
        };
        RetryButton.Click += async (_, _) =>
        {
            if (closed.IsCancellationRequested) return;
            RetryButton.IsEnabled = false;
            try { await retry(); }
            catch (OperationCanceledException) when (closed.IsCancellationRequested) { }
            finally { RetryButton.IsEnabled = true; }
        };
    }
}
