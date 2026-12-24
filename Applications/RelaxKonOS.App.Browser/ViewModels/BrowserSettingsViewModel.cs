using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Browser;

namespace RelaxKonOS.App.Browser.ViewModels;

/// <summary>Each dialog owns its draft and reports only a confirmed save to the browser.</summary>
public sealed partial class BrowserSettingsViewModel(
    IBrowserData client, ISystemLanguage? language, string homePage, bool? historyEnabled, Func<Task> refreshBookmarks,
    Action<BrowserSettingsDto> apply, Action<bool> close) : BrowserLocalizedObject(language)
{
    [ObservableProperty] private string _homePageText = homePage;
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

    public async Task TransferAsync(Func<BrowserBackup, Task<bool>>? save, Func<Task<BrowserBackup?>>? open)
    {
        if (IsSaving) return;
        IsSaving = true;
        ErrorText = Message = default;
        try
        {
            if (save is not null)
            {
                var file = await client.BackupBookmarksAsync();
                if (await save(file)) Message = Text.Ref("browser.settings.exported");
            }
            else if (open is not null && await open() is { } file)
            {
                var result = await client.RestoreBookmarksAsync(file);
                Message = Text.Ref("browser.settings.restored", result.Added, result.Preserved);
                await refreshBookmarks();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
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
        if (IsSaving) return;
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
            var current = await client.GetSettingsAsync();
            saved = await client.SaveSettingsAsync(current with
            {
                HomePage = address.AbsoluteUri,
                HistoryEnabled = RecordHistory == historyEnabled ? current.HistoryEnabled : RecordHistory ?? current.HistoryEnabled
            });
        }
        catch (Exception ex)
        {
            ErrorText = Text.Ref("browser.settings.save_failed", ex.Message);
            return;
        }
        finally { IsSaving = false; }

        apply(saved);
        close(true);
    }
}
