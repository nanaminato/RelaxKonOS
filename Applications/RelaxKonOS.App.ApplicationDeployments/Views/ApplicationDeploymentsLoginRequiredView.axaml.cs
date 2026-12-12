using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;

namespace RelaxKonOS.App.ApplicationDeployments.Views;

public partial class ApplicationDeploymentsLoginRequiredView : UserControl
{
    private IExternalAppContext _context = null!;
    private IExternalAppWindowHandle _owner = null!;
    private Func<Task> _resume = null!;
    private string _reason = "";
    private bool _permissions;
    private CancellationToken _closed;

    public ApplicationDeploymentsLoginRequiredView()
    {
        InitializeComponent();
        Loaded += (_, _) => (_permissions ? SettingsButton : CloseButton).Focus();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            _owner.Window.CloseCommand.Execute(null);
        };
    }

    internal void Configure(IExternalAppContext context, IExternalAppWindowHandle owner, string reason,
        bool permissions, Func<Task> resume)
    {
        _context = context;
        _owner = owner;
        _closed = owner.Closed;
        _reason = reason;
        _permissions = permissions;
        _resume = resume;
        RefreshLanguage();
    }

    internal void RefreshLanguage()
    {
        string Label(string key) => ApplicationDeploymentsLocalization.Resolve(_context.SystemLanguage, key, key);
        Notice.Text = Label("application_deployments." + _reason);
        SettingsButton.Content = Label("application_deployments.access.settings");
        SettingsButton.IsVisible = _permissions;
        RetryButton.Content = Label("application_deployments.access.retry");
        CloseButton.Content = Label("common.close");
    }

    private async void Settings_Click(object? sender, RoutedEventArgs e)
    {
        SettingsButton.IsEnabled = false;
        try { await _context.Permissions.OpenSettingsAsync(); }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
        catch (Exception) { _reason = "access.settings_failed"; RefreshLanguage(); }
        finally { SettingsButton.IsEnabled = true; }
    }

    private async void Retry_Click(object? sender, RoutedEventArgs e)
    {
        if (_closed.IsCancellationRequested) return;
        if (!_permissions || !_context.ServerConnection.IsCurrent)
        {
            // The Shell focuses existing single-window apps. Close this stale instance before relaunch.
            var activation = _context.Activations;
            var uri = RelaxKonOsActivationUris.LaunchApplication(_context.AppId);
            _owner.Window.CloseCommand.Execute(null);
            if (_closed.IsCancellationRequested) activation.Activate(uri);
            return;
        }
        if (!_context.Permissions.IsGranted(AppPermissions.ServerApplicationDeploymentsRead))
        {
            _reason = "access.read";
            RefreshLanguage();
            SettingsButton.Focus();
            return;
        }
        RetryButton.IsEnabled = SettingsButton.IsEnabled = false;
        try
        {
            await _resume();
            if (!_context.ServerConnection.IsCurrent)
            {
                _permissions = false;
                _reason = "session_changed";
                RefreshLanguage();
            }
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
        finally { RetryButton.IsEnabled = SettingsButton.IsEnabled = true; }
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => _owner.Window.CloseCommand.Execute(null);
}
