using System.Text.Json;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;

internal static class DockerComposeSourceChecks
{
    internal static async Task RunAsync(DockerReadGrant grant, DockerEngineObservation observer, ComposeSourceTarget target, IComposePreviewRenderer? real, Action<string> inventory)
    {
        ComposeInputInspectionChecks.Run();
        var directory = Directory.CreateTempSubdirectory("compose-source-");
        try
        {
            var root = directory.FullName;
            var original = Path.Combine(root, "base.yml");
            var vars = Path.Combine(root, "selected.env");
            var timestamp = DateTime.UtcNow.AddHours(-1);
            await File.WriteAllTextAsync(original, "services: {api: {image: app:1}}");
            await File.WriteAllTextAsync(Path.Combine(root, "override.yml"), """
                services:
                  api:
                    image: app:2
                    environment: {TOKEN: "${TOKEN}"}
                    ports: ["8080"]
                    volumes: ["data:/data"]
                  new: {image: app:3}
                volumes: {data: {}}
                """);
            await File.WriteAllTextAsync(vars, "TOKEN=private-one");
            File.SetLastWriteTimeUtc(vars, timestamp);
            await File.WriteAllTextAsync(Path.Combine(root, ".env"), "UNSELECTED=do-not-load");
            var access = new Access(grant.Scope, root);
            var clock = new Clock();
            var sources = new DockerComposeSources(access, observer.ObserveAsync, clock);
            var choice = new ComposeSourceSelection(root, ["base.yml", "override.yml"], ["selected.env"], ["web", "job"]);
            var ticket = await sources.SelectAsync(grant, target, choice, default);
            var response = JsonSerializer.Serialize(ticket);
            TestAssert.Assert(!response.Contains("private-one") && !response.Contains("base.yml") && !response.Contains("selected.env"),
                "Source response exposed input paths or credentials");
            var source = await sources.ResolveSourceAsync(grant, target, ticket.SourceRef, default);
            TestAssert.Assert(source.Inputs.Select(i => i.RelativePath).SequenceEqual(["base.yml", "override.yml", "selected.env"]) &&
                source.Inputs.Last().Environment && source.Profiles.SequenceEqual(["job", "web"]) &&
                ticket.SourceRevision == source.Revision, "Implicit environment file, lost order or changed evidence");
            var reversed = await sources.SelectAsync(grant, target, choice with { Files = ["override.yml", "base.yml"] }, default);
            TestAssert.Assert(reversed.SourceRevision != ticket.SourceRevision, "Override order ignored");
            await CheckPreviewAsync(grant, target, sources, choice, ticket, vars, real, clock, inventory);
            var count = access.Calls;
            foreach (var item in new[] { "../outside", original, "base.yml", "a/../b" })
                await Reject(() => sources.SelectAsync(grant, target, choice with { Files = ["base.yml", item] }, default),
                    "docker.source_invalid");
            await Reject(() => sources.SelectAsync(grant, target with { ExpectedRevision = "" }, choice, default),
                "docker.revision_required");
            await Reject(() => sources.SelectAsync(grant, target with { ExpectedRevision = "stale" }, choice, default));
            await Reject(() => sources.ResolveSourceAsync(grant with { Generation = Guid.NewGuid() }, target, ticket.SourceRef, default));
            await Reject(() => sources.ResolveSourceAsync(grant, target, "invalid", default));
            TestAssert.Assert(count == access.Calls, "Invalid input reached the filesystem");
            access.Revoked = true;
            try
            {
                await sources.ResolveSourceAsync(grant, target, ticket.SourceRef, default);
                throw new Exception("Revoked file access accepted");
            }
            catch (UnauthorizedAccessException) { }
            access.Revoked = false;
            await File.WriteAllTextAsync(vars, "TOKEN=private-two");
            File.SetLastWriteTimeUtc(vars, timestamp);
            await Reject(() => sources.ResolveSourceAsync(grant, target, ticket.SourceRef, default));
            await File.WriteAllTextAsync(vars, "TOKEN=private-one");
            File.Move(original, original + ".old");
            File.Copy(original + ".old", original);
            await Reject(() => sources.ResolveSourceAsync(grant, target, ticket.SourceRef, default));
            var fresh = await sources.SelectAsync(grant, target, choice, default);
            clock.Now = fresh.ExpiresAt;
            await Reject(() => sources.ResolveSourceAsync(grant, target, fresh.SourceRef, default));
            TestAssert.Assert(Directory.GetFiles(root).Length == 5 && await File.ReadAllTextAsync(Path.Combine(root, ".env")) == "UNSELECTED=do-not-load",
                "Selection changed the source directory");
            Console.WriteLine("PASS Docker explicit ordered files, excluded ambient env, scoped expiry, revocation and physical replacement.");
        }
        finally { directory.Delete(true); }
    }

