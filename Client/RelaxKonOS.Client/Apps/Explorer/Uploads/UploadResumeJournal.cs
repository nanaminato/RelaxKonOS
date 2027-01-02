using RelaxKonOS.Client.Services;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Client.Services.Auth;

namespace RelaxKonOS.Client.Apps.Explorer.Uploads;

/// <summary>
/// One unfinished upload, remembered so a restart, a crash, or a lost response continues from the
/// server's offset instead of re-sending a file that may already be half transferred.
/// </summary>
/// <param name="UploadId">Server-assigned session identifier.</param>
/// <param name="ServerKey">Server / user / workspace / device the session belongs to. A journal entry is
/// never used against a different one: resuming into another server's session is resuming into someone
/// else's file.</param>
/// <param name="SourceLength">Length of the local file when the session was opened.</param>
/// <param name="SourceLastWriteUtc">Last write time of the local file when the session was opened.</param>
public sealed record UploadJournalEntry(
    string UploadId,
    string ServerKey,
    string TargetDirectoryPath,
    string FileName,
    string SourcePath,
    long SourceLength,
    DateTimeOffset SourceLastWriteUtc,
    DateTimeOffset RecordedAt);

/// <summary>
/// Device-local record of unfinished uploads. It holds no file content and no credential, only the
/// identifiers needed to ask the server where to continue.
/// </summary>
public sealed class UploadResumeJournal
{
    /// <summary>Matches the server's absolute session lifetime; an older entry cannot be resumed anyway.</summary>
    public static readonly TimeSpan MaximumAge = TimeSpan.FromDays(7);

    /// <summary>Oldest entries are dropped beyond this count, so the file cannot grow without bound.</summary>
    public const int MaximumEntries = 64;

    private readonly string _path;
    private readonly object _gate = new();
    private readonly List<UploadJournalEntry> _entries = [];
    private bool _loaded;
    private bool _preserveDisk;
    private byte[]? _keyFingerprint;
    private const string Purpose = "RelaxKonOS.Client.UploadResume.v1";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes(Purpose);
    private readonly IPlatformSecretStore? _secrets;

    internal UploadResumeJournal(string path, IPlatformSecretStore secrets)
    {
        _path = path;
        _secrets = secrets;
    }

    public UploadResumeJournal(string? path = null)
    {
        _path = path ?? Path.Combine(ClientDataPaths.Root, "upload-resume.json");
        if (OperatingSystem.IsMacOS())
            _secrets = new MacKeychainStore(PlatformSecretSlot.MacKeychain(Purpose));
        else if (OperatingSystem.IsLinux())
            _secrets = new LinuxSecretServiceStore(PlatformSecretSlot.LinuxSecret(
                "org.relaxkonos.UploadResume", "application", Purpose, "RelaxKonOS upload resume key"));
    }

    /// <summary>Path of the journal file, so a test can point it somewhere disposable.</summary>
    public string JournalPath => _path;

    /// <summary>
    /// Finds an entry that can be resumed for this exact source file on this exact server. A local file
    /// whose length or timestamp changed is not the file the session started with, so resuming would
    /// produce a file that is neither the old nor the new one; such an entry is discarded instead.
    /// </summary>
    public UploadJournalEntry? Find(string serverKey, string sourcePath, string targetDirectory, string fileName, long length, DateTimeOffset lastWriteUtc)
    {
        lock (_gate)
        {
            EnsureLoaded();
            for (var index = _entries.Count - 1; index >= 0; index--)
            {
                var entry = _entries[index];
                if (!string.Equals(entry.ServerKey, serverKey, StringComparison.Ordinal)
                    || !string.Equals(entry.SourcePath, sourcePath, StringComparison.Ordinal)
                    || !string.Equals(entry.TargetDirectoryPath, targetDirectory, StringComparison.Ordinal)
                    || !string.Equals(entry.FileName, fileName, StringComparison.Ordinal)) continue;
                if (entry.SourceLength != length || entry.SourceLastWriteUtc != lastWriteUtc)
                {
                    _entries.RemoveAt(index);
                    Save();
                    continue;
                }
                return entry;
            }
            return null;
        }
    }

