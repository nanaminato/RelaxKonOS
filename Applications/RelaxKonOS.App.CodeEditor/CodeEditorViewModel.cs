using RelaxKonOS.UI.TextEditing;
using System.Collections.ObjectModel;
using System.Globalization;
using RelaxKonOS.AppSDK;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.UI.Imaging;
using Avalonia.Media;
using RelaxKonOS.UI.TextEditing.Diff;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.App.CodeEditor;

/// <summary>Owns the window-local multi-root workspace and the currently open editor documents.</summary>
public sealed partial class CodeEditorViewModel : ObservableObject, IDisposable
{
    private readonly IEditorWorkspaceFiles? _files;
    private readonly Func<string, string> _localize;
    private readonly StringComparer _pathComparer;
    private bool _isLoadingDocument;
    private int _untitledSequence;

    // Bumped for every read that will replace or add a document. A late read whose revision no
    // longer matches must not activate its file over whatever the user opened meanwhile.
    private int _openRevision;
    private bool _disposed;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly IEditorFileWriter? _conditionalWriter;
    private readonly IEditorFileWriter? _exclusiveCreator;
    public Func<string, Task<bool>>? ConfirmSftpOverwriteAsync { get; set; }

    public CodeEditorViewModel(Func<string, string> text, IEditorWorkspaceFiles? files, bool pathCaseSensitive = true, string defaultEncodingName = "UTF-8",
        IEditorFileWriter? conditionalWriter = null, IEditorFileWriter? createOnlyWriter = null)
    {
        _files = files;
        _localize = text;
        Labels = new CodeEditorLabels(text);
        _conditionalWriter = conditionalWriter;
        _exclusiveCreator = createOnlyWriter ?? conditionalWriter;

        _pathComparer = pathCaseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        DefaultEncodingName = TextFileEncodings.IsSupported(defaultEncodingName) ? defaultEncodingName : "UTF-8";
        EncodingName = DefaultEncodingName;
    }

    public CodeEditorLabels Labels { get; private set; }

    public ObservableCollection<CodeEditorFolderNode> WorkspaceRoots { get; } = [];
    public ObservableCollection<CodeEditorDocument> OpenDocuments { get; } = [];
    public IReadOnlyList<string> AvailableEncodings => TextFileEncodings.Available;
    public IReadOnlyList<double> FontSizes { get; } = [12, 13, 14, 16, 18, 20];

    [ObservableProperty] private string _text = string.Empty;
    [ObservableProperty] private string? _currentPath;
    [ObservableProperty] private string _encodingName = "UTF-8";
    [ObservableProperty] private string _defaultEncodingName = "UTF-8";
    [ObservableProperty] private double _fontSize = 14;
    [ObservableProperty] private bool _wordWrap;
    [ObservableProperty] private bool _isDirty;
    private string? _statusKey;
    private object?[] _statusArguments = [];
    public string StatusText => _statusKey is { } key ? Format(key, _statusArguments) : string.Empty;

    public void SetStatus(string? key, params object?[] arguments)
    {
        _statusKey = key;
        _statusArguments = arguments;
        OnPropertyChanged(nameof(StatusText));
    }

