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
            ? string.Equals(launcher, "025FFC3B84A9DDACB02D4643F637CB82B77AB5ECBE0714580B05B3A016E3D4C2", StringComparison.OrdinalIgnoreCase)
            : launcher?.ToUpperInvariant() is
                "CBEB25F65090C84CB9B9FF4C6C8D8ACBE6771A2C1BA262DC3DD072D593AB60F4" or
                "092627F433DAF745E3FA5EC988DA65F0A9AEFE36E2A922B02B0E9B56EBF497E0";
        var engineKnown = source is EngineSource.Bundled or EngineSource.Installed &&
            (mode, engine?.ToUpperInvariant()) switch
            {
                (ServerInstallMode.LinuxSystem, "4DD4C3CE20D88AF334BE06B3A1E11041D0D228BA947573168AC7292D98F5E0C1") => true,
                (ServerInstallMode.LinuxUser, "96F690FBBAE8231C44D512E6904FFD15E4820D02906265962BE657A88086CD73") => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    "4F918168669B1D9DD31584AD5A5213C696200C106678F1855C453747926ADACD" or
                    "82E61A6611DBC85EB20FE5658B1E791E8EED7E05F292724BD375FB49B9F87682") => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.p5-decoupled" : "unverified", launcherKnown, engineKnown, source);
    }
}
