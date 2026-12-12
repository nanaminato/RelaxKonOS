using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.Registry;

public abstract partial class RegistryDialogModel(ISystemLanguage? language, Action<bool> close)
    : RegistryLocalizedObject(language)
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    private bool _isSaving;

    public bool CanEdit => !IsSaving;
    public abstract bool HasChanges { get; }
    public async Task<bool> CanCancelAsync(Func<Task<bool>> confirmDiscard) =>
        !IsSaving && (!HasChanges || await confirmDiscard()) && !IsSaving;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Cancel()
    {
        if (CanEdit) close(false);
    }
}
