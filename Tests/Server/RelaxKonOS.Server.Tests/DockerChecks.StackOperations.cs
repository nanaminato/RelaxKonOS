using RelaxKonOS.ServerModule.Docker.Contracts;

internal static partial class DockerChecks
{
/// <summary>
/// Verifies the durable Compose stack-operation contract: the wire routes, the value rules, the ledger
/// that survives a restart, idempotent replay, per-project exclusion, outcome classification over what
/// the Engine actually runs, and the startup reconciliation that observes instead of replaying.
/// </summary>
internal static async Task VerifyStackOperationsAsync(string root)
{
    // --- Wire contract: routes and the action table ---------------------------------------------
    TestAssert.Assert(DockerApiRoutes.StackPreview == "/api/v1.0/docker/compose/drafts/review"
        && DockerApiRoutes.StackDeploy == "/api/v1.0/docker/compose/drafts/apply"
        && DockerApiRoutes.StackOperations == "/api/v1.0/docker/stacks/{name}/operations"
        && DockerApiRoutes.StackActiveOperation == "/api/v1.0/docker/stacks/{name}/operations/active"
        && DockerApiRoutes.StackOperationById == "/api/v1.0/docker/stack-operations/{operationId}"
        && DockerApiRoutes.StackOperationDiagnostics == "/api/v1.0/docker/stack-operations/{operationId}/diagnostics"
        && DockerApiRoutes.StackOperationCancel == "/api/v1.0/docker/stack-operations/{operationId}/cancel",
        "A durable stack operation route moved away from the versioned public base.");

    var identifier = Guid.NewGuid();
    TestAssert.Assert(DockerApiRoutes.StackOperation(identifier) == $"/api/v1.0/docker/stack-operations/{identifier:D}",
        "The canonical read route of a stack operation is not built from its identifier.");

    // A deployment carries a definition, so it is not a lifecycle action: the action table must not
    // admit it, or a caller could reach the deployment path without ever submitting a document.
    TestAssert.Assert(DockerStackActionRoutes.Segment(DockerStackOperationKind.Deploy) == "deploy"
        && !DockerStackActionRoutes.TryParseAction("deploy", out _)
        && !DockerStackActionRoutes.TryParseAction("validate", out _)
        && !DockerStackActionRoutes.TryParseAction(null, out _),
        "The stack action table admitted a segment that is not a whole-project lifecycle verb.");
    foreach (var kind in new[]
    {
        DockerStackOperationKind.Start, DockerStackOperationKind.Stop,
        DockerStackOperationKind.Restart, DockerStackOperationKind.Delete,
    })
    {
        TestAssert.Assert(DockerStackActionRoutes.TryParseAction(DockerStackActionRoutes.Segment(kind), out var roundTripped)
            && roundTripped == kind,
            $"The action segment of {kind} did not round-trip through the shared table.");
    }

    // --- Value rules -----------------------------------------------------------------------------
    // The project name also becomes the prefix of every container, volume and network Docker creates,
    // so it stays narrow instead of being escaped later.
    TestAssert.Assert(DockerStackValidation.IsValidProjectName("a")
        && DockerStackValidation.IsValidProjectName("web_app-1")
        && !DockerStackValidation.IsValidProjectName(null)
        && !DockerStackValidation.IsValidProjectName(string.Empty)
        && !DockerStackValidation.IsValidProjectName(new string('a', 64))
        && !DockerStackValidation.IsValidProjectName("../escape")
        && !DockerStackValidation.IsValidProjectName("web app")
        && !DockerStackValidation.IsValidProjectName("web/app"),
        "A Compose project name was accepted outside the resources Docker would prefix with it.");

    const string source = "services:\n  web:\n    image: nginx:alpine\n";
    var version = DockerStackValidation.DefinitionVersion("web", source);
    TestAssert.Assert(version == DockerStackValidation.DefinitionVersion("web", source)
        && version != DockerStackValidation.DefinitionVersion("web", source + "  # edited\n")
        && version != DockerStackValidation.DefinitionVersion("other", source)
        && DockerStackValidation.IsValidReference(version),
        "The definition version did not identify exactly one approved source document.");

    TestAssert.Assert(DockerStackValidation.IsValidProblemCode(null)
        && DockerStackValidation.IsValidProblemCode("docker.stack_partial_failure")
        && !DockerStackValidation.IsValidProblemCode("docker.stack_partial_failure\nsecond line")
        && !DockerStackValidation.IsValidProblemCode(new string('c', 121))
        && !DockerStackValidation.IsValidReference(new string('a', 64)),
        "A problem code or a ledger reference was accepted outside its documented shape.");

    // --- Ledger: durability, replay, per-project exclusion ----------------------------------------
    var ledgerRoot = Path.Combine(root, "stack-ledger");
    var actor = Guid.NewGuid().ToString("D");
    var other = Guid.NewGuid().ToString("D");
    var store = NewStackStore(ledgerRoot, 16);

    var request = DockerStackValidation.Reference("deploy|shop|v1");
    // Deliberately omit the host filesystem and configuration. An unsupported
    // process must never resolve either to find a different installation's ledger.
    using (var host = new ServiceCollection().AddSingleton<IServerModeResolver, TestUserModeResolver>()
        .AddSingleton(DockerStackOperationStore.ForHost).BuildServiceProvider())
    {
        var disabledStore = host.GetRequiredService<DockerStackOperationStore>();
        var leases = new TestResidentBackgroundLeases();
        using var dormant = new DockerStackOperationCoordinator(disabledStore,
            new OperationTestScopeFactory<IDockerComposeService>(() => throw new InvalidOperationException()),
            Options.Create(new DockerComposeOptions()), new TestApplicationLifetime(), new CaptureOperationalEvents(),
            NullLogger<DockerStackOperationCoordinator>.Instance, leases);
        await dormant.StartAsync(default);
        TestAssert.Assert(!disabledStore.Supported && !dormant.HasResponsibility && leases.Acquired == 0 &&
            CaptureStackFailure(() => disabledStore.Read(), "A disabled host exposed a Compose ledger.").ProblemCode ==
                DockerStackProblem.StoreUnavailable, "A disabled host took responsibility for Compose recovery.");
        await dormant.StopAsync(default);
    }

    var protectedRoot = Path.Combine(root, "stack-protected");
    var protectedStore = NewStackStore(protectedRoot, 4);
    var path = Path.Combine(protectedRoot, "stack-operations.json");
    File.WriteAllText(path + ".tmp", "unrelated");
    protectedStore.Create("ledger", DockerStackOperationKind.Stop, actor, "guard-1", request, out _);
    TestAssert.Assert(File.ReadAllText(path + ".tmp") == "unrelated", "A fixed staging path was overwritten.");
    var stale = NewStackStore(protectedRoot, 4);
    protectedStore.Create("second", DockerStackOperationKind.Stop, actor, "guard-2", request, out _);
    var latest = File.ReadAllBytes(path);
    TestAssert.Assert(CaptureStackFailure(() => stale.Create("third", DockerStackOperationKind.Stop,
        actor, "guard-3", request, out _), "A stale writer replaced the current ledger.").ProblemCode
        == DockerStackProblem.StoreUnavailable && latest.SequenceEqual(File.ReadAllBytes(path))
        && Directory.GetFiles(protectedRoot, "*.tmp").Length == 1, "A stale writer lost receipts or left debris.");
    File.Move(path, path + ".saved");
    TestAssert.Assert(CaptureStackFailure(() => protectedStore.Create("fourth", DockerStackOperationKind.Stop,
        actor, "guard-4", request, out _), "A missing ledger was recreated.").ProblemCode
        == DockerStackProblem.StoreUnavailable && !File.Exists(path), "Missing authority was ignored.");
    Directory.CreateDirectory(path);
    TestAssert.Assert(CaptureStackFailure(() => NewStackStore(protectedRoot, 4).Read(),
        "A directory became an empty ledger.").ProblemCode == DockerStackProblem.StoreUnavailable,
        "An invalid ledger path bypassed recovery.");
    if (OperatingSystem.IsLinux())
    {
        Directory.Delete(path);
        File.CreateSymbolicLink(path, path + ".missing");
        TestAssert.Assert(CaptureStackFailure(() => NewStackStore(protectedRoot, 4).Read(),
            "A dangling ledger was ignored.").ProblemCode == DockerStackProblem.StoreUnavailable,
            "A dangling ledger bypassed recovery.");
        var alias = Path.Combine(root, "stack-alias");
        Directory.CreateSymbolicLink(alias, ledgerRoot);
        TestAssert.Assert(CaptureStackFailure(() => NewStackStore(alias, 4).Read(),
            "An alias became a ledger root.").ProblemCode == DockerStackProblem.StoreUnavailable,
            "A directory link bypassed recovery.");
    }

    var created = store.Create("shop", DockerStackOperationKind.Deploy, actor, "key-1", request, out var wasCreated);
    TestAssert.Assert(wasCreated && DockerStackOperationStore.Active(created.Operation) && created.Operation.Cancellable
        && created.Operation.ProblemCode is null && created.Operation.Services.Count == 0,
        "A submitted deployment was not recorded as an active, cancellable operation with no claimed outcome.");

    // The actor is stored hashed: a ledger that names identities is a ledger that leaks them.
    TestAssert.Assert(created.ActorReference.Length == 64 && !created.ActorReference.Contains(actor, StringComparison.OrdinalIgnoreCase)
        && created.IdempotencyReference != DockerStackValidation.Reference("key-1"),
        "The operation ledger stored an actor or an idempotency key in a recoverable form.");

    var replay = store.Create("shop", DockerStackOperationKind.Deploy, actor, "key-1", request, out var replayedCreated);
    TestAssert.Assert(!replayedCreated && replay.Operation.OperationId == created.Operation.OperationId,
        "A retried submission created a second operation instead of returning the first.");

    // The same key with a different request is a conflict, not a replay: otherwise an approval given
    // for one document would be silently applied to another.
    var keyConflict = CaptureStackFailure(() => store.Create("shop", DockerStackOperationKind.Deploy, actor, "key-1",
        DockerStackValidation.Reference("deploy|shop|v2"), out _),
        "Reusing an idempotency key for a different request was accepted.");
    TestAssert.Assert(keyConflict.ProblemCode == DockerStackProblem.IdempotencyConflict,
        "A reused idempotency key did not report a conflict.");

    var projectConflict = CaptureStackFailure(() => store.Create("shop", DockerStackOperationKind.Stop, actor, "key-2",
        DockerStackValidation.Reference("stop|shop|False"), out _),
        "A second change to a project with an active operation was queued.");
    TestAssert.Assert(projectConflict.ProblemCode == DockerStackProblem.OperationConflict,
        "A concurrent change to one project did not report an operation conflict.");

    // Exclusion is per project, not global: an independent project keeps running beside it.
    var parallel = store.Create("warehouse", DockerStackOperationKind.Deploy, other, "key-3",
        DockerStackValidation.Reference("deploy|warehouse|v1"), out var parallelCreated);
    TestAssert.Assert(parallelCreated
        && store.GetActive("shop")?.Operation.OperationId == created.Operation.OperationId
        && store.GetActive("warehouse")?.Operation.OperationId == parallel.Operation.OperationId,
        "Per-project exclusion was applied globally, or an active operation could not be found.");

    // --- The record outlives the process ---------------------------------------------------------
    var reopened = NewStackStore(ledgerRoot, 16);
    TestAssert.Assert(reopened.Get(created.Operation.OperationId)?.Operation.ProjectName == "shop"
        && reopened.GetActive("shop")?.Operation.OperationId == created.Operation.OperationId,
        "The operation ledger did not survive a restart, so a reconnecting client would lose the record.");

    // Diagnostics are sanitized and bounded here, and a dropped head is recorded rather than implied.
    reopened.Update(created.Operation.OperationId, operation => operation with
    {
        State = DockerStackOperationState.Succeeded,
        Stage = DockerStackOperationStage.Completed,
        CompletedAt = DateTimeOffset.UtcNow,
        Cancellable = false,
    }, "completed", [.. Enumerable.Range(0, 200).Select(index => $"line {index}")]);
    TestAssert.Assert(!DockerStackOperationStore.Active(reopened.Get(created.Operation.OperationId)!.Operation),
        "A completed operation was still reported as active.");

    var diagnostics = reopened.Diagnostics(created.Operation.OperationId);
    TestAssert.Assert(diagnostics.Length == 120 && diagnostics[^1] == "line 199"
        && reopened.DiagnosticsTruncated(created.Operation.OperationId),
        "Bounded diagnostics dropped the tail instead of the head, or did not report the truncation.");

    // A terminal operation frees its project again, and the history stays newest-first.
    await Task.Delay(20);
    var second = reopened.Create("shop", DockerStackOperationKind.Start, actor, "key-4",
        DockerStackValidation.Reference("start|shop|False"), out var secondCreated);
    var shopHistory = reopened.History("shop", 10);
    TestAssert.Assert(secondCreated && shopHistory.Length == 2 && shopHistory[0].Operation.OperationId == second.Operation.OperationId,
        "A terminal operation still blocked its project, or the history is not newest-first.");
    TestAssert.Assert(reopened.History("warehouse", 1).Length == 1 && reopened.History("shop", 1).Length == 1,
        "The history ignored its limit or returned another project's operations.");

    // Sanitization and the per-line bound are independent of where a line sits in the log: binding the
    // bound to the line's index would silently truncate the head of every operation's output.
    reopened.Update(second.Operation.OperationId, operation => operation with
    {
        State = DockerStackOperationState.Succeeded,
        Stage = DockerStackOperationStage.Completed,
        CompletedAt = DateTimeOffset.UtcNow,
        Cancellable = false,
    }, "completed", ["auth-token: super-secret-value", new string('x', 900)]);
    var perLine = reopened.Diagnostics(second.Operation.OperationId);
    TestAssert.Assert(perLine.Length == 2
        && perLine[0].Contains("[REDACTED]", StringComparison.Ordinal)
        && !perLine[0].Contains("super-secret-value", StringComparison.Ordinal)
        && perLine[1].Length == 513 && perLine[1].EndsWith('…'),
        $"Diagnostic lines were not sanitized and bounded per line: {string.Join(", ", perLine.Select(line => line.Length.ToString()))}");

    // --- Coordinator: admission, idempotency, and outcome classification --------------------------
    var coordinatorRoot = Path.Combine(root, "stack-coordinator");
    var compose = new FakeComposeService();
    var events = new CaptureOperationalEvents();
    var coordinator = NewStackCoordinator(coordinatorRoot, compose, new TestApplicationLifetime(), 16, events);

    const string shopYaml = "services:\n  web:\n    image: nginx:alpine\n  db:\n    image: postgres:16-alpine\n";
    var deployKey = Guid.NewGuid().ToString("N");
    DockerStackDeployRequest Deploy(string project, string yaml) =>
        new(new DockerStackDefinitionDto(project, yaml), DockerStackValidation.DraftVersion(project, yaml, new string('A', 64)));

    // Nothing is admitted before startup reconciliation has finished: an operation that is accepted
    // and then never run is worse than a refusal.
    var notReady = await CaptureStackFailureAsync(async () => (await coordinator.DeployAsync(static () => Task.FromResult(true), Deploy("shop", shopYaml), actor, deployKey)),
        "An operation was admitted before the coordinator was ready.");
    TestAssert.Assert(notReady.ProblemCode == DockerStackProblem.StoreUnavailable,
        "A coordinator that had not reconciled yet did not refuse the submission.");

    // An approval is bound to one exact document.
    var edited = await CaptureStackFailureAsync(async () => (await coordinator.DeployAsync(static () => Task.FromResult(true),
        new DockerStackDeployRequest(new DockerStackDefinitionDto("shop", shopYaml),
            DockerStackValidation.DefinitionVersion("shop", shopYaml + "  # edited\n")), actor, Guid.NewGuid().ToString("N"))),
        "A deployment whose source changed after the preview was accepted.");
    TestAssert.Assert(edited.ProblemCode == DockerStackProblem.DefinitionChanged,
        "A submission that no longer matched its approved definition was not refused.");

    // The import subset is enforced before anything is recorded, and nothing is silently rewritten.
    const string buildYaml = "services:\n  web:\n    build: .\n";
    var unsupported = await CaptureStackFailureAsync(async () => (await coordinator.DeployAsync(static () => Task.FromResult(true), Deploy("shop", buildYaml), actor, Guid.NewGuid().ToString("N"))),
        "An unsupported Compose document was queued.");
    TestAssert.Assert(unsupported.ProblemCode == DockerStackProblem.FeatureUnsupported,
        "An unsupported Compose feature was not refused with the shared feature code.");

    await coordinator.StartAsync(CancellationToken.None);

    foreach (var action in new Func<Task>[]
    {
        () => coordinator.DeployAsync(static () => Task.FromResult(false), Deploy("shop", shopYaml), actor, deployKey),
        () => coordinator.ApplyActionAsync(static () => Task.FromResult(false), "shop", DockerStackOperationKind.Stop,
            new string('A', 64), true, actor, deployKey)
    })
    {
        try { await action(); throw new Exception("Revoked Compose operation was accepted."); }
        catch (UnauthorizedAccessException) { }
        TestAssert.Assert(coordinator.GetByRequest(actor, deployKey) == null && coordinator.GetActive("shop") == null &&
            compose.DeployCalls == 0, "Revoked Compose operation acquired a receipt or dispatched.");
    }
    Console.WriteLine("PASS Compose deploy and project stop denied after work admission without durable receipt.");

    // A mutation without a usable idempotency key can never be replayed, so it is refused outright.
    foreach (var badKey in new[] { string.Empty, "   ", new string('k', 129), "key\nwith-newline" })
    {
        var missingKey = await CaptureStackFailureAsync(async () => (await coordinator.DeployAsync(static () => Task.FromResult(true), Deploy("shop", shopYaml), actor, badKey)),
            "A submission without a usable idempotency key was admitted.");
        TestAssert.Assert(missingKey.ProblemCode == DockerStackProblem.IdempotencyRequired,
            "A missing or malformed idempotency key did not report the idempotency requirement.");
    }

    compose.PreviewServices = ["web", "db"];
    compose.Observed = [RunningService("web"), RunningService("db")];
    compose.NextResult = new DockerStackMutationResult(true, string.Empty, ["Container shop-web-1 Started"]);
    using (LocalEngineWrites.TryBuild() ?? throw new Exception("Unexpected Docker work"))
    {
        var busy = await CaptureStackFailureAsync(() => coordinator.DeployAsync(static () => Task.FromResult(true), Deploy("shop", shopYaml), actor, deployKey),
            "Compose accepted a deployment during a Git build.");
        TestAssert.Assert(busy.ProblemCode == DockerStackProblem.OperationConflict &&
            coordinator.GetByRequest(actor, deployKey) == null && compose.DeployCalls == 0,
            "Refused Compose deployment created a receipt or dispatched.");
    }
    var submitted = (await coordinator.DeployAsync(static () => Task.FromResult(true), Deploy("shop", shopYaml), actor, deployKey));
    TestAssert.Assert(submitted.State == DockerStackOperationState.Queued && submitted.Stage == DockerStackOperationStage.Queued,
        "A submitted deployment was not answered with its queued record.");
    var deployed = await AwaitTerminalOperationAsync(coordinator, submitted.OperationId);
    TestAssert.Assert(deployed.State == DockerStackOperationState.Succeeded && deployed.ProblemCode is null
        && deployed.RecoveryProblemCode is null && !deployed.Cancellable
        && deployed.Services.Select(service => service.Service).OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(["db", "web"]),
        "A successful deployment was not classified over the services actually observed.");

    DockerStackOperationDto replayedDeployment;
    using (LocalEngineWrites.TryBuild() ?? throw new Exception("Compose lease leaked"))
        replayedDeployment = await coordinator.DeployAsync(static () => Task.FromResult(true), Deploy("shop", shopYaml), actor, deployKey);
    Console.WriteLine("PASS Compose busy without queue or dispatch, same key accepted after Git drain and replayable during build");
    TestAssert.Assert(replayedDeployment.OperationId == submitted.OperationId,
        "Replaying an idempotency key started a second deployment of the same project.");

    var previousDispatches = compose.DeployCalls;
    var staleDraft = Deploy("drift", shopYaml);
    var refused = await coordinator.DeployAsync(static () => Task.FromResult(true), staleDraft with
    {
        DefinitionVersion = DockerStackValidation.DraftVersion("drift", shopYaml, new string('B', 64))
    }, actor, Guid.NewGuid().ToString("N"));
    var unchanged = await AwaitTerminalOperationAsync(coordinator, refused.OperationId);
    TestAssert.Assert(unchanged.State == DockerStackOperationState.Failed &&
        unchanged.ProblemCode == DockerStackProblem.DefinitionChanged && unchanged.RecoveryProblemCode == null &&
        unchanged.Services.Count == 2 && compose.DeployCalls == previousDispatches,
        "An existing project during stale preview rejection is not partial execution.");

    var managedRelease = RelaxKonOS.Server.ApplicationDeployments.ApplicationCatalog.Require("fixture-web-db-plan", "1.0.0");
    var managedPlan = managedRelease.CompileTopology(Guid.NewGuid(), 18083);
    var appOperationId = Guid.NewGuid();
    const string fixturePassword = "sensitive-compose-fixture";
    var environment = new Dictionary<string, IReadOnlyDictionary<string, string>>
    {
        ["web"] = new Dictionary<string, string> { ["DB_PASSWORD"] = fixturePassword },
        ["db"] = new Dictionary<string, string> { ["POSTGRES_PASSWORD"] = fixturePassword },
    };
    var child = await coordinator.DeployManagedAsync(managedPlan, environment, appOperationId, "secret-version-1");
    var cancelManaged = CaptureStackFailure(() => coordinator.Cancel(child.OperationId, "cancel-managed"),
        "The Docker Manager cancelled an application-owned Compose operation.");
    var managedTerminal = await AwaitTerminalOperationAsync(coordinator, child.OperationId);
    TestAssert.Assert(!child.Cancellable && cancelManaged.ProblemCode == DockerStackProblem.ApplicationResourceManaged
        && managedTerminal.State == DockerStackOperationState.Succeeded && compose.ManagedDeployCalls == 1,
        "The coordinator must dispatch the typed deployment and prevent generic cancellation.");
    var managedReplay = await coordinator.DeployManagedAsync(managedPlan, environment, appOperationId, "secret-version-1");
    var differentCredentials = await CaptureStackFailureAsync(
        () => coordinator.DeployManagedAsync(managedPlan, environment, appOperationId, "secret-version-2"),
        "A managed operation key was reused with a different credential revision.");
    using (var reopenedManaged = NewStackCoordinator(coordinatorRoot, compose, new TestApplicationLifetime(), 16))
    {
        var definition = managedPlan.RenderDeployment(out _, environment);
        TestAssert.Assert(reopenedManaged.GetManagedByRequest(managedPlan.InstanceId, appOperationId,
                DockerStackValidation.DefinitionVersion(definition.Name, definition.ComposeYaml),
                DockerStackValidation.Reference("secret-version-1"))?.OperationId == child.OperationId
            && reopenedManaged.GetByRequest(actor, appOperationId.ToString("N")) is null,
            "Reopening the ledger must find the original child by application identity and request key only.");
    }
    TestAssert.Assert(managedReplay.OperationId == child.OperationId && compose.ManagedDeployCalls == 1
        && differentCredentials.ProblemCode == DockerStackProblem.IdempotencyConflict
        && Directory.EnumerateFiles(coordinatorRoot).All(path => !File.ReadAllText(path).Contains(fixturePassword, StringComparison.Ordinal)),
        "Managed replays must preserve the child receipt, bind credential revision, and keep values out of storage.");

    // The command succeeded but a service is not in its desired state: that is a partial failure, and
    // the operator has to choose between retrying, stopping, or removing the project.
    const string portalYaml = "services:\n  web:\n    image: nginx:alpine\n  cache:\n    image: redis:7-alpine\n";
    compose.PreviewServices = ["web", "cache"];
    compose.Observed = [RunningService("web"), StoppedService("cache")];
    compose.NextResult = new DockerStackMutationResult(true, string.Empty, ["cache failed to start"]);
    var partial = await AwaitTerminalOperationAsync(coordinator,
        (await coordinator.DeployAsync(static () => Task.FromResult(true), Deploy("portal", portalYaml), actor, Guid.NewGuid().ToString("N"))).OperationId);
    TestAssert.Assert(partial.State == DockerStackOperationState.PartialFailed
        && partial.ProblemCode == DockerStackProblem.PartialFailure
        && partial.RecoveryProblemCode is null
        && partial.Services.Any(service => service.Service == "cache" && service.State == "exited"),
        "A deployment that left a service down was reported as a success instead of a partial failure.");

    // A failure with nothing running is a plain failure; the same failure with containers left behind
    // is a partial one, because doing nothing is then not an option.
    const string brokenYaml = "services:\n  web:\n    image: nginx:alpine\n";
    compose.PreviewServices = ["web"];
    compose.Observed = [];
    compose.NextResult = new DockerStackMutationResult(false, DockerStackProblem.ComposeFailed, ["no such image"]);
    var broken = await AwaitTerminalOperationAsync(coordinator,
        (await coordinator.DeployAsync(static () => Task.FromResult(true), Deploy("broken", brokenYaml), actor, Guid.NewGuid().ToString("N"))).OperationId);
    TestAssert.Assert(broken.State == DockerStackOperationState.Failed
        && broken.ProblemCode == DockerStackProblem.ComposeFailed && broken.RecoveryProblemCode is null
        && broken.Services.Count == 0,
        "A failed deployment that left nothing running was not reported as a plain failure.");

    compose.Observed = [RunningService("web")];
    var halfApplied = await AwaitTerminalOperationAsync(coordinator,
        (await coordinator.DeployAsync(static () => Task.FromResult(true), Deploy("half", brokenYaml), actor, Guid.NewGuid().ToString("N"))).OperationId);
    TestAssert.Assert(halfApplied.State == DockerStackOperationState.PartialFailed
        && halfApplied.ProblemCode == DockerStackProblem.ComposeFailed
        && halfApplied.RecoveryProblemCode == DockerStackProblem.PartialFailure,
        "A failed deployment that left containers running did not report a partial failure with a recovery code.");

    // Removing a project needs an explicit confirmation, and the flag is part of the request identity.
    var unconfirmedDelete = await CaptureStackFailureAsync(async () =>
        (await coordinator.ApplyActionAsync(static () => Task.FromResult(true), "shop", DockerStackOperationKind.Delete, new string('A', 64), confirmed: false, actor, Guid.NewGuid().ToString("N"))),
        "A project removal without confirmation was queued.");
    TestAssert.Assert(unconfirmedDelete.ProblemCode == DockerStackProblem.ConfirmationRequired,
        "An unconfirmed project removal did not report the confirmation requirement.");

    compose.Observed = [];
    compose.NextResult = new DockerStackMutationResult(true, string.Empty, ["removed"]);
    var removed = await AwaitTerminalOperationAsync(coordinator,
        (await coordinator.ApplyActionAsync(static () => Task.FromResult(true), "shop", DockerStackOperationKind.Delete, new string('A', 64), confirmed: true, actor, Guid.NewGuid().ToString("N"))).OperationId);
    TestAssert.Assert(removed.State == DockerStackOperationState.Succeeded && removed.Kind == DockerStackOperationKind.Delete
        && compose.AppliedActions.Contains(DockerStackOperationKind.Delete),
        "A confirmed project removal was not executed, or was not classified as a success.");

    // Stopping is verified against the running set, so a service that stayed up is a partial failure.
    compose.Observed = [RunningService("web"), StoppedService("db")];
    compose.NextResult = new DockerStackMutationResult(true, string.Empty, ["stopped"]);
    var stoppedLoudly = await AwaitTerminalOperationAsync(coordinator,
        (await coordinator.ApplyActionAsync(static () => Task.FromResult(true), "legacy", DockerStackOperationKind.Stop, new string('A', 64), confirmed: true, actor, Guid.NewGuid().ToString("N"))).OperationId);
    TestAssert.Assert(stoppedLoudly.State == DockerStackOperationState.PartialFailed
        && stoppedLoudly.ProblemCode == DockerStackProblem.PartialFailure && stoppedLoudly.RecoveryProblemCode is null,
        "A stop that left a service running was reported as a success.");

    compose.Observed = [StoppedService("web")];
    var stoppedQuietly = await AwaitTerminalOperationAsync(coordinator,
        (await coordinator.ApplyActionAsync(static () => Task.FromResult(true), "legacy", DockerStackOperationKind.Stop, new string('A', 64), confirmed: true, actor, Guid.NewGuid().ToString("N"))).OperationId);
    TestAssert.Assert(stoppedQuietly.State == DockerStackOperationState.Succeeded,
        "A stop that left nothing running was not reported as a success.");
    await events.WaitForAsync(stoppedQuietly.OperationId);
    var failedSignal = events.Signals.Single(signal => signal.OperationId == stoppedLoudly.OperationId);
    var recoveredSignal = events.Signals.Single(signal => signal.OperationId == stoppedQuietly.OperationId);
    TestAssert.Assert(failedSignal.Type == "docker.operation_failed" && !failedSignal.IsRecovery
        && failedSignal.ProblemCode == DockerStackProblem.PartialFailure
        && recoveredSignal.Type == failedSignal.Type && recoveredSignal.IsRecovery
        && recoveredSignal.ResourceId == failedSignal.ResourceId
        && recoveredSignal.ProblemCode == "docker.recovered"
        && failedSignal.Evidence is null && recoveredSignal.Evidence is null,
        "Compose failure and verified recovery were not published as a safe, deduplicated project alert.");
    TestAssert.Assert(events.Signals.Count(signal => signal.OperationId == submitted.OperationId) == 1,
        "An idempotent Compose replay published a second terminal event.");

    // --- Reads: history, diagnostics, and the refusals that go with them --------------------------
    var history = coordinator.History("portal", 10);
    TestAssert.Assert(history.Count == 1 && history[0].OperationId == partial.OperationId,
        "The project operation history did not return the durable records of exactly that project.");
    TestAssert.Assert(coordinator.GetActive("portal") is null && coordinator.GetActive("legacy") is null,
        "A terminal operation was still reported as the project's active one.");

    var recorded = coordinator.Diagnostics(partial.OperationId);
    TestAssert.Assert(recorded.Lines.Any(line => line.Contains("cache failed to start", StringComparison.Ordinal))
        && recorded.Lines.Any(line => line.Contains("not in their desired state", StringComparison.Ordinal)),
        $"The diagnostics of a partial failure did not carry the command output and the classification note: {string.Join(" | ", recorded.Lines)}");

    var invalidName = CaptureStackFailure(() => coordinator.History("no/such", 10),
        "An invalid project name was accepted by the history route.");
    TestAssert.Assert(invalidName.ProblemCode == DockerStackProblem.InvalidName,
        "An invalid project name did not report the name problem.");

    var absent = CaptureStackFailure(() => coordinator.Diagnostics(Guid.NewGuid()),
        "Diagnostics for an unknown operation were returned.");
    TestAssert.Assert(absent.ProblemCode == DockerStackProblem.OperationNotFound && absent.StatusCode == 404,
        "Diagnostics for an unknown operation did not report a missing operation.");

    // --- Cancellation: requested immediately, acknowledged by the worker that stops --------------
    const string cancelYaml = "services:\n  web:\n    image: nginx:alpine\n";
    compose.PreviewServices = ["web"];
    compose.Observed = [StoppedService("web")];
    compose.BlockOnDeploy = true;
    var cancellable = (await coordinator.DeployAsync(static () => Task.FromResult(true), Deploy("cancelme", cancelYaml), actor, Guid.NewGuid().ToString("N")));
    await AwaitRunningOperationAsync(coordinator, cancellable.OperationId);
    var cancellation = coordinator.Cancel(cancellable.OperationId, Guid.NewGuid().ToString("N"));
    TestAssert.Assert(!cancellation.Cancellable && DockerStackOperationStore.Active(cancellation),
        "A cancellation request did not immediately mark the operation as no longer cancellable.");

    compose.BlockOnDeploy = false;
    compose.ReleaseDeploy();
    var cancelled = await AwaitTerminalOperationAsync(coordinator, cancellable.OperationId);
    TestAssert.Assert(cancelled.State == DockerStackOperationState.Cancelled
        && cancelled.ProblemCode == DockerStackProblem.Cancelled,
        "A cancelled operation did not end in the cancelled state.");
    TestAssert.Assert(events.Signals.All(signal => signal.OperationId != cancelled.OperationId),
        "A cancellation was published as a verified recovery or failure.");

    // Losing the first observation must retain the original live work and prohibit another mutation.
    compose.ObservationUnavailable = true;
    var priorActions = compose.AppliedActions.Count;
    var liveRecovery = await coordinator.ApplyActionAsync(static () => Task.FromResult(true), "observing", DockerStackOperationKind.Stop, new string('A', 64), true, actor, "key-live");
    using (var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
    {
        while (coordinator.Get(liveRecovery.OperationId) is not { State: DockerStackOperationState.Running,
                   Stage: DockerStackOperationStage.Observing, Cancellable: false })
            await Task.Delay(10, budget.Token);
    }
    TestAssert.Assert(coordinator.HasResponsibility
        && (await coordinator.ApplyActionAsync(static () => Task.FromResult(true), "observing", DockerStackOperationKind.Stop, new string('A', 64), true, actor, "key-live")).OperationId == liveRecovery.OperationId,
        "A live observation outage lost the original receipt or work lease.");
    var liveConflict = await CaptureStackFailureAsync(() => coordinator.ApplyActionAsync(static () => Task.FromResult(true), "observing", DockerStackOperationKind.Stop, new string('A', 64), true, actor, "key-conflict"),
        "A new operation was admitted before the original observation finished.");
    TestAssert.Assert(liveConflict.ProblemCode == DockerStackProblem.OperationConflict, "An observation outage removed project exclusion.");
    compose.ObservationUnavailable = false;
    var observedAfterOutage = await AwaitTerminalOperationAsync(coordinator, liveRecovery.OperationId);
    TestAssert.Assert(observedAfterOutage.State == DockerStackOperationState.Interrupted && observedAfterOutage.Services.Count == 1
        && compose.AppliedActions.Count == priorActions + 1, "Live recovery must observe the original operation without a second mutation.");

    var observing = compose.HoldNextObservation();
    var cancelledDuringObservation = await coordinator.ApplyActionAsync(static () => Task.FromResult(true), "observing", DockerStackOperationKind.Stop, new string('A', 64), true, actor, "key-cancel-observation");
    await observing.WaitAsync(TimeSpan.FromSeconds(10));
    compose.ObservationUnavailable = true;
    var acknowledgement = coordinator.Cancel(cancelledDuringObservation.OperationId, "key-cancel-ack");
    TestAssert.Assert(acknowledgement is { State: DockerStackOperationState.Running, Cancellable: false },
        "Cancellation did not preserve the in-flight observation receipt.");
    using (var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
    {
        while (!coordinator.Diagnostics(acknowledgement.OperationId).Lines.Any(line => line.Contains("Engine observation was unavailable", StringComparison.Ordinal)))
            await Task.Delay(10, budget.Token);
    }
    TestAssert.Assert(coordinator.HasResponsibility && coordinator.GetActive("observing")?.OperationId == acknowledgement.OperationId,
        "Cancelling while the Engine is offline lost the original project or work lease.");
    compose.ObservationUnavailable = false;
    var recoveredCancellation = await AwaitTerminalOperationAsync(coordinator, acknowledgement.OperationId);
    TestAssert.Assert(recoveredCancellation.State == DockerStackOperationState.Interrupted && recoveredCancellation.Services.Count == 1
        && compose.AppliedActions.Count == priorActions + 2, "The cancelled observation must recover without replaying its mutation.");

    // --- Startup reconciliation: observed, never replayed ----------------------------------------
    var recoveryRoot = Path.Combine(root, "stack-recovery");
    var recoveryStore = NewStackStore(recoveryRoot, 16);
    var originalRequest = Deploy("leftover", shopYaml);
    var interrupted = recoveryStore.Create("leftover", DockerStackOperationKind.Deploy, actor, "key-r1",
        DockerStackValidation.Reference($"{DockerStackOperationKind.Deploy}|leftover|{originalRequest.DefinitionVersion}"), out _).Operation;
    recoveryStore.Update(interrupted.OperationId, operation => operation with
    {
        State = DockerStackOperationState.Running,
        Stage = DockerStackOperationStage.Observing,
        StartedAt = DateTimeOffset.UtcNow,
    }, "started");
    // A queued change that never started is equally unverifiable, and must not claim observations.
    var neverStarted = recoveryStore.Create("waiting", DockerStackOperationKind.Deploy, actor, "key-r2",
        DockerStackValidation.Reference("deploy|waiting|v1"), out _).Operation;

    var recoveryCompose = new FakeComposeService { Observed = [RunningService("web")], ObservationUnavailable = true };
    using var recoveryCoordinator = NewStackCoordinator(recoveryRoot, recoveryCompose, new TestApplicationLifetime(), 16);
    await recoveryCoordinator.StartAsync(CancellationToken.None);

    TestAssert.Assert(recoveryCoordinator.HasResponsibility
        && recoveryStore.Get(interrupted.OperationId)?.Operation.State == DockerStackOperationState.Running
        && (await recoveryCoordinator.DeployAsync(static () => Task.FromResult(true), originalRequest, actor, "key-r1")).OperationId == interrupted.OperationId,
        "An unavailable Engine must preserve the original active receipt and recovery work lease.");
    var recoveryConflict = await CaptureStackFailureAsync(() => recoveryCoordinator.DeployAsync(static () => Task.FromResult(true), originalRequest, actor, "key-r3"),
        "A new operation was admitted for a project with an unobserved outcome.");
    TestAssert.Assert(recoveryConflict.ProblemCode == DockerStackProblem.OperationConflict,
        "Startup reconciliation did not protect the affected project during an outage.");
    await recoveryCoordinator.StopAsync(CancellationToken.None);
    TestAssert.Assert(!recoveryCoordinator.HasResponsibility
        && recoveryStore.Get(interrupted.OperationId)?.Operation.State == DockerStackOperationState.Running,
        "Stopping the recovery worker must leave the original receipt for the next owner.");
    using var retryCoordinator = NewStackCoordinator(recoveryRoot, recoveryCompose, new TestApplicationLifetime(), 16);
    await retryCoordinator.StartAsync(CancellationToken.None);
    TestAssert.Assert(retryCoordinator.HasResponsibility, "The new owner did not take responsibility for the original pending receipt.");
    recoveryCompose.ObservationUnavailable = false;
    var reconciled = await AwaitTerminalOperationAsync(retryCoordinator, interrupted.OperationId);
    await retryCoordinator.StopAsync(CancellationToken.None);
    TestAssert.Assert(reconciled.State == DockerStackOperationState.Interrupted
        && reconciled.ProblemCode == DockerStackProblem.Interrupted
        && !reconciled.Cancellable
        && reconciled.Services.Any(service => service.Service == "web")
        && reconciled.RecoveryProblemCode is null && !retryCoordinator.HasResponsibility,
        "A deployment interrupted by a restart was not reported as unverified over the services actually observed.");

    var reconciledNeverStarted = retryCoordinator.Get(neverStarted.OperationId)!;
    TestAssert.Assert(reconciledNeverStarted.State == DockerStackOperationState.Interrupted
        && reconciledNeverStarted.Services.Count == 0
        && reconciledNeverStarted.RecoveryProblemCode == DockerStackProblem.PartialFailure,
        "A queued operation that never started was reconciled into a claimed state, or without a recovery action.");

    // The whole point of reconciliation: nothing was replayed, and the only call was an observation.
    TestAssert.Assert(recoveryCompose.DeployCalls == 0 && recoveryCompose.AppliedActions.Count == 0
        && recoveryCompose.ListServicesCalls >= 3,
        "A restart replayed an interrupted operation instead of only observing the project.");

    Console.WriteLine("PASS DOCKER STACK: durable ledger, idempotent replay, per-project exclusion, "
        + "partial-failure classification, cancellation, and restart reconciliation verified.");
}
}
