using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer.Dialogs;

/// <summary>Presentation and Linux POSIX-permission editing for the file properties dialog.</summary>
public sealed partial class FilePropertiesDialogViewModel : ObservableObject
{
    private readonly Action _close;
    private readonly Func<int, bool, Task<FilePropertiesDto>>? _saveUnixPermissions;
    private readonly Func<string, string, bool, Task<FilePropertiesDto>>? _saveUnixOwnership;
    private bool _initializingPermissions;
    private bool _synchronizingPermissionOctalInput;
    private int _specialPermissionBits;
    private bool _keepOwnershipDraft;
    private bool _keepPermissionDraft;

    public FilePropertiesDialogViewModel(
        FilePropertiesDto properties,
        Func<int, bool, Task<FilePropertiesDto>>? saveUnixPermissions,
        Action close,
        Func<string, string, bool, Task<FilePropertiesDto>>? saveUnixOwnership)
    {
        _close = close;
        _saveUnixPermissions = saveUnixPermissions;
        _saveUnixOwnership = saveUnixOwnership;
        Properties = properties;
    }

    [ObservableProperty] private FilePropertiesDto _properties = null!;
    [ObservableProperty] private bool _recursivePermissions;
    [ObservableProperty] private string _ownershipOwner = string.Empty;
    [ObservableProperty] private string _ownershipGroup = string.Empty;
    [ObservableProperty] private bool _recursiveOwnership;
    [ObservableProperty] private bool _isSavingOwnership;
    [ObservableProperty] private string _ownershipStatus = string.Empty;
    public bool HasUnixOwnership => Properties.UnixOwnerId is not null;
    public bool SupportsOwnershipEdit => HasUnixOwnership && _saveUnixOwnership is not null;
    public bool CanEditOwnership => SupportsOwnershipEdit && !IsBusy;

    public bool IsBusy => IsSavingPermissions || IsSavingOwnership;
    public bool HasChanges => PermissionsChanged || OwnershipChanged;
    private bool PermissionsChanged => CanEditPermissions &&
        (HasPermissionOctalError || CurrentUnixMode != Properties.UnixMode || IsDirectory && RecursivePermissions);
    private bool OwnershipChanged => HasUnixOwnership && _saveUnixOwnership is not null &&
        (OwnershipOwner.Trim() != OwnerId || OwnershipGroup.Trim() != GroupId || IsDirectory && RecursiveOwnership);
    private string OwnerId => Properties.UnixOwnerId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    private string GroupId => Properties.UnixGroupId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    private bool CanSaveOwnership() => CanEditOwnership && OwnershipChanged;

    [RelayCommand(CanExecute = nameof(CanSaveOwnership))]
    private async Task SaveOwnershipAsync()
    {
        if (_saveUnixOwnership is null || !CanSaveOwnership()) return;
        if (string.IsNullOrWhiteSpace(OwnershipOwner) || string.IsNullOrWhiteSpace(OwnershipGroup))
        { OwnershipStatus = LocalizedText.Get("explorer.ownership.required"); return; }
        IsSavingOwnership = true;
        OwnershipStatus = LocalizedText.Get("explorer.ownership.saving");
        try
        {
            var result = await _saveUnixOwnership(OwnershipOwner.Trim(), OwnershipGroup.Trim(), IsDirectory && RecursiveOwnership);
            _keepPermissionDraft = PermissionsChanged;
            try { Properties = result; }
            finally { _keepPermissionDraft = false; }
            InitializeOwnership();
            RecursiveOwnership = false;
            OwnershipStatus = LocalizedText.Get("explorer.ownership.saved");
        }
        catch (OperationCanceledException) { OwnershipStatus = LocalizedText.Get("explorer.status.elevation_required"); }
        catch (Exception ex) { OwnershipStatus = LocalizedText.Format("explorer.ownership.save_failed", ex.Message); }
        finally { IsSavingOwnership = false; }
    }
    public bool IsDirectory => Properties.Type == FileSystemEntryType.Directory;
    [ObservableProperty] private bool _ownerRead;
    [ObservableProperty] private bool _ownerWrite;
    [ObservableProperty] private bool _ownerExecute;
    [ObservableProperty] private bool _groupRead;
    [ObservableProperty] private bool _groupWrite;
    [ObservableProperty] private bool _groupExecute;
    [ObservableProperty] private bool _othersRead;
    [ObservableProperty] private bool _othersWrite;
    [ObservableProperty] private bool _othersExecute;
    [ObservableProperty] private bool _isSavingPermissions;
    [ObservableProperty] private string _permissionOctalInput = string.Empty;
    [ObservableProperty] private string? _permissionOctalError;
    [ObservableProperty] private string _permissionStatus = string.Empty;

