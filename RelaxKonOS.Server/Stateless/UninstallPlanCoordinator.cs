using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.ServerModule.Git.Contracts;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.TaskOrchestration;

namespace RelaxKonOS.Server.Stateless;

public sealed record UninstallExecutorDescriptor(
    string ExecutorId,
    string ServiceName,
    string Owner,
    bool DependsOnPlatformBinaries,
    IReadOnlyList<string> Dependents);

public sealed record UninstallComponentDescriptor(
    string ComponentId,
    string DisplayName,
    string DataDirectory,
    string Owner,
    bool OwnershipVerified,
    bool InstallReceiptVerified,
    bool StateReadable,
    bool EncryptionKeyPlatformExclusive,
    IReadOnlyList<string> SharedDependents);

public sealed record UninstallBusinessDataDescriptor(
    string DataId,
    string Path,
    string Owner,
    string ExpectedRevision,
    string CurrentRevision,
    bool EncryptionKeyPlatformExclusive,
    bool PriorCleanupReceiptComplete,
    IReadOnlyList<string> ActiveSharedReferences);

public sealed record UninstallRetainedTaskDescriptor(
    string TaskId,
    string ExecutorId,
    bool DependsOnPlatformBinaries,
    bool DependsOnPlatformHelperOrEnv,
    bool HasIndependentExecutor,
    bool SecurityConstraintEnforced);

public sealed record UninstallHostInventory(
    string HostRevision,
    bool IsWindows,
    string PlatformInstallRoot,
    string PlatformDataRoot,
    IReadOnlyList<UninstallExecutorDescriptor> IndependentExecutors,
    IReadOnlyList<UninstallComponentDescriptor> Components,
    IReadOnlyList<UninstallBusinessDataDescriptor> BusinessData,
    IReadOnlyList<UninstallRetainedTaskDescriptor> ContinuousTasks,
    IReadOnlyList<string> UnresolvedTransactionIds);

public interface IUninstallExecutionDriver
{
    // Set before sending irreversible approval, even if the reply never arrives.
    bool PlatformDataDeletionAuthorized { get; }
    Task<(bool Succeeded, string? ErrorCode, string? Message)> FreezeConflictingWritesAsync(string planId, CancellationToken cancellationToken);
    // Compare against the authorized local plan and its latest durable receipt under the write freeze.
    // Matching public IDs alone cannot prove approval or the outcome of a destructive step.
    Task<bool> VerifyExecutionEvidenceAsync(DecoupledUninstallPlan plan, UninstallExecutionReceipt? priorReceipt, CancellationToken cancellationToken);
    Task<string> ReadCurrentHostRevisionAsync(CancellationToken cancellationToken);
    Task<(bool Succeeded, string? ErrorCode, string? Message)> VerifyRetainedIndependenceAsync(DecoupledUninstallPlan plan, CancellationToken cancellationToken);
    Task<(bool Succeeded, string? ErrorCode, string? Message)> RemoveComponentAsync(string componentId, CancellationToken cancellationToken);
    Task<(bool Succeeded, string? ErrorCode, string? Message)> VerifyComponentReceiptAsync(string componentId, CancellationToken cancellationToken);
    Task<(bool Succeeded, string? ErrorCode, string? Message)> DestroyBusinessDataAsync(string dataId, CancellationToken cancellationToken);
    Task<(bool Succeeded, string? ErrorCode, string? Message)> RemoveIndependentExecutorAsync(string executorId, CancellationToken cancellationToken);
    Task<(bool Succeeded, string? ErrorCode, string? Message)> RemovePlatformBinariesAsync(CancellationToken cancellationToken);
    Task<(bool Succeeded, string? ErrorCode, string? Message)> CleanPlatformDataAsync(CancellationToken cancellationToken);
}

/// <summary>
/// P5 decoupled uninstall planner and fail-stop executor implementing Design.md Section 5.1.
/// Platform binaries, platform data, independent executors, third-party components, and business data
/// are selected independently; deleting platform data never implicitly selects any component.
/// </summary>
public sealed class UninstallPlanCoordinator
{
    private readonly Func<DateTimeOffset> _clock;

    public UninstallPlanCoordinator(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    // Only ReviewPlatformPurge constructs these resource IDs. Never serialize the
    // general plan, whose reasons and resource paths may disclose host details.
    internal static (int ExitCode, string Message) CheckPlatformPurge(string dataDirectory)
    {
        var plan = ReviewPlatformPurge(dataDirectory);
        if (plan.CanExecute) return (0, "purge-check-ok");
        var reasons = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var blocker in plan.Blockers)
        {
            var kind = blocker.Code switch
            {
                "uninstall.blocked.unresolved_transaction" => "unresolved",
                "uninstall.blocked.nested_retained_directory" => "retained",
                _ => null,
            };
            if (kind is null || blocker.ResourceId.Length is < 1 or > 64 ||
                blocker.ResourceId.Any(c => !char.IsAsciiLetterLower(c) && c != '.' && c != '-'))
                reasons.Add("unresolved=platform.review");
            else
                reasons.Add($"{kind}={blocker.ResourceId}");
        }
        return (66, "purge-blocked " + string.Join(' ', reasons));
    }

    // The CLI receives the Server directory. Installers purge its parent, including
    // both possible sibling Compose locations. This plan cannot authorize execution.
    internal static DecoupledUninstallPlan ReviewPlatformPurge(string dataDirectory) =>
        ReviewPlatformPurge(dataDirectory, out _);

