using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Server.FileServices;

internal static class SmbReadChecks
{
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
            await Refuses(() => linux.ReadManagedSharesAsync(CancellationToken.None));
            await Refuses(() => linux.ReadUsersAsync(CancellationToken.None));
            await Refuses(() => windows.ObserveSharesAsync(CancellationToken.None));
        }
        transport.Result = new(true, OutputBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes("[]")));
        TestAssert.Assert((await linux.ReadManagedSharesAsync(CancellationToken.None)).Count == 0, "Explicit valid empty list should be accepted.");
        await Refuses(() => windows.ObserveSharesAsync(default));
        var missing = await linux.ObserveSharesAsync(default);
        TestAssert.Assert(missing.Summary.Outcome == RelaxKonOS.Protocol.Common.ObservationOutcome.Unavailable &&
            transport.Requests.Last().Operation == PrivilegedOperationKind.SmbObserveLinuxShares,
            "Ordinary Samba discovery accepted a private array or used the private write inventory.");
        var row = new FileShareDto("Team", "Team", @"D:\Team", null, false, true, false, [], false);
        var partial = new SmbWindowsInventory(false, [new(row, SmbDaclState.Unreadable, null, false, false, uint.MaxValue, 0, false)]);
        transport.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(partial)));
        var observed = await windows.ObserveSharesAsync(default);
        TestAssert.Assert(!observed.Complete && observed.Items.Single().Share.Name == "Team" &&
            transport.Requests.Last().Operation == PrivilegedOperationKind.SmbObserveWindowsShares,
            "Windows partial inventory was lost or routed through a managed file read.");
        var incomplete = JsonSerializer.SerializeToNode(partial)!;
        var item = incomplete["Items"]![0]!.AsObject();
        item.Remove(nameof(SmbWindowsItem.PermissionProjectionLossless));
        transport.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(incomplete)));
        await Refuses(() => windows.ObserveSharesAsync(default));
        item[nameof(SmbWindowsItem.PermissionProjectionLossless)] = true;
        transport.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(incomplete)));
        await Refuses(() => windows.ObserveSharesAsync(default));
        var directory = Directory.CreateTempSubdirectory("smb-read-failure-");
        try
        {
            transport.Result = new(false, ProblemCode: PrivilegedProblemCode.HelperUnavailable);
            transport.Requests.Clear();
            var provider = new LinuxSambaFileServiceProvider(linux);
            await Refuses(() => provider.CreateShareAsync(new("NewShare", directory.FullName, null, false, true, false, []), Guid.NewGuid(), CancellationToken.None));
            TestAssert.Assert(transport.Requests.All(request => request.Operation == PrivilegedOperationKind.SmbReadManagedConfiguration),
                "A failed shared configuration read must not send a replacement configuration to the Helper.");
        }
        finally { directory.Delete(); }
        await ManagedBoundaryAsync(linux, transport);
        await SambaPublicationChecks.RunAsync();
        Console.WriteLine("SMB exact wire and failed-read protection checks passed.");
    }
    private static async Task ManagedBoundaryAsync(LinuxSambaPlatformAdapter adapter, Transport transport)
    {
        var first = new FileShareDto("one", "Team", "/srv/team", null, false, true, false, [], true);
        var other = first with { Id = "two", Name = "Unrelated", Path = "/srv/unrelated" };
        Task<FileServiceOperationResultDto> Update(Guid operationId) =>
            adapter.ChangeManagedShareAsync(SmbLinuxChangeKind.Update, first.Id, first with { Description = "new" }, operationId, default);
        void Respond(params FileShareDto[] items)
        {
            transport.Requests.Clear();
            transport.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(items)));
        }

        foreach (var foreign in new[] { other with { Managed = false }, other with { Drifted = true },
            other with { Id = first.Id }, other with { Name = "team" } })
        {
            Respond(first, foreign);
            var rejected = await Update(Guid.NewGuid());
            TestAssert.Assert(!rejected.Succeeded && transport.Requests is [{ Operation: PrivilegedOperationKind.SmbReadManagedConfiguration }],
                "An ambiguous or mixed baseline must not reach a privileged share mutation.");
        }

        Respond(first, other);
        var id = Guid.NewGuid();
        transport.WriteReceipt = new(id, true);
        var result = await Update(id);
        var sent = transport.Requests.Last();
        var wire = JsonSerializer.Serialize(sent);
        TestAssert.Assert(result.Succeeded && result.ConfigurationOnly && sent.Operation == PrivilegedOperationKind.SmbChangeLinuxShare
            && sent.OperationId == id && sent.SmbLinuxChange is { Kind: SmbLinuxChangeKind.Update, Id: "one", Replacement.Description: "new" }
            && !wire.Contains("Unrelated") && !wire.Contains("/srv/unrelated"), "A single update carries no unrelated share content.");
        transport.WriteReceipt = new(Guid.NewGuid(), false);
        TestAssert.Assert(!(await Update(id)).Succeeded,
            "Mismatched Linux write receipt was accepted.");
        transport.WriteReceipt = null;
        TestAssert.Assert(!(await Update(id)).Succeeded,
            "A missing Linux write receipt was accepted.");
        var baseline = SambaShareConfiguration.Serialize([SmbLinuxShareChange.ToRequest(first), SmbLinuxShareChange.ToRequest(other)]);
        var change = JsonSerializer.Deserialize<PrivilegedOperationRequest>(wire)!.SmbLinuxChange!;
        string Apply(string text, SmbLinuxShareChange request) =>
            SambaShareConfiguration.Change(Encoding.UTF8.GetBytes(text), request, _ => true);
        void Reject(string text, SmbLinuxShareChange request)
        {
            try { Apply(text, request); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Unsafe Samba replacement accepted.");
        }
        Reject("[External]\npath = /external\n" + baseline, change);
        Reject(baseline.Replace("SMB2", "SMB3"), change);
        Reject(baseline.Replace("/srv/unrelated", "/changed"), change);
        Reject(baseline, change with { Kind = (SmbLinuxChangeKind)3, Replacement = null });
        var update = change with { Kind = SmbLinuxChangeKind.Update,
            Replacement = SmbLinuxShareChange.ToRequest(first with { Description = "new" }) };
        TestAssert.Assert(Apply(baseline, update) == baseline.Replace("[Team]\npath = /srv/team\n# relaxkonos-read-only:no\nread only = no\navailable = yes\nguest ok = no\n",
            "[Team]\npath = /srv/team\n# relaxkonos-read-only:no\nread only = no\navailable = yes\nguest ok = no\ncomment = new\n"),
            "An update may only affect the requested section.");
        Reject(baseline, update with { Replacement = update.Replacement! with { GuestAllowed = true } });
        Reject(baseline, update with { Replacement = update.Replacement! with { Name = "unrelated" } });
        Reject(baseline, update with { Id = "two" });
        var create = new SmbLinuxShareChange(SmbLinuxChangeKind.Create, "three", change.ExpectedRevision,
            SmbLinuxShareChange.ToRequest(first with { Id = "three", Name = "New" }));
        TestAssert.Assert(Apply(baseline, create).Contains("[New]"), "Create must add a single reviewed definition.");
        Console.WriteLine("PASS Samba single-target mutation, drift, foreign rows and global policy isolation.");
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
        internal SmbLinuxWriteReceipt? WriteReceipt;
        internal List<PrivilegedOperationRequest> Requests = [];
        public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (request.Operation == PrivilegedOperationKind.SmbChangeLinuxShare)
                return Task.FromResult(new PrivilegedOperationResult(true, OutputBase64: WriteReceipt == null ? null :
                    Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(WriteReceipt))));
            return Task.FromResult(Result);
        }
    }
}
