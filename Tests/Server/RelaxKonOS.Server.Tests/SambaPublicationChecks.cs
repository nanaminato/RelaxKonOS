using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Server.FileServices;

internal static class SambaPublicationChecks
{
    private const string Main = "/etc/samba/smb.conf";
    private const string Target = "/etc/samba/child.conf";
    private const string Before = "[example]\r\npath=/srv/data\r\ncomment=before\r\n";
    private const string After = "[example]\r\npath=/srv/data\r\ncomment=after\r\n";

    private sealed class Fixture : ISambaPatchHost, ISambaSource
    {
        public SambaServiceEntry Entry = new(Main, 42, "instance", "smbd");
        public string MainText = "[global]\ninclude = " + Target + "\n";
        public string Child = Before;
        public string Other = "[other]\npath=/srv/other\n";
        public int Writes, Reloads, Checks, Generation;
        public Action? Validating, Switching, Switched, Reloading;
        public bool Invalid, Unhealthy, RefuseRollback, BadLive;

        public SambaInput? Read(SambaInput? parent, string location, int remainingBytes, CancellationToken ct) =>
            location switch
            {
                Main => new("main", "root", Encoding.UTF8.GetBytes(MainText)),
                "/etc/samba/other.conf" => new("other", "rev-x", Encoding.UTF8.GetBytes(Other)),
                Target => new("inode-" + Generation, "rev-" + Generation, Encoding.UTF8.GetBytes(Child)),
                _ => null
            };
        public bool Unchanged(SambaInput file, CancellationToken ct) => true;
        public SambaSourceGraph Capture() => SambaSourceGraph.Read(this, Main, default);
        public Task<SambaSourceGraph?> CaptureAsync(SambaServiceEntry expected, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(expected == Entry ? Capture() : null);
        }
        public Task<bool> ValidateAsync(SambaSourceGraph graph, CancellationToken ct)
        {
            var view = SambaCandidateTree.ValidationView(graph, Guid.NewGuid(), ct)!;
            TestAssert.Assert(view.Count == 2 && Encoding.UTF8.GetString(view.Values.Last().Bytes.Span) ==
                (Writes == 0 ? After : Before), "Wrong complete validation candidate.");
            Validating?.Invoke();
            return Task.FromResult(!Invalid && !(Writes > 0 && RefuseRollback));
        }
        public async Task<SambaInput?> ReplaceAsync(SambaExpansion target, ReadOnlyMemory<byte> bytes,
            Func<Task<bool>> current, CancellationToken ct)
        {
            Switching?.Invoke();
            if (!await current()) return null;
            TestAssert.Assert(target.Location == Target && Encoding.UTF8.GetString(target.Input.Bytes.Span) == Child,
                "Replacement used another file or stale bytes.");
            Writes++;
            Generation++;
            Child = Encoding.UTF8.GetString(bytes.Span);
            var result = Read(null, Target, 1024, ct);
            Switched?.Invoke();
            return result;
        }
        public Task<bool> ValidateLiveAsync(SambaServiceEntry expected) => Task.FromResult(!BadLive || Writes == 2);
        public Task<bool> ReloadAsync(SambaServiceEntry expected)
        {
            Reloads++;
            Reloading?.Invoke();
            return Task.FromResult(true);
        }
        public Task<bool> HealthyAsync(SambaServiceEntry expected)
        {
            Checks++;
            return Task.FromResult(!Unhealthy || Writes == 2);
        }
        public bool Authorized = true;
        public string? PublishedRevision;
        public async Task<SambaPatchOutcome> Apply(CancellationToken ct = default)
        {
            var plan = SambaCandidateTree.Plan(Capture(), Entry, "example", "after", null, ct)!;
            var transaction = new SambaPatchTransaction(this, () => Authorized);
            var result = await transaction.ApplyAsync(plan, ct);
            PublishedRevision = transaction.PublishedRevision;
            return result;
        }
    }

