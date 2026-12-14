using System.Runtime.CompilerServices;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.UI.SshFiles.Views;

internal partial class SshFileBrowserView
{
    // Sharing is scoped to one live SSH session; different connections never exchange paths.
    private sealed class SessionClipboard
    {
        public List<SshFileEntry> Entries { get; } = [];
        public bool Cut { get; set; }
        public int Revision { get; set; }
        public ISshFileConnection? Endpoint { get; set; }
        public event Action? Changed;
        public event Action<string[]>? Moved;
        public void NotifyMoved(string[] paths)
        {
            if (paths.Length == 0) return;
            var moved = paths.ToHashSet(StringComparer.Ordinal);
            if (Cut && Entries.RemoveAll(entry => moved.Contains(entry.Path)) > 0)
            {
                Revision++;
                Notify();
            }
            Moved?.Invoke(paths);
        }
        public void Notify() => Changed?.Invoke();
    }
    private static readonly ConditionalWeakTable<ISshFileSession, SessionClipboard> Clipboards = new();
    private readonly SessionClipboard _sessionClipboard;
    private List<SshFileEntry> Clipboard
    {
        get
        {
            if (!ReferenceEquals(_sessionClipboard.Endpoint, _session.Connection))
            {
                _sessionClipboard.Endpoint = _session.Connection;
                _sessionClipboard.Entries.Clear();
                _sessionClipboard.Cut = false;
                _sessionClipboard.Revision++;
                _sessionClipboard.Notify();
            }
            return _sessionClipboard.Entries;
        }
    }

    private bool CutMode { get => _sessionClipboard.Cut; set => _sessionClipboard.Cut = value; }

    private void Copy_Click(object? sender, RoutedEventArgs e) => CopySelection(false);
    private void Cut_Click(object? sender, RoutedEventArgs e) => CopySelection(true);
    private async void Paste_Click(object? sender, RoutedEventArgs e) => await PasteAsync();

    private void CopySelection(bool cut)
    {
        var selected = Selection();
        if (selected.Length == 0 || _busy || IsPackagePicker) return;
        Clipboard.Clear();
        Clipboard.AddRange(selected);
        CutMode = cut;
        _sessionClipboard.Revision++;
        _sessionClipboard.Notify();
        UpdateCutAppearance();
        StatusMessage = SshStatus.Key(cut ? "ssh_files.cut_ready" : "ssh_files.copy_ready",
            cut ? "Ready to move: {0}" : "Ready to copy: {0}", selected.Length);
        UpdateControls();
    }

    private void FilesMoved(string[] paths)
    {
        _listingGeneration++; _listingCache.Clear();
        if (paths.Length == 0) return;
        var moved = paths.ToHashSet(StringComparer.Ordinal);
        foreach (var tab in _tabs)
        {
            tab.Entries = tab.Entries.Where(entry => !moved.Contains(entry.Path)).ToArray();
            tab.Selection.RemoveWhere(entry => moved.Contains(entry.Path));
            if (tab.ViewportAnchor is { } anchor && moved.Contains(anchor.Path)) tab.ViewportAnchor = null;
            if (tab.FilterOrigin is { } origin && moved.Contains(origin.Path)) tab.FilterOrigin = null;
        }
        _entries = _entries.Where(entry => !moved.Contains(entry.Path)).ToArray();
        if (_viewReady) ApplyView();
    }

    private void ClipboardChanged()
    {
        UpdateCutAppearance();
        if (_viewReady) UpdateControls();
    }

    private void UpdateCutAppearance()
    {
        var paths = CutMode ? Clipboard.Select(entry => entry.Path).ToHashSet(StringComparer.Ordinal) : [];
        SetValue(LabelsProperty, new SshLabels(_language));
        foreach (var entry in _entries.Concat(_tabs.SelectMany(tab => tab.Entries)).Distinct())
            entry.CutOpacity = paths.Contains(entry.Path) ? 0.45 : 1;
    }

    private async Task PasteAsync()
    {
        if (Clipboard.Count == 0 || _busy || IsPackagePicker) return;
        var source = Clipboard.ToArray();
        var copy = !CutMode;
        var revision = _sessionClipboard.Revision;
        var moved = await TransferEntriesAsync(source, _path, copy);
        if (!copy && revision == _sessionClipboard.Revision)
        {
            foreach (var entry in moved) Clipboard.Remove(entry);
            _sessionClipboard.Notify();
        }
        UpdateCutAppearance(); UpdateControls();
    }

    private async Task<SshFileEntry[]> TransferEntriesAsync(SshFileEntry[] source, string destination, bool copy)
    {
        if (_session.Connection is not { } endpoint) return [];
        var moved = new List<SshFileEntry>();
        var changedPaths = new List<string>();
        await ChangeAsync(() => _session.TransferPathsAsync(endpoint, destination,
            source.Select(entry => (entry.Path, entry.Name, entry.IsDirectory, entry.IsLink)).ToArray(), copy,
            (index, changed) =>
            {
                moved.Add(source[index]);
                if (changed) changedPaths.Add(source[index].Path);
            }));
        if (!ReferenceEquals(endpoint, _session.Connection)) return [];
        _sessionClipboard.NotifyMoved(changedPaths.ToArray());
        return moved.ToArray();
    }
}
