using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Registry;

namespace RelaxKonOS.App.Registry;

public abstract partial class RegistryDialogModel(ISystemLanguage? language, Action<bool> close)
    : RegistryLocalizedObject(language)
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    private bool _isSaving;

    protected string FormatTarget(RegistryEntryDto entry)
    {
        var address = entry.Address;
        if (address.Scope == RegistryScope.Server)
            return $"{address.ServerId} · {Text.Get("registry.scope.server", "Server instance")} ({address.ScopeId:D}) · {entry.Path}";

        var owner = string.IsNullOrWhiteSpace(entry.OwnerUsername)
            ? address.OwnerUserId?.ToString("D") : entry.OwnerUsername;
        var path = entry.Path;
        if (path != address.Scope.ToString() && !path.StartsWith(address.Scope + "\\", StringComparison.Ordinal))
            path = $"{address.Scope} → {path}";
        return $"{address.ServerId} · {owner} · {path}";
    }

    private Func<bool>? _access;
    private Action? _dismiss;
    private bool _expired;

    public void BindAccess(Func<bool> access, Action dismiss)
    {
        _access = access;
        _dismiss = dismiss;
    }

    public bool CheckAccess()
    {
        if (_expired) return false;
        if (_access?.Invoke() != false) return true;
        _expired = true;
        _dismiss?.Invoke();
        return false;
    }

    public bool CanEdit => !IsSaving && !_expired;
    public abstract bool HasChanges { get; }
    public async Task<bool> CanCancelAsync(Func<Task<bool>> confirmDiscard) =>
        !IsSaving && (!HasChanges || await confirmDiscard()) && !IsSaving;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Cancel()
    {
        if (CanEdit) close(false);
    }
}
