using System.Diagnostics;
using RelaxKonOS.PrivilegedHelper;

internal static class TailscaleQuiescenceChecks
{
    internal static async Task RunAsync()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
        { Console.WriteLine("SKIP Tailscale CLI quiescence probe: unsupported test platform."); return; }
        var path = Path.Combine(AppContext.BaseDirectory, "QuiescenceProbe",
            OperatingSystem.IsWindows() ? "tailscale.exe" : "tailscale");
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { "--quiescence-probe" }
        };
        using var child = Process.Start(start) ?? throw new Exception("Quiescence probe failed to start");
        var timeout = TimeSpan.FromSeconds(10);
        try
        {
            if (await child.StandardOutput.ReadLineAsync().WaitAsync(timeout) != "quiescence-ready" ||
                child.HasExited || !string.Equals(child.ProcessName, "tailscale", StringComparison.OrdinalIgnoreCase))
                throw new Exception("Quiescence probe is not a live CLI instance");
            if (await new TailscaleNativeControl().IsQuiescentAsync(default) || child.HasExited)
                throw new Exception("Live CLI instance was missed or exited during the production check");
            await child.StandardInput.WriteLineAsync("stop");
            child.StandardInput.Close();
            await child.WaitForExitAsync().WaitAsync(timeout);
            if (child.ExitCode != 0) throw new Exception("Quiescence probe failed to stop cleanly");
            Console.WriteLine("2 Tailscale native process-quiescence checks passed.");
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync().WaitAsync(timeout);
        }
    }
}
