using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

/// <summary>
/// Routes component management to the installed Component Center or starts package recovery.
/// </summary>
public static class ComponentCenterEntry
{
    private static readonly Uri Recovery = RelaxKonOsActivationUris.LaunchApplication(new AppId("relaxkonos.appinstaller"));

    public static AppActivationResult OpenManagement(Uri target, Func<Uri, AppActivationResult> activate)
    {
        var result = activate(target);
        return result.Status == AppActivationStatus.RouteNotFound ? activate(Recovery) : result;
    }
}
