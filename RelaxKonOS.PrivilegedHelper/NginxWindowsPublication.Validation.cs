using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.PrivilegedHelper;

internal static partial class NginxWindowsPublication
{
    // Deliberately outside the platform install and data trees. Provisioned by the local administrator.
    private static readonly string Recovery = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RelaxKonOS-NginxNative");

    private static void VerifyPrivate(string path, bool directory)
    {
        RequirePrivateAcl(path, directory);
        if (!directory) _ = new NginxDirectorySource([Recovery]).Identify(path);
    }

    private static void RequirePrivateAcl(string path, bool directory)
    {
        WindowsModuleHostSecurity.RequireProtected(path);
        FileSystemSecurity acl = directory ? new DirectoryInfo(path).GetAccessControl() : new FileInfo(path).GetAccessControl();
        var descriptor = new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0);
        if (descriptor.DiscretionaryAcl == null || directory && !acl.AreAccessRulesProtected)
            throw new UnauthorizedAccessException();
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == AccessControlType.Allow &&
                rule.IdentityReference.Value is not ("S-1-5-18" or "S-1-5-32-544"))
                throw new UnauthorizedAccessException();
    }

    private static ProtectedHostJournal Journal(bool create)
    {
        VerifyPrivate(Recovery, true);
        var store = new NginxDirectorySource([Recovery]);
        var identity = store.IdentifyDirectory(Recovery);
        void Check()
        {
            VerifyPrivate(Recovery, true);
            if (store.IdentifyDirectory(Recovery) != identity) throw new IOException();
        }
        var path = Path.Combine(Recovery, ".journal.key");
        if (!create || File.Exists(path)) VerifyPrivate(path, false);
        void Publish(string file, byte[] bytes) => store.CreateWindowsJournalFile(file, bytes, Check);
        var key = create ? ProtectedHostJournal.LoadOrCreateKey(path, Publish) : ProtectedHostJournal.LoadKey(path);
        try
        {
            VerifyPrivate(path, false);
            Check();
            return new("RelaxKonOS/Nginx/Windows/v1/", Recovery, key, Check, file => VerifyPrivate(file, false), Publish);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    // Validate the exact standalone entry in a private prefix. Do not run an installed
    // executable from a user-writable working directory or resolve its adjacent DLLs.
    private static Task<bool> ValidateAsync(Grant grant, ReadOnlyMemory<byte> bytes, CancellationToken ct) =>
        RunPinnedAsync(grant, bytes, null, ct);

    private static async Task<bool> RunPinnedAsync(Grant grant, ReadOnlyMemory<byte> bytes,
        Func<bool>? beforeSignal, CancellationToken ct)
    {
        grant.Policy.Inspect(bytes, ct, grant.TlsDirectory, grant.Offer.NextSlot != null);
        using var materials = TlsFiles.Pin(grant, ct);
        VerifyPrivate(Recovery, true);
        var prefix = Path.Combine(Recovery, "validate-" + Guid.NewGuid().ToString("N"));
        var acl = WindowsModuleHostSecurity.DirectoryAcl(null, 0);
        acl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        new DirectoryInfo(prefix).Create(acl);
        try
        {
            VerifyPrivate(prefix, true);
            Directory.CreateDirectory(Path.Combine(prefix, "logs"));
            Directory.CreateDirectory(Path.Combine(prefix, "temp"));
            var executable = Path.Combine(prefix, "nginx.exe");
            using (var source = File.OpenRead(grant.Binary))
            using (var image = new FileStream(executable, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (source.Length is <= 0 or > 64 * 1024 * 1024) return false;
                await source.CopyToAsync(image, ct);
            }
            using var pinned = File.OpenRead(executable);
            if (Convert.ToHexStringLower(await SHA256.HashDataAsync(pinned, ct)) != grant.Policy.ExecutableSha256) return false;
            await File.WriteAllBytesAsync(Path.Combine(prefix, "nginx.conf"), bytes, ct);
            var start = new ProcessStartInfo(executable)
            {
                WorkingDirectory = prefix, CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardError = true, RedirectStandardOutput = true
            };
            start.Environment.Clear();
            start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (beforeSignal == null) start.ArgumentList.Add("-t");
            else
            {
                if (grant.Master == null || grant.Probes == null) return false;
                await File.WriteAllTextAsync(Path.Combine(prefix, "logs", "nginx.pid"),
                    grant.Master.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
                start.ArgumentList.Add("-s");
                start.ArgumentList.Add("reload");
            }
            foreach (var argument in new[] { "-p", prefix.Replace('\\', '/') + "/", "-c", "nginx.conf", "-e", "stderr" })
                start.ArgumentList.Add(argument);
            if (beforeSignal != null && !beforeSignal()) return false;
            ct.ThrowIfCancellationRequested();
            using var process = Process.Start(start) ?? throw new IOException();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, limit.Token);
                var stderr = process.StandardError.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token);
                await stdout;
                var message = await stderr;
                return process.ExitCode == 0 && (beforeSignal != null || message.Contains("test is successful", StringComparison.Ordinal));
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill();
                    await process.WaitForExitAsync(CancellationToken.None);
                }
            }
        }
        finally
        {
            VerifyPrivate(prefix, true);
            Directory.Delete(prefix, true);
        }
    }
}
