using CommunityToolkit.Mvvm.Input;

namespace RelaxKonOS.App.Settings.Views;

public sealed class LegalTextDialogViewModel(string title, string text, Func<string, string> labels, Action close)
{
    public string Title { get; } = title;
    public string Text { get; } = text;
    public Func<string, string> Labels { get; } = labels;
    public IRelayCommand CloseCommand { get; } = new RelayCommand(close);
}
