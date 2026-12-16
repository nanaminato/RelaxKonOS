using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.WebServer.Native;

internal sealed record NginxRecoveryImage(Guid Operation, NativeSiteProof Proof, string Path,
    NginxFileImage Original, NginxGraphBinding Graph, DateTimeOffset CapturedAt);

internal sealed partial class NginxDirectorySource
{
    internal void RequireSeparateStorage(string directory)
    {
        // The execution plan must include every allowed configuration root, including
        // currently empty glob directories. Never add a backup there.
        if (AuthorizedRoots.Count == 0) throw new UnauthorizedAccessException();
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var vault = Validate(directory) + Path.DirectorySeparatorChar;
        foreach (var root in AuthorizedRoots)
        {
            var path = root + Path.DirectorySeparatorChar;
            if (path.StartsWith(vault, comparison) || vault.StartsWith(path, comparison))
                throw new UnauthorizedAccessException();
        }
    }

    internal async Task WriteProtectedAsync(string directory, Guid operation, NginxRecordKind kind, byte[] ciphertext, CancellationToken ct)
    {
        using var pinned = Authorized(directory, true);
        var parent = OperatingSystem.IsLinux()
            ? "/proc/self/fd/" + pinned.Handle.DangerousGetHandle().ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture)
            : directory;
        var path = Path.Combine(parent, NginxRecoveryVault.RecordName(operation, kind));
        FileStream Create()
        {
            if (OperatingSystem.IsWindows())
            {
                using var identity = WindowsIdentity.GetCurrent();
                var acl = new FileSecurity();
                acl.SetAccessRuleProtection(true, false);
                acl.AddAccessRule(new FileSystemAccessRule(identity.User ?? throw new UnauthorizedAccessException(),
                    FileSystemRights.FullControl, AccessControlType.Allow));
                return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None,
                    4096, FileOptions.WriteThrough, acl);
            }
            if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
            return new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });
        }

        // A torn record is never reused. No mutation is allowed until authenticated readback.
        ct.ThrowIfCancellationRequested();
        await using (var output = Create())
        {
            await output.WriteAsync(ciphertext, ct);
            output.Flush(true);
        }
        if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(parent);
    }
}

internal sealed partial class NginxRecoveryVault
{
    private const int Limit = 24 * 1024 * 1024;
    private readonly NginxDirectorySource _storage;
    private readonly string _directory;
    private readonly IDataProtector _protector;
    private readonly TimeProvider _clock;

    // A pre-authorized, private execution directory and key ring must outlive the process.
    internal NginxRecoveryVault(string directory, string host, string executor, IDataProtectionProvider keys, TimeProvider clock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(executor);
        _directory = Path.TrimEndingDirectorySeparator(directory);
        _storage = new([_directory]);
        _protector = keys.CreateProtector("RelaxKonOS.Nginx.Recovery.v1", host, executor);
        _clock = clock;
    }

    private IDataProtector For(Guid id) => id == Guid.Empty ? throw new ArgumentException("nginx.operation")
        : _protector.CreateProtector(id.ToString("N"));

    internal async Task<NginxRecoveryImage> SaveAsync(Guid id, NginxDirectorySource configs,
        NginxPlannedChange plan, CancellationToken ct)
    {
        configs.RequireSeparateStorage(_directory);
        var protector = For(id);
        var origin = plan.Patch.Origin;
        var image = await configs.CaptureAsync(origin.Path, ct);
        if (image.Identity != origin.Identity || !image.Bytes.AsSpan().SequenceEqual(origin.Syntax.Source.Span))
            throw new IOException("nginx.snapshot_changed");
        var proof = NativeSiteProof.From(plan);
        var snapshot = new NginxRecoveryImage(id, proof, origin.Path, image, plan.Graph, _clock.GetUtcNow());
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(snapshot);
        byte[] ciphertext;
        try { ciphertext = protector.Protect(plaintext); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
        if (ciphertext.Length > Limit) throw new InvalidDataException("nginx.snapshot_size");
        await _storage.WriteProtectedAsync(_directory, id, NginxRecordKind.Snapshot, ciphertext, ct);
        var restored = await ReadAsync(id, proof, ct);
        if (restored.Graph != plan.Graph || restored.Path != origin.Path || restored.Original.PathStamp != image.PathStamp
            || restored.Original.Security != image.Security || !restored.Original.Bytes.AsSpan().SequenceEqual(image.Bytes))
            throw new InvalidDataException("nginx.snapshot_changed");
        return restored;
    }

    internal async Task<NginxRecoveryImage> ReadAsync(Guid id, NativeSiteProof proof, CancellationToken ct)
    {
        var protector = For(id);
        var encrypted = await _storage.ReadAsync(Path.Combine(_directory, RecordName(id, NginxRecordKind.Snapshot)), Limit, ct);
        var plaintext = protector.Unprotect(encrypted.Bytes.ToArray());
        try
        {
            var image = JsonSerializer.Deserialize<NginxRecoveryImage>(plaintext);
            if (image == null || image.Operation != id || image.Proof != proof
                || !proof.Matches(image.Original)) throw new InvalidDataException("nginx.snapshot_changed");
            return image;
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }
}
