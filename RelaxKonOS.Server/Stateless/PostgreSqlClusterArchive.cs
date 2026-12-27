using System.Buffers.Binary;
using System.Security.Cryptography;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.Stateless;

// Bounded frames use the same vault as logical transfer. Every frame after the first
// authenticates the first bundle ID and its exact position, including the final marker.
internal sealed class PostgreSqlClusterArchive(string domain, string target, Guid batch, byte[] key)
{
    private const int Chunk = 512 * 1024;
    private const int MaxFrame = 1024 * 1024;
    private const int MaxEntries = 200_000;
    private const long MaxBytes = 128L << 30;
    private sealed record Part(string Path, long Length, long Offset, byte[] Data);
    private static readonly Part End = new("", 0, 0, []);
    private Guid _first;
    private long _sequence;
    private string Scope => FormattableString.Invariant($"{domain}/{_first:N}/{_sequence}");

    private void Advance(EncryptedStateBundle bundle)
    {
        if (_sequence++ == 0) _first = bundle.Manifest.BundleId;
    }

    private void Write(Stream output, Part part)
    {
        var bundle = EncryptedBusinessStateVault.Export(Scope, target, batch, 0, key, part);
        var frame = EncryptedBusinessStateVault.Encode(bundle);
        if (frame.Length > MaxFrame) throw new InvalidDataException();
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, frame.Length);
        output.Write(size);
        output.Write(frame);
        Advance(bundle);
    }

    private Part Read(Stream input)
    {
        Span<byte> size = stackalloc byte[4];
        input.ReadExactly(size);
        int length = BinaryPrimitives.ReadInt32LittleEndian(size);
        if (length is <= 0 or > MaxFrame) throw new InvalidDataException();
        var bytes = new byte[length];
        input.ReadExactly(bytes);
        var bundle = EncryptedBusinessStateVault.Decode(bytes);
        var restored = EncryptedBusinessStateVault.Restore<Part>(bundle, Scope, target, batch, 0, key);
        if (restored.Value is not { Path: not null, Data: not null } part ||
            bundle.Manifest.RevocationWatermark != 0) throw new InvalidDataException();
        Advance(bundle);
        return part;
    }

    // Ordinary initdb layout only. Shared storage, logs and external secrets are not portable.
    internal static IReadOnlyList<string> DataDirectories { get; } =
    [
        "base", "global", "pg_commit_ts", "pg_dynshmem", "pg_logical", "pg_multixact", "pg_notify",
        "pg_replslot", "pg_serial", "pg_snapshots", "pg_stat", "pg_stat_tmp", "pg_subtrans", "pg_tblspc",
        "pg_twophase", "pg_wal", "pg_xact"
    ];

    internal static IReadOnlyList<string> Settings { get; } =
        ["postgresql.conf", "postgresql.auto.conf", "pg_hba.conf", "pg_ident.conf", "postmaster.opts"];

    internal static void CheckPath(string name, bool directory)
    {
        if (name.Length is 0 or > 512 || name.Split('/') is not { Length: <= 16 } segments ||
            segments.Any(s => s is "" or "." or ".." || s.Length > 255 ||
                !s.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-')))
            throw new InvalidDataException();
        if (segments.Length == 1 && !directory)
        {
            if (name != "PG_VERSION" && !Settings.Contains(name)) throw new InvalidDataException();
        }
        else if (!DataDirectories.Contains(segments[0]) ||
                 segments.Length > 1 && segments[0] is "pg_tblspc" or "pg_replslot")
            throw new InvalidDataException();
    }

    private sealed record Entry(string Name, long Size, string Stamp, string Digest);

    private sealed class Source(string root) : PinnedDirectoryReader([root])
    {
        internal List<Entry> Scan()
        {
            var entries = new List<Entry>();
            long remaining = MaxBytes;
            void Visit(string directory)
            {
                IdentifyDirectory(directory);
                foreach (string path in Directory.EnumerateFileSystemEntries(directory))
                {
                    if (entries.Count == MaxEntries) throw new InvalidDataException();
                    var name = Path.GetRelativePath(root, path);
                    var folder = Directory.Exists(path);
                    CheckPath(name, folder);
                    if (folder)
                    {
                        entries.Add(new(name, -1, IdentifyDirectory(path), ""));
                        Visit(path);
                    }
                    else
                    {
                        using var pinned = Authorized(path, false);
                        using var file = new FileStream(pinned.Handle, FileAccess.Read);
                        long length = file.Length;
                        if (length > remaining) throw new InvalidDataException();
                        remaining -= length;
                        entries.Add(new(name, length, pinned.Stamp, Convert.ToHexString(SHA256.HashData(file))));
                    }
                }
            }
            Visit(root);
            entries.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            return entries;
        }

        internal void Copy(Entry entry, Action<Part> write)
        {
            if (entry.Size == -1)
            {
                write(new(entry.Name, -1, 0, []));
                return;
            }
            using var pinned = Authorized(Path.Combine(root, entry.Name), false);
            using var file = new FileStream(pinned.Handle, FileAccess.Read);
            if (pinned.Stamp != entry.Stamp || file.Length != entry.Size) throw new InvalidDataException();
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            do
            {
                var offset = file.Position;
                var data = new byte[Math.Min(Chunk, entry.Size - offset)];
                try
                {
                    file.ReadExactly(data);
                    digest.AppendData(data);
                    write(new(entry.Name, entry.Size, offset, data));
                }
                finally { CryptographicOperations.ZeroMemory(data); }
            } while (file.Position < entry.Size);
            if (file.ReadByte() != -1 || Convert.ToHexString(digest.GetHashAndReset()) != entry.Digest)
                throw new InvalidDataException();
        }
    }

    internal void Export(string root, Stream output, Action verify)
    {
        var source = new Source(root);
        var entries = source.Scan();
        verify();
        foreach (var entry in entries) source.Copy(entry, part => Write(output, part));
        if (!entries.SequenceEqual(source.Scan())) throw new InvalidDataException();
        verify();
        Write(output, End);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    internal void Restore(string root, Stream input)
    {
        long remaining = MaxBytes;
        string previous = "";
        for (var count = 0; ; count++)
        {
            var part = Read(input);
            if (part.Path.Length == 0)
            {
                if (count == 0 || part is not { Length: 0, Offset: 0, Data.Length: 0 } || input.ReadByte() != -1)
                    throw new InvalidDataException();
                return;
            }
            var name = part.Path;
            CheckPath(name, part.Length == -1);
            if (count >= MaxEntries || string.CompareOrdinal(previous, name) >= 0 ||
                part.Length < -1 || part.Length > remaining || part.Offset != 0) throw new InvalidDataException();
            previous = name;
            var path = Path.Combine(root, name);
            if (!Directory.Exists(Path.GetDirectoryName(path))) throw new InvalidDataException();
            if (part.Length == -1)
            {
                if (part.Data.Length != 0) throw new InvalidDataException();
                Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                continue;
            }
            long length = part.Length;
            remaining -= length;
            using var file = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });
            while (true)
            {
                try
                {
                    if (part.Path != name || part.Length != length || part.Offset != file.Position ||
                        part.Data.Length != Math.Min(Chunk, length - file.Position)) throw new InvalidDataException();
                    file.Write(part.Data);
                }
                finally { CryptographicOperations.ZeroMemory(part.Data); }
                if (file.Position == length) break;
                part = Read(input);
            }
            file.Flush(flushToDisk: true);
        }
    }
}
