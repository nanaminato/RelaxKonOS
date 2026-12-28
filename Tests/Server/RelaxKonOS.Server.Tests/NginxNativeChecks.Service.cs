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
                var definition = new NginxLaunch(NginxEvidenceKind.Service, "scm:NGINX", "generation",
                    exe, null, null, null, command.Arguments);
                var running = new NginxWindowsMaster.Service("Running", 51);
                var stopped = new NginxWindowsMaster.Service("Stopped", 0);
                var image = new NginxWindowsMaster.Image(51, exe,
                    $"\"{exe}\" -p \"D:\\with spaces\" -c conf/active.conf", "20261216120000.000000+000");
                var current = NginxWindowsMaster.Correlate(definition, running, image, running);
                var next = NginxWindowsMaster.Correlate(definition, running,
                    image with { CreationDate = "20261216130000.000000+000" }, running);
                TestAssert.Assert(current.Kind == NginxEvidenceKind.MasterProcess && current.Generation != next.Generation
                    && current.Arguments.Last() == "conf/active.conf" && current.Origin == definition.Origin
                    && NginxWindowsMaster.Correlate(definition, stopped, null, stopped).Kind == NginxEvidenceKind.StoppedService,
                    "Windows process evidence uses actual arguments, service origin and creation time.");
                void Reject(NginxWindowsMaster.Image actual, NginxWindowsMaster.Service after)
                {
                    try { NginxWindowsMaster.Correlate(definition, running, actual, after); }
                    catch (InvalidDataException) { return; }
                    throw new Exception("Unverified Windows service identity accepted.");
                }
                using var self = System.Diagnostics.Process.GetCurrentProcess();
                var selfId = (uint)self.Id;
                var start = new DateTimeOffset(self.StartTime.ToUniversalTime());
                NginxWindowsMaster.VerifySuccessor(selfId, selfId, start.AddTicks(-1));
                foreach (var capture in new[] { start, start.AddTicks(1) })
                {
                    try { NginxWindowsMaster.VerifySuccessor(selfId, selfId, capture); }
                    catch (InvalidDataException) { continue; }
                    throw new Exception("A master alive at capture was accepted as a replacement.");
                }
                Reject(image, stopped);
                Reject(image with { Pid = 52 }, running);
                Reject(image with { Executable = exe + ".wrapper" }, running);
                Reject(image with { Command = @"C:\other\nginx.exe" }, running);
                try { NginxServiceArguments.Windows(@"%CONFIG%\nginx.exe"); throw new Exception("Unexpanded path accepted."); }
                catch (InvalidDataException) { }
            }
        }
        finally { root.Delete(true); }
    }
}
