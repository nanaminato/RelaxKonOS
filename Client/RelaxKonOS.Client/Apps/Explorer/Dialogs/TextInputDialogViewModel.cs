using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Client.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RelaxKonOS.Client.Apps.Explorer.Dialogs;

/// <summary>文本输入对话框 VM。Confirm 用 <see cref="Confirm"/> 回调返回输入文本；Cancel 返回 null。
/// 用于：新建文件夹（输入名称）、重命名（输入新名称）、复制/移动（输入目标路径）。</summary>
public partial class TextInputDialogViewModel : ObservableObject
{
    private readonly Action<string?> _confirm;
    private readonly Func<string, string?>? _validate;

    public TextInputDialogViewModel(string prompt, string defaultValue, Action<string?> confirm,
        string? confirmLabel = null, Func<string, string?>? validate = null)
    {
        _confirm = confirm;
        _validate = validate;
        Prompt = prompt;
        _input = defaultValue;
        ConfirmLabel = confirmLabel ?? LocalizedText.Get("common.ok");
    }

    public bool SelectFileStem { get; private init; }

    public static TextInputDialogViewModel ForRename(FileSystemEntryDto entry, Action<string?> confirm) =>
        new(LocalizedText.Get("explorer.rename_prompt"), entry.Name, confirm, LocalizedText.Get("common.rename"),
            name => ExplorerPath.IsValidName(name, entry.Path) ? null : LocalizedText.Get("explorer.status.file_name_invalid"))
        {
            SelectFileStem = entry.Type == FileSystemEntryType.File
        };

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private string _input = string.Empty;
    [ObservableProperty] private string? _errorMessage;
    public string Prompt { get; }
    public string ConfirmLabel { get; }

    partial void OnInputChanged(string value) => ErrorMessage = null;

    private bool CanConfirm => !string.IsNullOrWhiteSpace(Input);

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        if (!CanConfirm) return;
        ErrorMessage = _validate?.Invoke(Input);
        if (string.IsNullOrEmpty(ErrorMessage)) _confirm(Input);
    }

    [RelayCommand]
    private void Cancel() => _confirm(null);
}
