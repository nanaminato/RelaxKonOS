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
            ? string.Equals(launcher, "4A3E5E605A33842BCE055A8C4CFDC167AA6E02CA5EE062F7E1F51A402365453C", StringComparison.OrdinalIgnoreCase)
            : launcher?.ToUpperInvariant() is
                "1AD4F811BA8B75053595C856E389F47E181FF302955D7D450F2DF294C329FDE1" or
                "1CECCF4FB051B26DF5D2712B28615DE0E75CA23AD7FBC65E8D3A087FA18DF309";
        var engineKnown = source is EngineSource.Bundled or EngineSource.Installed &&
            (mode, engine?.ToUpperInvariant()) switch
            {
                (ServerInstallMode.LinuxSystem, "55D19A56595A8065949B4134A4F7D65B428962DC06D0E133132C6AE259B26A5D") => true,
                (ServerInstallMode.LinuxUser, "451CAD585D735F6DD375244CE93FFB0AD4E8D59CBE0B17B9149B61F8EB0EF936") => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    "49DE8D40FCFD25267DBF75B3A67D978D3E652D19AD8CED7ADA19C088C6003C85" or
                    "F6E919BA886AD405E25BAA677F6603B0C0F1F496F0B9B355A1E7F0C3ABC9072E") => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.p5-decoupled" : "unverified", launcherKnown, engineKnown, source);
    }
}
