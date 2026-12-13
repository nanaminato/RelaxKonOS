using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer.Views;

public partial class CloudConnectionView : UserControl
{
    private readonly CancellationTokenSource _lifetime = new();
    private ExplorerClient? _client;
    private Guid? _editing;
    private bool _busy;
    private int _previousProtocol = -1;
    private readonly Dictionary<int, (string? Endpoint, string? User, string? Secret)> _drafts = new();

    internal event Action? CloseRequested;
    internal event Action<Guid>? Saved;

    public CloudConnectionView() => InitializeComponent();

    internal void Initialize(ExplorerClient client, CloudConnectionDto? source, bool rejected)
    {
        _client = client;
        _editing = source?.Id;
        ConnectionName.Text = source?.Name;
        Protocol.SelectedIndex = CloudProtocolText.FormIndex(source?.Protocol);
        EnableWrites.IsChecked = source?.CanWrite == true;
        Protocol.IsEnabled = source is null;
        UpdateConnectionFields();
        CredentialWarning.IsVisible = rejected;
    }

    internal void ShowCredentialWarning() => CredentialWarning.IsVisible = true;

    internal void Stop()
    {
        CancelAuthorization();
        _lifetime.Cancel();
        _lifetime.Dispose();
        _drafts.Clear();
        Secret.Text = SessionToken.Text = RefreshToken.Text = ProviderClientSecret.Text = null;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void UpdateButtons()
    {
        FormFields.IsEnabled = SaveButton.IsEnabled = !_busy;
    }

    private async Task RunAsync(Func<CancellationToken, Task> operation)
    {
        if (_busy || _client is null) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        request.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = request.Token;
        var lifetime = _lifetime.Token;
        _busy = true;
        UpdateButtons();
        Status.Text = Text("working");
        try
        {
            await operation(ct);
            if (lifetime.IsCancellationRequested) return;
            if (Status.Text == Text("working")) Status.Text = "";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (OperationCanceledException) { Status.Text = Text("timeout"); }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
            or UnauthorizedAccessException or System.Text.Json.JsonException or RelaxKonOsAuthException)
        {
            if (!lifetime.IsCancellationRequested) Status.Text = Text("error");
        }
        finally
        {
            _busy = false;
            if (!lifetime.IsCancellationRequested) UpdateButtons();
        }
    }

    private void Protocol_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Secret is null) return;
        UpdateConnectionFields();
    }

    private void UpdateConnectionFields()
    {
        if (S3Fields is null || PrivateDav is null || OAuthHelp is null || ManualAuthorization is null
            || AuthorizeButton is null || SaveButton is null || ProviderConfiguration is null) return;
        var index = Protocol.SelectedIndex;
        if (index != _previousProtocol && Secret is not null)
        {
            if (_previousProtocol >= 0)
            {
                _drafts[_previousProtocol] = (Endpoint.Text, UserName.Text, Secret.Text);
                _drafts.Remove(index, out var draft);
                Endpoint.Text = draft.Endpoint;
                UserName.Text = draft.User;
                Secret.Text = draft.Secret;
                Status.Text = "";
            }
            _previousProtocol = index;
        }
        var oauth = index >= 2;
        var manual = ManualAuthorization.IsChecked == true;
        S3Fields.IsVisible = index == 1;
        PrivateDav.IsVisible = index == 0;
        // An OAuth provider has no endpoint or bucket to fill in, so the whole group goes away
        // rather than leaving an empty frame above the credentials.
        ServerSection.IsVisible = !oauth;
        Endpoint.IsVisible = !oauth;
        ProtocolHint.Text = Text(index switch { 1 => "hint_s3", 2 => "hint_baidu", _ => "hint_webdav" });
        ProviderConfiguration.IsVisible = oauth;
        CredentialSection.IsVisible = !oauth || manual;
        SessionTokenField.IsVisible = index == 1;
        RefreshTokenField.IsVisible = oauth && manual;
        UserNameLabel.Text = Text(oauth ? "oauth_client_id" : "user");
        SecretLabel.Text = Text(oauth ? "oauth_client_secret" : "secret");
        UserName.PlaceholderText = Text(oauth ? "oauth_client_id" : "user");
        Secret.PlaceholderText = Text(oauth ? "oauth_client_secret" : "secret");
        ManualAuthorization.IsVisible = oauth;
        OAuthHelp.IsVisible = oauth && manual;
        AuthorizationSection.IsVisible = oauth;
        AuthorizeButton.IsVisible = oauth && !manual;
        AuthorizeButton.Content = Text(_editing is null ? "auth_connect_new" : "reauthorize");
        SaveButton.IsVisible = !oauth || manual;
        // Authorization owns the primary action in that mode; the footer states where the
        // connection will come from instead of leaving the space blank.
        FooterHint.IsVisible = oauth && !manual && _editing is null;
        FooterHint.Text = Text("auth_footer_hint");
        FormSubtitle.Text = Text(_editing is null ? "form_add_hint" : "form_edit_hint");
    }

    private void ReportField(TextBox field, string key)
    {
        Status.Text = Text(key);
        field.Focus();
        // The message can wrap and shrink the viewport after focus has already moved.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (field.IsFocused) field.BringIntoView();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private bool ValidateName()
    {
        if (string.IsNullOrWhiteSpace(ConnectionName.Text)) ReportField(ConnectionName, "auth_name_required");
        else if (ConnectionName.Text.Length > 100 || ConnectionName.Text.Any(char.IsControl))
            ReportField(ConnectionName, "invalid_name");
        else return true;
        return false;
    }

    private CloudConnectionRequest? BuildRequest()
    {
        var s3 = Protocol.SelectedIndex == 1;
        var oauth = Protocol.SelectedIndex == 2;
        if (Protocol.SelectedIndex < 0 || (oauth && ManualAuthorization.IsChecked != true) || !ValidateName()) return null;
        var endpoint = oauth ? "" : Endpoint.Text?.Trim() ?? "";
        if (!oauth && (endpoint.Length > 2048 || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 || uri.Query.Length != 0
            || uri.Fragment.Length != 0 || (s3 && uri.AbsolutePath != "/")))
        {
            ReportField(Endpoint, s3 ? "invalid_s3_endpoint" : "invalid_endpoint");
            return null;
        }
        if (s3)
        {
            if (Region.Text is not { Length: > 0 and <= 64 } region ||
                region.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-'))
            {
                ReportField(Region, "invalid_region");
                return null;
            }
            if (Bucket.Text is not { Length: >= 3 and <= 63 } bucket ||
                !System.Text.RegularExpressions.Regex.IsMatch(bucket, "^[a-z0-9][a-z0-9.-]*[a-z0-9]$"))
            {
                ReportField(Bucket, "invalid_bucket");
                return null;
            }
        }
        if (string.IsNullOrWhiteSpace(UserName.Text) || UserName.Text.Length > (oauth ? 512 : 256)
            || UserName.Text.Any(char.IsControl) || (oauth && UserName.Text.Any(char.IsWhiteSpace))
            || (!s3 && !oauth && UserName.Text.Contains(':')))
        {
            ReportField(UserName, oauth ? "invalid_client_id" : "invalid_user");
            return null;
        }
        if (Secret.Text is not { Length: > 0 and <= 2048 } secret || secret.Any(char.IsControl)
            || (oauth && secret.Any(char.IsWhiteSpace)))
        {
            ReportField(Secret, oauth ? "invalid_client_secret" : "invalid_secret");
            return null;
        }
        if (oauth && (RefreshToken.Text is not { Length: > 0 and <= 8192 } token ||
            token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))))
        {
            ReportField(RefreshToken, "invalid_refresh_token");
            return null;
        }
        var protocol = s3 ? CloudProtocolText.S3 : oauth ? CloudProtocolText.BaiduNetdisk : CloudProtocolText.WebDav;
        return new CloudConnectionRequest(ConnectionName.Text!.Trim(), protocol, endpoint,
            s3 ? Region.Text : null, s3 ? Bucket.Text : null, s3 ? Prefix.Text : null, UserName.Text, secret,
            oauth ? RefreshToken.Text : s3 ? SessionToken.Text : null,
            protocol == CloudProtocolText.WebDav && PrivateDav.IsChecked == true, EnableWrites.IsChecked == true);
    }

    private async void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || BuildRequest() is not { } request) return;
        await RunAsync(async ct =>
        {
            var saved = await _client!.SaveCloudConnectionAsync(_editing, request, ct);
            ct.ThrowIfCancellationRequested();
            Saved?.Invoke(saved.Id);
        });
    }

    private static string Text(string key) => LocalizedText.Get("explorer.cloud." + key);
}
