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
                "CC3918997C9636BC67DFD69CB094CAE0000D05DBDF74D827D07C33F1DC795E85" or
                "8D9D572FBE38EB82434307A52437330FD3162D41B1D9D919CC61442AD522CDB3";
        var engineKnown = source is EngineSource.Bundled or EngineSource.Installed &&
            (mode, engine?.ToUpperInvariant()) switch
            {
                (ServerInstallMode.LinuxSystem, "260F4D9DB04F004E1CBBD229FFE3119F216F088F71488C6F427455B7C7CC2681") => true,
                (ServerInstallMode.LinuxUser, "690F74D27DC46E35ACD15BC9CCD1FD7DA3C407D96EE9DCCA65B87004C8D2FB4E") => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    "7046ADCF1A72154029A25EE293249E629A62084E69CC5B28CD3FAF254CF31D88" or
                    "4A391D359B035D675181116EF6F7B94CCF728603CAC56FDE585A61654A6E8F0C") => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.p5-decoupled" : "unverified", launcherKnown, engineKnown, source);
    }
}
