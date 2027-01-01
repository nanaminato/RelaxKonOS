using System.Text;
using Microsoft.Win32;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Server.Secrets;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Startup;

internal static class InboundCheckpointChecks
{
    internal static async Task<byte[]> ExportAsync(ProxyServerStore store, bool valid = true)
    {
        using var output = new MemoryStream();
        var code = await InboundCheckpointCommand.ExecuteAsync(store, "export", Stream.Null, output, default);
        TestAssert.Assert(code == (valid ? 0 : 66) && output.Length == (valid ? 78 : 0), "Unexpected checkpoint export.");
        return output.ToArray();
    }

    internal static async Task VerifyAsync(ProxyServerStore store, byte[] reference, bool match)
    {
        using var output = new MemoryStream();
        using var input = new MemoryStream(reference);
        var code = await InboundCheckpointCommand.ExecuteAsync(store, "verify", input, output, default);
        TestAssert.Assert(code == (match ? 0 : 66) && output.Length == 0, "Incorrect inbound comparison or output.");
    }

    // Only used in run-inbound-checkpoint-linux.sh. Both generations are
    // synthetic and outside all service directories.
    internal static async Task WriteFixtureAsync()
    {
        if (Directory.GetCurrentDirectory() != "/work" || Environment.GetEnvironmentVariable("HOME") != "/work/home" ||
            !Guid.TryParseExact(Environment.GetEnvironmentVariable("Observability__InstanceId"), "D", out var instance) ||
            instance == Guid.Empty || Directory.Exists("old") || Directory.Exists("latest"))
            throw new InvalidOperationException();
        var services = new ServiceCollection().AddLogging();
        services.AddHostDataProtection();
        using var provider = services.BuildServiceProvider();
        var keys = provider.GetRequiredService<IDataProtectionProvider>();
        var item = new StoredCredential(Guid.NewGuid(), Guid.NewGuid(), "test", [], Guid.NewGuid().ToString("N"), true, null);
        foreach (var name in new[] { "old", "latest" })
        {
            var store = new ProxyServerStore(new TestProxyPaths(Path.GetFullPath(name)), keys, instance);
            await store.WriteAsync(ProxyServerState.Empty with { Credentials = [item with { Enabled = name == "old" }] }, default);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void CheckMachinePolicy()
    {
        const string name = "InboundRecovery";
        var instance = Guid.NewGuid();
        var path = @"Software\RelaxKonOS.Tests." + instance.ToString("N");
        using var root = Microsoft.Win32.RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var key = root.CreateSubKey(path);
        try
        {
            void Reject(object value, RegistryValueKind kind = RegistryValueKind.MultiString)
            {
                key.SetValue(name, value, kind);
                try { WindowsInboundRecovery.Read(key); }
                catch (InvalidDataException) { return; }
                throw new InvalidOperationException("Invalid recovery policy accepted.");
            }

            key.SetValue("Other", 1);
            TestAssert.Assert(WindowsInboundRecovery.Read(key) is null, "Missing policy.");
            var id = instance.ToString("D");
            var pin = new string('A', 64);
            var checkpoint = "RK-INBOUND-1-" + pin;
            Reject(checkpoint, RegistryValueKind.String);
            Reject(new[] { id });
            Reject(new[] { Guid.Empty.ToString("D"), checkpoint });
            Reject(new[] { id, checkpoint, pin });
            Reject(new[] { id, checkpoint, checkpoint });
            var url = $"https://keeper.example.org/v1/inbound/{id}/latest";
            Reject(new[] { id, url, pin.ToLowerInvariant() });
            key.SetValue(name, new[] { id, checkpoint });
            var manual = WindowsInboundRecovery.Read(key);
            TestAssert.Assert(manual == new WindowsInboundRecovery.Source(instance, checkpoint, null, null, null),
                "Manual policy.");
            key.SetValue(name, new[] { id, url, pin });
            using var peer = root.OpenSubKey(path)!;
            var source = WindowsInboundRecovery.Read(peer);
            TestAssert.Assert(source != manual && source == WindowsInboundRecovery.Read(key) &&
                source == new WindowsInboundRecovery.Source(instance, null, url, pin, null), "Source changed.");
            key.SetValue(name, new[] { id, url, pin, "AQ==" });
            TestAssert.Assert(WindowsInboundRecovery.Read(peer)?.Authority == "AQ==", "CA change.");
            key.DeleteValue(name);
            TestAssert.Assert(WindowsInboundRecovery.Read(peer) is null, "Unexpected retained policy.");
            Console.WriteLine("PASS Windows inbound recovery HKCU Registry64 policy changes, two handles, invalid inputs");
        }
        finally { root.DeleteSubKey(path); }
    }

    internal static async Task RunAsync()
    {
        if (OperatingSystem.IsWindows()) CheckMachinePolicy();
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new TestProxyPaths(root.FullName);
            var keys = new EphemeralDataProtectionProvider();
            var id = Guid.NewGuid();
            var store = new ProxyServerStore(paths, keys, id);
            var credential = new StoredCredential(Guid.NewGuid(), Guid.NewGuid(), "test", [],
                Guid.NewGuid().ToString("N"), true, null);
            var state = ProxyServerState.Empty with { Credentials = [credential] };
            await ExportAsync(store, false);
            TestAssert.Assert(!root.EnumerateFileSystemInfos().Any(), "Checkpoint initialized a missing store.");
            await store.WriteAsync(state, default);
            var original = await ExportAsync(store);
            var ledger = Path.Combine(ProxyServerStore.StateDirectory(paths), "proxy-server.protected");
            var names = new[] { ledger, ledger + ".expiry", Path.Combine(ProxyServerStore.AuthorityDirectory(paths), "proxy-server.head") };
            var snapshot = names.ToDictionary(path => path, File.ReadAllBytes);
            await store.WriteAsync(state with { Credentials = [credential with { Enabled = false }] }, default);
            var revoked = await ExportAsync(store);
            TestAssert.Assert(!original.SequenceEqual(revoked) && Encoding.ASCII.GetString(revoked).StartsWith("RK-INBOUND-1-"),
                "Revocation did not change external reference.");
            await VerifyAsync(store, revoked, true);
            await VerifyAsync(store, original, false);
            await VerifyAsync(store, revoked[..^1], false);
            await VerifyAsync(store, [.. revoked, 10], false);
            await ExportAsync(new ProxyServerStore(paths, keys, Guid.NewGuid()), false);
            await ExportAsync(new ProxyServerStore(paths, new EphemeralDataProtectionProvider(), id), false);
            var latest = names.ToDictionary(path => path, File.ReadAllBytes);
            void Restore(Dictionary<string, byte[]> files)
            {
                foreach (var (path, bytes) in files)
                {
                    File.Delete(path);
                    File.WriteAllBytes(path, bytes);
                }
            }
            Restore(snapshot);
            var restored = new ProxyServerStore(paths, keys, id);
            TestAssert.Assert((await restored.ReadAsync(default)).Credentials.Single().Enabled, "Expected coherent old snapshot.");
            await VerifyAsync(restored, revoked, false);
            await VerifyAsync(restored, original, true);
            Restore(latest);
            await VerifyAsync(restored, revoked, true);
            Console.WriteLine("PASS inbound external checkpoint rejects coherent pre-revocation rollback and foreign identity or keys.");
            File.WriteAllBytes(names[2], snapshot[names[2]]);
            await ExportAsync(restored, false);
            Restore(latest);
            File.Delete(ledger + ".expiry");
            await VerifyAsync(restored, revoked, true);
            TestAssert.Assert(!File.Exists(ledger + ".expiry"), "Inspection recreated an optional index.");
            File.WriteAllBytes(ledger + ".expiry", snapshot[ledger + ".expiry"]);
            await ExportAsync(restored, false);
            Restore(latest);
            File.Move(ledger, ledger + ".staged");
            await VerifyAsync(restored, revoked, false);
            TestAssert.Assert(!File.Exists(ledger) && File.Exists(ledger + ".staged"), "Inspection promoted a staged ledger.");
            File.Move(ledger + ".staged", ledger);
            await store.WriteAsync(state with { PendingPublicationOperationId = Guid.NewGuid() }, default);
            await ExportAsync(store, false);
            Console.WriteLine("PASS inbound checkpoint refuses missing, pending, staged and inconsistent generations without repair.");
        }
        finally { root.Delete(true); }
    }
}
