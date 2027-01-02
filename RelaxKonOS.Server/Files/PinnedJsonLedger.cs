using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.Files;

// Only the installer-managed data directory may be a link. Resolve that hop
// before opening a ledger, then require a regular single-link file beneath it.
internal sealed class PinnedJsonLedger(string directory) : PinnedDirectoryReader([directory])
{
    private static string ResolveDirectory(string path, bool allowDataLink)
    {
        var parent = new DirectoryInfo(Path.GetDirectoryName(path)!);
        if (parent.LinkTarget == null) return parent.FullName;
        if (!allowDataLink) throw new IOException("Unexpected ledger directory link.");
        return parent.ResolveLinkTarget(true)!.FullName;
    }

    private static bool Present(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Invalid operation ledger path.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
    }

    internal static T? Read<T>(string path, JsonSerializerOptions? options, out string? stamp,
        bool allowDataLink = false) where T : class
    {
        stamp = null;
        var root = ResolveDirectory(path, allowDataLink);
        try { _ = File.GetAttributes(root); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            if (new DirectoryInfo(Path.GetDirectoryName(path)!).LinkTarget != null) throw;
            return null;
        }
        var pinned = new PinnedJsonLedger(root);
        var target = Path.Combine(root, Path.GetFileName(path));
        if (!Present(target)) return null;
        using var handle = pinned.Authorized(target, false);
        stamp = handle.Stamp;
        using var input = new FileStream(handle.Handle, FileAccess.Read);
        return JsonSerializer.Deserialize<T>(input, options) ?? throw new JsonException("Empty operation ledger.");
    }

    internal static async Task SaveAsync<T>(string path, T value, JsonSerializerOptions? options, CancellationToken ct,
        bool allowDataLink = false)
    {
        using var publication = new Publication(path, allowDataLink);
        await JsonSerializer.SerializeAsync(publication.Output, value, options, ct);
        ct.ThrowIfCancellationRequested();
        publication.Commit();
    }

    internal static async Task<string> SaveCheckedAsync<T>(string path, T value, JsonSerializerOptions options,
        string? expectedStamp, CancellationToken ct, bool allowDataLink = false)
    {
        using var publication = new Publication(path, allowDataLink);
        if (publication.Previous != expectedStamp) throw new IOException("Ledger changed since load.");
        await JsonSerializer.SerializeAsync(publication.Output, value, options, ct);
        ct.ThrowIfCancellationRequested();
        return publication.Commit();
    }

    internal static string Save<T>(string path, T value, JsonSerializerOptions options, string? expectedStamp)
    {
        using var publication = new Publication(path, allowDataLink: false);
        if (publication.Previous != expectedStamp) throw new IOException("Ledger changed since load.");
        JsonSerializer.Serialize(publication.Output, value, options);
        return publication.Commit();
    }

    // Compare content as well as identity for stores that cache a replay snapshot.
    internal static (string Stamp, string Digest) SaveVerified<T>(string path, T value, JsonSerializerOptions options,
        string? expectedStamp, string? expectedDigest, bool allowDataLink = false)
    {
        using var publication = new Publication(path, allowDataLink);
        if (publication.Previous != expectedStamp || (expectedStamp == null) != (expectedDigest == null))
            throw new IOException("Ledger changed since load.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, options);
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        publication.Output.Write(bytes);
        return (publication.Commit(expectedDigest, digest), digest);
    }

    private sealed class Publication : IDisposable
    {
        private readonly string _path;
        private readonly bool _allowDataLink;
        private readonly string _root;
        private readonly PinnedJsonLedger _pinned;
        private readonly string _target;
        private readonly string _temp;
        private bool _published;
        internal string? Previous { get; }
        internal FileStream Output { get; }

        internal Publication(string path, bool allowDataLink)
        {
            _path = path;
            _allowDataLink = allowDataLink;
            _root = ResolveDirectory(path, allowDataLink);
            if (!Directory.Exists(_root))
            {
                if (new DirectoryInfo(Path.GetDirectoryName(path)!).LinkTarget != null)
                    throw new IOException("Ledger directory unavailable.");
                Directory.CreateDirectory(_root);
            }
            _pinned = new PinnedJsonLedger(_root);
            _target = Path.Combine(_root, Path.GetFileName(path));
            Previous = Present(_target) ? _pinned.Identify(_target) : null;
            _temp = _target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var settings = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            Output = new FileStream(_temp, settings);
        }

        internal string Commit(string? expectedDigest = null, string? replacementDigest = null)
        {
            Output.Flush(flushToDisk: true);
            Output.Dispose();
            var replacement = _pinned.Identify(_temp);
            if (replacementDigest != null && _pinned.Digest(_temp, replacement) != replacementDigest)
                throw new IOException("Ledger staging content changed.");
            if (expectedDigest != null && _pinned.Digest(_target, Previous!) != expectedDigest)
                throw new IOException("Ledger content changed since load.");
            if (_root != ResolveDirectory(_path, _allowDataLink)
                || Previous != (Present(_target) ? _pinned.Identify(_target) : null))
                throw new IOException("Ledger changed during publication.");
            File.Move(_temp, _target, overwrite: Previous != null);
            _published = true;
            if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(_root);
            if (replacement != _pinned.Identify(_target)) throw new IOException("Ledger replacement lost.");
            return replacement;
        }

        public void Dispose()
        {
            Output.Dispose();
            if (!_published && _root == ResolveDirectory(_path, _allowDataLink))
            {
                _pinned.IdentifyDirectory(_root);
                File.Delete(_temp);
            }
        }
    }
}
