using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    internal static async Task ServiceAsync()
    {
        var root = Directory.CreateTempSubdirectory("nginx-units-");
        try
        {
            var exe = Path.Combine(root.FullName, OperatingSystem.IsWindows() ? "nginx.exe" : "nginx");
            var path = exe.Replace('\\', '/');
            var vendor = root.CreateSubdirectory("vendor");
            var local = root.CreateSubdirectory("local");
            Task<NginxLaunch?> Read() => NginxSystemdUnit.ReadAsync("nginx.service",
                [local.FullName, vendor.FullName], root.FullName, "nginx.conf", default);
            TestAssert.Assert(await Read() == null, "An absent service produces no synthetic installation.");
            await File.WriteAllTextAsync(Path.Combine(vendor.FullName, "nginx.service"),
                $"[Service]\nExecStart=\"{path}\" -g 'daemon on; master_process on;'\n");
            var original = await Read();
            TestAssert.Assert(original?.Arguments is ["-g", "daemon on; master_process on;"], "Systemd quotes preserve global directives.");
            var lower = Path.Combine(vendor.CreateSubdirectory("nginx.service.d").FullName, "10-entry.conf");
            var higher = Path.Combine(local.CreateSubdirectory("nginx.service.d").FullName, "10-entry.conf");
            await File.WriteAllTextAsync(lower, "[Service]\nExecStart=/forbidden/wrapper\n");
            await File.WriteAllTextAsync(higher, $"[Service]\nExecStart=\nExecStart=\"{path}\" -c 'new path/second.conf'\n");
            var replaced = await Read();
            TestAssert.Assert(replaced?.Arguments is ["-c", "new path/second.conf"] && replaced.Generation != original!.Generation,
                "The higher-priority drop-in replaces ExecStart and changes its generation.");
            await File.WriteAllTextAsync(higher, "[Service]\nExecStart=\nExecStart=/bin/sh -c example\n");
            try { await Read(); throw new Exception("A wrapper became a native Nginx service."); }
            catch (InvalidDataException) { }
            if (OperatingSystem.IsWindows())
            {
                var command = NginxServiceArguments.Windows($"\"{exe}\" -p \"D:\\with spaces\" -c conf/test.conf");
                TestAssert.Assert(command.Arguments is ["-p", @"D:\with spaces", "-c", "conf/test.conf"],
                    "SCM arguments use native Windows quoting.");
                try { NginxServiceArguments.Windows(@"%CONFIG%\nginx.exe"); throw new Exception("Unexpanded path accepted."); }
                catch (InvalidDataException) { }
            }
        }
        finally { root.Delete(true); }
    }
}
