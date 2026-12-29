using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Hosting;
using RelaxKonOS.Protocol.BackupRecovery;

namespace RelaxKonOS.Server.BackupRecovery;

/// <summary>Metadata required to reopen one encrypted object. It is safe to persist in a manifest.</summary>
public sealed record EncryptedBackupObject(
    BackupDataKeyEnvelope DataKeyEnvelope,
    long PlaintextLength,
    string PlaintextSha256,
    string CiphertextSha256,
    string PathStamp);

/// <summary>
/// Server-owned encrypted object store. Callers cannot select a host path: a backup id maps to one
/// fixed file below <see cref="BackupRecoveryOptions.RootDirectory"/>. The file is only visible after
/// its bytes, authenticated tag and atomic rename have all completed.
/// </summary>
public sealed class BackupRecoveryObjectStore
{
    private static readonly byte[] Magic = "RKBR1"u8.ToArray();
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private readonly string _root;
    private readonly long _maximumObjectBytes;
    private readonly long _maximumStoredBytes;
    private readonly IBackupRecoveryKeyProvider _keys;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public BackupRecoveryObjectStore(IHostEnvironment environment, BackupRecoveryOptions options, IBackupRecoveryKeyProvider keys)
    {
        _root = options.StorageDirectory(environment.ContentRootPath);
        _maximumObjectBytes = Math.Max(1, options.MaximumObjectBytes);
        _maximumStoredBytes = Math.Max(1, options.MaximumStoredBytes);
        this._keys = keys;
    }

    public async Task<EncryptedBackupObject> WriteAsync(Guid backupId, string objectId, Stream plaintext, CancellationToken cancellationToken)
    {
        if (backupId == Guid.Empty || !ValidObjectId(objectId)) throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
        _ = _keys.Availability.Available ? 0 : throw new BackupRecoveryException(BackupRecoveryProblemCodes.RecoveryKeyUnavailable);
        var staging = Path.Combine(_root, "staging", Guid.NewGuid().ToString("N") + ".tmp");
        var staged = false;
        var destination = ObjectPath(backupId, objectId);
        byte[]? dataKey = null;
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(_root);
            var files = new BackupObjectFiles(_root);
            foreach (var path in new[] { staging, destination })
            {
                var parent = Path.GetDirectoryName(path)!;
                var area = Path.GetDirectoryName(parent)!;
                Directory.CreateDirectory(area);
                files.IdentifyDirectory(area);
                Directory.CreateDirectory(parent);
                files.IdentifyDirectory(parent);
            }
            dataKey = RandomNumberGenerator.GetBytes(32);
            var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
            var buffer = await ReadBoundedAsync(plaintext, cancellationToken);
            try
            {
                EnsureCapacity(checked(buffer.Length + Magic.Length + NonceBytes + TagBytes));
                var ciphertext = new byte[buffer.Length];
                var tag = new byte[TagBytes];
                try
                {
                    using var cipher = new AesGcm(dataKey, TagBytes);
                    cipher.Encrypt(nonce, buffer, ciphertext, tag, AdditionalData(backupId));
                    var envelope = _keys.Wrap(backupId, dataKey);
                    using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    digest.AppendData(Magic);
                    digest.AppendData(nonce);
                    digest.AppendData(tag);
                    digest.AppendData(ciphertext);
                    await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                        65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
                    {
                        staged = true;
                        await output.WriteAsync(Magic, cancellationToken);
                        await output.WriteAsync(nonce, cancellationToken);
                        await output.WriteAsync(tag, cancellationToken);
                        await output.WriteAsync(ciphertext, cancellationToken);
                        await output.FlushAsync(cancellationToken);
                        output.Flush(flushToDisk: true);
                    }
                    files.Identify(staging);
                    files.IdentifyDirectory(Path.GetDirectoryName(destination)!);
                    File.Move(staging, destination, overwrite: false);
                    staged = false;
                    return new EncryptedBackupObject(envelope, buffer.Length, Convert.ToHexString(SHA256.HashData(buffer)),
                        Convert.ToHexString(digest.GetHashAndReset()), files.Identify(destination));
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(ciphertext);
                    CryptographicOperations.ZeroMemory(tag);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(nonce);
                CryptographicOperations.ZeroMemory(buffer);
            }
        }
        catch (BackupRecoveryException) { throw; }
        catch (IOException) { throw new BackupRecoveryException(BackupRecoveryProblemCodes.StoreUnavailable); }
        catch (UnauthorizedAccessException) { throw new BackupRecoveryException(BackupRecoveryProblemCodes.StoreUnavailable); }
        finally
        {
            if (dataKey is not null) CryptographicOperations.ZeroMemory(dataKey);
            if (staged) TryDelete(staging);
            _writeGate.Release();
        }
    }

