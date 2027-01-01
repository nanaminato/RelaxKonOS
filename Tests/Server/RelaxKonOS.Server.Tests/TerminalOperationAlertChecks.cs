using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.ServerModule.Docker.Contracts;

internal static class TerminalOperationAlertChecks
{
    private sealed class Interrupt(IOperationalEventPublisher inner, int skip) : IOperationalEventPublisher
    {
        private int _remaining = skip;
        public Task PublishAsync(OperationalEventSignal signal, CancellationToken ct)
        {
            if (_remaining-- == 0) throw new IOException("Fixture alert write interruption");
            return inner.PublishAsync(signal, ct);
        }
    }

    internal static void Seed(string root)
    {
        if (Directory.Exists(root) || !Path.IsPathFullyQualified(root)) throw new InvalidOperationException();
        Directory.CreateDirectory(root);
        var apps = new ApplicationDeploymentOperationStore(new TestHostEnvironment(root), new());
        var stacks = DockerChecks.NewStackStore(Path.Combine(root, "docker-compose"), 2);
        var app = Guid.NewGuid();
        var request = ApplicationDeploymentOperationStore.Reference("fixture");
        foreach (var state in new[] { DeploymentOperationState.Failed, DeploymentOperationState.Cancelled,
                     DeploymentOperationState.Interrupted, DeploymentOperationState.Succeeded })
        {
            var entry = apps.Create(app, "terminal-alerts", DeploymentOperationKind.Deploy, "fixture", state.ToString(),
                request, ["test"], out _);
            apps.Update(entry.Operation.OperationId, op => op with
            {
                State = state, Cancellable = false, CompletedAt = DateTimeOffset.UtcNow,
                ProblemCode = state == DeploymentOperationState.Failed ? ApplicationDeploymentProblemCodes.Failed : null,
                Stage = state switch
                {
                    DeploymentOperationState.Failed => DeploymentStage.Failed,
                    DeploymentOperationState.Interrupted => DeploymentStage.Interrupted,
                    DeploymentOperationState.Cancelled => DeploymentStage.Cancelled,
                    _ => DeploymentStage.Completed
                }
            }, "completed", ["fixture-private-diagnostic"]);
        }
        foreach (var state in new[] { DockerStackOperationState.Failed, DockerStackOperationState.PartialFailed,
                     DockerStackOperationState.Interrupted, DockerStackOperationState.Cancelled, DockerStackOperationState.Succeeded })
        {
            var entry = stacks.Create("terminal-alerts", DockerStackOperationKind.Stop, "fixture", state.ToString(), request, out _);
            stacks.Update(entry.Operation.OperationId, op => op with
            {
                State = state, Cancellable = false, CompletedAt = DateTimeOffset.UtcNow,
                ProblemCode = state is DockerStackOperationState.Failed or DockerStackOperationState.PartialFailed
                    ? DockerStackProblem.ComposeFailed : null,
                Stage = state switch
                {
                    DockerStackOperationState.Interrupted => DockerStackOperationStage.Interrupted,
                    DockerStackOperationState.Cancelled => DockerStackOperationStage.Cancelled,
                    DockerStackOperationState.Succeeded => DockerStackOperationStage.Completed,
                    _ => DockerStackOperationStage.Failed
                }
            }, "completed", ["fixture-private-diagnostic"]);
        }
    }

    internal static async Task RunAsync(string parent)
    {
        var env = new TestHostEnvironment(parent);
        var options = new EventAlertsOptions { DatabasePath = "terminal-alerts.db" };
        var sanitizer = new ObservabilitySanitizer(new ObservabilityOptions
            { AuditHmacKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) });
        var store = new EventAlertStore(env, options, sanitizer);
        await store.ListAlertsAsync(1, null, null, null, default);
        var publisher = new OperationalEventPublisher(store, sanitizer);
        var root = Path.Combine(parent, "terminal-operations");
        Seed(root);
        ApplicationDeploymentOperationStore Deployments() => new(new TestHostEnvironment(root), new());
        DockerStackOperationStore Compose() => DockerChecks.NewStackStore(Path.Combine(root, "docker-compose"), 2);
        var apps = Deployments();
        var stacks = Compose();
        var failure = apps.Read().First().Operation;
        var recovery = apps.Read().Last().Operation;
        var late = recovery with { OperationId = Guid.NewGuid(), ApplicationId = Guid.NewGuid() };
        var earlier = failure with { OperationId = Guid.NewGuid(), ApplicationId = late.ApplicationId,
            CompletedAt = late.CompletedAt!.Value.AddTicks(-1) };
        apps.Alerts.Publish(late, publisher, NullLogger.Instance);
        apps.Alerts.Publish(earlier, publisher, NullLogger.Instance);
        TestAssert.Assert((await store.ListAlertsAsync(10, null, null, null, default)).Items.Count == 0,
            "Delayed failure reopened a successful application without a prior incident.");

