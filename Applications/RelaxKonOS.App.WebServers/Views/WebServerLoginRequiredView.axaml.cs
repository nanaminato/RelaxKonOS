using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.WebServers.Views;

public partial class WebServerLoginRequiredView : UserControl
{
    private IDisposable? _message;

    public WebServerLoginRequiredView(ISystemLanguage language, string reason)
    {
        InitializeComponent();
        DataContext = language;
        ShowReason(reason);
        Loaded += (_, _) => (SettingsButton.IsVisible ? SettingsButton : RetryButton).Focus();
    }

    internal void ShowReason(string key)
    {
        _message?.Dispose();
        _message = Notice.Bind(TextBlock.TextProperty, (Binding)new LocExtension(key).ProvideValue(null!));
        SettingsButton.IsVisible = key is "webservers.permission.read_required" or "webservers.access.settings_failed";
    }

    internal void Configure(IAppPermissionScope permissions, IExternalAppWindowHandle owner, Func<Task> retry)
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
        async Task RunAsync(Func<Task> action, string failure)
        {
            if (closed.IsCancellationRequested || !RetryButton.IsEnabled) return;
            SettingsButton.IsEnabled = RetryButton.IsEnabled = false;
            try { await action(); }
            catch (Exception) { if (!closed.IsCancellationRequested) ShowReason(failure); }
            finally { SettingsButton.IsEnabled = RetryButton.IsEnabled = true; }
        }
        SettingsButton.Click += async (_, _) => await RunAsync(permissions.OpenSettingsAsync, "webservers.access.settings_failed");
        RetryButton.Click += async (_, _) => await RunAsync(retry, "webservers.access.retry_failed");
    }
}
