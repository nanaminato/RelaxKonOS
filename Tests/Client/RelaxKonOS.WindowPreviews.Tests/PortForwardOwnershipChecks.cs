using System.Diagnostics;
using System.Reflection;
using Avalonia.Threading;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.PortForwarding;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Core.Applications;

internal static class PortForwardOwnershipChecks
{
    internal static void Run(ShellSettings settings)
    {
        var directory = Directory.CreateTempSubdirectory("rk-forward-");
        var auth = DispatchProxy.Create<IAuthSession, EventAlertsAuthFixture>();
        var session = (EventAlertsAuthFixture)(object)auth;
        var app = new AppId("relaxkonos.port-forwarding");
        var grants = new CertificateCapabilityChecks.Permission(app.Value);
        grants.Granted.Add(AppPermissions.DesktopPortForwardingManage);
        var ssh = new SshDesktopSession(null!, settings);
        var path = Path.Combine(directory.FullName, "preferences.json");
        using var host = new PortForwardingHost(auth, ssh, new PortForwardingSettingsStore(path), grants);
        var children = new List<Process>();
        Process Child(ProcessStartInfo sshStart)
        {
            if (!sshStart.ArgumentList.Contains("StrictHostKeyChecking=yes"))
                throw new Exception("Host trust weakened");
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardInput = true
            };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            start.ArgumentList.Add("--forward-test-child");
            var process = new Process { StartInfo = start };
            children.Add(process);
            return process;
        }
        static void Wait(Func<bool> ready)
        {
            var timer = Stopwatch.StartNew();
            while (!ready())
            {
                if (timer.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException("Forward ownership test");
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(10);
            }
        }
        static bool Ended(Process process)
        {
            try { return process.HasExited; }
            catch (InvalidOperationException) { return true; }
        }
        try
        {
            var registry = host.Bind();
            registry.CreateProcess = Child;
            using var window = new CancellationTokenSource();
            var first = new PortForwardingCapability(app, grants, registry, window.Token);
            var request = PortForwardRequest.Localhost(17322);
            var starting = first.StartAsync(request, default);
            Wait(() => starting.IsCompleted);
            var active = starting.GetAwaiter().GetResult();
            using var firstChild = Process.GetProcessById(children[0].Id);
            window.Cancel();
            var reopened = new PortForwardingCapability(app, grants, host.Bind(), default);
            if (reopened.List().Single().Id != active.Id || Ended(children[0]))
                throw new Exception("Window close ended a session-owned forward");
            var notices = 0;
            reopened.ForwardsChanged += (_, _) => notices++;
            session.UserId = Guid.NewGuid();
            session.NotifyStateChanged();
            Wait(() => firstChild.HasExited);
            if (notices != 1 || host.Bind().List().Count != 0) throw new Exception("Forward ownership leaked");
            try { reopened.List(); throw new Exception("Expired scope returned forward rows"); }
            catch (OperationCanceledException) { }

            var next = host.Bind();
            next.CreateProcess = Child;
            next.SaveSettings(new("configured.invalid", "fixture", 22));
            var pending = next.StartAsync(request);
            using var launching = Process.GetProcessById(children[1].Id);
            session.ServiceId = "https://replacement.invalid";
            session.NotifyStateChanged();
            Wait(() => pending.IsCompleted && launching.HasExited);
            if (!pending.IsCanceled || host.Bind().List().Count != 0)
                throw new Exception("A superseded launch was published");

            var current = host.Bind();
            current.CreateProcess = Child;
            var running = current.StartAsync(request);
            Wait(() => running.IsCompleted);
            running.GetAwaiter().GetResult();
            using var revoked = Process.GetProcessById(children[2].Id);
            grants.Granted.Clear();
            Wait(() => current.OwnerLifetime.IsCancellationRequested && revoked.HasExited);
            grants.Granted.Add(AppPermissions.DesktopPortForwardingManage);
            var final = host.Bind();
            final.CreateProcess = Child;
            var onExit = final.StartAsync(request);
            Wait(() => onExit.IsCompleted);
            onExit.GetAwaiter().GetResult();
            using var last = Process.GetProcessById(children[3].Id);
            final.CreateProcess = _ => throw new InvalidOperationException("fixture launch failure");
            try
            {
                final.UpdateAsync(onExit.Result.Id, PortForwardRequest.Localhost(17324)).GetAwaiter().GetResult();
                throw new Exception("Expected replacement failure");
            }
            catch (InvalidOperationException ex) when (ex.Message == "fixture launch failure") { }
            if (last.HasExited || final.List().Single().Id != onExit.Result.Id)
                throw new Exception("Failed replacement removed the original forward");
            final.CreateProcess = Child;
            var extra = final.StartAsync(PortForwardRequest.Localhost(17325));
            Wait(() => extra.IsCompleted);
            using var extraChild = Process.GetProcessById(children[4].Id);
            final.RemoveAsync(extra.Result.Id).GetAwaiter().GetResult();
            final.RemoveAsync(extra.Result.Id).GetAwaiter().GetResult();
            if (!extraChild.WaitForExit(5000) || last.HasExited || final.List().Single().Id != onExit.Result.Id)
                throw new Exception("Repeated stop affected another forward");
            var unfinished = final.StartAsync(PortForwardRequest.Localhost(17323));
            using var waiting = Process.GetProcessById(children[5].Id);
            host.Dispose();
            if (!waiting.WaitForExit(5000) || !last.WaitForExit(5000))
                throw new Exception("Desktop shutdown relied on a later UI callback");
            Wait(() => unfinished.IsCompleted);
            if (!unfinished.IsCanceled) throw new Exception("Desktop exit published a pending launch");
            if (notices != 1) throw new Exception("Old scope saw a new owner's notification");
            Console.WriteLine("PASS: Forward registry survives window close, retires on identity change, startup cancellation and grant loss.");
        }
        finally
        {
            host.Dispose();
            foreach (var child in children)
            {
                if (!Ended(child)) child.Kill(entireProcessTree: true);
                child.Dispose();
            }
            directory.Delete(true);
        }
    }
}
