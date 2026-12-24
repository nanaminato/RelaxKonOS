using System.IO.Enumeration;

namespace RelaxKonOS.PrivilegedHelper;

// Only trusted service discovery supplies the entry. No caller-controlled physical root.
internal sealed partial class SquidLinuxSource : LinuxTrustedFiles, ISquidSource
{
    internal static string BinaryStamp(CancellationToken ct)
    {
        var binary = File.ResolveLinkTarget(SquidInstanceProbe.Binary, true)?.FullName ?? SquidInstanceProbe.Binary;
        if (binary is not (SquidInstanceProbe.Binary or "/usr/sbin/squid-gnutls" or "/usr/sbin/squid-openssl"))
            throw new UnauthorizedAccessException();
        using var executable = Open(binary, false, ct);
        return Inspect(executable, false).Stamp;
    }

    public async Task<SquidSourceFile> ReadAsync(string path, int remainingBytes, CancellationToken ct)
    {
        if (!SquidNativeGraph.Safe(path)) throw new UnauthorizedAccessException();
        using var pinned = Open(path, false, ct);
        var before = Inspect(pinned, false);
        if (remainingBytes < 0 || before.Size > (ulong)Math.Min(remainingBytes, 4 * 1024 * 1024))
            throw new SquidSourceLimitException();
        // O_PATH lets us reject special files before opening anything for data.
        using var file = File.OpenHandle(Pinned(pinned), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (Inspect(file, false).Stamp != before.Stamp) throw new IOException();
        var bytes = new byte[(int)before.Size];
        for (var offset = 0; offset < bytes.Length;)
        {
            var count = await RandomAccess.ReadAsync(file, bytes.AsMemory(offset), offset, ct);
            if (count == 0) throw new IOException();
            offset += count;
        }
        Recheck(path, pinned, false, before.Stamp, ct);
        return new(before.Identity, bytes, before.Stamp);
    }

    public Task<IReadOnlyList<string>> MatchAsync(string pattern, int remainingFiles, CancellationToken ct)
    {
        if (!SquidNativeGraph.Safe(pattern, true) || !pattern.Contains('*')) throw new UnauthorizedAccessException();
        var slash = pattern.LastIndexOf('/');
        var path = pattern[..slash];
        var expression = pattern[(slash + 1)..];
        using var pinned = Open(path, true, ct);
        var before = Inspect(pinned, true);
        var names = Directory.EnumerateFileSystemEntries(Pinned(pinned)).Select(Path.GetFileName);
        var result = SelectMatches(names, expression, remainingFiles, ct);
        Recheck(path, pinned, true, before.Stamp, ct);
        return Task.FromResult<IReadOnlyList<string>>(result.Select(name => path + "/" + name).ToArray());
    }

    internal static List<string> SelectMatches(IEnumerable<string?> names, string expression, int limit, CancellationToken ct)
    {
        var result = new List<string>();
        var scanned = 0;
        foreach (var name in names)
        {
            ct.ThrowIfCancellationRequested();
            if (++scanned > 4096) throw new SquidSourceLimitException();
            if (string.IsNullOrEmpty(name) || name[0] == '.' && expression[0] != '.') continue;
            if (!FileSystemName.MatchesSimpleExpression(expression, name, ignoreCase: false)) continue;
            if (result.Count >= limit) throw new SquidSourceLimitException();
            result.Add(name);
        }
        result.Sort(StringComparer.Ordinal);
        return result;
    }
}

internal sealed class SquidSourceLimitException : IOException;
