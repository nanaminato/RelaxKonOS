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
        var id = git.SetCredential(scope.UserId, new("selected", "fixture-selection")).Id;
        var peer = git.SetCredential(other, new("selected", "fixture-peer")).Id;
        GitCredentialRemovalRequest Review(TimeProvider? clock = null) =>
            new(GitCredentialRemoval.Review(git, scope, id, clock)!, GitCredentialRemovalReview.Target, id);
        GitCredentialRemovalReceipt? Apply(GitCredentialRemovalRequest request, BusinessRemovalScope? asCaller = null,
            Func<bool>? canCommit = null) =>
            GitCredentialRemoval.Apply(git, asCaller ?? scope, id, request, canCommit ?? (() => true), default);

        var stale = Review();
        var keep = git.SetCredential(scope.UserId, new("keep", "fixture-keep")).Id;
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
        var refs = git.RefsAsync(scope.UserId, new("https://github.com/example/project.git", "main", id), default);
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

        git.SetCredential(scope.UserId, new("selected", "fixture-replacement"));
        var saved = GitBuildLedger.ReadLedger(fixture.Ledger);
        check(saved.CredentialRemovals.Length == 1 && saved.Credentials.All(c => c.Id != id) &&
            await fixture.Coordinator.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, default) == null &&
            git.CredentialRemovalReceipt(scope.UserId, scope.WorkspaceId, plan) == receipt &&
            Apply(request) == receipt && git.Credentials(scope.UserId).Length == 2,
            "Git atomic removal receipt survives later writes and module release without deleting a replacement");
    }
}
