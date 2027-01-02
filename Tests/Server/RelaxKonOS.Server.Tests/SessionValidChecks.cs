using System.Security.Claims;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Server.Hubs;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Startup;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Registry;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Settings;

internal static class SessionValidChecks
{
    internal static async Task RunAsync(string root)
    {
        Directory.CreateDirectory(root);
        var settings = new ServerRuntimeSettingsStore(Path.Combine(root, "runtime.json"));
        using var state = new HostElevationSessionState(settings);
        var privilege = new TestHostAccountPrivilegeService();
        var store = new HostElevationSessionStore(privilege, new UploadSessionChecks.SystemMode(), state);
        var principal = Principal();
        const HostElevationCapability original = HostElevationCapability.ProcessManage;
        const HostElevationCapability other = HostElevationCapability.CertificateCreateSelfSigned;
        const string target = "certificates/self-signed";
        void Verify(bool passed, string message)
        { if (!passed) throw new Exception(message); Console.WriteLine("PASS sessionValid: " + message); }
        void Configure(bool enabled)
        {
            var current = settings.Current;
            settings.Save(static () => { }, new(current.InstanceId, "sessionValid", JsonSerializer.SerializeToElement(enabled), current.Revision), Guid.NewGuid());
        }
        Verify(settings.Current.Settings.SessionValid, "enabled by default");
        Verify(!store.IsGranted(principal, other, target), "no grant before administrator verification");
        store.Grant(principal, original, "host/processes", false, "linux-pam-administrator");
        Verify(store.IsGranted(principal, other, target), "verified token authorizes another capability and resource");
        Verify(store.IsGranted(principal, HostElevationCapability.FileWrite, Path.GetFullPath("protected")),
            "verified token also authorizes the file grant layer");
        Verify(!store.IsGranted(Principal(token: "refreshed-token"), other, target), "new and refreshed tokens do not inherit verification");
        Verify(!store.IsGranted(Principal(subject: Guid.NewGuid().ToString()), other, target), "subject cannot borrow another token grant");
        Verify(!store.IsGranted(Principal(session: Guid.NewGuid().ToString()), other, target), "grant is bound to the authenticated session");
        Verify(!store.IsGranted(Principal(version: "2"), other, target), "security version changes cannot reuse verification");
        Verify(!store.IsGranted(Principal(expiry: DateTimeOffset.UtcNow.AddSeconds(-1)), other, target), "expired tokens cannot reuse verification");
        Verify(!store.IsGranted(Principal(includeExpiry: false), other, target), "missing token expiry cannot obtain session authority");
        Verify(!store.IsGranted(principal, (HostElevationCapability)int.MaxValue, target), "unknown capabilities remain denied");
        Configure(false);
        Verify(!store.IsGranted(principal, other, target), "disabling takes effect immediately");
        Verify(store.IsGranted(principal, original, "host/processes"), "disabled mode retains the original short scoped grant");
        store.Grant(principal, original, "host/processes", false, "linux-pam-administrator");
        Verify(!store.IsGranted(principal, other, target), "verification while disabled stays capability scoped");
        Configure(true);
        Verify(!store.IsGranted(principal, other, target), "reenabling does not resurrect remembered authority");
        store.Grant(principal, original, "host/processes", false, "linux-pam-administrator");
        Verify(store.IsGranted(principal, other, target), "fresh verification works after reenabling");
        using (var restarted = new HostElevationSessionState(settings))
            Verify(!new HostElevationSessionStore(privilege, new UploadSessionChecks.SystemMode(), restarted).IsGranted(principal, other, target),
                "server restart does not retain verified tokens");
        store.Revoke(principal);
        Verify(!store.IsGranted(principal, other, target) && !store.IsGranted(principal, original, "host/processes"),
            "logout revocation clears broad and scoped grants");
        store.Grant(principal, original, "host/processes", false, "test");
        Verify(!store.IsGranted(principal, other, target), "unrecognized authentication cannot promote a grant");
        Configure(false);
        Verify(!new ServerRuntimeSettingsStore(Path.Combine(root, "runtime.json")).Current.Settings.SessionValid, "switch survives restart");
        var currentSettings = settings.Current;
        try
        {
            settings.Save(static () => { }, new(currentSettings.InstanceId, "sessionValid", JsonSerializer.SerializeToElement(1), currentSettings.Revision), Guid.NewGuid());
            throw new Exception("numeric sessionValid accepted");
        }
        catch (ArgumentException) { Verify(true, "setting requires a boolean"); }
        var users = new RelaxKonOS.Server.Storage.InMemoryUserRepository();
        var sessions = new RelaxKonOS.Server.Storage.InMemorySessionRepository();
        var workspaces = new RelaxKonOS.Server.Storage.InMemoryWorkspaceRepository();
        var user = users.Add(new() { Id = Guid.Parse(Subject), SecurityVersion = 1 });
        var login = sessions.Add(new() { Id = Guid.Parse(Session), UserId = user.Id,
            AuthenticationMethod = "alias", Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Active });
        var workspace = workspaces.Add(new() { Id = Guid.NewGuid(), UserId = user.Id });
        login.WorkspaceId = workspace.Id;
        login.DeviceId = Guid.NewGuid();
        login.AuthenticatedAt = DateTimeOffset.UtcNow;
        sessions.Update(login);
        var services = new ServiceCollection();
        services.AddSingleton<RelaxKonOS.Server.Storage.IWorkspaceRepository>(workspaces);
        services.AddSingleton<RelaxKonOS.Server.Storage.IUserRepository>(users);
        services.AddSingleton<RelaxKonOS.Server.Storage.ISessionRepository>(sessions);
        using var provider = services.BuildServiceProvider();
        var validity = new RelaxKonOS.Server.Identity.SessionValidityService(provider.GetRequiredService<IServiceScopeFactory>());
        var subject = new ClaimsIdentity(principal.Identity!);
        subject.AddClaim(new("device_id", login.DeviceId.ToString()));
        subject.AddClaim(new("workspace_id", login.WorkspaceId.ToString()));
        var controller = new ClaimsPrincipal(subject);
        workspace.ControllerDeviceId = login.DeviceId;
        workspace.ControllerGrantedAt = login.AuthenticatedAt;
        workspace.ControllerLeaseExpiresAt = login.AuthenticatedAt.AddMinutes(5);
        workspaces.Update(workspace);
        var policies = new ServiceCollection();
        policies.AddLogging();
        policies.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options, validity.HasWorkspaceAccess));
        policies.AddSingleton(validity);
        policies.AddSingleton<RelaxKonOS.Server.HostMode.IServerModeResolver>(new ProgressTestMode());
        policies.AddSingleton<RelaxKonOS.Server.UserExecution.IUserExecutionContextResolver>(
            new ArchiveContexts(new(user.Id, new(HostPlatformKind.Windows, "fixture", "fixture", root))));
        policies.AddScoped<ObservationScopeFactory>();
        using var auth = policies.BuildServiceProvider();
        var authorize = auth.GetRequiredService<IAuthorizationService>();
        string[] reads = [SystemMonitorEndpoints.ReadPolicy, ObservationPolicy.Docker.ReadPolicy, ObservationPolicy.Firewall.ReadPolicy,
            ObservationPolicy.Tailscale.ReadPolicy, ObservationPolicy.Tunnels.ReadPolicy, ObservationPolicy.Databases.ReadPolicy,
            ObservationPolicy.Smb.ReadPolicy, ObservationPolicy.Squid.ReadPolicy, RuntimeCatalogEndpoints.ReadPolicy,
            CertificateEndpoints.ReadPolicy, ApplicationDeploymentEndpoints.ReadPolicy, ProcessGuardianEndpoints.ReadPolicy, WebServerEndpoints.ReadPolicy, "EventsRead"];
        string[] writes = [SystemMonitorEndpoints.ManagePolicy, DockerInventoryEndpoints.ManagePolicy, FirewallObservationEndpoints.ManagePolicy,
            TailscaleObservationEndpoints.ManagePolicy, "TunnelsManage", "DatabasesManage", "FileServicesManage", "ProxyManage",
            "ProxyDangerous", "ProxyServerExport", RuntimeCatalogEndpoints.ManagePolicy, ApplicationDeploymentEndpoints.ManagePolicy,
            ProcessGuardianEndpoints.ManagePolicy, WebServerEndpoints.ManagePolicy, "EventsManage"];
        void VerifyPolicies(string claim, string role, bool read, bool write)
        {
            var actor = new ClaimsIdentity(subject);
            actor.AddClaim(new Claim(claim, role));
            foreach (var name in reads.Concat(writes))
            {
                var allowed = authorize.AuthorizeAsync(new ClaimsPrincipal(actor), null, name).GetAwaiter().GetResult().Succeeded;
                if (allowed != (reads.Contains(name) ? read : write)) throw new Exception($"Stale workspace role for {name}");
            }
        }
        VerifyPolicies("role", "controller", true, true);
        var alertController = new ClaimsIdentity(subject);
        alertController.AddClaim(new Claim("role", "controller"));
        Verify(!authorize.AuthorizeAsync(new ClaimsPrincipal(alertController), null,
            EventAlertEndpoints.CriticalSuppressPolicy).GetAwaiter().GetResult().Succeeded,
            "workspace control alone cannot suppress a critical incident");
        VerifyPolicies(ClaimTypes.Role, "observer", true, false);
        VerifyPolicies("app_id", "controller", false, false);
        Verify(validity.HasWorkspaceAccess(controller, true), "current device holds a live grant");
        var alerts = new RelaxKonOS.Server.Hubs.EventAlertSubscriptions(auth.GetRequiredService<IServiceScopeFactory>());
        bool SubscribeAlert(string id, ClaimsIdentity identity, string role, CancellationToken aborted = default)
        {
            var viewer = new ClaimsIdentity(identity);
            viewer.AddClaim(new Claim(ClaimTypes.Role, role));
            return alerts.SubscribeAsync(id, new ClaimsPrincipal(viewer), aborted).GetAwaiter().GetResult();
        }
        void ExpectAlerts(params string[] expected)
        {
            var sent = new List<string>();
            alerts.DispatchAsync(id => { sent.Add(id); return Task.CompletedTask; }).GetAwaiter().GetResult();
            Verify(sent.Order().SequenceEqual(expected.Order()), "alert recipients match current workspace access");
        }
        using var cancelled = new CancellationTokenSource();
        Verify(SubscribeAlert("first", subject, "controller") && SubscribeAlert("first", subject, "controller") &&
            SubscribeAlert("closed", subject, "observer", cancelled.Token) && !SubscribeAlert("other", subject, "unknown"),
            "Only active event readers may subscribe.");
        ExpectAlerts("first", "closed");
        cancelled.Cancel();
        var viewers = new GuardianLogSubscriptionRegistry(auth.GetRequiredService<IServiceScopeFactory>());
        ClaimsPrincipal Viewer(ClaimsIdentity identity, string role)
        {
            var copy = new ClaimsIdentity(identity);
            copy.AddClaims([new("role", role), new("auth_time", "1")]);
            return new(copy);
        }
        var logController = Viewer(subject, "controller");
        Verify(validity.IsLiveSession(logController), "matching login tuple is live");
        var scopes = auth.GetRequiredService<ObservationScopeFactory>();
        foreach (var type in new[] { "sub", ClaimTypes.NameIdentifier, "sid", "device_id", "workspace_id",
            "amr", "auth_time", "security_version", ClaimTypes.Role, "app_id" })
        {
            var conflicting = new ClaimsIdentity(logController.Identity!);
            if (type == "app_id") conflicting.AddClaim(new(type, "first"));
            conflicting.AddClaim(new(type, type == ClaimTypes.Role ? "observer" : Guid.NewGuid().ToString()));
            var ambiguous = new ClaimsPrincipal(conflicting);
            Verify(!validity.IsLiveSession(ambiguous) && !validity.HasWorkspaceAccess(ambiguous, false)
                && !validity.HasWorkspaceAccess(ambiguous, true)
                && await scopes.CreateAsync(ambiguous, ObservationPolicy.Deployment, default) is null
                && await scopes.CreateAsync(ambiguous, ObservationPolicy.Docker, default) is null
                && !await alerts.SubscribeAsync(Guid.NewGuid().ToString(), ambiguous, default), $"ambiguous login refused for {type}");
        }
        foreach (var type in new[] { "device_id", "workspace_id" })
        {
            var swapped = new ClaimsIdentity(logController.Identity!);
            swapped.RemoveClaim(swapped.FindFirst(type)!);
            swapped.AddClaim(new(type, Guid.NewGuid().ToString()));
            var changedLogin = new ClaimsPrincipal(swapped);
            Verify(!validity.IsLiveSession(changedLogin) && !validity.HasWorkspaceAccess(changedLogin, false),
                $"live session rejects mismatched {type}");
        }
        var timestamp = DateTimeOffset.UtcNow;
        Task<IReadOnlyList<GuardianLogEntryDto>> Logs(string message) =>
            Task.FromResult<IReadOnlyList<GuardianLogEntryDto>>([new(timestamp, "out", message)]);
        async Task<bool> Subscribe(string id, string workload, ClaimsPrincipal viewer,
            string message = "initial", CancellationToken closed = default) =>
            await viewers.SubscribeAsync(id, workload, () => viewer, closed, () => Logs(message)) != null;
        var ended = new List<string>();
        Task End(string id) { lock (ended) ended.Add(id); return Task.CompletedTask; }
        async Task<List<string>> Poll(string workload, string message, bool allowRead = true)
        {
            var result = new List<string>();
            await viewers.PollAsync(workload, () => allowRead ? Logs(message) : throw new Exception("Unauthorized Guardian read"),
                (id, _) => { lock (result) result.Add(id); return Task.CompletedTask; }, End, default);
            return result;
        }
        Verify(await Subscribe("first", "test", logController) && await Subscribe("second", "test", logController),
            "live workspace can subscribe to guardian logs");
        var time = DateTimeOffset.UtcNow;
        var single = RelaxKonOS.Server.Hubs.GuardianLogBroadcastService.CreateFingerprint(
            [new(time, "out", $"private-message\u001e{time.UtcTicks}\u001fout\u001fnext")]);
        var pair = RelaxKonOS.Server.Hubs.GuardianLogBroadcastService.CreateFingerprint(
            [new(time, "out", "private-message"), new(time, "out", "next")]);
        Verify(single != pair && !single.Contains("private-message") && !pair.Contains("private-message"),
            "Guardian deduplication retains no plaintext and preserves entry boundaries");
        viewers.Unsubscribe("second", "test");
        workspace.ControllerDeviceId = Guid.NewGuid();
        workspaces.Update(workspace);
        VerifyPolicies("role", "controller", true, false);
        Verify(!validity.HasWorkspaceAccess(controller, true) && validity.HasWorkspaceAccess(controller, false),
            "handed-over device can still observe but cannot control");
        ExpectAlerts("first");
        Verify((await Poll("test", "handoff")).SequenceEqual(["first"]), "takeover preserves existing log observation");
        workspace.ControllerDeviceId = login.DeviceId;
        workspace.ControllerGrantedAt = login.AuthenticatedAt.AddSeconds(-1);
        workspaces.Update(workspace);
        VerifyPolicies(ClaimTypes.Role, "controller", true, false);
        Verify(!validity.HasWorkspaceAccess(controller, true), "same device must match the granted session");
        workspace.ControllerGrantedAt = login.AuthenticatedAt;
        workspace.ControllerLeaseExpiresAt = DateTimeOffset.UtcNow;
        workspaces.Update(workspace);
        VerifyPolicies("role", "controller", true, false);
        Verify(!validity.HasWorkspaceAccess(controller, true), "expired workspace controller lease");
        // Real access tokens also carry their original authentication time.
        principal = new ClaimsPrincipal(new ClaimsIdentity(subject));
        ((ClaimsIdentity)principal.Identity!).AddClaim(new("auth_time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()));
        Configure(true);
        using var checkedState = new HostElevationSessionState(settings, validity);
        var checkedStore = new HostElevationSessionStore(privilege, new UploadSessionChecks.SystemMode(), checkedState);
        checkedStore.Grant(principal, original, "host/processes", false, "linux-pam-administrator");
        Verify(checkedStore.IsGranted(principal, other, target), "persisted live session can reuse verification");
        var peer = sessions.Add(new() { Id = Guid.NewGuid(), UserId = user.Id, WorkspaceId = workspace.Id,
            DeviceId = Guid.NewGuid(), AuthenticatedAt = DateTimeOffset.UtcNow,
            AuthenticationMethod = "alias", Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Active });
        var observer = new ClaimsIdentity(Principal(session: peer.Id.ToString()).Identity!);
        observer.AddClaim(new("device_id", peer.DeviceId.ToString()));
        observer.AddClaim(new("workspace_id", workspace.Id.ToString()));
        var logPeer = Viewer(observer, "observer");
        Verify(await Subscribe("primary", "shared", logController) &&
            await Subscribe("peer", "shared", logPeer) && (await Poll("shared", "initial")).Count == 0,
            "two distinct logins can observe the same Guardian workload");
        Verify(!await Subscribe("invalid", "test", Viewer(subject, "unknown")), "Guardian logs require the read role");
        var changed = Viewer(subject, "observer");
        Verify(await Subscribe("switched", "identity", changed), "Guardian viewer initially authorized");
        ((ClaimsIdentity)changed.Identity!).AddClaim(new("app_id", "replacement"));
        Verify((await Poll("identity", "private", false)).Count == 0, "Guardian app identity change removes subscription");
        using var disconnected = new CancellationTokenSource();
        Verify(await Subscribe("gone", "closed", logPeer, closed: disconnected.Token), "live connection registered");
        disconnected.Cancel();
        await Poll("closed", "private", false);
        Verify(await viewers.SubscribeAsync("replaced", "closed", () => changed, default, () =>
        {
            changed = new ClaimsPrincipal(changed);
            return Logs("private");
        }) == null, "Guardian initial snapshot rejected after principal replacement");

        Verify(await Subscribe("a", "race", logController) && await Subscribe("b", "race", logPeer),
            "two Guardian clients registered before in-flight refresh");
        var pushes = new List<string>();
        await viewers.PollAsync("race", async () =>
        {
            viewers.Unsubscribe("b", "race");
            if (!await Subscribe("b", "race", logPeer, "fresh")) throw new Exception("Reconnect failed");
            return await Logs("stale");
        }, (id, _) => { lock (pushes) pushes.Add(id); return Task.CompletedTask; }, End, default);
        Verify(pushes.SequenceEqual(["a"]) && (await Poll("race", "fresh")).SequenceEqual(["a"]),
            "Guardian reconnect cannot receive a stale in-flight snapshot or suppress another viewer");
        await viewers.PollAsync("race", () => Logs("next"), (id, _) =>
            id == "a" ? Task.FromException(new IOException()) : Task.CompletedTask, End, default);
        Verify((await Poll("race", "next")).SequenceEqual(["a"]) && (await Poll("race", "next")).Count == 0,
            "Guardian delivery failure retries only the affected viewer and unchanged logs are silent");
        viewers.RemoveConnection("a");
        viewers.RemoveConnection("b");
        Verify(SubscribeAlert("peer", observer, "observer"), "independent observer can subscribe");
        Verify(SubscribeAlert("failed", observer, "observer"), "another device can subscribe");
        alerts.DispatchAsync(id => id == "failed" ? Task.FromException(new IOException()) : Task.CompletedTask).GetAwaiter().GetResult();
        ExpectAlerts("first", "peer");
        login.Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Expired;
        sessions.Update(login);
        VerifyPolicies("role", "controller", false, false);
        VerifyPolicies("role", "observer", false, false);
        Verify(!validity.HasWorkspaceAccess(controller, false), "expired sessions lose observation access");
        ExpectAlerts("peer");
        Verify(!SubscribeAlert("stale", subject, "controller"), "expired alert subscription rejected");
        Verify((await Poll("shared", "changed")).SequenceEqual(["peer"]),
            "revocation during a Guardian read only removes the expired login");
        Verify(ended.SequenceEqual(["switched", "primary"]), "Guardian notifies only revoked, still-connected subscriptions");
        viewers.RemoveConnection("peer");
        Verify((await Poll("test", "expired", false)).Count == 0 && viewers.WorkloadIds.Count == 0,
            "expired login cannot trigger an initial or idle Guardian read");
        Verify(await viewers.SubscribeAsync("third", "test", () => logController, default,
            () => throw new Exception("Expired viewer reached Guardian")) == null &&
            viewers.WorkloadIds.Count == 0, "revoked log viewers cannot receive changed snapshots or resubscribe");
        Verify(!checkedStore.IsGranted(principal, other, target) && !checkedStore.IsGranted(principal, original, "host/processes"),
            "persisted session revocation blocks remembered and scoped authorization");
        login.Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Active;
        sessions.Update(login);
        ExpectAlerts("peer");
        alerts.Remove("peer");
        ExpectAlerts();
        Verify(SubscribeAlert("fresh", subject, "controller"), "Restored login requires explicit resubscription.");
        Verify(viewers.WorkloadIds.Count == 0, "reactivation cannot restore an expired subscription");
        Verify(!checkedStore.IsGranted(principal, other, target), "reactivating a session does not resurrect rejected token memory");
        checkedStore.Grant(principal, original, "host/processes", false, "linux-pam-administrator");
        user.SecurityVersion++;
        users.Update(user);
        ExpectAlerts();
        Console.WriteLine("PASS alert delivery checks live workspace, observer role, takeover, cancellation, disconnect, logout, no resurrection and security version.");
        Verify(!checkedStore.IsGranted(principal, other, target), "security-version revocation is rechecked against current user state");
    }
    private static readonly string Subject = Guid.NewGuid().ToString();
    private static readonly string Session = Guid.NewGuid().ToString();
    private static readonly DateTimeOffset Expiry = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds());
    private static ClaimsPrincipal Principal(string token = "verified-token", string? subject = null, string? session = null,
        string version = "1", DateTimeOffset? expiry = null, bool includeExpiry = true)
    {
        var claims = new List<Claim> { new("sub", subject ?? Subject), new("jti", token), new("sid", session ?? Session),
            new("security_version", version), new("amr", "alias") };
        if (includeExpiry) claims.Add(new("exp", (expiry ?? Expiry).ToUnixTimeSeconds().ToString()));
        return new(new ClaimsIdentity(claims, "test"));
    }
}
