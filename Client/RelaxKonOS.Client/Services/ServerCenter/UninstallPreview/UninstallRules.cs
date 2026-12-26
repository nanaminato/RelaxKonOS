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
                (ServerInstallMode.LinuxSystem, "099C91ADF2796BBF5B85512D405B9AF00AA8F26F225BAB2040F66797E20E5FB7") => true,
                (ServerInstallMode.LinuxUser, "8597783DF2E63C2E5C26315A9C742B25AB4688BD4396C1425AE0200C4A8CEEAA") => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    "317E00AD1FEEDB9A2AB0FD5EF1E4E2D9B284014E2FD6F97455CBEDAE40AFC247" or
                    "6E78AA90D8CB9A3FE57E9F0CCCA0292E12316389BEF1C7BBE010D1F05E3B624F") => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.p5-decoupled" : "unverified", launcherKnown, engineKnown, source);
    }
}
