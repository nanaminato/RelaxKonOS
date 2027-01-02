using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.ProxyServer;

if (args is ["--queue-recovery-worker", var recoveryRoot, var recoveryStage])
{
    await QueueRecoveryChecks.RunWorkerAsync(recoveryRoot, recoveryStage);
    return;
}
if (args is ["--queue-recovery-only"])
{
    await QueueRecoveryChecks.RunAsync();
    return;
}

var root = Path.Combine(Path.GetTempPath(), "relaxkonos-proxy-server-check-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    await InboundCredentialTransitionChecks.RunAsync(root);
    await InboundRetirementChecks.RunAsync(root);
    var protection = new EphemeralDataProtectionProvider();
    var instance = Guid.NewGuid();
    var store = new ProxyServerStore(new Paths(root), protection, instance);
    var helper = new Helper();
    var service = new ProxyServerService(store, helper, new TestMode(), new Engines());
    var queue = new ProxyServerOperationQueue(store);
    var realityId = Guid.NewGuid();
    var reality = new ProxyServerInbound(realityId, "Edge", ProxyServerProtocol.VlessReality, "127.0.0.1", 24443,
        "proxy.example.com", 24443, "proxy.example.com", HandshakeHost: "www.example.com", HandshakePort: 443);
    var reality2 = reality with { Id = Guid.NewGuid(), Name = "Edge 2", ListenPort = 24444, PublicPort = 24444 };
    var trojan = new ProxyServerInbound(Guid.NewGuid(), "Fallback", ProxyServerProtocol.Trojan, "127.0.0.1", 24445,
        "proxy.example.com", 24445, "proxy.example.com", CertificateId: Guid.NewGuid());

    Check(SingBoxConfiguration.Validate(new(0, [reality])).Valid, "Valid VLESS configuration");
    foreach (var host in new[] { "127.0.0.1", "169.254.169.254", "10.1.2.3", "::1", "fc00::1", "::ffff:127.0.0.1" })
        Check(!SingBoxConfiguration.PublicAddress(IPAddress.Parse(host)), "Reject internal handshake address " + host);
    Check(!SingBoxConfiguration.Validate(new(0, [reality, reality])).Valid, "Duplicate inbounds rejected");
    Check(SingBoxConfiguration.Validate(new(0, [reality], "http://subs.example.com")).Problems.Contains("proxy_server.subscription_base_invalid"),
        "A subscription host must be https");
    Check(SingBoxConfiguration.Validate(new(0, [trojan with { CertificateId = null }])).Problems.Contains("proxy_server.config_invalid"),
        "A certificate preset without a certificate is rejected");

    Check(await service.SaveAsync(new(0, [reality]), default) is null, "Save configuration");
    Check(await service.SaveAsync(new(0, [reality]), default) == "proxy_server.revision_conflict", "Optimistic revision conflict");

    // A principal is created with a null id; an id always addresses an existing record.
    Check(await service.SavePrincipalAsync(new(null, "Alice", "relaxkonos:alice"), default) is null, "Create principal");
    var alice = (await service.ReadAsync(default)).Principals.Single().Id;
    Check(await service.SavePrincipalAsync(new(alice, "Alice Chen", "relaxkonos:alice"), default) is null, "Update principal");
    Check((await service.ReadAsync(default)).Principals.Single().DisplayName == "Alice Chen", "Principal rename is stored");
    Check(await service.SavePrincipalAsync(new(null, "   ", null), default) == "proxy_server.principal_invalid", "Blank principal name rejected");
    Check(await service.SavePrincipalAsync(new(Guid.NewGuid(), "Ghost", null), default) == "proxy_server.principal_not_found",
        "Updating an unknown principal is refused");

    // A credential spans inbounds only while every one of them expects the same secret shape.
    Check(await service.SaveAsync(new(1, [reality, trojan]), default) is null, "Save a mixed-preset draft");
    Check(await service.SaveCredentialAsync(new(null, alice, "Mixed", [realityId, trojan.Id]), default) == "proxy_server.credential_invalid",
        "A credential never spans different secret shapes");
    Check(await service.SaveAsync(new(2, [reality, reality2]), default) is null, "Save a Reality-only draft");

    Check(await service.SaveCredentialAsync(new(null, Guid.NewGuid(), "Orphan", [realityId]), default) == "proxy_server.principal_not_found",
        "A credential requires an existing principal");
    Check(await service.SaveCredentialAsync(new(null, alice, "Empty", []), default) == "proxy_server.credential_invalid",
        "A credential needs at least one inbound");
    Check(await service.SaveCredentialAsync(new(null, alice, "Missing", [Guid.NewGuid()]), default) == "proxy_server.credential_invalid",
        "A credential cannot name an unknown inbound");
    Check(await service.SaveCredentialAsync(new(null, alice, "  ", [realityId]), default) == "proxy_server.credential_invalid",
        "Blank credential name rejected");
    Check(await service.SaveCredentialAsync(new(null, alice, "Phone", [realityId]), default) is null, "Create credential");
    var phone = (await service.ReadAsync(default)).Credentials.Single();
    Check(phone.PrincipalId == alice && phone.InboundIds.SequenceEqual([realityId]), "Credential metadata");
    Check((await service.ReadAsync(default)).Principals.Single().CredentialCount == 1, "Principal reports its credential count");

    Check(await service.SaveCredentialAsync(new(null, alice, "Tablet", [realityId, reality2.Id]), default) is null,
        "One credential spans two inbounds of the same shape");
    var tablet = (await service.ReadAsync(default)).Credentials.Single(c => c.Name == "Tablet");
    Check(tablet.InboundIds.Count == 2, "Shareable credential keeps both inbounds");
    Check(await service.SaveAsync(new(3, [reality]), default) == "proxy_server.inbound_has_credentials",
        "An inbound still named by a credential cannot be dropped");
    var tabletRemoval = new DeleteProxyServerRecord(true, tablet.RemovalRevision);
    Check(tabletRemoval.Valid() && tablet.SubscriptionsToRevoke == 0 &&
        await service.DeleteCredentialAsync(tablet.Id, tabletRemoval with { Confirmed = false }, default) == "proxy_server.request_invalid",
        "An unconfirmed removal must not touch a credential");
    Check(await service.RotateCredentialAsync(tablet.Id, null, default) is null &&
        await service.DeleteCredentialAsync(tablet.Id, tabletRemoval, default) == "proxy_server.credential_changed",
        "Rotation without a visible metadata change invalidates a credential review");
    var reviewedTablet = (await service.ReadAsync(default)).Credentials.Single(c => c.Id == tablet.Id);
    Check(await service.DeleteCredentialAsync(tablet.Id, new(true, reviewedTablet.RemovalRevision), default) is null,
        "Delete only the reviewed second credential");
    Check(await service.SaveAsync(new(3, [trojan with { Id = realityId }, reality2]), default) == "proxy_server.inbound_has_credentials",
        "Changing an inbound authentication type cannot retain incompatible credentials");
    var aliceReview = new DeleteProxyServerRecord(true, (await service.ReadAsync(default)).Principals.Single(p => p.Id == alice).RemovalRevision);
    Check(await service.DeletePrincipalAsync(alice, aliceReview, default) == "proxy_server.principal_has_credentials",
        "A principal with credentials cannot be deleted");
    Check(await service.DeletePrincipalAsync(Guid.NewGuid(), aliceReview, default) == "proxy_server.principal_not_found",
        "Deleting an unknown principal is refused");
    Check(await service.SavePrincipalAsync(new(null, "Spare", null), default) is null, "Create an unused principal");
    var spare = (await service.ReadAsync(default)).Principals.Single(p => p.DisplayName == "Spare");
    var removal = new DeleteProxyServerRecord(true, spare.RemovalRevision);
    Check(await service.DeletePrincipalAsync(spare.Id, removal with { Confirmed = false }, default) == "proxy_server.request_invalid" &&
        await service.DeletePrincipalAsync(spare.Id, tabletRemoval, default) == "proxy_server.principal_changed" &&
        await service.SavePrincipalAsync(new(spare.Id, "Spare", "linked"), default) is null &&
        await service.DeletePrincipalAsync(spare.Id, removal, default) == "proxy_server.principal_changed",
        "Account changes, a credential revision or missing consent must prevent principal deletion");
    var linked = (await service.ReadAsync(default)).Principals.Single(p => p.Id == spare.Id);
    var cleanState = await store.ReadAsync(default);
    await store.WriteAsync(cleanState with { Principals = [.. cleanState.Principals, cleanState.Principals.Single(p => p.Id == spare.Id)] }, default);
    var linkedReview = new DeleteProxyServerRecord(true, linked.RemovalRevision);
    Check((await service.ReadAsync(default)).Principals.Where(p => p.Id == spare.Id).All(p => p.RemovalRevision == "") &&
        await service.DeletePrincipalAsync(spare.Id, linkedReview, default) == "proxy_server.principal_changed",
        "Ambiguous principal IDs cannot be confirmed");
    await store.WriteAsync(cleanState, default);
    Check(await service.DeletePrincipalAsync(spare.Id, linkedReview, default) is null &&
        (await service.ReadAsync(default)).Principals.Single(p => p.Id == alice).RemovalRevision == aliceReview.ExpectedRevision,
        "Remove only the reviewed principal without changing a sibling");
    Check(await service.SaveAsync(new(3, [reality]), default) is null, "Drop the unused inbound");

    await ThrowsAsync(() => service.ExportAsync(new(phone.Id, "uri"), default), "proxy_server.configuration_not_applied");
    await ThrowsAsync(() => service.ExportFormatsAsync(phone.Id, default), "proxy_server.configuration_not_applied");
    Check(await service.ApplyAsync(default) is null, "Publish stopped service");
    Check(!(await service.ReadAsync(default)).Status.Applied, "Stopped service is not applied");
    await ThrowsAsync(() => service.ExportAsync(new(phone.Id, "uri"), default), "proxy_server.configuration_not_applied");
    Check(await service.ActionAsync(ProxyServerAction.Start, default) is null, "Start service");
    var export = await service.ExportAsync(new(phone.Id, "uri"), default);
    Check(export.Content.StartsWith("vless://") && export.Content.Contains("security=reality"), "VLESS export");
    var formats = await service.ExportFormatsAsync(phone.Id, default);
    Check(formats.Count == ProxyServerExportFormats.All.Count && formats.All(f => f.Supported), "A single-inbound credential supports every format");
    var publishedMaterial = (await store.ReadAsync(default)).Published!;
    var namedMaterial = publishedMaterial with { Configuration = publishedMaterial.Configuration with
        { Inbounds = [reality with { Name = "proxy" }] } };
    var namedClient = ProxyServerClientExport.Create(namedMaterial, namedMaterial.Credentials.Single(), "Phone", "sing-box");
    using (var parsedClient = JsonDocument.Parse(namedClient.Content))
    {
        var tags = parsedClient.RootElement.GetProperty("outbounds").EnumerateArray()
            .Select(o => o.GetProperty("tag").GetString()).ToArray();
        Check(tags.Distinct(StringComparer.OrdinalIgnoreCase).Count() == tags.Length, "Export reserves built-in outbound tags");
    }
    namedMaterial = namedMaterial with { Configuration = namedMaterial.Configuration with
        { Inbounds = [reality with { Name = "line\nbreak: injected" }] } };
    var namedYaml = ProxyServerClientExport.Create(namedMaterial, namedMaterial.Credentials.Single(), "Phone", "mihomo");
    Check(!namedYaml.Content.Contains("line\nbreak"), "YAML scalars escape line breaks");
    Check(await service.SaveCredentialAsync(new(phone.Id, alice, "Phone", [realityId], Enabled: false), default) is null,
        "Disable credential before publication");
    Check(!(await service.ReadAsync(default)).Credentials.Single().Applied, "Disabled draft credential is not reported applied");
    Check(await service.SaveCredentialAsync(new(phone.Id, alice, "Phone", [realityId]), default) is null,
        "Restore credential for export checks");

    var validation = await service.ValidateAsync(default);
    Check(validation.Valid, "Draft validates once the runtime exists");
    var state = await store.ReadAsync(default);
    var interruptedCandidate = state.Published! with { Configuration = state.Published!.Configuration with { Revision = 99 } };
    // Revision and public export addresses are absent from native JSON; change an effective field.
    interruptedCandidate = interruptedCandidate with { Configuration = interruptedCandidate.Configuration with
        { Inbounds = [reality with { ListenPort = 24446 }] } };
    var interruptedId = Guid.NewGuid();
    var previousHash = Helper.Hash(state.Published!);
    var candidateHash = Helper.Hash(interruptedCandidate);
    var pendingState = state with { PendingPublication = interruptedCandidate,
        PendingPublicationOperationId = interruptedId, PendingPreviousHash = previousHash };
    await store.WriteAsync(pendingState, default);
    await ThrowsAsync(() => service.ReadAsync(default), "proxy_server.recovery_required");
    Check((await store.ReadAsync(default)).PendingPublicationOperationId == interruptedId,
        "An old configuration without the original receipt cannot close the pending publication");
    await helper.ExecuteAsync(new(PrivilegedOperationKind.ProxyServerApply, ProxyServer: new(Material: interruptedCandidate), OperationId: interruptedId));
    Check((await service.ReadAsync(default)).PublishedRevision == 99 && (await store.ReadAsync(default)).PendingPublication is null,
        "A Server restart reconciles a Helper commit before the domain commit");
    await store.WriteAsync(pendingState with { PendingRollback = true }, default);
    Check((await service.ReadAsync(default)).PreviousRevision is null && !(await store.ReadAsync(default)).PendingRollback,
        "Interrupted rollback finalization preserves the single-step rollback boundary");
    await helper.ExecuteAsync(new(PrivilegedOperationKind.ProxyServerApply, ProxyServer: new(Material: state.Published), OperationId: Guid.NewGuid()));
    helper.Receipt = new(interruptedId, candidateHash, previousHash, ProxyServerPublicationOutcome.Compensated);
    await store.WriteAsync(pendingState, default);
    Check((await service.ReadAsync(default)).PublishedRevision == state.Published!.Configuration.Revision
        && (await store.ReadAsync(default)).PendingPublication is null, "Compensated publication clears the Server transaction marker");
    await store.WriteAsync(state, default);
    Check(validation.Preview is not null && !validation.Preview.Contains(state.Credentials.Single().Value), "Preview excludes secrets");
    var safe = JsonSerializer.Serialize(await service.ReadAsync(default));
    Check(!safe.Contains(state.Credentials.Single().Value) && !safe.Contains(state.Keys.Single().PrivateKey), "Public reads exclude secrets");
    var encrypted = await File.ReadAllTextAsync(Path.Combine(OperatingSystem.IsWindows() ? Path.Combine(root, "inbound") : root, "proxy-server.protected"));
    Check(!encrypted.Contains(state.Credentials.Single().Value) && !encrypted.Contains("Phone"), "Persisted state protected");

    // Subscriptions: only the issuing response ever carries the token.
    await ThrowsAsync(() => service.IssueSubscriptionAsync(new(phone.Id, ["uri"]), "actor", Guid.NewGuid().ToString("N"), static () => Task.FromResult(true), default), "proxy_server.subscription_base_invalid");
    var draft = (await service.ReadAsync(default)).Configuration;
    Check(await service.SaveAsync(new(draft.Revision, [reality], "https://subs.example.com/"), default) is null, "Record the share host");
    await ThrowsAsync(() => service.IssueSubscriptionAsync(new(Guid.NewGuid(), ["uri"]), "actor", Guid.NewGuid().ToString("N"), static () => Task.FromResult(true), default), "proxy_server.credential_not_found");
    await ThrowsAsync(() => service.IssueSubscriptionAsync(new(phone.Id, ["openvpn"]), "actor", Guid.NewGuid().ToString("N"), static () => Task.FromResult(true), default), "proxy_server.export_unsupported");
    await ThrowsAsync(() => service.IssueSubscriptionAsync(new(phone.Id, ["uri"], DateTimeOffset.UtcNow.AddMinutes(-1)), "actor", Guid.NewGuid().ToString("N"), static () => Task.FromResult(true), default),
        "proxy_server.subscription_expiry_invalid");
    var originalState = await store.ReadAsync(default);
    await QueueBoundaryChecks.VerifySecretResponsesAsync(root, originalState, helper, phone.Id);
    try
    {
        await service.IssueSubscriptionAsync(new(phone.Id, ["uri"]), "actor", "subscription-key", static () => Task.FromResult(false), default);
        throw new Exception("Revoked subscription was issued.");
    }
    catch (ProxyOperationValidationException denied) when (denied.ProblemCode == ProxyProblemCodes.PermissionDenied) { }
    var afterDenial = await store.ReadAsync(default);
    Check(afterDenial.Subscriptions.Length == originalState.Subscriptions.Length && afterDenial.Receipts.Count == originalState.Receipts.Count,
        "Revoked issuance committed a token or receipt.");
    Console.WriteLine("PASS protected inbound subscription head refused without a token or receipt.");
    var issued = await service.IssueSubscriptionAsync(new(phone.Id, ["uri"]), "actor", "subscription-key", static () => Task.FromResult(true), default);
    var issuedReplay = await service.IssueSubscriptionAsync(new(phone.Id, ["uri"]), "actor", "subscription-key", static () => Task.FromResult(true), default);
    Check(issuedReplay.Subscription.Id == issued.Subscription.Id && issuedReplay.Token == "" && issuedReplay.Urls.Count == 0,
        "Subscription retry returns the original resource without reissuing or exposing its token");
    await ThrowsAsync(() => service.IssueSubscriptionAsync(new(phone.Id, ["sing-box"]), "actor", "subscription-key", static () => Task.FromResult(true), default),
        "proxy_server.idempotency_conflict");
    Check(issued.Token.Length is >= 40 and <= 64, "Subscription token length");
    Check(issued.Urls.Single() == "https://subs.example.com" + ProxyServerRoutes.PublicSubscriptionRoot + "/" + issued.Token + "/uri",
        "Subscription url points at the anonymous route");
    var listed = await service.SubscriptionsAsync(default);
    Check(listed.Single().Id == issued.Subscription.Id && !listed.Single().Revoked, "Subscription is listed");
    var tokenHash = (await store.ReadAsync(default)).Subscriptions.Single().TokenHash;
    var afterIssue = JsonSerializer.Serialize(await service.ReadAsync(default));
    Check(!afterIssue.Contains(issued.Token) && !afterIssue.Contains(tokenHash), "Snapshots never carry the token or its hash");
    Check((await service.SubscriptionContentAsync(issued.Token, "uri", default)).Content == export.Content,
        "Anonymous download matches the management export");
    await ThrowsAsync(() => service.SubscriptionContentAsync(issued.Token, "sing-box", default), "proxy_server.subscription_invalid");
    await ThrowsAsync(() => service.SubscriptionContentAsync("short", "uri", default), "proxy_server.subscription_invalid");
    await ThrowsAsync(() => service.SubscriptionContentAsync(new string('a', 43), "uri", default), "proxy_server.subscription_invalid");
    var authorized = await store.ReadAsync(default);
    var clock = new ExpiryClock();
    var timed = new ProxyServerService(store, helper, new TestMode(), new Engines(), clock: clock);
    var start = clock.Now;
    var deadline = start.AddMinutes(1);
    var timedState = authorized with
    {
        Credentials = [authorized.Credentials.Single() with { ExpiresAt = deadline }],
        PreviousPublished = authorized.Published
    };
    var receiptBefore = helper.Receipt;
    try
    {
        await store.WriteAsync(timedState, default);
        Check((await timed.ReadAsync(default)).Credentials.Single().Applied, "Grant is active before its deadline");
        clock.Now = deadline;
        Check(!(await timed.ReadAsync(default)).Credentials.Single().Applied, "Grant is inactive at its exact deadline");
        clock.Now = start;
        var duplicate = timedState.Credentials.Single();
        await store.WriteAsync(timedState with { Credentials = [duplicate, duplicate] }, default);
        Check((await timed.ReadAsync(default)).Credentials.All(c => !c.Applied), "Ambiguous grant is never shown as applied");
        await store.WriteAsync(authorized with
        {
            Subscriptions = [authorized.Subscriptions.Single() with { ExpiresAt = deadline }]
        }, default);
        helper.OnStatus = () => clock.Now = deadline;
        await ThrowsAsync(() => timed.SubscriptionContentAsync(issued.Token, "uri", default), "proxy_server.subscription_invalid");
        await store.WriteAsync(timedState, default);
        clock.Now = start;
        await ThrowsAsync(() => timed.SubscriptionContentAsync(issued.Token, "uri", default), "proxy_server.credential_unavailable");
        clock.Now = start;
        await ThrowsAsync(() => timed.ExportAsync(new(phone.Id, "uri"), default), "proxy_server.credential_unavailable");
        clock.Now = start;
        Check(await timed.RollbackAsync(default) == "proxy_server.credential_unavailable", "Rollback crossed the grant deadline");
        clock.Now = start;
        Check(await timed.ApplyAsync(default) == "proxy_server.credential_unavailable", "Apply crossed the grant deadline");
        var starts = helper.StartCalls;
        foreach (var action in new[] { ProxyServerAction.Start, ProxyServerAction.Restart })
        {
            clock.Now = start;
            Check(await timed.ActionAsync(action, default) == "proxy_server.credential_unavailable",
                "Runtime activation crossed the credential deadline");
        }
        helper.OnStatus = null;
        clock.Now = start;
        await store.WriteAsync(authorized with { Published = null }, default);
        Check(await timed.ActionAsync(ProxyServerAction.Start, default) == "proxy_server.configuration_not_applied",
            "Missing protected publication must block activation");
        await store.WriteAsync(authorized with { Published = authorized.Published! with
            { Configuration = authorized.Published.Configuration with { Inbounds = [reality with { ListenPort = 39872 }] } } }, default);
        Check(await timed.ActionAsync(ProxyServerAction.Restart, default) == "proxy_server.configuration_not_applied" &&
            helper.StartCalls == starts, "Unknown native configuration reached the start command");
        await store.WriteAsync(timedState, default);
        Console.WriteLine("PASS activation rejects expired, missing and mismatched protected publications");
        // Move time on the first authorization read after persistence.
        helper.OnStatus = () => clock.ReadsBeforeDeadline = 1;
        clock.Now = start;
        Check(await timed.ApplyAsync(default) == "proxy_server.credential_unavailable", "Intent write crossed the grant deadline");
        Check(clock.ReadsBeforeDeadline == 0 && helper.Receipt == receiptBefore &&
            (await store.ReadAsync(default)) is { PendingPublication: null, PendingPublicationOperationId: null },
            "Expired material reached the Helper or stranded an unsent publication");
        Console.WriteLine("PASS credential and subscription expiry during status, export, rollback and durable admission");
    }
    finally
    {
        helper.OnStatus = null;
        await store.WriteAsync(authorized, default);
    }
    var ledger = Path.Combine(OperatingSystem.IsWindows() ? Path.Combine(root, "inbound") : root, "proxy-server.protected");
    var head = Path.Combine(Path.GetDirectoryName(ledger)!, "proxy-server.head");
    var original = await File.ReadAllBytesAsync(ledger);
    var priorIndex = await File.ReadAllBytesAsync(ledger + ".expiry");
    var priorHead = await File.ReadAllBytesAsync(head);
    Check(await service.RevokeSubscriptionAsync(issued.Subscription.Id, default) is null, "Revoke subscription");
    var committed = await File.ReadAllBytesAsync(ledger);
    var savedHead = await File.ReadAllBytesAsync(head);
    var otherStore = new ProxyServerStore(new Paths(root), new EphemeralDataProtectionProvider(), instance);
    try
    {
        await otherStore.ReadAsync(default);
        throw new Exception("A different installation accepted the protected authorization head.");
    }
    catch (CryptographicException error) when (ProxyServerStore.RequiresRecovery(error)) { }
    Check((await File.ReadAllBytesAsync(ledger)).SequenceEqual(committed)
        && (await File.ReadAllBytesAsync(head)).SequenceEqual(savedHead)
        && !ProxyServerStore.RequiresRecovery(new CryptographicException()),
        "Unrelated key failures must not be attributed to this ledger");
    Console.WriteLine("PASS foreign key ring refused without replacing the authorization head or ledger");
    await File.WriteAllBytesAsync(ledger, original);
    await File.WriteAllBytesAsync(ledger + ".expiry", priorIndex);
    await File.WriteAllBytesAsync(head, priorHead);
    // The entire old backup is authentic and its key ring is available.
    // A different installation must reject even the matching expiry sidecar.
    foreach (var targetId in new[] { Guid.NewGuid(), Guid.Empty })
    {
        var destination = new ProxyServerStore(new Paths(root), protection, targetId);
        async Task RejectAsync(Func<Task> operation)
        {
            try { await operation(); throw new Exception("Accepted another installation's authorization."); }
            catch (Exception error) when (ProxyServerStore.RequiresRecovery(error)) { }
        }
        await RejectAsync(() => destination.ReadAsync(default));
        await RejectAsync(() => destination.ReadExpiryScheduleAsync(default));
        await RejectAsync(() => destination.WriteAsync(ProxyServerState.Empty, default));
        Check(!File.Exists(ledger + ".staged") && (await File.ReadAllBytesAsync(head)).SequenceEqual(priorHead)
            && (await File.ReadAllBytesAsync(ledger)).SequenceEqual(original)
            && (await File.ReadAllBytesAsync(ledger + ".expiry")).SequenceEqual(priorIndex),
            "Rejected backup was modified");
    }
    Check(!(await store.ReadAsync(default)).Subscriptions.Single(t => t.Id == issued.Subscription.Id).Revoked,
        "Wrong test snapshot: original host must recognize the pre-revocation state");
    await File.WriteAllBytesAsync(head, savedHead);
    Console.WriteLine("PASS foreign or missing installation identity refused a complete prior snapshot with its original keys");
    async Task RefuseRollbackAsync(Func<Task> action)
    {
        try { await action(); throw new Exception("Replayed proxy authorization was accepted."); }
        catch (InvalidDataException error) when (ProxyServerStore.RequiresRecovery(error) &&
            error.Message.StartsWith("proxy_server.authorization_head_", StringComparison.Ordinal)) { }
    }
    await RefuseRollbackAsync(() => service.SubscriptionContentAsync(issued.Token, "uri", default));
    await RefuseRollbackAsync(() => store.ReadAsync(default));
    File.Delete(head);
    await RefuseRollbackAsync(() => store.ReadAsync(default));
    await File.WriteAllBytesAsync(head, savedHead);
    await File.WriteAllBytesAsync(ledger + ".staged", original);
    await RefuseRollbackAsync(() => store.ReadAsync(default));
    await File.WriteAllBytesAsync(ledger + ".staged", committed);
    Check((await store.ReadAsync(default)).Subscriptions.Single(t => t.Id == issued.Subscription.Id).Revoked
        && !File.Exists(ledger + ".staged"), "Only the committed generation can finish an interrupted revocation");
    await ThrowsAsync(() => service.SubscriptionContentAsync(issued.Token, "uri", default), "proxy_server.subscription_invalid");
    Check(await service.RevokeSubscriptionAsync(Guid.NewGuid(), default) == "proxy_server.subscription_not_found",
        "Revoking an unknown subscription is refused");

    Check(await service.SaveCredentialAsync(new(null, alice, "Laptop", [realityId]), default) is null, "Create a second credential");
    var laptop = (await service.ReadAsync(default)).Credentials.Single(c => c.Name == "Laptop");
    var laptopSubscription = await service.IssueSubscriptionAsync(new(laptop.Id, ["uri", "sing-box"]), "actor", Guid.NewGuid().ToString("N"), static () => Task.FromResult(true), default);
    Check(laptopSubscription.Urls.Count == 2, "Every requested format gets a url");
    var liveRow = (await store.ReadAsync(default)).Subscriptions.Single(s => s.Id == laptopSubscription.Subscription.Id);
    var liveRevision = ProxyServerService.SubscriptionRevision(liveRow);
    Check(await service.DeleteSubscriptionAsync(liveRow.Id, new(true, liveRevision), default) == "proxy_server.subscription_changed",
        "Removal cannot replace revocation");
    Check(await service.DeleteCredentialAsync(laptop.Id, new(true, laptop.RemovalRevision), default) == "proxy_server.credential_changed" &&
        !(await service.SubscriptionsAsync(default)).Single(s => s.Id == laptopSubscription.Subscription.Id).Revoked,
        "A subscription issued since confirmation cannot be implicitly revoked");
    var reviewedLaptop = (await service.ReadAsync(default)).Credentials.Single(c => c.Id == laptop.Id);
    Check(reviewedLaptop.SubscriptionsToRevoke == 1 &&
        await service.DeleteCredentialAsync(laptop.Id, new(true, reviewedLaptop.RemovalRevision), default) is null,
        "Confirm deletion including exactly one subscription");
    Check((await service.SubscriptionsAsync(default)).Single(s => s.Id == laptopSubscription.Subscription.Id).Revoked,
        "Deleting a credential revokes the subscriptions it handed out");
    await ThrowsAsync(() => service.SubscriptionContentAsync(laptopSubscription.Token, "uri", default), "proxy_server.subscription_invalid");

    var revokedState = await store.ReadAsync(default);
    var revokedRow = revokedState.Subscriptions.Single(s => s.Id == issued.Subscription.Id);
    var retired = revokedState.Subscriptions.Single(s => s.Id == liveRow.Id);
    var deleteSubscription = new DeleteProxyServerRecord(true,
        (await service.ReadAsync(default)).Subscriptions.Single(s => s.Id == revokedRow.Id).RemovalRevision);
    Check(deleteSubscription.Valid() && listed.Single().RemovalRevision == "" &&
        (await service.SubscriptionsAsync(default)).Single(s => s.Id == revokedRow.Id).RemovalRevision == deleteSubscription.ExpectedRevision,
        "Only the current reviewed revoked subscription can be removed");
    Check(await service.DeleteSubscriptionAsync(retired.Id, new(true, liveRevision), default) == "proxy_server.subscription_changed" &&
        await service.DeleteSubscriptionAsync(retired.Id, deleteSubscription, default) == "proxy_server.subscription_changed" &&
        await service.DeleteSubscriptionAsync(revokedRow.Id, deleteSubscription with { Confirmed = false }, default) == "proxy_server.request_invalid",
        "Stale, crossed and unconfirmed subscription removals must fail");
    foreach (var ambiguousState in new[] {
        revokedState with { PendingRollback = true },
        revokedState with { Subscriptions = [revokedRow, revokedRow] },
        revokedState with { Subscriptions = [revokedRow, retired with { TokenHash = revokedRow.TokenHash }] }
    })
        Check(InboundRecordTransition.EligibleSubscription(ambiguousState, revokedRow.Id) == null, "Unsafe subscription selection");
    Check(await service.DeleteSubscriptionAsync(revokedRow.Id, deleteSubscription, default) == null &&
        await service.DeleteSubscriptionAsync(revokedRow.Id, deleteSubscription, default) == "proxy_server.subscription_not_found",
        "Remove the exact revoked subscription once");
    var afterDelete = await store.ReadAsync(default);
    Check(afterDelete.Subscriptions.Single().Id == retired.Id && afterDelete.Credentials.Any(c => c.Id == phone.Id) &&
        afterDelete.Receipts.Count == revokedState.Receipts.Count, "Subscription deletion exceeded its scope");
    await ThrowsAsync(() => service.IssueSubscriptionAsync(new(phone.Id, ["uri"]), "actor", "subscription-key", static () => Task.FromResult(true), default),
        "proxy_server.subscription_not_found");
    await ThrowsAsync(() => service.SubscriptionContentAsync(issued.Token, "uri", default), "proxy_server.subscription_invalid");
    Console.WriteLine("PASS revoked subscription exact deletion, duplicate and active refusal, issue replay denied and sibling retained");

    Check(await service.RotateCredentialAsync(phone.Id, null, default) is null, "Rotate credential");
    await ThrowsAsync(() => service.ExportAsync(new(phone.Id, "uri"), default), "proxy_server.configuration_not_applied");
    Check(await service.ApplyAsync(default) is null, "Publish rotated credential");
    Check((await service.ExportAsync(new(phone.Id, "uri"), default)).Content != export.Content, "Rotation changes exported credential");

    if (args.Length == 1)
    {
        var binary = Path.GetFullPath(args[0]);
        var keys = (await RunAsync(binary, ["generate", "reality-keypair"])).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var key = new ProxyServerRealityKey(realityId, keys.Single(l => l.StartsWith("PrivateKey: "))[12..], keys.Single(l => l.StartsWith("PublicKey: "))[11..], "1234567890abcdef");
        var native = new ProxyServerMaterial(new(0, [reality]), [new(Guid.NewGuid(), [realityId], Guid.NewGuid().ToString())], [key]);
        var nativePath = Path.Combine(root, "native.json");
        await File.WriteAllTextAsync(nativePath, SingBoxConfiguration.Render(native));
        await RunAsync(binary, ["check", "-c", nativePath]);
        var client = await service.ExportAsync(new(phone.Id, "sing-box"), default);
        await File.WriteAllTextAsync(nativePath, client.Content);
        await RunAsync(binary, ["check", "-c", nativePath]);
        using var rsa = RSA.Create(2048);
        var certificateRequest = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=proxy.example.com", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();
        san.AddDnsName("proxy.example.com");
        certificateRequest.CertificateExtensions.Add(san.Build());
        using var certificate = certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        foreach (var protocol in Enum.GetValues<ProxyServerProtocol>().Where(ProxyServerPresets.RequiresCertificate))
        {
            var tlsInbound = trojan with { Protocol = protocol };
            var secret = new ProxyServerSecret(Guid.NewGuid(), [tlsInbound.Id], ProxyServerPresets.IsVless(protocol)
                ? Guid.NewGuid().ToString("D") : Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
            var tlsMaterial = new ProxyServerMaterial(new(0, [tlsInbound]), [secret], [],
                [new(tlsInbound.Id, certificate.ExportCertificatePem(), rsa.ExportPkcs8PrivateKeyPem(), "test")]);
            await File.WriteAllTextAsync(nativePath, SingBoxConfiguration.Render(tlsMaterial));
            await RunAsync(binary, ["check", "-c", nativePath]);
            if (protocol == ProxyServerProtocol.Trojan)
                await VerifyNativeListenerAsync(binary, nativePath, tlsMaterial, certificate.Thumbprint);
            await File.WriteAllTextAsync(nativePath, ProxyServerClientExport.Create(tlsMaterial, secret, "TLS device", "sing-box").Content);
            await RunAsync(binary, ["check", "-c", nativePath]);
            Console.WriteLine("Native server and client configuration passed: " + protocol);
        }
        Console.WriteLine("Native sing-box server and client configuration checks passed.");
    }

    var edited = (await service.ReadAsync(default)).Configuration;
    Check(await service.SaveAsync(new(edited.Revision, [reality with { PublicHost = "draft.example.com" }], edited.SubscriptionBaseUrl), default) is null,
        "Save an unrelated draft edit");
    Check(await service.SaveCredentialAsync(new(phone.Id, alice, "Phone", [realityId], ExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-1)), default) is null,
        "Expire credential");
    // Independent store instances model Core and the standalone worker sharing the same ledger.
    var workerStore = new ProxyServerStore(new Paths(root), protection, instance);
    using var expiryTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var beforeExpiry = helper.ApplyCalls;
    Task corePass, workerPass;
    await store.Gate.WaitAsync(expiryTimeout.Token);
    try
    {
        corePass = new ProxyServerPublicationService(store, helper, new TestMode()).ReconcileExpiryAsync(expiryTimeout.Token);
        workerPass = new ProxyServerPublicationService(workerStore, helper, new TestMode()) { Standalone = true }.ReconcileExpiryAsync(expiryTimeout.Token);
        Check(!corePass.IsCompleted && !workerPass.IsCompleted, "Both expiry passes wait for the active publisher");
    }
    finally { store.Gate.Release(); }
    await Task.WhenAll(corePass, workerPass);
    Check(helper.ApplyCalls == beforeExpiry + 1, "Concurrent expiry must remove the grant exactly once");
    Console.WriteLine("PASS concurrent Core and worker stores re-read the ledger and publish exactly once");
    Check(await service.RollbackAsync(default) == "proxy_server.credential_unavailable", "Rollback cannot resurrect an expired credential");
    var afterExpiry = await store.ReadAsync(default);
    Check(afterExpiry.Published!.Credentials.Count == 0, "Expired credential removed from the published grant set");
    Check(afterExpiry.Published.Configuration.Inbounds.Single().PublicHost == "proxy.example.com", "Expiry does not publish unrelated draft edits");
    await ThrowsAsync(() => service.ExportAsync(new(phone.Id, "uri"), default), "proxy_server.credential_unavailable");

    // Recreate another overdue grant in a separate ledger. A failed handoff must
    // never issue Helper work, and an accepted one must keep the original operation.
    var firstClaim = afterExpiry.LastExpiryClaim ?? throw new InvalidDataException();
    Check(firstClaim.Outcome == ProxyServerPublicationOutcome.Committed &&
          firstClaim.OperationId == helper.Receipt!.OperationId && firstClaim.TaskId != Guid.Empty,
        "First expiry claim must identify the Helper operation");
    var trial = new ProxyServerStore(new Paths(Path.Combine(root, "handoff")), protection, instance);
    var detached = new Helper();
    var previous = afterExpiry.PreviousPublished!;
    await detached.ExecuteAsync(new(PrivilegedOperationKind.ProxyServerApply,
        ProxyServer: new(Material: previous), OperationId: Guid.NewGuid()));
    var overdue = afterExpiry with { Published = previous };
    await trial.WriteAsync(overdue, default);
    var pass = new ProxyServerPublicationService(trial, detached, new TestMode())
        { Standalone = firstClaim.ExecutorId == ProxyExpiryClaim.Core };
    var peer = new ProxyServerPublicationService(trial, detached, new TestMode()) { Standalone = !pass.Standalone };
    var updated = overdue with { Credentials = overdue.Credentials.Select(c => c with { Name = "edited" }).ToArray() };
    detached.OnStatus = () => trial.WriteAsync(updated, default).GetAwaiter().GetResult();
    await ThrowsAsync(() => pass.ReconcileExpiryAsync(default), "proxy_server.recovery_required");
    detached.OnStatus = null;
    Check(detached.ApplyCalls == 1 && await trial.MatchesAsync(updated, default), "Concurrent edit must block admission");
    detached.LoseApplyResponse = true;
    await ThrowsAsync(() => pass.ReconcileExpiryAsync(default), "proxy_server.helper_unavailable");
    var inFlight = await trial.ReadAsync(default);
    var accepted = inFlight.LastExpiryClaim ?? throw new InvalidDataException();
    Check(accepted.Outcome == ProxyServerPublicationOutcome.InFlight &&
          accepted.TaskId == firstClaim.TaskId && accepted.ExecutorId != firstClaim.ExecutorId &&
          accepted.PreviousExecutorId == firstClaim.ExecutorId && accepted.PreviousOperationId == firstClaim.OperationId &&
          accepted.OperationId == inFlight.PendingPublicationOperationId && accepted.OperationId == detached.Receipt!.OperationId,
        "New executor must persist the exact next operation and predecessor in the same encrypted publication");
    var settled = detached.Receipt;
    detached.Receipt = null;
    await ThrowsAsync(() => peer.ReconcileExpiryAsync(default), "proxy_server.recovery_required");
    Check(await trial.MatchesAsync(inFlight, default) && detached.ApplyCalls == 2, "Unsettled publication must block both executors");
    detached.Receipt = settled;
    await peer.ReconcileExpiryAsync(default);
    var resolved = await trial.ReadAsync(default);
    Check(resolved.PendingPublication == null && resolved.LastExpiryClaim == (accepted with { Outcome = ProxyServerPublicationOutcome.Committed }) &&
          resolved.Published!.Credentials.Count == 0 && detached.ApplyCalls == 2,
        "Receipt recovery by the peer must neither claim nor publish again");
    Console.WriteLine("PASS expiry handoff, stale state rejection, pending guard and lost Helper response recovered by peer without replay");

    var rollbackBase = (await service.ReadAsync(default)).PublishedRevision;
    var pending = (await service.ReadAsync(default)).Configuration;
    Check(await service.SaveAsync(new(pending.Revision, [reality with { PublicHost = "edge.example.com" }], pending.SubscriptionBaseUrl), default) is null,
        "Save the next publication");
    Check(await service.ApplyAsync(default) is null, "Publish the next revision");
    Check((await service.ReadAsync(default)).PublishedRevision != rollbackBase, "Publication advanced");
    Check(await service.RollbackAsync(default) is null, "Rollback publication");
    Check((await service.ReadAsync(default)).PublishedRevision == rollbackBase, "Rollback restores the previous publication");
    Check(await service.RollbackAsync(default) == "proxy_server.rollback_unavailable", "Rollback only goes back one step");

    var operations = new ProxyOperationStore(new Paths(root), NullLogger<ProxyOperationStore>.Instance, new TestProxyWorkLeases());
    var count = 0;
    using (var cancel = new CancellationTokenSource())
    {
        var admissionChecks = 0;
        var beforeCancel = await store.ReadAsync(default);
        try
        {
            await queue.EnqueueAsync("actor", "same-key", "check", new { Value = 0 }, operations,
                _ => throw new Exception("A cancelled request executed."), () =>
                {
                    if (++admissionChecks == 2) cancel.Cancel();
                    return Task.FromResult(true);
                }, cancel.Token);
            throw new Exception("Cancellation at operation commit was ignored.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Check(admissionChecks == 2 && await store.MatchesAsync(beforeCancel, default),
            "Cancellation left an inbound reservation.");
        Console.WriteLine("PASS cancelled operation commit released its unpublished key without changing protected business state.");
    }
    var first = await queue.EnqueueAsync("actor", "same-key", "check", new { Value = 1 }, operations, _ => { Interlocked.Increment(ref count); return Task.FromResult<string?>(null); }, static () => Task.FromResult(true), default);
    var replay = await queue.EnqueueAsync("actor", "same-key", "check", new { Value = 1 }, operations, _ => throw new Exception("Must not run twice"), static () => Task.FromResult(true), default);
    Check(first.OperationId == replay.OperationId && count == 1, "Idempotent replay");
    await ThrowsAsync(() => queue.EnqueueAsync("actor", "same-key", "check", new { Value = 2 }, operations, _ => Task.FromResult<string?>(null), static () => Task.FromResult(true), default), "proxy_server.idempotency_conflict");
    await ThrowsAsync(() => queue.EnqueueAsync("actor", " ", "check", new { Value = 1 }, operations, _ => Task.FromResult<string?>(null), static () => Task.FromResult(true), default), "proxy_server.idempotency_key_required");

    var beforeUninstall = await store.ReadAsync(default);
    Check(beforeUninstall.Published != null && beforeUninstall.Configuration.Revision > 0 && beforeUninstall.Credentials.Length == 1 &&
        beforeUninstall.LastExpiryClaim != null && beforeUninstall.Receipts.Count > 0, "Expected published business state");
    helper.UncertainUninstall = true;
    Check(await service.UninstallAsync(false, default) == "proxy_server.uninstall_failed" &&
        await store.MatchesAsync(beforeUninstall, default), "Unverified runtime removal cannot release the publication");
    helper.UncertainUninstall = false;
    foreach (var keepData in new[] { true, false })
    {
        if (!keepData)
        {
            Check(await service.InstallAsync(default) is null, "Install runtime");
            Check(await service.ApplyAsync(default) is null, "Publish again before removing runtime files");
        }
        var beforeRemoval = await store.ReadAsync(default);
        var calls = helper.UninstallCalls;
        Task<ProxyOperationDto> RemoveRuntime() => queue.EnqueueAsync("actor", "runtime-remove-" + keepData,
            "runtime.uninstall", new { keepData }, operations, ct => service.UninstallAsync(keepData, ct), static () => Task.FromResult(true), default);
        var request = await RemoveRuntime();
        using var uninstallTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while ((await operations.GetAsync(request.OperationId, uninstallTimeout.Token))?.State is
               ProxyOperationState.Running or ProxyOperationState.Queued)
            await Task.Delay(20, uninstallTimeout.Token);
        var again = await RemoveRuntime();
        var remaining = await store.ReadAsync(default);
        Check(again.OperationId == request.OperationId && again.State == ProxyOperationState.Succeeded &&
            helper.UninstallCalls == calls + 1 && helper.LastKeepData == keepData, "Runtime removal must not replay");
        var receipts = remaining.Receipts.Where(pair => pair.Value.OperationId == request.OperationId).ToArray();
        Check(receipts.Length == 1, "Missing runtime removal receipt");
        beforeRemoval.Receipts.Add(receipts[0].Key, receipts[0].Value);
        Check(await store.MatchesAsync(beforeRemoval with { Published = null, PreviousPublished = null }, default),
            "Removing runtime files must retain the business ledger and replay history");
        Check(await store.ReviewEmptyAsync(default) == null, "Runtime removal cannot authorize retirement");
    }
    Console.WriteLine("PASS runtime file retention and deletion both preserve inbound records, revision, expiry history and original operation replay.");
    await ExpiryBoundaryChecks.RunAsync(root);
    await QueueBoundaryChecks.RunAsync();
    await QueueRecoveryChecks.RunAsync();
    Console.WriteLine("Proxy server configuration, principals, credentials, subscriptions, encryption, publication, rollback, expiry, export and idempotency checks passed.");
}
finally { Directory.Delete(root, true); }

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static async Task ThrowsAsync(Func<Task> action, string code)
{
    try { await action(); }
    catch (ProxyServerException ex) when (ex.Message == code) { return; }
    throw new Exception("Expected " + code);
}
static async Task<string> RunAsync(string binary, string[] arguments)
{
    using var process = new Process { StartInfo = new(binary) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true } };
    foreach (var arg in arguments) process.StartInfo.ArgumentList.Add(arg);
    process.Start(); var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
    var text = await output; var problem = await error;
    if (process.ExitCode != 0) throw new Exception("Native validation failed: " + problem);
    return text;
}

