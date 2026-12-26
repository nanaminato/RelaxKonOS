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
                (ServerInstallMode.LinuxSystem, "6ECF40B651A101D55B3022835DB7A3E0370ED37A3BAE841828EC250736E82C5A") => true,
                (ServerInstallMode.LinuxUser, "8597783DF2E63C2E5C26315A9C742B25AB4688BD4396C1425AE0200C4A8CEEAA") => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    "F7D02FCB70FF1E75AE54CBE705F3A7920D7937399431511DA31468F227841BD3" or
                    "9A4ED077F0321D7C249ED6E2BBE142A0B81F1AA9B639A0BA3B6093D9C503AAC9") => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.p5-decoupled" : "unverified", launcherKnown, engineKnown, source);
    }
}
