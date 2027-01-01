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
    internal static void CheckRegistryReader()
    {
        // Exercise the same HKLM view and ACL path as the two workers without
        // provisioning a policy, reading user data or logging registry contents.
        const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion";
        const string name = "ProgramFilesDir";
        TestAssert.Assert(!string.IsNullOrWhiteSpace(
            WindowsMachinePolicy.Read<string>(path, name, RegistryValueKind.String)), "Trusted machine read.");
        TestAssert.Assert(WindowsMachinePolicy.Read<string>(path, Guid.NewGuid().ToString("N"),
            RegistryValueKind.String) is null, "Absent machine value.");
        try
        {
            WindowsMachinePolicy.Read<string[]>(path, name, RegistryValueKind.MultiString);
            throw new InvalidOperationException("Wrong registry value kind accepted.");
        }
        catch (InvalidDataException) { }
        Console.WriteLine("PASS native HKLM Registry64 trusted read, absent value and type mismatch");
        CheckMachinePolicy();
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
            // Decode the native REG_MULTI_SZ from disposable storage. This
            // user-writable key must never qualify as a trusted machine source.
            static WindowsInboundRecovery.Source? ParseValue(Microsoft.Win32.RegistryKey handle) =>
                WindowsInboundRecovery.Parse((string[]?)handle.GetValue(name));

            void Reject(string[] rows)
            {
                key.SetValue(name, rows, RegistryValueKind.MultiString);
                try { ParseValue(key); }
                catch (InvalidDataException) { return; }
                throw new InvalidOperationException("Invalid recovery policy accepted.");
            }

            key.SetValue("Other", 1);
            TestAssert.Assert(ParseValue(key) is null, "Missing policy.");
            var id = instance.ToString("D");
            var pin = new string('A', 64);
            var checkpoint = "RK-INBOUND-1-" + pin;
            Reject(new[] { id });
            Reject(new[] { Guid.Empty.ToString("D"), checkpoint });
            Reject(new[] { id, checkpoint, pin });
            Reject(new[] { id, checkpoint, checkpoint });
            var url = $"https://keeper.example.org/v1/inbound/{id}/latest";
            Reject(new[] { id, url, pin.ToLowerInvariant() });
            key.SetValue(name, new[] { id, checkpoint });
            try
            {
                WindowsMachinePolicy.Read<string[]>(key, name, RegistryValueKind.MultiString);
                throw new InvalidOperationException("User-writable registry policy accepted.");
            }
            catch (InvalidDataException) { }
            Console.WriteLine("PASS Windows native registry rejected a user-writable inbound policy with valid contents");
            var manual = ParseValue(key);
            TestAssert.Assert(manual == new WindowsInboundRecovery.Source(instance, checkpoint, null, null, null),
                "Manual policy.");
            key.SetValue(name, new[] { id, url, pin });
            using var peer = root.OpenSubKey(path)!;
            var source = ParseValue(peer);
            TestAssert.Assert(source != manual && source == ParseValue(key) &&
                source == new WindowsInboundRecovery.Source(instance, null, url, pin, null), "Source changed.");
            key.SetValue(name, new[] { id, url, pin, "AQ==" });
            TestAssert.Assert(ParseValue(peer)?.Authority == "AQ==", "CA change.");
            key.DeleteValue(name);
            TestAssert.Assert(ParseValue(peer) is null, "Unexpected retained policy.");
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
