using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.EventAlerts;
using System.Diagnostics;

internal static class DockerAlertHandoffChecks
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    internal static EventAlertStore Ledger(string root, bool serviceOrder = false) => new(new TestHostEnvironment(root),
        new EventAlertsOptions { DatabasePath = serviceOrder ? "docker-order.db" : "docker-handoff.db" },
        new ObservabilitySanitizer(new ObservabilityOptions { AuditHmacKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) }));

    private static async Task ReportAsync(DockerApiHealth health, bool responsive)
    {
        foreach (var source in new[] { health.EngineInfo, health.Inventory, health.Ping, health.Version, health.NetworkInspect,
            health.ContainerList, health.ImageList, health.NetworkList, health.VolumeList,
            health.Targeted(EventAlertCatalog.DockerContainerInspectTimeout, "docker.container_inspect_recovered", "container"),
            health.Targeted(EventAlertCatalog.DockerContainerStatsTimeout, "docker.container_stats_recovered", "stats"),
            health.Targeted(EventAlertCatalog.DockerContainerLogsTimeout, "docker.container_logs_recovered", "logs"),
            health.Targeted(EventAlertCatalog.DockerImageInspectTimeout, "docker.image_inspect_recovered", "image"),
            health.Targeted(EventAlertCatalog.DockerTargetNetworkInspectTimeout, "docker.target_network_inspect_recovered", "target-network"),
            health.Targeted(EventAlertCatalog.DockerVolumeInspectTimeout, "docker.volume_inspect_recovered", "volume") })
        {
            await source.ReportAsync(source.Begin(), responsive, static () => true);
            await source.ReportAsync(source.Begin(), responsive, static () => true);
        }
    }

    private static DockerAvailabilityMonitor WindowsMonitor(string root, Guid id, DockerApiHealth health) =>
        new(Ledger(root), new() { DockerServiceProbeEnabled = true }, new() { InstanceId = id.ToString() },
            null, NullLogger<DockerAvailabilityMonitor>.Instance, health, new TestHostEnvironment(root));

    private static async Task ServiceAsync(DockerAvailabilityMonitor monitor, Guid id, bool running)
    {
        var sample = new DockerAvailabilityMonitor.WindowsSample(running ? new(null, null, 500, 901) : null);
        for (var i = 0; i < 4; i++)
            await monitor.ObserveWindowsAsync(id, sample, () => sample, default);
    }

    // Use a separate ledger from SCM. The worker reports a systemd stop and
    // the parent waits for it before attempting to commit the prior activation.
    private static DockerServiceSample Activation(int cycle) =>
        new(DockerServiceState.Running, new string('a', 64), 100 * cycle, 0, 0, 100 * cycle - 10);

    private static DockerServiceSample Stop(int cycle) => Activation(cycle) with
    {
        State = DockerServiceState.Inactive, ActiveExit = 100 * cycle + 20, InactiveEnter = 100 * cycle + 30
    };

    private static async Task RequireStaleAsync(EventAlertStore store, Guid id, DockerServiceSample sample)
    {
        try { await store.RecordDockerAsync(id, sample, Budget, default); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Cross-process delayed sample committed.");
    }

    internal static async Task ObserveAsync(Guid id)
    {
        var root = Environment.CurrentDirectory;
        if (!Console.IsInputRedirected || !Path.GetFileName(root).StartsWith("relaxkonos-event-alerts-", StringComparison.Ordinal)
            || !File.Exists(Path.Combine(root, "docker-handoff.db"))) throw new InvalidOperationException();
        var health = new DockerApiHealth(Ledger(root), new() { InstanceId = id.ToString() }, NullLogger<DockerApiHealth>.Instance);
        using var service = WindowsMonitor(root, id, health);
        var order = Ledger(root, serviceOrder: true);
        for (var i = 0; i < 2; i++)
        {
            if (await Console.In.ReadLineAsync().WaitAsync(Budget) != "timeout") throw new InvalidDataException();
            if (i > 0) await RequireStaleAsync(order, id, Stop(i));
            await order.RecordDockerAsync(id, Stop(i + 1), Budget, default);
            await ReportAsync(health, false);
            await ServiceAsync(service, id, false);
            Console.WriteLine("recorded");
        }
    }

    internal static async Task VerifyAsync(string root, Func<DockerApiHealth, Task>? readCatalog = null)
    {
        var store = Ledger(root);
        var id = Guid.NewGuid();
        var health = new DockerApiHealth(store, new() { InstanceId = id.ToString() }, NullLogger<DockerApiHealth>.Instance);
        using var service = WindowsMonitor(root, id, health);
        await ServiceAsync(service, id, true);
        await ReportAsync(health, true);
        var order = Ledger(root, serviceOrder: true);
        await order.RecordDockerAsync(id, Activation(1), Budget, default);
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(start.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(DockerAlertHandoffChecks).Assembly.Location);
        start.ArgumentList.Add("--docker-alert-observer");
        start.ArgumentList.Add(id.ToString("N"));
        using var worker = Process.Start(start) ?? throw new InvalidOperationException();
        try
        {
            for (var cycle = 1; cycle <= 2; cycle++)
            {
                await worker.StandardInput.WriteLineAsync("timeout");
                TestAssert.Assert(await worker.StandardOutput.ReadLineAsync().WaitAsync(Budget) == "recorded",
                    "Second observer failed to confirm the timeout.");
                await RequireStaleAsync(order, id, Activation(cycle));
                await order.RecordDockerAsync(id, Activation(cycle + 1), Budget, default);
                var edges = (await order.ListEventsAsync(10, null, "docker.engine_unavailable", null, null, default)).Items;
                TestAssert.Assert(edges.Count == cycle * 2 && edges[0].ProblemCode == "docker.engine_recovered",
                    "Cross-process service transition lost or duplicated.");
                await VerifyProjectionAsync(cycle, OperationalAlertStatus.Open);
                if (readCatalog != null)
                {
                    await readCatalog(health);
                    var projected = (await store.ListAlertsAsync(20, null, null, null, default)).Items;
                    TestAssert.Assert(projected.Count == 16 && projected.All(a =>
                        a.OccurrenceCount == cycle && a.Status == (a.Type is "docker.api_timeout" or
                            "docker.inventory_timeout" or "docker.container_list_timeout" or "docker.image_list_timeout" or
                            "docker.network_list_timeout" or "docker.volume_list_timeout"
                                ? OperationalAlertStatus.Resolved : OperationalAlertStatus.Open)),
                        "Catalog recovery must close only its six observed endpoints.");
                }
                await ServiceAsync(service, id, true);
                await ReportAsync(health, true);
                await VerifyProjectionAsync(cycle, OperationalAlertStatus.Resolved);
            }
            await worker.WaitForExitAsync().WaitAsync(Budget);
            TestAssert.Assert(worker.ExitCode == 0, "Second observer failed.");
            Console.WriteLine("PASS two processes exchanged two simulated systemd stop/restart cycles, stale samples rejected in both processes.");
            Console.WriteLine("PASS two processes, fifteen Docker API sources plus simulated SCM, two outages and recoveries each, no duplicates.");
        }
        finally { await DockerProcessRecoveryChecks.StopWorkerAsync(worker); }

        async Task VerifyProjectionAsync(int cycle, OperationalAlertStatus expected)
        {
            var alerts = (await store.ListAlertsAsync(20, null, null, null, default)).Items;
            TestAssert.Assert(alerts.Count == 16, "Missing or duplicate Docker alert.");
            foreach (var type in new[] { "docker.engine_unavailable", "docker.api_timeout", "docker.inventory_timeout",
                         "docker.ping_timeout", "docker.version_timeout", "docker.network_inspect_timeout",
                         "docker.container_list_timeout", "docker.image_list_timeout", "docker.network_list_timeout", "docker.volume_list_timeout",
                         "docker.container_inspect_timeout", "docker.container_stats_timeout", "docker.container_logs_timeout", "docker.image_inspect_timeout", "docker.target_network_inspect_timeout", "docker.volume_inspect_timeout" })
            {
                var alert = alerts.Single(row => row.Type == type);
                var events = (await store.ListEventsAsync(10, null, type, null, null, default)).Items;
                TestAssert.Assert(alert.Status == expected && alert.OccurrenceCount == cycle &&
                    events.Count == cycle * 2 - (expected == OperationalAlertStatus.Open ? 1 : 0),
                    $"Unexpected {type} projection after handoff.");
            }
        }
    }
}