    private string Format(string key, params object?[] arguments) =>
        arguments.Length == 0 ? _localize(key) : string.Format(CultureInfo.CurrentCulture, _localize(key), arguments);
    [ObservableProperty] private CodeEditorDocument? _activeDocument;
    [ObservableProperty] private CodeEditorFolderNode? _selectedFolderNode;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowFolderPanel))]
    private bool _isSidebarVisible = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowFolderPanel))]
    private bool _isCompactLayout;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowFolderPanel))]
    private bool _isCompactFolderOpen;
    public bool ShowFolderPanel => IsCompactLayout ? IsCompactFolderOpen : IsSidebarVisible;

    partial void OnIsCompactLayoutChanged(bool value) => IsCompactFolderOpen = false;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditDocument))]
    private bool _isSaving;
    [ObservableProperty] private bool _showImageSource;
    [ObservableProperty] private bool _imageAtActualSize;
    [ObservableProperty] private string _caretPosition = "1:1";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProjectEmptyState))]
    private bool _isProjectWorkspace;
    public bool ShowProjectEmptyState => IsProjectWorkspace && ActiveDocument is null;
    public bool HasDocuments => OpenDocuments.Count > 0;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditDocument))]
    private bool _isOperationLocked;

    /// <summary>False while a write is in flight; the editor and its command surface bind to this.</summary>
    public bool CanEditDocument => !IsSaving && !IsOperationLocked && !IsTreeBusy;
    public bool IsReadOnly => !CanEditDocument || ActiveDocument?.IsReadOnly == true;
    public bool HasImageSourceText => ActiveDocument?.ContentKind == CodeEditorContentKind.Image
        && string.Equals(Path.GetExtension(CurrentPath), ".svg", StringComparison.OrdinalIgnoreCase);
    public bool IsTextDocument => ActiveDocument?.ContentKind == CodeEditorContentKind.Text || (HasImageSourceText && ShowImageSource);
    public bool IsImageDocument => ActiveDocument?.ContentKind == CodeEditorContentKind.Image && !ShowImageSource;
    public bool IsBinaryDocument => ActiveDocument?.ContentKind == CodeEditorContentKind.Binary;
    private int EditorByteLimit => IsProjectWorkspace ? GitTextFileWrite.MaximumBytes : ConditionalFileWrite.MaximumBytes;
    public bool CanSaveDocument => CanEditDocument && ActiveDocument?.IsReadOnly != true && (ActiveDocument is null || IsTextDocument);
    public bool IsComparisonDocument => ActiveDocument?.ContentKind == CodeEditorContentKind.Comparison;
    public DiffDocument? Comparison => ActiveDocument?.Comparison;
    public string ComparisonNotice => ActiveDocument?.ComparisonNoticeKey is { } key ? _localize(key) : string.Empty;
    public bool HasComparisonNotice => !string.IsNullOrEmpty(ActiveDocument?.ComparisonNoticeKey);
    public bool HasExternalChanges => ActiveDocument?.HasExternalChanges == true;
    public bool IsTextReadOnly => IsTextDocument && ActiveDocument?.IsReadOnly == true;
    public string NewlineText => TextFileCodec.Newline(Text).ToUpperInvariant() switch { "NONE" => "—", var format => format };
    public event EventHandler<string>? FileSaved;
    public bool OpenFilesOnSelection { get; set; } = true;
    public IImage? PreviewImage => ActiveDocument?.ImageSource;
    public double PreviewWidth => ImageAtActualSize ? PreviewImage?.Size.Width ?? double.NaN : double.NaN;
    public double PreviewHeight => ImageAtActualSize ? PreviewImage?.Size.Height ?? double.NaN : double.NaN;
    public string FileSizeText => Format("code_editor.preview.bytes", ActiveDocument?.ByteLength ?? 0);
    public string ImageDimensionsText => PreviewImage is { } image
        ? Format("code_editor.preview.dimensions", (int)Math.Ceiling(image.Size.Width), (int)Math.Ceiling(image.Size.Height)) : string.Empty;

    /// <summary>
    /// True while any open tab holds unsaved edits. The window close guard uses this rather than
    /// the active tab alone, so closing the window cannot silently drop a background document.
    /// </summary>
    public bool HasUnsavedDocuments => OpenDocuments.Any(document => document.IsDirty);

    public int CharCount => Text.Length;
    public int LineCount => string.IsNullOrEmpty(Text) ? 1 : Enumerable.Count<char>(Text, character => character == '\n') + 1;
    public string LineCountText => Format("common.line_count_format", LineCount);
    public string CharacterCountText => Format("common.character_count_format", CharCount);
    public string DocumentName => ActiveDocument?.DisplayName ?? _localize("code_editor.document.untitled");
    public bool HasOpenFile => !string.IsNullOrWhiteSpace(CurrentPath);

    public Func<Task<string?>>? RequestFileAsync { get; set; }
    public Func<Task<string?>>? RequestFolderAsync { get; set; }
    public Func<string, Task<string?>>? RequestSavePathAsync { get; set; }
    public Func<CodeEditorDocument, Task<bool>>? RequestDiscardChangesAsync { get; set; }
    public Func<CodeEditorDocument, Task<bool>>? RequestCloseDocumentAsync { get; set; }
    public Func<Task>? RequestSettingsAsync { get; set; }
    public Func<Task<EncodingChoice?>>? RequestEncodingAsync { get; set; }
    public Action? CloseSettingsAction { get; set; }
    public Func<string, Task>? SaveDefaultEncodingAsync { get; set; }

    partial void OnTextChanged(string value)
    {
        OnPropertyChanged(nameof(CharCount));
        OnPropertyChanged(nameof(LineCount));
        OnPropertyChanged(nameof(LineCountText));
        OnPropertyChanged(nameof(CharacterCountText));
        OnPropertyChanged(nameof(NewlineText));
        if (ActiveDocument is null || !IsTextDocument || ActiveDocument.IsReadOnly) return;
        ActiveDocument.Text = value;
        if (!_isLoadingDocument)
        {
            ActiveDocument.IsDirty = !string.Equals(value, ActiveDocument.SavedText, StringComparison.Ordinal);
            IsDirty = ActiveDocument.IsDirty;
        }
    }

    partial void OnCurrentPathChanged(string? value)
    {
        OnPropertyChanged(nameof(DocumentName));
        OnPropertyChanged(nameof(HasOpenFile));
    }
    partial void OnEncodingNameChanged(string value)
    {
        if (ActiveDocument is not null && !_isLoadingDocument) ActiveDocument.EncodingName = value;
    }

    partial void OnDefaultEncodingNameChanged(string value)
    {
        if (TextFileEncodings.IsSupported(value))
            _ = SaveDefaultEncodingAsync?.Invoke(value);
    }

    partial void OnActiveDocumentChanged(CodeEditorDocument? value)
    {
        IsCompactFolderOpen = false;
        OnPropertyChanged(nameof(ShowProjectEmptyState));
        _isLoadingDocument = true;
        ShowImageSource = value?.ShowSource ?? false;
        Text = value?.Text ?? string.Empty;
        CurrentPath = value?.Path;
        EncodingName = value?.EncodingName ?? "UTF-8";
        IsDirty = value?.IsDirty ?? false;
        _isLoadingDocument = false;
        OnPropertyChanged(nameof(DocumentName));
        ImageAtActualSize = false;
        NotifyContentChanged();
    }

    partial void OnIsSavingChanged(bool value) => NotifySaveCommands();
    partial void OnIsOperationLockedChanged(bool value) => NotifySaveCommands();
    partial void OnShowImageSourceChanged(bool value)
    {
        if (!_isLoadingDocument && ActiveDocument is { } document) document.ShowSource = value;
        NotifyContentChanged();
    }
    partial void OnImageAtActualSizeChanged(bool value)
    {
        OnPropertyChanged(nameof(PreviewWidth));
        OnPropertyChanged(nameof(PreviewHeight));
    }

    private void NotifySaveCommands()
    {
        OnPropertyChanged(nameof(CanSaveDocument));
        OnPropertyChanged(nameof(IsReadOnly));
        SaveCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
        ChooseEncodingCommand.NotifyCanExecuteChanged();
    }

    private void NotifyContentChanged()
    {
        foreach (var name in new[] { nameof(IsTextDocument), nameof(IsImageDocument), nameof(IsBinaryDocument),
            nameof(HasImageSourceText), nameof(PreviewImage), nameof(PreviewWidth), nameof(PreviewHeight),
            nameof(FileSizeText), nameof(ImageDimensionsText), nameof(IsComparisonDocument), nameof(Comparison),
            nameof(ComparisonNotice), nameof(HasComparisonNotice), nameof(HasExternalChanges), nameof(IsReadOnly), nameof(IsTextReadOnly) }) OnPropertyChanged(name);
        NotifySaveCommands();
        OnPropertyChanged(nameof(HasDocuments));
    }

    public void RefreshLocalization()
    {
        Labels = new CodeEditorLabels(_localize);
        OnPropertyChanged(nameof(Labels));
        NotifyContentChanged();
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(DocumentName));
        OnPropertyChanged(nameof(LineCountText));
        OnPropertyChanged(nameof(CharacterCountText));
    }

    [RelayCommand]
    private void ToggleImageSource()
    {
        if (!HasImageSourceText || ActiveDocument is not { } document) return;
        if (ShowImageSource)
        {
            try
            {
                var image = ImageDecoder.Load(document.Path!, TextFileEncodings.Encode(document.Text, document.EncodingName));
                (document.ImageSource as IDisposable)?.Dispose();
                document.ImageSource = image;
            }
            catch (Exception ex)
            {
                SetStatus("code_editor.status.open_failed", ex.Message);
                return;
            }
        }
        ShowImageSource = !ShowImageSource;
    }

    partial void OnSelectedFolderNodeChanged(CodeEditorFolderNode? value)
    {
        if (value is null || value.IsPlaceholder) return;
        if (value.IsDirectory)
        {
            value.IsExpanded = true;
            return;
        }
        if (OpenFilesOnSelection) _ = OpenPathAsync(value.Path);
    }

    [RelayCommand]
    private void ToggleSidebar()
    {
        if (IsCompactLayout) IsCompactFolderOpen = !IsCompactFolderOpen;
        else IsSidebarVisible = !IsSidebarVisible;
    }

    /// <summary>Publishes generated text without replacing existing buffers, including while its producing Git operation finishes.</summary>
    public void OpenGeneratedTextDocument(string title, string text)
    {
        if (_disposed) return;
        _openRevision++;
        var document = new CodeEditorDocument(null, text, DefaultEncodingName, title) { SavedText = null, IsDirty = true };
        OpenDocuments.Add(document);
        ActiveDocument = document;
    }

    [RelayCommand]
    private void NewDocument()
    {
        if (!CanEditDocument || _disposed) return;
        // A new tab supersedes any read still in flight.
        _openRevision++;
        var document = new CodeEditorDocument(null, string.Empty, DefaultEncodingName,
            Format("code_editor.document.untitled_number", ++_untitledSequence));
        OpenDocuments.Add(document);
        ActiveDocument = document;
        SetStatus("code_editor.status.new_document");
    }

    [RelayCommand]
    private async Task OpenDocumentAsync()
    {
        if (!CanEditDocument) return;
        var path = await (RequestFileAsync?.Invoke() ?? Task.FromResult<string?>(null));
        if (!string.IsNullOrWhiteSpace(path)) await OpenPathAsync(path);
    }

    [RelayCommand]
    private async Task AddFolderAsync()
    {
        var path = await (RequestFolderAsync?.Invoke() ?? Task.FromResult<string?>(null));
        if (!string.IsNullOrWhiteSpace(path)) await AddWorkspaceRootAsync(path);
    }

    [RelayCommand]
    private async Task RefreshFolderAsync(CodeEditorFolderNode? node)
    {
        node ??= SelectedFolderNode;
        if (node is not null && node.IsDirectory) await LoadFolderAsync(node, force: true);
    }

    [RelayCommand]
    private void RemoveFolder(CodeEditorFolderNode? node)
    {
        node ??= SelectedFolderNode;
        if (node is null) return;
        var root = WorkspaceRoots.FirstOrDefault(item => ReferenceEquals(item, node) || IsAncestor(item, node));
        if (root is null) return;
        WorkspaceRoots.Remove(root);
        if (ReferenceEquals(SelectedFolderNode, node) || ReferenceEquals(root, node)) SelectedFolderNode = null;
        SetStatus("code_editor.status.folder_removed", root.Name);
    }

    public async Task<bool> CanCloseWindowAsync()
    {
        if (_disposed || _closingDocuments || !CanEditDocument || IsTreeOperationPending) return false;
        _closingDocuments = true;
        try
        {
            // A discard applies only if the entire window closes. Cancellation keeps every buffer.
            var approved = new Dictionary<CodeEditorDocument, (int Revision, string? Path)>();
            foreach (var document in OpenDocuments.Where(item => item.IsDirty).ToArray())
            {
                if (_disposed || !CanEditDocument || !OpenDocuments.Contains(document)) return false;
                if (!document.IsDirty) continue;
                ActivateDocument(document);
                var snapshot = (document.Revision, document.Path);
                if (RequestCloseDocumentAsync is null || !await RequestCloseDocumentAsync(document)) return false;
                if (document.IsDirty) approved.Add(document, snapshot);
            }
            return !_disposed && CanEditDocument && !IsTreeOperationPending && OpenDocuments.All(document =>
                !document.IsDirty || approved.TryGetValue(document, out var saved) && saved == (document.Revision, document.Path));
        }
        finally { _closingDocuments = false; }
    }

    [RelayCommand]
    private async Task CloseDocumentAsync(CodeEditorDocument? document)
    {
        if (!CanEditDocument) return;
        document ??= ActiveDocument;
        if (_disposed || document is null || !OpenDocuments.Contains(document)) return;
        var revision = document.Revision;
        var generation = document.BaselineGeneration;
        var snapshot = (document.Path, document.EncodingName, document.Version);
        if (document.IsDirty && !(await ((RequestCloseDocumentAsync ?? RequestDiscardChangesAsync)?.Invoke(document) ?? Task.FromResult(false)))) return;

        // A successful Save in the prompt can advance the baseline. Discard only the approved draft.
        if (_disposed || !CanEditDocument || !OpenDocuments.Contains(document) || revision != document.Revision
            || (document.IsDirty && (generation != document.BaselineGeneration
                || snapshot != (document.Path, document.EncodingName, document.Version)))) return;
        var index = OpenDocuments.IndexOf(document);
        if (index < 0) return;
        // Removing the selected ListBox item synchronously writes null through its two-way
        // binding. Capture identity first so that notification cannot suppress selecting a neighbor.
        var wasActive = ReferenceEquals(ActiveDocument, document);
        OpenDocuments.Remove(document);
        document.Dispose();
        NotifyContentChanged();
        if (!wasActive) return;
        ActiveDocument = OpenDocuments.Count == 0 ? null : OpenDocuments[Math.Clamp(index, 0, OpenDocuments.Count - 1)];
    }

    [RelayCommand(CanExecute = nameof(CanSaveDocument))]
    private async Task SaveAsync()
    {
        if (!CanSaveDocument) return;
        if (ActiveDocument is null) NewDocument();
        var document = ActiveDocument;
        if (document is null) return;
        if (_files is null) { SetStatus("code_editor.status.connect_before_save"); return; }
        // Fix the document and its target before any picker opens, so the write cannot follow a
        // tab the user switched to while the save-path picker was up.
        var path = document.Path;
        var generation = document.BaselineGeneration;
        if (string.IsNullOrWhiteSpace(path))
            path = await PickSavePathAsync(document, "untitled.txt");
        if (generation != document.BaselineGeneration) return;
        if (!string.IsNullOrWhiteSpace(path)) await SaveToPathAsync(document, path);
    }

    [RelayCommand(CanExecute = nameof(CanSaveDocument))]
    private async Task SaveAsAsync()
    {
        if (!CanSaveDocument) return;
        if (ActiveDocument is null) NewDocument();
        var document = ActiveDocument;
        if (document is null) return;
        if (_files is null) { SetStatus("code_editor.status.connect_before_save"); return; }
        var suggestedName = string.IsNullOrWhiteSpace(document.Path) ? "untitled.txt" : Path.GetFileName(document.Path) ?? "untitled.txt";
        var generation = document.BaselineGeneration;
        var path = await PickSavePathAsync(document, suggestedName);
        if (generation != document.BaselineGeneration) return;
        if (!string.IsNullOrWhiteSpace(path)) await SaveToPathAsync(document, path);
    }

    [RelayCommand(CanExecute = nameof(CanSaveDocument))]
    private async Task ChooseEncodingAsync()
    {
        if (!CanSaveDocument || ActiveDocument is not { Path: { } path } document || RequestEncodingAsync is null) return;
        var revision = document.Revision;
        var generation = document.BaselineGeneration;
        bool IsCurrent() => !_disposed && CanSaveDocument && ReferenceEquals(ActiveDocument, document)
            && document.Path == path && document.Revision == revision && generation == document.BaselineGeneration;

        var choice = await RequestEncodingAsync();
        if (choice is null || !TextFileEncodings.IsSupported(choice.Encoding) || !IsCurrent()) return;
        if (choice.Action == EncodingDialogAction.Reopen)
        {
            if (document.IsDirty && (RequestDiscardChangesAsync is null || !await RequestDiscardChangesAsync(document))) return;
            if (IsCurrent()) await OpenPathAsync(path, forceReload: true, allowDiscardDirty: true, requestedEncoding: choice.Encoding);
        }
        else if (choice.Action == EncodingDialogAction.Save)
            await SaveToPathAsync(document, path, choice.Encoding);
    }

    [RelayCommand]
    private async Task OpenSettingsAsync() => await (RequestSettingsAsync?.Invoke() ?? Task.CompletedTask);

    [RelayCommand]
    private void CloseSettings() => CloseSettingsAction?.Invoke();

    public async Task AddWorkspaceRootAsync(string path)
    {
        if (_files is null) { SetStatus("code_editor.status.connect_before_open"); return; }
        if (WorkspaceRoots.Any(root => PathEquals(root.Path, path)))
        {
            SetStatus("code_editor.status.folder_already_open", path);
            return;
        }
        var root = CreateFolderNode(FolderName(path), path, true);
        WorkspaceRoots.Add(root);
        await LoadFolderAsync(root, force: true);
        root.IsExpanded = true;
        SelectedFolderNode = root;
    }

    public Task OpenPathAsync(string path, bool forceReload = false, bool allowDiscardDirty = false, string? requestedEncoding = null) =>
        ReadDocumentAsync(path, forceReload, allowDiscardDirty, requestedEncoding, discardTarget: null);

    private async Task ReadDocumentAsync(string path, bool forceReload, bool allowDiscardDirty, string? requestedEncoding,
        CodeEditorDocument? discardTarget)
    {
        if (_files is null) { SetStatus("code_editor.status.connect_before_open"); return; }
        var existing = OpenDocuments.FirstOrDefault(document => !string.IsNullOrWhiteSpace(document.Path) && PathEquals(document.Path, path));
        if (existing is not null && !forceReload)
        {
            _openRevision++;
            ActivateDocument(existing);
            return;
        }
        if (existing is not null && existing.IsDirty && !allowDiscardDirty)
        {
            SetStatus("code_editor.status.save_or_discard");
            return;
        }
        // Reserve the next read revision: a newer open or a new tab wins over this late result.
        var revision = ++_openRevision;
        var existingRevision = existing?.Revision;
        var existingGeneration = existing?.BaselineGeneration;
        try
        {
            var bytes = await _files.ReadFileAsync(path, _lifetime.Token);
            if (_disposed || revision != _openRevision) return;
            if (existing is not null && (!OpenDocuments.Contains(existing) || existing.BaselineGeneration != existingGeneration
                || existing.Path is null || !PathEquals(existing.Path, path))) return;
            if (existing is not null && existing.Revision != existingRevision)
            {
                SetStatus("code_editor.status.save_or_discard");
                return;
            }
            // Only explicit discard can close a deleted file. Ordinary reload keeps the tab.
            if (bytes is null && discardTarget is not null && ReferenceEquals(existing, discardTarget))
            {
                discardTarget.IsDirty = false;
                await CloseDocumentCommand.ExecuteAsync(discardTarget);
                return;
            }
            if (bytes is null) { SetStatus("code_editor.status.file_missing"); return; }
            var encoding = requestedEncoding ?? EditorFileContent.DetectEncoding(bytes, existing?.EncodingName ?? DefaultEncodingName);
            IImage? image = null;
            var text = string.Empty;
            var contentKind = CodeEditorContentKind.Text;
            if (EditorFileContent.IsImage(path))
            {
                var svg = string.Equals(Path.GetExtension(path), ".svg", StringComparison.OrdinalIgnoreCase);
                if (svg) text = TextFileEncodings.Decode(bytes, encoding);
                try
                {
                    image = ImageDecoder.Load(path, bytes);
                    contentKind = CodeEditorContentKind.Image;
                }
                catch
                {
                    // Invalid SVG remains editable; unreadable raster files get the binary card.
                    contentKind = svg ? CodeEditorContentKind.Text : CodeEditorContentKind.Binary;
                }
            }
            else if (EditorFileContent.IsBinary(path, string.Empty))
            {
                contentKind = CodeEditorContentKind.Binary;
            }
            else
            {
                text = TextFileEncodings.Decode(bytes, encoding);
                if (EditorFileContent.IsBinary(path, text))
                {
                    contentKind = CodeEditorContentKind.Binary;
                    text = string.Empty;
                }
            }
            if (existing is null)
            {
                existing = new CodeEditorDocument(path, text, encoding,
                    Format("code_editor.document.untitled_number", ++_untitledSequence));
                OpenDocuments.Add(existing);
            }
            else
            {
                (existing.ImageSource as IDisposable)?.Dispose();
                existing.SavedText = text;
                existing.Text = text;
                existing.EncodingName = encoding;
                existing.IsDirty = false;
            }
            existing.ContentKind = contentKind;
            existing.ImageSource = image;
            existing.ByteLength = bytes.LongLength;
            existing.Version = GitTextFileWrite.Version(bytes);
            existing.HasExternalChanges = false;
            existing.IsReadOnly = _conditionalWriter is not null && bytes.Length > EditorByteLimit;
            ActivateDocument(existing);
            if (contentKind == CodeEditorContentKind.Text)
                SetStatus(null);
            else
                SetStatus("code_editor.preview.opened", Path.GetFileName(path));
        }
        catch (System.Text.DecoderFallbackException)
        {
            if (!_disposed && revision == _openRevision) SetStatus("code_editor.status.invalid_encoding");
        }
        catch (Exception ex)
        {
            if (revision != _openRevision) return;
            SetStatus("code_editor.status.open_failed", ex.Message);
        }
    }

    private async Task LoadFolderAsync(CodeEditorFolderNode node, bool force)
    {
        if (_files is null || node.IsLoading || (node.IsLoaded && !force)) return;
        node.IsLoading = true;
        try
        {
            var directory = await _files.GetDirectoryAsync(node.Path, _lifetime.Token);
            if (_disposed) return;
            node.Children.Clear();
            foreach (var entry in directory.Entries)
                node.Children.Add(entry.IsDirectory
                    ? CreateFolderNode(entry.Name, entry.Path, false)
                    : new CodeEditorFolderNode(entry.Name, entry.Path, false));
            node.IsLoaded = true;
            SetStatus("code_editor.status.folder_loaded", directory.Name);
        }
        catch (Exception ex)
        {
            SetStatus("code_editor.status.folder_load_failed", node.Path, ex.Message);
        }
        finally { node.IsLoading = false; }
    }

    private CodeEditorFolderNode CreateFolderNode(string name, string path, bool isRoot)
    {
        var node = new CodeEditorFolderNode(string.IsNullOrWhiteSpace(name) ? path : name, path, true, isRoot);
        node.ExpandRequested = expanded => LoadFolderAsync(expanded, force: false);
        return node;
    }

    private async Task<string?> PickSavePathAsync(CodeEditorDocument document, string suggestedName)
    {
        if (_disposed || RequestSavePathAsync is null) return null;
        var revision = document.Revision;
        var generation = document.BaselineGeneration;
        var source = document.Path;
        var version = document.Version;
        var encoding = document.EncodingName;
        var target = await RequestSavePathAsync(suggestedName);
        if (_disposed || string.IsNullOrWhiteSpace(target) || !OpenDocuments.Contains(document)) return null;
        if (document.Revision != revision || document.BaselineGeneration != generation || document.Path != source
            || document.Version != version || document.EncodingName != encoding)
        {
            SetStatus("code_editor.status.draft_changed", document.DisplayName);
            return null;
        }
        if (OpenDocuments.Any(other => !ReferenceEquals(other, document) && other.Path is { } path && PathEquals(path, target)))
        {
            SetStatus("code_editor.status.target_open", target);
            return null;
        }
        return target;
    }

    private async Task<bool> SaveToPathAsync(CodeEditorDocument document, string path, string? requestedEncoding = null)
    {
        if (_files is null) { SetStatus("code_editor.status.connect_before_save"); return false; }
        if (_disposed || !OpenDocuments.Contains(document)) return false;
        var baseline = document.BaselineGeneration;
        var sourcePath = document.Path;
        bool Current() => !_disposed && OpenDocuments.Contains(document)
            && document.BaselineGeneration == baseline && document.Path == sourcePath;
        if (!CanEditDocument || document.IsReadOnly || (document.ContentKind != CodeEditorContentKind.Text
            && !string.Equals(Path.GetExtension(document.Path), ".svg", StringComparison.OrdinalIgnoreCase))) return false;
        // Snapshot the revision, bytes and encoding so the write describes exactly the tab the
        // user asked to save.
        var revision = document.Revision;
        var encoding = requestedEncoding ?? document.EncodingName;
        byte[] content;
        var submittedText = document.Text;
        try { content = TextFileEncodings.Encode(submittedText, encoding); }
        catch (System.Text.EncoderFallbackException)
        {
            SetStatus("code_editor.status.unrepresentable", encoding);
            return false;
        }
        if (IsProjectWorkspace && content.Length > GitTextFileWrite.MaximumBytes)
        {
            SetStatus("code_editor.status.project_limit", GitTextFileWrite.MaximumBytes / 1024);
            return false;
        }
        var saved = false;
        IsSaving = true;
        try
        {
            var sameTarget = document.Path is not null && PathEquals(document.Path, path);
            if (!Current()) return false;
            var version = GitTextFileWrite.Version(content);
            var verified = false;
            var unconfirmed = false;
            var writer = sameTarget ? _conditionalWriter : _exclusiveCreator;
            if (writer is not null)
            {
                if (sameTarget && document.Version is null)
                    throw new EditorWriteConflictException("Missing editor baseline.");
                var attempt = new EditorSaveAttempt(path, content, sameTarget ? document.Version : null);
                var result = await attempt.SubmitAsync(writer, _files.ReadFileAsync, Current, _lifetime.Token);
                if (!Current() || result.Outcome == EditorSaveOutcome.Superseded) return false;
                if (result.Outcome == EditorSaveOutcome.Conflict) throw new EditorWriteConflictException("Conflict");
                if (result.Outcome == EditorSaveOutcome.Rejected)
                {
                    SetStatus("code_editor.status.save_failed", result.Error!.Message);
                    return false;
                }
                verified = result.Outcome == EditorSaveOutcome.VerifiedContent;
                unconfirmed = result.Outcome == EditorSaveOutcome.Unconfirmed;
            }
            else
            {
                if (_exclusiveCreator is not null)
                {
                    if (ConfirmSftpOverwriteAsync is null || !await ConfirmSftpOverwriteAsync(path)
                        || !Current() || document.Revision != revision) return false;
                    // This detects prior edits only. SFTP v3 cannot make the check and overwrite atomic.
                    var remote = await _files.ReadFileAsync(path, _lifetime.Token);
                    if (!Current() || document.Revision != revision) return false;
                    if (remote is null || GitTextFileWrite.Version(remote) != document.Version)
                        throw new EditorWriteConflictException("The remote file changed or disappeared.");
                }
                try { await _files.WriteFileAsync(path, content, _lifetime.Token); }
                catch (Exception error) when (Current() && EditorWriteVerification.IsUnconfirmed(error))
                {
                    verified = await EditorWriteVerification.MatchesAsync(path, content, _files.ReadFileAsync, _lifetime.Token);
                    unconfirmed = !verified;
                }
            }
            if (!Current()) return false;
            // SFTP reports length only. Verify even a successful receipt, once per submission.
            if (_conditionalWriter is null && _exclusiveCreator is not null && !verified && !unconfirmed)
            {
                verified = await EditorWriteVerification.MatchesAsync(path, content, _files.ReadFileAsync, _lifetime.Token);
                if (!Current()) return false;
                unconfirmed = !verified;
            }
            if (unconfirmed)
            {
                if (sameTarget)
                {
                    document.SavedText = null;
                    document.IsDirty = true;
                    if (ReferenceEquals(ActiveDocument, document)) IsDirty = true;
                }
                SetStatus("code_editor.status.save_unconfirmed", path);
                return false;
            }
            if (sameTarget || document.Revision == revision)
            {
                document.Version = version;
                document.SavedText = submittedText;
                document.IsDirty = !string.Equals(document.Text, submittedText, StringComparison.Ordinal);
                document.HasExternalChanges = false;
            }
            // An edit made while the write was in flight keeps its dirty flag.
            if (document.Revision == revision)
            {
                document.Path = path;
                document.EncodingName = encoding;
                document.ByteLength = content.LongLength;
                if (document.ContentKind == CodeEditorContentKind.Image
                    && !string.Equals(Path.GetExtension(path), ".svg", StringComparison.OrdinalIgnoreCase))
                {
                    document.ContentKind = CodeEditorContentKind.Text;
                    (document.ImageSource as IDisposable)?.Dispose();
                    document.ImageSource = null;
                }
            }
            if (ReferenceEquals(ActiveDocument, document))
            {
                CurrentPath = document.Path;
                EncodingName = document.EncodingName;
                IsDirty = document.IsDirty;
                NotifyContentChanged();
            }
            OnPropertyChanged(nameof(DocumentName));
            SetStatus(verified ? "code_editor.status.save_verified" : "code_editor.status.saved", Path.GetFileName(path), encoding);
            saved = true;
            return !document.IsDirty && document.Path == path;
        }
        catch (EditorWriteConflictException)
        {
            if (!Current()) return false;
            var samePath = document.Path is not null && PathEquals(document.Path, path);
            if (samePath) document.HasExternalChanges = true;
            SetStatus(samePath ? "git.editor.external_changes" : "git.editor.target_exists");
            NotifyContentChanged();
            return false;
        }
        catch (Exception ex)
        {
            if (Current()) SetStatus("code_editor.status.save_failed", ex.Message);
            return false;
        }
        finally
        {
            IsSaving = false;
            if (saved) FileSaved?.Invoke(this, path);
        }
    }

    private static bool IsAncestor(CodeEditorFolderNode root, CodeEditorFolderNode node)
        => ReferenceEquals(root, node) || root.Children.Any(child => IsAncestor(child, node));

    private void ActivateDocument(CodeEditorDocument document)
    {
        IsCompactFolderOpen = false;
        if (!ReferenceEquals(ActiveDocument, document))
        {
            ActiveDocument = document;
            return;
        }
        _isLoadingDocument = true;
        ShowImageSource = document.ShowSource;
        Text = document.Text;
        CurrentPath = document.Path;
        EncodingName = document.EncodingName;
        IsDirty = document.IsDirty;
        _isLoadingDocument = false;
        OnPropertyChanged(nameof(DocumentName));
        NotifyContentChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _openRevision++;
        foreach (var document in OpenDocuments) document.Dispose();
    }

    public void OpenComparison(string key, string title, string? patch, string? noticeKey)
    {
        if (_disposed) return;
        _openRevision++;
        var document = OpenDocuments.FirstOrDefault(item => item.ComparisonKey == key);
        if (document is null)
        {
            document = new CodeEditorDocument(null, string.Empty, "UTF-8", title)
            {
                ComparisonKey = key, TabTitle = title, ContentKind = CodeEditorContentKind.Comparison, IsReadOnly = true,
            };
            OpenDocuments.Add(document);
        }
        document.Comparison = DiffDocument.Parse(patch);
        document.ComparisonNoticeKey = noticeKey;
        ActivateDocument(document);
    }

    [RelayCommand]
    public async Task SaveAllAsync()
    {
        if (!CanEditDocument) return;
        foreach (var document in OpenDocuments.Where(item => item.IsDirty).ToArray())
        {
            if (!await SaveDocumentAsync(document)) return;
        }
    }

    public async Task<bool> SaveDocumentAsync(CodeEditorDocument document)
    {
        if (!CanEditDocument || document.IsReadOnly || !OpenDocuments.Contains(document)) return false;
        var path = document.Path;
        var generation = document.BaselineGeneration;
        if (string.IsNullOrWhiteSpace(path)) path = await PickSavePathAsync(document, document.DisplayName);
        if (generation != document.BaselineGeneration || string.IsNullOrWhiteSpace(path)) return false;
        return await SaveToPathAsync(document, path);
    }

    public async Task<bool> DiscardDocumentAsync(CodeEditorDocument document)
    {
        if (_disposed || IsSaving || !OpenDocuments.Contains(document)) return false;
        if (document.Path is null)
        {
            document.IsDirty = false;
            await CloseDocumentCommand.ExecuteAsync(document);
            return true;
        }
        await ReadDocumentAsync(document.Path, forceReload: true, allowDiscardDirty: true,
            requestedEncoding: null, discardTarget: document);
        return !document.IsDirty;
    }

    public void ResetWorkspace()
    {
        if (HasUnsavedDocuments || IsSaving) throw new InvalidOperationException("Resolve drafts before resetting the editor.");
        _openRevision++;
        ActiveDocument = null;
        foreach (var document in OpenDocuments) document.Dispose();
        OpenDocuments.Clear();
        WorkspaceRoots.Clear();
        SelectedFolderNode = null;
        NotifyContentChanged();
    }

    /// <summary>Reload clean documents, preserving dirty buffers and marking external conflicts.</summary>
    public async Task RefreshOpenDocumentsAsync()
    {
        if (_files is null || _disposed || IsSaving) return;
        foreach (var document in OpenDocuments.Where(item => item.Path is not null).ToArray())
        {
            var revision = document.Revision;
            var path = document.Path!;
            var generation = document.BaselineGeneration;
            try
            {
                var bytes = await _files.ReadFileAsync(path, _lifetime.Token);
                if (_disposed || IsSaving || !OpenDocuments.Contains(document) || document.Revision != revision
                    || document.BaselineGeneration != generation || document.Path != path) continue;
                var version = bytes is null ? null : GitTextFileWrite.Version(bytes);
                if (version == document.Version)
                {
                    if (document.HasExternalChanges)
                    {
                        document.HasExternalChanges = false;
                        if (ReferenceEquals(document, ActiveDocument))
                        {
                            if (_statusKey == "git.editor.external_changes") SetStatus(null);
                            OnPropertyChanged(nameof(HasExternalChanges));
                        }
                    }
                    continue;
                }
                document.HasExternalChanges = true;
                if (bytes is not null && !document.IsDirty && document.ContentKind == CodeEditorContentKind.Text)
                {
                    var encoding = EditorFileContent.DetectEncoding(bytes, document.EncodingName);
                    var text = TextFileEncodings.Decode(bytes, encoding);
                    if (EditorFileContent.IsBinary(path, text)) document.IsReadOnly = true;
                    else
                    {
                        document.EncodingName = encoding;
                        document.SavedText = text;
                        document.Text = text;
                        document.Version = version;
                        document.ByteLength = bytes.LongLength;
                        document.IsReadOnly = _conditionalWriter is not null && bytes.Length > EditorByteLimit;
                        document.HasExternalChanges = false;
                    }
                }
                if (ReferenceEquals(document, ActiveDocument)) ActivateDocument(document);
            }
            catch (OperationCanceledException) when (_disposed) { return; }
            catch (System.Text.DecoderFallbackException) { SetStatus("code_editor.status.invalid_encoding"); }
            catch (Exception ex) { SetStatus("code_editor.status.open_failed", ex.Message); }
        }
    }

    [RelayCommand]
    private async Task ReloadDocumentAsync()
    {
        var document = ActiveDocument;
        if (_disposed || !CanEditDocument || document?.Path is not { } path) return;
        var revision = document.Revision;
        var generation = document.BaselineGeneration;
        if (document.IsDirty && !(await (RequestDiscardChangesAsync?.Invoke(document) ?? Task.FromResult(false)))) return;
        if (_disposed || !CanEditDocument || !ReferenceEquals(ActiveDocument, document)
            || !OpenDocuments.Contains(document) || document.Revision != revision
            || document.BaselineGeneration != generation || document.Path != path) return;
        await OpenPathAsync(path, forceReload: true, allowDiscardDirty: true);
    }

    private bool PathEquals(string left, string right) => _pathComparer.Equals(left, right);

    private static string FolderName(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        if (string.IsNullOrEmpty(trimmed)) return path;
        var separator = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        return separator >= 0 && separator < trimmed.Length - 1 ? trimmed[(separator + 1)..] : trimmed;
    }

}
