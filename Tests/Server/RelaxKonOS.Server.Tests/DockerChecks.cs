using RelaxKonOS.ServerModule.Docker.Contracts;

internal static partial class DockerChecks
{
    internal static void VerifyComposeSubsetValidation()
    {
        const string supported = "services:\n  web:\n    image: nginx:alpine\n    volumes:\n      - site-data:/usr/share/nginx/html\nvolumes:\n  site-data:\nnetworks:\n  default:\n";
        TestAssert.Assert(DockerComposeSubsetValidation.IsSupported(supported, out var accepted) && accepted.Length == 0,
            "The Android Compose subset rejected an image service with a named volume.");

        // `$$` is Compose's escape for a literal dollar and a comment is never interpolated (Compose
        // substitutes the parsed document, not the raw text), so neither is a variable reference.
        foreach (var escaped in new[]
        {
            "services:\n  web:\n    image: nginx\n    command: [\"sh\", \"-c\", \"echo $$HOME\"]\n",
            "services:\n  web:\n    image: nginx\n# TOKEN: ${AD04_COMMENT_VAR}\n",
        })
        {
            TestAssert.Assert(DockerComposeSubsetValidation.IsSupported(escaped, out var escapeProblem) && escapeProblem.Length == 0,
                "The Android Compose subset rejected an escaped dollar or a comment as an unresolved variable.");
        }

        foreach (var rejected in new[]
        {
            "services:\n  web:\n    build: .\n",
            "services:\n  web:\n    image: nginx\n    privileged: true\n",
            "services:\n  web:\n    image: nginx\n    volumes:\n      - /var/run/docker.sock:/var/run/docker.sock\n",
            "services:\n  web:\n    image: nginx\n    volumes:\n      - ./site:/usr/share/nginx/html\n",
            "services:\n  web:\n    image: nginx\n    volumes:\n      - type: bind\n        source: site\n        target: /usr/share/nginx/html\n",
            "volumes:\n  shared:\n    external: true\n",
        })
        {
            TestAssert.Assert(!DockerComposeSubsetValidation.IsSupported(rejected, out var problem)
                && problem == DockerComposeSubsetValidation.UnsupportedFeature,
                "The Android Compose subset accepted an unsupported or dangerous source feature.");
        }

        // `docker compose config` substitutes an unset variable with an empty string and still exits 0,
        // so admitting any of these would deploy a project built from values the operator never saw.
        // The `$$` escape and a trailing quoted `#` are what separate a real reference from literal text.
        foreach (var rejected in new[]
        {
            "services:\n  web:\n    image: nginx\n    environment:\n      TOKEN: ${AD04_UNSET}\n",
            "services:\n  web:\n    image: nginx\n    environment:\n      TOKEN: $AD04_UNSET\n",
            "services:\n  web:\n    image: nginx\n    environment:\n      TOKEN: ${AD04_UNSET:-fallback}\n",
            "services:\n  web:\n    image: nginx\n    environment:\n      TOKEN: ${AD04_UNSET:?required}\n",
            "services:\n  web:\n    image: nginx\n    container_name: \"web-${AD04_UNSET}\"\n",
            "services:\n  web:\n    image: nginx\n    labels:\n      note: \"before#${AD04_UNSET}\"\n",
        })
        {
            TestAssert.Assert(!DockerComposeSubsetValidation.IsSupported(rejected, out var problem)
                && problem == DockerStackProblem.VariableUnresolved,
                "The Android Compose subset accepted a variable reference the server has no value for.");
        }

        using var ordinary = System.Text.Json.JsonDocument.Parse("""
            {"name":"ordinary","services":{"web":{"image":"nginx:alpine","volumes":[{"type":"volume","source":"data","target":"/data"}]}},
             "volumes":{"data":{"name":"ordinary_data"}},"networks":{"default":{"name":"ordinary_default"}}}
            """);
        DockerComposeSubsetValidation.RequireUnmanagedConfiguration(ordinary.RootElement);
        foreach (var (configuration, problem) in new[]
        {
            ("""{"services":{"web":{"container_name":"relaxkonos-ca-id-web"}}}""", DockerStackProblem.ApplicationResourceManaged),
            ("""{"volumes":{"alias":{"name":"relaxkonos-ad-id-data"}}}""", DockerStackProblem.ApplicationResourceManaged),
            ("""{"networks":{"alias":{"name":"relaxkonos-ca-id_default"}}}""", DockerStackProblem.ApplicationResourceManaged),
            ("""{"services":{"web":{"labels":{"relaxkonos.owner":"application-deployment"}}}}""", DockerStackProblem.ApplicationResourceManaged),
            ("""{"services":{"web":{"volumes":[{"type":"bind","source":"/var/lib/docker","target":"/data"}]}}}""", DockerStackProblem.FeatureUnsupported),
            ("""{"volumes":{"alias":{"driver_opts":{"device":"/var/lib/docker"}}}}""", DockerStackProblem.FeatureUnsupported),
        })
        {
            using var resolved = System.Text.Json.JsonDocument.Parse(configuration);
            try
            {
                DockerComposeSubsetValidation.RequireUnmanagedConfiguration(resolved.RootElement);
                throw new InvalidOperationException("Resolved Compose configuration crossed the application resource boundary.");
            }
            catch (DockerStackException failure)
            {
                TestAssert.Assert(failure.ProblemCode == problem, "Resolved Compose configuration returned the wrong refusal.");
            }
        }
        Console.WriteLine("Resolved Compose checks passed for resource names, owner labels, host binds, and volume driver options.");
    }

/// <summary>A port that was allocated and released, so nothing is listening on it right now.</summary>
internal static int ReserveUnusedPort()
{
    var probe = new TcpListener(IPAddress.Loopback, 0);
    probe.Start();
    var port = ((IPEndPoint)probe.LocalEndpoint).Port;
    probe.Stop();
    return port;
}

internal static async Task<T> CaptureAsync<T>(Func<Task> action, string message) where T : Exception
{
    try { await action(); }
    catch (T exception) { return exception; }
    throw new InvalidOperationException(message);
}

internal static async Task VerifyDockerEngineControlAsync(string root)
{
    var expected = new DockerDaemonCommand(PrivilegedServiceAction.Stop, true, new string('a', 64));
    var command = JsonSerializer.Serialize(expected);
    TestAssert.Assert(JsonSerializer.Deserialize<DockerDaemonCommand>(command) == expected,
        "Helper command lost its service-instance revision.");
    await CaptureAsync<JsonException>(() => Task.FromResult(JsonSerializer.Deserialize<DockerDaemonCommand>(
        """{"Action":1,"StopActivationSocket":true}""")), "Helper accepted an action without a service revision.");
    var observation = new PrivilegedOperationResult(true, DockerDaemon: new(true, true, expected.ExpectedRevision));
    TestAssert.Assert(JsonSerializer.Deserialize<PrivilegedOperationResult>(JsonSerializer.Serialize(observation))?.DockerDaemon
        == observation.DockerDaemon, "Helper observation lost its revision or activation state.");
    const string socketFailure = "failed to connect to the docker API at unix:///var/run/docker.sock; check if the path is correct and if the daemon is running: dial unix /var/run/docker.sock: connect: ";
    TestAssert.Assert(DockerCliEngineService.LocalSocketUnavailable(socketFailure + "no such file or directory\n")
        && DockerCliEngineService.LocalSocketUnavailable(socketFailure + "connection refused")
        && !DockerCliEngineService.LocalSocketUnavailable(socketFailure + "permission denied")
        && !DockerCliEngineService.LocalSocketUnavailable(socketFailure.Replace("/var/run", "/elsewhere") + "connection refused"),
        "Only the fixed local socket with a connection failure can signal Docker 29 engine unavailability.");
    TestAssert.Assert(DockerApiRoutes.EngineReview == "/api/v1.0/docker/engine-changes/review",
        "The Docker engine action route moved away from the versioned public base.");
    TestAssert.Assert(DockerEngineActionRoutes.Segment(DockerEngineAction.Restart) == "restart"
        && DockerEngineActionRoutes.TryParse("stop", out var parsedStop) && parsedStop == DockerEngineAction.Stop
        && !DockerEngineActionRoutes.TryParse("delete", out _),
        "The engine action segment table no longer maps exactly the supported lifecycle actions.");

    var active = new DockerEngineSnapshot(new(true, true, new string('a', 64)));
    var stopped = new DockerEngineSnapshot(new(false, false, new string('b', 64)));
    TestAssert.Assert(active.Verified(new("stop", true), stopped) &&
        !active.Verified(new("stop", true), new(stopped.Instance with { SocketActive = true })) &&
        stopped.Verified(new("start", false), active) && !active.Verified(new("restart", false), active),
        "A stop must close the activation socket and a restart must replace the service.");
    var daemon = DispatchProxy.Create<IDockerEngineService, StubDockerEngine>();
    var controller = new RecordingDockerEngineHostController();
    var service = new DockerEngineControlService(controller, daemon, NullLogger<DockerEngineControlService>.Instance);

    // An unknown action must not reach the host at all.
    var invalid = await service.ApplyAsync("delete", confirmed: true, controller.Sample);
    TestAssert.Assert(!invalid.Success && invalid.ProblemCode == DockerEngineProblem.InvalidAction
        && invalid.Status is null && controller.Requests.Count == 0,
        "An unsupported engine action reached the host instead of being rejected.");

    // Stop and restart terminate every running container, so neither happens without confirmation.
    foreach (var action in new[] { "stop", "restart" })
    {
        var unconfirmed = await service.ApplyAsync(action, confirmed: false, controller.Sample);
        TestAssert.Assert(!unconfirmed.Success && unconfirmed.ProblemCode == DockerEngineProblem.ConfirmationRequired,
            $"An unconfirmed '{action}' was accepted.");
    }
    TestAssert.Assert(controller.Requests.Count == 0, "An unconfirmed engine action was executed on the host.");

    // Start interrupts nothing, so it needs no confirmation and is passed through unchanged.
    var started = await service.ApplyAsync("start", confirmed: false, controller.Sample);
    TestAssert.Assert(started.Success && started.Status is { IsAvailable: true } && controller.Requests.SequenceEqual([DockerEngineAction.Start]),
        "Starting the engine was blocked, mis-mapped, or reported without the engine state.");

    // A host failure is reported with its own code, and the engine state is still reported.
    controller.Succeed = false;
    var failed = await service.ApplyAsync("restart", confirmed: true, controller.Sample);
    TestAssert.Assert(!failed.Success && failed.ProblemCode == DockerEngineProblem.ActionFailed && failed.Status is not null
        && controller.Requests[^1] == DockerEngineAction.Restart,
        "A failed engine command did not report its problem code, the engine state, or the wrong action.");

    // A platform without a mechanism never touches a host command.
    controller.IsSupported = false;
    var unsupported = await service.ApplyAsync("start", confirmed: false, controller.Sample);
    TestAssert.Assert(!unsupported.Success && unsupported.ProblemCode == DockerEngineProblem.PlatformUnsupported
        && controller.Requests.Count == 2,
        "A platform without an engine mechanism still ran a host command.");

    Console.WriteLine("PASS DOCKER ENGINE: lifecycle route, action mapping, confirmation, host dispatch, and outcome reporting verified.");
}

}
