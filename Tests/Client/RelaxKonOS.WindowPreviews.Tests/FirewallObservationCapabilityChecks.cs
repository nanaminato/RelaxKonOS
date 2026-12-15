using System.Net;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Protocol.Privileged;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;

internal static class FirewallObservationCapabilityChecks
{
    public static async Task RunAsync()
    {
        var id = new AppId("relaxkonos.firewall");
        var grants = new Permission();
        var auth = DispatchProxy.Create<IAuthSession, EventAlertsAuthFixture>();
        var session = (EventAlertsAuthFixture)(object)auth;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "firewall-observation.json"));
        var broker = new Broker();
        using var transport = new Reader();
        using var http = new HttpClient(transport);
        using var lifetime = new CancellationTokenSource();
        IServerFirewallObservation client = new ServerFirewallObservationCapability(id, grants,
            new ExternalServerConnection(memory.Capture(auth)), http, broker, lifetime.Token);
        async Task Reject<T>(FirewallRuleChange? change = null) where T : Exception
        {
            try
            {
                if (change == null) await client.ObserveRulesAsync();
                else await client.PreviewRuleChangeAsync(change);
            }
            catch (T) { return; }
            throw new Exception($"Expected {typeof(T).Name}");
        }
        await Reject<UnauthorizedAccessException>();
        grants.Read = true;
        var snapshot = await client.ObserveRulesAsync();
        if (transport.Calls != 1 || snapshot.Rules.Items.Single().Value.Ufw?.Port != "443")
            throw new Exception("Read-only permission or rule projection was lost");
        var change = new FirewallRuleChange(FirewallRuleChangeKind.Create, snapshot.RuleSetRevision, null, null,
            new("allow", "in", "tcp", "any", "any", "8443"));
        await Reject<UnauthorizedAccessException>(change);
        grants.Manage = true;
        var approval = await client.PreviewRuleChangeAsync(change);
        if (approval.ReviewId != "review" || transport.Calls != 2)
            throw new Exception("Preview did not enforce a distinct management permission");
        var operationId = Guid.NewGuid();
        broker.Target = new FirewallOperationRequest(operationId, change, approval.ReviewId!).ElevationTarget();
        async Task Unsent(FirewallRulePreview approved)
        {
            try { await client.ApplyRuleChangeAsync(operationId, approved); }
            catch (FirewallNotSubmittedException) { return; }
            throw new Exception("Unapproved change reached submission");
        }
        await Unsent(approval with { });
        grants.ManageRevision++;
        await Unsent(approval);
        if (broker.Prompts != 0) throw new Exception("Stale approval prompted");
        broker.DuringPrompt = () => grants.Revision++;
        await Unsent(await client.PreviewRuleChangeAsync(change));
        broker.DuringPrompt = null;
        approval = await client.PreviewRuleChangeAsync(change);
        var sent = await client.ApplyRuleChangeAsync(operationId, approval);
        await Unsent(approval);
        var confirmed = await client.GetOperationAsync(operationId);
        if (sent.Phase != FirewallOperationPhase.Unconfirmed || confirmed.Phase != FirewallOperationPhase.Verified ||
            broker.Prompts != 2 || transport.Writes != 1) throw new Exception("Unexpected firewall submission or retry");
        grants.Manage = false;
        try { await client.GetOperationAsync(operationId); throw new Exception("Missing management check"); }
        catch (UnauthorizedAccessException) { }
        grants.Manage = true;
        try { await client.GetOperationAsync(Guid.NewGuid()); throw new Exception("Wrong operation accepted"); }
        catch (JsonException) { }
        Console.WriteLine("PASS Firewall single-use approval, scope change before and during elevation, receipt ID and GET-only recovery.");
        var calls = transport.Calls;
        var policy = await client.ObservePolicyAsync();
        var intent = new FirewallPolicyIntent(FirewallPolicyAction.SetEnabled, policy.Revision!, false);
        var policyId = Guid.NewGuid();
        var review = await client.PreviewPolicyAsync(intent);
        var body = new FirewallPolicyRequest(policyId, intent, review.ReviewId!);
        broker.Capability = body.Capability();
        broker.Target = body.ElevationTarget();
        async Task RejectPolicy(FirewallPolicyReviewResult result)
        {
            try { await client.ApplyPolicyAsync(policyId, result); }
            catch (FirewallNotSubmittedException) { return; }
            throw new Exception("Invalid policy approval submitted");
        }
        await RejectPolicy(review with { });
        broker.DuringPrompt = () => grants.ManageRevision++;
        await RejectPolicy(review);
        broker.DuringPrompt = null;
        review = await client.PreviewPolicyAsync(intent);
        var pending = await client.ApplyPolicyAsync(policyId, review);
        await RejectPolicy(review);
        var resolved = await client.GetPolicyOperationAsync(policyId);
        if (pending.Phase != FirewallOperationPhase.Unconfirmed || resolved.Phase != FirewallOperationPhase.Verified ||
            broker.Prompts != 4 || transport.PolicyWrites != 1 || transport.Calls != calls + 5)
            throw new Exception("Policy SDK repeated dispatch or failed to recover");
        Console.WriteLine("PASS Firewall policy SDK single-use review, permission revocation, scoped elevation and recovery.");
        transport.Wrong = true;
        await Reject<JsonException>(change);
        transport.Wrong = false;
        transport.BeforeReturn = () => grants.ManageRevision++;
        await Reject<UnauthorizedAccessException>(change);
        transport.BeforeReturn = null;
        transport.ArrayResponse = true;
        await Reject<JsonException>();
        transport.ArrayResponse = false;
        transport.BeforeReturn = () => grants.Revision++;
        await Reject<UnauthorizedAccessException>();
        transport.BeforeReturn = () => session.ServiceId = "https://replacement.invalid";
        await Reject<InvalidOperationException>();
        await Reject<InvalidOperationException>();
        lifetime.Cancel();
        await Reject<OperationCanceledException>();
        if (transport.Calls != 17) throw new Exception("Denied call reached the network or old response was retried");
        Console.WriteLine("PASS Firewall SDK read scope, strict contract, revision change and stale connection.");
    }

    private sealed class Broker : IHostElevationBroker
    {
        internal int Prompts;
        internal HostElevationCapability Capability = HostElevationCapability.FirewallRuleApply;
        internal string? Target;
        internal Action? DuringPrompt;
        public Task<bool> RequestGrantAsync(HostElevationCapability capability, string target, CancellationToken ct)
        {
            Prompts++;
            DuringPrompt?.Invoke();
            return Task.FromResult(capability == Capability && target == Target);
        }
        public Task<T> ExecuteAsync<T>(HostElevationCapability capability, string target, Func<Task<T>> operation,
            CancellationToken ct) => throw new Exception("Firewall must not retry a submission");
    }

    private sealed class Reader : HttpMessageHandler
    {
        internal int Calls;
        internal int Writes;
        internal int PolicyWrites;
        private Guid policyId;
        private Guid submitted;
        internal bool Wrong;
        internal bool ArrayResponse;
        internal Action? BeforeReturn;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (request.RequestUri?.Host != "fixture.invalid" ||
                request.Headers.Authorization is not { Scheme: "Bearer", Parameter: "fixture-token" })
                throw new Exception("Unauthenticated firewall request");
            static HttpResponseMessage Reply<T>(T value) => new(HttpStatusCode.OK)
                { Content = JsonContent.Create(value, options: RelaxKonOsJsonOptions.Default) };
            var path = request.RequestUri.PathAndQuery;
            var before = new FirewallPolicyProfile("ufw", true, "deny", "allow");
            if (request.Method == HttpMethod.Get && path == FirewallApiRoutes.Policy)
                return Reply(new FirewallPolicyObservation(ObservationSummary.Create(DateTimeOffset.UtcNow,
                    [new("firewall.ufw", ObservationSourceStatus.Succeeded, [])]), new string('A', 64), [before], true));
            if (request.Method == HttpMethod.Post && path == FirewallApiRoutes.PolicyPreview)
            {
                var intent = await request.Content!.ReadFromJsonAsync<FirewallPolicyIntent>(RelaxKonOsJsonOptions.Default, ct);
                return Reply(new FirewallPolicyReviewResult(intent!, [before], [], "policy-review", DateTimeOffset.UtcNow.AddMinutes(1)));
            }
            if (request.Method == HttpMethod.Post && path == FirewallApiRoutes.PolicyApply)
            {
                var body = await request.Content!.ReadFromJsonAsync<FirewallPolicyRequest>(RelaxKonOsJsonOptions.Default, ct);
                if (body is not { ReviewId: "policy-review", Change.Enabled: false } || ++PolicyWrites != 1)
                    throw new Exception("Unexpected policy change");
                policyId = body.OperationId;
                return Reply(new FirewallReceipt(policyId, FirewallOperationPhase.Unconfirmed, DateTimeOffset.UtcNow, null));
            }
            if (request.Method == HttpMethod.Get && request.Content == null &&
                path == FirewallApiRoutes.PolicyOperation.Replace("{operationId:guid}", policyId.ToString("D")))
                return Reply(new FirewallReceipt(policyId, FirewallOperationPhase.Verified, DateTimeOffset.UtcNow, new(true, true, true)));
            if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath == FirewallApiRoutes.RuleApply)
            {
                var apply = await request.Content!.ReadFromJsonAsync<FirewallOperationRequest>(RelaxKonOsJsonOptions.Default, ct);
                if (apply is not { ReviewId: "review", Change.Desired.Port: "8443" } || ++Writes != 1)
                    throw new Exception("Unexpected deployment");
                submitted = apply.OperationId;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(
                    new FirewallReceipt(submitted, FirewallOperationPhase.Unconfirmed, DateTimeOffset.UtcNow, null),
                    options: RelaxKonOsJsonOptions.Default) };
            }
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.Contains("/firewall/operations/") &&
                request.Content == null)
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(
                    new FirewallReceipt(submitted, FirewallOperationPhase.Verified, DateTimeOffset.UtcNow, new(true, true, true)),
                    options: RelaxKonOsJsonOptions.Default) };
            if (request.Method == HttpMethod.Post && request.RequestUri?.Host == "fixture.invalid" &&
                request.RequestUri.PathAndQuery == FirewallApiRoutes.RulePreview &&
                request.Headers.Authorization is { Scheme: "Bearer", Parameter: "fixture-token" })
            {
                var change = await request.Content!.ReadFromJsonAsync<FirewallRuleChange>(RelaxKonOsJsonOptions.Default, ct);
                if (change is not { Desired.Port: "8443" }) throw new Exception("Preview lost desired scope");
                BeforeReturn?.Invoke();
                var preview = new FirewallRulePreview("review", DateTimeOffset.UtcNow.AddMinutes(1),
                    Wrong ? change with { ExpectedRuleSetRevision = new string('D', 64) } : change, [], []);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(preview, options: RelaxKonOsJsonOptions.Default) };
            }
            if (request.Method != HttpMethod.Get || request.RequestUri?.Host != "fixture.invalid" ||
                request.RequestUri.PathAndQuery != FirewallApiRoutes.Rules || request.Content != null ||
                request.Headers.Authorization is not { Scheme: "Bearer", Parameter: "fixture-token" })
                throw new Exception("Unexpected firewall request");
            BeforeReturn?.Invoke();
            var summary = ObservationSummary.Create(DateTimeOffset.UtcNow, [new("firewall.ufw", ObservationSourceStatus.Succeeded, [])]);
            var data = new FirewallRuleSet(new string('A', 64),
                new("create", ActionAvailability.Denied, "read_only"), new(summary, [
                new("firewall.ufw", new string('B', 64), "native", new string('C', 64),
                    new(1, null, "allow", "in", false, new("IPv4", "Anywhere", "Anywhere", "443", "tcp", null, null), null),
                    [new("update", ActionAvailability.Denied, "read_only"), new("remove", ActionAvailability.Denied, "read_only")])
            ]));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = ArrayResponse ? JsonContent.Create(Array.Empty<FirewallRuleDto>()) :
                    JsonContent.Create(data, options: RelaxKonOsJsonOptions.Default)
            };
        }
    }

    private sealed class Permission : IAppPermissionManager
    {
        internal bool Manage;
        internal long ManageRevision;
        internal long Revision;
        internal bool Read;
        public bool IsGranted(AppId id, string permission) =>
            id.Value == "relaxkonos.firewall" && (permission == AppPermissions.ServerFirewallRead && Read ||
                permission == AppPermissions.ServerFirewallManage && Manage);
        public long GetRevision(AppId id, string permission) => permission == AppPermissions.ServerFirewallManage ? ManageRevision : Revision;
        public AppPermissionStatus GetUserDecision(AppId id, string permission) => AppPermissionStatus.Undecided;
        public AppPermissionStatus GetStatus(AppId id, string permission) =>
            IsGranted(id, permission) ? AppPermissionStatus.Granted : AppPermissionStatus.Denied;
        public void SetStatus(AppId id, string permission, AppPermissionStatus status) => throw new NotSupportedException();
        public void SetGranted(AppId id, string permission, bool granted) => throw new NotSupportedException();
        public void Clear(AppId id) => throw new NotSupportedException();
    }
}