    private static async Task CheckPreviewAsync(DockerReadGrant grant, ComposeSourceTarget target,
        DockerComposeSources sources, ComposeSourceSelection choice, ComposeSourceReference initial, string vars, IComposePreviewRenderer? real, Clock clock, Action<string> inventory)
    {
        static byte[] Canonical(string text)
        {
            using var doc = JsonDocument.Parse(text);
            return DockerComposeSources.Canonical(doc.RootElement);
        }
        var baseline = Canonical("""{"z":[1,2],"a":{"b":1,"a":2}}""");
        TestAssert.Assert(baseline.SequenceEqual(Canonical("""{"a":{"a":2,"b":1},"z":[1,2]}""")) &&
            !baseline.SequenceEqual(Canonical("""{"z":[2,1],"a":{"b":1,"a":2}}""")),
            "Render canonicalization reordered arrays or retained incidental mapping order");
        var renderer = new Renderer();
        bool allowed = false;
        Task<ComposePreview> Preview(string reference) =>
            sources.PreviewAsync(grant, target, reference, (_, _) => Task.FromResult(allowed), renderer, default);
        try { await Preview(initial.SourceRef); throw new Exception("Missing management authority accepted"); }
        catch (UnauthorizedAccessException) { }
        allowed = true;
        var blocked = await Preview(initial.SourceRef);
        TestAssert.Assert(blocked.ReviewId == null && blocked.Issues.Contains("profile_unverified") &&
            renderer.Calls == 0, "Unverified profile reached the renderer");
        var selected = await sources.SelectAsync(grant, target, choice with { Profiles = [] }, default);
        if (real != null)
        {
            var actual = await sources.PreviewAsync(grant, target, selected.SourceRef, (_, _) => Task.FromResult(true), real, default);
            TestAssert.Assert(actual.ReviewId != null && actual.Services.Count == 3 &&
                actual.Services.Any(s => s is { Change: "possible_replacement", Service: "api", NamedMounts: 1, PublishedPorts: 1 }) &&
                actual.Services.Any(s => s is { Change: "retain_orphan", Service: "worker" }) &&
                actual.Services.Any(s => s is { Change: "create", Service: "new" }) &&
                !JsonSerializer.Serialize(actual).Contains("private-one"), "Real Compose impact review failed");
            var verified = await sources.RevalidateAsync(grant, new(target, selected.SourceRef, actual.ReviewId!),
                (_, _) => Task.FromResult(true), real, default);
            TestAssert.Assert(verified.ExpiresAt == actual.ExpiresAt, "Real re-render renewed the review");
            if (real is IsolatedComposeRenderer cli)
            {
                var before = Directory.GetDirectories(Path.GetTempPath(), "rk-compose-*").ToHashSet();
                var launches = 0;
                Task Stop(CancellationToken token)
                {
                    launches++;
                    throw new OperationCanceledException("Test stops before any Engine command");
                }
                try
                {
                    await cli.PublishAsync(grant, verified, Stop, default);
                    throw new Exception("Foreign endpoint was accepted");
                }
                catch (NotSupportedException) { }
                var local = grant with { Endpoint = OperatingSystem.IsWindows()
                    ? "npipe:////./pipe/docker_engine" : "unix:///var/run/docker.sock" };
                try
                {
                    await cli.PublishAsync(local, verified, Stop, default);
                    throw new Exception("Launch guard ignored");
                }
                catch (OperationCanceledException) { }
                TestAssert.Assert(launches == 1 && !Directory.GetDirectories(Path.GetTempPath(), "rk-compose-*").Except(before).Any(),
                    "Launch staging reached foreign endpoint or leaked reviewed inputs");
            }
            Console.WriteLine("PASS pinned file selection, real Compose re-render, staged pre-launch cancellation and cleanup.");
        }
        var result = await Preview(selected.SourceRef);
        TestAssert.Assert(result.ReviewId != null && result.ExpiresAt <= selected.ExpiresAt &&
            result.Services.Any(s => s is { Service: "api", Change: "possible_replacement", NamedMounts: 1, PublishedPorts: 1 }) &&
            result.Services.Any(s => s is { Service: "worker", Change: "retain_orphan" }) &&
            result.Services.Any(s => s is { Service: "new", Change: "create" }) &&
            !JsonSerializer.Serialize(result).Contains("private"), "Unverified or unredacted project impact");
        var intent = new ComposeDeployIntent(target, selected.SourceRef, result.ReviewId!);
        Task<VerifiedComposeCandidate> Recheck(ComposeDeployIntent request) =>
            sources.RevalidateAsync(grant, request, (_, _) => Task.FromResult(allowed), renderer, default);
        await ReviewedComposeDeploymentChecks.RunAsync(grant, sources, intent, renderer, clock);
        var candidate = await Recheck(intent);
        TestAssert.Assert(candidate.ExpiresAt == result.ExpiresAt && candidate.Source.Revision == selected.SourceRevision &&
            candidate.Project == "team" && JsonSerializer.Serialize(candidate) == "{}", "Execution evidence leaked or renewed");
        var calls = renderer.Calls;
        await Reject(() => Recheck(intent with { ReviewId = intent.ReviewId + "bad" }));
        await Reject(() => Recheck(intent with { SourceRef = initial.SourceRef }));
        await Reject(() => Recheck(intent with { Target = target with { ExpectedRevision = "changed" } }));
        await Reject(() => sources.RevalidateAsync(grant with { Generation = Guid.NewGuid() }, intent,
            (_, _) => Task.FromResult(true), renderer, default));
        TestAssert.Assert(calls == renderer.Calls, "Mismatched review reached renderer");
        inventory("partial");
        await Reject(() => Recheck(intent));
        TestAssert.Assert(calls == renderer.Calls, "Missing volume evidence reached renderer");
        inventory("changed");
        await Reject(() => Recheck(intent));
        inventory("original");
        renderer.DuringRender = () => inventory("changed");
        await Reject(() => Recheck(intent));
        renderer.DuringRender = null;
        inventory("original");
        var previous = renderer.Json;
        renderer.Json = previous.Replace("app:2", "app:3");
        await Reject(() => Recheck(intent));
        renderer.Json = previous;
        renderer.Version = "other";
        await Reject(() => Recheck(intent));
        renderer.Version = "fixture";
        renderer.DuringRender = () => allowed = false;
        try { await Recheck(intent); throw new Exception("Revoked execution accepted"); }
        catch (UnauthorizedAccessException) { }
        allowed = true;
        var now = clock.Now;
        renderer.DuringRender = () => clock.Now = candidate.ExpiresAt;
        await Reject(() => Recheck(intent));
        clock.Now = now;
        renderer.DuringRender = null;
        Console.WriteLine("PASS Docker review binding, changed render, authorization and expiry during execution preflight.");
        renderer.Warning = true;
        TestAssert.Assert((await Preview(selected.SourceRef)).ReviewId == null, "Renderer warnings ignored");
        renderer.Warning = false;
        var valid = renderer.Json;
        foreach (var invalid in new[] { "{}", valid.Replace("team", "another"), valid.Replace("new", "unexpected"), valid.Replace("volume\"", "bind\""),
            valid.Replace("team_data", "other_data"), valid.Replace("8080", "999999999999"), valid.Replace("app:2", "bad image") })
        {
            renderer.Json = invalid;
            var preview = await Preview(selected.SourceRef);
            TestAssert.Assert(preview.ReviewId == null && preview.Services.Count == 0, "Unsafe render accepted");
        }
        renderer.Json = valid;
        renderer.DuringRender = () => allowed = false;
        try { await Preview(selected.SourceRef); throw new Exception("Late revocation ignored"); }
        catch (UnauthorizedAccessException) { }
        allowed = true;
        renderer.DuringRender = () => File.WriteAllText(vars, "TOKEN=private-new");
        await Reject(() => Preview(selected.SourceRef));
        await File.WriteAllTextAsync(vars, "TOKEN=private-one");
        Console.WriteLine("PASS Compose read-only impact review, orphan retention, redaction, revalidation and renderer failures.");
    }

