using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Proxy;
using System.Text.Json;
using RelaxKonOS.Protocol.Stateless;

static class ManagedComponentCleanupChecks
{
    private sealed class Inspection(ShareReferences references, ShareOwnership ownership) : ISmbCleanupInspection
    {
        public ShareReferences References = references;
        public ShareOwnership Ownership = ownership;
        public int Reads;
        public Action? AfterOwnership;

        public Task<ShareReferences> ObserveShareReferencesAsync(string dataRoot, CancellationToken ct)
        {
            Reads++;
            return Task.FromResult(References);
        }

        public Task<ShareOwnership> ListOwnedForCleanupAsync(CancellationToken ct)
        {
            var result = Ownership;
            AfterOwnership?.Invoke();
            return Task.FromResult(result);
        }
    }

    private sealed class RuntimeLocations(string fixedRoot) : IProxyPlatformPaths
    {
        public string GetEngineVersionsDirectory(string engineId) => Path.Combine(fixedRoot, "proxy", "engines", engineId, "versions");
        public string GetStateDirectory() => Path.Combine(fixedRoot, "proxy", "state");
        public string GetEngineDataDirectory(string engineId) => throw new NotSupportedException();
        public string GetProtectedConfigurationDirectory() => throw new NotSupportedException();
        public string GetSanitizedLogDirectory() => throw new NotSupportedException();
    }

    private static void CheckComponentSelection(string root)
    {
        var data = Path.Combine(root, "chosen");
        var fixedRoot = Path.Combine(root, "fixed");
        var paths = new RuntimeLocations(fixedRoot);
        string[] args = ["--contentRoot", root, "--maintenance=check-component-state",
                         "--maintenanceDataRoot", data, "--maintenanceComponents", "frp,mihomo"];
        var selected = new ComponentRemovalCommand(data, "frp,mihomo", true);
        TestAssert.Assert(!ComponentRemovalCommand.TryParse(args[..3], out _) &&
            !ComponentRemovalCommand.TryParse([.. args[..6], "mihomo,mihomo"], out _) &&
            ComponentRemovalCommand.TryParse(args, out var parsed) && parsed == selected,
            "Component inspection must bind the same explicit data root and selection as removal.");
        TestAssert.Assert(ManagedComponentCleanup.CanBegin(selected, paths) && !Directory.Exists(data),
            "Preflight initialized missing data.");
        foreach (var directory in new[] { fixedRoot, data, Path.Combine(data, "server") })
        foreach (var name in new[] { "managed-mihomo", Path.Combine("proxy", "state", "mihomo-runtime.json"),
                                      Path.Combine("proxy", "engines", "mihomo") })
        {
            var path = Path.Combine(directory, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "marker");
            TestAssert.Assert(!ManagedComponentCleanup.CanBegin(selected, paths) &&
                !ManagedComponentCleanup.CanBegin(selected with { InspectOnly = false }, paths) &&
                ManagedComponentCleanup.CanBegin(selected with { Components = "frp" }, paths) &&
                File.ReadAllText(path) == "marker", "A mixed selection ignored retained or unexpected runtime data.");
            File.Delete(path);
            Directory.CreateDirectory(path);
            TestAssert.Assert(!ManagedComponentCleanup.CanBegin(selected, paths), "Unexpected directory accepted.");
            Directory.Delete(path);
            TestAssert.Assert(ManagedComponentCleanup.CanBegin(selected, paths), "Selection remained blocked after reconciliation.");
        }
    }

