using RelaxKonOS.ServerModule.Tailscale;
using RelaxKonOS.ServerModule.Tailscale.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Settings;
using RelaxKonOS.Server.Tailscale;
using System.Security.Claims;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;

internal static class TailscaleLoginCoordinatorChecks
{
    internal static async Task RunAsync()
    {
        var count = 0;
        void Check(bool value) { if (!value) throw new Exception("Login coordinator assertion " + count); count++; }
        async Task Reject(Func<Task> action, int code, string problem)
        {
            try { await action(); throw new Exception("Expected login rejection: " + problem); }
            catch (TailscaleControlException ex) { Check(ex.StatusCode == code && ex.ProblemCode == problem); }
        }
        var folder = Directory.CreateTempSubdirectory("relaxkonos-login-coordinator-");
        try
        {
            var environment = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = folder.FullName }).Environment;
            var protection = new EphemeralDataProtectionProvider();
            var journal = new TailscaleLoginJournal(environment, protection);
            bool Settled() => RelaxKonOS.Server.Storage.Sqlite.PurgeSafety.TailscaleSettled(
                Path.Combine(folder.FullName, "data", "tailscale-login", "operations.db"), login: true);
            Check(Settled());
            var settings = new ServerRuntimeSettingsStore(Path.Combine(folder.FullName, "settings.json"));
            var host = new LoginHost();
            var grants = new Grants { Allowed = true };
            var clock = new Clock();
            var coordinator = new TailscaleLoginCoordinator(journal, host, grants, () => settings.Current.InstanceId, clock);
            var actor = Guid.NewGuid();
            var session = Guid.NewGuid();
            ClaimsPrincipal Principal(Guid? subject = null, Guid? loginSession = null) => new(new ClaimsIdentity(
                [.. TailscaleTestIdentity.Scope(), new("sub", (subject ?? actor).ToString("D")), new("sid", (loginSession ?? session).ToString("D"))], "test"));
            var principal = Principal();
            var other = Principal(Guid.NewGuid());
            var plans = new Dictionary<Guid,TailscaleScopedExecution>();
            TailscaleScopedPrepare Request()
            {
                var plan = TailscaleReviewedFixture.Plan("login");
                plans.Add(plan.Plan.Request.OperationId,plan);
                return plan.Plan.Request;
            }
            Task<string> Verify(CancellationToken ct) => Task.FromResult(host.Observation.Revision);
            Task<TailscaleLoginOperation> Submit(ClaimsPrincipal user, Guid id) =>
                coordinator.ExecuteReviewedAsync(user,plans[id],Verify,default);
            Task<TailscaleLoginOperation> Close(ClaimsPrincipal user,Guid id,TailscaleLoginRecoverySnapshot preview) =>
                coordinator.CloseReviewedAsync(user,id,(revision,expiry,_) =>
                    Task.FromResult(preview.Observation!.Revision == revision && preview.ExpiresAt == expiry),default);
            var request = Request();
            var id = request.OperationId;
            await Reject(() => Submit(new ClaimsPrincipal(),id),401,"tailscale.unauthenticated");
            await Reject(() => Submit(new ClaimsPrincipal(new ClaimsIdentity([new("sub",actor.ToString("D"))],"test")),id),
                401,"tailscale.unauthenticated");
            grants.Allowed = false;
            await Reject(() => Submit(principal,id),403,"tailscale.elevation_required");
            grants.Allowed = true;
            host.Observation = host.Observation with { BackendState="Running", CanStart=false };
            await Reject(() => Submit(principal,id),409,"tailscale.login.state_changed");
            host.Observation = host.Observation with { CanStart=true };
            await Reject(() => Submit(principal,id),409,"tailscale.login.state_changed");
            host.Observation = host.Observation with { BackendState="NeedsLogin" };
            await Reject(() => coordinator.ExecuteReviewedAsync(principal,plans[id] with { Confirmed=false },Verify,default),
                400,"tailscale.confirmation_required");
            await Reject(() => coordinator.ExecuteReviewedAsync(principal,plans[id],_=>Task.FromResult(new string('F',64)),default),
                409,"tailscale.login.state_changed");
            await Reject(() => coordinator.ExecuteReviewedAsync(principal,TailscaleReviewedFixture.Plan("login",expires:clock.GetUtcNow().AddMinutes(-1)),Verify,default),
                409,"tailscale.plan_expired");
            host.OnObserve = () => clock.Offset = TimeSpan.FromMinutes(6);
            await Reject(() => Submit(principal,id),409,"tailscale.plan_expired");
            Check(journal.Read(id) == null && host.Begins == 0);
            host.OnObserve = null;
            clock.Offset = TimeSpan.Zero;

