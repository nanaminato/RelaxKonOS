using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    internal static void LinuxMaster()
    {
        const string service = "nginx.service";
        const string executable = "/usr/sbin/nginx";
        const string loaded = "Id=nginx.service\nLoadState=loaded\nNeedDaemonReload=no\n";
        const string running = loaded + "ActiveState=active\nSubState=running\nMainPID=31\nInvocationID=0123456789abcdef0123456789abcdef\n";
        var state = NginxSystemdState.Parse(service, running);
        var stopped = NginxSystemdState.Parse(service, loaded + "ActiveState=inactive\nSubState=dead\nMainPID=0\n");
        TestAssert.Assert(state is { Pid: 31, Running: true } && !stopped.Running, "Recognize only stable systemd states.");
        var stat = "31 (master ) task) S " + string.Join(" ", Enumerable.Repeat("0", 18)) + " 4931 0 0";
        var ticks = NginxLinuxMaster.StartTicks(31, stat);
        TestAssert.Assert(ticks == 4931, "The process name may contain a closing parenthesis.");
        var definition = new NginxLaunch(NginxEvidenceKind.Service, "systemd:" + service, "unit", executable,
            "/", "/etc/nginx", "/etc/nginx/nginx.conf", ["-g", "daemon on; master_process on;"]);
        const string title = "nginx: master process /usr/sbin/nginx -g daemon on; master_process on;\0\0";
        var master = NginxLinuxMaster.Correlate(definition, state, ticks, title, executable);
        var restarted = NginxLinuxMaster.Correlate(definition, state, ticks + 1, title, executable);
        var changed = NginxLinuxMaster.Correlate(definition, state, ticks, "/usr/sbin/nginx\0-c\0other.conf\0", executable);
        TestAssert.Assert(master.Origin == definition.Origin && master.Kind == NginxEvidenceKind.MasterProcess
            && master.Generation != restarted.Generation && changed.Arguments is ["-c", "other.conf"],
            "PID generations and actual argv must survive correlation.");
        static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Untrusted process evidence accepted.");
        }
        Reject(() => NginxSystemdState.Parse(service, running.Replace("Reload=no", "Reload=yes")));
        Reject(() => NginxSystemdState.Parse(service, running.Replace("active", "activating")));
        Reject(() => NginxSystemdState.Parse(service, running + "MainPID=40\n"));
        Reject(() => NginxLinuxMaster.StartTicks(32, stat));
        Reject(() => NginxLinuxMaster.Correlate(definition, state, ticks, title, executable + " (deleted)"));
        Reject(() => NginxLinuxMaster.Correlate(definition, state, ticks, "nginx: worker process\0", executable));
        Reject(() => NginxLinuxMaster.Correlate(definition, state, ticks, title.Replace(" on;", " off;"), executable));
        Reject(() => NginxLinuxMaster.Correlate(definition with { Arguments = ["-c", "a b"] },
            state, ticks, "nginx: master process /usr/sbin/nginx -c a b\0", executable));
    }
}
