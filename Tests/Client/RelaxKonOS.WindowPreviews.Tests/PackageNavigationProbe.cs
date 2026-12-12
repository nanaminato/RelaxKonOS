using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;

internal sealed class PackageNavigationProbe(IAppPermissionRequestService permissions) : IAppActivationService, IAppPermissionRequestService
{
    public AppActivationRequest? Request;
    public AppId? SettingsApp;
    public bool Accept;
    public AppActivationResult Activate(AppActivationRequest request)
    {
        Request = request;
        return new(Accept ? AppActivationStatus.Activated : AppActivationStatus.Unavailable);
    }
    public bool FailSettings;
    public Task OpenSettingsAsync(AppId appId)
    {
        SettingsApp = appId;
        return FailSettings ? Task.FromException(new InvalidOperationException()) : Task.CompletedTask;
    }
    public AppPermissionStatus GetStatus(AppId appId, string permissionId) => permissions.GetStatus(appId, permissionId);
    public Task<AppPermissionStatus> RequestAsync(AppId appId, string permissionId, CancellationToken token) =>
        permissions.RequestAsync(appId, permissionId, token);
    public Task RequestUndecidedAsync(AppId appId, CancellationToken token) => permissions.RequestUndecidedAsync(appId, token);
}
