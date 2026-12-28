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
            ? string.Equals(launcher, "13EEA8441FE918DCFB8F55B311B1EEB301B871F5DD1A0A3DC758DD7F59F83254", StringComparison.OrdinalIgnoreCase)
            : launcher?.ToUpperInvariant() is
                "CC3918997C9636BC67DFD69CB094CAE0000D05DBDF74D827D07C33F1DC795E85" or
                "8D9D572FBE38EB82434307A52437330FD3162D41B1D9D919CC61442AD522CDB3";
        var engineKnown = source is EngineSource.Bundled or EngineSource.Installed &&
            (mode, engine?.ToUpperInvariant()) switch
            {
                (ServerInstallMode.LinuxSystem, "08FC0FCF0B0C62D51D95A41EC1DAF494D098DF5449704C3A50808E91C76C6B9E") => true,
                (ServerInstallMode.LinuxUser, "690F74D27DC46E35ACD15BC9CCD1FD7DA3C407D96EE9DCCA65B87004C8D2FB4E") => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    "1DCB224057839F6955F6738D63A5B942005CB1EF3B7A4BE7BF6B1E7FF4C06EB0" or
                    "1DFB60AD94A8BE516699E269B363591EB02B341A1B1698B04D393727C2950514") => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.p5-decoupled" : "unverified", launcherKnown, engineKnown, source);
    }
}
