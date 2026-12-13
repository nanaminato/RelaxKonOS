using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Input.Platform;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer.Views;

public partial class CloudConnectionView
{
    private CancellationTokenSource? _authorization;
    private Uri? _authorizationUri;

    private void ManualAuthorization_Changed(object? sender, RoutedEventArgs e) => UpdateConnectionFields();

    private async void ConfigureProvider_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _client is null) return;
        const string protocol = "baidu-netdisk";
        if (string.IsNullOrWhiteSpace(ProviderClientId.Text) || string.IsNullOrWhiteSpace(ProviderClientSecret.Text))
        { Status.Text = Text("auth_configuration_required"); return; }
        var request = new CloudAuthorizationConfigurationRequest(ProviderClientId.Text.Trim(), ProviderClientSecret.Text);
        ProviderClientSecret.Text = null;
        await RunAsync(async ct =>
        {
            await _client.ConfigureCloudAuthorizationAsync(protocol, request, ct);
            ct.ThrowIfCancellationRequested();
            ProviderConfiguration.IsExpanded = false;
            Status.Text = Text("auth_configured");
        });
    }

    private async void Authorize_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _client is null || _authorization is not null) return;
        var name = ConnectionName.Text?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            Status.Text = Text("auth_name_required");
            ConnectionName.Focus();
            ConnectionName.BringIntoView();
            return;
        }
        const string protocol = "baidu-netdisk";
        var client = _client;
        using var source = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        Guid? sessionId = null;
        _authorization = source;
        _busy = true;
        UpdateButtons();
        ShowAuthorization();
        try
        {
            using var providerTimeout = CancellationTokenSource.CreateLinkedTokenSource(source.Token);
            providerTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            var providers = await client.CloudAuthorizationProvidersAsync(providerTimeout.Token);
            source.Token.ThrowIfCancellationRequested();
            if (!providers.Any(p => p.Protocol == protocol && p.Configured))
            {
                AuthorizationStatus.Text = Text("auth_not_configured");
                return;
            }
            // Finish a bounded start even if the view closes, so the resulting session can be cancelled.
            using var startTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var session = await client.StartCloudAuthorizationAsync(new CloudAuthorizationStartRequest(protocol, name, EnableWrites.IsChecked == true, _editing), startTimeout.Token);
            if (source.IsCancellationRequested)
            {
                await CancelSessionQuietlyAsync(client, session.Id);
                return;
            }
            sessionId = session.Id;
            if (!CloudAuthorizationNavigation.TryGetBrowserUri(protocol, session.AuthorizationUrl, out var uri))
                throw new InvalidOperationException("Unsupported authorization address");
            AuthorizationCode.Text = session.UserCode ?? "";
            AuthorizationCode.IsVisible = !string.IsNullOrEmpty(session.UserCode);
            SetAuthorizationLink(uri);
            _ = OpenAuthorizationBrowserAsync();
            while (session.Status == "pending")
            {
                if (DateTimeOffset.UtcNow >= session.ExpiresAt)
                {
                    AuthorizationStatus.Text = Text("auth_expired");
                    return;
                }
                AuthorizationStatus.Text = Text("auth_pending") + " " + session.ExpiresAt.ToLocalTime().ToString("t");
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(session.PollIntervalSeconds, 1, 60)), source.Token);
                using var pollTimeout = CancellationTokenSource.CreateLinkedTokenSource(source.Token);
                pollTimeout.CancelAfter(TimeSpan.FromSeconds(30));
                session = await client.CloudAuthorizationAsync(session.Id, pollTimeout.Token);
                source.Token.ThrowIfCancellationRequested();
            }
            AuthorizationStatus.Text = Text("auth_" + (session.Status is "completed" or "denied" or "expired" or "cancelled" ? session.Status : "failed"));
            if (session.Status == "completed" && session.ConnectionId is { } id)
            {
                sessionId = null;
                Saved?.Invoke(id);
            }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (OperationCanceledException) { AuthorizationStatus.Text = Text("timeout"); }
        catch (Exception)
        {
            // Provider responses and redirect URLs can contain credentials; never show/log raw exceptions.
            if (!source.IsCancellationRequested) AuthorizationStatus.Text = Text("auth_failed");
        }
        finally
        {
            if (ReferenceEquals(_authorization, source))
            {
                var restoreFocus = AuthorizationPanel.IsKeyboardFocusWithin;
                SetAuthorizationLink(null);
                AuthorizationCode.Text = "";
                AuthorizationCode.IsVisible = false;
                _authorization = null;
                _busy = false;
                UpdateButtons();
                ReturnToForm(AuthorizationStatus.Text, restoreFocus);
            }
            if (sessionId is { } pendingId) await CancelSessionQuietlyAsync(client, pendingId);
        }
    }

    private async Task OpenAuthorizationBrowserAsync()
    {
        if (_authorizationUri is not { } uri || _authorization is not { } authorization) return;
        var opened = false;
        try
        {
            if (TopLevel.GetTopLevel(this) is { } top)
                opened = await top.Launcher.LaunchUriAsync(uri);
        }
        catch (Exception) { /* The launcher's exception may include the authorization URL. */ }
        if (ReferenceEquals(_authorization, authorization))
            AuthorizationLinkStatus.Text = opened ? "" : Text("auth_browser_failed");
    }

    private async void AuthorizationOpen_Click(object? sender, RoutedEventArgs e) => await OpenAuthorizationBrowserAsync();

    private async void AuthorizationCopy_Click(object? sender, RoutedEventArgs e)
    {
        if (_authorizationUri is not { } uri || _authorization is not { } authorization) return;
        var message = "auth_link_copy_failed";
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(uri.AbsoluteUri);
                message = "auth_link_copied";
            }
        }
        catch (Exception) { /* The clipboard exception may include the authorization URL. */ }
        if (ReferenceEquals(_authorization, authorization)) AuthorizationLinkStatus.Text = Text(message);
    }

    private void SetAuthorizationLink(Uri? uri)
    {
        _authorizationUri = uri;
        AuthorizationLink.Text = uri?.AbsoluteUri;
        AuthorizationLinkActions.IsVisible = uri is not null;
        AuthorizationLinkStatus.Text = "";
    }

    private void ShowAuthorization()
    {
        AuthorizationStatus.Text = Text("auth_starting");
        AuthorizationCode.IsVisible = false;
        AuthorizationPanel.IsVisible = true;
        AuthorizationScroll.ScrollToHome();
        AuthorizationCancel.Focus();
    }

    private void ReturnToForm(string? message, bool restoreFocus)
    {
        AuthorizationPanel.IsVisible = false;
        Status.Text = message;
        if (restoreFocus && !_lifetime.IsCancellationRequested) AuthorizeButton.Focus();
    }

    private void Authorization_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
        e.Handled = true;
        AuthorizationCancel_Click(sender, e);
    }

    private void AuthorizationCancel_Click(object? sender, RoutedEventArgs e)
    {
        CancelAuthorization();
        ReturnToForm(Text("auth_cancelled"), true);
    }

    private void CancelAuthorization()
    {
        _authorization?.Cancel();
        _authorization = null;
        _busy = false;
        SetAuthorizationLink(null);
        AuthorizationCode.Text = "";
        AuthorizationPanel.IsVisible = false;
        UpdateButtons();
    }

    private static async Task CancelSessionQuietlyAsync(ExplorerClient client, Guid id)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await client.CancelCloudAuthorizationAsync(id, timeout.Token); }
        catch (Exception) { /* Server expiry bounds a session when cancellation cannot reach it. */ }
    }
}
