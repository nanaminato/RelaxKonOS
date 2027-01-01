namespace RelaxKonOS.PrivilegedHelper;

/// <summary>A closed read operation. No path, native flags, credentials or diagnostics cross IPC.</summary>
internal static class TailscaleOperations
{
    internal sealed class ProtectedStatusCommand : ITailscaleStatusCommand
    {
        public async Task<TailscaleCommandResult> ReadAsync(CancellationToken cancellationToken)
        {
            var path = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe") : "/usr/bin/tailscale";
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return new TailscaleCommandResult("unsupported");
            if (!File.Exists(path)) return new TailscaleCommandResult("not-installed");
            try
            {
                TailscaleControlProtection.RequireExecutable();
                return await new TailscaleStatusCommand().ReadAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return new TailscaleCommandResult("unavailable"); }
        }
    }
}
