using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.UI.TextEditing;

namespace RelaxKonOS.App.Notepad;

public sealed partial class NotepadViewModel : ObservableObject, IDisposable
{
    private readonly ISystemLanguage _language;
    private readonly Func<string, CancellationToken, Task<ServerFileContentResult>>? _read;
    private readonly IEditorFileWriter? _write;
    private readonly StringComparer _paths;
    private string? _version;
    private bool _disposed;
    private readonly CancellationToken _closed;
    private bool _applyingDocument;
    private string? _savedText = string.Empty;
    internal event Action? DocumentApplied;
    private int _documentRevision;
    private string? _statusKey;
    private object?[] _statusArguments = [];

    public NotepadViewModel(NotepadText labels, Func<string, CancellationToken, Task<ServerFileContentResult>>? read,
        IEditorFileWriter? write, string defaultEncoding = "UTF-8", CancellationToken closed = default,
        bool caseSensitive = true)
    {
        _language = labels.Language;
        _read = read;
        _write = write;
        _paths = caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        _closed = closed;
        DefaultEncodingName = TextFileEncodings.IsSupported(defaultEncoding) ? defaultEncoding : "UTF-8";
        EncodingName = DefaultEncodingName;
        Labels = labels;
        _language.LanguageChanged += OnLanguageChanged;
    }

