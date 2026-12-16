using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;

namespace RelaxKonOS.Server.Databases;

// Read-only Linux native database discovery without requiring platform instance ledgers.
// Discovers PostgreSQL clusters under /etc/postgresql/{major}/{name} and MySQL systemd services.
// Never reads passwords, never scans networks, never mutates services, and never claims
// maintenance authority without verified control evidence.
internal static class LinuxDatabaseDiscovery
{
    internal static async Task<DatabaseDiscoveryResult> DiscoverAsync(DatabaseEngineKind engine, CancellationToken ct)
    {
        var sourceId = engine == DatabaseEngineKind.PostgreSql ? "database.postgresql" : "database.mysql";
        if (!OperatingSystem.IsLinux())
            return new(ObservationSourceStatus.Unsupported, [], [new(sourceId, "database.platformUnsupported", true)]);

        return engine switch
        {
            DatabaseEngineKind.PostgreSql => await DiscoverPostgreSqlAsync(sourceId, ct),
            DatabaseEngineKind.MySql => await DiscoverMySqlAsync(sourceId, ct),
            _ => new(ObservationSourceStatus.Unsupported, [], [new(sourceId, "database.engineUnsupported", true)])
        };
    }

    private static async Task<DatabaseDiscoveryResult> DiscoverPostgreSqlAsync(string sourceId, CancellationToken ct)
    {
        var candidates = new List<DatabaseNativeCandidate>();
        var issues = new List<ObservationIssue>();
        const string root = "/etc/postgresql";
        if (!Directory.Exists(root))
            return new(ObservationSourceStatus.Succeeded, candidates, issues);

        try
        {
            foreach (var majorDir in Directory.EnumerateDirectories(root).OrderBy(x => x, StringComparer.Ordinal).Take(32))
            {
                var major = Path.GetFileName(majorDir);
                if (string.IsNullOrWhiteSpace(major) || !major.All(char.IsAsciiDigit)) continue;
                foreach (var clusterDir in Directory.EnumerateDirectories(majorDir).OrderBy(x => x, StringComparer.Ordinal).Take(32))
                {
                    var cluster = Path.GetFileName(clusterDir);
                    if (string.IsNullOrWhiteSpace(cluster) || !cluster.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                        continue;
                    var unit = $"postgresql@{major}-{cluster}.service";
                    var state = await QuerySystemdStateAsync(unit, ct);
                    var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"pg:{major}:{cluster}:{state}")));
                    candidates.Add(new(
                        DatabaseEngineKind.PostgreSql,
                        DatabaseInstanceSource.NativeService,
                        $"linux/postgresql/{major}/{cluster}",
                        $"PostgreSQL {major} ({cluster})",
                        major,
                        state,
                        DatabaseCredentialState.Missing,
                        DatabaseMaintenanceEvidence.None,
                        DatabaseBackupState.None,
                        fingerprint));
                }
            }
            return new(ObservationSourceStatus.Succeeded, candidates, issues);
        }
        catch (UnauthorizedAccessException)
        {
            issues.Add(new(sourceId, "database.discoveryAccessDenied", true));
            return new(ObservationSourceStatus.Failed, candidates, issues);
        }
        catch (IOException)
        {
            issues.Add(new(sourceId, "database.discoveryIoError", true));
            return new(ObservationSourceStatus.Failed, candidates, issues);
        }
    }

    private static async Task<DatabaseDiscoveryResult> DiscoverMySqlAsync(string sourceId, CancellationToken ct)
    {
        var candidates = new List<DatabaseNativeCandidate>();
        var issues = new List<ObservationIssue>();
        var hasConfig = Directory.Exists("/etc/mysql");
        var state = await QuerySystemdStateAsync("mysql.service", ct);
        if (state == DatabaseServiceState.Unknown && !hasConfig)
            return new(ObservationSourceStatus.Succeeded, candidates, issues);

        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"mysql:default:{hasConfig}:{state}")));
        candidates.Add(new(
            DatabaseEngineKind.MySql,
            DatabaseInstanceSource.NativeService,
            "linux/mysql/mysql.service",
            "MySQL (mysql.service)",
            null,
            state,
            DatabaseCredentialState.Missing,
            DatabaseMaintenanceEvidence.None,
            DatabaseBackupState.None,
            fingerprint));
        return new(ObservationSourceStatus.Succeeded, candidates, issues);
    }

    private static async Task<DatabaseServiceState> QuerySystemdStateAsync(string unit, CancellationToken ct)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "/usr/bin/systemctl",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                }
            };
            process.StartInfo.ArgumentList.Add("is-active");
            process.StartInfo.ArgumentList.Add("--quiet");
            process.StartInfo.ArgumentList.Add(unit);
            if (!process.Start()) return DatabaseServiceState.Unavailable;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode == 0) return DatabaseServiceState.Running;

            using var load = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "/usr/bin/systemctl",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                }
            };
            load.StartInfo.ArgumentList.Add("show");
            load.StartInfo.ArgumentList.Add("-p");
            load.StartInfo.ArgumentList.Add("LoadState");
            load.StartInfo.ArgumentList.Add("--value");
            load.StartInfo.ArgumentList.Add(unit);
            if (!load.Start()) return DatabaseServiceState.Unknown;
            var output = (await load.StandardOutput.ReadToEndAsync(timeout.Token)).Trim();
            await load.WaitForExitAsync(timeout.Token);
            return output == "loaded" ? DatabaseServiceState.Stopped : DatabaseServiceState.Unknown;
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return DatabaseServiceState.Unavailable;
        }
    }
}
