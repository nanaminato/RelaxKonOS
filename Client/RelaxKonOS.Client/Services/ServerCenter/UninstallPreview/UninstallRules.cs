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
                (ServerInstallMode.LinuxSystem, "0F41DA913765D29CDBB931B066F8FF811ACDD2F616F3FF72F09A0992961A1743") => true,
                (ServerInstallMode.LinuxUser, "684DCA919C8B856821C11B33915C8B9AC9BF993E07D443FE334F47CCFF7BDE8C") => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    "240F9A796AD8805D0EB34DD7E01A9DDEB353FFCE1B3C233A07B65EC5C73F9FB2" or
                    "8AC30F5EA3CD5B06FBF78840F8BF95EBE1ED39F448DAB6DAC364A8CF65B47B98") => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.p5-decoupled" : "unverified", launcherKnown, engineKnown, source);
    }
}
