using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;

internal static class FirewallSubmissionChecks
{
    public static void Run()
    {
        FirewallObservationCapabilityChecks.RunAsync().GetAwaiter().GetResult();
        Task.Run(FirewallObservationViewChecks.RunAsync).GetAwaiter().GetResult();
        Task.Run(FirewallChangeViewChecks.RunAsync).GetAwaiter().GetResult();
        Console.WriteLine("Firewall submission checks passed.");
    }
}

internal sealed class FirewallTestPermissions : IAppPermissionScope
{
    public AppPermissionStatus GetStatus(string permissionId) => AppPermissionStatus.Granted;
    public bool IsGranted(string permissionId) => true;
    public Task<AppPermissionStatus> RequestAsync(string permissionId, CancellationToken cancellationToken = default)
        => Task.FromResult(AppPermissionStatus.Granted);
    public Task OpenSettingsAsync() => Task.CompletedTask;
}