            var successRequest = Request();
            var issuedPrepared = plans[successRequest.OperationId].Plan;
            var issued = await Submit(principal,successRequest.OperationId);
            Check(issued.State == TailscaleLoginState.Issued && host.Begins == 1 && host.LastCommand is { Confirmed: true } command
                && command.Intent.HostId == settings.Current.InstanceId && command.Intent.Actor == actor && command.Intent.SessionId == session
                && command.Intent.ExpectedRevision == host.Observation.Revision && command.Intent.ExpiresAt == issuedPrepared.ExpiresAt);
            Check((await Submit(principal,successRequest.OperationId)).State == TailscaleLoginState.Issued && host.Begins == 1);
            Check(!Settled());
            var persisted = journal.Read(successRequest.OperationId)!;
            Check(JsonSerializer.SerializeToUtf8Bytes(persisted, RelaxKonOsJsonOptions.Default)
                .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(persisted, TailscaleJournalJsonContext.Format.StoredTailscaleLoginOperation)));
            await Reject(() => coordinator.ExecuteReviewedAsync(principal,TailscaleReviewedFixture.Plan("login",successRequest.OperationId),Verify,default),
                409,"tailscale.idempotency_conflict");
            foreach (var key in new[] { "device_id", "workspace_id" })
            {
                var foreign = TailscaleTestIdentity.Replace(principal, key);
                await Reject(() => coordinator.GetAsync(foreign, successRequest.OperationId, default), 404, "tailscale.operation.not_found");
                await Reject(() => coordinator.ReadReviewedChallengeAsync(foreign,successRequest.OperationId,TailscaleReviewedFixture.Scope,default), 404, "tailscale.operation.not_found");
            }
            var reconnected = Principal(actor, Guid.NewGuid());
            Check((await coordinator.GetAsync(reconnected, successRequest.OperationId, default)).State == TailscaleLoginState.Issued);
            await Reject(() => Submit(reconnected,successRequest.OperationId), 404, "tailscale.operation.not_found");
            await Reject(() => coordinator.ReadReviewedChallengeAsync(reconnected,successRequest.OperationId,TailscaleReviewedFixture.Scope,default), 404, "tailscale.operation.not_found");
            await Reject(() => coordinator.GetAsync(other, successRequest.OperationId, default), 404, "tailscale.operation.not_found");

            grants.Allowed = false;
            await Reject(() => coordinator.ReadReviewedChallengeAsync(principal,successRequest.OperationId,TailscaleReviewedFixture.Scope,default), 403, "tailscale.elevation_required");
            grants.Allowed = true;
            host.ChallengeOverride = new(successRequest.OperationId, LoginHost.Url + "changed", host.Observation);
            await Reject(() => coordinator.ReadReviewedChallengeAsync(principal,successRequest.OperationId,TailscaleReviewedFixture.Scope,default), 409, "tailscale.login.challenge_unavailable");
            host.ChallengeOverride = new(successRequest.OperationId, LoginHost.Url, host.Observation with { Revision = new('F', 64) });
            await Reject(() => coordinator.ReadReviewedChallengeAsync(principal,successRequest.OperationId,TailscaleReviewedFixture.Scope,default), 409, "tailscale.login.challenge_unavailable");
            Check(!journal.Read(successRequest.OperationId)!.ChallengeClaimed);
            host.ChallengeOverride = new(Guid.NewGuid(), LoginHost.Url, host.Observation);
            await Reject(() => coordinator.ReadReviewedChallengeAsync(principal,successRequest.OperationId,TailscaleReviewedFixture.Scope,default), 409, "tailscale.login.challenge_unavailable");
            host.ChallengeOverride = new(successRequest.OperationId, "https://example.com/a/0123456789", host.Observation);
            await Reject(() => coordinator.ReadReviewedChallengeAsync(principal,successRequest.OperationId,TailscaleReviewedFixture.Scope,default), 409, "tailscale.login.challenge_unavailable");
            host.ChallengeOverride = new(successRequest.OperationId, LoginHost.Url, host.Observation with { PreferencesRevision = new('F', 64) });
            await Reject(() => coordinator.ReadReviewedChallengeAsync(principal,successRequest.OperationId,TailscaleReviewedFixture.Scope,default), 409, "tailscale.login.challenge_unavailable");
            host.ChallengeOverride = new(successRequest.OperationId, LoginHost.Url, host.Observation with { BackendState = "Running" });
            await Reject(() => coordinator.ReadReviewedChallengeAsync(principal,successRequest.OperationId,TailscaleReviewedFixture.Scope,default), 409, "tailscale.login.challenge_unavailable");
            host.ChallengeOverride = null;
            host.OnChallenge = () => clock.Offset = TimeSpan.FromMinutes(6);
            await Reject(() => coordinator.ReadReviewedChallengeAsync(principal,successRequest.OperationId,TailscaleReviewedFixture.Scope,default), 409, "tailscale.plan_expired");
            host.OnChallenge = null;
            clock.Offset = TimeSpan.Zero;
            await Reject(() => coordinator.ReadReviewedChallengeAsync(principal,successRequest.OperationId,new('F',64),default),404,"tailscale.operation.not_found");
            var attempts = host.Challenges;
            var challenge = await coordinator.ReadReviewedChallengeAsync(principal,successRequest.OperationId,TailscaleReviewedFixture.Scope,default);
            Check(challenge.OperationId == successRequest.OperationId && challenge.AuthenticationUrl == LoginHost.Url
                && challenge.ExpiresAt == issuedPrepared.ExpiresAt && host.Challenges == attempts + 1);
            Check(!challenge.ToString().Contains(LoginHost.Url, StringComparison.Ordinal));
            await Reject(() => coordinator.ReadReviewedChallengeAsync(principal,successRequest.OperationId,TailscaleReviewedFixture.Scope,default),
                409,"tailscale.login.challenge_unavailable");
            Check(host.Challenges == attempts + 1);
            host.Observation = new(new('D', 64), new('B', 64), "Running", false);
            var recovery = await coordinator.ReadRecoveryAsync(reconnected, successRequest.OperationId, default);
            Check(recovery.CanClose && recovery.Observation == host.Observation && recovery.ExpiresAt > DateTimeOffset.UtcNow);
            await Reject(() => Close(principal,successRequest.OperationId,recovery),409,"tailscale.recovery.preview_required");
            host.OnRecovery = () => clock.Offset = TimeSpan.FromMinutes(6);
            await Reject(() => Close(reconnected,successRequest.OperationId,recovery),409,"tailscale.login.recovery.preview_required");
            Check(host.Closes == 0);
            host.OnRecovery = null;
            clock.Offset = TimeSpan.Zero;
            await Reject(() => coordinator.CloseReviewedAsync(reconnected,Guid.Empty,(_,_,_)=>Task.FromResult(true),default),
                400,"tailscale.confirmation_required");
            await Reject(() => coordinator.CloseReviewedAsync(reconnected,successRequest.OperationId,(_,_,_)=>Task.FromResult(false),default),
                409,"tailscale.recovery.preview_required");
            var closure = await Close(reconnected,successRequest.OperationId,recovery);
            Check(closure.State == TailscaleLoginState.Issued && closure.Closure is { } accepted
                && accepted.Observation.Revision == host.Observation.Revision && accepted.Intent.Actor == actor && accepted.Intent.SessionId == session && host.Closes == 1);
            Check((await coordinator.GetAsync(principal, successRequest.OperationId, default)).Closure == closure.Closure);
            Check(Settled());
            var closedRecovery = await coordinator.ReadRecoveryAsync(principal, successRequest.OperationId, default);
            Check(!closedRecovery.CanClose && closedRecovery.Closure == closure.Closure && host.Recoveries == 3);
            await Reject(() => Close(reconnected,successRequest.OperationId,recovery),409,"tailscale.recovery.preview_required");
            Check(host.Closes == 1);
            await Reject(() => coordinator.ReadReviewedChallengeAsync(principal,successRequest.OperationId,TailscaleReviewedFixture.Scope,default), 409, "tailscale.login.challenge_unavailable");

            // An interrupted Applying record is never replayed and is reported as unknown.
            host.Observation = host.Observation with { BackendState = "NeedsLogin", CanStart = true };
            var interruptedRequest = Request();
            var interrupted = await Submit(principal,interruptedRequest.OperationId);
            var storedInterrupted = journal.Read(interrupted.OperationId)!;
            journal.Save(storedInterrupted with { Receipt = null, Operation = storedInterrupted.Operation with { State = TailscaleLoginState.Applying } });
            var normalized = await coordinator.GetAsync(principal, interruptedRequest.OperationId, default);
            Check(normalized.State == TailscaleLoginState.Unknown && normalized.ProblemCode == "tailscale.operation.interrupted");
            Check((await Submit(principal,interruptedRequest.OperationId)).State == TailscaleLoginState.Unknown && host.Begins == 2);
            // A Helper receipt recorded before the Server could save it is honoured once on read, not replayed.
            var recoveredRequest = Request();
            await Submit(principal,recoveredRequest.OperationId);
            var recoveredStored = journal.Read(recoveredRequest.OperationId)!;
            journal.Save(recoveredStored with { Receipt = null, Operation = recoveredStored.Operation with { State = TailscaleLoginState.Applying } });
            host.StoredReceipt = new(Guid.NewGuid(), TailscaleLoginState.Completed, DateTimeOffset.UtcNow);
            Check((await coordinator.GetAsync(principal, recoveredRequest.OperationId, default)).State == TailscaleLoginState.Unknown);
            host.StoredReceipt = new(recoveredRequest.OperationId, TailscaleLoginState.Completed, default);
            Check((await coordinator.GetAsync(principal, recoveredRequest.OperationId, default)).State == TailscaleLoginState.Unknown);
            host.StoredReceipt = new(recoveredRequest.OperationId, TailscaleLoginState.Issued, DateTimeOffset.UtcNow,
                host.Observation.PreferencesRevision, host.Observation.Revision, new('C', 64));
            var evidence = host.StoredReceipt with { ChallengeFingerprint = TailscaleLoginUrl.Fingerprint(LoginHost.Url) };
            foreach (var invalid in new[] { evidence with { ChallengeFingerprint = null },
                evidence with { PreferencesRevision = new('F', 64) }, evidence with { ObservedRevision = "invalid" },
                evidence with { State = TailscaleLoginState.Completed } })
            {
                host.StoredReceipt = invalid;
                Check((await coordinator.GetAsync(principal, recoveredRequest.OperationId, default)).State == TailscaleLoginState.Unknown);
            }
            host.StoredReceipt = evidence;
            host.OnReceipt = () => grants.Allowed = false;
            await Reject(() => coordinator.GetAsync(principal,recoveredRequest.OperationId,default),403,"tailscale.elevation_required");
            Check(journal.Read(recoveredRequest.OperationId)!.Receipt == null);
            host.OnReceipt = null;
            grants.Allowed = true;
            var reconciled = await coordinator.GetAsync(principal, recoveredRequest.OperationId, default);
            Check(journal.Read(recoveredRequest.OperationId)!.Receipt == evidence);
            host.StoredReceipt = evidence with { State = TailscaleLoginState.Completed, ChallengeFingerprint = null };
            Check((await coordinator.GetAsync(principal, recoveredRequest.OperationId, default)).State == TailscaleLoginState.Issued);
            var reopened = new TailscaleLoginCoordinator(new TailscaleLoginJournal(environment, protection),
                host, grants, () => settings.Current.InstanceId, clock);
            var recoveredChallenge = await reopened.ReadReviewedChallengeAsync(principal, recoveredRequest.OperationId,
                TailscaleReviewedFixture.Scope, default);
            Check(recoveredChallenge.AuthenticationUrl == LoginHost.Url && journal.Read(recoveredRequest.OperationId)!.ChallengeClaimed);
            await Reject(() => coordinator.ReadReviewedChallengeAsync(principal, recoveredRequest.OperationId,
                TailscaleReviewedFixture.Scope, default),409,"tailscale.login.challenge_unavailable");
            Check(!Settled());
            Console.WriteLine("PASS encrypted login journal reopened under the same protection provider, original challenge issued once and purge still blocked.");
            Console.WriteLine("PASS login receipt recovery rejects mismatched evidence and late revocation, preserves immutable issuance and rejects substituted official URLs.");
            Check(reconciled.State == TailscaleLoginState.Issued && host.Receipts > 0);
            host.StoredReceipt = null;
            // A prepared plan that never reached a native command has no original evidence to reconcile.
            var neverRequest = Request();
            await Reject(() => coordinator.ReadRecoveryAsync(principal,neverRequest.OperationId,default),404,"tailscale.operation.not_found");
            // A native submission whose result was lost stays unknown, and its closure is idempotent.
            var failingRequest = Request();
            host.FailBegin = true;
            var unknown = await Submit(principal,failingRequest.OperationId);
            Check(unknown.State == TailscaleLoginState.Unknown && unknown.ProblemCode == "tailscale.login.outcome_unknown" && host.Begins == 4);
            var unknownPreview = await coordinator.ReadRecoveryAsync(principal, failingRequest.OperationId, default);
            var unknownClosure = await Close(principal,failingRequest.OperationId,unknownPreview);
            Check(unknownClosure.State == TailscaleLoginState.Unknown && unknownClosure.Closure is not null && host.Closes == 2);

            // An issued challenge is not re-delivered after the plan expires.
            host.FailBegin = false;
            var lateRequest = Request();
            Check((await Submit(principal,lateRequest.OperationId)).State == TailscaleLoginState.Issued);
            clock.Offset = TimeSpan.FromMinutes(3);
            await Reject(() => coordinator.ReadReviewedChallengeAsync(principal,lateRequest.OperationId,TailscaleReviewedFixture.Scope,default), 409, "tailscale.plan_expired");

            clock.Offset = TimeSpan.Zero;
            // Approval-required is also an unresolved Helper intent and must have a closure path.
            host.ReceiptState = TailscaleLoginState.ApprovalRequired;
            var approval = Request();
            Check((await Submit(principal,approval.OperationId)).State == TailscaleLoginState.ApprovalRequired);
            var approvalPreview = await coordinator.ReadRecoveryAsync(principal, approval.OperationId, default);
            Check(approvalPreview.CanClose);
            var approvalClosed = await Close(principal,approval.OperationId,approvalPreview);
            Check(approvalClosed.State == TailscaleLoginState.ApprovalRequired && approvalClosed.Closure is not null);

            host.OmitFingerprint = true;
            host.ReceiptState = TailscaleLoginState.Issued;
            var incomplete = Request();
            Check((await Submit(principal,incomplete.OperationId)).State == TailscaleLoginState.Unknown);
            Check(journal.Read(incomplete.OperationId)!.Receipt == null);
            try { journal.Save(persisted with { Receipt = null }); throw new Exception("Missing issuance evidence persisted."); }
            catch (InvalidDataException) { Check(journal.Read(successRequest.OperationId)!.ChallengeClaimed); }

            // Server journal is encrypted and contains neither identity nor the browser URL.
            var database = Path.Combine(folder.FullName, "data", "tailscale-login", "operations.db");
            var bytes = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(database));
            Check(!bytes.Contains(actor.ToString("D")) && !bytes.Contains(session.ToString("D")) && !bytes.Contains("login.tailscale.com")
                && !bytes.Contains(TailscaleLoginUrl.Fingerprint(LoginHost.Url)));
            Console.WriteLine($"{count} Tailscale login coordinator checks passed.");
        }
        finally { folder.Delete(true); }
    }

    private sealed class LoginHost : ITailscaleLoginHost
    {
        internal const string Url = "https://login.tailscale.com/a/0123456789abcdef";
        internal TailscaleLoginObservation Observation = new(new('A', 64), new('B', 64), "NeedsLogin", true);
        internal int Observes, Begins, Challenges, Recoveries, Closes, Receipts;
        internal bool FailBegin, OmitFingerprint;
        internal TailscaleLoginCommand? LastCommand;
        internal TailscaleLoginReceipt? StoredReceipt;
        internal TailscaleLoginState ReceiptState = TailscaleLoginState.Issued;
        internal TailscaleLoginChallenge? ChallengeOverride;
        internal Action? OnChallenge;
        internal Action? OnReceipt;
        internal Action? OnObserve;
        internal Action? OnRecovery;

        public Task<TailscaleLoginObservation> ObserveAsync(CancellationToken cancellationToken)
        { Observes++; OnObserve?.Invoke(); return Task.FromResult(Observation); }

        public Task<TailscaleLoginReceipt> BeginAsync(TailscaleLoginCommand command, CancellationToken cancellationToken)
        {
            Begins++; LastCommand = command;
            if (FailBegin) throw new TailscaleControlException(503, "tailscale.login.unavailable");
            return Task.FromResult(new TailscaleLoginReceipt(command.Intent.OperationId, ReceiptState, DateTimeOffset.UtcNow,
                Observation.PreferencesRevision, Observation.Revision, !OmitFingerprint && ReceiptState == TailscaleLoginState.Issued ? TailscaleLoginUrl.Fingerprint(Url) : null));
        }

        public Task<TailscaleLoginReceipt?> GetReceiptAsync(TailscaleLoginIntent intent, CancellationToken cancellationToken)
        {
            Receipts++; OnReceipt?.Invoke();
            return Task.FromResult(StoredReceipt);
        }

        public Task<TailscaleLoginChallenge> ReadChallengeAsync(TailscaleLoginIntent intent, CancellationToken cancellationToken)
        { Challenges++; OnChallenge?.Invoke(); return Task.FromResult(ChallengeOverride ?? new TailscaleLoginChallenge(intent.OperationId, Url, Observation)); }

        public Task<TailscaleLoginObservation> ReadRecoveryAsync(TailscaleLoginIntent intent, CancellationToken cancellationToken)
        { Recoveries++; OnRecovery?.Invoke(); return Task.FromResult(Observation); }

        public Task<TailscaleLoginClosure> CloseAsync(TailscaleLoginIntent intent, TailscaleLoginCloseRequest request, CancellationToken cancellationToken)
        { Closes++; return Task.FromResult(new TailscaleLoginClosure(intent, Observation, DateTimeOffset.UtcNow)); }

        public Task<TailscaleLoginClosure?> GetClosureAsync(TailscaleLoginIntent intent, CancellationToken cancellationToken) =>
            Task.FromResult<TailscaleLoginClosure?>(null);
    }

    private sealed class Grants : ITailscaleControlAuthorization
    {
        internal bool Allowed;
        public bool IsGranted(ClaimsPrincipal principal) => Allowed;
    }
    private sealed class Clock : TimeProvider
    {
        internal TimeSpan Offset;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.Add(Offset);
    }
}