    private sealed class Renderer : IComposePreviewRenderer
    {
        internal int Calls;
        internal bool Warning;
        internal string Version = "fixture";
        internal Action? DuringRender;
        internal string Json = """
            {"name":"team","services":{"api":{"image":"app:2","environment":{"TOKEN":"private-one"},
            "volumes":[{"type":"volume","source":"data","target":"/data"}],"ports":[{"target":8080}]},
            "new":{"image":"app:3"}},"volumes":{"data":{"name":"team_data"}}}
            """;

        public Task<ComposeRenderResult> RenderAsync(string project, IReadOnlyList<ComposeSourceInput> inputs,
            IReadOnlyList<string> profiles, CancellationToken ct)
        {
            Calls++;
            TestAssert.Assert(inputs.Count == 3 && inputs[2].Environment && profiles.Count == 0 &&
                project == "team", "Renderer received an unintended input set");
            DuringRender?.Invoke();
            return Task.FromResult(new ComposeRenderResult(Version, System.Text.Encoding.UTF8.GetBytes(Json), Warning));
        }
    }

    private static async Task Reject(Func<Task> action, string reason = "docker.source_conflict")
    {
        try { await action(); }
        catch (DockerReadException error) when (error.ProblemCode == reason) { return; }
        throw new Exception("Expected " + reason);
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal sealed class Access(ObservationScope expected, string directory) : IComposeSourceAccess
    {
        internal bool Revoked;
        internal int Calls;
        public Task<PinnedInputSet> ReadAsUserAsync(ObservationScope scope, string root,
            IReadOnlyList<string> files, CancellationToken ct)
        {
            Calls++;
            if (Revoked || scope != expected || root != directory || files.Any(f => Path.GetFileName(f) != f))
                throw new UnauthorizedAccessException();
            return PinnedInputSetReader.ReadAsync(root, files, ct);
        }
    }
}
