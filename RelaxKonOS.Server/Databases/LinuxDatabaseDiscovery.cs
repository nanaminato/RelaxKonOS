using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.ManagedRuntimes.MySql;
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
        try
        {
            FileAttributes rootAttributes;
            try { rootAttributes = File.GetAttributes(root); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return new(ObservationSourceStatus.Succeeded, candidates, issues);
            }
            if (rootAttributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
            IEnumerable<string> Directories(string path)
            {
                var entries = Directory.EnumerateDirectories(path).Order(StringComparer.Ordinal).Take(33).ToArray();
                if (entries.Length > 32 && !issues.Any(i => i.Code == "database.discoveryTruncated"))
                    issues.Add(new(sourceId, "database.discoveryTruncated", false));
                foreach (var entry in entries.Take(32))
                {
                    ct.ThrowIfCancellationRequested();
                    if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                    {
                        issues.Add(new(sourceId, "database.linkedDirectory", false));
                        continue;
                    }
                    yield return entry;
                }
            }
            foreach (var majorDir in Directories(root))
            {
                var major = Path.GetFileName(majorDir);
                if (string.IsNullOrWhiteSpace(major) || !major.All(char.IsAsciiDigit)) continue;
                foreach (var clusterDir in Directories(majorDir))
                {
                    var cluster = Path.GetFileName(clusterDir);
                    if (string.IsNullOrWhiteSpace(cluster) || !cluster.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                        continue;
                    if ($"PostgreSQL {major} ({cluster})".Length > 128)
                    {
                        issues.Add(new(sourceId, "database.nameTooLong", false));
                        continue;
                    }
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
        void Unavailable()
        {
            if (!issues.Any(i => i.Code == "database.unitDiscoveryUnavailable"))
                issues.Add(new(sourceId, "database.unitDiscoveryUnavailable", true));
        }
        async Task Add(string unit, bool hasLocalEvidence)
        {
            var state = await QuerySystemdStateAsync(unit, ct);
            if (state == DatabaseServiceState.Unavailable) Unavailable();
            // A missing service manager is not evidence that the default unit exists.
            if (!hasLocalEvidence && state is DatabaseServiceState.Unknown or DatabaseServiceState.Unavailable) return;
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"mysql:{unit}:{hasConfig}:{state}")));
            candidates.Add(new(
                DatabaseEngineKind.MySql, DatabaseInstanceSource.NativeService,
                $"linux/mysql/{unit}", $"MySQL ({unit})", null, state,
                DatabaseCredentialState.Missing, DatabaseMaintenanceEvidence.None, DatabaseBackupState.None, fingerprint));
        }
        await Add("mysql.service", hasConfig || File.Exists("/etc/systemd/system/mysql.service") ||
            File.Exists("/usr/lib/systemd/system/mysql.service") || File.Exists("/lib/systemd/system/mysql.service"));
        try
        {
            // Discover the installed unit even when the Helper or its ledger is missing.
            foreach (var path in Directory.EnumerateFiles("/etc/systemd/system", "relaxkonos-mysql-*.service")
                         .Order(StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                var unit = Path.GetFileName(path);
                if (!Guid.TryParseExact(unit["relaxkonos-mysql-".Length..^".service".Length], "N", out var id) ||
                    id == Guid.Empty || unit != MySqlBootstrapPolicy.Plan(id).ServiceName) continue;
                if (candidates.Count >= 32)
                {
                    issues.Add(new(sourceId, "database.discoveryTruncated", false));
                    break;
                }
                await Add(unit, true);
            }
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Unavailable();
        }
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
            return output switch
            {
                "loaded" when load.ExitCode == 0 => DatabaseServiceState.Stopped,
                "not-found" => DatabaseServiceState.Unknown,
                _ => DatabaseServiceState.Unavailable
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return DatabaseServiceState.Unavailable;
        }
    }
}
