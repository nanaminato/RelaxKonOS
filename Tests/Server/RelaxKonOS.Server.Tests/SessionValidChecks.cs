using System.Security.Claims;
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
    internal static void Run(string root)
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
        using var auth = policies.BuildServiceProvider();
        var authorize = auth.GetRequiredService<IAuthorizationService>();
        string[] reads = [ObservationPolicy.Docker.ReadPolicy, ObservationPolicy.Firewall.ReadPolicy,
            ObservationPolicy.Tailscale.ReadPolicy, ObservationPolicy.Tunnels.ReadPolicy, ObservationPolicy.Databases.ReadPolicy,
            ObservationPolicy.Smb.ReadPolicy, ObservationPolicy.Squid.ReadPolicy, RuntimeCatalogEndpoints.ReadPolicy,
            CertificateEndpoints.ReadPolicy, ApplicationDeploymentEndpoints.ReadPolicy, ProcessGuardianEndpoints.ReadPolicy, WebServerEndpoints.ReadPolicy, "EventsRead"];
        string[] writes = [DockerInventoryEndpoints.ManagePolicy, FirewallObservationEndpoints.ManagePolicy,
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
        var viewers = new RelaxKonOS.Server.Hubs.GuardianLogSubscriptionRegistry(validity);
        Verify(viewers.Subscribe("first", "test", controller) && viewers.Subscribe("second", "test", controller),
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
        Verify(viewers.Recipients("test").SequenceEqual(["first"]), "takeover preserves existing log observation");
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
        Verify(viewers.Subscribe("primary", "shared", controller) &&
            viewers.Subscribe("peer", "shared", new ClaimsPrincipal(observer)) && viewers.CanPoll("shared"),
            "two distinct logins can observe the same Guardian workload");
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
        Verify(viewers.Recipients("shared").SequenceEqual(["peer"]) && viewers.CanPoll("shared"),
            "revocation during a Guardian read only removes the expired login");
        viewers.RemoveConnection("peer");
        Verify(!viewers.CanObserve(controller) && !viewers.CanPoll("test") && viewers.WorkloadIds.Count == 0,
            "expired login cannot trigger an initial or idle Guardian read");
        Verify(!viewers.Subscribe("third", "test", controller) && viewers.Recipients("test").Count == 0 &&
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
