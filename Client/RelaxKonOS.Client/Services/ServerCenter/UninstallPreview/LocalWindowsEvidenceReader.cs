using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

namespace RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;

[SupportedOSPlatform("windows")]
internal sealed record WindowsPreviewIdentity(string Sid, bool Elevated, string LocalData, string CommonData, string Programs)
{
    public static WindowsPreviewIdentity Capture()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new(identity.User?.Value ?? throw new UnauthorizedAccessException(),
            new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolderOption.DoNotVerify));
    }
}

// No deployment session, process invocation, elevation broker or writable store is available to this reader.
[SupportedOSPlatform("windows")]
internal sealed class LocalWindowsEvidenceReader : IUninstallEvidenceReader
{
    private readonly Func<WindowsPreviewIdentity> _identity;
    private readonly Func<bool, string, string, string, string?, IReadOnlyList<IntegrationFact>> _integrations;
    internal static bool HasOfflinePolicy(Microsoft.Win32.RegistryKey machine)
    {
        using var recovery = machine.OpenSubKey(@"SOFTWARE\RelaxKonOS");
        if (recovery?.GetValueNames().Contains("InboundRecovery", StringComparer.OrdinalIgnoreCase) == true)
            return true;
        using var policy = machine.OpenSubKey(@"SOFTWARE\Policies\RelaxKonOS");
        return policy?.GetValueNames().Contains("SubscriptionRefresh", StringComparer.OrdinalIgnoreCase) == true;
    }

    public LocalWindowsEvidenceReader() : this(WindowsPreviewIdentity.Capture, WindowsIntegrationProbe.Read) { }
    internal LocalWindowsEvidenceReader(Func<WindowsPreviewIdentity> identity,
        Func<bool, string, string, string, string?, IReadOnlyList<IntegrationFact>> integrations) => (_identity, _integrations) = (identity, integrations);

    internal static PreviewTargetBinding Bind(ServerHostSnapshotDto snapshot, long generation) =>
        new(PreviewEntry.LocalWindows, LocalWindowsServerInstaller.JournalHostId, generation,
            WindowsPreviewIdentity.Capture().Sid, "local", snapshot.Mode ?? throw new InvalidDataException(),
            snapshot.InstallationId, snapshot.InstallRoot, snapshot.DataRoot, snapshot.Version);

