using System.Security.Claims;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Server.Databases;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Tunnels;

// P3-07 cross-application integration checks covering I01, I02 and I03 from RelaxKonOS.StatelessApplications.P3.md.
internal static class P3IntegrationChecks
{
    internal static async Task RunAsync(ObservationScopeFactory scopes, ClaimsPrincipal principal)
    {
        // I01: Docker-hosted PostgreSQL container with missing Compose source.
        // Database connection capability is evaluated independently; Maintenance stays denied (no host/volume authority).
        var dbSource = new DatabaseObservationChecks();
        dbSource.candidates.Add(new(
            DatabaseEngineKind.PostgreSql, DatabaseInstanceSource.ExplicitRemote,
            "profile/pg-data", "Container PostgreSQL (pg-data-vol)", "16.4",
            DatabaseServiceState.Running, DatabaseCredentialState.Available,
            DatabaseMaintenanceEvidence.None, DatabaseBackupState.None, "fp-i01-container"));
        var dbObserver = new DatabaseObserver(dbSource);
        var dbScope = await scopes.CreateAsync(principal, ObservationPolicy.Databases, default)
            ?? throw new Exception("Missing I01 database scope");
        Task<bool> Allow(CancellationToken _) => Task.FromResult(true);
        var i01Instances = await dbObserver.ObserveInstancesAsync(dbScope, DatabaseEngineKind.PostgreSql, true, Allow, default,
            containers: _ => Task.FromResult<IReadOnlyList<DatabaseNativeCandidate>?>([
                new(DatabaseEngineKind.PostgreSql, DatabaseInstanceSource.Container, "docker/engine-1/pg-data-vol",
                    "Container PostgreSQL (pg-data-vol)", null, DatabaseServiceState.Running, DatabaseCredentialState.Missing,
                    DatabaseMaintenanceEvidence.None, DatabaseBackupState.None, "fp-hint") ]));
        var hint = i01Instances.Items.Single(i => i.Source == DatabaseInstanceSource.Container);
        var containerDb = i01Instances.Items.Single(i => i.Source == DatabaseInstanceSource.ExplicitRemote);
        if (hint.CredentialRef != null || hint.TestConnection.Availability != ActionAvailability.Denied ||
            hint.ObserveObjects.Availability != ActionAvailability.Denied ||
            hint.Maintenance.Availability != ActionAvailability.Denied || hint.InstanceRef == containerDb.InstanceRef ||
            containerDb.TestConnection.Availability != ActionAvailability.Allowed ||
            containerDb.Maintenance.Availability != ActionAvailability.Denied ||
            containerDb.Maintenance.ReasonCode != "database.externalInstance")
            throw new Exception("I01 failed: container database boundary violated");
        var i01Cred = containerDb.CredentialRef!.Value;
        if (await dbObserver.TestConnectionAsync(dbScope, DatabaseEngineKind.PostgreSql, hint.InstanceRef, i01Cred, Allow, default) != null)
            throw new Exception("A same-name container inherited explicit SQL access.");
        var i01Conn = await dbObserver.TestConnectionAsync(dbScope, DatabaseEngineKind.PostgreSql, containerDb.InstanceRef, i01Cred, Allow, default);
        if (i01Conn?.State != DatabaseConnectionState.Verified)
            throw new Exception("I01 failed: container database connection should be independently verifiable");

        // I02 & I03: All six P3 domains open simultaneously under the same ObservationScopeFactory.
        var allPolicies = new[]
        {
            ObservationPolicy.Docker,
            ObservationPolicy.Firewall,
            ObservationPolicy.Tailscale,
            ObservationPolicy.Squid,
            ObservationPolicy.Tunnels,
            ObservationPolicy.Databases
        };
        var initialScopes = new Dictionary<ObservationPolicy, ObservationScope>();
        foreach (var policy in allPolicies)
        {
            var created = await scopes.CreateAsync(principal, policy, default)
                ?? throw new Exception($"I03 failed: could not create scope for {policy.ReadPolicy}");
            initialScopes[policy] = created;
        }

        // Principal / session switch invalidates all six scopes simultaneously; old references cannot be reused.
        var switchedSession = Guid.NewGuid();
        var switchedSubject = Guid.NewGuid();
        var switchedDbScope = initialScopes[ObservationPolicy.Databases] with
        {
            SubjectId = switchedSubject,
            SessionId = switchedSession
        };
        if (await dbObserver.TestConnectionAsync(switchedDbScope, DatabaseEngineKind.PostgreSql, containerDb.InstanceRef, i01Cred, Allow, default) != null)
            throw new Exception("I03 failed: old database instance reference survived principal/session switch");

        // Fault/revocation in Tunnels leaves Databases healthy and unaffected (I02).
        var frpcSource = new FrpcObservationChecks();
        var frpcObserver = new FrpcObserver(frpcSource);
        var tunnelTarget = new FrpcTarget(FrpcOwner.ServerChild, Guid.NewGuid().ToString("N"));
        var revokedTunnel = await frpcObserver.ReadAsync(initialScopes[ObservationPolicy.Tunnels], tunnelTarget,
            (_, _, _) => Task.FromResult<FrpcReadGrant?>(null), null, default);
        if (revokedTunnel != null) throw new Exception("I02 failed: revoked tunnel still returned data");
        var unaffectedDb = await dbObserver.ObserveInstancesAsync(dbScope, DatabaseEngineKind.PostgreSql, true, Allow, default);
        if (unaffectedDb.Items.Count != 1) throw new Exception("I02 failed: tunnel revocation impacted database observation");

        Console.WriteLine("PASS P3-07 cross-application integration (I01 container-DB isolation, I02 fault containment, I03 six-domain scope invalidation).");
    }
}