    public void Record(UploadJournalEntry entry)
    {
        lock (_gate)
        {
            EnsureLoaded();
            // One entry per source-and-destination. The upload id alone would not be enough: a session the
            // server had forgotten is replaced by a new one with a new id, and leaving its predecessor behind
            // means a later resume can pick a session that no longer exists.
            _entries.RemoveAll(existing =>
                (existing.ServerKey == entry.ServerKey && existing.UploadId == entry.UploadId)
                || (string.Equals(existing.ServerKey, entry.ServerKey, StringComparison.Ordinal)
                    && string.Equals(existing.SourcePath, entry.SourcePath, StringComparison.Ordinal)
                    && string.Equals(existing.TargetDirectoryPath, entry.TargetDirectoryPath, StringComparison.Ordinal)
                    && string.Equals(existing.FileName, entry.FileName, StringComparison.Ordinal)));
            _entries.Add(entry);
            Trim();
            Save();
        }
    }

    public void Remove(string? serverKey, string uploadId)
    {
        lock (_gate)
        {
            EnsureLoaded();
            if (_entries.RemoveAll(entry => entry.ServerKey == serverKey && entry.UploadId == uploadId) > 0) Save();
        }
    }

    public IReadOnlyList<UploadJournalEntry> Snapshot()
    {
        lock (_gate)
        {
            EnsureLoaded();
            return [.. _entries];
        }
    }

    private void Trim()
    {
        var cutoff = DateTimeOffset.UtcNow - MaximumAge;
        _entries.RemoveAll(entry => entry.RecordedAt < cutoff);
        if (_entries.Count <= MaximumEntries) return;
        _entries.Sort((left, right) => left.RecordedAt.CompareTo(right.RecordedAt));
        _entries.RemoveRange(0, _entries.Count - MaximumEntries);
    }

    private byte[] ReadKey(bool create)
    {
        if (_secrets is null || !_secrets.TryRead(out var encoded))
            throw new CryptographicException("Platform storage unavailable.");
        if (encoded is null && create && _keyFingerprint is null && !File.Exists(_path))
        {
            if (!_secrets.TryWrite(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))) ||
                !_secrets.TryRead(out encoded))
                throw new CryptographicException("Cannot store the upload key.");
        }
        var key = Convert.FromBase64String(encoded ?? throw new CryptographicException("Upload key unavailable."));
        var fingerprint = SHA256.HashData(key);
        if (key.Length != 32 || (_keyFingerprint is not null &&
            !CryptographicOperations.FixedTimeEquals(_keyFingerprint, fingerprint)))
        {
            CryptographicOperations.ZeroMemory(key);
            throw new CryptographicException("Upload key invalid or changed.");
        }
        _keyFingerprint ??= fingerprint;
        return key;
    }

    private byte[] Protect(byte[] plain)
    {
        if (_secrets is null && OperatingSystem.IsWindows())
            return ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
        var key = ReadKey(create: true);
        try
        {
            using var aes = new AesGcm(key, 16);
            var output = new byte[28 + plain.Length];
            RandomNumberGenerator.Fill(output.AsSpan(0, 12));
            aes.Encrypt(output.AsSpan(0, 12), plain, output.AsSpan(28), output.AsSpan(12, 16), Entropy);
            return output;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private byte[] Unprotect(byte[] data)
    {
        if (_secrets is null && OperatingSystem.IsWindows())
            return ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
        if (data.Length < 28) throw new CryptographicException("Invalid upload journal.");
        var key = ReadKey(create: false);
        try
        {
            using var aes = new AesGcm(key, 16);
            var plain = new byte[data.Length - 28];
            aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plain, Entropy);
            return plain;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            var envelope = JsonSerializer.Deserialize<byte[]>(File.ReadAllText(_path)) ?? throw new JsonException();
            var loaded = JsonSerializer.Deserialize<List<UploadJournalEntry>>(Unprotect(envelope)) ?? throw new JsonException();
            _entries.AddRange(loaded.Where(entry => !string.IsNullOrWhiteSpace(entry?.UploadId)));
            Trim();
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or CryptographicException or FormatException)
        {
            // Keep transfers usable in memory while protecting an inaccessible journal from replacement.
            _preserveDisk = true;
            _entries.Clear();
        }
    }

    private void Save()
    {
        if (_preserveDisk) return;
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var created = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var envelope = Protect(JsonSerializer.SerializeToUtf8Bytes(_entries));
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(file, envelope);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or FormatException)
        {
            // Persistence is optional, plaintext is never a fallback.
            if (created)
            {
                try { File.Delete(temporary); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