    internal static async Task RunAsync()
    {
        var running = new Fixture();
        TestAssert.Assert(await running.Apply() == SambaPatchOutcome.Reloaded && running is
            { Child: After, Writes: 1, Reloads: 1, Checks: 1 }, "Running publication did not reload exactly once.");
        TestAssert.Assert(running.PublishedRevision == SambaNativeObservation.Revision(running.Capture(), running.Entry),
            "Receipt must bind the actual staged inode after reload.");
        var coverage = SambaNativeObservation.Project(running.Capture(), default, running.Entry).Summary;
        TestAssert.Assert(RelaxKonOS.Protocol.FileServices.ShareReviewCoverage.CoversSambaDiskProperties(coverage) &&
            !RelaxKonOS.Protocol.FileServices.ShareReviewCoverage.CoversSambaDiskProperties(coverage with
                { Sources = [coverage.Sources[0] with { Issues = [.. coverage.Sources[0].Issues, new("samba.disk", "unresolved", false)] }] }),
            "Only the effective access gap can be independent of a comment.");
        var command = new SmbLinuxPatchCommand(new("disk-" + new string('B', 64), new string('C', 64), "new", null, false),
            new(new string('D', 64), new string('E', 64), true, null, true));
        TestAssert.Assert(command.IsValid() && !(command with { Query = command.Query with { ReadOnly = false } }).IsValid()
            && !(command with { Evidence = command.Evidence with { CandidateValidated = false } }).IsValid(),
            "Mixed patches and unvalidated candidates must fail.");
        var access = command with { Query = command.Query with { Description = null, ReadOnly = false } };
        var granted = access with { Evidence = access.Evidence with { AccessPolicyRevision = new string('F', 64) } };
        TestAssert.Assert(!access.IsValid() && granted.IsValid()
            && !(command with { Evidence = granted.Evidence }).IsValid()
            && !(granted with { Query = granted.Query with { Description = "mixed" } }).IsValid(),
            "Access grants must bind exactly one read-only change.");
        var removal = granted with { Query = granted.Query with { ReadOnly = null, RemoveDefinition = true } };
        TestAssert.Assert(removal.IsValid() &&
            !(removal with { Evidence = command.Evidence }).IsValid() &&
            !(removal with { Evidence = granted.Evidence with { ReloadRequired = false } }).IsValid() &&
            !(removal with { Query = removal.Query with { ReadOnly = true } }).IsValid() &&
            !(removal with { Query = removal.Query with { Description = "extra" } }).IsValid(),
            "Definition removal requires a separate, authorized, running-service command.");
        var fixture = new Fixture { Child = "# keep\r\n" + Before + "\n; tail\n" };
        SambaCandidateTree? Remove() => SambaCandidateTree.Plan(fixture.Capture(), fixture.Entry, "example",
            null, null, default, removeDefinition: true);
        var removed = Remove();
        TestAssert.Assert(removed != null && removed.Candidate.Sections.Count == 0 &&
            Encoding.UTF8.GetString(removed.Patch.Candidate.Span) == "# keep\r\n\n; tail\n" &&
            removed.ValidationView(Guid.NewGuid(), default) != null, "Removal changed trivia or lost validation.");
        const string first = "[first]\r\npath=/srv/one\r\n";
        const string last = "[last]\npath=/srv/end\ncomment=été";
        foreach (var (prefix, suffix) in new[] { ("", last), (first, last), (first, "") })
        {
            fixture.Child = "\uFEFF" + prefix + "# keep\r\n" + Before + "; tail\n" + suffix;
            var multi = Remove()!;
            TestAssert.Assert(Encoding.UTF8.GetString(multi.Patch.Candidate.Span) ==
                "\uFEFF" + prefix + "# keep\r\n; tail\n" + suffix && multi.ValidationView(Guid.NewGuid(), default) != null,
                "Removal altered an adjacent definition, BOM or line endings.");
            var retained = SambaNativeObservation.Project(fixture.Capture(), default, fixture.Entry)
                .Items.Where(i => i.Resource.Value.Name != "example").ToArray();
            var current = SambaNativeObservation.Project(multi.Candidate, default, fixture.Entry);
            var revision = SambaNativeObservation.Revision(multi.Candidate, fixture.Entry);
            TestAssert.Assert(ShareObservations.MatchesRetained(retained, current, revision) &&
                !ShareObservations.MatchesRetained(retained, current, "stale") &&
                !ShareObservations.MatchesRetained(retained, current with { Items = [] }, revision),
                "Verification must match every retained share and the published revision.");
            var changed = current.Items[0];
            var pathDrift = changed.Resource with { Value = changed.Resource.Value with { Path = "/srv/different" } };
            TestAssert.Assert(!ShareObservations.MatchesRetained(retained,
                current with { Items = [changed with { Resource = pathDrift }, .. current.Items.Skip(1)] }, revision),
                "A different path for a retained share went unnoticed.");
        }
        foreach (var extra in new[] { "[EXAMPLE]\n", "[global]\n", "[homes]\n", "copy=first\n" })
        {
            fixture.Child = Before + extra;
            TestAssert.Assert(Remove() == null, "Ambiguous or nonstatic include accepted.");
        }
        fixture.Child = Before;
        fixture.MainText += "guest ok = yes\n";
        TestAssert.Assert(Remove() == null, "Trailing assignment could change scope on removal.");
        const string sibling = "[global]\ninclude = /etc/samba/other.conf\n";
        var primary = new Fixture().MainText;
        foreach (var text in new[] { sibling + primary, primary + sibling })
        {
            fixture.MainText = text;
            var split = Remove()!;
            var source = text.StartsWith(sibling, StringComparison.Ordinal) ? 2 : 1;
            TestAssert.Assert(split.Patch.Expansion == source && split.Patch.Candidate.IsEmpty &&
                split.Candidate.Sections.SequenceEqual(["other"]) && split.ValidationView(Guid.NewGuid(), default)?.Count == 3 &&
                split.Candidate.Files[3 - source].Input == split.Original.Files[3 - source].Input,
                "Removal must bind the correct independent include, even when it is not first.");
        }
        fixture.MainText = primary + sibling["[global]\n".Length..];
        TestAssert.Assert(Remove() == null, "An include inherited the target section.");
        fixture.MainText = primary + sibling;
        fixture.Other = "guest ok = yes\n[other]\npath=/srv/other\n";
        TestAssert.Assert(Remove() == null, "Directive outside a share accepted.");
        fixture.MainText = primary;
        fixture.Child = Before + "[global]\ninclude=/etc/samba/other.conf\n";
        TestAssert.Assert(Remove() == null, "Nested include accepted.");
        var revoked = new Fixture();
        revoked.Switching = () => revoked.Authorized = false;
        TestAssert.Assert(await revoked.Apply() == SambaPatchOutcome.Conflict && revoked.Writes == 0,
            "Revocation during validation must prevent publication.");
        var stopped = new Fixture { Entry = new(Main, 0, "", "smbd") };
        TestAssert.Assert(await stopped.Apply() == SambaPatchOutcome.ConfigurationOnly &&
            stopped is { Child: After, Writes: 1, Reloads: 0, Checks: 0 }, "Stopped publication touched runtime.");
        var denied = new Fixture { Invalid = true };
        TestAssert.Assert(await denied.Apply() == SambaPatchOutcome.Rejected && denied.Writes == 0,
            "Invalid candidate was published.");
        var drift = new Fixture();
        drift.Validating = () => drift.MainText += "# changed\n";
        TestAssert.Assert(await drift.Apply() == SambaPatchOutcome.Conflict && drift.Writes == 0,
            "Main file change during validation did not invalidate publication.");
        var restart = new Fixture();
        restart.Switching = () => restart.Entry = restart.Entry with { Invocation = "other" };
        TestAssert.Assert(await restart.Apply() == SambaPatchOutcome.Conflict && restart.Writes == 0,
            "A replacement service inherited the old review.");
        using var cancellation = new CancellationTokenSource();
        var recovery = new Fixture { Unhealthy = true, Switched = cancellation.Cancel };
        TestAssert.Assert(await recovery.Apply(cancellation.Token) == SambaPatchOutcome.Compensated &&
            recovery is { Writes: 2, Reloads: 2, Checks: 2, Child: Before }, "Disconnect interrupted compensation.");
        var invalidLive = new Fixture { BadLive = true };
        TestAssert.Assert(await invalidLive.Apply() == SambaPatchOutcome.Compensated &&
            invalidLive is { Writes: 2, Reloads: 1, Child: Before }, "Invalid live configuration was reloaded.");
        var replaced = new Fixture { Unhealthy = true };
        replaced.Reloading = () => replaced.Generation++;
        TestAssert.Assert(await replaced.Apply() == SambaPatchOutcome.ReconciliationRequired && replaced.Writes == 1,
            "Identical content from a new inode was overwritten.");
        var failed = new Fixture { Unhealthy = true, RefuseRollback = true };
        TestAssert.Assert(await failed.Apply() == SambaPatchOutcome.ReconciliationRequired && failed.Writes == 1,
            "Unvalidated rollback was published.");
        Console.WriteLine("PASS Samba isolated publication, service binding, disconnect and guarded rollback.");
    }
}
