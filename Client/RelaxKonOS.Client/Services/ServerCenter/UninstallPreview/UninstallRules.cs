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
            ? string.Equals(launcher, "79970507F60638B422E6D8FFC4F116E0CE69488623502B13C84B6107F838983E", StringComparison.OrdinalIgnoreCase)
            : launcher?.ToUpperInvariant() is
                "277AD43DBD1611E4A98BFCDBA0AD55F23D6F3CD324D58D321CCF0AE2C2F17D75" or
                "CB8133A1477A6401F61F997369C3368A90B9401558313F67C8F4BC054266D8B3";
        var engineKnown = source is EngineSource.Bundled or EngineSource.Installed &&
            (mode, engine?.ToUpperInvariant()) switch
            {
                (ServerInstallMode.LinuxSystem, "13E226DE1A1B0F1254346E33BD88C5B7755267483B206334820AB8E67B595BE6") => true,
                (ServerInstallMode.LinuxUser, "3EE6FF95C4F9C70A8ACBB333285EF6F4424924C9B66D885EB754A6221C3A06EC") => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    "00786C83FA01739EDBB94280B904B6274EF80FFFF0E9AF501489985271CD914D" or
                    "1DFDDDEF8CB8C16BB95037F57B1D13F9E76A513DBABAFECB57CD997D4FC3D9AE") => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.p5-decoupled" : "unverified", launcherKnown, engineKnown, source);
    }
}
