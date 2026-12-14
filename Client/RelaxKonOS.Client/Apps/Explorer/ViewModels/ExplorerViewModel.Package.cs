using System.Collections;
using System.Globalization;
using System.Windows.Input;
using RelaxKonOS.Client.Apps.Explorer.Converters;
using System.Collections.Specialized;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer.ViewModels;

public sealed partial class ExplorerViewModel : IExplorerBrowserModel
{
    public ISystemLanguage Language => App.Services.GetRequiredService<LocalizationService>();
    private ISystemLanguage? _browserLanguage;

    partial void ObserveBrowserLanguage(bool enabled)
    {
        if (_browserLanguage is not null) _browserLanguage.LanguageChanged -= BrowserLanguageChanged;
        _browserLanguage = enabled ? Language : null;
        if (_browserLanguage is not null) _browserLanguage.LanguageChanged += BrowserLanguageChanged;
    }

    private void BrowserLanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(SelectionSummary));
        RefreshColumnHeaders();
        RefreshNavigationLabels();
    }

    public string Localize(string key) => LocalizedText.Get(key);
    string IExplorerBrowserModel.CloudProviderName(string? protocol) => CloudProtocolText.Name(protocol);
    string IExplorerBrowserModel.FormatDriveCapacity(FileSystemEntryDto entry) => EntrySizeToStringConverter.FormatDriveCapacity(entry);
    private static readonly EntryDescriptionConverter EntryDescription = new();
    private static readonly EntrySizeToStringConverter EntrySize = new();
    string IExplorerBrowserModel.DescribeEntry(FileSystemEntryDto entry) =>
        (string?)EntryDescription.Convert(entry, typeof(string), null, CultureInfo.CurrentCulture) ?? string.Empty;
    string IExplorerBrowserModel.FormatEntrySize(FileSystemEntryDto entry) =>
        (string?)EntrySize.Convert(entry, typeof(string), null, CultureInfo.CurrentCulture) ?? string.Empty;
    bool IExplorerBrowserModel.PathsEqual(string first, string second) => ExplorerPath.Equal(first, second);
    IEnumerable IExplorerBrowserModel.HistoryTabs => Tabs;
    INotifyCollectionChanged IExplorerBrowserModel.TabChanges => Tabs;
    object? IExplorerBrowserModel.SelectedTab => ActiveTab;
    Task IExplorerBrowserModel.SelectTabAsync(object tab) =>
        tab is IExplorerBrowserTab location ? SwitchTabAsync(location) : Task.CompletedTask;
    bool IExplorerBrowserModel.CanQueueOperations => QueueOperationAsync is not null;
    bool IExplorerBrowserModel.AllowsMultipleSelection => EntrySelectionMode == Avalonia.Controls.DataGridSelectionMode.Extended;
    void IExplorerBrowserModel.SortByColumn(string column)
    {
        if (Enum.TryParse<ExplorerSortField>(column, out var field)) SortBy(field);
    }
    async Task<bool> IExplorerBrowserModel.TransferAsync(
        IReadOnlyList<FileSystemEntryDto> entries, string targetDirectory, bool copy) =>
        (await TransferEntriesToDirectoryAsync(entries, targetDirectory, copy))?.Completed.Count > 0;
    Task IExplorerBrowserModel.RefreshAfterDropAsync() => ReloadCurrentDirectoryAsync();
    ICommand IExplorerBrowserModel.OpenCommand => OpenCommand;
    ICommand IExplorerBrowserModel.PropertiesCommand => PropertiesCommand;
    ICommand IExplorerBrowserModel.GoBackCommand => GoBackCommand;
    ICommand IExplorerBrowserModel.RenameCommand => RenameCommand;
    ICommand IExplorerBrowserModel.CompressCommand => CompressCommand;
    ICommand IExplorerBrowserModel.CompressTarCommand => CompressTarCommand;
    ICommand IExplorerBrowserModel.CompressTarGZipCommand => CompressTarGZipCommand;
    ICommand IExplorerBrowserModel.CompressSevenZipCommand => CompressSevenZipCommand;
    ICommand IExplorerBrowserModel.CompressEncryptedZipCommand => CompressEncryptedZipCommand;
    ICommand IExplorerBrowserModel.CompressEncryptedSevenZipCommand => CompressEncryptedSevenZipCommand;
    ICommand IExplorerBrowserModel.ExtractCommand => ExtractCommand;
    ICommand IExplorerBrowserModel.ExtractToCommand => ExtractToCommand;
    ICommand IExplorerBrowserModel.SaveToHostCommand => SaveToHostCommand;
}
