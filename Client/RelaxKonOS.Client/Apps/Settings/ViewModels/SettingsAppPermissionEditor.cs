using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

internal static class SettingsAppPermissionEditor
{
    public static ISettingsAppPermissionEditor Create(ApplicationInfo app, IAppPermissionManager permissions,
        LocalizationService localization, ISettingsPageContentFactory pages, Action<bool> complete)
    {
        var groups = app.Permissions
            .Select(AppPermissions.Find)
            .OfType<AppPermissionDefinition>()
            .GroupBy(AppPermissions.GetCategory, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new SettingsPermissionGroup(
                () => PermissionText.Category(group.Key),
                group.OrderBy(permission => PermissionText.DisplayName(permission), StringComparer.Ordinal)
                    .Select(permission => new SettingsPermissionChoice(
                        permission.Id,
                        permissions.GetStatus(app.Id, permission.Id) == AppPermissionStatus.Granted,
                        () => PermissionText.DisplayName(permission),
                        () => PermissionText.Description(permission),
                        granted => permissions.SetStatus(app.Id, permission.Id,
                            granted ? AppPermissionStatus.Granted : AppPermissionStatus.Denied)))
                    .ToArray()))
            .ToArray();

        return pages.CreateAppPermissions(app.Id.Value,
            () => localization.Get($"application.{app.Id.Value}.display_name",
                app.GetLocalizedMetadata(localization.CurrentLanguage).DisplayName),
            localization, key => localization.Get(key, key), groups, complete);
    }
}
