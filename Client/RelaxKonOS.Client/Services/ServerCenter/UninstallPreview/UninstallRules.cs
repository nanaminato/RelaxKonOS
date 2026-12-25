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
            ? string.Equals(launcher, "F4B064E6B0AA4BB17D1DA565A772D017119C6A04AC4B2891531212AB00E8DBDE", StringComparison.OrdinalIgnoreCase)
            : launcher?.ToUpperInvariant() is
                "F4FAC6858DF86A9F43B128D6BDF853AFFB7383E52588B26BDDF5378F3E0DB6FF" or
                "299C930BC1EA60689E030F3413868479C5112C3A6F184B16F8FA95F6F958255F";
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
