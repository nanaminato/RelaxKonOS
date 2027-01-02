using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Stateless;

namespace RelaxKonOS.App.Browser.ViewModels;

/// <summary>Each dialog owns its draft and reports only a confirmed save to the browser.</summary>
public sealed partial class BrowserSettingsViewModel(
    IBrowserData client, ISystemLanguage? language, string homePage, bool? historyEnabled, Func<Task> refreshBookmarks,
    Action<BrowserSettingsDto> apply, Action<bool> close, Func<bool> canManage, CancellationToken closed) : BrowserLocalizedObject(language)
{
    [ObservableProperty] private string _homePageText = homePage;
    private readonly bool? _initialHistory = historyEnabled;
    [ObservableProperty] private bool? _recordHistory = historyEnabled;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMessage))] private BrowserLabel _message;
    public bool HasMessage => Message.Resolve().Length != 0;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasError))]
    private BrowserLabel _errorText;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _isSaving;

    public bool HasError => ErrorText.Resolve().Length != 0;

    partial void OnHomePageTextChanged(string value) => ErrorText = default;

    private bool CanCancel() => !IsSaving;

    public CancellationToken Closed => closed;

    public bool CheckControl()
    {
        if (!closed.IsCancellationRequested && canManage()) return true;
        Message = default;
        ErrorText = Text.Ref("browser.settings.control_required");
        return false;
    }

    // A native picker can outlive its owner, and opening the selected stream is asynchronous too.
    public async Task<bool> WriteBackupAsync(BrowserBackup backup, Func<Task<Stream>> open)
    {
        if (!CheckControl()) return false;
        await using var stream = await open();
        if (!CheckControl()) return false;
        if (stream.CanSeek) stream.SetLength(0);
        await stream.WriteAsync(backup.Data, closed);
        return CheckControl();
    }

    private static BrowserBackup Snapshot(BrowserBackup file) =>
        new(DefinitionEnvelope.Snapshot(file.Data, BrowserBackup.MaximumBytes, "browser.bookmarks"));

    public async Task TransferAsync(Func<BrowserBackup, Task<bool>>? save, Func<Task<BrowserBackup?>>? open)
    {
        if (IsSaving || !CheckControl()) return;
        IsSaving = true;
        ErrorText = Message = default;
        try
        {
            if (save is not null)
            {
                var file = await client.BackupBookmarksAsync(closed);
                if (CheckControl() && await save(Snapshot(file)) && CheckControl()) Message = Text.Ref("browser.settings.exported");
            }
            else if (open is not null && await open() is { } file)
            {
                if (!CheckControl()) return;
                var result = await client.RestoreBookmarksAsync(Snapshot(file), closed);
                if (!CheckControl()) return;
                Message = Text.Ref("browser.settings.restored", result.Added, result.Preserved);
                await refreshBookmarks();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!CheckControl()) return;
            ErrorText = Text.Ref(HasMessage ? "browser.settings.refresh_failed" : "browser.settings.transfer_failed");
        }
        finally { IsSaving = false; }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (!IsSaving) close(false);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsSaving || !CheckControl()) return;
        if (!Uri.TryCreate(HomePageText, UriKind.Absolute, out var address)
            || (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
        {
            ErrorText = Text.Ref("browser.settings.invalid_home_page");
            return;
        }

        ErrorText = default;
        IsSaving = true;
        BrowserSettingsDto saved;
        try
        {
            // The system Settings app owns the link target. Preserve its latest value.
            var current = await client.GetSettingsAsync(closed);
            if (!CheckControl()) return;
            saved = await client.SaveSettingsAsync(current with
            {
                HomePage = address.AbsoluteUri,
                HistoryEnabled = RecordHistory == _initialHistory ? current.HistoryEnabled : RecordHistory ?? current.HistoryEnabled
            }, closed);
            if (!CheckControl()) return;
        }
        catch (Exception ex)
        {
            if (!CheckControl()) return;
            ErrorText = Text.Ref("browser.settings.save_failed", ex.Message);
            return;
        }
        finally { IsSaving = false; }

        apply(saved);
        close(true);
    }
}
