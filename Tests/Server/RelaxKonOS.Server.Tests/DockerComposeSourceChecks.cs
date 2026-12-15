using System.Text.Json;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;

internal static class DockerComposeSourceChecks
{
    internal static async Task RunAsync(DockerReadGrant grant, DockerEngineObservation observer, ComposeSourceTarget target)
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
            await File.WriteAllTextAsync(Path.Combine(root, "override.yml"), "services: {api: {image: app:2}}");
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

    private sealed class Access(ObservationScope expected, string directory) : IComposeSourceAccess
    {
        internal bool Revoked;
        internal int Calls;
        public Task<ComposeSourceSnapshot> ReadAsUserAsync(ObservationScope scope, string root,
            IReadOnlyList<string> files, Func<CancellationToken, Task<ComposeSourceSnapshot>> read, CancellationToken ct)
        {
            Calls++;
            if (Revoked || scope != expected || root != directory || files.Any(f => Path.GetDirectoryName(f) != root))
                throw new UnauthorizedAccessException();
            return read(ct);
        }
    }
}
