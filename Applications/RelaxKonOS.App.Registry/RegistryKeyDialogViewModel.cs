using RelaxKonOS.AppSDK;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Registry;

namespace RelaxKonOS.App.Registry;

public sealed partial class RegistryKeyDialogViewModel : RegistryDialogModel
{
    private readonly IServerRegistry _client;
    private readonly Action<bool> _close;
    private readonly Action<RegistryKeyDto> _saved;
    public RegistryScope Scope { get; }
    public string ParentPath { get; }
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string? _error;

    public RegistryKeyDialogViewModel(RegistryScope scope, string parentPath, IServerRegistry client, Action<bool> close, Action<RegistryKeyDto> saved, ISystemLanguage? language = null) : base(language, close)
    { Scope = scope; ParentPath = parentPath; _client = client; _close = close; _saved = saved; }

    public override bool HasChanges => !string.IsNullOrWhiteSpace(Name);
    private bool CanSave => CanEdit && HasChanges && !string.IsNullOrWhiteSpace(Name);

    partial void OnNameChanged(string value)
    {
        Error = null;
        SaveCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (!CheckAccess() || !CanSave) return;
        var name = Name.Trim();
        if (name.IndexOfAny(['\\', '/', ':']) >= 0 || name.Any(char.IsControl))
        {
            Error = Text.Get("registry.key.invalid", "Enter a name without path separators or control characters.");
            return;
        }
        Error = null;
        IsSaving = true;
        try
        {
            var saved = await _client.CreateKeyAsync(new CreateRegistryKeyRequest(Scope, ParentPath + "\\" + name));
            if (!CheckAccess()) return;
            _saved(saved);
            _close(true);
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { IsSaving = false; SaveCommand.NotifyCanExecuteChanged(); }
    }

}
