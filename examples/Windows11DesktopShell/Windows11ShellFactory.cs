using RelaxKonOS.Shell;

namespace RelaxKonOS.Example.Windows11DesktopShell;

public sealed class Windows11ShellFactory : IDesktopShellFactory
{
    internal const string ShellId = "com.example.windows11-desktop";

    public ShellDescriptor Descriptor { get; } = new(
        ShellId, "Windows 11 Desktop (External)", "1.8.15",
        ShellSourceKind.ExternalPackage, ShellCapabilities.Desktop | ShellCapabilities.AppLauncher | ShellCapabilities.ShellOverlays,
        ShellId);

    public IDesktopShell Create() => new Windows11Shell(Descriptor);
}