    [ObservableProperty] private string _text = string.Empty;
    [ObservableProperty] private string? _currentPath;
    [ObservableProperty] private string _encodingName = "UTF-8";
    [ObservableProperty] private string _defaultEncodingName = "UTF-8";
    [ObservableProperty] private double _fontSize = 14;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditDocument))]
    private bool _isSaving;

    public NotepadText Labels { get; private set; }
    public string Title => Labels["notepad.title"];
    public bool CanEditDocument => !IsSaving;
    public string StatusText => _statusKey is { } key ? string.Format(Labels[key], _statusArguments) : string.Empty;
    public string LineCountText => string.Format(Labels["common.line_count_format"], CountLines(Text));
    public string CharacterCountText => string.Format(Labels["common.character_count_format"], Text.Length);
    public string DocumentName => CurrentPath is null ? Labels["notepad.document.untitled"] : FileName(CurrentPath);
    public IReadOnlyList<string> AvailableEncodings => TextFileEncodings.Available;
    public IReadOnlyList<double> FontSizes { get; } = [12, 13, 14, 16, 18, 20];
    public bool HasOpenFile => CurrentPath is not null;

    public Func<Task<string?>>? RequestFileAsync { get; set; }
    public Func<string, Task<string?>>? RequestSavePathAsync { get; set; }
    public Func<Task<DocumentCloseChoice>>? RequestDocumentChoiceAsync { get; set; }
    public Func<Task>? RequestSettingsAsync { get; set; }
    public Func<Task<EncodingChoice?>>? RequestEncodingAsync { get; set; }
    public Action? CloseSettingsAction { get; set; }
    public Func<string, Task>? SaveDefaultEncodingAsync { get; set; }

    internal static int CountLines(string text, List<int>? starts = null)
    {
        var count = 1;
        starts?.Add(0);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            if (text[i] is not ('\r' or '\n')) continue;
            starts?.Add(i + 1);
            count++;
        }
        return count;
    }

    partial void OnTextChanged(string value)
    {
        OnPropertyChanged(nameof(LineCountText));
        OnPropertyChanged(nameof(CharacterCountText));
        if (_applyingDocument) return;
        _documentRevision++;
        IsDirty = !string.Equals(value, _savedText, StringComparison.Ordinal);
    }

    partial void OnCurrentPathChanged(string? value)
    {
        OnPropertyChanged(nameof(DocumentName));
        OnPropertyChanged(nameof(HasOpenFile));
    }

    partial void OnDefaultEncodingNameChanged(string value)
    {
        if (TextFileEncodings.IsSupported(value))
            _ = SaveDefaultEncodingAsync?.Invoke(value);
    }

    [RelayCommand]
    private async Task NewDocumentAsync()
    {
        if (!await CanReplaceAsync()) return;
        _documentRevision++;
        ApplyDocument(null, string.Empty, DefaultEncodingName, null);
        SetStatus(null);
    }

    [RelayCommand]
    private async Task OpenDocumentAsync()
    {
        if (IsSaving || RequestFileAsync is null) return;
        var revision = _documentRevision;
        try
        {
            if (await RequestFileAsync() is { } path && revision == _documentRevision)
                await OpenPathAsync(path);
        }
        catch (UnauthorizedAccessException) { SetStatus("notepad.permission_denied"); }
        catch (Exception error) { SetStatus("notepad.status.open_failed", error.Message); }
    }

    [RelayCommand]
    private Task SaveAsync() => SaveDocumentAsync(saveAs: false);

    [RelayCommand]
    private Task SaveAsAsync() => SaveDocumentAsync(saveAs: true);

    private async Task<bool> SaveDocumentAsync(bool saveAs)
    {
        if (IsSaving) return false;
        if (_write is null) { SetStatus("notepad.status.connect_before_save"); return false; }
        var revision = _documentRevision;
        var path = CurrentPath;
        try
        {
            if (saveAs || path is null)
                path = RequestSavePathAsync is null ? null : await RequestSavePathAsync(path is null ? "untitled.txt" : FileName(path));
            if (path is not null && revision == _documentRevision)
                return await SaveToPathAsync(path, EncodingName);
        }
        catch (UnauthorizedAccessException) { SetStatus("notepad.permission_denied"); }
        catch (Exception error) { SetStatus("notepad.status.save_failed", error.Message); }
        return false;
    }

    [RelayCommand]
    private async Task ChooseEncodingAsync()
    {
        if (IsSaving || CurrentPath is not { } path || RequestEncodingAsync is null) return;
        var revision = _documentRevision;
        var choice = await RequestEncodingAsync();
        if (choice is null || !TextFileEncodings.IsSupported(choice.Encoding) || revision != _documentRevision || IsSaving) return;
        var encoding = choice.Encoding;
        if (choice.Action == EncodingDialogAction.Reopen)
            await OpenPathAsync(path, encoding);
        else if (choice.Action == EncodingDialogAction.Save)
            await SaveToPathAsync(path, encoding);
    }

    [RelayCommand]
    private async Task OpenSettingsAsync()
    {
        if (RequestSettingsAsync is not null) await RequestSettingsAsync();
    }

    [RelayCommand]
    private void CloseSettings() => CloseSettingsAction?.Invoke();

    public async Task OpenPathAsync(string path, string? requestedEncoding = null)
    {
        if (_read is null) { SetStatus("notepad.status.connect_before_open"); return; }
        if (!await CanReplaceAsync()) return;
        var revision = ++_documentRevision;
        try
        {
            var result = await _read(path, _closed);
            var bytes = ValidateRead(result);
            if (revision != _documentRevision || _closed.IsCancellationRequested || IsSaving) return;
            if (bytes is null) { SetStatus("notepad.status.file_missing"); return; }
            var encoding = requestedEncoding ?? EditorFileContent.DetectEncoding(bytes, DefaultEncodingName);
            ApplyDocument(path, TextFileEncodings.Decode(bytes, encoding), encoding, result.Version);
            SetStatus(null);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
        catch (System.Text.DecoderFallbackException)
        {
            if (revision == _documentRevision && !_closed.IsCancellationRequested) SetStatus("notepad.status.invalid_encoding");
        }
        catch (UnauthorizedAccessException) when (revision == _documentRevision) { SetStatus("notepad.permission_denied"); }
        catch (Exception error)
        {
            if (revision == _documentRevision) SetStatus("notepad.status.open_failed", error.Message);
        }
    }

    private async Task<bool> SaveToPathAsync(string path, string encoding)
    {
        if (_write is null) { SetStatus("notepad.status.connect_before_save"); return false; }
        if (IsSaving || _closed.IsCancellationRequested) return false;
        if (_disposed || _read is null) return false;
        _documentRevision++;
        var original = CurrentPath;
        var same = original is not null && _paths.Equals(original, path);
        var submitted = Text;
        var version = _version;
        bool Current() => !_disposed && !_closed.IsCancellationRequested && CurrentPath == original && _version == version;
        IsSaving = true;
        try
        {
            if (same && version is null) { SetStatus("notepad.status.changed"); return false; }
            var content = TextFileEncodings.Encode(submitted, encoding);
            var attempt = new EditorSaveAttempt(path, content, same ? version : null);
            var result = await attempt.SubmitAsync(_write, async (target, token) =>
                ValidateRead(await _read(target, token)), Current, _closed);
            if (!Current()) return false;
            switch (result.Outcome)
            {
                case EditorSaveOutcome.Saved:
                case EditorSaveOutcome.VerifiedContent:
                    _version = result.Version;
                    CurrentPath = path;
                    EncodingName = encoding;
                    _savedText = submitted;
                    IsDirty = Text != submitted;
                    SetStatus(result.Outcome == EditorSaveOutcome.Saved ? "notepad.status.saved" : "notepad.status.save_verified",
                        FileName(path), encoding);
                    return !IsDirty;
                case EditorSaveOutcome.Conflict:
                    SetStatus(same ? "notepad.status.changed" : "notepad.status.exists");
                    break;
                case EditorSaveOutcome.Rejected:
                    if (result.Error is UnauthorizedAccessException) SetStatus("notepad.permission_denied");
                    else SetStatus("notepad.status.save_failed", result.Error!.Message);
                    break;
                case EditorSaveOutcome.Unconfirmed:
                    if (same) { _savedText = null; IsDirty = true; }
                    SetStatus("notepad.status.save_unconfirmed", path);
                    break;
            }
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
        catch (System.Text.EncoderFallbackException) { SetStatus("notepad.status.unrepresentable", encoding); }
        catch (UnauthorizedAccessException) { SetStatus("notepad.permission_denied"); }
        catch (Exception error) { SetStatus("notepad.status.save_failed", error.Message); }
        finally { IsSaving = false; }
        return false;
    }

    public async Task<bool> CanReplaceAsync()
    {
        if (IsSaving || _closed.IsCancellationRequested) return false;
        if (!IsDirty) return true;
        var revision = _documentRevision;
        if (RequestDocumentChoiceAsync is null) return false;
        var choice = await RequestDocumentChoiceAsync();
        if (revision != _documentRevision || IsSaving || _closed.IsCancellationRequested) return false;
        if (choice == DocumentCloseChoice.Discard) return true;
        if (choice != DocumentCloseChoice.Save) return false;
        return await SaveDocumentAsync(saveAs: false) && !IsDirty && !_closed.IsCancellationRequested;
    }

    private byte[]? ValidateRead(ServerFileContentResult result)
    {
        if (result.Status != AppCapabilityResult.Succeeded ||
            result.Content is { } bytes && result.Version != RelaxKonOS.Protocol.Git.GitTextFileWrite.Version(bytes))
            throw new InvalidOperationException(Labels["notepad.status.changed"]);
        return result.Content;
    }

    private void ApplyDocument(string? path, string text, string encoding, string? version)
    {
        _applyingDocument = true;
        try
        {
            _version = version;
            _savedText = text;
            Text = text;
            CurrentPath = path;
            EncodingName = encoding;
            IsDirty = false;
        }
        finally { _applyingDocument = false; }
        DocumentApplied?.Invoke();
    }

    private static string FileName(string path) => Path.GetFileName(path.Replace('\\', '/'));

    private void SetStatus(string? key, params object?[] arguments)
    {
        _statusKey = key;
        _statusArguments = arguments;
        OnPropertyChanged(nameof(StatusText));
    }

    private void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
    {
        if (Dispatcher.UIThread.CheckAccess()) RefreshText();
        else Dispatcher.UIThread.Post(RefreshText);
    }

    private void RefreshText()
    {
        Labels = new NotepadText(_language);
        OnPropertyChanged(nameof(Labels));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(DocumentName));
        OnPropertyChanged(nameof(LineCountText));
        OnPropertyChanged(nameof(CharacterCountText));
    }

    public void Dispose()
    {
        _disposed = true;
        _documentRevision++;
        _language.LanguageChanged -= OnLanguageChanged;
    }
}
