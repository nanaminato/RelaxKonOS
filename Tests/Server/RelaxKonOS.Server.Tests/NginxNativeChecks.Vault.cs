using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    private static async Task VaultAsync(DirectoryInfo sandbox, string root, string entry, NginxDirectorySource source,
        NginxGraph graph)
    {
        var directory = sandbox.CreateSubdirectory("recovery").FullName;
        var keys = sandbox.CreateSubdirectory("keys");
        NginxRecoveryVault Open(string path, string executor = "executor") =>
            new(path, "host", executor, DataProtectionProvider.Create(keys), TimeProvider.System);
        var id = Guid.NewGuid();
        var site = NginxSiteProjection.From(graph, default).Sites.Single();
        var port = site.Listeners.Single().Directive.Arguments.Single();
        var patch = NginxDocumentPatch.Update(site, [new(port, "8444")], default);
        var candidate = await new NginxConfigurationReader(new NginxChangePlanner.Overlay(source, patch), TimeProvider.System)
            .ReadGraphAsync("instance", entry, default);
        var plan = new NginxPlannedChange(patch, new SiteChangePreview("fixture", DateTimeOffset.UtcNow.AddMinutes(5),
            graph.Revision!, 1, 1, [], false), graph.Revision!, [], [], new("instance", entry, candidate.Revision!));
        var proof = NativeSiteProof.From(plan);
        var original = await source.CaptureAsync(patch.Origin.Path, default);
        var vault = Open(directory);
        async Task Deny(Func<Task> action)
        {
            try { await action(); }
            catch (Exception e) when (e is CryptographicException or UnauthorizedAccessException
                or InvalidDataException or IOException) { return; }
            throw new Exception("Unexpected access to protected recovery material.");
        }

        await Deny(() => Open(root).SaveAsync(id, source, plan, default));
        await Deny(() => Open(Path.GetDirectoryName(patch.Origin.Path)!).SaveAsync(id, source, plan, default));
        var saved = await vault.SaveAsync(id, source, plan, default);
        if (OperatingSystem.IsWindows()) await WindowsTransactionAsync(source, saved, patch);
        var path = Path.Combine(directory, id.ToString("N") + ".sealed");
        var encrypted = await File.ReadAllBytesAsync(path);
        TestAssert.Assert(encrypted.AsSpan().IndexOf(original.Bytes) < 0
            && encrypted.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(patch.Origin.Path)) < 0,
            "Backup contains neither plaintext source nor target.");
        if (OperatingSystem.IsWindows())
        {
            var acl = new FileInfo(path).GetAccessControl();
            var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier));
            using var current = WindowsIdentity.GetCurrent();
            TestAssert.Assert(acl.AreAccessRulesProtected && rules.Count == 1
                && rules[0].IdentityReference.Equals(current.User), "Only the current executor has a file ACE.");
        }
        if (OperatingSystem.IsLinux())
            TestAssert.Assert(File.GetUnixFileMode(path) == (UnixFileMode.UserRead | UnixFileMode.UserWrite),
                "Snapshot mode must exclude group and world.");

        await Deny(() => vault.SaveAsync(id, source, plan, default));
        var reopened = Open(directory);
        var restored = await reopened.ReadAsync(id, proof, default);
        TestAssert.Assert(restored.CapturedAt == saved.CapturedAt && restored.Path == patch.Origin.Path
            && restored.Original.Bytes.AsSpan().SequenceEqual(original.Bytes)
            && restored.Original.Security == original.Security && restored.Original.PathStamp == original.PathStamp
            && (await new NginxConfigurationReader(source, TimeProvider.System)
                .ReadGraphAsync("instance", entry, default)).Revision == graph.Revision,
            "Protected backup survives a fresh key provider without changing the native graph.");
        await Deny(() => Open(directory, "other").ReadAsync(id, proof, default));
        await Deny(() => reopened.ReadAsync(id, proof with { Running = true }, default));
        var other = Guid.NewGuid();
        File.Copy(path, Path.Combine(directory, other.ToString("N") + ".sealed"));
        await Deny(() => reopened.ReadAsync(other, proof, default));
        async Task CheckBlockedAsync(Action<string> disrupt)
        {
            var operation = Guid.NewGuid();
            var platform = new TempPlatform(patch.Origin.Path);
            var execution = new NginxLocalSiteExecution(operation, source, vault, platform, TimeProvider.System);
            TestAssert.Assert(await execution.PrepareAsync(plan, default), "The temporary target was prepared.");
            disrupt(Path.Combine(directory, operation.ToString("N") + ".sealed"));
            TestAssert.Assert(await execution.ExchangeAsync(false, default) == SiteExchange.Conflict
                && platform.Calls is ["prepare"], "A changed target or unavailable snapshot must block dispatch.");
        }
        await CheckBlockedAsync(File.Delete);
        if (OperatingSystem.IsWindows())
        {
            var attributes = File.GetAttributes(patch.Origin.Path);
            try { await CheckBlockedAsync(_ => File.SetAttributes(patch.Origin.Path, attributes ^ FileAttributes.Hidden)); }
            finally { File.SetAttributes(patch.Origin.Path, attributes); }
        }
        if (OperatingSystem.IsLinux())
        {
            var mode = File.GetUnixFileMode(patch.Origin.Path);
            try { await CheckBlockedAsync(_ => File.SetUnixFileMode(patch.Origin.Path, mode ^ UnixFileMode.UserExecute)); }
            finally { File.SetUnixFileMode(patch.Origin.Path, mode); }
        }
        encrypted[^1] ^= 1;
        await File.WriteAllBytesAsync(path, encrypted);
        await Deny(() => reopened.ReadAsync(id, proof, default));
    }
}