    private static async Task CheckSmbLedgerAsync(string root)
    {
        var windows = WindowsSmbCleanupInspection.Probe();
        TestAssert.Assert(windows.Contains("function Get-ActiveSmbFolders") && windows.Contains("MSFT_SmbShare") &&
            windows.Contains("Win32_Share") && windows.Contains("LanmanServer") &&
            windows.Contains("::PhysicalPath") && !windows.Contains("Stop-Service") && !windows.Contains("Remove-"),
            "Windows maintenance must embed only read-only native reference probes.");
        var probe = LinuxSmbCleanupInspection.Probe();
        TestAssert.Assert(probe.StartsWith("import hashlib", StringComparison.Ordinal) &&
            probe.Contains("def verify_smbd_tree(") && probe.Contains("def check_mount_scope(") &&
            !probe.Contains("<<") && !probe.Contains("cleanup_selected_components"),
            "Maintenance must use only the standalone Samba probe.");
        var directory = Directory.CreateDirectory(Path.Combine(root, "server")).FullName;
        var path = Path.Combine(directory, "relaxkonos.db");
        bool Empty() => EmptySmbCleanupInspection.LedgersEmpty(root);
        TestAssert.Assert(!Empty() && !File.Exists(path), "A missing SMB ledger was provisioned or accepted.");
        var connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        await HostGlobalMigrationRunner.MigrateAsync(connection, default);
        await using var writer = new SqliteConnection(connection);
        await writer.OpenAsync();
        await using var change = writer.CreateCommand();
        async Task Write(string sql)
        {
            change.CommandText = sql;
            await change.ExecuteNonQueryAsync();
        }
        await Write("PRAGMA journal_mode=WAL;");
        TestAssert.Assert(Empty(), "Freshly migrated SMB ledgers were refused.");
        await Write($"INSERT INTO smb_share_operations VALUES('{Guid.NewGuid():N}','{new string('A',64)}','{new string('B',64)}',1,0,X'01')");
        TestAssert.Assert(!Empty(), "Pending SMB work did not block component selection.");
        await Write("UPDATE smb_share_operations SET pending=0");
        TestAssert.Assert(!Empty(), "Clearing a prepared operation flag allowed cleanup.");
        await Write("UPDATE smb_share_operations SET generation=4");
        TestAssert.Assert(!Empty(), "Impossible terminal generation allowed cleanup.");
        await Write("UPDATE smb_share_operations SET generation=3, protected_record=X''");
        TestAssert.Assert(!Empty(), "Empty SMB receipt allowed cleanup.");
        await Write("DELETE FROM smb_share_operations");
        await ShareJournalChecks.WriteSettledAsync(path);
        TestAssert.Assert(Empty(), "A completed external edit was mistaken for ownership.");
        await Write("INSERT INTO smb_windows_server_security_ledger VALUES(1,'hash',0,'now')");
        TestAssert.Assert(!Empty(), "Foreign SMB security state was ignored.");
        await Write("DELETE FROM smb_windows_server_security_ledger");
        await Write("INSERT INTO smb_windows_ownership_ledger(share_id,share_name,path_hash,snapshot_hash,reconciliation_required,updated_at) VALUES('id','test','p','s',0,'now')");
        TestAssert.Assert(!Empty(), "Foreign ownership was ignored.");
        await Write("DROP TABLE smb_windows_ownership_ledger");
        TestAssert.Assert(!Empty(), "A missing SMB ownership table was accepted.");
        await Write("CREATE VIEW smb_windows_ownership_ledger AS SELECT 1 WHERE 0");
        TestAssert.Assert(!Empty(), "A view substituted for the SMB ownership table.");
        await Write("DROP VIEW smb_windows_ownership_ledger");
        await Write("CREATE TABLE smb_windows_ownership_ledger(share_id TEXT PRIMARY KEY)");
        TestAssert.Assert(!Empty(), "An incomplete SMB ownership table was accepted.");
        Console.WriteLine("PASS Windows and Linux SMB maintenance probe, WAL, pending work, foreign receipts and malformed ledgers.");
    }

