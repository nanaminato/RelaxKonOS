using RelaxKonOS.UI.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.Protocol.Files;
using Avalonia.Media;
using RelaxKonOS.UI.TextEditing.Diff;
using AvaloniaEdit.Document;

namespace RelaxKonOS.App.CodeEditor;

/// <summary>In-memory state for one editor tab. Content is never persisted by the client.</summary>
public sealed partial class CodeEditorDocument : ObservableObject, IDisposable
{
    public CodeEditorDocument(string? path, string text, string encodingName, string untitledName)
    {
        Path = path;
        Text = text;
        SavedText = text;
        EncodingName = encodingName;
        UntitledName = untitledName;
    }

    [ObservableProperty] private string? _path;
    [ObservableProperty] private string _text;
    [ObservableProperty] private string _encodingName;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private CodeEditorContentKind _contentKind;
    [ObservableProperty] private IImage? _imageSource;
    [ObservableProperty] private long _byteLength;
    [ObservableProperty] private bool _hasExternalChanges;
    [ObservableProperty] private bool _isReadOnly;
    // Null means no confirmed text exists, even if an undo restores the initial buffer.
    internal string? SavedText { get; set; }
    // Reopening identical bytes must still invalidate outstanding dialogs and receipts.
    internal long BaselineGeneration { get; private set; }
    public string? Version
    {
        get;
        set { field = value; BaselineGeneration++; }
    }
    public string? ComparisonKey { get; init; }
    public DiffDocument? Comparison { get; set; }
    public string? ComparisonNoticeKey { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    private string? _tabTitle;
    public TextDocument? EditorBuffer { get; set; }
    public int CaretOffset { get; set; }
    internal (AvaloniaEdit.TextViewPosition Start, AvaloniaEdit.TextViewPosition End, bool Rectangular)? SavedSelection { get; set; }
    public double VerticalOffset { get; set; }
    public double HorizontalOffset { get; set; }
    public bool ShowSource { get; set; }

    public void Dispose() => (ImageSource as IDisposable)?.Dispose();

    /// <summary>
    /// Bumped on every content change. A write snapshots this before it starts so that a
    /// successful save cannot clear the dirty flag of an edit made while it was in flight.
    /// </summary>
    public int Revision { get; private set; }

    public string UntitledName { get; }
    public string DisplayName => TabTitle ?? (string.IsNullOrWhiteSpace(Path) ? UntitledName
        : Path.Replace('\\', '/').Split('/').LastOrDefault() ?? UntitledName);

    /// <summary>
    /// The tab's file-type mark. An untitled document has no extension at all, so it falls to the
    /// generic file asset — the same classification the file browser's list makes for that name.
    /// </summary>
    public ExplorerFileIconKind Kind => ExplorerFileIconKindResolver.ForEntry(FileSystemEntryType.File, DisplayName);

    partial void OnPathChanged(string? value)
    {
        // A rename (including a move away and back) invalidates outstanding picker results.
        BaselineGeneration++;
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Kind));
    }

    partial void OnTextChanged(string value) => Revision++;
}

public enum CodeEditorContentKind { Text, Image, Binary, Comparison }