static async Task VerifyNativeListenerAsync(string binary, string configPath, ProxyServerMaterial material, string thumbprint)
{
    using var reservation = new TcpListener(IPAddress.Loopback, 0);
    reservation.Start();
    var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
    var inbound = material.Configuration.Inbounds.Single() with { ListenPort = port };
    await File.WriteAllTextAsync(configPath, SingBoxConfiguration.Render(material with
    {
        Configuration = material.Configuration with { Inbounds = [inbound] },
    }));
    reservation.Stop();
    var start = new ProcessStartInfo(binary) { UseShellExecute = false, CreateNoWindow = true,
        ArgumentList = { "run", "-c", configPath } };
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not launch sing-box.");
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    try
    {
        while (true)
        {
            Check(!process.HasExited, "The sing-box test listener exited before becoming ready.");
            using var client = new TcpClient();
            try { await client.ConnectAsync(IPAddress.Loopback, port, deadline.Token); }
            catch (SocketException) when (!deadline.IsCancellationRequested)
            {
                await Task.Delay(100, deadline.Token);
                continue;
            }
            using var tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false,
                (_, presented, _, _) => presented?.GetCertHashString() == thumbprint);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = inbound.ServerName }, deadline.Token);
            Check(tls.IsAuthenticated && !process.HasExited, "The native loopback listener did not present its configured certificate.");
            break;
        }
    }
    finally
    {
        if (!process.HasExited) process.Kill(entireProcessTree: true);
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }
    Console.WriteLine("Native sing-box loopback listener presented the configured TLS certificate and exited after cleanup.");
}
sealed class Paths(string root) : IProxyPlatformPaths
{
    public string GetStateDirectory() => root;
    public string GetEngineVersionsDirectory(string engineId) => root;
    public string GetEngineDataDirectory(string engineId) => root;
    public string GetProtectedConfigurationDirectory() => root;
    public string GetSanitizedLogDirectory() => root;
}
sealed class TestMode : IServerModeResolver
{
    public ServerMode Mode => ServerMode.System;
    public bool Supports(ServerHostFeature feature) => true;
    public ServerCapabilitiesDto Describe() => throw new NotSupportedException();
}
sealed class Engines : IProxyEngineRegistry
{
    public IProxyEngine? Find(string engineId) => null;
    public IReadOnlyList<IProxyEngine> List() => [];
}
sealed class ExpiryClock : TimeProvider
{
    internal DateTimeOffset Now = DateTimeOffset.UtcNow;
    internal int ReadsBeforeDeadline = -1;
    public override DateTimeOffset GetUtcNow()
    {
        if (ReadsBeforeDeadline == 0) return Now.AddMinutes(1);
        if (ReadsBeforeDeadline > 0) ReadsBeforeDeadline--;
        return Now;
    }
}

