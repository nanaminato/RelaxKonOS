using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Identity;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

public sealed partial class AliasOperationDialogViewModel(string operation, AliasConfigurationDto configuration, Action<object?> close) : ObservableObject
{
    [ObservableProperty] private string _alias = configuration.Alias ?? "";
    [ObservableProperty] private string _newPassword = "";
    [ObservableProperty] private string _confirmation = "";
    [ObservableProperty] private string _currentPassword = "";
    [ObservableProperty] private bool _useSystemPassword;
    [ObservableProperty] private string _error = "";
    public bool ShowAlias => operation is "create" or "rename";
    public bool ShowNewPassword => operation is "create" or "password";
    public bool CanChooseMethod => operation is "rename" or "password" && configuration.SystemLoginEnabled;
    private string ActionKey => operation == "toggle" ? configuration.SystemLoginEnabled ? "disable_login" : "enable_login" : operation;
    public string ActionLabel => LocalizedText.Get("settings.account." + ActionKey);
    public string Explanation => LocalizedText.Get("settings.account.confirm." + ActionKey);
    public event Action<string>? InvalidField;

    partial void OnUseSystemPasswordChanged(bool value)
    {
        CurrentPassword = "";
        Error = "";
        OnPropertyChanged(nameof(CurrentPasswordLabel));
    }

    private string? _invalidField;
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_invalidField is not null && (_invalidField == e.PropertyName ||
            (_invalidField == nameof(Confirmation) && e.PropertyName == nameof(NewPassword))))
        {
            _invalidField = null;
            Error = "";
        }
    }

    private void Reject(string field, string key)
    {
        _invalidField = field;
        Error = LocalizedText.Get("settings.account." + key);
        InvalidField?.Invoke(field);
    }

    public string CurrentPasswordLabel => LocalizedText.Get(operation is "create" or "delete" || operation == "toggle" && !configuration.SystemLoginEnabled
        || CanChooseMethod && UseSystemPassword ? "settings.account.system_password" : "settings.account.alias_password");
    [RelayCommand]
    private void Submit()
    {
        if (ShowAlias && !Regex.IsMatch(Alias ?? "", @"\A[a-z][a-z0-9._-]{2,31}\z"))
        { Reject(nameof(Alias), "alias_format"); return; }
        if (operation == "rename" && Alias == configuration.Alias)
        { Reject(nameof(Alias), "alias_unchanged"); return; }
        if (ShowNewPassword && (NewPassword ?? "").EnumerateRunes().Count() is < 8 or > 128)
        { Reject(nameof(NewPassword), "password_length"); return; }
        if (ShowNewPassword && NewPassword != Confirmation)
        { Reject(nameof(Confirmation), "password_mismatch"); return; }
        if (string.IsNullOrEmpty(CurrentPassword))
        { Reject(nameof(CurrentPassword), "password_required"); return; }
        var proof = new AliasReauthentication(UseSystemPassword && CanChooseMethod ? "system" : "alias", CurrentPassword);
        object request = operation switch
        {
            "create" => new CreateAliasRequest(Alias, NewPassword, CurrentPassword, configuration.Revision),
            "rename" => new RenameAliasRequest(Alias, proof, configuration.Revision),
            "password" => new ChangeAliasPasswordRequest(NewPassword, proof, configuration.Revision),
            "delete" => new DeleteAliasRequest(CurrentPassword, configuration.Revision),
            "toggle" => new SetSystemLoginRequest(!configuration.SystemLoginEnabled, CurrentPassword, configuration.Revision),
            _ => throw new InvalidOperationException(LocalizedText.Get("settings.account.unknown_operation", "Unknown operation"))
        };
        Clear(); close(request);
    }
    [RelayCommand] private void Cancel() { Clear(); close(null); }
    public void Clear() { NewPassword = ""; Confirmation = ""; CurrentPassword = ""; Error = ""; }
}
