using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.Client.Services.Privileged;

/// <summary>
/// The single client-side gateway for a short-lived host-administrator grant.  It owns the
/// password prompt and one safe retry after a server explicitly rejects a mutation for a
/// missing grant; application view models must not implement their own password retry loops.
/// </summary>
public interface IHostElevationBroker
{
    Task<T> ExecuteAsync<T>(HostElevationCapability capability, string target, Func<Task<T>> operation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Requests the grant itself when the operation that needs it is only a read (for example a
    /// host-scoped listing the Server restricts by grant). The Server still decides whether the
    /// current account is an administrator or needs the password prompt.
    /// </summary>
    Task<bool> RequestGrantAsync(HostElevationCapability capability, string target,
        CancellationToken cancellationToken = default);
}

public sealed class HostElevationBroker(HttpClient http, IAuthSession session, IWindowManager windows, UsageMemoryStore memory) : IHostElevationBroker
{
    public async Task<T> ExecuteAsync<T>(HostElevationCapability capability, string target, Func<Task<T>> operation,
        CancellationToken cancellationToken = default)
    {
        var connection = new ExternalServerConnection(memory.Capture(session));
        try { return await operation(); }
        catch (Exception exception) when (IsGrantRequired(exception))
        {
            if (!connection.IsCurrent || !await EnsureGrantAsync(connection, capability, target, cancellationToken)
                || !connection.IsCurrent) throw;
            return await operation();
        }
    }

    public async Task<bool> RequestGrantAsync(HostElevationCapability capability, string target,
        CancellationToken cancellationToken = default)
        => await EnsureGrantAsync(new ExternalServerConnection(memory.Capture(session)), capability, target, cancellationToken);

    private async Task<bool> EnsureGrantAsync(ExternalServerConnection connection, HostElevationCapability capability, string target, CancellationToken cancellationToken)
    {
        // The password dialog calls back on the UI thread, outside the original async context.
        var access = WorkspaceRequest.CaptureAccessCheck();
        try { return (await GrantAsync(connection, capability, target, null, null, access, cancellationToken)).Elevated && connection.IsCurrent; }
        catch (RelaxKonOsAuthException exception) when (HasProblem(exception, "elevation-password-required"))
        {
            if (!connection.IsCurrent) return false;
            return await RequestPasswordAsync((account, password) => GrantAsync(connection, capability, target, password, account, access, cancellationToken))
                && connection.IsCurrent;
        }
    }

    private async Task<HostElevationResult> GrantAsync(ExternalServerConnection connection, HostElevationCapability capability, string target, string? password,
        string? administratorUsername, Action? access,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        access?.Invoke();
        if (!connection.IsCurrent || session.EffectiveBaseUrl is not { } baseUrl)
            throw new RelaxKonOsAuthException(new ProblemDetails("https://relaxkonos.app/problems/elevation-session-unavailable", "Elevation", 401, null, null));
        var token = await session.GetAccessTokenAsync(TimeSpan.FromMinutes(1), ct: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        access?.Invoke();
        if (!connection.IsCurrent || session.EffectiveBaseUrl != baseUrl || string.IsNullOrWhiteSpace(token))
            throw new RelaxKonOsAuthException(new ProblemDetails("https://relaxkonos.app/problems/elevation-session-unavailable", "Elevation", 401, null, null));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(baseUrl), PrivilegedApiRoutes.Elevation.TrimStart('/')))
        {
            Content = JsonContent.Create(new HostElevationRequest(capability, target, password, administratorUsername), options: RelaxKonOsJsonOptions.Default),
            Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) },
        };
        request.Options.Set(Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture, true);
        AuthenticatedHttpHandler.PreventReplay(request);
        AuthenticatedHttpHandler.BindLogin(request, session, () =>
        {
            access?.Invoke();
            return connection.IsCurrent && session.EffectiveBaseUrl == baseUrl;
        });
        using var response = await http.SendAsync(request, cancellationToken);
        access?.Invoke();
        if (!response.IsSuccessStatusCode)
        {
            ProblemDetails? problem = null;
            try { problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(RelaxKonOsJsonOptions.Default, cancellationToken); }
            catch (System.Text.Json.JsonException) { }
            throw new RelaxKonOsAuthException(problem ?? new ProblemDetails("https://relaxkonos.app/problems/elevation-request-failed", "Elevation", (int)response.StatusCode, null, null));
        }
        var grant = await response.Content.ReadFromJsonAsync<HostElevationResult>(RelaxKonOsJsonOptions.Default, cancellationToken)
            ?? throw new RelaxKonOsAuthException(new ProblemDetails("https://relaxkonos.app/problems/elevation-empty-response", "Elevation", 502, null, null));
        access?.Invoke();
        if (!connection.IsCurrent || session.EffectiveBaseUrl != baseUrl)
            throw new InvalidOperationException("The elevation session changed.");
        return grant;
    }

    private async Task<bool> RequestPasswordAsync(Func<string, string, Task<HostElevationResult>> authorize)
    {
        var usageMemory = memory.Capture(session);
        return await windows.ShowSystemDialogAsync<bool>(LocalizedText.Get("installation.elevation_title"), dialog =>
        {
            var account = new TextBox
            {
                Text = usageMemory.Administrator ?? string.Empty,
                PlaceholderText = LocalizedText.Get("explorer.operations.elevation_account"),
            };
            var password = new TextBox { PasswordChar = '•', PlaceholderText = LocalizedText.Get("settings.host_time.password") };
            password.AttachedToVisualTree += (_, _) => { if (!string.IsNullOrEmpty(usageMemory.Administrator)) password.Focus(); };
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            RelaxKonOS.UI.Themes.ThemeResources.Bind(error, TextBlock.ForegroundProperty, "DangerBrush");
            var cancel = new Button { Content = LocalizedText.Get("common.cancel") };
            var confirm = new Button { Content = LocalizedText.Get("common.ok"), Classes = { "primary" } };
            cancel.Click += (_, _) => { password.Text = string.Empty; dialog.Cancel(); };
            confirm.Click += async (_, _) =>
            {
                if (!usageMemory.IsCurrent) { password.Text = string.Empty; dialog.Cancel(); return; }
                var secret = password.Text ?? string.Empty;
                password.Text = string.Empty;
                if (string.IsNullOrWhiteSpace(secret)) { error.Text = LocalizedText.Get("settings.host_time.password_required"); password.Focus(); return; }
                confirm.IsEnabled = cancel.IsEnabled = false;
                try
                {
                    var username = account.Text?.Trim() ?? string.Empty;
                    if ((await authorize(username, secret)).Elevated && usageMemory.IsCurrent) { usageMemory.RememberAdministrator(username); dialog.Close(true); return; }
                    error.Text = LocalizedText.Get("settings.host_time.password_invalid");
                }
                catch (RelaxKonOsAuthException exception) when (HasProblem(exception, "elevation-password-invalid"))
                {
                    error.Text = LocalizedText.Get("settings.host_time.password_invalid");
                }
                catch (RelaxKonOsAuthException exception) when (HasProblem(exception, "elevation-account-not-administrator"))
                {
                    error.Text = LocalizedText.Get("settings.host_time.administrator_required");
                }
                catch { error.Text = LocalizedText.Get("settings.host_time.password_check_failed"); }
                finally { confirm.IsEnabled = cancel.IsEnabled = true; password.Focus(); }
            };
            return new StackPanel
            {
                Margin = new Thickness(20), Spacing = 10,
                Children =
                {
                    new TextBlock { Text = LocalizedText.Get("installation.elevation_message"), TextWrapping = TextWrapping.Wrap },
                    account, password, error,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, confirm } },
                },
            };
        }, new RelaxKonOS.Core.Primitives.Size(460, 260));
    }

    internal static bool IsGrantRequired(Exception exception) => exception switch
    {
        RelaxKonOsAuthException error => error.Status == (int)HttpStatusCode.Forbidden && HasProblem(error, "elevation-required"),
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } error => error.Message is "webserver.elevation_required" or "elevation-required",
        _ => false,
    };
    private static bool HasProblem(RelaxKonOsAuthException exception, string suffix) => exception.Type.EndsWith('/' + suffix, StringComparison.Ordinal);
}
