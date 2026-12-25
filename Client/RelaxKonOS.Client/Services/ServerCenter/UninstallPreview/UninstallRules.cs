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
            ? string.Equals(launcher, "759BC318CF869EAE6CF4969BA7ACE6FF50A1EC4B74FFC009FA4CD86496EC1438", StringComparison.OrdinalIgnoreCase)
            : launcher?.ToUpperInvariant() is
                "CBEB25F65090C84CB9B9FF4C6C8D8ACBE6771A2C1BA262DC3DD072D593AB60F4" or
                "092627F433DAF745E3FA5EC988DA65F0A9AEFE36E2A922B02B0E9B56EBF497E0";
        var engineKnown = source is EngineSource.Bundled or EngineSource.Installed &&
            (mode, engine?.ToUpperInvariant()) switch
            {
                (ServerInstallMode.LinuxSystem, "B24D9C22E3C07292126FC61ECB203EE19CE0726E5B32A970D6FF19B6C6EA0E27") => true,
                (ServerInstallMode.LinuxUser, "8A174C41612978E33CA23F9A85C24998B104E29A6C025B1D83F6D1F27D616601") => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    "AE3D049555725101FD7799831B15C63DDA302412CAA85F704CCA098FAB354539" or
                    "12A301DB74E688EC738EB5988579ED14FC37D583BDEF3F84E702B86931DAA308") => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.p5-decoupled" : "unverified", launcherKnown, engineKnown, source);
    }
}