    public string TypeText => LocalizedText.Get(Properties.Type switch
    {
        FileSystemEntryType.Drive => "explorer.entry_type.drive",
        FileSystemEntryType.Directory => "explorer.entry_type.directory",
        _ => "explorer.entry_type.file"
    });

    public string SizeText => Properties.Size is { } size ? LocalizedText.Format("explorer.properties.size_bytes", size) : "—";
    public bool CanEditPermissions => Properties.UnixMode is not null && _saveUnixPermissions is not null;
    public bool HasValidPermissionOctal => PermissionOctalError is null;
    public bool HasPermissionOctalError => PermissionOctalError is not null;

    partial void OnPropertiesChanged(FilePropertiesDto value)
    {
        OnPropertyChanged(nameof(TypeText));
        OnPropertyChanged(nameof(SupportsOwnershipEdit));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(IsDirectory));
        OnPropertyChanged(nameof(CanEditOwnership));
        OnPropertyChanged(nameof(HasUnixOwnership));
        if (!_keepOwnershipDraft) InitializeOwnership();
        if (!_keepPermissionDraft) InitializePermissions();
        NotifyEditors();
    }

    private void InitializeOwnership()
    {
        OwnershipOwner = OwnerId;
        OwnershipGroup = GroupId;
    }

    partial void OnOwnershipOwnerChanged(string value) => OwnershipEdited();
    partial void OnOwnershipGroupChanged(string value) => OwnershipEdited();
    partial void OnRecursiveOwnershipChanged(bool value) => OwnershipEdited();

    private void OwnershipEdited()
    {
        OwnershipStatus = string.Empty;
        SaveOwnershipCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasChanges));
    }

    partial void OnIsSavingPermissionsChanged(bool value) => NotifyEditors();
    partial void OnIsSavingOwnershipChanged(bool value) => NotifyEditors();

    private void NotifyEditors()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(CanEditOwnership));
        SaveOwnershipCommand.NotifyCanExecuteChanged();
        SavePermissionsCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
    }

    partial void OnRecursivePermissionsChanged(bool value) => PermissionEdited();

    private void PermissionEdited()
    {
        PermissionStatus = PermissionsChanged && HasValidPermissionOctal
            ? LocalizedText.Get("explorer.permissions.unsaved_changes") : string.Empty;
        OnPropertyChanged(nameof(HasChanges));
        SavePermissionsCommand.NotifyCanExecuteChanged();
    }

    partial void OnPermissionOctalInputChanged(string value)
    {
        if (_synchronizingPermissionOctalInput)
            return;

        if (!TryParseUnixMode(value, out var mode))
        {
            PermissionOctalError = LocalizedText.Get("explorer.permissions.invalid_octal");
            PermissionEdited();
            return;
        }

        _initializingPermissions = true;
        ApplyUnixMode(mode);
        _initializingPermissions = false;
        PermissionOctalError = null;
        PermissionEdited();
    }

    partial void OnPermissionOctalErrorChanged(string? value)
    {
        OnPropertyChanged(nameof(HasValidPermissionOctal));
        OnPropertyChanged(nameof(HasPermissionOctalError));
        SavePermissionsCommand.NotifyCanExecuteChanged();
    }

    partial void OnOwnerReadChanged(bool value) => OnPermissionsChanged();
    partial void OnOwnerWriteChanged(bool value) => OnPermissionsChanged();
    partial void OnOwnerExecuteChanged(bool value) => OnPermissionsChanged();
    partial void OnGroupReadChanged(bool value) => OnPermissionsChanged();
    partial void OnGroupWriteChanged(bool value) => OnPermissionsChanged();
    partial void OnGroupExecuteChanged(bool value) => OnPermissionsChanged();
    partial void OnOthersReadChanged(bool value) => OnPermissionsChanged();
    partial void OnOthersWriteChanged(bool value) => OnPermissionsChanged();
    partial void OnOthersExecuteChanged(bool value) => OnPermissionsChanged();

    [RelayCommand(CanExecute = nameof(CanSavePermissions))]
    private async Task SavePermissionsAsync()
    {
        if (_saveUnixPermissions is null || !CanSavePermissions())
            return;

        IsSavingPermissions = true;
        PermissionStatus = LocalizedText.Get("explorer.permissions.saving");
        try
        {
            var result = await _saveUnixPermissions(CurrentUnixMode, IsDirectory && RecursivePermissions);
            _keepOwnershipDraft = OwnershipChanged;
            try { Properties = result; }
            finally { _keepOwnershipDraft = false; }
            RecursivePermissions = false;
            PermissionStatus = LocalizedText.Format("explorer.permissions.saved", PermissionOctalInput);
        }
        catch (OperationCanceledException)
        {
            PermissionStatus = LocalizedText.Get("explorer.status.elevation_required");
        }
        catch (Exception ex)
        {
            PermissionStatus = LocalizedText.Format("explorer.permissions.save_failed", ex.Message);
        }
        finally
        {
            IsSavingPermissions = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close()
    {
        if (CanClose()) _close();
    }

    private bool CanClose() => !IsBusy;
    private bool CanSavePermissions() => PermissionsChanged && HasValidPermissionOctal && !IsBusy;

    private void InitializePermissions()
    {
        _initializingPermissions = true;
        ApplyUnixMode(Properties.UnixMode ?? 0);
        _initializingPermissions = false;
        PermissionOctalError = null;
        SynchronizePermissionOctalInput();
        OnPropertyChanged(nameof(CanEditPermissions));
        SavePermissionsCommand.NotifyCanExecuteChanged();
    }

    private void OnPermissionsChanged()
    {
        if (_initializingPermissions)
            return;

        PermissionOctalError = null;
        SynchronizePermissionOctalInput();
        PermissionEdited();
    }

    private void ApplyUnixMode(int mode)
    {
        _specialPermissionBits = mode & ~0x1FF;
        OwnerRead = HasMode(mode, 0x100);
        OwnerWrite = HasMode(mode, 0x80);
        OwnerExecute = HasMode(mode, 0x40);
        GroupRead = HasMode(mode, 0x20);
        GroupWrite = HasMode(mode, 0x10);
        GroupExecute = HasMode(mode, 0x8);
        OthersRead = HasMode(mode, 0x4);
        OthersWrite = HasMode(mode, 0x2);
        OthersExecute = HasMode(mode, 0x1);
    }

    private void SynchronizePermissionOctalInput()
    {
        _synchronizingPermissionOctalInput = true;
        PermissionOctalInput = FormatUnixMode(CurrentUnixMode);
        _synchronizingPermissionOctalInput = false;
    }

    private static bool TryParseUnixMode(string value, out int mode)
    {
        mode = 0;
        if (value.Length is < 3 or > 4 || value.Any(c => c is < '0' or > '7'))
            return false;

        mode = Convert.ToInt32(value, 8);
        return true;
    }

    private static string FormatUnixMode(int mode) => Convert.ToString(mode, 8).PadLeft(4, '0');

    private int CurrentUnixMode => _specialPermissionBits |
        (OwnerRead ? 0x100 : 0) | (OwnerWrite ? 0x80 : 0) | (OwnerExecute ? 0x40 : 0) |
        (GroupRead ? 0x20 : 0) | (GroupWrite ? 0x10 : 0) | (GroupExecute ? 0x8 : 0) |
        (OthersRead ? 0x4 : 0) | (OthersWrite ? 0x2 : 0) | (OthersExecute ? 0x1 : 0);

    private static bool HasMode(int mode, int flag) => (mode & flag) != 0;
}
