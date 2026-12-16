using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Server.Installations;
using System.Text.Json;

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

        using var services = new ServiceCollection().BuildServiceProvider();
        foreach (var personal in new[] { false, true })
        {
            var result = await ManagedComponentCleanup.RemoveAsync(services, Path.Combine(root, "policy", "receipt.json"),
                data, personal, default, "smb");
            TestAssert.Assert(result.Succeeded == personal && (personal ||
                result.Components.Single().ProblemCode == SmbCleanupInspection.Unknown), "SMB maintenance boundary changed.");
        }
    }

    public static async Task RunAsync(string root)
    {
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
        var failed = await ManagedComponentCleanup.RunAsync([
            ("smb", Step("smb")), ("nginx", Step("nginx", "ownership_conflict")), ("frp", Step("frp"))
        ], receiptPath, default);
        TestAssert.Assert(!failed.Succeeded && called.SequenceEqual(["smb", "nginx"]),
            "Cleanup continued deleting components after an ownership failure.");
        var persisted = JsonSerializer.Deserialize<ComponentCleanupReceipt>(await File.ReadAllTextAsync(receiptPath))!;
        TestAssert.Assert(!persisted.Succeeded && persisted.Components.Count == 2
            && persisted.Components[1].ProblemCode == "ownership_conflict", "Failed cleanup lost its durable receipt.");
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
    }
}