sealed class Helper : IPrivilegedOperationTransport
{
    internal Action? OnStatus;
    internal bool LoseApplyResponse;
    internal int ApplyCalls;
    internal int StartCalls;
    internal int UninstallCalls;
    internal bool UncertainUninstall;
    internal bool LastKeepData;
    private readonly List<string> applied = [];
    private bool installed = true;
    private bool running;
    internal ProxyServerPublicationReceipt? Receipt;
    internal static string Hash(ProxyServerMaterial material) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SingBoxConfiguration.Render(material))));

    public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Operation == PrivilegedOperationKind.ProxyServerStatus) OnStatus?.Invoke();
        object value;
        if (request.Operation == PrivilegedOperationKind.ProxyServerGenerateKeys)
            value = new ProxyServerRealityKey(Guid.Empty, new('A', 43), new('B', 43), "1234567890abcdef");
        else if (request.Operation == PrivilegedOperationKind.ProxyServerValidate)
            value = new ProxyServerValidation(true, [], null);
        else if (request.Operation == PrivilegedOperationKind.ProxyServerPublicationReceipt)
        {
            if (Receipt is null || Receipt.OperationId != request.OperationId)
                return Task.FromResult(new PrivilegedOperationResult(false, Error: "proxy_server.publication_unconfirmed"));
            value = Receipt;
        }
        else
        {
            switch (request.ProxyServer?.Action)
            {
                case ProxyServerAction.Install or ProxyServerAction.Upgrade: installed = true; running = false; break;
                case ProxyServerAction.Uninstall:
                    UninstallCalls++;
                    LastKeepData = request.ProxyServer.KeepData;
                    if (UncertainUninstall)
                    {
                        value = new ProxyServerStatus(true, false, false, true, null, null, false, null);
                        return Task.FromResult(new PrivilegedOperationResult(true,
                            OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value))));
                    }
                    installed = false;
                    running = false;
                    applied.Clear();
                    break;
                case ProxyServerAction.Start or ProxyServerAction.Restart: StartCalls++; running = true; break;
                case ProxyServerAction.Stop or ProxyServerAction.Disable: running = false; break;
                // Rollback restores the previous publication, so the reported hash is the one below the top of the stack.
                case ProxyServerAction.Rollback: if (applied.Count > 1) applied.RemoveAt(applied.Count - 1); break;
            }
            if (request.Operation == PrivilegedOperationKind.ProxyServerApply)
            {
                Interlocked.Increment(ref ApplyCalls);
                var candidate = Hash(request.ProxyServer!.Material!);
                Receipt = new(request.OperationId!.Value, candidate, applied.LastOrDefault() ?? new string('0', 64), ProxyServerPublicationOutcome.Committed);
                applied.Add(candidate);
                if (LoseApplyResponse) return Task.FromResult(new PrivilegedOperationResult(false));
            }
            value = new ProxyServerStatus(true, installed, running, false, installed ? SingBoxManifest.Version : null,
                applied.Count == 0 ? null : applied[^1], running && applied.Count > 0, null);
        }
        return Task.FromResult(new PrivilegedOperationResult(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value, value.GetType()))));
    }
}
