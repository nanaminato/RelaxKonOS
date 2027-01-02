using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

/// <summary>Explicit selection of the data categories that Settings may clear for one app.</summary>
public sealed partial class AppDataClearDialogViewModel : ObservableObject
{
    private readonly Action<AppDataClearSelection?> _complete;

    public AppDataClearDialogViewModel(string title, bool canClearServerData, Func<string, string> labels, Action<AppDataClearSelection?> complete)
    {
        Title = title;
        CanClearServerData = canClearServerData;
        Labels = labels;
        _complete = complete;
    }

    public string Title { get; }
    public bool CanClearServerData { get; }
    public Func<string, string> Labels { get; }
    [ObservableProperty] private bool _clearPermissionDecisions;
    [ObservableProperty] private bool _clearServerData;

    [RelayCommand]
    private void Clear() => _complete(new AppDataClearSelection(ClearPermissionDecisions, CanClearServerData && ClearServerData));

    [RelayCommand]
    private void Cancel() => _complete(null);
}
