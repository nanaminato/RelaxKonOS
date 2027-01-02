using RelaxKonOS.ServerModule.Tailscale;
using RelaxKonOS.ServerModule.Tailscale.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Tailscale;
using System.Security.Claims;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;

internal static class TailscaleControlChecks
{
    public static async Task RunAsync()
    {
        var count = 0;
        void Check(bool value) { if (!value) throw new Exception("Tailscale control assertion " + count); count++; }
        async Task Reject(Func<Task> action, int code, string problem)
        {
            try { await action(); throw new Exception("Expected rejection: " + problem); }
            catch (TailscaleControlException ex) { Check(ex.StatusCode == code && ex.ProblemCode == problem); }
        }
        var folder = Directory.CreateTempSubdirectory("relaxkonos-tailscale-");
        try
        {
            var environment = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = folder.FullName }).Environment;
            var protection = new EphemeralDataProtectionProvider();
            var journal = new TailscaleOperationJournal(environment, protection);
            bool Settled() => RelaxKonOS.Server.Storage.Sqlite.PurgeSafety.TailscaleSettled(
                Path.Combine(folder.FullName, "data", "tailscale-operations", "operations.db"), login: false);
            Check(Settled());
            var host = new ControlHost();
            var grants = new StubGrants { Allowed = true };
            var coordinator = new TailscaleOperationCoordinator(journal, host, grants);
            var principal = new ClaimsPrincipal(new ClaimsIdentity([.. TailscaleTestIdentity.Session(), new("sub", Guid.NewGuid().ToString())], "test"));
            var other = new ClaimsPrincipal(new ClaimsIdentity([.. TailscaleTestIdentity.Session(), new("sub", Guid.NewGuid().ToString())], "test"));
            var plan = TailscaleReviewedFixture.Plan("connect");
            var id = plan.Plan.Request.OperationId;
            var original = host.Snapshot.Revision;
            Task<TailscaleControlApproval> Verify(CancellationToken _) => Task.FromResult(new TailscaleControlApproval(original));
            Task<TailscaleOperation> Submit(TailscaleScopedExecution reviewed, CancellationToken ct = default) =>
                coordinator.ExecuteReviewedAsync(principal,reviewed,_ => Task.FromResult(new TailscaleControlApproval(
                    host.Snapshot.Revision, reviewed.Plan.Request.Preferences?.ExitNode == "100.64.0.9" ? new string('F', 64) : null)),ct);
            var duplicate = new ClaimsIdentity(principal.Identity!);
            duplicate.AddClaim(new Claim("device_id", Guid.NewGuid().ToString()));
            foreach (var invalid in new[] { new ClaimsPrincipal(duplicate), new ClaimsPrincipal() })
                await Reject(() => coordinator.ExecuteReviewedAsync(invalid,plan,Verify,default),401,"tailscale.unauthenticated");
            await Reject(() => Submit(plan with { Confirmed=false }),400,"tailscale.confirmation_required");
            await Reject(() => Submit(TailscaleReviewedFixture.Plan("login")),400,"tailscale.invalid_request");
            grants.Allowed = false;
            await Reject(() => Submit(plan),403,"tailscale.elevation_required");
            Check(host.Reads == 0);
            grants.Allowed = true;
            host.Snapshot = host.Snapshot with { Authenticated=false };
            await Reject(() => Submit(plan),409,"tailscale.login_required");
            host.Snapshot = host.Snapshot with { Authenticated=true,CanControl=false };
            await Reject(() => Submit(plan),409,"tailscale.control_unavailable");
            host.Snapshot = host.Snapshot with { CanControl=true };
            host.OnRead = () => grants.Allowed = false;
            await Reject(() => Submit(plan),403,"tailscale.elevation_required");
            Check(host.Executions == 0 && journal.Read(id) == null);
            host.OnRead = null;
            grants.Allowed = true;
            using (var held = await journal.AcquireAsync(default))
            using (var cancelled = new CancellationTokenSource(50))
            {
                try { await Submit(plan,cancelled.Token); throw new Exception("Lock wait ignored cancellation"); }
                catch (OperationCanceledException) { Check(host.Executions == 0); }
            }
            host.Snapshot = host.Snapshot with { Revision = new('B',64) };
            await Reject(() => coordinator.ExecuteReviewedAsync(principal,plan,Verify,default),409,"tailscale.revision_conflict");
            host.Snapshot = host.Snapshot with { Revision=original };
            using var cancellation = new CancellationTokenSource();
            host.OnExecute = () =>
            {
                Check(journal.Read(id)?.Operation.State == TailscaleOperationState.Applying);
                Check(!Settled());
                cancellation.Cancel();
            };
            var applied = await Submit(plan,cancellation.Token);
            Check(applied.State == TailscaleOperationState.Applied && host.Executions == 1 && !host.LastToken.CanBeCanceled);
            Check(Settled());
            var persisted = journal.Read(id)!;
            Check(persisted.Review == plan.Plan);
            Check(JsonSerializer.SerializeToUtf8Bytes(persisted, RelaxKonOsJsonOptions.Default)
                .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(persisted, TailscaleJournalJsonContext.Format.StoredTailscaleOperation)));
            foreach (var key in new[] { "device_id", "workspace_id", "sid" })
            {
                var foreign = TailscaleTestIdentity.Replace(principal,key);
                await Reject(() => coordinator.ExecuteReviewedAsync(foreign,plan,Verify,default),409,"tailscale.idempotency_conflict");
                if (key == "sid") Check(await coordinator.GetAsync(foreign,id,default) == applied);
                else await Reject(() => coordinator.GetAsync(foreign,id,default),404,"tailscale.operation.not_found");
            }
            await Reject(() => Submit(TailscaleReviewedFixture.Plan("disconnect",id)),409,"tailscale.idempotency_conflict");
            await Reject(() => coordinator.GetAsync(other,id,default),404,"tailscale.operation.not_found");
            Check(await Submit(plan) == applied && host.Executions == 1);
            var reopened = new TailscaleOperationCoordinator(new(environment,protection),host,grants);
            Check(await reopened.GetAsync(principal,id,default) == applied);
            Check(await reopened.ExecuteReviewedAsync(principal,plan,Verify,default) == applied && host.Executions == 1);
            Check(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(folder.FullName, "data", "tailscale-operations", "operations.db"))).Contains(principal.FindFirst("sub")!.Value));
            host.OnExecute = null;
            // Two equal concurrent submissions share one mutation and one immutable result.
            var concurrent = TailscaleReviewedFixture.Plan("disconnect");
            var results = await Task.WhenAll(Submit(concurrent),reopened.ExecuteReviewedAsync(principal,concurrent,
                _ => Task.FromResult(new TailscaleControlApproval(host.Snapshot.Revision)),default));
            Check(results[0] == results[1] && host.Executions == 2);
            var unknown = TailscaleReviewedFixture.Plan("connect");
            host.Throw = true;
            Check((await Submit(unknown)).State == TailscaleOperationState.Unknown);
            var executions = host.Executions;
            Check((await reopened.ExecuteReviewedAsync(principal,unknown,Verify,default)).State == TailscaleOperationState.Unknown && host.Executions == executions);
            host.Throw = false;
            var stored = journal.Read(unknown.Plan.Request.OperationId)!;
            journal.Save(stored with { Operation = stored.Operation with { State=TailscaleOperationState.Applying } });
            host.OnResult = () => grants.Allowed = false;
            await Reject(() => reopened.GetAsync(principal,unknown.Plan.Request.OperationId,default),403,"tailscale.elevation_required");
            Check(journal.Read(unknown.Plan.Request.OperationId)!.Operation.State == TailscaleOperationState.Applying);
            host.OnResult = null;
            grants.Allowed = true;
            var receipt = await reopened.GetAsync(principal,unknown.Plan.Request.OperationId,default);
            Check(receipt.State == TailscaleOperationState.Unknown && receipt.ProblemCode == "tailscale.operation.interrupted");
            Check((await Submit(unknown)).State == TailscaleOperationState.Unknown && host.Executions == executions);
            await Reject(() => Submit(TailscaleReviewedFixture.Plan("connect",expires:DateTimeOffset.UtcNow.AddMinutes(-1))),409,"tailscale.plan_expired");
            host.WrongIdentity = true;
            Check((await Submit(TailscaleReviewedFixture.Plan("connect"))).State == TailscaleOperationState.Unknown);
            host.WrongIdentity = false;
            // The extended official preference set shares the same revision and verified readback.
            var preferences = new TailscalePreferences(true, false, true, "100.64.0.9", true, false, true, false);
            TailscaleScopedExecution Change(TailscalePreferences desired) =>
                TailscaleReviewedFixture.Plan("preferences",previous:host.Snapshot.Preferences,desired:desired);
            Check((await Submit(Change(preferences))).State == TailscaleOperationState.Applied && host.Snapshot.Preferences == preferences);
            await Reject(() => Submit(Change(preferences with { ExitNode="bad" })),409,"tailscale.revision_conflict");
            host.WrongReadback = true;
            Check((await Submit(Change(preferences with { ShieldsUp=false }))).State == TailscaleOperationState.Unknown);
            host.WrongReadback = false;
            host.ChangeUnrelated = true;
            Check((await Submit(TailscaleReviewedFixture.Plan("disconnect"))).State == TailscaleOperationState.Unknown);
            var clock = new TailscaleControlTestClock();
            var timed = new TailscaleOperationCoordinator(journal,host,grants,clock);
            host.ChangeUnrelated = false; host.Snapshot = host.Snapshot with { Connected = false };
            var expiring = TailscaleReviewedFixture.Plan("connect");
            var executionsBeforeExpiry = host.Executions;
            host.OnRead = () => clock.UtcNow = expiring.Plan.ExpiresAt;
            await Reject(() => timed.ExecuteReviewedAsync(principal,expiring,_ => Task.FromResult(new TailscaleControlApproval(host.Snapshot.Revision)),default),409,"tailscale.plan_expired");
            host.OnRead = null;
            Check(host.Executions == executionsBeforeExpiry && journal.Read(expiring.Plan.Request.OperationId) == null);
            var loggedOut = await Submit(TailscaleReviewedFixture.Plan("logout"));
            Check(loggedOut.State == TailscaleOperationState.Applied && !host.Snapshot.Authenticated && !host.Snapshot.CanControl);
            await Reject(() => Submit(TailscaleReviewedFixture.Plan("logout")),409,"tailscale.control_unavailable");
            Console.WriteLine($"{count} Tailscale durable control checks passed.");
        }
        finally { folder.Delete(recursive: true); }
    }

    private sealed class ControlHost : ITailscaleControlHost
    {
        public TailscaleControlSnapshot Snapshot = new(new('A', 64), false, true, true,
            Preferences: new(true, false, false, null, false, false, false, false), Platform: "linux");
        public int Reads, Executions;
        public CancellationToken LastToken;
        public Action? OnExecute, OnRead, OnResult;
        public bool Throw, WrongIdentity, WrongReadback, ChangeUnrelated;
        public Task<TailscaleControlResult?> GetResultAsync(Guid operationId, CancellationToken cancellationToken)
        { OnResult?.Invoke(); return Task.FromResult<TailscaleControlResult?>(null); }
        public Task<TailscaleRecoverySnapshot> ReadRecoveryAsync(Guid operationId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<TailscaleRecoveryClosure> CloseAsync(TailscaleCloseRequest request, string actor, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<TailscaleRecoveryClosure?> GetClosureAsync(Guid operationId, CancellationToken cancellationToken) => Task.FromResult<TailscaleRecoveryClosure?>(null);
        public Task<TailscaleControlSnapshot> ReadAsync(CancellationToken cancellationToken)
        { Reads++; OnRead?.Invoke(); return Task.FromResult(Snapshot); }
        public Task<TailscaleControlResult> ExecuteAsync(TailscalePrepareRequest request, CancellationToken cancellationToken)
        {
            if (request.Preferences?.ExitNode == "100.64.0.9" && request.ExitNodeFingerprint != new string('F', 64))
                throw new Exception("Lost approved peer binding");
            Executions++; LastToken = cancellationToken; OnExecute?.Invoke();
            if (Throw) throw new IOException("private native diagnostic");
            if (!WrongReadback) Snapshot = Snapshot with {
                Connected = request.Action is TailscaleAction.ConfigurePreferences ? Snapshot.Connected : request.Action == TailscaleAction.Connect,
                Authenticated = request.Action == TailscaleAction.Logout ? false : Snapshot.Authenticated,
                CanControl = request.Action == TailscaleAction.Logout ? false : Snapshot.CanControl,
                Preferences = request.Preferences ?? Snapshot.Preferences,
                Revision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Guid.NewGuid().ToByteArray())) };
            if (ChangeUnrelated) Snapshot = Snapshot with { Preferences = Snapshot.Preferences! with { AcceptDns = !Snapshot.Preferences.AcceptDns } };
            return Task.FromResult(new TailscaleControlResult(WrongIdentity ? Guid.NewGuid() : request.OperationId, true, Snapshot));
        }
    }
}

internal sealed class TailscaleControlTestClock : TimeProvider
{
    internal DateTimeOffset UtcNow = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => UtcNow;
}
