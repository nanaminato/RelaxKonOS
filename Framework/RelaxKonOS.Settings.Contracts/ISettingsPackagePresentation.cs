using Avalonia.Controls;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Settings;

namespace RelaxKonOS.Settings.Contracts;

public interface ISettingsPackagePresentation : ISettingsPageContentFactory
{
    Task<string> LoadLegalTextAsync(LegalTextDocument document);
    Control CreateLegalText(string title, string text, Func<string, string> labels, Action close);
    Control CreateEnvironmentEditor(EnvironmentVariable? existing, bool windows, Func<string, string> labels,
        Func<Task<string?>> browseFolder, Action cancel, Action<EnvironmentMutation> complete);
    (Control View, IDisposable Lifetime, Func<Task<bool>> CanCancelAsync) CreateWorkspaceEnvironmentEditor(IWorkspaceEnvironmentEditorSession session,
        ISystemLanguage language, Func<string, string> labels, Action close);
    Task<Control> CreateServerHttpsAsync(IServerCertificates certificates, IAppPermissionScope permissions,
        ISystemLanguage language, Func<string, string> labels, CancellationToken cancellationToken);
    Control CreatePerformanceOptions(Func<WindowEffects> read, Action<WindowEffects> save, Action close,
        Func<string, string> labels);
    Control CreateClearData(string title, bool canClearServerData, Func<string, string> labels, Action<AppDataClearSelection?> complete);
}

public readonly record struct WindowEffects(bool ShowShadows, bool ShowWindowContents, bool ShowThumbnails);

public sealed record AppDataClearSelection(bool ClearPermissionDecisions, bool ClearServerData);
