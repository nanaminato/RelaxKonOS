using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    internal static async Task LaunchAsync()
    {
        var fixture = Directory.CreateTempSubdirectory("nginx-launch-");
        try
        {
            var prefix = fixture.CreateSubdirectory("custom prefix");
            var configs = prefix.CreateSubdirectory("conf");
            var exe = Path.Combine(fixture.FullName, "not-an-executable");
            await File.WriteAllTextAsync(exe, "only an identity");
            foreach (var name in new[] { "one.conf", "two.conf" })
                await File.WriteAllTextAsync(Path.Combine(configs.FullName, name), "http {}");
            var source = new NginxDirectorySource([fixture.FullName]);
            var issues = new HashSet<string>();
            IReadOnlyList<NginxInstance> Resolve(params NginxLaunch[] probes) =>
                NginxLaunchResolver.Resolve("host", probes, source.Identify, source.Identify, issues, default);
            var service = new NginxLaunch(NginxEvidenceKind.Service, "svc", "unit-1", exe, fixture.FullName,
                null, null, ["-p", "custom prefix", "-cconf/one.conf", "-g", "daemon on;"]);
            var process = service with { Kind = NginxEvidenceKind.MasterProcess, Generation = "pid-12-start-1" };
            var first = Resolve(service, process).Single();
            TestAssert.Assert(issues.Count == 0 && first.Evidence.Count == 2 && !first.Diverged
                && first.Entry == Path.Combine(configs.FullName, "one.conf") && first.Stamp == Resolve(process, service).Single().Stamp,
                "Matching launch evidence coalesces, independent of probe order.");
            var reused = process with { Generation = "pid-12-start-2" };
            TestAssert.Assert(first.Stamp != Resolve(service, reused).Single().Stamp, "PID reuse invalidates instance evidence.");
            TestAssert.Assert(Resolve(service, process, reused).Single().Diverged
                && Resolve(service, process, service with { Kind = NginxEvidenceKind.StoppedService }).Single().Diverged,
                "Multiple process generations or simultaneous running and stopped evidence disable writes.");
            issues.Clear();
            var logging = Resolve(service, process with { Arguments = [.. process.Arguments, "-e", "stderr"] });
            TestAssert.Assert(logging.Count == 2 && logging.All(i => i.Diverged),
                "Different error-log arguments must not collapse into one trusted execution plan.");
            issues.Clear();
            var changed = process with { Arguments = ["-pcustom prefix", "-c", "conf/two.conf", "-gdaemon on;"] };
            var mismatch = Resolve(service, changed);
            TestAssert.Assert(mismatch.Count == 2 && mismatch.All(i => i.Diverged)
                && issues.Contains("nginx.launch_diverged"), "Running and next-start configurations remain distinct.");
            issues.Clear();
            TestAssert.Assert(Resolve(service with { WorkingDirectory = null },
                service with { Arguments = ["-s", "reload"] },
                service with { Arguments = ["-p", prefix.FullName, "-c", "conf/one.conf", "-g", "include other;"] },
                service with { Arguments = ["-p", prefix.FullName, "-c", "conf/one.conf", "-c", "conf/two.conf"] })
                .Count == 0 && issues.Contains("nginx.launch_unresolved"), "Unknown launch semantics never trigger execution.");
        }
        finally { fixture.Delete(true); }
    }
}