    internal bool Matches(Guid backupId, EncryptedBackupObject encrypted)
    {
        try
        {
            var files = new BackupObjectFiles(_root);
            return files.Digest(ObjectPath(backupId, "definition"), encrypted.PathStamp, MaximumFileBytes)
                == encrypted.CiphertextSha256;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    internal async Task<int> ReconcileAsync(BackupRecoveryManifestStore manifests, CancellationToken cancellationToken, Guid? selected = null)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            BackupObjectFiles? files = null;
            return manifests.DrainRetirements(item =>
                (files ??= new BackupObjectFiles(_root)).Retire(item, MaximumFileBytes), cancellationToken, selected);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new BackupRecoveryException(BackupRecoveryProblemCodes.StoreUnavailable);
        }
        finally { _writeGate.Release(); }
    }

    private int MaximumFileBytes => (int)Math.Min(_maximumObjectBytes, Array.MaxLength - Magic.Length - NonceBytes - TagBytes)
        + Magic.Length + NonceBytes + TagBytes;

    public async Task<byte[]> ReadAndVerifyAsync(Guid backupId, string objectId, EncryptedBackupObject metadata, CancellationToken cancellationToken)
    {
        if (backupId == Guid.Empty || !ValidObjectId(objectId) || metadata.PlaintextLength is < 0 or > long.MaxValue || !ValidHash(metadata.PlaintextSha256))
            throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
        var path = ObjectPath(backupId, objectId);
        byte[]? dataKey = null;
        try
        {
            _ = File.GetAttributes(path);
            var file = await new BackupObjectFiles(_root).ReadPinnedAsync(path, MaximumFileBytes, cancellationToken);
            var bytes = file.Bytes.Span;
            // A restored installation may have different file identities. Verify the content
            // for reads, but only allow automatic deletion at the original identity.
            if (Convert.ToHexString(SHA256.HashData(bytes)) != metadata.CiphertextSha256)
                throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
            if (bytes.Length < Magic.Length + NonceBytes + TagBytes || !bytes.Slice(0, Magic.Length).SequenceEqual(Magic))
                throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
            var nonce = bytes.Slice(Magic.Length, NonceBytes);
            var tag = bytes.Slice(Magic.Length + NonceBytes, TagBytes);
            var ciphertext = bytes.Slice(Magic.Length + NonceBytes + TagBytes);
            if (ciphertext.Length != metadata.PlaintextLength || ciphertext.Length > _maximumObjectBytes)
                throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
            dataKey = _keys.Unwrap(backupId, metadata.DataKeyEnvelope);
            var plaintext = new byte[ciphertext.Length];
            try
            {
                using var cipher = new AesGcm(dataKey, TagBytes);
                cipher.Decrypt(nonce, ciphertext, tag, plaintext, AdditionalData(backupId));
                if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(metadata.PlaintextSha256), SHA256.HashData(plaintext)))
                    throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
                return plaintext;
            }
            catch (CryptographicException)
            {
                CryptographicOperations.ZeroMemory(plaintext);
                throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
            }
        }
        catch (FileNotFoundException) { throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupNotFound); }
        catch (DirectoryNotFoundException) { throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupNotFound); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new BackupRecoveryException(BackupRecoveryProblemCodes.StoreUnavailable);
        }
        finally
        {
            if (dataKey is not null) CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    private async Task<byte[]> ReadBoundedAsync(Stream input, CancellationToken cancellationToken)
    {
        await using var buffer = new MemoryStream();
        var chunk = new byte[65536];
        try
        {
            while (true)
            {
                var read = await input.ReadAsync(chunk, cancellationToken);
                if (read == 0) break;
                if (buffer.Length > _maximumObjectBytes - read)
                    throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
                await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
            }
            return buffer.ToArray();
        }
        finally { CryptographicOperations.ZeroMemory(chunk); }
    }

    private void EnsureCapacity(long incomingBytes)
    {
        try
        {
            var objects = Path.Combine(_root, "objects");
            var current = Directory.Exists(objects)
                ? Directory.EnumerateFiles(objects, "*.rkbr", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = false,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                }).Aggregate(0L,
                    (total, file) => checked(total + new FileInfo(file).Length))
                : 0L;
            var projected = checked(current + incomingBytes);
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_root))!);
            if (projected > _maximumStoredBytes || drive.AvailableFreeSpace < incomingBytes)
                throw new BackupRecoveryException(BackupRecoveryProblemCodes.StorageLimitExceeded);
        }
        catch (BackupRecoveryException) { throw; }
        catch (IOException) { throw new BackupRecoveryException(BackupRecoveryProblemCodes.StoreUnavailable); }
        catch (UnauthorizedAccessException) { throw new BackupRecoveryException(BackupRecoveryProblemCodes.StoreUnavailable); }
    }

    private string ObjectPath(Guid backupId, string objectId) => Path.Combine(_root, "objects", backupId.ToString("N"), objectId + ".rkbr");
    private static byte[] AdditionalData(Guid backupId) => Encoding.UTF8.GetBytes($"RelaxKonOS.BackupRecovery.Object.v1:{backupId:D}");
    private static bool ValidHash(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);
    private static bool ValidObjectId(string? value) => value is { Length: >= 1 and <= 64 }
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
    private static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
