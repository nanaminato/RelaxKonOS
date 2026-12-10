using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using RelaxKonOS.UI.FileBrowser;

namespace RelaxKonOS.UI.SshFiles.Views;

internal partial class SshFileBrowserView
{
    private sealed record SshDragPayload(SshFileBrowserView Source, SshFileEntry[] Entries);
    private static readonly DataFormat<SshDragPayload> SshEntriesFormat =
        DataFormat.CreateInProcessFormat<SshDragPayload>("relaxkonos/ssh-file-entries");
    private PointerPressedEventArgs? _dragTrigger;
    private SshFileEntry? _dragEntry;
    private SshFileEntry[]? _preservedDragSelection;
    private bool _toggleSelectionOnRelease;
    private Point _dragStart;

    private void EntriesGrid_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ClearPendingDrag();
        if (FindVisualAncestor<TextBox>(e.Source) is not null) return;
        var point = e.GetCurrentPoint(EntriesGrid);
        var entry = FindDataContext<SshFileEntry>(e.Source);
        if (point.Properties.IsRightButtonPressed)
        {
            if (entry is null) _presentation.ClearSelection();
            else if (!Selection().Contains(entry)) EntriesGrid.SelectedItem = entry;
            return;
        }
        if (_busy || IsPackagePicker || !point.Properties.IsLeftButtonPressed || entry is null) return;
        _dragTrigger = e; _dragEntry = entry; _dragStart = e.GetPosition(this);
        if (Selection().Contains(entry) && Selection().Length > 1
            && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Control)
        {
            _preservedDragSelection = Selection();
            _toggleSelectionOnRelease = e.KeyModifiers == KeyModifiers.Control;
            _presentation.Focus(); e.Handled = true;
        }
    }

    private void ClearPendingDrag()
    {
        _dragTrigger = null; _dragEntry = null; _preservedDragSelection = null;
        _toggleSelectionOnRelease = false;
    }

    private async void EntriesGrid_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragTrigger is null || _dragEntry is null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { ClearPendingDrag(); return; }
        var point = e.GetPosition(this);
        if (Math.Abs(point.X - _dragStart.X) < 5 && Math.Abs(point.Y - _dragStart.Y) < 5) return;
        var trigger = _dragTrigger;
        var entries = _preservedDragSelection ?? (Selection().Contains(_dragEntry) ? Selection() : [_dragEntry]);
        ClearPendingDrag();
        if (_busy || IsPackagePicker) return;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(SshEntriesFormat, new SshDragPayload(this, entries)));
        await DragDrop.DoDragDropAsync(trigger, data, DragDropEffects.Copy | DragDropEffects.Move);
    }

    private void EntriesGrid_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_preservedDragSelection is not null && _dragEntry is { } entry)
        {
            if (_toggleSelectionOnRelease) EntriesGrid.SelectedItems.Remove(entry);
            else { _presentation.ClearSelection(); EntriesGrid.SelectedItem = entry; }
        }
        ClearPendingDrag();
    }

    private string? DropTarget(object? source)
    {
        for (var control = source as Control; control is not null; control = control.GetVisualParent() as Control)
        {
            switch (control.DataContext)
            {
                case SshFileEntry entry:
                    return entry.IsDirectory && !entry.IsLink ? entry.Path : null;
                case TreeNodeModel { IsPlaceholder: false, Path: { } path }:
                    return path;
            }

            if (ReferenceEquals(control, EntriesGrid) || ReferenceEquals(control, _presentation.Items)
                                                      || ReferenceEquals(control, EntriesHost)) return _path;
        }
        return null;
    }

    internal bool CanTransferEntries(SshFileBrowserView source, IReadOnlyList<SshFileEntry> entries, string? target, bool copy)
        => !_busy && !IsPackagePicker && !source._busy && !source.IsPackagePicker
            && ReferenceEquals(source._session, _session) && !string.IsNullOrEmpty(target)
            && entries.Count > 0 && entries.All(entry => (!copy || !entry.IsLink)
                && (!entry.IsDirectory || !IsAtOrWithin(entry.Path, target))
                && (copy || ParentPath(entry.Path) != target));

    private bool TryGetDrop(DragEventArgs e, out SshDragPayload? payload, out string? target)
    {
        payload = e.DataTransfer.TryGetValue(SshEntriesFormat);
        target = DropTarget(e.Source);
        return !e.KeyModifiers.HasFlag(KeyModifiers.Alt)
            && !(e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            && payload is not null && CanTransferEntries(payload.Source, payload.Entries, target,
                e.KeyModifiers.HasFlag(KeyModifiers.Control));
    }

    private void Files_DragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = TryGetDrop(e, out _, out _)
            ? (e.KeyModifiers.HasFlag(KeyModifiers.Control) ? DragDropEffects.Copy : DragDropEffects.Move)
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Files_Drop(object? sender, DragEventArgs e)
    {
        var valid = TryGetDrop(e, out var payload, out var target);
        var copy = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        e.DragEffects = valid ? (copy ? DragDropEffects.Copy : DragDropEffects.Move) : DragDropEffects.None;
        e.Handled = true;
        if (!valid || payload is null || target is null) return;
        var moved = await TransferEntriesAsync(payload.Entries, target, copy);
        if (!copy && moved.Length > 0 && !ReferenceEquals(payload.Source, this) && !payload.Source._busy)
            await payload.Source.RefreshAsync();
    }
}
