internal static class InstallationUploadProbe
{
    internal static bool Held(string path)
    {
        if (!Directory.Exists(path)) return false;
        if (OperatingSystem.IsWindows())
            return Directory.EnumerateFiles(path, "*.package").Any(file =>
            {
                try { using var stream = File.OpenRead(file); return false; }
                catch (IOException) { return true; }
                catch (UnauthorizedAccessException) { return true; }
            });
        foreach (var fd in Directory.EnumerateFiles("/proc/self/fd"))
        {
            try
            {
                if (new FileInfo(fd).LinkTarget is { } target && target.StartsWith(path + "/", StringComparison.Ordinal)
                    && target.EndsWith(" (deleted)", StringComparison.Ordinal)) return true;
            }
            catch (IOException) { }
        }
        return false;
    }
}
