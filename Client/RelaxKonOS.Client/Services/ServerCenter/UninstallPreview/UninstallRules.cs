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
                (ServerInstallMode.LinuxSystem, "9B8765FA9A18C351BBF71DCEB88A58456BFD8C5DCC1BFE778453FEB48FAAC4D1") => true,
                (ServerInstallMode.LinuxUser, "684DCA919C8B856821C11B33915C8B9AC9BF993E07D443FE334F47CCFF7BDE8C") => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    "5F909BBFCD80CE13128F68450F299B538CDB916D3962E2BD6DEBE68294F03D44" or
                    "16B77283EFA749834EB2B10B2AAC964BB53FE484C5263C428B2BC10B73B91849") => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.p5-decoupled" : "unverified", launcherKnown, engineKnown, source);
    }
}
