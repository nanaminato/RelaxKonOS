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
            ? string.Equals(launcher, "943938DB1F36E02314CAE8EA6DDDFE29C11FA0A9CCE6B3E34AD5D915C90214F0", StringComparison.OrdinalIgnoreCase)
            : launcher?.ToUpperInvariant() is
                "FFF02DC46EF6A5A90ED992631804CA1DA2EEC420B2B394B9954449C15272377F" or
                "AC398A288B758F9547D9EF900EC0FA44353ABDDFAF8F8E4BC214B39CF61DC9B0";
        var engineKnown = source is EngineSource.Bundled or EngineSource.Installed &&
            (mode, engine?.ToUpperInvariant()) switch
            {
                (ServerInstallMode.LinuxSystem, "98620A0F5B8C140116F64E5B9F98D58578573A190BE6EF2FB702538192B9D065") => true,
                (ServerInstallMode.LinuxUser, "3EE6FF95C4F9C70A8ACBB333285EF6F4424924C9B66D885EB754A6221C3A06EC") => true,
                (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser,
                    "94E23649EF5DDA8A68CF42E3CBB7EC17303E3510573647A3B365BB9F86031A60" or
                    "A3F8DD364365D533A048FC834685DCE02016A8895359B56B98C3F602BFFF0E33") => true,
                _ => false
            };
        return new(launcherKnown && engineKnown ? "uninstall.ec484db89" : "unverified", launcherKnown, engineKnown, source);
    }
}
