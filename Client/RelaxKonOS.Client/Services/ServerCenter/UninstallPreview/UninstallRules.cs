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
            ? string.Equals(launcher, "2D2C5D704F6971835144050294A166ACB8DADACEEE232FD49CADEC0F406C001F", StringComparison.OrdinalIgnoreCase)
            : launcher?.ToUpperInvariant() is
                "9394CF7CB01D0815DF4DE73F3DC643C6FED0BDE289E83644C4B68FCD997C8B0A" or
                "5CEDC2EDE18F8820AD78B7CD67A485D1B87A4B50AD4F8A94C1D8B8738944081A";
        var engineKnown = source is EngineSource.Bundled or EngineSource.Installed &&
            (mode, engine?.ToUpperInvariant()) switch
            {
                (ServerInstallMode.LinuxSystem, "B24D9C22E3C07292126FC61ECB203EE19CE0726E5B32A970D6FF19B6C6EA0E27") => true,
                (ServerInstallMode.LinuxUser, "8A174C41612978E33CA23F9A85C24998B104E29A6C025B1D83F6D1F27D616601") => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    "F6E05AE72C0CAF178A0D4B445DED0EFCEC0C5972EC1854AB8AAD4DD3F63475CD" or
                    "61E994FDEE6FBE4F6FFEC789DCC1844CC0D99CD9612E374A336AC3CF8E75BD0B") => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.p5-decoupled" : "unverified", launcherKnown, engineKnown, source);
    }
}
