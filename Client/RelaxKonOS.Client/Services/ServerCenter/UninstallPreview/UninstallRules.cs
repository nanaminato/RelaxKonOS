using RelaxKonOS.Protocol.ServerCenter;

namespace RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;

internal enum PreviewEntry { RemoteSsh, LocalWindows }
internal enum EngineSource { Unknown, Bundled, Installed }
internal sealed record UninstallRules(string Id, bool LauncherKnown, bool EngineKnown, EngineSource Source)
{
    public bool Known => LauncherKnown && EngineKnown;

    // Exact SHA-256 of the selected artifacts. A matching filename or version string is insufficient.
    internal static UninstallRules Resolve(PreviewEntry entry, ServerInstallMode mode, string? launcher,
        string? engine, EngineSource source)
    {
        var linux = mode is ServerInstallMode.LinuxSystem or ServerInstallMode.LinuxUser;
        if (!Enum.IsDefined(entry) || !Enum.IsDefined(mode) || linux && entry == PreviewEntry.LocalWindows)
            return new("unsupported", false, false, EngineSource.Unknown);
        var launcherKnown = linux
            ? string.Equals(launcher, UninstallRuleDigests.LinuxLauncher, StringComparison.OrdinalIgnoreCase)
            : launcher?.ToUpperInvariant() is
                UninstallRuleDigests.WindowsLauncherLf or
                UninstallRuleDigests.WindowsLauncherCrLf;
        var engineKnown = source is EngineSource.Bundled or EngineSource.Installed &&
            (mode, engine?.ToUpperInvariant()) switch
            {
                (ServerInstallMode.LinuxSystem, UninstallRuleDigests.LinuxSystemEngine) => true,
                (ServerInstallMode.LinuxUser, UninstallRuleDigests.LinuxUserEngine) => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    UninstallRuleDigests.WindowsEngineLf or
                    UninstallRuleDigests.WindowsEngineCrLf) => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.p5-decoupled" : "unverified", launcherKnown, engineKnown, source);
    }
}
