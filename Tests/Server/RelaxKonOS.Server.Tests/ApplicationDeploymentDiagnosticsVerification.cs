using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.ApplicationDeployments;

/// <summary>
/// Verifies the half of the failure-diagnostics feature that runs without Docker: that the output of
/// the step which produced an operation's outcome is sanitized before it is persisted, bounded rather
/// than unbounded, marked when its head was dropped, and reloadable.
///
/// The reload matters most. The ledger fails closed — any record that stops validating makes the whole
/// domain answer <c>store_unavailable</c> — so a schema change that is written but never read back is a
/// way to take the domain down at the next startup rather than at the moment of the change.
/// </summary>
internal static class ApplicationDeploymentDiagnosticsVerification
{
    private static readonly ApplicationDeploymentOptions Options = new();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string link, string existing, nint security);
    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link(string existing, string link);

    public static void Run(string root)
    {
        var catalogue = ApplicationCatalog.DescribeAll();
        Check(catalogue.Select(template => (template.Id, template.Version)).Distinct().Count() == catalogue.Length
            && catalogue.Any(template => template.Id == "personal-site")
            && catalogue.All(template => template.SchemaVersion == ApplicationCatalog.SchemaVersion
                && template.Trusted
                && template.Source == "built-in"
                && template.SupportedPlatforms.Count > 0
                && template.RequiredCapabilities.Count > 0
                && template.MinimumResources.MemoryBytes is > 0
                && template.Fields.All(field => field.Type is "text" or "number" or "enum" or "secret")),
            "Every built-in catalogue entry must have a verified source and a closed, supported form contract.");

        Check(!ApplicationDeploymentValidation.IsPinnedImageReference("nginx")
            && !ApplicationDeploymentValidation.IsPinnedImageReference("registry.example:5000/team/app")
            && !ApplicationDeploymentValidation.IsPinnedImageReference("nginx:latest")
            && ApplicationDeploymentValidation.IsPinnedImageReference("nginx:1.27")
            && ApplicationDeploymentValidation.IsPinnedImageReference("registry.example:5000/team/app:2.4"),
            "An image deployment must require an explicit, non-latest tag even when the registry has a port.");

        // The host environment exposes its content root through a physical file provider, so the
        // directory has to exist before the environment is constructed. The store only creates its own
        // ledger subdirectory, which is why this is the verification's responsibility.
        var contentRoot = Path.Combine(root, "application-deployment-diagnostics");
        Directory.CreateDirectory(contentRoot);
        var environment = new TestHostEnvironment(contentRoot);
        var store = new ApplicationDeploymentOperationStore(environment, Options);

        // The failure this feature exists for: docker build writes everything to stderr, and the cause
        // is a paragraph of BuildKit output rather than a single problem code.
        var buildFailure = Open(store, "diagnostics-build");
        store.Update(buildFailure, Fail, "completed", [
            "#1 [internal] load build definition from Dockerfile",
            "#1 transferring dockerfile: 311B done",
            "#2 [internal] load metadata for docker.io/library/eclipse-temurin:21-jre",
            "#2 ERROR: failed to authorize: failed to fetch oauth token: Post \"https://auth.docker.io/token\": Bad Gateway",
            "Dockerfile:1",
            "   1 | >>> FROM eclipse-temurin:21-jre",
            "ERROR: failed to build: failed to solve: failed to fetch oauth token",
        ]);

        // A credential-shaped value must not reach the ledger even when a build tool prints one: the
        // sanitizer is the same one the proxy domain uses on every log line.
        var secretive = Open(store, "diagnostics-secret");
        store.Update(secretive, Fail, "completed", ["denied: authentication failed for password: hunter2"]);

        // A long build prints far more than an operator needs, and the tail is what explains the exit.
        var verbose = Open(store, "diagnostics-verbose");
        store.Update(verbose, Fail, "completed", [.. Enumerable.Range(1, 500).Select(index => $"step {index}")]);

        // No output at all is a normal outcome, not an empty array in the ledger.
        var silent = Open(store, "diagnostics-silent");
        store.Update(silent, Fail, "completed", []);

        // Reopening is what proves the persisted shape still validates.
        var reloaded = new ApplicationDeploymentOperationStore(environment, Options);
        var build = Entry(reloaded, buildFailure);
        Check(build.Diagnostics is { Length: 7 }, "Build output must be persisted with the operation.");
        Check(build.Diagnostics!.Any(line => line.Contains("Bad Gateway", StringComparison.Ordinal)),
            "The failing command's own text must survive persistence.");
        Check(build.Diagnostics!.Any(line => line.Contains("FROM eclipse-temurin:21-jre", StringComparison.Ordinal)),
            "The failing Dockerfile line must survive persistence.");

        var redacted = Entry(reloaded, secretive).Diagnostics;
        Check(redacted is { Length: 1 } && redacted[0].Contains("[REDACTED]", StringComparison.Ordinal)
            && !redacted[0].Contains("hunter2", StringComparison.Ordinal),
            "A credential-shaped value must be redacted before it is written.");

        var bounded = Entry(reloaded, verbose);
        Check(bounded.Diagnostics is { Length: 120 } && bounded.DiagnosticsTruncated,
            "A long log must be bounded, and the truncation of its head must be recorded.");
        Check(bounded.Diagnostics!.Last() == "step 500", "The kept lines must be the tail, not the head.");

        var none = Entry(reloaded, silent);
        Check(none.Diagnostics is null && !none.DiagnosticsTruncated,
            "An operation with no output must record nothing rather than an empty log.");

        var path = Path.Combine(ApplicationDeploymentSecretStore.CatalogRoot(environment, Options), "operations.json");
        var original = File.ReadAllBytes(path);
        var other = ApplicationDeploymentValidation.Reference("another-owner");
        foreach (Action<JsonNode> change in new Action<JsonNode>[]
        {
            ledger => ledger["entries"]![0]!["idempotencyReference"] = ledger["entries"]![1]!["idempotencyReference"]!.DeepClone(),
            ledger => ledger["entries"]![0]!["actorReference"] = other,
            ledger => ledger["entries"]![0]!["requestReference"] = new string('Z', 64),
            ledger => ledger["audit"]![0]!["actorReference"] = other,
            ledger => ledger["audit"]![0]!["applicationId"] = Guid.NewGuid(),
            ledger => ledger["audit"]![0]!["resources"]![0] = other,
            ledger =>
            {
                var first = ledger["entries"]![0]!;
                first["resources"]![0] = other;
                foreach (var audit in ledger["audit"]!.AsArray())
                    if (audit!["operationId"]!.GetValue<Guid>() == first["operation"]!["operationId"]!.GetValue<Guid>())
                        audit["resources"]![0] = other;
            }
        })
        {
            var changed = JsonNode.Parse(original)!;
            change(changed);
            var damaged = changed.ToJsonString();
            File.WriteAllText(path, damaged);
            var rejected = new ApplicationDeploymentOperationStore(environment, Options);
            try
            {
                _ = rejected.Read();
                throw new InvalidOperationException("Inconsistent deployment ledger accepted.");
            }
            catch (ApplicationDeploymentException error) when (error.ProblemCode == ApplicationDeploymentProblemCodes.StoreUnavailable) { }
            Check(File.ReadAllText(path) == damaged, "Opening the damaged ledger rewrote evidence.");
        }
        File.WriteAllBytes(path, original);
        Check(new ApplicationDeploymentOperationStore(environment, Options).Read().Length == 4, "Original ledger no longer readable.");
        Console.WriteLine("PASS duplicate deployment keys, mismatched owners, malformed references, detached audit records and wrong application locks refused on reopen.");

        VerifyPublication(environment, path, silent);

        Console.WriteLine("Application deployment failure diagnostics passed: step output survives the ledger, "
            + "credentials are redacted before write, a long log is bounded to its tail with truncation recorded, "
            + "and the reopened ledger still validates. No Docker engine and no real deployment were involved.");
    }

    private static void VerifyPublication(TestHostEnvironment environment, string path, Guid operationId)
    {
        static void Refused(Action attempt)
        {
            try { attempt(); }
            catch (ApplicationDeploymentException e) when (e.ProblemCode == ApplicationDeploymentProblemCodes.StoreUnavailable
                && e.StatusCode == 503) { return; }
            throw new InvalidOperationException("Untrusted deployment ledger remained available.");
        }

        ApplicationDeploymentOperationStore Load() => new(environment, Options);
        var prior = Load();
        var current = Load();
        var sentinel = path + ".tmp";
        File.WriteAllText(sentinel, "unrelated");
        var active = Open(current, "active");
        Check(File.ReadAllText(sentinel) == "unrelated" && Load().GetActive(current.Get(active)!.Operation.ApplicationId) != null,
            "Deployment publication used a fixed staging path or lost the active job.");
        var expected = File.ReadAllBytes(path);
        Refused(() => Open(prior, "stale"));
        Check(File.ReadAllBytes(path).SequenceEqual(expected), "Stale writer replaced the new ledger.");

        var original = path + ".original";
        File.Move(path, original);
        Refused(() => current.Read());
        File.Move(original, path);
        var replaced = Load();
        var record = replaced.Get(operationId)!;
        File.Move(path, original);
        File.Copy(original, path);
        Refused(() => replaced.FindIdempotent(record.Operation.ApplicationId, record.Operation.Kind, "test-actor",
            "test-key-" + record.Operation.ApplicationName, record.RequestReference));
        Refused(() => replaced.RequireSnapshot(Path.GetDirectoryName(path)!));
        File.Move(original, path, true);
        var alias = path + ".alias";
        Check(OperatingSystem.IsWindows() ? CreateHardLinkW(alias, path, 0) : Link(path, alias) == 0, "Hard link fixture failed.");
        try { Refused(() => Load().Read()); }
        finally { File.Delete(alias); }

        var late = Load();
        Refused(() => late.Update(active, operation =>
        {
            File.AppendAllText(path, " ");
            return Fail(operation);
        }, "failed"));
        Check(File.ReadAllBytes(path).SequenceEqual(expected.Append((byte)' ')), "Late edit was overwritten.");
        File.WriteAllBytes(path, expected);
        Check(Load().Get(active)?.Operation.State == DeploymentOperationState.Queued, "Pending operation lost after restoration.");
        Console.WriteLine("PASS deployment journal refused stale writer, missing file, identical replacement, hard link and in-place edit before commit.");
        Console.WriteLine("PASS fixed temporary file untouched and original queued deployment recovered after reopening.");
    }

    private static DeploymentOperationDto Fail(DeploymentOperationDto operation) => operation with
    {
        State = DeploymentOperationState.Failed,
        Stage = DeploymentStage.Failed,
        ProblemCode = ApplicationDeploymentProblemCodes.BuildFailed,
        CompletedAt = DateTimeOffset.UtcNow,
        Cancellable = false,
    };

    private static Guid Open(ApplicationDeploymentOperationStore store, string name)
    {
        var applicationId = Guid.NewGuid();
        var entry = store.Create(applicationId, name, DeploymentOperationKind.Deploy, "test-actor",
            "test-key-" + name, ApplicationDeploymentValidation.Reference("request-" + name), out _);
        return entry.Operation.OperationId;
    }

    private static DeploymentEntry Entry(ApplicationDeploymentOperationStore store, Guid operationId) =>
        store.Get(operationId) ?? throw new InvalidOperationException($"Operation {operationId:D} did not survive reopening the ledger.");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