    internal static DecoupledUninstallPlan ReviewPlatformPurge(string dataDirectory, out string surroundingRevision)
    {
        var unresolved = new List<string>();
        var retained = new List<UninstallBusinessDataDescriptor>();
        string? rootStamp = null;
        var platformRoot = dataDirectory;
        var tailscale = new Dictionary<string, string?>();
        var compose = new Dictionary<string, ComposeInspection>();
        var customCompose = new List<RegisteredComposeInspection>();
        var materials = new List<DeploymentStorageRoots.Snapshot>();
        var deployments = new List<DeploymentStorageRoots.Snapshot>();
        var tunnels = new List<DeploymentStorageRoots.Snapshot>();
        var nginx = new List<DeploymentStorageRoots.Snapshot>();
        string? personalNginx = null;
        var gitBuilds = new List<GitBuildInspection>();
        ProxyPurgeEvidence? proxy = null;
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var contents = new Dictionary<string, LedgerContent>(StringComparer.Ordinal);
        var inspecting = "platform.path";
        try
        {
            var pinned = new PinnedDirectoryReader([dataDirectory]);
            rootStamp = pinned.IdentifyDirectory(dataDirectory);
            platformRoot = Path.GetDirectoryName(dataDirectory)!;
            var parent = new PinnedDirectoryReader([platformRoot]);
            if (parent.IdentifyDirectory(dataDirectory) != rootStamp) throw new IOException();
            // The pre-validation read and the validated ledger must agree on presence
            // as well as bytes. Missing ledgers may not appear during inspection.
            void Capture(string path, long limit = long.MaxValue, bool required = false, bool allowWriters = false)
            {
                var stamp = required ? pinned.IdentifySharedFile(path) : OptionalFile(pinned, path);
                if (stamp != null) contents.Add(path, new(pinned.Digest(path, stamp, limit, allowWriters), limit, allowWriters));
                files[path] = stamp;
            }

            void CaptureDatabase(string path, bool required)
            {
                Capture(path, required: required, allowWriters: true);
                Capture(path + "-wal", allowWriters: true);
                Capture(path + "-journal", allowWriters: true);
                // The shared index contains mutable reader slots.
                files[path + "-shm"] = OptionalFile(pinned, path + "-shm");
            }

            // After a clean shutdown, even a read-only SQLite open can create an
            // empty WAL and its index. Keep the same revision as a subsequent
            // inspection of that pair. Never adopt frames or a new rollback log.
            bool BindColdWal(string path)
            {
                var wal = path + "-wal";
                var shm = path + "-shm";
                if (files[path] == null || files[wal] != null || files[shm] != null || files[path + "-journal"] != null ||
                    OptionalFile(pinned, wal) is not { } newWal || OptionalFile(pinned, shm) is not { } newShm)
                    return false;
                contents.Add(wal, new(pinned.Digest(wal, newWal, 0, true), long.MaxValue, true));
                files[wal] = newWal;
                files[shm] = newShm;
                return true;
            }

            inspecting = "platform.database";
            var db = Path.Combine(dataDirectory, "relaxkonos.db");
            CaptureDatabase(db, required: true);
            var database = PurgeSafety.InspectDatabase(dataDirectory);
            if (database.Settled && BindColdWal(db) &&
                (pinned.IdentifySharedFile(db) != files[db] || PurgeSafety.InspectDatabase(dataDirectory) != database))
                throw new IOException();
            if (!database.Settled) unresolved.Add(inspecting);
            if (database.CertificateState) Retain("certificates.metadata", db);
            if (database.Subscriptions) Retain("proxy.subscriptions", db, "relaxkonos.proxy");
            if (database.ProxyProfiles) Retain("proxy.profiles", db, "relaxkonos.proxy");
            if (database.Tunnels) Retain("tunnels.definitions", db, "relaxkonos.tunnels");
            // Even a released reference can still be the only evidence of
            // ownership, external reuse or drift. An operation receipt does
            // not authorize erasing it or changing the native rule.
            if (database.FirewallResponsibilities) Retain("firewall.responsibilities", db, "relaxkonos.firewall");
            if (database.History) Retain("browser.history", db, "relaxkonos.browser");
            if (database.Bookmarks) Retain("browser.bookmarks", db, "relaxkonos.browser");

            inspecting = "tasks.runs";
            var tasks = Path.Combine(dataDirectory, TaskPlanStore.DatabaseFileName);
            CaptureDatabase(tasks, required: false);
            if (!PurgeSafety.TaskRunsSettled(tasks)) unresolved.Add(inspecting);
            BindColdWal(tasks);

            // The module creates each encrypted journal lazily. A missing directory is
            // normal, but a directory without its journal cannot prove settlement.
            foreach (var login in new[] { false, true })
            {
                inspecting = login ? "tailscale.login" : "tailscale.operations";
                var directory = Path.Combine(dataDirectory, login ? "tailscale-login" : "tailscale-operations");
                var (stamp, _) = InspectDirectory(pinned, directory);
                tailscale.Add(directory, stamp);
                if (stamp == null) continue;
                var journal = Path.Combine(directory, "operations.db");
                CaptureDatabase(journal, required: true);
                if (!PurgeSafety.TailscaleSettled(journal, login)) unresolved.Add(inspecting);
                BindColdWal(journal);
            }

            inspecting = "git.builds";
            gitBuilds.Add(InspectGitBuilds(parent, platformRoot, Path.Combine(Path.GetFileName(dataDirectory), GitBuildOptions.DefaultDirectoryName)));
            if (database.GitBuildRoots is { Length: > 0 } registeredGit)
                foreach (var relative in registeredGit.Split('\n'))
                    gitBuilds.Add(InspectGitBuilds(parent, platformRoot, relative));
            if (gitBuilds.Any(g => g.Pending)) unresolved.Add(inspecting);
            if (gitBuilds.Any(g => g.Credentials)) Retain("git.credentials", platformRoot, "relaxkonos.git");
            if (gitBuilds.Any(g => g.History)) Retain("git.history", platformRoot, "relaxkonos.git");

            inspecting = "platform.modules";
            var modules = Path.Combine(dataDirectory, "module-management");
            var hostLock = Path.Combine(modules, "host.lock");
            files[hostLock] = pinned.IdentifySharedFile(hostLock);
            Capture(Path.Combine(modules, "state.json"), ModuleManagementStore.StateCapacity, required: true);
            Capture(Path.Combine(modules, ModulePackageOperationStore.LedgerName), ModulePackageOperationStore.Limit);
            if (!ModuleManagementStore.ModuleTransactionsSettled(dataDirectory)) unresolved.Add(inspecting);

            // SQLite journals do not contain the deployment, scan or native cleanup checkpoints.
            inspecting = "certificates.operations";
            var operations = Path.Combine(dataDirectory, "certificate-operations.json");
            Capture(operations);
            var renewals = CertificateOperationStore.SettledRenewalsForPurge(operations, out var operationStamp);
            if (files[operations] != operationStamp) unresolved.Add(inspecting);
            if (renewals == null) unresolved.Add(inspecting);
            else
            {
                inspecting = "certificates.scans";
                var scans = Path.Combine(dataDirectory, "certificate-renewal-runs.json");
                Capture(scans);
                if (!CertificateRenewalRunRepository.SettledForPurge(scans, renewals, out var scanStamp))
                    unresolved.Add(inspecting);
                if (files[scans] != scanStamp) unresolved.Add(inspecting);
            }
            inspecting = "webserver.operations";
            var web = Path.Combine(dataDirectory, "webserver-operations.json");
            Capture(web);
            if (!WebServerOperationStore.SettledForPurge(web, out var webStamp)) unresolved.Add(inspecting);
            if (files[web] != webStamp) unresolved.Add(inspecting);

            inspecting = "application-deployments.state";
            foreach (var name in DeploymentStorageRoots.Defaults)
                deployments.Add(DeploymentStorageRoots.Inspect(parent, platformRoot,
                    Path.Combine(Path.GetFileName(dataDirectory), name)));
            if (database.DeploymentRoots is { Length: > 0 } paths)
                foreach (var relative in paths.Split('\n'))
                    deployments.Add(DeploymentStorageRoots.Inspect(parent, platformRoot, relative));
            // A single business-data domain can have several retained directories.
            // Avoid including their configured names in plan diagnostics.
            if (deployments.Any(d => d.Populated)) Retain(inspecting, platformRoot, "relaxkonos.application-deployments");

            // The Windows helper stages packages beside nginx. Linux creates an
            // empty nginx directory at install time and only grants traversal of
            // its parent. Never treat a platform purge as component removal.
            inspecting = "webserver.nginx";
            personalNginx = PersonalNginxStamp(platformRoot);
            nginx.Add(DeploymentStorageRoots.Inspect(parent, platformRoot,
                OperatingSystem.IsWindows() ? "webserver" : Path.Combine("webserver", "nginx")));
            if (database.NginxRoots is { Length: > 0 } registeredNginx)
                foreach (var relative in registeredNginx.Split('\n'))
                    nginx.Add(DeploymentStorageRoots.Inspect(parent, platformRoot, relative));
            if (nginx.Any(d => d.Populated)) Retain(inspecting, platformRoot, "relaxkonos.webservers");

            // FRPC rendered configurations, independent recovery keys and FRPS
            // credentials may survive even after a profile has been removed.
            inspecting = "tunnels.storage";
            var server = Path.GetFileName(dataDirectory);
            foreach (var path in new[] { Path.Combine(server, "tunnels", "frp"),
                Path.Combine(server, "tunnels", "recovery"), Path.Combine(server, "runtimes", "frp", "frps"),
                Path.Combine("privileged-runtimes", "frp"), Path.Combine("runtimes", "frp") })
                tunnels.Add(DeploymentStorageRoots.Inspect(parent, platformRoot, path));
            if (tunnels.Any(d => d.Populated)) Retain(inspecting, platformRoot, "relaxkonos.tunnels");

            inspecting = "proxy.operations";
            proxy = ProxyPurgeEvidence.Inspect(parent, platformRoot);
            if (proxy.Pending) unresolved.Add(inspecting);
            if (proxy.HasInbound) Retain("proxy.inbound", platformRoot, "relaxkonos.proxy-server");
            if (proxy.HasConfiguration) Retain("proxy.configuration", platformRoot, "relaxkonos.proxy");

            inspecting = "certificates.material";
            materials.Add(DeploymentStorageRoots.Inspect(parent, platformRoot, Path.Combine(server, "managed-certificates")));
            if (database.CertificateRoots is { Length: > 0 } certificateRoots)
                foreach (var relative in certificateRoots.Split('\n'))
                    materials.Add(DeploymentStorageRoots.Inspect(parent, platformRoot, relative));
            if (materials.Any(d => d.Populated)) Retain(inspecting, platformRoot);

            foreach (var name in new[] { "docker-compose", "compose" })
            {
                inspecting = "docker." + name;
                var path = Path.Combine(platformRoot, name);
                var snapshot = InspectCompose(parent, path);
                compose.Add(path, snapshot);
                if (!snapshot.Settled) unresolved.Add(inspecting);
                if (snapshot.HasSources) Retain(inspecting + ".sources", path, "relaxkonos.docker");
            }

            inspecting = "docker.custom-compose";
            if (database.ComposeRoots is { Length: > 0 } registered)
            {
                foreach (var relative in registered.Split('\n'))
                    customCompose.Add(InspectRegisteredCompose(parent, platformRoot, relative));
                if (customCompose.Any(c => c.State is { Settled: false })) unresolved.Add(inspecting);
                if (customCompose.Any(c => c.State is { HasSources: true }))
                    Retain(inspecting + ".sources", platformRoot, "relaxkonos.docker");
            }

            inspecting = "tasks.runs";
            if (!unresolved.Contains(inspecting) && !PurgeSafety.TaskRunsSettled(tasks)) unresolved.Add(inspecting);
            inspecting = "platform.path";
            foreach (var (directory, stamp) in tailscale)
                if (InspectDirectory(pinned, directory).Stamp != stamp) unresolved.Add(inspecting);
            foreach (var (path, stamp) in files)
            {
                if ((stamp != null ? pinned.IdentifySharedFile(path) != stamp : OptionalFile(pinned, path) != null) ||
                    (contents.TryGetValue(path, out var digest) && (stamp == null || pinned.Digest(path, stamp, digest.Limit, digest.AllowWriters) != digest.Hash)))
                {
                    unresolved.Add(inspecting);
                    break;
                }
            }
            if (parent.IdentifyDirectory(dataDirectory) != rootStamp) unresolved.Add(inspecting);
            inspecting = "git.builds";
            if (gitBuilds.Any(g => g != InspectGitBuilds(parent, platformRoot, g.Root.RelativePath)))
                unresolved.Add(inspecting);
            inspecting = "certificates.material";
            if (materials.Any(d => d != DeploymentStorageRoots.Inspect(parent, platformRoot, d.RelativePath)))
                unresolved.Add(inspecting);
            inspecting = "proxy.operations";
            if (proxy != ProxyPurgeEvidence.Inspect(parent, platformRoot)) unresolved.Add(inspecting);
            inspecting = "tunnels.storage";
            if (tunnels.Any(d => d != DeploymentStorageRoots.Inspect(parent, platformRoot, d.RelativePath)))
                unresolved.Add(inspecting);
            inspecting = "webserver.nginx";
            if (personalNginx != PersonalNginxStamp(platformRoot) ||
                nginx.Any(d => d != DeploymentStorageRoots.Inspect(parent, platformRoot, d.RelativePath)))
                unresolved.Add(inspecting);
            inspecting = "application-deployments.state";
            if (deployments.Any(d => d != DeploymentStorageRoots.Inspect(parent, platformRoot, d.RelativePath)))
                unresolved.Add(inspecting);
            inspecting = "docker.custom-compose";
            if (customCompose.Any(c => c != InspectRegisteredCompose(parent, platformRoot, c.Root.RelativePath)))
                unresolved.Add(inspecting);
            inspecting = "platform.path";
            foreach (var (path, snapshot) in compose)
                if (snapshot != InspectCompose(parent, path)) unresolved.Add("docker." + Path.GetFileName(path));
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidDataException or ArgumentException
            or PlatformNotSupportedException or System.Text.Json.JsonException)
        {
            unresolved.Add(inspecting);
        }

        // A reviewed record write can change only the primary SQLite database
        // and its sidecars. Keep its file identity and every other captured fact
        // across the transition to the post-removal purge baseline.
        var main = Path.Combine(dataDirectory, "relaxkonos.db");
        bool Sidecar(string file) => file == main + "-wal" || file == main + "-shm" || file == main + "-journal";
        surroundingRevision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
            {
                dataDirectory, rootStamp, files = files.Where(p => !Sidecar(p.Key)),
                contents = contents.Where(p => p.Key != main && !Sidecar(p.Key)), tailscale, compose, customCompose,
                materials, deployments, tunnels, nginx, personalNginx, gitBuilds, proxy, unresolved,
                retained = retained.Select(r => r.DataId).Where(key => key is not ("browser.bookmarks" or "browser.history" or "proxy.profiles" or "proxy.subscriptions" or "tunnels.definitions"))
            })));
        var facts = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            dataDirectory, rootStamp, files, contents, tailscale, compose, customCompose, materials,
            deployments, tunnels, nginx, personalNginx, gitBuilds, proxy, unresolved, retained = retained.Select(r => r.DataId)
        });
        var revision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(facts));
        return new UninstallPlanCoordinator().BuildPlan(
            new(false, true, [], [], [], []),
            new(revision, OperatingSystem.IsWindows(), AppContext.BaseDirectory, platformRoot,
                [], [], retained, [], unresolved));

        static string? OptionalFile(PinnedDirectoryReader reader, string path)
        {
            try { _ = File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            return reader.IdentifySharedFile(path);
        }

        // This inspection grants no authority to destroy the discovered item.
        void Retain(string id, string path, string owner = "relaxkonos.certificates") =>
            retained.Add(new(id, path, owner, "", "", false, false, []));
    }

    // A personal Helper stores the removal intent outside the platform data tree.
    // Losing the original database would break both the owner binding and receipt.
    // The Helper itself can disappear between reviews, so a missing webserver
    // directory has no stamp. Never bind the removable service payload instead.
    private static string? PersonalNginxStamp(string platformRoot)
    {
        if (!OperatingSystem.IsWindows() ||
            !string.Equals(platformRoot, PersonalNginxRetention.DataRoot, StringComparison.OrdinalIgnoreCase))
            return null;
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return InspectNginxJournal(programs, Path.GetRelativePath(programs, PersonalNginxRetention.Parent));
    }

    internal static string? InspectNginxJournal(string programs, string relative)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var reader = new PinnedDirectoryReader([programs]);
        var snapshot = DeploymentStorageRoots.Inspect(reader, programs, relative);
        var directory = Path.Combine(programs, relative);
        if (snapshot.LastDirectory != directory) return null;
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith(NginxRetainedTree.JournalPrefix, StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith(".removing-", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unresolved personal Nginx removal.");
        }
        if (reader.IdentifyDirectory(directory) != snapshot.Stamp) throw new IOException();
        return snapshot.Stamp;
    }

    private sealed record LedgerContent(string Hash, long Limit, bool AllowWriters);

    private sealed record GitBuildInspection(DeploymentStorageRoots.Snapshot Root, string? Stamp = null,
        string? Digest = null, bool Pending = false, bool Credentials = false, bool History = false);

    // Never activate Git or reconcile interrupted builds during an offline inspection.
    // Bind the exact bytes parsed, including credentials and receipts, to both review revisions.
    private static GitBuildInspection InspectGitBuilds(PinnedDirectoryReader parent, string platformRoot, string relative)
    {
        var root = DeploymentStorageRoots.Inspect(parent, platformRoot, relative);
        if (!root.Populated) return new(root);
        var directory = Path.Combine(platformRoot, relative);
        var file = Path.Combine(directory, "builds.json");
        // A leftover temporary write or an unknown sibling cannot prove a settled ledger.
        if (Directory.EnumerateFileSystemEntries(directory).Take(2).ToArray() is not [var entry] || entry != file)
            throw new InvalidDataException();
        var pinned = parent.ReadPinned(file, GitBuildLedger.MaximumLedgerBytes);
        var ledger = GitBuildLedger.ParseLedger(pinned.Bytes);
        if (parent.IdentifyDirectory(directory) != root.Stamp || parent.Identify(file) != pinned.PathStamp)
            throw new IOException();
        var pending = ledger.Builds.Any(GitBuildLedger.IsUnsettled);
        return new(root, pinned.PathStamp, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pinned.Bytes.Span)),
            pending, ledger.Credentials.Length != 0, ledger.Builds.Any(b => !GitBuildLedger.IsUnsettled(b)));
    }

    private sealed record ComposeInspection(string? Root, string? Ledger, string? Managed, string? Preview,
        bool HasSources, bool Settled);

    private sealed record RegisteredComposeInspection(DeploymentStorageRoots.Snapshot Root, ComposeInspection? State);

    private static RegisteredComposeInspection InspectRegisteredCompose(PinnedDirectoryReader parent, string platformRoot, string relative)
    {
        // Bind the last existing ancestor even if the configured directory was never created.
        var root = DeploymentStorageRoots.Inspect(parent, platformRoot, relative);
        var path = Path.Combine(platformRoot, relative);
        if (root.LastDirectory != path) return new(root, null);
        var snapshot = InspectCompose(parent, path);
        if (snapshot.Root != root.Stamp) throw new IOException();
        return new(root, snapshot);
    }

    private static ComposeInspection InspectCompose(PinnedDirectoryReader parent, string path)
    {
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return new(null, null, null, null, false, true); }
        var root = parent.IdentifyDirectory(path);
        var sources = false;
        var settled = true;
        string? ledger = null, managed = null, preview = null;
        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            switch (Path.GetFileName(entry))
            {
                case DockerComposePaths.LedgerName:
                    settled = DockerStackOperationStore.SettledForPurge(entry, out ledger);
                    if (ledger == null) throw new IOException();
                    ledger += ":" + parent.Digest(entry, ledger);
                    break;
                case "managed" or "preview":
                    var (stamp, populated) = InspectDirectory(parent, entry);
                    if (stamp == null) throw new IOException();
                    if (Path.GetFileName(entry) == "managed") managed = stamp;
                    else preview = stamp;
                    sources |= populated;
                    break;
                default:
                    sources = true;
                    break;
            }
        }
        if (parent.IdentifyDirectory(path) != root) throw new IOException();
        return new(root, ledger, managed, preview, sources, settled);
    }

    private static (string? Stamp, bool HasData) InspectDirectory(PinnedDirectoryReader reader, string path)
    {
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return (null, false); }
        var stamp = reader.IdentifyDirectory(path);
        var populated = Directory.EnumerateFileSystemEntries(path).Any();
        if (reader.IdentifyDirectory(path) != stamp) throw new IOException();
        return (stamp, populated);
    }

    private static UninstallBlocker[] TransactionBlockers(IEnumerable<string> ids) =>
        ids.Select(id => new UninstallBlocker(
            Code: "uninstall.blocked.unresolved_transaction",
            Category: UninstallBlockerCategory.PlatformDataSafety,
            ResourceId: id,
            Reason: $"Platform transaction state '{id}' is pending or unverified.",
            Remediation: "Reconcile, complete, or roll back pending transactions before clearing platform data.")).ToArray();

    public DecoupledUninstallPlan BuildPlan(
        DecoupledUninstallSelection selection,
        UninstallHostInventory inventory) => BuildPlan(selection, inventory, null);

    internal DecoupledUninstallPlan BuildPlan(
        DecoupledUninstallSelection selection, UninstallHostInventory inventory, OfflineBusinessRemoval? records)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(inventory);

        // Keep exactly the reviewed targets even if the caller reuses its UI lists.
        selection = selection with
        {
            RemoveIndependentExecutors = Array.AsReadOnly(selection.RemoveIndependentExecutors.ToArray()),
            RemoveComponents = Array.AsReadOnly(selection.RemoveComponents.ToArray()),
            DestroyBusinessDataIds = Array.AsReadOnly(selection.DestroyBusinessDataIds.ToArray()),
            ConfirmedBusinessDataIds = Array.AsReadOnly(selection.ConfirmedBusinessDataIds.ToArray())
        };

        var selectedExecutors = new HashSet<string>(selection.RemoveIndependentExecutors, StringComparer.Ordinal);
        var selectedComponents = new HashSet<string>(selection.RemoveComponents, StringComparer.Ordinal);
        var selectedBusinessData = new HashSet<string>(selection.DestroyBusinessDataIds, StringComparer.Ordinal);
        var confirmedBusinessData = new HashSet<string>(selection.ConfirmedBusinessDataIds, StringComparer.Ordinal);

        var resources = new List<UninstallPlanResource>();
        var blockers = new List<UninstallBlocker>();
        var taskDispositions = new List<UninstallTaskDispositionEntry>();

        var executorIds = inventory.IndependentExecutors.Select(e => e.ExecutorId).ToHashSet(StringComparer.Ordinal);
        var componentIds = inventory.Components.Select(c => c.ComponentId).ToHashSet(StringComparer.Ordinal);
        var dataIds = inventory.BusinessData.Select(d => d.DataId).ToHashSet(StringComparer.Ordinal);
        var taskIds = inventory.ContinuousTasks.Select(t => t.TaskId).ToHashSet(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(inventory.HostRevision) ||
            executorIds.Count != inventory.IndependentExecutors.Count || taskIds.Count != inventory.ContinuousTasks.Count ||
            componentIds.Count != inventory.Components.Count || dataIds.Count != inventory.BusinessData.Count ||
            executorIds.Concat(componentIds).Concat(dataIds).Concat(taskIds).Any(string.IsNullOrWhiteSpace))
            blockers.Add(new("uninstall.blocked.inventory_incomplete", UninstallBlockerCategory.PlatformDataSafety,
                "inventory", "The host revision or resource identities are missing or ambiguous.",
                "Refresh the authoritative inventory before selecting targets."));
        foreach (var id in selectedExecutors.Where(id => !executorIds.Contains(id)))
            blockers.Add(new("uninstall.blocked.executor_unknown", UninstallBlockerCategory.PlatformBinaryDependency,
                id, "The selected executor is not in this inventory.", "Refresh the inventory and review the executor."));

        if (new[] { selection.RemoveIndependentExecutors, selection.RemoveComponents,
                    selection.DestroyBusinessDataIds, selection.ConfirmedBusinessDataIds }
            .Any(ids => ids.Any(string.IsNullOrWhiteSpace) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count) ||
            !confirmedBusinessData.IsSubsetOf(selectedBusinessData))
            blockers.Add(new("uninstall.blocked.invalid_selection", UninstallBlockerCategory.PlatformDataSafety,
                "selection", "The selection contains duplicate, empty or unrelated targets.",
                "Select and confirm each target exactly once."));

        // 1. Evaluate continuous tasks and platform binary dependencies.
        foreach (var task in inventory.ContinuousTasks)
        {
            var executorRemoved = selectedExecutors.Contains(task.ExecutorId);
            var blockedByPlatform = selection.RemovePlatformBinaries &&
                (task.DependsOnPlatformBinaries || task.DependsOnPlatformHelperOrEnv ||
                 !task.HasIndependentExecutor || !executorIds.Contains(task.ExecutorId));

            if (blockedByPlatform)
            {
                blockers.Add(new UninstallBlocker(
                    Code: "uninstall.blocked.retained_task_depends_on_platform",
                    Category: UninstallBlockerCategory.PlatformBinaryDependency,
                    ResourceId: task.TaskId,
                    Reason: $"Retained continuous task '{task.TaskId}' does not have a verified executor independent of the platform.",
                    Remediation: "Hand off the task to an independent executor or revoke/pause its schedule before removing platform binaries."));
                taskDispositions.Add(new UninstallTaskDispositionEntry(
                    task.TaskId, task.ExecutorId, TaskHandoffDisposition.Blocked,
                    "Task independence has not been established."));
            }
            else if (executorRemoved && task.SecurityConstraintEnforced)
            {
                blockers.Add(new UninstallBlocker(
                    Code: "uninstall.blocked.retained_task_depends_on_platform",
                    Category: UninstallBlockerCategory.PlatformBinaryDependency,
                    ResourceId: task.TaskId,
                    Reason: $"Security-enforced task '{task.TaskId}' cannot lose its executor '{task.ExecutorId}' without prior revocation or handoff.",
                    Remediation: "Keep the independent executor or revoke the bounded grant before uninstalling it."));
                taskDispositions.Add(new UninstallTaskDispositionEntry(
                    task.TaskId, task.ExecutorId, TaskHandoffDisposition.Blocked,
                    "Security-enforced task requires an active executor."));
            }
            else if (executorRemoved)
            {
                taskDispositions.Add(new UninstallTaskDispositionEntry(
                    task.TaskId, task.ExecutorId, TaskHandoffDisposition.ConfirmedPaused,
                    $"Executor '{task.ExecutorId}' was explicitly selected for removal."));
            }
            else
            {
                taskDispositions.Add(new UninstallTaskDispositionEntry(
                    task.TaskId, task.ExecutorId, TaskHandoffDisposition.Continue,
                    "Task runs independently of removed platform binaries."));
            }
        }

        var protectedPaths = inventory.Components.Select(c => (Id: c.ComponentId, Path: c.DataDirectory))
            .Concat(inventory.BusinessData.Where(d => !selectedBusinessData.Contains(d.DataId))
                .Select(d => (Id: d.DataId, Path: d.Path))).ToArray();

        // 2. Platform binaries resource entry.
        var platformDependents = inventory.ContinuousTasks
            .Where(t => t.DependsOnPlatformBinaries || t.DependsOnPlatformHelperOrEnv)
            .Select(t => t.TaskId)
            .Concat(inventory.IndependentExecutors
                .Where(e => !selectedExecutors.Contains(e.ExecutorId) && e.DependsOnPlatformBinaries)
                .Select(e => e.ExecutorId))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (selection.RemovePlatformBinaries)
        {
            foreach (var item in protectedPaths.Append((Id: "platform.data", Path: inventory.PlatformDataRoot)))
            {
                if (MayOverlap(item.Path, inventory.PlatformInstallRoot, inventory.IsWindows))
                    blockers.Add(new("uninstall.blocked.nested_retained_directory", UninstallBlockerCategory.PlatformBinaryDependency,
                        item.Id, "The program tree cannot be separated from a data directory.",
                        "Verify distinct canonical roots before removing platform binaries."));
            }
            foreach (var executor in inventory.IndependentExecutors.Where(e => !selectedExecutors.Contains(e.ExecutorId) && e.DependsOnPlatformBinaries))
            {
                blockers.Add(new UninstallBlocker(
                    Code: "uninstall.blocked.retained_task_depends_on_platform",
                    Category: UninstallBlockerCategory.PlatformBinaryDependency,
                    ResourceId: executor.ExecutorId,
                    Reason: $"Retained independent executor '{executor.ExecutorId}' still depends on platform binaries or working directory.",
                    Remediation: "Decouple the executor from platform binaries or explicitly select it for removal."));
            }
        }

        resources.Add(new UninstallPlanResource(
            ResourceId: "platform.binaries",
            Scope: UninstallResourceScope.PlatformBinary,
            PathOrServiceName: inventory.PlatformInstallRoot,
            Owner: "relaxkonos-platform",
            Dependents: platformDependents,
            Action: selection.RemovePlatformBinaries
                ? (blockers.Any(b => b.Category == UninstallBlockerCategory.PlatformBinaryDependency) ? UninstallResourceAction.Blocked : UninstallResourceAction.StopAndRemove)
                : UninstallResourceAction.Keep,
            DowntimeImpact: selection.RemovePlatformBinaries ? "Control plane unavailable; independent components keep running." : "None",
            RecoveryMethod: "Reinstall RelaxKonOS binaries against retained data or clean host.",
            IrreversibleConsequences: "None when platform data and independent components are retained."));

        // 3. Independent executors (e.g., Guardian Agent).
        foreach (var executor in inventory.IndependentExecutors)
        {
            var removing = selectedExecutors.Contains(executor.ExecutorId);
            resources.Add(new UninstallPlanResource(
                ResourceId: $"executor.{executor.ExecutorId}",
                Scope: UninstallResourceScope.IndependentExecutor,
                PathOrServiceName: executor.ServiceName,
                Owner: executor.Owner,
                Dependents: executor.Dependents,
                Action: removing ? UninstallResourceAction.StopAndRemove : UninstallResourceAction.Keep,
                DowntimeImpact: removing ? $"Independent executor '{executor.ServiceName}' will stop." : "None",
                RecoveryMethod: "Re-register independent executor service.",
                IrreversibleConsequences: removing ? "Scheduled tasks assigned solely to this executor stop running." : "None"));
        }

        // 4. Platform data safety guards (when RemovePlatformData == true).
        if (selection.RemovePlatformData)
        {
            blockers.AddRange(TransactionBlockers(inventory.UnresolvedTransactionIds));
            if (!Canonical(inventory.PlatformDataRoot, inventory.IsWindows) &&
                !inventory.UnresolvedTransactionIds.Contains("platform.path", StringComparer.Ordinal))
                blockers.AddRange(TransactionBlockers(["platform.path"]));

            foreach (var component in inventory.Components)
            {
                // RemoveComponentPreserveData never authorizes destruction of its data or keys.
                if (component.EncryptionKeyPlatformExclusive)
                {
                    blockers.Add(new UninstallBlocker(
                        Code: "uninstall.blocked.platform_exclusive_key",
                        Category: UninstallBlockerCategory.PlatformDataSafety,
                        ResourceId: component.ComponentId,
                        Reason: $"Preserved data for component '{component.ComponentId}' relies on encryption keys exclusively held by the platform.",
                        Remediation: "Export component-level encryption keys out of platform data before clearing platform data."));
                }

                if (MayOverlap(component.DataDirectory, inventory.PlatformDataRoot, inventory.IsWindows))
                {
                    blockers.Add(new UninstallBlocker(
                        Code: "uninstall.blocked.nested_retained_directory",
                        Category: UninstallBlockerCategory.PlatformDataSafety,
                        ResourceId: component.ComponentId,
                        Reason: $"Data directory '{component.DataDirectory}' for '{component.ComponentId}' cannot be separated from cleanup root '{inventory.PlatformDataRoot}'.",
                        Remediation: "Migrate the retained component directory outside the platform data root before clearing platform data."));
                }
            }

            foreach (var data in inventory.BusinessData)
            {
                if (selectedBusinessData.Contains(data.DataId))
                {
                    continue;
                }

                if (data.EncryptionKeyPlatformExclusive)
                {
                    blockers.Add(new UninstallBlocker(
                        Code: "uninstall.blocked.platform_exclusive_key",
                        Category: UninstallBlockerCategory.PlatformDataSafety,
                        ResourceId: data.DataId,
                        Reason: $"Retained business data '{data.DataId}' relies on encryption keys exclusively held by the platform.",
                        Remediation: "Export the business protection key before clearing platform data."));
                }

                if (MayOverlap(data.Path, inventory.PlatformDataRoot, inventory.IsWindows))
                {
                    blockers.Add(new UninstallBlocker(
                        Code: "uninstall.blocked.nested_retained_directory",
                        Category: UninstallBlockerCategory.PlatformDataSafety,
                        ResourceId: data.DataId,
                        Reason: $"Retained business data '{data.DataId}' at '{data.Path}' cannot be separated from cleanup root '{inventory.PlatformDataRoot}'.",
                        Remediation: "Relocate retained business data outside the platform data root before clearing platform data."));
                }
            }
        }

        resources.Add(new UninstallPlanResource(
            ResourceId: "platform.data",
            Scope: UninstallResourceScope.PlatformData,
            PathOrServiceName: inventory.PlatformDataRoot,
            Owner: "relaxkonos-platform",
            Dependents: inventory.UnresolvedTransactionIds,
            Action: selection.RemovePlatformData
                ? (blockers.Any(b => b.Category == UninstallBlockerCategory.PlatformDataSafety) ? UninstallResourceAction.Blocked : UninstallResourceAction.DestroyData)
                : UninstallResourceAction.Keep,
            DowntimeImpact: selection.RemovePlatformData ? "Platform identity, sessions, history, and preferences will be removed; retained components stay unaffected." : "None",
            RecoveryMethod: "Fresh reinstall with read-only native discovery and re-authorization.",
            IrreversibleConsequences: selection.RemovePlatformData
                ? "Platform identity keys, sessions, operation history, and UI preferences are permanently deleted."
                : "None"));

        // 5. Third-party components (strictly explicit — never implicitly selected!).
        foreach (var unknownId in selectedComponents.Where(id => !componentIds.Contains(id)))
        {
            blockers.Add(new UninstallBlocker(
                Code: "uninstall.blocked.component_unknown_origin",
                Category: UninstallBlockerCategory.ComponentSafety,
                ResourceId: unknownId,
                Reason: $"Requested component '{unknownId}' has unknown identity or no verified installation record.",
                Remediation: "Verify component installation provenance before attempting removal."));
        }

        foreach (var component in inventory.Components)
        {
            var removing = selectedComponents.Contains(component.ComponentId);
            var componentBlocked = false;

            if (removing)
            {
                if (!component.StateReadable)
                {
                    componentBlocked = true;
                    blockers.Add(new UninstallBlocker(
                        Code: "uninstall.blocked.component_state_unreadable",
                        Category: UninstallBlockerCategory.ComponentSafety,
                        ResourceId: component.ComponentId,
                        Reason: $"Cannot read authoritative state or authorization scope for component '{component.ComponentId}'.",
                        Remediation: "Restore read access to component metadata before uninstalling."));
                }

                if (!component.OwnershipVerified || !component.InstallReceiptVerified)
                {
                    componentBlocked = true;
                    blockers.Add(new UninstallBlocker(
                        Code: "uninstall.blocked.component_unknown_origin",
                        Category: UninstallBlockerCategory.ComponentSafety,
                        ResourceId: component.ComponentId,
                        Reason: $"Component '{component.ComponentId}' lacks verified platform ownership or install receipt.",
                        Remediation: "Uninstall externally managed software with native host tools."));
                }

                // A dependent scheduled later still needs this component if its own removal fails.
                var preceding = selection.RemoveComponents.TakeWhile(id => id != component.ComponentId)
                    .ToHashSet(StringComparer.Ordinal);
                var unhandledDependents = component.SharedDependents
                    .Where(dep => !preceding.Contains(dep))
                    .ToArray();
                if (unhandledDependents.Length > 0)
                {
                    componentBlocked = true;
                    blockers.Add(new UninstallBlocker(
                        Code: "uninstall.blocked.component_shared_dependent",
                        Category: UninstallBlockerCategory.ComponentSafety,
                        ResourceId: component.ComponentId,
                        Reason: $"Component '{component.ComponentId}' still has unhandled shared dependents: {string.Join(", ", unhandledDependents)}.",
                        Remediation: "Detach shared dependents or select them for removal ahead of this component."));
                }
            }

            resources.Add(new UninstallPlanResource(
                ResourceId: $"component.{component.ComponentId}",
                Scope: UninstallResourceScope.ThirdPartyComponent,
                PathOrServiceName: component.DataDirectory,
                Owner: component.Owner,
                Dependents: component.SharedDependents,
                Action: !removing
                    ? UninstallResourceAction.Keep
                    : componentBlocked
                        ? UninstallResourceAction.Blocked
                        : UninstallResourceAction.RemoveComponentPreserveData,
                DowntimeImpact: removing ? $"Component '{component.DisplayName}' service stops; its business data is preserved by default." : "None",
                RecoveryMethod: "Reinstall component and re-attach preserved business data.",
                IrreversibleConsequences: removing ? "Component runtime binaries and platform integration are removed; business data remains intact." : "None"));
        }

        // 6. Business data destruction (strictly explicit + per-item confirmation).
        foreach (var unknownDataId in selectedBusinessData.Where(id => !dataIds.Contains(id)))
        {
            blockers.Add(new UninstallBlocker(
                Code: "uninstall.blocked.business_data_target_drift",
                Category: UninstallBlockerCategory.BusinessDataSafety,
                ResourceId: unknownDataId,
                Reason: $"Business data target '{unknownDataId}' was not found in current inventory.",
                Remediation: "Refresh inventory and re-confirm exact business data targets."));
        }

        foreach (var data in inventory.BusinessData)
        {
            var destroying = selectedBusinessData.Contains(data.DataId);
            var dataBlocked = false;

            if (destroying)
            {
                if (!Canonical(data.Path, inventory.IsWindows) || !Canonical(inventory.PlatformDataRoot, inventory.IsWindows) ||
                    protectedPaths.Any(item => MayOverlap(item.Path, data.Path, inventory.IsWindows)) ||
                    inventory.BusinessData.Any(other => other.DataId != data.DataId && selectedBusinessData.Contains(other.DataId) &&
                        MayOverlap(other.Path, data.Path, inventory.IsWindows) && records?.DisjointRows(other, data) != true) ||
                    IsNestedUnderRoot(inventory.PlatformDataRoot, data.Path, inventory.IsWindows) ||
                    MayOverlap(inventory.PlatformInstallRoot, data.Path, inventory.IsWindows))
                {
                    dataBlocked = true;
                    blockers.Add(new("uninstall.blocked.business_data_target_drift", UninstallBlockerCategory.BusinessDataSafety,
                        data.DataId, "The data target cannot be isolated from another resource.",
                        "Verify a distinct canonical path and review all affected data before destruction."));
                }
                if (!confirmedBusinessData.Contains(data.DataId))
                {
                    dataBlocked = true;
                    blockers.Add(new UninstallBlocker(
                        Code: "uninstall.blocked.business_data_unconfirmed",
                        Category: UninstallBlockerCategory.BusinessDataSafety,
                        ResourceId: data.DataId,
                        Reason: $"Business data '{data.DataId}' requires explicit per-item destruction confirmation.",
                        Remediation: "Confirm this specific business data item after reviewing its path and dependents."));
                }

                if (data.ActiveSharedReferences.Count > 0)
                {
                    dataBlocked = true;
                    blockers.Add(new UninstallBlocker(
                        Code: "uninstall.blocked.business_data_shared_reference",
                        Category: UninstallBlockerCategory.BusinessDataSafety,
                        ResourceId: data.DataId,
                        Reason: $"Business data '{data.DataId}' still has active shared references: {string.Join(", ", data.ActiveSharedReferences)}.",
                        Remediation: "Release all active site, service, or certificate references before destroying this data."));
                }

                if (string.IsNullOrWhiteSpace(data.ExpectedRevision) ||
                    !string.Equals(data.ExpectedRevision, data.CurrentRevision, StringComparison.Ordinal))
                {
                    dataBlocked = true;
                    blockers.Add(new UninstallBlocker(
                        Code: "uninstall.blocked.business_data_target_drift",
                        Category: UninstallBlockerCategory.BusinessDataSafety,
                        ResourceId: data.DataId,
                        Reason: $"Business data '{data.DataId}' changed since review (expected '{data.ExpectedRevision}', observed '{data.CurrentRevision}').",
                        Remediation: "Refresh the uninstall plan and re-confirm the updated target."));
                }

                if (!data.PriorCleanupReceiptComplete)
                {
                    dataBlocked = true;
                    blockers.Add(new UninstallBlocker(
                        Code: "uninstall.blocked.business_data_receipt_incomplete",
                        Category: UninstallBlockerCategory.BusinessDataSafety,
                        ResourceId: data.DataId,
                        Reason: $"Prior cleanup receipt for business data '{data.DataId}' is incomplete.",
                        Remediation: "Inspect and reconcile the prior cleanup receipt before retrying destruction."));
                }
            }

            resources.Add(new UninstallPlanResource(
                ResourceId: $"business-data.{data.DataId}",
                Scope: UninstallResourceScope.BusinessData,
                PathOrServiceName: data.Path,
                Owner: data.Owner,
                Dependents: data.ActiveSharedReferences,
                Action: !destroying
                    ? UninstallResourceAction.Keep
                    : dataBlocked
                        ? UninstallResourceAction.Blocked
                        : UninstallResourceAction.DestroyData,
                DowntimeImpact: destroying ? $"Consumers of '{data.DataId}' will lose access to '{data.Path}'." : "None",
                RecoveryMethod: destroying ? "Restore from external verified backup only." : "Preserved in place.",
                IrreversibleConsequences: destroying ? $"Permanently destroys '{data.Path}'." : "None"));
        }

        return new DecoupledUninstallPlan(
            PlanId: $"uplan-{Guid.NewGuid():N}",
            PlanRevision: inventory.HostRevision,
            GeneratedAtUtc: _clock(),
            Selection: selection,
            Resources: resources.ConvertAll(resource => resource with
            {
                Dependents = Array.AsReadOnly(resource.Dependents.ToArray())
            }).AsReadOnly(),
            TaskDispositions: taskDispositions.AsReadOnly(),
            Blockers: blockers.AsReadOnly());
    }

    /// <summary>
    /// Executes a reviewable P5 uninstall plan in strict Design.md 5.1 order with fail-stop semantics.
    /// Any failure halts all subsequent destructive steps, preserves recovery material, and records
    /// Completed, Failed, and NotExecuted items.
    /// </summary>
    public async Task<UninstallExecutionReceipt> ExecuteAsync(
        DecoupledUninstallPlan plan,
        IUninstallExecutionDriver driver,
        UninstallExecutionReceipt? priorReceipt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(driver);

        var completed = new List<UninstallStepReceipt>();
        var failed = new List<UninstallStepReceipt>();
        var notExecuted = new List<UninstallStepReceipt>();

        var plannedSteps = BuildOrderedStepList(plan);

        if (!plan.CanExecute)
        {
            failed.Add(new UninstallStepReceipt(
                UninstallExecutionStage.ReverifyPlanRevision,
                plan.PlanId,
                UninstallStepStatus.Failed,
                "uninstall.plan_blocked",
                $"Plan has {plan.Blockers.Count} blocking condition(s) and cannot execute."));
            foreach (var step in plannedSteps)
            {
                notExecuted.Add(new UninstallStepReceipt(step.Stage, step.TargetId, UninstallStepStatus.NotExecuted));
            }

            return new UninstallExecutionReceipt(
                plan.PlanId, plan.PlanRevision, _clock(),
                Succeeded: false,
                RecoveryMaterialPreserved: priorReceipt?.RecoveryMaterialPreserved ?? true,
                Completed: completed,
                Failed: failed,
                NotExecuted: notExecuted);
        }

        if (priorReceipt != null)
        {
            priorReceipt = priorReceipt with
            {
                Completed = Array.AsReadOnly(priorReceipt.Completed.ToArray()),
                Failed = Array.AsReadOnly(priorReceipt.Failed.ToArray()),
                NotExecuted = Array.AsReadOnly(priorReceipt.NotExecuted.ToArray())
            };
            ValidatePriorReceipt(plan, plannedSteps, priorReceipt);
        }
        var priorCompletedKeys = (priorReceipt?.Completed ?? [])
            .Select(item => (item.Stage, item.TargetId)).ToHashSet();

        var halted = false;
        foreach (var step in plannedSteps)
        {
            // Preserve the earlier destructive checkpoints even when this retry stops at
            // a safety check that precedes them. The next attempt must not replay them.
            if (Irreversible(step.Stage) && priorCompletedKeys.Contains(step))
            {
                completed.Add(new UninstallStepReceipt(
                    step.Stage, step.TargetId, UninstallStepStatus.SkippedAlreadyCompleted,
                    Message: "Recorded in the preceding receipt."));
                continue;
            }
            if (halted)
            {
                notExecuted.Add(new UninstallStepReceipt(step.Stage, step.TargetId, UninstallStepStatus.NotExecuted));
                continue;
            }

            (bool Succeeded, string? ErrorCode, string? Message) outcome = step.Stage switch
            {
                UninstallExecutionStage.FreezeConflictingWrites =>
                    await driver.FreezeConflictingWritesAsync(plan.PlanId, cancellationToken),
                UninstallExecutionStage.ReverifyPlanRevision =>
                    await ReverifyRevisionAsync(plan, priorReceipt, driver, cancellationToken),
                UninstallExecutionStage.VerifyRetainedIndependence =>
                    await driver.VerifyRetainedIndependenceAsync(plan, cancellationToken),
                UninstallExecutionStage.ProcessExplicitComponents =>
                    await driver.RemoveComponentAsync(step.TargetId, cancellationToken),
                UninstallExecutionStage.VerifyComponentReceipts =>
                    await driver.VerifyComponentReceiptAsync(step.TargetId, cancellationToken),
                UninstallExecutionStage.ProcessExplicitBusinessData =>
                    await driver.DestroyBusinessDataAsync(step.TargetId, cancellationToken),
                UninstallExecutionStage.RemovePrograms when step.TargetId == "platform.binaries" =>
                    await driver.RemovePlatformBinariesAsync(cancellationToken),
                UninstallExecutionStage.RemovePrograms when step.TargetId.StartsWith("executor.", StringComparison.Ordinal) =>
                    await driver.RemoveIndependentExecutorAsync(step.TargetId["executor.".Length..], cancellationToken),
                UninstallExecutionStage.CleanPlatformData =>
                    await driver.CleanPlatformDataAsync(cancellationToken),
                _ => (false, "uninstall.unknown_stage", "Unknown execution stage.")
            };

            if (outcome.Succeeded)
            {
                completed.Add(new UninstallStepReceipt(step.Stage, step.TargetId, UninstallStepStatus.Completed, Message: outcome.Message));
            }
            else
            {
                failed.Add(new UninstallStepReceipt(step.Stage, step.TargetId, UninstallStepStatus.Failed, outcome.ErrorCode, outcome.Message));
                halted = true;
            }
        }

        return new UninstallExecutionReceipt(
            plan.PlanId,
            plan.PlanRevision,
            _clock(),
            Succeeded: failed.Count == 0,
            RecoveryMaterialPreserved: !driver.PlatformDataDeletionAuthorized &&
                !completed.Any(item => item.Stage == UninstallExecutionStage.CleanPlatformData),
            Completed: completed,
            Failed: failed,
            NotExecuted: notExecuted);
    }

    private static bool Irreversible(UninstallExecutionStage stage) => stage is
        UninstallExecutionStage.ProcessExplicitComponents or UninstallExecutionStage.ProcessExplicitBusinessData
        or UninstallExecutionStage.RemovePrograms or UninstallExecutionStage.CleanPlatformData;

    private static void ValidatePriorReceipt(DecoupledUninstallPlan plan,
        List<(UninstallExecutionStage Stage, string TargetId)> steps, UninstallExecutionReceipt prior)
    {
        static void Require(bool condition)
        {
            if (!condition) throw new InvalidDataException("Uninstall receipt does not match the ordered plan.");
        }
        // An approved data cleanup may have removed the very evidence needed
        // to verify a retry. Never treat such a checkpoint as resumable.
        Require(prior.RecoveryMaterialPreserved &&
            !prior.Completed.Any(item => item.Stage == UninstallExecutionStage.CleanPlatformData) &&
            prior.PlanId == plan.PlanId && prior.PlanRevision == plan.PlanRevision &&
            prior.Failed.Count == (prior.Succeeded ? 0 : 1) &&
            prior.Completed.Count + prior.Failed.Count + prior.NotExecuted.Count == steps.Count);
        var completed = new Queue<UninstallStepReceipt>(prior.Completed);
        var failed = new Queue<UninstallStepReceipt>(prior.Failed);
        var remaining = new Queue<UninstallStepReceipt>(prior.NotExecuted);
        var halted = false;
        var incompleteRemoval = false;
        foreach (var step in steps)
        {
            bool Matches(UninstallStepReceipt? entry) => entry != null &&
                entry.Stage == step.Stage && entry.TargetId == step.TargetId;
            if (completed.TryPeek(out var done) && Matches(done))
            {
                var skipped = done.Status == UninstallStepStatus.SkippedAlreadyCompleted;
                Require(skipped ? Irreversible(step.Stage) : !halted && done.Status == UninstallStepStatus.Completed);
                Require(!incompleteRemoval && done.ErrorCode == null);
                completed.Dequeue();
                continue;
            }
            if (!halted)
            {
                Require(failed.TryDequeue(out var failure) && Matches(failure) && failure.Status == UninstallStepStatus.Failed);
                halted = true;
            }
            else
            {
                Require(remaining.TryDequeue(out var pending) && Matches(pending) && pending.Status == UninstallStepStatus.NotExecuted);
            }
            incompleteRemoval |= Irreversible(step.Stage);
        }
        Require(completed.Count == 0 && failed.Count == 0 && remaining.Count == 0);
    }

    private static async Task<(bool Succeeded, string? ErrorCode, string? Message)> ReverifyRevisionAsync(
        DecoupledUninstallPlan plan, UninstallExecutionReceipt? prior,
        IUninstallExecutionDriver driver,
        CancellationToken cancellationToken)
    {
        if (!await driver.VerifyExecutionEvidenceAsync(plan, prior, cancellationToken))
            throw new InvalidDataException("Unverified uninstall plan or previous execution receipt.");
        var expectedRevision = plan.PlanRevision;
        var current = await driver.ReadCurrentHostRevisionAsync(cancellationToken);
        return string.Equals(current, expectedRevision, StringComparison.Ordinal)
            ? (true, null, "Plan revision verified.")
            : (false, "uninstall.plan_revision_drift", $"Host revision drifted from '{expectedRevision}' to '{current}'.");
    }

    private static List<(UninstallExecutionStage Stage, string TargetId)> BuildOrderedStepList(DecoupledUninstallPlan plan)
    {
        var steps = new List<(UninstallExecutionStage, string)>
        {
            (UninstallExecutionStage.FreezeConflictingWrites, plan.PlanId),
            (UninstallExecutionStage.ReverifyPlanRevision, plan.PlanRevision),
            (UninstallExecutionStage.VerifyRetainedIndependence, plan.PlanId)
        };

        foreach (var component in plan.Selection.RemoveComponents)
        {
            steps.Add((UninstallExecutionStage.ProcessExplicitComponents, component));
            steps.Add((UninstallExecutionStage.VerifyComponentReceipts, component));
        }

        foreach (var dataId in plan.Selection.DestroyBusinessDataIds)
        {
            steps.Add((UninstallExecutionStage.ProcessExplicitBusinessData, dataId));
        }

        foreach (var executor in plan.Selection.RemoveIndependentExecutors)
        {
            steps.Add((UninstallExecutionStage.RemovePrograms, $"executor.{executor}"));
        }

        if (plan.Selection.RemovePlatformBinaries)
        {
            steps.Add((UninstallExecutionStage.RemovePrograms, "platform.binaries"));
        }

        if (plan.Selection.RemovePlatformData)
        {
            steps.Add((UninstallExecutionStage.CleanPlatformData, "platform.data"));
        }

        return steps;
    }

    // The inventory may describe a remote OS. Reject ambiguous lexical paths here.
    // The execution driver must separately check real file identities and mount aliases.
    private static bool Canonical(string path, bool windows)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl)) return false;
        if (windows)
        {
            if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
                path.AsSpan(2).IndexOfAny(":/*?\"<>|") >= 0) return false;
            return path[3..].Split('\\').All(part => part.Length != 0 && !part.EndsWith('.') && !part.EndsWith(' '));
        }
        return path.StartsWith('/') && !path.Contains('\\') &&
            path[1..].Split('/').All(part => part is not ("" or "." or ".."));
    }

    internal static bool MayOverlap(string first, string second, bool windows) =>
        !Canonical(first, windows) || !Canonical(second, windows) ||
        IsNestedUnderRoot(first, second, windows) || IsNestedUnderRoot(second, first, windows);

    internal static bool IsNestedUnderRoot(string candidatePath, string cleanupRoot, bool isWindows)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(cleanupRoot))
        {
            return false;
        }

        var sep = isWindows ? '\\' : '/';
        var normCandidate = candidatePath.Replace('/', sep).Replace('\\', sep).TrimEnd(sep);
        var normRoot = cleanupRoot.Replace('/', sep).Replace('\\', sep).TrimEnd(sep);
        if (normRoot.Length == 0 || normCandidate.Length == 0)
        {
            return false;
        }

        var comparison = isWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(normCandidate, normRoot, comparison) ||
               normCandidate.StartsWith(normRoot + sep, comparison);
    }
}
