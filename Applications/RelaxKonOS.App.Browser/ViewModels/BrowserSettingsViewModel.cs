using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Browser;

namespace RelaxKonOS.App.Browser.ViewModels;

/// <summary>Each dialog owns its draft and reports only a confirmed save to the browser.</summary>
public sealed partial class BrowserSettingsViewModel(
    IBrowserData client, ISystemLanguage? language, string homePage,
    Action<BrowserSettingsDto> apply, Action<bool> close) : BrowserLocalizedObject(language)
{
    [ObservableProperty] private string _homePageText = homePage;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasError))]
    private BrowserLabel _errorText;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _isSaving;

    public bool HasError => ErrorText.Resolve().Length != 0;

    partial void OnHomePageTextChanged(string value) => ErrorText = default;

    private bool CanCancel() => !IsSaving;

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
            saved = await client.SaveSettingsAsync(current with { HomePage = address.AbsoluteUri });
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
