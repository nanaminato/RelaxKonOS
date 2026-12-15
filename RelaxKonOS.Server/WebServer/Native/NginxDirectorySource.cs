using System.IO.Enumeration;
using System.Text;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.WebServer.Native;

internal sealed partial class NginxDirectorySource(IEnumerable<string> authorizedDirectories)
    : PinnedDirectoryReader(authorizedDirectories), INginxSource
{
    public async ValueTask<NginxFile> ReadAsync(string path, int remainingBytes, CancellationToken ct)
    {
        var file = await ReadPinnedAsync(path, remainingBytes, ct);
        return new(file.Identity, file.PathStamp, file.Bytes);
    }

    public ValueTask<NginxMatches> MatchAsync(string pattern, int remainingEntries, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(pattern) ?? throw new UnauthorizedAccessException();
        var mask = Path.GetFileName(pattern);
        if (directory.IndexOfAny(['*', '?', '[']) >= 0 || mask.Contains('[') || !mask.All(char.IsAscii))
            throw new NotSupportedException("Unsupported wildcard.");
        using var opened = Authorized(directory, true);
        var pinned = OperatingSystem.IsLinux()
            ? "/proc/self/fd/" + opened.Handle.DangerousGetHandle().ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture)
            : directory;
        var matches = new List<string>();
        var examined = 0;
        foreach (var item in Directory.EnumerateFileSystemEntries(pinned))
        {
            ct.ThrowIfCancellationRequested();
            if (++examined > remainingEntries) throw new IOException("Directory budget exceeded.");
            var name = Path.GetFileName(item);
            if (OperatingSystem.IsLinux() && name.StartsWith('.') && !mask.StartsWith('.')) continue;
            if (name.Contains('\ufffd') || mask.Contains('?') && !name.All(char.IsAscii)) throw new NotSupportedException();
            if (FileSystemName.MatchesSimpleExpression(mask, name, OperatingSystem.IsWindows()))
                matches.Add(Path.Combine(directory, name));
        }
        // Linux glob in the C locale follows byte order. Keep native enumeration order on Windows.
        if (OperatingSystem.IsLinux())
            matches.Sort((a, b) => Encoding.UTF8.GetBytes(a).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(b)));
        return ValueTask.FromResult(new NginxMatches(opened.Stamp, matches, examined));
    }
}