    private static async Task CheckSharesAsync(string root)
    {
        var data = Path.Combine(root, "data");
        var sibling = data + "-other";
        var external = new ShareReference("external", "v1", sibling, sibling);
        var owned = external with { Identity = "owned" };
        var receipt = new ShareCreationReceipt("owned", "v1", true, true, false, false);
        var source = new Inspection(new(true, data, [external]), new(true, []));
        var calls = 0;
        Task<string?> Simulate(ShareCreationReceipt item, CancellationToken ct)
        {
            calls++;
            TestAssert.Assert(item == receipt, "External share selected for cleanup.");
            source.Ownership = new(true, []);
            source.References = new(true, data, [external]);
            return Task.FromResult<string?>(null);
        }

        TestAssert.Assert(await SmbCleanupInspection.CheckAsync(null, data, default) == SmbCleanupInspection.Unknown,
            "Missing inspection granted cleanup.");
        TestAssert.Assert(await SmbCleanupInspection.CheckAsync(source, data, default) == null && source.Reads == 2,
            "Empty ownership skipped reference revalidation.");
        foreach (var risk in new[] { external with { Path = root }, external with { PhysicalPath = data },
                     external with { Path = Path.Combine(data, "hidden") }, external with { Path = data } })
        {
            source.References = new(true, data, [risk]);
            TestAssert.Assert(await SmbCleanupInspection.CheckAsync(source, data, default) == SmbCleanupInspection.Overlap,
                "Unowned or redirected share did not protect data.");
        }
        foreach (var partial in new ShareReferences[] { new(false, data, []), new(true, null, []),
                     new(true, data, [external, external]), new(true, data, [external with { PhysicalPath = null }]) })
        {
            source.References = partial;
            TestAssert.Assert(await SmbCleanupInspection.CheckAsync(source, data, default) == SmbCleanupInspection.Unknown,
                "Partial coverage authorized data deletion.");
        }
        source.References = new(true, data, [external, owned]);
        foreach (var invalid in new[] { receipt with { Trusted = false }, receipt with { Continuous = false },
                     receipt with { Drifted = true }, receipt with { RecoveryPending = true },
                     receipt with { Identity = "orphan" }, receipt with { Snapshot = "old" }, receipt })
        {
            source.Ownership = new(true, invalid == receipt ? [receipt, receipt] : [invalid]);
            TestAssert.Assert(await SmbCleanupInspection.CheckAsync(source, data, default, Simulate) != null,
                "Unsafe batch accepted.");
        }
        source.Ownership = new(true, [receipt]);
        TestAssert.Assert(await SmbCleanupInspection.CheckAsync(source, data, default) != null,
            "Production removal allowed before P5.");
        source.AfterOwnership = () => source.References = new(false, data, []);
        TestAssert.Assert(await SmbCleanupInspection.CheckAsync(source, data, default, Simulate) == SmbCleanupInspection.Unknown
            && calls == 0, "Changed coverage allowed removal.");
        source.AfterOwnership = null;
        source.References = new(true, data, [external, owned]);
        TestAssert.Assert(await SmbCleanupInspection.CheckAsync(source, data, default, Simulate) == null && calls == 1,
            "Verified simulated removal failed.");

        Directory.CreateDirectory(Path.Combine(data, "server"));
        await HostGlobalMigrationRunner.MigrateAsync(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(data, "server", "relaxkonos.db"), Pooling = false
        }.ToString(), default);
        using var services = new ServiceCollection().BuildServiceProvider();
        foreach (var personal in new[] { false, true })
        {
            var result = await ManagedComponentCleanup.RemoveAsync(services, Path.Combine(root, "policy", "receipt.json"),
                data, personal, default, "smb");
            TestAssert.Assert(result.Succeeded == personal && (personal ||
                result.Components.Single().ProblemCode == SmbCleanupInspection.Unknown), "SMB maintenance boundary changed.");
        }
    }

    private static void CheckOfflineState(string root)
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationManager();
        bool Ready() => ModuleManagementStore.CanCleanComponents(config, root);
        ModuleManagementStore? Open() => ModuleManagementStore.OpenForComponentCleanup(config, root);
        TestAssert.Assert(!Ready() && Open() == null && !Directory.Exists(root),
            "Cleanup initialized a missing module configuration.");
        Directory.CreateDirectory(root);
        using (var live = new ModuleManagementStore(config, root))
            TestAssert.Assert(Ready() && Open() == null, "Cleanup must check a live Core without taking its lock.");
        var directory = Path.Combine(root, "data", "module-management");
        var state = Path.Combine(directory, "state.json");
        var bytes = File.ReadAllBytes(state);
        var modified = File.GetLastWriteTimeUtc(state);
        var marker = ModulePackageStartupGuard.PathFor(root);
        File.WriteAllText(marker, "preserve");
        TestAssert.Assert(!Ready() && Open() == null && File.ReadAllText(marker) == "preserve",
            "Cleanup consumed a startup marker.");
        File.Delete(marker);
        var package = ModulePackageOperationStore.PathFor(root);
        File.WriteAllText(package, "invalid");
        TestAssert.Assert(!Ready() && Open() == null && File.ReadAllText(package) == "invalid",
            "Cleanup accepted an invalid package ledger.");
        File.Delete(package);
        config["ModuleManagement:Mode"] = "recovery";
        TestAssert.Assert(!Ready() && Open() == null, "Recovery mode allowed component cleanup.");
        config["ModuleManagement:Mode"] = "normal";
        using (var cleanup = Open())
            TestAssert.Assert(cleanup != null && Ready() && Open() == null, "Missing exclusive cleanup lease.");
        TestAssert.Assert(File.ReadAllBytes(state).SequenceEqual(bytes) && File.GetLastWriteTimeUtc(state) == modified &&
            !File.Exists(marker), "Cleanup must preserve module state and must not simulate startup.");
    }

    public static async Task RunAsync(string root)
    {
        CheckOfflineState(Path.Combine(root, "offline"));
        CheckComponentSelection(Path.Combine(root, "selection"));
        string[] args = ["--contentRoot", root, "--maintenance=remove-managed-components",
            "--maintenanceDataRoot", root, "--maintenanceComponents", "frp"];
        TestAssert.Assert(ComponentRemovalCommand.TryParse([], out var ordinary) && ordinary == null &&
            ComponentRemovalCommand.TryParse(args, out var frp) && frp == new ComponentRemovalCommand(root, "frp", false) &&
            !ComponentRemovalCommand.TryParse(args[..5], out _) &&
            !ComponentRemovalCommand.TryParse([.. args, "--maintenanceComponents", "nginx"], out _) &&
            !ComponentRemovalCommand.TryParse([.. args[..4], "relative", .. args[5..]], out _),
            "Only the exact local command may request component cleanup.");
        var names = new[] { "smb", "nginx", "frp", "mihomo" };
        for (var mask = 1; mask < 16; mask++)
        {
            var selected = string.Join(',', names.Where((_, i) => (mask & (1 << i)) != 0));
            TestAssert.Assert(ComponentRemovalCommand.TryParse([.. args[..6], selected], out var command) &&
                command == new ComponentRemovalCommand(root, selected, false), "Explicit selection changed.");
        }
        using var services = new ServiceCollection().BuildServiceProvider();
        var rejected = Path.Combine(root, "invalid", "receipt.json");
        foreach (var invalid in new[] { "", " ", "frp,", ",frp", "frp,,smb", "frp,frp", "FRP", "all", "smb, nginx" })
        {
            TestAssert.Assert(!ComponentRemovalCommand.TryParse([.. args[..6], invalid], out _), "Invalid CLI selection.");
            try
            {
                await ManagedComponentCleanup.RemoveAsync(services, rejected, root, true, default, invalid);
                throw new InvalidOperationException("Invalid cleanup selection accepted.");
            }
            catch (ArgumentException ex) when (ex.ParamName == "components") { }
        }
        TestAssert.Assert(!File.Exists(rejected), "Invalid cleanup wrote a receipt.");
        await CheckSmbLedgerAsync(Path.Combine(root, "linux-smb"));
        await CheckSharesAsync(root);
        TestAssert.Assert(ManagedComponentCleanup.SharedPathOverlapsDataRoot(Path.Combine(root, "shared"), root)
            && ManagedComponentCleanup.SharedPathOverlapsDataRoot(root, Path.Combine(root, "data"))
            && !ManagedComponentCleanup.SharedPathOverlapsDataRoot(root + "-shared", root),
            "Cleanup failed to protect overlapping shared folders or confused a sibling path with a child.");
        var called = new List<string>();
        Func<CancellationToken, Task<string?>> Step(string name, string? problem = null) => _ => {
            called.Add(name);
            return Task.FromResult(problem);
        };
        var receiptPath = Path.Combine(root, "failure", "component-cleanup.json");
        var blocked = await ManagedComponentCleanup.RunAsync([("frp", Step("frp"))],
            Path.Combine(root, "late-block", "component-cleanup.json"), default, () => false);
        TestAssert.Assert(!blocked.Succeeded && called.Count == 0 &&
            blocked.Execution?.Failed.Single().Stage == UninstallExecutionStage.VerifyRetainedIndependence &&
            blocked.Execution.NotExecuted.Count == 2, "A late guard failure reached a component.");
        var failed = await ManagedComponentCleanup.RunAsync([
            ("smb", Step("smb")), ("nginx", Step("nginx", "ownership_conflict")), ("frp", Step("frp"))
        ], receiptPath, default);
        TestAssert.Assert(!failed.Succeeded && called.SequenceEqual(["smb", "nginx"]),
            "Cleanup continued deleting components after an ownership failure.");
        var persisted = JsonSerializer.Deserialize<ComponentCleanupReceipt>(await File.ReadAllTextAsync(receiptPath))!;
        TestAssert.Assert(!persisted.Succeeded && persisted.Components.Count == 2
            && persisted.Components[1].ProblemCode == "ownership_conflict", "Failed cleanup lost its durable receipt.");
        TestAssert.Assert(persisted.Execution is { Succeeded: false } failure &&
            failure.PlanId == failed.OperationId.ToString("D") && failure.PlanRevision.Length == 64 &&
            failure.Failed.Single() is { Stage: UninstallExecutionStage.ProcessExplicitComponents, TargetId: "nginx" } &&
            failure.NotExecuted.Select(item => item.TargetId).SequenceEqual(["nginx", "frp", "frp"]),
            "Failed component execution did not preserve ordered checkpoints.");
        TestAssert.Assert(persisted.OperationId != Guid.Empty && persisted.OperationId == failed.OperationId,
            "Failed cleanup lost its operation identity.");
        try { failed.Confirmation(); throw new IOException("Failed cleanup emitted a success confirmation."); }
        catch (InvalidOperationException) { }
        var pending = Path.Combine(root, "failure", "pending-transaction.json");
        TestAssert.Assert(!File.Exists(pending), "A known refusal must retain the failure receipt without a pending marker.");
        called.Clear();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = ManagedComponentCleanup.RunAsync([
            ("nginx", Step("nginx")), ("frp", async token => {
                first.SetResult();
                await resume.Task.WaitAsync(token);
                return null;
            })
        ], receiptPath, default);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var interim = JsonSerializer.Deserialize<ComponentCleanupReceipt>(await File.ReadAllTextAsync(receiptPath))!;
        var intent = await File.ReadAllTextAsync(pending);
        TestAssert.Assert(interim.OperationId != failed.OperationId &&
            JsonDocument.Parse(intent).RootElement.GetProperty("OperationId").GetGuid() == interim.OperationId,
            "Pending intent and partial cleanup must share a fresh operation ID.");
        TestAssert.Assert(!interim.Succeeded && interim.Components.Single() is { Component: "nginx", Succeeded: true }
            && intent.Contains("nginx") && intent.Contains("frp"), "Partial cleanup published success or lost its intent.");
        try
        {
            await ManagedComponentCleanup.RunAsync([("mihomo", Step("mihomo"))], receiptPath, default);
            throw new InvalidOperationException("Concurrent cleanup displaced its predecessor.");
        }
        catch (IOException) { }
        TestAssert.Assert(called.SequenceEqual(["nginx"]) && await File.ReadAllTextAsync(pending) == intent,
            "Concurrent cleanup changed the recorded targets.");
        resume.SetResult();
        var settled = await active;
        TestAssert.Assert(settled.Execution is { Succeeded: true } execution &&
            execution.PlanRevision == JsonDocument.Parse(intent).RootElement.GetProperty("PlanRevision").GetString() &&
            execution.Completed.Select(s => s.Stage).SequenceEqual([
                UninstallExecutionStage.FreezeConflictingWrites, UninstallExecutionStage.ReverifyPlanRevision,
                UninstallExecutionStage.VerifyRetainedIndependence, UninstallExecutionStage.ProcessExplicitComponents,
                UninstallExecutionStage.VerifyComponentReceipts, UninstallExecutionStage.ProcessExplicitComponents,
                UninstallExecutionStage.VerifyComponentReceipts]) &&
            execution.Failed.Count == 0 && execution.NotExecuted.Count == 0,
            "Cleanup was not bound to the original component-only execution plan.");
        TestAssert.Assert(settled.Succeeded && !File.Exists(pending), "Settled cleanup remained pending.");
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(receiptPath)));
        TestAssert.Assert(settled.OperationId == interim.OperationId && settled.Confirmation() == "cleanup-ok " + digest,
            "The final confirmation did not bind the exact persisted operation and steps.");
        try
        {
            (settled with { OperationId = Guid.NewGuid() }).Confirmation();
            throw new IOException("A different operation reused the completed plan.");
        }
        catch (InvalidOperationException) { }
        called.Clear();
        var successful = await ManagedComponentCleanup.RunAsync([
            ("smb", Step("smb")), ("nginx", Step("nginx")), ("frp", Step("frp")), ("mihomo", Step("mihomo"))
        ], Path.Combine(root, "success", "component-cleanup.json"), default);
        TestAssert.Assert(successful.Succeeded && called.SequenceEqual(["smb", "nginx", "frp", "mihomo"]),
            "Cleanup success omitted a component or changed its order.");
        var exception = await ManagedComponentCleanup.RunAsync([
            ("smb", (Func<CancellationToken, Task<string?>>)(_ => throw new IOException("secret fixture details")))
        ], Path.Combine(root, "exception", "component-cleanup.json"), default);
        TestAssert.Assert(!exception.Succeeded && exception.Components[0].ProblemCode == "deployment.component_cleanup_failed",
            "Unexpected cleanup failure was treated as success or exposed exception details.");
        var interrupted = Path.Combine(root, "exception", "pending-transaction.json");
        TestAssert.Assert(File.Exists(interrupted), "Lost acknowledgement must block automatic retry.");
        called.Clear();
        try
        {
            await ManagedComponentCleanup.RunAsync([("frp", Step("frp"))],
                Path.Combine(root, "exception", "component-cleanup.json"), default);
            throw new InvalidOperationException("Interrupted cleanup was replayed.");
        }
        catch (IOException) { }
        foreach (var marker in new[] { true, false })
        foreach (var replace in new[] { true, false })
        {
            var folder = Path.Combine(root, $"changed-{marker}-{replace}");
            var output = Path.Combine(folder, "component-cleanup.json");
            var intentFile = Path.Combine(folder, "pending-transaction.json");
            var evidence = marker ? intentFile : output;
            byte[]? modified = null;
            async Task<string?> ChangeEvidence(CancellationToken ct)
            {
                modified = await File.ReadAllBytesAsync(evidence, ct);
                if (replace)
                {
                    // Preserve the bytes but substitute another file object.
                    File.Move(evidence, evidence + ".old");
                }
                else modified[0] ^= 1;
                await File.WriteAllBytesAsync(evidence, modified, ct);
                return null;
            }
            try
            {
                await ManagedComponentCleanup.RunAsync([("nginx", ChangeEvidence), ("frp", Step("frp"))], output, default);
                throw new InvalidOperationException("Changed transaction evidence authorized another removal.");
            }
            catch (IOException) { }
            TestAssert.Assert(called.Count == 0 && modified != null && File.Exists(intentFile) &&
                (await File.ReadAllBytesAsync(evidence)).SequenceEqual(modified),
                "Cleanup displaced modified evidence or continued after drift.");
        }
        var invalidPath = Path.Combine(root, "unwritable", "receipt.json");
        Directory.CreateDirectory(invalidPath);
        try
        {
            await ManagedComponentCleanup.RunAsync([("frp", Step("frp"))], invalidPath, default);
            throw new InvalidOperationException("Cleanup without a writable receipt was accepted.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        TestAssert.Assert(called.Count == 0, "Cleanup ran before a durable checkpoint.");
    }
}
