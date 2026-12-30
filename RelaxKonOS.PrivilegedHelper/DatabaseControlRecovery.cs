using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

// Only the privileged CLI selects an engine path. Ordinary ledger mutations hold
// the same engine lock and durably retire the previous export before writing.
internal sealed class DatabaseControlRecovery : LinuxTrustedFiles
{
    internal const int MaxBytes = 2_097_152;
    private const int Nonce = 12, Tag = 16, Proof = 32, Header = Nonce + Tag;
    internal const int MaxArchive = MaxBytes + Header + Proof;
    private const string Suffix = ".authority-key";
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    internal static IEnumerable<string> ProtectedLedgers(string root) =>
        Directory.EnumerateFiles(root, "instance-*.json" + Suffix).Select(file => file[..^Suffix.Length]);

    internal static bool HasLedger(string path)
    {
        if (ReadOnlyControlGate.Exists(path)) return true;
        if (ReadOnlyControlGate.Exists(path + Suffix)) throw new IOException("Missing protected database record.");
        return false;
    }

    internal static void WriteLedger(string path, byte[] bytes)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        if (bytes.Length is 0 or > MaxBytes) throw new IOException();
        if (ReadOnlyControlGate.Exists(path + Suffix))
        {
            using var current = Open(path, false, default);
            using var key = Open(path + Suffix, false, default);
            File.Delete(path + Suffix);
            LinuxDirectorySync.Flush(Path.GetDirectoryName(path)!);
        }
        Atomic(path, bytes, true);
    }

    private static void Atomic(string path, byte[] bytes, bool replace)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var temp = path + "." + Guid.NewGuid().ToString("N");
        using var output = new FileStream(temp, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = Private
        });
        try
        {
            output.Write(bytes);
            output.Flush(true);
            output.Dispose();
            File.Move(temp, path, replace);
            LinuxDirectorySync.Flush(Path.GetDirectoryName(path)!);
        }
        finally { File.Delete(temp); }
    }

    private static byte[] Read(string path, int limit, out string stamp)
    {
        using var file = Open(path, false, default);
        var info = Inspect(file, false);
        if ((info.Mode & 0xfff) != (int)Private || info.Size == 0 || info.Size > (ulong)limit)
            throw new UnauthorizedAccessException();
        stamp = info.Stamp;
        using var stream = File.OpenRead(Pinned(file));
        var bytes = new byte[(int)info.Size];
        stream.ReadExactly(bytes);
        Recheck(path, file, false, stamp, default);
        return bytes;
    }

    private static async Task<string> Identity(string path)
    {
        var value = (await CommandAsync("/usr/bin/stat", ["-c", "%u:%g:%a:%d:%i:%w", path], default)).Trim();
        if (value.Length == 0 || value.EndsWith(":-", StringComparison.Ordinal)) throw new IOException();
        return value;
    }

    internal static async Task<byte[]?> TransferAsync(string path, string purpose, string dataDirectory,
        byte[]? archive, Func<byte[], Task<string>> verify)
    {
        if (!OperatingSystem.IsLinux() || new LinuxUnixSocketFileSystem().EffectiveUserId != 0)
            throw new UnauthorizedAccessException();
        if (archive is { Length: <= Header + Proof or > MaxArchive }) throw new InvalidDataException();

        var root = Path.GetDirectoryName(path)!;
        var lockPath = root + "/lock";
        using var directory = Open(root, true, default);
        var node = Inspect(directory, true);
        if ((node.Mode & 0xfff) != 0x1c0) throw new UnauthorizedAccessException();
        using var locked = Open(lockPath, false, default);
        using var gate = new FileStream(Pinned(locked), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var stamp = Inspect(locked, false).Stamp;
        var machine = File.ReadAllText("/etc/machine-id").Trim();
        if (!Guid.TryParseExact(machine, "N", out var host) || host == Guid.Empty) throw new IOException();
        var restoring = archive != null;
        if (ReadOnlyControlGate.Exists(path) == restoring) throw new IOException();
        async Task<byte[]> Context()
        {
            Recheck(root, directory, true, node.Stamp, default);
            Recheck(lockPath, locked, false, stamp, default);
            if (!Directory.Exists(dataDirectory)) throw new IOException();
            return JsonSerializer.SerializeToUtf8Bytes(new
            {
                Format = "RelaxKonOS.database-control.v1", machine, purpose, path,
                Directory = await Identity(root), Gate = await Identity(lockPath), Data = await Identity(dataDirectory)
            });
        }

        string keyStamp = "", recordStamp = "";
        var context = await Context();
        var keyPath = path + Suffix;
        var key = restoring ? Read(keyPath, 32, out keyStamp) : RandomNumberGenerator.GetBytes(32);
        byte[] record = [], plain = [];
        try
        {
            if (key.Length != 32) throw new InvalidDataException();
            using var aes = new AesGcm(key, Tag);
            if (archive != null)
            {
                plain = new byte[archive.Length - Header];
                aes.Decrypt(archive.AsSpan(0, Nonce), archive.AsSpan(Header), archive.AsSpan(Nonce, Tag), plain, context);
                record = plain[Proof..];
            }
            else record = Read(path, MaxBytes, out recordStamp);

            var native = await verify(record);
            if (string.IsNullOrWhiteSpace(native)) throw new IOException();
            var proof = SHA256.HashData(Encoding.UTF8.GetBytes(native));
            var currentContext = await Context();
            if (!context.SequenceEqual(currentContext)) throw new IOException();
            if (restoring)
            {
                using var secret = Open(keyPath, false, default);
                if (Inspect(secret, false).Stamp != keyStamp || !CryptographicOperations.FixedTimeEquals(plain.AsSpan(0, Proof), proof))
                    throw new IOException();
                Atomic(path, record, false);
                var saved = Read(path, MaxBytes, out _);
                try { if (!record.SequenceEqual(saved)) throw new IOException(); }
                finally { CryptographicOperations.ZeroMemory(saved); }
                return null;
            }

            using var original = Open(path, false, default);
            if (Inspect(original, false).Stamp != recordStamp) throw new IOException();
            plain = new byte[Proof + record.Length];
            proof.CopyTo(plain, 0);
            record.CopyTo(plain, Proof);
            var result = new byte[Header + plain.Length];
            RandomNumberGenerator.Fill(result.AsSpan(0, Nonce));
            aes.Encrypt(result.AsSpan(0, Nonce), plain, result.AsSpan(Header), result.AsSpan(Nonce, Tag), context);
            Atomic(keyPath, key, true);
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(record);
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}
