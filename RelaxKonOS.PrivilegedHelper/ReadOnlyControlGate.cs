using System.Security.Cryptography;

namespace RelaxKonOS.PrivilegedHelper;

/// <summary>
/// A reader may share the writer's existing exclusion protocol, never bootstrap it.
/// A missing lock is safe only while no transaction evidence exists. A writer creating
/// the lock during an empty-host probe invalidates that observation.
/// </summary>
internal sealed class ReadOnlyControlGate : IDisposable
{
    private readonly FileStream? _lease;
    private readonly string _lockPath;
    private readonly Func<IEnumerable<string>> _files;
    private readonly Action<string> _validate;
    private readonly int _maximumBytes;
    private readonly (string Path, string Hash)[] _before;

    internal ReadOnlyControlGate(string lockPath, Func<IEnumerable<string>> files,
        Action<string> validate, int maximumBytes)
    {
        _lockPath = lockPath;
        _files = files;
        _validate = validate;
        _maximumBytes = maximumBytes;
        try
        {
            if (Exists(lockPath))
            {
                validate(lockPath);
                _lease = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.None);
            }
            _before = Snapshot();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal static bool Exists(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("Linked control path.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private (string, string)[] Snapshot()
    {
        var evidence = new List<(string, string)>();
        foreach (var path in _files().Order(StringComparer.Ordinal))
        {
            if (_lease is null) throw new IOException("Control evidence without a lock.");
            _validate(path);
            using var stream = File.OpenRead(path);
            if (stream.Length > _maximumBytes) throw new InvalidDataException("Control record too large.");
            evidence.Add((path, Convert.ToHexString(SHA256.HashData(stream))));
        }
        return evidence.ToArray();
    }

    internal void Verify()
    {
        if (!_before.SequenceEqual(Snapshot()) || Exists(_lockPath) != (_lease is not null))
            throw new IOException("Control state changed during observation.");
    }

    public void Dispose() => _lease?.Dispose();
}
