using Avalonia.Controls;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Settings;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

public sealed class SettingsPackagePresentation : ISettingsPackagePresentation
{
    public ISettingsHomePageContent CreateHome(IReadOnlyList<SettingsPageModel> pages,
        Func<IReadOnlyList<string>> pinnedRoutes, Action<string, bool> setPinned, Func<string, string> labels) =>
        new SettingsHomePageContent(pages, pinnedRoutes, setPinned, labels);

    public ISettingsDefaultAppsContent CreateDefaultApps(Action save, Func<string, string> labels) =>
        new DefaultAppsPageContent(save, labels);

    public ISettingsAboutContent CreateAbout(Func<string, string> labels) => new AboutPageContent(labels);

    public ISettingsPersonalizationEditor CreatePersonalization(ISettingsPersonalizationSource source,
        ISystemLanguage language, Func<string, string, string> localize, Action save) =>
        new PersonalizationEditor(source, language, localize, save);

    public ISettingsDevicePageContent CreateAccessibility(IAccessibilityPreferences preferences, Func<string, string, string> localize) =>
        new AccessibilityPageContent(preferences, localize);

    public ISettingsDevicePageContent CreateDailySettings(IDailySettingsPreferences preferences,
        IDailySettingsPreferences? sshPreferences, Func<string, string, string> localize) =>
        new DailySettingsPageContent(preferences, sshPreferences, localize);

    public ISettingsAppPermissionEditor CreateAppPermissions(string appId, Func<string> appName,
        ISystemLanguage language, Func<string, string> labels, IReadOnlyList<SettingsPermissionGroup> groups, Action<bool> complete) =>
        new AppPermissionEditor(appId, appName, language, labels, groups, complete);

    public ISettingsInstalledAppsEditor CreateInstalledApps(ISettingsInstalledAppsSource source,
        ISystemLanguage language, Func<string, string, string> localize) => new InstalledAppsEditor(source, language, localize);

    public ISettingsTimeLanguageEditor CreateTimeLanguage(ISettingsTimeLanguageSource source,
        ISystemLanguage language, Func<string, string, string> localize, Action save, IHostTimeEditor hostTime) =>
        new TimeLanguageEditor(source, language, localize, save, hostTime);

    public ISettingsNetworkEditor CreateNetwork(ISettingsSessionOverview source, ISystemLanguage language,
        Func<string, string, string> localize, IHostNetworkEditor hostNetwork, IOutboundProxyEditor outboundProxy) =>
        new NetworkOverviewEditor(source, language, localize, hostNetwork, outboundProxy);

    public ISettingsSystemEditor CreateSystem(ISettingsSessionOverview source, ISystemLanguage language,
        Func<string, string, string> localize, IHostIdentityEditor hostIdentity) =>
        new SystemOverviewEditor(source, language, localize, hostIdentity);

    public async Task<string> LoadLegalTextAsync(LegalTextDocument document)
    {
        await using var stream = typeof(SettingsPackagePresentation).Assembly.GetManifestResourceStream(document.AssetPath)
            ?? throw new InvalidDataException($"Missing Settings legal resource '{document.AssetPath}'.");
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    public Control CreateLegalText(string title, string text, Func<string, string> labels, Action close) =>
        new LegalTextDialogView { DataContext = new LegalTextDialogViewModel(title, text, labels, close) };

    public Control CreateEnvironmentEditor(EnvironmentVariable? existing, bool windows, Func<string, string> labels,
        Func<Task<string?>> browseFolder, Action cancel, Action<EnvironmentMutation> complete) =>
        EnvironmentVariableEditor.Create(existing, windows, labels, browseFolder, cancel, complete);

    public (Control View, IDisposable Lifetime, Func<Task<bool>> CanCancelAsync) CreateWorkspaceEnvironmentEditor(IWorkspaceEnvironmentEditorSession session,
        ISystemLanguage language, Func<string, string> labels, Action close)
    {
        var editor = new WorkspaceEnvironmentEditorViewModel(session, language, labels) { RequestClose = close };
        var view = new WorkspaceEnvironmentEditorView { DataContext = editor };
        _ = editor.ReloadCommand.ExecuteAsync(null);
        return (view, editor, editor.CanCancelAsync);
    }

    public Control CreatePerformanceOptions(Func<WindowEffects> read, Action<WindowEffects> save, Action close,
        Func<string, string> labels) =>
        new PerformanceOptionsDialogView { DataContext = new PerformanceOptionsDialogViewModel(read, save, close, labels) };

    public async Task<Control> CreateServerHttpsAsync(IServerCertificates certificates, IAppPermissionScope permissions,
        ISystemLanguage language, Func<string, string> labels, CancellationToken cancellationToken)
    {
        var editor = new ServerHttpsViewModel(certificates, permissions, labels, cancellationToken);
        await editor.StartAsync();
        return new ServerHttpsDialogView { DataContext = editor, Language = language };
    }

    public Control CreateClearData(string title, bool canClearServerData, Func<string, string> labels, Action<AppDataClearSelection?> complete) =>
        new AppDataClearDialogView { DataContext = new AppDataClearDialogViewModel(title, canClearServerData, labels, complete) };
}
