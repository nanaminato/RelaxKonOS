using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Server.FileServices;
using ShareReferences = RelaxKonOS.Server.FileServices.ShareReferences;

internal static class SmbReadChecks
{
    internal static async Task ReadWindowsAsync(string executable)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var transport = new FileServicesLiveChecks.OneShotHelper(executable);
        var helper = new PrivilegedSmbOperations(transport);
        var adapter = new WindowsSmbPlatformAdapter(helper);
        foreach (var invalid in new[]
        {
            new PrivilegedOperationRequest(PrivilegedOperationKind.SmbObserveWindowsShares),
            new PrivilegedOperationRequest(PrivilegedOperationKind.SmbObserveWindowsShares, OperationId: Guid.NewGuid(), Path: "unexpected")
        })
        {
            var rejected = await transport.ExecuteAsync(invalid, deadline.Token);
            TestAssert.Assert(!rejected.Success && rejected.ProblemCode == PrivilegedProblemCode.InvalidRequest,
                "Malformed Windows SMB observation accepted.");
        }
        Console.WriteLine("PASS Windows SMB Helper refuses missing operation IDs and caller-selected paths.");
        var inventory = await adapter.ObserveSharesAsync(deadline.Token);
        Console.WriteLine($"Windows SMB read-only observation complete={inventory.Complete} rows={inventory.Items.Count} " +
            $"readable={inventory.Items.Count(item => item.Dacl != SmbDaclState.Unreadable)}");
        TestAssert.Assert(inventory.Complete, "Incomplete native Windows share inventory.");
        var temporary = Directory.CreateTempSubdirectory("smb-native-ledger-");
        try
        {
            var path = Path.Combine(temporary.FullName, "host.db");
            var connection = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path, Pooling = false };
            await HostGlobalMigrationRunner.MigrateAsync(connection.ToString(), deadline.Token);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:Provider"] = "sqlite", ["Storage:DatabasePath"] = path
            }).Build();
            var creationKeys = new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider();
            WindowsSmbOwnershipLedger Open() => new(config, new TestHostEnvironment(temporary.FullName), creationKeys);
            await ShareReadSessionChecks.CheckNativeCallerAsync(transport, Open(), deadline.Token);
            var provider = new WindowsSmbFileServiceProvider(adapter, Open());
            var before = await provider.ObserveSharesAsync(deadline.Token);
            TestAssert.Assert(before.Summary.Sources.Single(s => s.SourceId == "windows.ownership").Status ==
                ObservationSourceStatus.Succeeded, "Empty SMB ledger not readable.");
            var name = "Reserved-" + Guid.NewGuid().ToString("N");
            foreach (var invalidName in new[] { "trailing.", "trailing ", "invalid/name", "x\ny", new string('a', 81) })
                TestAssert.Assert(!await Open().TryReserveCreationAsync(invalidName,
                    WindowsSmbOwnershipLedger.PathHash(temporary.FullName), Guid.NewGuid(), deadline.Token),
                    "An invalid creation name reached the Windows ownership ledger.");
            var revision = ShareReferences.CreationRevision(before, name);
            var operation = Guid.NewGuid();
            TestAssert.Assert(await Open().TryReserveCreationAsync(name, WindowsSmbOwnershipLedger.PathHash(temporary.FullName),
                operation, deadline.Token), "Could not reserve an isolated SMB name.");
            var reserved = await Open().GetAsync(name, deadline.Token) ?? throw new InvalidDataException();
            var publicView = await provider.ObserveSharesAsync(deadline.Token);
            var privateView = await provider.ObserveParentAsync(reserved, deadline.Token);
            var replaced = reserved with { PathHash = new string('0', 64) };
            var wrongView = await provider.ObserveParentAsync(replaced, deadline.Token);
            var other = Guid.NewGuid();
            var foreign = reserved with { CreationOperation = other, PendingOperation = other };
            var foreignView = await provider.ObserveParentAsync(foreign, deadline.Token);
            TestAssert.Assert(ShareReferences.CreationRevision(publicView, name) == null &&
                ShareReferences.CreationRevision(privateView, name) == revision &&
                ShareReferences.CreationRevision(wrongView, name) == null &&
                ShareReferences.CreationRevision(foreignView, name) == null &&
                !await Open().TryReleaseUnsentAsync(foreign, deadline.Token) &&
                !await Open().TryReleaseUnsentAsync(replaced, deadline.Token) &&
                await Open().GetAsync(name, deadline.Token) == reserved &&
                await Open().TryReleaseUnsentAsync(reserved, deadline.Token) &&
                await Open().GetAsync(name, deadline.Token) == null &&
                ShareReferences.CreationRevision(await provider.ObserveSharesAsync(deadline.Token), name) == revision,
                "Isolated SMB reservation suppressed unrelated evidence or lost its original parent.");
            Console.WriteLine($"PASS Windows native parent and private SQLite reservation: " +
                $"complete={revision != null}, changed operation and path refused, exact release restored previous coverage.");
            await using var db = new Microsoft.Data.Sqlite.SqliteConnection(connection.ToString());
            await db.OpenAsync(deadline.Token);
            await using var insert = db.CreateCommand();
            insert.CommandText = """
                INSERT INTO smb_windows_ownership_ledger
                    (share_id,share_name,path_hash,snapshot_hash,reconciliation_required,updated_at,normalized_name,creation_operation,creation_snapshot)
                VALUES ('fixture','fixture',$hash,$hash,0,CURRENT_TIMESTAMP,'FIXTURE',$id,$hash || char(0) || 'hidden')
                """;
            insert.Parameters.AddWithValue("$hash", new string('B', 64));
            var creation = Guid.NewGuid();
            insert.Parameters.AddWithValue("$id", creation.ToString("N"));
            await insert.ExecuteNonQueryAsync(deadline.Token);
            await VerifyCorruptReceiptAsync();
            insert.CommandText = "UPDATE smb_windows_ownership_ledger SET creation_snapshot=snapshot_hash WHERE share_id='fixture'";
            TestAssert.Assert(await insert.ExecuteNonQueryAsync(deadline.Token) == 1, "Missing synthetic ownership.");
            var missing = await provider.ObserveSharesAsync(deadline.Token);
            TestAssert.Assert(missing.Summary.Outcome == ObservationOutcome.Partial &&
                missing.Summary.Sources.Single(s => s.SourceId == "windows.ownership").Status == ObservationSourceStatus.Failed &&
                missing.Items.All(i => i.Ownership == ShareOwnershipEvidence.Unknown && !i.Resource.Value.Managed),
                "A syntactically valid row without its protected creation was accepted.");
            insert.CommandText = "DELETE FROM smb_windows_ownership_ledger WHERE share_id='fixture'";
            var hash = new string('B', 64);
            TestAssert.Assert(await insert.ExecuteNonQueryAsync(deadline.Token) == 1 &&
                await Open().TryReserveCreationAsync("fixture", hash, creation, deadline.Token) &&
                await Open().TryCompleteAsync(new("fixture", "fixture", hash, "", true, creation, null, creation),
                    hash, deadline.Token), "Cannot prepare an authenticated isolated ledger.");
            TestAssert.Assert((await provider.ObserveSharesAsync(deadline.Token)).Summary.Sources
                .Single(s => s.SourceId == "windows.ownership").Status == ObservationSourceStatus.Failed,
                "A protected state without a creation journal authorized ownership.");
            await ShareJournalChecks.RecordCreationAsync(new(config, new TestHostEnvironment(temporary.FullName), creationKeys),
                creation, "fixture", new string('B', 64), new string('B', 64));
            var authenticated = await provider.ObserveSharesAsync(deadline.Token);
            TestAssert.Assert(authenticated.Summary.Sources.Single(s => s.SourceId == "windows.ownership").Status ==
                ObservationSourceStatus.Succeeded && (await Open().ListAsync(deadline.Token)).Count == 1,
                "The isolated protected creation receipt was not recognized.");
            Console.WriteLine("PASS native Windows inventory preserved while private ledger rejected missing proof and accepted bound operation.");
            insert.CommandText = """
                UPDATE smb_windows_ownership_ledger SET share_id='fixture.', share_name='fixture.',
                    normalized_name='FIXTURE.', creation_snapshot=snapshot_hash WHERE share_id='fixture'
                """;
            TestAssert.Assert(await insert.ExecuteNonQueryAsync(deadline.Token) == 1, "Missing test receipt.");
            await VerifyCorruptReceiptAsync();
            var digest = new string('B', 64);
            var invalidRecord = new WindowsSmbOwnershipRecord("fixture.", "fixture.", digest, digest, false, creation, digest, null);
            TestAssert.Assert(!await Open().TryBeginChangeAsync(invalidRecord, Guid.NewGuid(), deadline.Token),
                "A corrupt share name authorized a change.");
            insert.CommandText = """
                UPDATE smb_windows_ownership_ledger SET reconciliation_required=1, pending_operation=$id,
                    creation_snapshot=NULL, snapshot_hash='' WHERE share_id='fixture.'
                """;
            TestAssert.Assert(await insert.ExecuteNonQueryAsync(deadline.Token) == 1, "Missing pending fixture.");
            var invalidReservation = invalidRecord with { ReconciliationRequired = true, PendingOperation = creation,
                SnapshotHash = "", CreationSnapshot = null };
            TestAssert.Assert(!await Open().TryReleaseUnsentAsync(invalidReservation, deadline.Token) &&
                !await Open().TryCompleteAsync(invalidReservation, digest, deadline.Token),
                "An invalid reservation was removed or completed.");
            Console.WriteLine("PASS Windows SMB invalid names rejected at reservation, observation, change, release, completion and purge preflight.");

            async Task VerifyCorruptReceiptAsync()
            {
                await using var check = db.CreateCommand();
                try
                {
                    WindowsSmbOwnershipLedger.Settled(check);
                    throw new InvalidOperationException("Invalid ownership receipt accepted by purge preflight.");
                }
                catch (InvalidDataException) { }
                var after = await provider.ObserveSharesAsync(deadline.Token);
                TestAssert.Assert(after.Summary.Outcome == ObservationOutcome.Partial &&
                    after.Summary.Sources.Single(s => s.SourceId == "windows.netshare").Status == ObservationSourceStatus.Succeeded &&
                    after.Summary.Sources.Single(s => s.SourceId == "windows.ownership").Status == ObservationSourceStatus.Failed &&
                    after.Items.All(i => i.Ownership == ShareOwnershipEvidence.Unknown && !i.Resource.Value.Managed),
                    "Malformed ownership hid native observations or supplied ownership.");
                Console.WriteLine($"PASS Windows native inventory with corrupt private receipt: Partial, ownership Failed, rows={after.Items.Count}.");
            }
        }
        finally { temporary.Delete(recursive: true); }
    }

    internal static async Task RunAsync()
    {
        var json = JsonSerializer.Serialize(new FileServiceStatusDto(FileServiceProtocol.Smb, FileServiceRuntimeState.Running, null, true, true), RelaxKonOsJsonOptions.Default);
        using var document = JsonDocument.Parse(json);
        TestAssert.Assert(document.RootElement.GetProperty("protocol").GetString() == "smb" && document.RootElement.GetProperty("state").GetString() == "running",
            "SMB REST enums must follow the current shared camelCase serialization options.");
        var unit = new SambaServiceEntry("/etc/samba/smb.conf", 42, "instance", "smbd");
        var calls = new List<string>();
        Task<bool> Step(string name, bool result = true) { calls.Add(name); return Task.FromResult(result); }
        var stopped = await SambaMainConfiguration.VerifyAsync(unit with { Pid = 0 }, () => Step("current"),
            () => Step("reload"), () => Step("health"));
        TestAssert.Assert(stopped == SambaMainConfiguration.Publication.ConfigurationOnly && calls.SequenceEqual(["current"]),
            "Stopped Samba attempted a service action or claimed live verification.");
        calls.Clear();
        var running = await SambaMainConfiguration.VerifyAsync(unit, () => Step("current"), () => Step("reload"), () => Step("health"));
        TestAssert.Assert(running == SambaMainConfiguration.Publication.Reloaded &&
            calls.SequenceEqual(["current", "reload", "health", "current"]), "Reload skipped evidence or health checks.");
        calls.Clear();
        TestAssert.Assert(await SambaMainConfiguration.VerifyAsync(unit, () => Step("changed", false), () => Step("reload"),
            () => Step("health")) == SambaMainConfiguration.Publication.Changed && calls.SequenceEqual(["changed"]),
            "A replacement service was reloaded.");
        var transport = new Transport();
        var linux = new LinuxSambaPlatformAdapter(new PrivilegedSmbOperations(transport));
        var windows = new WindowsSmbPlatformAdapter(new PrivilegedSmbOperations(transport));
        foreach (var result in new[] { new PrivilegedOperationResult(false, ProblemCode: PrivilegedProblemCode.HelperUnavailable),
            new PrivilegedOperationResult(true), new PrivilegedOperationResult(true, OutputBase64: "invalid base64"),
            new PrivilegedOperationResult(true, OutputBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes("{broken"))) })
        {
            transport.Result = result;
            var failed = await linux.ObserveSharesAsync(default);
            TestAssert.Assert(failed.Summary.Outcome == RelaxKonOS.Protocol.Common.ObservationOutcome.Unavailable &&
                transport.Requests.Last().Operation == PrivilegedOperationKind.SmbObserveLinuxShares,
                "Failed native discovery must stay unavailable without private fallback.");
            await Refuses(() => linux.ReadUsersAsync(CancellationToken.None));
            await Refuses(() => windows.ObserveSharesAsync(CancellationToken.None));
        }
        transport.Result = new(true, OutputBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes("[]")));
        TestAssert.Assert(!Enum.IsDefined(PrivilegedOperationKind.SmbServiceAction + 1) &&
            PrivilegedOperationKind.SmbReadUsers == PrivilegedOperationKind.SmbServiceAction + 2,
            "Retired private Samba inventory slot was reused.");
        await Refuses(() => windows.ObserveSharesAsync(default));
        var missing = await linux.ObserveSharesAsync(default);
        TestAssert.Assert(missing.Summary.Outcome == RelaxKonOS.Protocol.Common.ObservationOutcome.Unavailable &&
            transport.Requests.Last().Operation == PrivilegedOperationKind.SmbObserveLinuxShares,
            "Ordinary Samba discovery accepted a private array or used the private write inventory.");
        var row = new FileShareDto("Team", "Team", @"D:\Team", null, false, true, false, [], false);
        var partial = new SmbWindowsInventory(false, [new(row, SmbDaclState.Unreadable, null, false, false, uint.MaxValue, 0, false, null)]);
        transport.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(partial)));
        var observed = await windows.ObserveSharesAsync(default);
        TestAssert.Assert(!observed.Complete && observed.Items.Single().Share.Name == "Team" &&
            transport.Requests.Last().Operation == PrivilegedOperationKind.SmbObserveWindowsShares,
            "Windows partial inventory was lost or routed through a managed file read.");
        var incomplete = JsonSerializer.SerializeToNode(partial)!;
        var item = incomplete["Items"]![0]!.AsObject();
        async Task RejectInventory()
        {
            transport.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(incomplete)));
            await Refuses(() => windows.ObserveSharesAsync(default));
        }
        foreach (var field in item.ToArray())
        {
            item.Remove(field.Key);
            await RejectInventory();
            item.Add(field.Key, field.Value);
        }
        var share = item["Share"]!.AsObject();
        foreach (var field in share.Where(pair => pair.Key is not ("diskFlags" or "drifted")).ToArray())
        {
            share.Remove(field.Key);
            await RejectInventory();
            share.Add(field.Key, field.Value);
        }
        share["managed"] = true;
        await RejectInventory();
        share["managed"] = false;
        item["HasDeny"] = true;
        await RejectInventory();
        item["HasDeny"] = false;
        item["Dacl"] = (int)SmbDaclState.Present;
        item["DescriptorHash"] = new string('A', 64);
        share["permissions"] = JsonSerializer.SerializeToNode(new[] { new FileSharePermissionDto("S-1-5-18", FileShareAccess.ReadWrite) });
        transport.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(incomplete)));
        await windows.ObserveSharesAsync(default);
        share["permissions"]![0]!.AsObject().Remove("access");
        await RejectInventory();
        share["permissions"]![0] = null;
        await RejectInventory();
        Console.WriteLine("PASS Windows SMB required observation fields, permission consistency and server-only ownership.");
        incomplete = JsonSerializer.SerializeToNode(partial)!;
        item = incomplete["Items"]![0]!.AsObject();
        item.Remove(nameof(SmbWindowsItem.DirectoryIdentity));
        transport.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(incomplete)));
        await Refuses(() => windows.ObserveSharesAsync(default));
        item[nameof(SmbWindowsItem.DirectoryIdentity)] = "not-a-directory-id";
        transport.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(incomplete)));
        await Refuses(() => windows.ObserveSharesAsync(default));
        item[nameof(SmbWindowsItem.DirectoryIdentity)] = null;
        item.Remove(nameof(SmbWindowsItem.PermissionProjectionLossless));
        transport.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(incomplete)));
        await Refuses(() => windows.ObserveSharesAsync(default));
        item[nameof(SmbWindowsItem.PermissionProjectionLossless)] = true;
        transport.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(incomplete)));
        await Refuses(() => windows.ObserveSharesAsync(default));
        TestAssert.Assert(typeof(PrivilegedOperationRequest).GetProperty("SmbLinuxChange") == null &&
            Enumerable.Range(1, 4).All(offset => !Enum.IsDefined(PrivilegedOperationKind.SmbReadUsers + offset)) &&
            PrivilegedOperationKind.SmbSetUserEnabled == PrivilegedOperationKind.SmbReadUsers + 5,
            "Retired Samba writes must stay unreachable without renumbering credential operations.");
        await SambaPublicationChecks.RunAsync();
        Console.WriteLine("SMB exact wire and failed-read protection checks passed.");
    }
    private static async Task Refuses<T>(Func<Task<T>> read)
    {
        var refused = false;
        try { await read(); }
        catch (FileServiceReadException) { refused = true; }
        TestAssert.Assert(refused, "Missing, failed, or malformed SMB configuration was treated as empty.");
    }
    private sealed class Transport : IPrivilegedOperationTransport
    {
        internal PrivilegedOperationResult Result = new(false, ProblemCode: PrivilegedProblemCode.HelperUnavailable);
        internal List<PrivilegedOperationRequest> Requests = [];
        public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Result);
        }
    }
}