        // A failed direct write cannot change the deployment. The wakeup survives until the collector reads it.
        apps.Alerts.Publish(failure, new Interrupt(publisher, 0), NullLogger.Instance);
        TestAssert.Assert(Deployments().Get(failure.OperationId)!.Operation == failure, "Replay changed deployment history.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await apps.Alerts.WaitForRetryAsync(timeout.Token);
        using var interrupted = new ComposeAlertCollector(stacks, new Interrupt(publisher, 1), options,
            NullLogger<ComposeAlertCollector>.Instance);
        try { await interrupted.CollectAsync(default); throw new InvalidOperationException("Expected interruption."); }
        catch (IOException) { }
        var expired = failure with { OperationId = Guid.NewGuid(), CompletedAt = DateTimeOffset.UtcNow.AddDays(-91) };
        await apps.Alerts.ReplayAsync([expired, failure with { CompletedAt = null }], publisher,
            DateTimeOffset.UtcNow.AddDays(-90), default);
        for (var pass = 0; pass < 2; pass++)
        {
            store = new EventAlertStore(env, options, sanitizer);
            publisher = new OperationalEventPublisher(store, sanitizer);
            using var appReader = new DeploymentAlertCollector(Deployments(), publisher, options,
                NullLogger<DeploymentAlertCollector>.Instance);
            using var composeReader = new ComposeAlertCollector(Compose(), publisher, options,
                NullLogger<ComposeAlertCollector>.Instance);
            await Task.WhenAll(appReader.CollectAsync(default), composeReader.CollectAsync(default));
            apps.Alerts.Publish(recovery, publisher, NullLogger.Instance);
            var timeline = (await store.ListEventsAsync(10, null, null, null, null, default)).Items;
            var alerts = (await store.ListAlertsAsync(10, null, null, null, default)).Items;
            TestAssert.Assert(timeline.Count == 7 && timeline.All(x => x.Evidence is null)
                && timeline.Single(x => x.OperationId == failure.OperationId).OccurredAt == failure.CompletedAt
                && alerts.Count == 2 && alerts.All(x => x.Status == OperationalAlertStatus.Resolved)
                && alerts.Single(x => x.Type == "docker.operation_failed").OccurrenceCount == 2
                && alerts.Single(x => x.Type == "deployment.operation_failed").OccurrenceCount == 1,
                "Terminal alert replay changed projection order, timestamps, redaction, or deduplication.");
        }
        // Wait for the hosted worker to finish its first snapshot before committing a new operation.
        var captured = new DockerChecks.CaptureOperationalEvents();
        using var worker = new DeploymentAlertCollector(apps, captured, options, NullLogger<DeploymentAlertCollector>.Instance);
        await worker.StartAsync(default);
        try
        {
            await captured.WaitForAsync(recovery.OperationId);
            var queued = apps.Create(failure.ApplicationId, "terminal-alerts", DeploymentOperationKind.Deploy, "fixture",
                "late-write", ApplicationDeploymentOperationStore.Reference("fixture"), ["test"], out _);
            var committed = apps.Update(queued.Operation.OperationId, op => op with
            {
                State = DeploymentOperationState.Failed, Stage = DeploymentStage.Failed,
                CompletedAt = DateTimeOffset.UtcNow, Cancellable = false,
            }, "completed");
            apps.Alerts.Publish(committed, new Interrupt(captured, 0), NullLogger.Instance);
            await captured.WaitForAsync(committed.OperationId);
            var retry = captured.Signals.Single(signal => signal.OperationId == committed.OperationId);
            TestAssert.Assert(!retry.IsRecovery && retry.ProblemCode == ApplicationDeploymentProblemCodes.Failed,
                "A failed write did not wake up the hosted collector or reported a recovery code.");
        }
        finally { await worker.StopAsync(default); }
        Console.WriteLine("PASS deployment and Compose terminal alert interruption, delayed failure, hosted retry and deduplication.");
    }
}
