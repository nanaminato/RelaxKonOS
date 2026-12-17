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
                (ServerInstallMode.LinuxSystem, "CC9790CF36AA18EF717E17C3CFCDFBFCE9A12EB47C66E64C8077ABEDEF0C6A07") => true,
                (ServerInstallMode.LinuxUser, "3EE6FF95C4F9C70A8ACBB333285EF6F4424924C9B66D885EB754A6221C3A06EC") => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    "2609141B7A14B63812BBAA2E8C89A517E038A3FA6AF23C684BF4789C3B883F3A" or
                    "C7711D42C1D8AA001D35AFE6F41C19689942A45349890F8748F9DF3D3A74E02D") => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.p5-decoupled" : "unverified", launcherKnown, engineKnown, source);
    }
}
