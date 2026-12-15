using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.Settings.Contracts;

public interface ISettingsPageContentFactory
{
    ISettingsHomePageContent CreateHome(IReadOnlyList<SettingsPageModel> pages,
        Func<IReadOnlyList<string>> pinnedRoutes, Action<string, bool> setPinned, Func<string, string> labels);
    ISettingsDefaultAppsContent CreateDefaultApps(Action save, Func<string, string> labels);
    ISettingsAboutContent CreateAbout(Func<string, string> labels);
    ISettingsPersonalizationEditor CreatePersonalization(ISettingsPersonalizationSource source,
        ISystemLanguage language, Func<string, string, string> localize, Action save);
    ISettingsDevicePageContent CreateAccessibility(IAccessibilityPreferences preferences, Func<string, string, string> localize);
    ISettingsDevicePageContent CreateDailySettings(IDailySettingsPreferences preferences,
        IDailySettingsPreferences? sshPreferences, Func<string, string, string> localize);
    ISettingsAppPermissionEditor CreateAppPermissions(string appId, Func<string> appName,
        ISystemLanguage language, Func<string, string> labels, IReadOnlyList<SettingsPermissionGroup> groups, Action<bool> complete);
    ISettingsInstalledAppsEditor CreateInstalledApps(ISettingsInstalledAppsSource source,
        ISystemLanguage language, Func<string, string, string> localize);
    ISettingsTimeLanguageEditor CreateTimeLanguage(ISettingsTimeLanguageSource source,
        ISystemLanguage language, Func<string, string, string> localize, Action save, IHostTimeEditor hostTime);
    ISettingsNetworkEditor CreateNetwork(ISettingsSessionOverview source, ISystemLanguage language,
        Func<string, string, string> localize, IHostNetworkEditor hostNetwork, IOutboundProxyEditor outboundProxy);
    ISettingsSystemEditor CreateSystem(ISettingsSessionOverview source, ISystemLanguage language,
        Func<string, string, string> localize, IHostIdentityEditor hostIdentity);
}

public interface ISettingsHomePageContent
{
    void RefreshPinnedRoutes();
    void RefreshLanguage();
}

public interface ISettingsDefaultAppsContent
{
    void SetApplications(IReadOnlyList<SettingsApplicationOption> applications);
    void SetMappings(IEnumerable<DefaultAppMappingDto>? mappings);
    IReadOnlyList<DefaultAppMappingDto> ToMappings();
    void RefreshLanguage();
}

public interface ISettingsAboutContent
{
    string LicenseName { get; }
    LegalTextDocument ProjectLicense { get; }
    LegalTextDocument ThirdPartyNotices { get; }
    Func<Uri, Task>? RequestOpenUriAsync { get; set; }
    Func<string, Task>? RequestCopyTextAsync { get; set; }
    Func<LegalTextDocument, Task>? RequestLegalDocumentAsync { get; set; }
    void RefreshLanguage();
}

public sealed record SettingsApplicationOption(
    string Id,
    string DisplayName,
    IReadOnlyList<string> SupportedFileExtensions,
    IReadOnlyList<string> SupportedUriSchemes,
    bool SupportsTextFiles);
