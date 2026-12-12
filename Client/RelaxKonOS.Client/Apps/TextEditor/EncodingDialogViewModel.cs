using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.UI.TextEditing;

namespace RelaxKonOS.Client.Apps.TextEditor;

public sealed partial class EncodingDialogViewModel(string currentEncoding, Action<EncodingChoice?> complete) : ObservableObject
{
    public IReadOnlyList<string> AvailableEncodings => TextFileEncodings.Available;
    public string CurrentEncoding => currentEncoding;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReopenCommand), nameof(SaveCommand))]
    private string? _selectedEncoding = TextFileEncodings.IsSupported(currentEncoding) ? currentEncoding : null;

    private bool CanChoose => TextFileEncodings.IsSupported(SelectedEncoding);

    [RelayCommand(CanExecute = nameof(CanChoose))]
    private void Reopen() => Choose(EncodingDialogAction.Reopen);

    [RelayCommand(CanExecute = nameof(CanChoose))]
    private void Save() => Choose(EncodingDialogAction.Save);

    private void Choose(EncodingDialogAction action)
    {
        if (CanChoose) complete(new EncodingChoice(action, SelectedEncoding!));
    }

    [RelayCommand]
    private void Cancel() => complete(null);
}