    public Task<UninstallEvidence> ReadAsync(PreviewTargetBinding target, CancellationToken ct) =>
        Task.Run(async () =>
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(5));
            var tools = await new FileServerCenterReleaseSource().ResolveToolsAsync(HostPlatformKind.Windows, budget.Token);
            using var launcher = tools?.OpenLauncher() ?? throw new InvalidDataException();
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(launcher, budget.Token));
            return Inspect(target, hash, budget.Token);
        }, ct);

    private UninstallEvidence Inspect(PreviewTargetBinding target, string launcher, CancellationToken ct)
    {
        const string source = "windows.local";
        var issues = new HashSet<ObservationIssue>();
        void Gap(string code) => issues.Add(new(source, code, true));
        ObservationSummary Summary(bool failed = false) => ObservationSummary.Create(DateTimeOffset.UtcNow,
            [new(source, failed ? ObservationSourceStatus.Failed : ObservationSourceStatus.Succeeded,
                issues.OrderBy(i => i.Code, StringComparer.Ordinal).ToArray())]);
        UninstallEvidence Stop(string code)
        {
            Gap(code);
            return new(target, Summary(true), null, null, Finding.Unknown, [], []);
        }

        ct.ThrowIfCancellationRequested();
        var identity = _identity();
        if (target.Entry != PreviewEntry.LocalWindows || target.HostRef != LocalWindowsServerInstaller.JournalHostId ||
            target.Mode is not (ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser) ||
            !ServerInstallationId.IsValid(target.InstallationId) || target.AccountRef != identity.Sid ||
            target.ProgramRoot is not { } program || target.DataRoot is not { } data)
            return Stop("uninstall.identity.unknown");
        var personal = target.Mode == ServerInstallMode.WindowsUser;
        if (personal && (identity.Elevated || !Same(program, Path.Combine(identity.LocalData, @"RelaxKonOS-Personal\program"))
            || !Same(data, Path.Combine(identity.LocalData, @"RelaxKonOS-Personal\data"))))
            return Stop("uninstall.account.mismatch");
        if (ImpactPaths.CompareNames(program, data, true) != PathRelation.Separate) return Stop("uninstall.root.invalid");
        if (!DirectoryAt(program) || !DirectoryAt(data)) return Stop("uninstall.root.missing");
        program = Path.TrimEndingDirectorySeparator(Path.GetFullPath(program));
        data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(data));
        var statePath = Path.Combine(data, "install-state.json");
        var state = ReadBounded(statePath, ct);
        using var document = JsonDocument.Parse(state.AsMemory(state.AsSpan().StartsWith(EncodingPreamble) ? 3 : 0),
            new JsonDocumentOptions { MaxDepth = 16 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Select(p => p.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() != root.EnumerateObject().Count() ||
            !root.TryGetProperty("schemaVersion", out var schema) || !schema.TryGetInt32(out var number) || number != 1 ||
            !root.TryGetProperty("installed", out var installed) || installed.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return Stop("uninstall.state.invalid");
        string? Text(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var actual = Text("installationId");
        if (!ServerInstallationId.IsValid(actual) || !Same(program, Text("installRoot")) || !Same(data, Text("dataRoot")) ||
            Text("mode") != (personal ? "windowsUser" : "windowsSystem") ||
            target.Version is not { Length: > 0 and <= 64 } || !char.IsAsciiLetterOrDigit(target.Version[0]) ||
            target.Version.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) || Text("version") != target.Version)
            return Stop("uninstall.state.changed");
        if (actual != target.InstallationId)
        {
            Gap("uninstall.identity.changed");
            return new(target, Summary(true), target.Mode, actual, Finding.Unknown, [], []);
        }
        if (!installed.GetBoolean()) return Stop("uninstall.not.installed");

        var resources = new List<ResourceReference>();
        var unverified = new HashSet<ResourceKind>();
        static PathFact Fact(string path) => new(path, path, Path.GetPathRoot(path), PathKind.Verified);
        static bool ReadError(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException;
        Finding Observe(string code, Func<bool> inspect)
        {
            ct.ThrowIfCancellationRequested();
            try { return inspect() ? Finding.Present : Finding.Absent; }
            catch (Exception e) when (ReadError(e)) { Gap(code); return Finding.Unknown; }
        }
        void Resource(ResourceKind kind, string path, bool file = false)
        {
            var result = Observe("uninstall.resource.denied", () =>
            {
                if (Attributes(path) is not { } attributes) return false;
                if (attributes.HasFlag(FileAttributes.Directory) == file) throw new InvalidDataException();
                return true;
            });
            if (result == Finding.Present) resources.Add(new(kind, Fact(path)));
            else if (result == Finding.Unknown) unverified.Add(kind);
        }

        Finding RecoveryScope() => Observe("uninstall.manifest.unknown", () =>
            Attributes(Path.Combine(data, @"deployment\.purge-sqlite"), allowLeafLink: true) == null);
        var scope = RecoveryScope();
        var enginePath = Path.Combine(program, @"deployment\bootstrap\Uninstall-RelaxKonOS.ps1");
        string? engineHash = null;
        var engine = Observe("uninstall.engine.unreadable", () =>
        {
            if (!FileAt(enginePath)) return false;
            engineHash = Convert.ToHexString(SHA256.HashData(ReadBounded(enginePath, ct)));
            return true;
        });
        var versions = Path.Combine(program, "versions");
        var current = Path.Combine(program, "current");
        var payload = Observe("uninstall.payload.unreadable", () => DirectoryAt(versions) || Attributes(current, true) != null ||
            FileAt(Path.Combine(program, @"server\RelaxKonOS.Server.exe")) ||
            FileAt(Path.Combine(program, @"guardian\RelaxKonOS.Guardian.Agent.exe")) ||
            FileAt(Path.Combine(program, @"privileged-helper\RelaxKonOS.PrivilegedHelper.exe")));
        if (payload == Finding.Present) resources.Add(new(ResourceKind.Program, Fact(program)));
        string? ResolveActive()
        {
            var entry = Attributes(current, true);
            if (entry is null) return current;
            if (!entry.Value.HasFlag(FileAttributes.Directory)) return null;
            if (!entry.Value.HasFlag(FileAttributes.ReparsePoint)) return current;
            var dest = LinkTarget(current);
            return dest != null && Same(Path.Combine(versions, target.Version!), dest) && DirectoryAt(dest)
                ? dest : null;
        }
        var active = ResolveActive();
        if (active is null) return Stop("uninstall.state.changed");
        var junction = LinkState.None;
        var links = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var payloads = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { program, active, Path.Combine(program, "runtime") };
            if (DirectoryAt(versions))
            {
                foreach (var version in Directory.EnumerateDirectories(versions))
                {
                    ct.ThrowIfCancellationRequested();
                    if (payloads.Count >= 64) throw new InvalidDataException();
                    payloads.Add(version);
                }
            }
            foreach (var folder in payloads)
            {
                ct.ThrowIfCancellationRequested();
                var link = Path.Combine(folder, @"server\data");
                if (Attributes(link, true)?.HasFlag(FileAttributes.ReparsePoint) != true) continue;
                var dest = links[link] = LinkTarget(link);
                if (!Same(Path.Combine(data, "server"), dest))
                {
                    // Do not follow an arbitrary target to determine if the script's Test-Path would succeed.
                    var within = ImpactPaths.CompareNames(data, dest, true) == PathRelation.Contains ||
                        ImpactPaths.CompareNames(program, dest, true) == PathRelation.Contains;
                    junction = within && DirectoryAt(dest!) ? LinkState.Foreign : LinkState.Unknown;
                    if (junction == LinkState.Unknown) Gap("uninstall.junction.foreign");
                    break;
                }
                junction = DirectoryAt(dest!) ? LinkState.Expected : LinkState.Broken;
                if (junction == LinkState.Broken) break;
            }
        }
        catch (Exception e) when (ReadError(e))
        {
            junction = LinkState.Unknown;
            Gap("uninstall.junction.unverified");
        }
        var cleanup = Observe("uninstall.cleanup.unreadable", () =>
            FileAt(Path.Combine(versions, target.Version!, @"server\RelaxKonOS.Server.exe")));
        WindowsConfigurationFacts Configuration()
        {
            bool? Exists(string path)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (Attributes(path) is not { } attributes) return false;
                    return attributes.HasFlag(FileAttributes.Directory) ? null : true;
                }
                catch (Exception e) when (ReadError(e)) { return null; }
            }
            bool? source = false;
            string[] folders = personal ? [Path.Combine(versions, target.Version!)] : [Path.Combine(versions, target.Version!), active, Path.Combine(program, "runtime"), program];
            foreach (var folder in folders)
            {
                source = Exists(Path.Combine(folder, @"server\appsettings.host.json"));
                if (source != false) break;
            }
            return new(source, Exists(Path.Combine(data, @"deployment\appsettings.host.json")));
        }
        var configuration = Configuration();
        Finding GuardianWork(string file) => personal ? Finding.Absent : Observe("uninstall.service.unknown", () =>
        {
            var directory = Path.Combine(data, "guardian");
            var path = Path.Combine(directory, file);
            var snapshot = FileAt(path);
            bool Idle()
            {
                if (file != "scripts.json") return false;
                var journal = FileAt(Path.Combine(directory, "script-claims.db"));
                var key = FileAt(Path.Combine(directory, "script-claims.key"));
                if (journal != key || !journal && snapshot) throw new InvalidDataException();
                return false;
            }
            if (!snapshot) return Idle();
            try
            {
                var bytes = ReadBounded(path, ct);
                using var doc = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(EncodingPreamble) ? 3 : 0),
                    new JsonDocumentOptions { AllowDuplicateProperties = false });
                if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException();
                foreach (var item in doc.RootElement.EnumerateArray())
                    if (file == "workloads.json" || item.ValueKind != JsonValueKind.Object ||
                        !item.TryGetProperty("state", out var status) || status.ValueKind != JsonValueKind.String ||
                        status.GetString() is not ("succeeded" or "timedOut" or "cancelled" or "failed" or "interrupted"))
                        return true;
            }
            catch (JsonException e) { throw new InvalidDataException("Invalid Guardian task state.", e); }
            return Idle();
        });
        bool InvalidLedgerPath()
        {
            var database = Path.Combine(data, @"server\relaxkonos.db");
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            {
                var attributes = Attributes(database + suffix, allowLeafLink: true);
                if (attributes is not { } entry)
                {
                    if (suffix.Length == 0) return true;
                }
                else if ((entry & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return true;
            }
            return false;
        }
        bool PendingPersonalNginxRemoval()
        {
            if (!personal) return false;
            var path = Path.Combine(identity.Programs, "RelaxKonOS-Personal", identity.Sid, "webserver");
            var attributes = Attributes(path, allowLeafLink: true);
            if (attributes == null) return false;
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory) return true;
            return Directory.EnumerateFileSystemEntries(path).Any(entry =>
                Path.GetFileName(entry).StartsWith("nginx-removing-", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(entry).StartsWith(".removing-", StringComparison.OrdinalIgnoreCase));
        }
        bool RetainedDirectory(string relative)
        {
            var path = Path.Combine(data, relative);
            var attributes = Attributes(path, allowLeafLink: true);
            return attributes is { } entry &&
                ((entry & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory ||
                    Directory.EnumerateFileSystemEntries(path).Any());
        }
        bool ComposeMaterial(string name)
        {
            var path = Path.Combine(data, name);
            var root = Attributes(path, allowLeafLink: true);
            if (root == null) return false;
            const FileAttributes mask = FileAttributes.Directory | FileAttributes.ReparsePoint;
            if ((root.Value & mask) != FileAttributes.Directory) return true;
            foreach (var child in Directory.EnumerateFileSystemEntries(path))
            {
                var leaf = Path.GetFileName(child);
                if (leaf is not ("stack-operations.json" or "preview" or "managed")) return true;
                if (Attributes(child, allowLeafLink: true) is not { } entry) return true;
                if (leaf == "stack-operations.json")
                {
                    if ((entry & mask) != 0) return true;
                }
                else if ((entry & mask) != FileAttributes.Directory || Directory.EnumerateFileSystemEntries(child).Any())
                    return true;
            }
            return false;
        }
        bool ProxyArtifacts()
        {
            bool archive = false, seal = false;
            const StringComparison compare = StringComparison.OrdinalIgnoreCase;
            foreach (var relative in new[] { @"Proxy\state", @"Proxy\config", @"Proxy\state\inbound", @"Proxy\config\inbound" })
            {
                var directory = Path.Combine(data, relative);
                if (Attributes(directory, allowLeafLink: true) is not { } entry) continue;
                if ((entry & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory) return true;
                // Match the offline ProxyPurgeEvidence name predicates without reading any state file.
                foreach (var child in Directory.EnumerateFileSystemEntries(directory))
                {
                    var name = Path.GetFileName(child);
                    if (name.StartsWith("proxy-server.receipts", compare))
                    {
                        if (Attributes(child, allowLeafLink: true) is not { } file ||
                            (file & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return true;
                        if (relative == @"Proxy\state\inbound" && name.Equals("proxy-server.receipts", compare) && !archive)
                            archive = true;
                        else if (relative == @"Proxy\config\inbound" && name.Equals("proxy-server.receipts.seal", compare) && !seal)
                            seal = true;
                        else return true;
                    }
                    if (name.StartsWith("proxy-server.protected", compare) || name.StartsWith("proxy-server.head", compare) ||
                        name.StartsWith("proxy-tun-recovery.json", compare) || name.Equals("proxy-operations.json.new", compare) ||
                        name.StartsWith("mihomo-publication.protected", compare) || name.Equals("mihomo-version-probe.pending", compare) ||
                        // The normal runtime marker is reported separately via NestedMihomo.
                        relative != @"Proxy\state" && name.Equals("mihomo-runtime.json", compare) ||
                        name.EndsWith(".publication", compare) ||
                        name.StartsWith("active.yaml", compare) || name.StartsWith(".apply-", compare) ||
                        name.StartsWith("backup-", compare) && name.EndsWith(".yaml", compare)) return true;
                }
            }
            return archive != seal;
        }
        Finding DataBlocker() => Observe("uninstall.ownership.unknown", () =>
            RetainedDirectory(@"server\managed-certificates") || RetainedDirectory("webserver") || PendingPersonalNginxRemoval() ||
            RetainedDirectory(@"server\application-deployments") || RetainedDirectory(@"server\backup-recovery") ||
            RetainedDirectory(@"server\tunnels\frp") || RetainedDirectory(@"server\tunnels\recovery") ||
            RetainedDirectory(@"server\runtimes\frp\frps") || RetainedDirectory(@"privileged-runtimes\frp") ||
            RetainedDirectory(@"runtimes\frp") || RetainedDirectory(@"Proxy\config\profiles") ||
            ComposeMaterial("docker-compose") || ComposeMaterial("compose") ||
            Attributes(Path.Combine(data, "databases"), allowLeafLink: true) != null ||
            Attributes(Path.Combine(data, @"server\databases"), allowLeafLink: true) != null ||
            Attributes(Path.Combine(data, "managed-mihomo")) != null ||
            ProxyArtifacts() ||
            Attributes(Path.Combine(data, @"server\deployment\pending-transaction.json")) != null ||
            Attributes(Path.Combine(data, @"deployment\pending-transaction.json")) != null ||
            Attributes(Path.Combine(data, @"server\tunnels\frpc-publication.journal.json")) != null || InvalidLedgerPath());
        Finding NestedProxy() => Observe("uninstall.ownership.unknown", () =>
            new[] { data, Path.Combine(data, "server") }.Any(root =>
                Attributes(Path.Combine(root, "managed-mihomo"), allowLeafLink: true) != null ||
                Attributes(Path.Combine(root, @"Proxy\state\mihomo-runtime.json"), allowLeafLink: true) != null ||
                Attributes(Path.Combine(root, @"Proxy\engines\mihomo"), allowLeafLink: true) != null));
        Finding ProxyServerRegistration() => personal ? Finding.Unknown : Observe("uninstall.service.unknown", () =>
        {
            using var services = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services")
                ?? throw new InvalidDataException("Cannot verify service registrations.");
            return services.GetSubKeyNames().Any(name =>
                name.StartsWith("RelaxKonOSComponent-SingBox-", StringComparison.OrdinalIgnoreCase));
        });
        Finding OfflinePolicy() => personal ? Finding.Unknown : Observe("uninstall.service.unknown", () =>
        {
            using var machine = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine,
                Microsoft.Win32.RegistryView.Registry64);
            return HasOfflinePolicy(machine);
        });
        var offlineBlocked = OfflinePolicy();
        var registered = ProxyServerRegistration();
        var workloads = GuardianWork("workloads.json");
        var scriptsBusy = GuardianWork("scripts.json");
        Finding CleanupTransaction() => Observe("uninstall.ownership.unknown", () =>
            Attributes(Path.Combine(data, @"server\deployment\pending-transaction.json")) != null ||
            Attributes(Path.Combine(data, @"deployment\pending-transaction.json")) != null);
        var cleanupPending = CleanupTransaction();
        var dataBlocked = DataBlocker();
        var nested = NestedProxy();
        Resource(ResourceKind.PlatformDatabase, Path.Combine(data, @"server\relaxkonos.db"), true);
        Resource(ResourceKind.PlatformDatabase, Path.Combine(data, @"server\event-alerts.db"), true);
        if (!personal)
        {
            Resource(ResourceKind.PlatformDatabase, Path.Combine(data, @"guardian\workload-events.db"), true);
            Resource(ResourceKind.PlatformDatabase, Path.Combine(data, @"guardian\script-claims.db"), true);
            Resource(ResourceKind.Credentials, Path.Combine(data, @"guardian\script-claims.key"), true);
            Resource(ResourceKind.PlatformDatabase, Path.Combine(data, @"guardian\workload-runs.db"), true);
        }
        Resource(ResourceKind.Certificate, Path.Combine(data, @"server\certificates\bootstrap.pfx"), true);
        Resource(ResourceKind.Certificate, Path.Combine(data, @"server\managed-certificates"));
        Resource(ResourceKind.Audit, Path.Combine(data, @"server\security-audit.db"), true);
        Resource(ResourceKind.Audit, Path.Combine(data, personal ? "logs" : @"logs\runtime"));
        Resource(ResourceKind.Credentials, Path.Combine(data, @"server\database-secrets"));
        Resource(ResourceKind.Deployment, Path.Combine(data, personal ? "compose" : "docker-compose"));
        Resource(ResourceKind.Helper, personal ? Path.Combine(identity.Programs, "RelaxKonOS-Personal", identity.Sid, "helper.json")
            : Path.Combine(data, @"privileged-helper\helper.json"), true);
        var proxy = personal ? Path.Combine(data, "Proxy") : Path.Combine(identity.CommonData, @"RelaxKonOS\Proxy");
        Resource(ResourceKind.Proxy, proxy);
        var remnants = Observe("uninstall.proxy.unreadable", () =>
        {
            return FileAt(Path.Combine(proxy, @"state\mihomo-runtime.json")) ||
                DirectoryAt(Path.Combine(proxy, @"engines\mihomo")) ||
                DirectoryAt(Path.Combine(Path.GetDirectoryName(proxy)!, "managed-mihomo"));
        });
        var shares = ReadShares(personal, program, data, ct);
        IReadOnlyList<IntegrationFact> integrations = [];
        try { integrations = _integrations(personal, program, data, target.Version!, Text("listenUrl")); }
        catch (Exception e) when (ReadError(e) || e is System.Security.SecurityException)
        {
            Gap("uninstall.integration.denied");
        }
        if (personal)
            integrations = [.. integrations, ReadPersonalServer(program, data, target.Version!, ct)];
        Gap("uninstall.references.partial");
        ct.ThrowIfCancellationRequested();
        if (scope != RecoveryScope() || shares != ReadShares(personal, program, data, ct) ||
            _identity() != identity || !DirectoryAt(program) || !DirectoryAt(data) || configuration != Configuration() ||
            ResolveActive() != active || registered != ProxyServerRegistration() || offlineBlocked != OfflinePolicy() || workloads != GuardianWork("workloads.json") ||
            scriptsBusy != GuardianWork("scripts.json") || dataBlocked != DataBlocker() || cleanupPending != CleanupTransaction() || nested != NestedProxy() ||
            links.Any(pair => Attributes(pair.Key, true)?.HasFlag(FileAttributes.ReparsePoint) != true ||
                LinkTarget(pair.Key) != pair.Value) ||
            !state.SequenceEqual(ReadBounded(statePath, ct)) ||
            engineHash is not null && engineHash != Convert.ToHexString(SHA256.HashData(ReadBounded(enginePath, ct))))
            return Stop("uninstall.state.changed");
        return new(target, Summary(), target.Mode, actual, Finding.Present,
            [new(RootRole.Program, Fact(program)), new(RootRole.Data, Fact(data))], resources, launcher, engineHash,
            EngineSource.Installed, engine, payload, cleanup, MihomoRemnants: remnants, ManifestInScope: scope, Junction: junction,
            PersonalIdentityMatches: Finding.Present, Integrations: integrations, WindowsConfiguration: configuration,
            UnverifiedResources: unverified, GuardianWorkloads: workloads, GuardianScriptsBusy: scriptsBusy, DataBlocked: dataBlocked, CleanupPending: cleanupPending, NestedMihomo: nested,
            ProxyServerRegistered: registered, OfflineJobBlocked: offlineBlocked,
            ProgramShareConflict: shares.Program, DataShareConflict: shares.Data);
    }

    // Positive evidence from either source survives an unavailable second source.
    // Physical aliases still require the elevated check.
    private static (Finding Program, Finding Data) ReadShares(bool personal, string program, string data, CancellationToken ct)
    {
        var programHit = Finding.Unknown;
        var dataHit = Finding.Unknown;
        if (!personal)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services\LanmanServer\Shares");
                if (key is { ValueCount: <= 256 })
                {
                    foreach (var name in key.GetValueNames())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (key.GetValue(name, null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames)
                            is not string[] values) continue;
                        var paths = values.Where(v => v.StartsWith("Path=", StringComparison.OrdinalIgnoreCase)).ToArray();
                        if (paths.Length != 1) continue;
                        var path = paths[0][5..];
                        if (WindowsActiveShares.ShareOverlaps(path, program)) programHit = Finding.Present;
                        if (WindowsActiveShares.ShareOverlaps(path, data)) dataHit = Finding.Present;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                          or ArgumentException or NotSupportedException)
            {
                // Preserve any references already observed.
            }
            var active = WindowsActiveShares.Read(program, data, ct);
            if (active.Program) programHit = Finding.Present;
            if (active.Data) dataHit = Finding.Present;
        }
        return (programHit, dataHit);
    }

    private static IntegrationFact ReadPersonalServer(string program, string data, string version, CancellationToken ct)
    {
        var unknown = new IntegrationFact(ResourceKind.Server, Finding.Unknown, Finding.Unknown, Finding.Unknown);
        try
        {
            var path = Path.Combine(data, "runtime.json");
            var bytes = ReadBounded(path, ct);
            using var doc = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(EncodingPreamble) ? 3 : 0),
                new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            var record = doc.RootElement;
            var expected = Path.Combine(program, "versions", version, "server", "RelaxKonOS.Server.exe");
            if (!record.TryGetProperty("executable", out var exe) || !Same(expected, exe.GetString()) ||
                !record.TryGetProperty("startedAtUtc", out var start) || !start.TryGetDateTimeOffset(out var time) ||
                !record.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out var id) || id <= 0 ||
                !FileAt(expected)) return unknown;
            using var process = System.Diagnostics.Process.GetProcessById(id);
            if (!Same(expected, process.MainModule?.FileName) || process.StartTime.ToUniversalTime() != time.UtcDateTime ||
                process.HasExited || !bytes.SequenceEqual(ReadBounded(path, ct))) return unknown;
            return new(ResourceKind.Server, Finding.Present, Finding.Present, Finding.Present);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or ArgumentException or JsonException
            or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return unknown;
        }
    }

    private static string? LinkTarget(string path)
    {
        // Windows PowerShell junctions can report the NT global drive prefix in .NET.
        // Accept only an absolute drive path; UNC, device and relative targets remain unknown.
        var value = new DirectoryInfo(path).LinkTarget;
        const string prefix = @"Global\";
        if (value?.StartsWith(prefix, StringComparison.Ordinal) == true && Same(value[prefix.Length..], value[prefix.Length..]))
            return value[prefix.Length..];
        return value;
    }

    private static ReadOnlySpan<byte> EncodingPreamble => [0xef, 0xbb, 0xbf];
    private static bool Same(string a, string? b) => ImpactPaths.CompareNames(a, b, true) == PathRelation.Same;
    private static bool DirectoryAt(string path) => EntryAt(path, directory: true);
    private static bool FileAt(string path) => EntryAt(path, directory: false);

    private static bool EntryAt(string path, bool directory)
    {
        if (Attributes(path) is not { } attributes) return false;
        if (attributes.HasFlag(FileAttributes.Directory) != directory) throw new InvalidDataException();
        return true;
    }

    // Refuse UNC, mapped network drives and every intermediate reparse point. Never resolve a link recursively.
    private static FileAttributes? Attributes(string path, bool allowLeafLink = false)
    {
        if (!Same(path, path)) throw new InvalidDataException();
        var full = Path.GetFullPath(path);
        var drive = Path.GetPathRoot(full)!;
        if (new DriveInfo(drive).DriveType != DriveType.Fixed) throw new InvalidDataException();
        var cursor = drive;
        try
        {
            foreach (var part in full[drive.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                cursor = Path.Combine(cursor, part);
                var attributes = File.GetAttributes(cursor);
                if (attributes.HasFlag(FileAttributes.ReparsePoint) && !(allowLeafLink && Same(cursor, full)))
                    throw new InvalidDataException();
                if (Same(cursor, full)) return attributes;
                if (!attributes.HasFlag(FileAttributes.Directory)) throw new InvalidDataException();
            }
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        throw new InvalidDataException();
    }

    private static byte[] ReadBounded(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!FileAt(path)) throw new InvalidDataException();
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > 262144) throw new InvalidDataException();
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        ct.ThrowIfCancellationRequested();
        return bytes;
    }
}
