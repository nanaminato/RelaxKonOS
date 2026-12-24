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
                "60D11C73E2115CB0E41809B30798F2AAEE6188C81D01B487FBAC585A695CC130" or
                "F9700D12CAFEA34D51EEF2B908099ADB0A7A06D73A6E075865A46BEC3AA474C4";
        var engineKnown = source is EngineSource.Bundled or EngineSource.Installed &&
            (mode, engine?.ToUpperInvariant()) switch
            {
                (ServerInstallMode.LinuxSystem, "76ABF43891DB90335834CBFC515E931A769779CCF82B791EECA96C05663C3058") => true,
                (ServerInstallMode.LinuxUser, "E0B3519B33872649DCE3F56607F9EB2601A9EC1105ABC07A751B2C3225791F28") => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    "2CA4F364BF827DA6E4AC57E40F42574EF84673E0084ADBBFD47BBCE5275BD9DB" or
                    "6FC2251E55D2561F60A7AA44F46C53AC7C7DC320E192BD9E1A2100A5A0983D72") => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.p5-decoupled" : "unverified", launcherKnown, engineKnown, source);
    }
}
