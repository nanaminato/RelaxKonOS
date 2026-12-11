namespace RelaxKonOS.Protocol.Developer;

public static class DesktopSharedAssemblies
{
    public static bool IsShared(string name) =>
        name.Equals("Avalonia", StringComparison.Ordinal)
        || (name.StartsWith("Avalonia.", StringComparison.Ordinal) && name != "Avalonia.Controls.WebView")
        || Shared.Contains(name);

    private static readonly HashSet<string> Shared = new(StringComparer.OrdinalIgnoreCase)
    {
        "RelaxKonOS.App.SDK", "RelaxKonOS.Core", "RelaxKonOS.WindowManager", "RelaxKonOS.UI",
        "RelaxKonOS.Protocol", "RelaxKonOS.Shell", "AvaloniaEdit", "RelaxKonOS.Settings.Contracts",
    };
}
