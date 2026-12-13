using RelaxKonOS.AppSDK;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Registry;

namespace RelaxKonOS.App.Registry;

/// <summary>
/// Renames one custom value. The owner, key path and revision are captured at construction, so a
/// background selection or tree refresh can never retarget the write.
/// </summary>
public sealed partial class RegistryRenameDialogViewModel : RegistryDialogModel
{
    private readonly RegistryEntryDto _entry;
    private readonly IServerRegistry _client;
    private readonly Action<bool> _close;
    private readonly Action<RegistryEntryDto> _renamed;

    [ObservableProperty] private string _newName;
    [ObservableProperty] private string? _error;

    public string TargetLabel => _entry.Scope == RegistryScope.Server
        ? $"{_entry.Address.ServerId} · {Text.Get("registry.scope.server", "Server instance")} ({_entry.Address.ScopeId:D}) · {_entry.Path} → {CurrentName}"
        : $"{_entry.Address.ServerId} · {_entry.OwnerUsername ?? _entry.Address.OwnerUserId?.ToString()} · {_entry.Path} → {CurrentName}";
    public string CurrentName => _entry.Name;

    public RegistryRenameDialogViewModel(RegistryEntryRow row, IServerRegistry client, Action<bool> close, Action<RegistryEntryDto> renamed) : base(row.Language, close)
    {
        _entry = row.Source; _client = client; _close = close; _renamed = renamed; _newName = _entry.Name;
    }

    public override bool HasChanges => !string.Equals(NewName?.Trim(), CurrentName, StringComparison.Ordinal);
    private bool CanSave => CanEdit && HasChanges && !string.IsNullOrWhiteSpace(NewName);

    partial void OnNewNameChanged(string value)
    {
        Error = null;
        SaveCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (!CheckAccess() || !CanSave) return;
        var name = NewName.Trim();
        if (name.IndexOfAny(['\\', '/', ':']) >= 0 || name.Any(char.IsControl))
        {
            Error = Text.Get("registry.rename.invalid", "Enter a name without path separators or control characters.");
            return;
        }
        Error = null;
        IsSaving = true;
        try
        {
            var result = await _client.RenameAsync(new RenameRegistryEntryRequest(_entry.Scope, _entry.Path, _entry.Name, name, _entry.Revision));
            if (result.Address != _entry.Address) throw new InvalidOperationException("Registry response target mismatch.");
            if (!CheckAccess()) return;
            _renamed(result);
            _close(true);
        }
        catch (RegistryRequestException ex) when (ex.Status == 409)
        { Error = Text.Get("registry.rename.conflict", "The value changed or the new name is already used in this key. Refresh and try again."); }
        catch (Exception ex) { Error = ex.Message; }
        finally { IsSaving = false; SaveCommand.NotifyCanExecuteChanged(); }
    }

}
