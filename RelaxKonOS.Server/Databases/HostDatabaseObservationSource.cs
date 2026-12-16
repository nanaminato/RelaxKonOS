using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.ServerModule.Database.Contracts;

namespace RelaxKonOS.Server.Databases;

// Production read-only host adapter for P3-06 Databases observation.
// Combines Linux native discovery (or Windows service discovery), optional Helper maintenance
// evidence, optional container candidates, and explicitly registered remote targets.
// Never scans networks, never guesses ownership by port, and never resets host/DB accounts.
internal sealed class HostDatabaseObservationSource(
    IDatabaseQueryHost? queryHost = null,
    Func<DatabaseEngineKind, CancellationToken, Task<IReadOnlyList<DatabaseNativeCandidate>>>? containerCandidates = null)
    : IDatabaseObservationSource
{
    public async Task<DatabaseDiscoveryResult> DiscoverAsync(DatabaseEngineKind engine, CancellationToken ct)
    {
        var sourceId = engine == DatabaseEngineKind.PostgreSql ? "database.postgresql" : "database.mysql";
        var candidates = new List<DatabaseNativeCandidate>();
        var issues = new List<ObservationIssue>();
        var status = ObservationSourceStatus.Succeeded;

        if (OperatingSystem.IsLinux())
        {
            var native = await LinuxDatabaseDiscovery.DiscoverAsync(engine, ct);
            status = native.Status;
            candidates.AddRange(native.Candidates);
            issues.AddRange(native.Issues);
            await EnrichLinuxMaintenanceEvidenceAsync(engine, candidates, ct);
        }
        else if (OperatingSystem.IsWindows())
        {
            DiscoverWindowsServices(engine, candidates, issues);
        }
        else
        {
            status = ObservationSourceStatus.Unsupported;
            issues.Add(new(sourceId, "database.platformUnsupported", true));
        }

        if (containerCandidates != null)
        {
            try
            {
                var containers = await containerCandidates(engine, ct);
                foreach (var c in containers)
                {
                    if (c.Engine == engine && c.Source == DatabaseInstanceSource.Container)
                        candidates.Add(c with { MaintenanceEvidence = DatabaseMaintenanceEvidence.None });
                }
            }
            catch (Exception e) when (e is IOException or System.TimeoutException or UnauthorizedAccessException)
            {
                issues.Add(new(sourceId, "database.containerSourceUnavailable", false));
            }
        }

        return new(status, candidates, issues);
    }

    private async Task EnrichLinuxMaintenanceEvidenceAsync(
        DatabaseEngineKind engine, List<DatabaseNativeCandidate> candidates, CancellationToken ct)
    {
        if (queryHost == null || candidates.Count == 0) return;
        try
        {
            if (engine == DatabaseEngineKind.PostgreSql)
            {
                var state = await queryHost.ReadPostgreSqlAsync(null, ct);
                if (!state.Supported || state.InstanceId is null) return;
                for (var i = 0; i < candidates.Count; i++)
                {
                    if (candidates[i].Source == DatabaseInstanceSource.NativeService &&
                        state.Version != null && candidates[i].Version == state.Version.Split('.')[0])
                    {
                        candidates[i] = candidates[i] with
                        {
                            MaintenanceEvidence = state.PendingOperationId == null
                                ? DatabaseMaintenanceEvidence.Verified
                                : DatabaseMaintenanceEvidence.Unavailable,
                            BackupState = state.BackupSchedule is { Enabled: true }
                                ? DatabaseBackupState.Scheduled
                                : candidates[i].BackupState
                        };
                    }
                }
            }
            else if (engine == DatabaseEngineKind.MySql)
            {
                var state = await queryHost.ReadMySqlAsync(ct);
                if (!state.Supported || state.InstanceId is null) return;
                for (var i = 0; i < candidates.Count; i++)
                {
                    if (candidates[i].Source == DatabaseInstanceSource.NativeService)
                    {
                        candidates[i] = candidates[i] with
                        {
                            Version = state.Version ?? candidates[i].Version,
                            MaintenanceEvidence = state.PendingOperationId == null
                                ? DatabaseMaintenanceEvidence.Verified
                                : DatabaseMaintenanceEvidence.Unavailable
                        };
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or System.TimeoutException or InvalidOperationException)
        {
            // Helper unavailability must never hide natively discovered services.
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void DiscoverWindowsServices(
        DatabaseEngineKind engine, List<DatabaseNativeCandidate> candidates, List<ObservationIssue> issues)
    {
        var sourceId = engine == DatabaseEngineKind.PostgreSql ? "database.postgresql" : "database.mysql";
        try
        {
            foreach (var svc in ServiceController.GetServices())
            {
                using (svc)
                {
                    var name = svc.ServiceName;
                    var match = engine == DatabaseEngineKind.PostgreSql
                        ? name.StartsWith("postgresql", StringComparison.OrdinalIgnoreCase)
                        : name.StartsWith("mysql", StringComparison.OrdinalIgnoreCase) ||
                          name.StartsWith("mariadb", StringComparison.OrdinalIgnoreCase);
                    if (!match) continue;
                    var state = svc.Status switch
                    {
                        ServiceControllerStatus.Running => DatabaseServiceState.Running,
                        ServiceControllerStatus.Stopped => DatabaseServiceState.Stopped,
                        _ => DatabaseServiceState.Unknown
                    };
                    var fp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"win:{engine}:{name}:{state}")));
                    candidates.Add(new(
                        engine,
                        DatabaseInstanceSource.NativeService,
                        $"windows/{engine.ToString().ToLowerInvariant()}/{name}",
                        $"{svc.DisplayName} ({name})",
                        null,
                        state,
                        DatabaseCredentialState.Missing,
                        // Windows does not infer Linux maintenance capability.
                        DatabaseMaintenanceEvidence.None,
                        DatabaseBackupState.None,
                        fp));
                }
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            issues.Add(new(sourceId, "database.windowsServiceQueryFailed", false));
        }
    }

    public Task<DatabaseConnectionProbe> VerifyConnectionAsync(
        DatabaseNativeCandidate target, Guid credentialRef, CancellationToken ct) =>
        // Direct SQL driver execution requires staged per-principal credentials; return AuthRequired
        // conservatively when invoked without an active driver session.
        Task.FromResult(new DatabaseConnectionProbe(DatabaseConnectionState.AuthRequired, null, target.Version));

    public Task<DatabaseObjectQueryResult> QueryObjectsAsync(
        DatabaseNativeCandidate target, string expectedServerIdentity, Guid credentialRef, string? parentRef,
        CancellationToken ct) =>
        Task.FromResult(new DatabaseObjectQueryResult(ObservationSourceStatus.Failed, [], "database.driverNotConfigured"));
}
