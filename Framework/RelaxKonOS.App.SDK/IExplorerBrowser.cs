using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using System.Windows.Input;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.UI.FileBrowser;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.AppSDK;

public interface IExplorerLabels
{
    ISystemLanguage Language { get; }
    string Localize(string key);
}

/// <summary>View state and authorized actions projected by the desktop file workspace.</summary>
public interface IExplorerBrowserModel : INotifyPropertyChanged, IExplorerLabels
{
    string CloudProviderName(string? protocol);
    string FormatDriveCapacity(FileSystemEntryDto entry);
    string DescribeEntry(FileSystemEntryDto entry);
    string FormatEntrySize(FileSystemEntryDto entry);
    bool PathsEqual(string first, string second);
    ObservableCollection<FileSystemEntryDto> Entries { get; }
    ObservableCollection<FileSystemEntryDto> SelectedEntries { get; }
    FileSystemEntryDto? SelectedEntry { get; }
    FileSystemEntryDto? EditingEntry { get; }
    IEnumerable HistoryTabs { get; }
    INotifyCollectionChanged TabChanges { get; }
    object? SelectedTab { get; }
    Task SelectTabAsync(object tab);
    string? AddressbarPath { get; }
    string? AddressInput { get; set; }
    bool IsEditingAddress { get; set; }
    string SearchText { get; set; }
    bool IsBusy { get; }
    bool IsRenameBusy { get; }
    ExplorerViewMode ViewMode { get; }
    int ViewModeIndex { get; set; }
    bool AllowsMultipleSelection { get; }
    string NameColumnHeader { get; }
    string ModifiedColumnHeader { get; }
    string TypeColumnHeader { get; }
    string SizeColumnHeader { get; }
    bool CanCompress { get; }
    bool CanExtract { get; }
    bool CanRenameSelection { get; }
    bool CanSaveToHost { get; }
    bool CanQueueOperations { get; }
    Action<FileSystemEntryDto>? RequestRenameFocus { get; set; }
    Func<FileSystemEntryDto?>? CaptureViewportAnchor { get; set; }
    Action<FileSystemEntryDto>? RevealViewportAnchor { get; set; }
    Task NavigateToAsync(string? path);
    Task AddressbarGoAsync(string? path);
    void CancelAddressEdit();
    Task InvokeEntryAsync(FileSystemEntryDto entry);
    void UpdatePickerSelection(IEnumerable<object> selectedItems);
    void SortByColumn(string column);
    bool CanDragEntry(FileSystemEntryDto entry);
    IReadOnlyList<FileSystemEntryDto> GetDragEntries(FileSystemEntryDto pressedEntry);
    bool CanTransferEntriesToDirectory(IReadOnlyList<FileSystemEntryDto> entries, string targetDirectory, bool copy);
    Task<bool> TransferAsync(IReadOnlyList<FileSystemEntryDto> entries, string targetDirectory, bool copy);
    void CancelRename();
    Task<bool> CommitRenameAsync();
    ICommand OpenCommand { get; }
    ICommand PropertiesCommand { get; }
    Task RefreshAfterDropAsync();
    ICommand GoBackCommand { get; }
    ICommand RenameCommand { get; }
    ICommand CompressCommand { get; }
    ICommand CompressTarCommand { get; }
    ICommand CompressTarGZipCommand { get; }
    ICommand CompressSevenZipCommand { get; }
    ICommand CompressEncryptedZipCommand { get; }
    ICommand CompressEncryptedSevenZipCommand { get; }
    ICommand ExtractCommand { get; }
    ICommand ExtractToCommand { get; }
    ICommand SaveToHostCommand { get; }
}

public interface IExplorerBrowserView
{
    Control ContentControl { get; }
    bool IsCloudStorageOpen { get; }
    bool IsTextEditing { get; }
    void AttachWindowHeader(ManagedWindow window);
    void FocusAddressBox();
    void FocusSearchBox();
    void SetCloudBrowser(Control browser, Func<Guid?, Task> open);
    void SetCloudAccounts(IReadOnlyList<CloudConnectionDto>? accounts);
    void CloseCloudStorage();
}
