using System.Text.Json;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.ServerModule.Git.Contracts;

internal static partial class ModuleBackgroundWorkChecks
{
    private sealed class ExpiredReviewClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddMinutes(-3);
    }

    private static async Task VerifyGitCredentialRemovalAsync(Action<bool, string> check)
    {
        await using var fixture = new Fixture();
        var git = fixture.Proxy;
        var scope = new BusinessRemovalScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var other = Guid.NewGuid();
        var id = git.SetCredential(scope.UserId, new("selected", "fixture-selection"), static () => true).Id;
        var peer = git.SetCredential(other, new("selected", "fixture-peer"), static () => true).Id;
        GitCredentialRemovalRequest Review(TimeProvider? clock = null) =>
            new(GitCredentialRemoval.Review(git, scope, id, clock)!, GitCredentialRemovalReview.Target, id);
        GitCredentialRemovalReceipt? Apply(GitCredentialRemovalRequest request, BusinessRemovalScope? asCaller = null,
            Func<bool>? canCommit = null) =>
            GitCredentialRemoval.Apply(git, asCaller ?? scope, id, request, canCommit ?? (() => true), default);

        var stale = Review();
        var keep = git.SetCredential(scope.UserId, new("keep", "fixture-keep"), static () => true).Id;
        var request = Review();
        var plan = request.Review.PlanId;
        var before = File.ReadAllBytes(fixture.Ledger);
        check(GitCredentialRemoval.Review(git, scope, peer) == null && Apply(stale) == null &&
            Apply(Review(new ExpiredReviewClock())) == null && Apply(request with { ConfirmedCredentialId = peer }) == null &&
            Apply(request with { ConfirmedDataId = "git.history" }) == null &&
            Apply(request with { Review = request.Review with { Proof = "invalid" } }) == null &&
            Apply(request, scope with { UserId = other }) == null && Apply(request, scope with { WorkspaceId = Guid.NewGuid() }) == null &&
            Apply(request, scope with { SessionId = Guid.NewGuid() }) == null && Apply(request, scope with { DeviceId = Guid.NewGuid() }) == null &&
            !JsonSerializer.Serialize(request).Contains("fixture") && File.ReadAllBytes(fixture.Ledger).SequenceEqual(before),
            "Git credential review binds owner, workspace, device, session, target, expiry and original ledger");

        var staged = false;
        check(Apply(request, canCommit: () => !(staged |= File.Exists(fixture.Ledger + ".tmp"))) == null &&
            staged && !File.Exists(fixture.Ledger + ".tmp") && File.ReadAllBytes(fixture.Ledger).SequenceEqual(before),
            "Git credential removal rechecks control after staging without publishing a receipt on revocation");

        bool ChangeDuringCommit()
        {
            if (File.Exists(fixture.Ledger + ".tmp")) File.AppendAllText(fixture.Ledger, " ");
            return true;
        }
        check(Apply(request, canCommit: ChangeDuringCommit) == null && !File.Exists(fixture.Ledger + ".tmp"),
            "Git revalidates ledger bytes after the final authority check");
        check(Apply(request) == null && File.ReadAllBytes(fixture.Ledger).Length == before.Length + 1,
            "Git credential removal refuses external ledger changes without overwriting them");
        File.WriteAllBytes(fixture.Ledger, before);
        fixture.Runner.HoldRef = true;
        var refs = git.RefsAsync(scope.UserId, new("https://github.com/example/project.git", "main", id), static () => true, default);
        await fixture.Runner.RefEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            check(GitCredentialRemoval.Review(git, scope, id) == null && Apply(request) == null &&
                GitCredentialRemoval.Review(git, scope, keep) != null, "Git blocks deletion of a credential held by an active ref lookup");
        }
        finally { fixture.Runner.ReleaseRef.TrySetResult(); }
        await refs;
        var receipt = new GitCredentialRemovalReceipt(plan, GitCredentialRemovalReview.Target, id);
        check(Apply(request) == receipt && Apply(request) == receipt &&
            git.Credentials(scope.UserId).Single().Id == keep && git.Credentials(other).Single().Id == peer &&
            git.CredentialRemovalReceipt(other, scope.WorkspaceId, plan) == null &&
            git.CredentialRemovalReceipt(scope.UserId, Guid.NewGuid(), plan) == null,
            "Git deletes exactly one credential, returns the original receipt on retry and isolates other owners");

        git.SetCredential(scope.UserId, new("selected", "fixture-replacement"), static () => true);
        var saved = GitBuildLedger.ReadLedger(fixture.Ledger);
        check(saved.CredentialRemovals.Length == 1 && saved.Credentials.All(c => c.Id != id) &&
            await fixture.Coordinator.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, default) == null &&
            git.CredentialRemovalReceipt(scope.UserId, scope.WorkspaceId, plan) == receipt &&
            Apply(request) == receipt && git.Credentials(scope.UserId).Length == 2,
            "Git atomic removal receipt survives later writes and module release without deleting a replacement");
    }

    private static async Task VerifyGitHistoryRemovalAsync(Action<bool, string> check)
    {
        await using var fixture = new Fixture();
        var git = fixture.Proxy;
        var scope = new BusinessRemovalScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var owner = scope.UserId;
        Guid id;
        var dispatches = 0;
        if (OperatingSystem.IsLinux())
        {
            var op = await git.StartAsync(owner, DispatchRequest, DispatchKey, static () => true, default);
            id = op.Id;
            await fixture.Runner.BuildEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            check(GitHistoryRemoval.Review(git, scope, id) == null, "Git refuses removal of a running build");
            git.Cancel(owner, id, static () => true);
            await fixture.Runner.CleanupEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            check(GitHistoryRemoval.Review(git, scope, id) == null, "Git refuses history removal during image cleanup");
            fixture.Runner.Cleanup.TrySetResult();
            await fixture.Idle();
            dispatches = 1;
        }
        else
        {
            // The builder is Linux-only. Exercise the same persisted terminal state on other hosts.
            id = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var operation = new GitBuildOperationDto(id, DispatchRequest.RepositoryUrl, DispatchRequest.Reference,
                DispatchRequest.CommitSha, DispatchRequest.ContextDirectory, DispatchRequest.Dockerfile, "cancelled",
                null, null, null, now, now, ["fixture-output"]);
            var keyHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(owner.ToString("D") + "\n" + DispatchKey)));
            var entry = new GitBuildLedger.BuildEntry(owner, keyHash, new string('a', 64), operation, true);
            Directory.CreateDirectory(Path.GetDirectoryName(fixture.Ledger)!);
            File.WriteAllBytes(fixture.Ledger, JsonSerializer.SerializeToUtf8Bytes(
                new GitBuildLedger.Ledger([], [entry]), GitBuildLedger.Json));
        }

        GitHistoryRemovalRequest Review() =>
            new(GitHistoryRemoval.Review(git, scope, id)!, GitHistoryRemovalReview.Target, id);
        GitHistoryRemovalReceipt? Apply(GitHistoryRemovalRequest request, Func<bool>? allowed = null) =>
            GitHistoryRemoval.Apply(git, scope, id, request, allowed ?? (() => true), default);
        var stale = Review();
        var kept = git.SetCredential(owner, new("retain", "fixture-retain"), static () => true);
        var request = Review();
        var plan = request.Review.PlanId;
        var prior = File.ReadAllBytes(fixture.Ledger);
        var other = Guid.NewGuid();
        check(GitHistoryRemoval.Review(git, scope with { UserId = other }, id) == null && Apply(stale) == null &&
            Apply(request with { ConfirmedOperationId = other }) == null &&
            Apply(request with { ConfirmedDataId = GitCredentialRemovalReview.Target }) == null &&
            GitBuildRemovalProof.Verify(scope, GitCredentialRemovalReview.Target, id, plan,
                request.Review.ExpiresAt, request.Review.Proof) == null &&
            Apply(request, () => !File.Exists(fixture.Ledger + ".tmp")) == null &&
            !File.Exists(fixture.Ledger + ".tmp") && prior.SequenceEqual(File.ReadAllBytes(fixture.Ledger)),
            "Git history removal binds owner, record, data category and ledger and refuses staged revocation");
        var receipt = new GitHistoryRemovalReceipt(plan, GitHistoryRemovalReview.Target, id);
        check(Apply(request) == receipt && Apply(request) == receipt && git.Get(owner, id) == null &&
            git.Credentials(owner).Single() == kept && git.HistoryRemovalReceipt(other, scope.WorkspaceId, plan) == null &&
            git.HistoryRemovalReceipt(owner, other, plan) == null && git.CredentialRemovalReceipt(owner, scope.WorkspaceId, plan) == null &&
            !File.ReadAllText(fixture.Ledger).Contains(DispatchRequest.RepositoryUrl, StringComparison.Ordinal),
            "Git removes only the selected build history, preserving credentials and scoped replay evidence");
        var saved = GitBuildLedger.ReadLedger(fixture.Ledger);
        var marker = saved.HistoryRemovals.Single();
        check(saved.Builds.Length == 0 && marker.OperationId == id &&
            await fixture.Coordinator.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, default) == null &&
            git.HistoryRemovalReceipt(owner, scope.WorkspaceId, plan) == receipt, "Git history receipt survives module release");
        var calls = fixture.Runner.EngineCalls;
        var conflict = false;
        try { await git.StartAsync(owner, DispatchRequest, DispatchKey, static () => true, default); }
        catch (GitBuildProblem error) when (error.Code == "git-build.idempotency-conflict") { conflict = true; }
        check(conflict && calls == fixture.Runner.EngineCalls && fixture.Runner.Builds == dispatches,
            "Git rejects retired build keys before preflight without dispatching again");
        var duplicate = marker with { OperationId = Guid.NewGuid(), PlanId = $"uplan-{Guid.NewGuid():N}" };
        var rejected = false;
        try
        {
            GitBuildLedger.ParseLedger(JsonSerializer.SerializeToUtf8Bytes(
                saved with { HistoryRemovals = [marker, duplicate] }, GitBuildLedger.Json));
        }
        catch (JsonException) { rejected = true; }
        check(rejected, "Git rejects duplicate retired build keys");
    }
}
