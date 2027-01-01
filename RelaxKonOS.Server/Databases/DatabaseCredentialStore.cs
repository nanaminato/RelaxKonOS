using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Databases;

using RelaxKonOS.Server.Installations;

namespace RelaxKonOS.Server.Databases;

/// <summary>Immutable database credential references using the host's existing Data Protection key authority.
/// Neither ordinary state nor operation/audit ledgers contain passwords. There is no reveal HTTP endpoint.</summary>
internal sealed class DatabaseCredentialStore(string root, IDataProtector protector)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private sealed record Entry(Guid Reference, Guid Instance, string Actor, string ProtectedValue);
    public async Task<PostgreSqlCredentialReference> StageAsync(PostgreSqlCredentialRequest request, string actorReference,
        Func<Task<bool>> current, CancellationToken ct)
    {
        if (request.Reference == Guid.Empty || request.InstanceId == Guid.Empty || !PostgreSqlAccountValidation.Password(request.Password))
            throw new InstallationException("database.credential_invalid", 400);
        async Task CheckAsync()
        {
            ct.ThrowIfCancellationRequested();
            if (!await current()) throw new UnauthorizedAccessException();
            ct.ThrowIfCancellationRequested();
        }

        await _gate.WaitAsync(ct);
        try
        {
            await CheckAsync();
            var path = PathFor(request.Reference);
            Directory.CreateDirectory(root);
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (File.Exists(path))
            {
                var old = ReadEntry(request.Reference);
                if (old.Instance != request.InstanceId || old.Actor != actorReference
                    || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(protector.Unprotect(old.ProtectedValue)), System.Text.Encoding.UTF8.GetBytes(request.Password)))
                    throw new InstallationException("database.credential_conflict");
                await CheckAsync();
                return new PostgreSqlCredentialReference(request.Reference);
            }
            var entry = new Entry(request.Reference, request.InstanceId, actorReference, protector.Protect(request.Password));
            var temp = path + "." + Guid.NewGuid().ToString("N");
            var unpublished = false;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    unpublished = true;
                    if (OperatingSystem.IsLinux()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    JsonSerializer.Serialize(stream, entry);
                    stream.Flush(true);
                }
                // Protection and fsync can outlive the controller or provider generation.
                await CheckAsync();
                File.Move(temp, PathFor(request.Reference));
                unpublished = false;
                return new PostgreSqlCredentialReference(request.Reference);
            }
            finally
            {
                if (unpublished) File.Delete(temp);
            }
        }
        finally { _gate.Release(); }
    }

    public string Read(Guid reference, Guid instance, string? actorReference = null)
    {
        _gate.Wait();
        try
        {
            try
            {
                var entry = ReadEntry(reference);
                if (entry.Instance != instance || actorReference is not null && entry.Actor != actorReference)
                    throw new InstallationException("database.credential_unavailable");
                return protector.Unprotect(entry.ProtectedValue);
            }
            catch (Exception ex) when (ex is IOException or CryptographicException or JsonException)
            { throw new InstallationException("database.credential_unavailable"); }
        }
        finally { _gate.Release(); }
    }
    public void DeleteInstance(Guid instance)
    {
        _gate.Wait();
        try
        {
            if(!Directory.Exists(root))return;
            foreach(var file in Directory.EnumerateFiles(root,"*.json"))
            {
                if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file),"N",out var reference))throw new InstallationException("database.credential_unavailable");
                if(ReadEntry(reference).Instance==instance)File.Delete(PathFor(reference));
            }
        }
        finally { _gate.Release(); }
    }
    private string PathFor(Guid reference)
    {
        var path = Path.Combine(root, reference.ToString("N") + ".json");
        for (string? p = Path.GetFullPath(path); p is not null; p = Path.GetDirectoryName(p))
            if (new FileInfo(p).LinkTarget is not null || new DirectoryInfo(p).LinkTarget is not null) throw new InstallationException("database.path_untrusted");
        return path;
    }
    private Entry ReadEntry(Guid reference) => JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(PathFor(reference))) is { } e && e.Reference == reference
        ? e : throw new InstallationException("database.credential_unavailable");
}
