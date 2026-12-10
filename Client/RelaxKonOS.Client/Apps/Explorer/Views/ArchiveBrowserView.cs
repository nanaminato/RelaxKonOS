using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RelaxKonOS.UI.Imaging;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer.Views;

/// <summary>Read-only archive navigation. A member name is never passed to a host file opener.</summary>
public sealed class ArchiveBrowserView : UserControl, IDisposable
{
    private readonly IArchiveClient _client;
    private readonly string _archivePath;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _preview;
    private readonly ListBox _list = new();
    private readonly TextBlock _address = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly ContentControl _content = new();
    private IReadOnlyList<ArchiveEntryDto> _entries = [];
    private string _prefix = "";
    private IDisposable? _image;
    private ArchiveCredentials? _credentials;
    private bool _disposed;
    public Func<bool, CancellationToken, Task<string?>>? RequestPasswordAsync { get; set; }
    private sealed record Row(string Path, string Name, bool Directory, long Size)
    { public override string ToString() => Directory ? "📁 " + Name : Name + "  (" + Size.ToString("N0") + " B)"; }

    public ArchiveBrowserView(IArchiveClient client, string archivePath)
    {
        this._client = client; this._archivePath = archivePath;
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(12), RowSpacing = 8 };
        var header = new DockPanel { LastChildFill = true };
        var up = new Button { Content = "↑", Margin = new Thickness(0, 0, 10, 0) };
        up.Click += (_, _) => { var parent = _prefix.TrimEnd('/'); var slash = parent.LastIndexOf('/'); Navigate(slash < 0 ? "" : parent[..(slash + 1)]); };
        header.Children.Add(up); header.Children.Add(_address); root.Children.Add(header);
        var panes = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 12 };
        panes.Children.Add(_list); Grid.SetColumn(_content, 1); panes.Children.Add(_content);
        Grid.SetRow(panes, 1); root.Children.Add(panes); Content = root;
        _list.DoubleTapped += (_, _) => { if (_list.SelectedItem is Row { Directory: true } row) Navigate(row.Path + "/"); };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter && _list.SelectedItem is Row { Directory: true } row)
            { Navigate(row.Path + "/"); e.Handled = true; }
        };
        _list.SelectionChanged += async (_, _) =>
        {
            if (_list.SelectedItem is Row { Directory: false } row) await PreviewAsync(row);
            else { _preview?.Cancel(); ClearImage(); _content.Content = null; }
        };
    }

    public async Task LoadAsync()
    {
        _address.Text = _archivePath;
        _content.Content = Message("explorer.archive.loading");
        try
        {
            _entries = await WithPasswordAsync(secret => _client.ListArchiveAsync(_archivePath, secret, _lifetime.Token), _lifetime.Token);
            if (!_lifetime.IsCancellationRequested) Navigate("");
        }
        catch (OperationCanceledException) { if (!_lifetime.IsCancellationRequested) _content.Content = Message("explorer.archive.password_cancelled"); }
        catch (Exception ex) { if (!_lifetime.IsCancellationRequested) _content.Content = Error(ex); }
    }

    private void Navigate(string path)
    {
        _preview?.Cancel(); ClearImage(); _content.Content = Message("explorer.archive.preview_hint");
        _prefix = path; _address.Text = _archivePath + "/" + _prefix;
        var rows = new Dictionary<string, Row>(StringComparer.Ordinal);
        foreach (var entry in _entries.Where(e => e.Name.StartsWith(_prefix, StringComparison.Ordinal)))
        {
            var relative = entry.Name[_prefix.Length..]; if (relative.Length == 0) continue;
            var slash = relative.IndexOf('/');
            var name = slash < 0 ? relative : relative[..slash];
            var directory = slash >= 0 || entry.IsDirectory;
            rows[name] = new Row(_prefix + name, name, directory, directory ? 0 : entry.Size);
        }
        _list.ItemsSource = rows.Values.OrderByDescending(r => r.Directory).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private async Task PreviewAsync(Row row)
    {
        _preview?.Cancel(); _preview?.Dispose();
        _preview = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = _preview.Token;
        ClearImage();
        if (row.Size > ArchivePreviewLimits.MaximumBytes) { _content.Content = Message("explorer.archive.preview_too_large"); return; }
        var extension = Path.GetExtension(row.Name).ToLowerInvariant();
        var isImage = extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".ico";
        var isText = extension is ".txt" or ".md" or ".json" or ".xml" or ".yaml" or ".yml" or ".csv" or ".log" or ".cs" or ".js" or ".ts" or ".html" or ".css" or ".sh" or ".ini" or ".toml";
        if (!isImage && !isText) { _content.Content = Message("explorer.archive.preview_unsupported"); return; }
        _content.Content = Message("explorer.archive.loading");
        try
        {
            var bytes = await WithPasswordAsync(secret => _client.ReadArchiveEntryAsync(_archivePath, row.Path, secret, token), token);
            token.ThrowIfCancellationRequested();
            if (isImage)
            {
                var decoded = ImageDecoder.Load(row.Name, bytes);
                _image = decoded as IDisposable;
                _content.Content = new ScrollViewer { Content = new Image { Source = decoded, Stretch = Stretch.Uniform } };
            }
            else
            {
                // Plain text only: never execute HTML, scripts or archive content.
                using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
                var text = await reader.ReadToEndAsync(token);
                token.ThrowIfCancellationRequested();
                _content.Content = new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
            }
        }
        catch (OperationCanceledException) { if (!token.IsCancellationRequested) _content.Content = Message("explorer.archive.password_cancelled"); }
        catch (Exception ex) { if (!token.IsCancellationRequested) _content.Content = Error(ex); }
    }

    private static TextBlock Message(string key) => new() { Text = LocalizedText.Get(key), TextWrapping = TextWrapping.Wrap };
    private async Task<T> WithPasswordAsync<T>(Func<ArchiveCredentials?, Task<T>> action, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return await action(_credentials); }
            catch (RelaxKonOsAuthException ex) when (ex.Type.EndsWith("/archive-password-required", StringComparison.Ordinal)
                || ex.Type.EndsWith("/archive-password-invalid", StringComparison.Ordinal))
            {
                _credentials = null;
                var password = await (RequestPasswordAsync?.Invoke(ex.Type.EndsWith("-invalid", StringComparison.Ordinal), ct) ?? Task.FromResult<string?>(null));
                ct.ThrowIfCancellationRequested();
                if (password is null) throw new OperationCanceledException();
                var secret = new ArchiveCredentials(password); secret.Validate(); _credentials = secret;
            }
        }
    }
    private static TextBlock Error(Exception ex) => new() { Text = LocalizedText.Ref("explorer.archive.failed", ex.Message).ToString(), TextWrapping = TextWrapping.Wrap };
    private void ClearImage() { _content.Content = null; _image?.Dispose(); _image = null; }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        _credentials = null; RequestPasswordAsync = null; _lifetime.Cancel(); _preview?.Cancel(); _preview?.Dispose(); _lifetime.Dispose(); ClearImage();
    }
}
