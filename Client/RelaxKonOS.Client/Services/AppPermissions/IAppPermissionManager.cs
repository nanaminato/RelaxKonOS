using RelaxKonOS.Core.Applications;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.Client.Services.AppPermissions;

/// <summary>Host-owned persisted decision registry. Only Shell permission UI may mutate decisions.</summary>
public interface IAppPermissionManager
{
    /// <summary>Process-local invalidation counter. Never a substitute for a grant check.</summary>
    long GetRevision(AppId appId, string permissionId);
    /// <summary>Only the saved user choice, excluding policy defaults and temporary access.</summary>
    AppPermissionStatus GetUserDecision(AppId appId, string permissionId);
    AppPermissionStatus GetStatus(AppId appId, string permissionId);
    bool IsGranted(AppId appId, string permissionId);
    void SetStatus(AppId appId, string permissionId, AppPermissionStatus status);
    void SetGranted(AppId appId, string permissionId, bool granted);
    void Clear(AppId appId);
}
