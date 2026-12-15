using System.Runtime.InteropServices;
using System.Text;

namespace RelaxKonOS.Server.WebServer.Native;

// Parse only direct invocations, never command interpreters, wrappers or environment expansion.
// Optional systemd settings supplied by an unknown environment are not installation defaults.
internal sealed record NginxServiceArguments(string Executable, string? WorkingDirectory, string[] Arguments)
{
    internal static NginxServiceArguments Systemd(IEnumerable<ReadOnlyMemory<byte>> fragments, CancellationToken ct)
    {
        string[]? argv = null;
        string? workingDirectory = null;
        var utf8 = new UTF8Encoding(false, true);
        foreach (var fragment in fragments)
        {
            ct.ThrowIfCancellationRequested();
            var service = false;
            using var lines = new StringReader(utf8.GetString(fragment.Span));
            while (lines.ReadLine() is { } raw)
            {
                ct.ThrowIfCancellationRequested();
                var line = raw.Trim();
                if (line.Length == 0 || line[0] is '#' or ';') continue;
                if (line.EndsWith('\\') || line.Contains('\0')) throw new InvalidDataException();
                if (line.StartsWith('['))
                {
                    if (!line.EndsWith(']')) throw new InvalidDataException();
                    service = line == "[Service]";
                    continue;
                }
                if (!service) continue;
                var separator = line.IndexOf('=');
                if (separator <= 0) throw new InvalidDataException();
                var value = line[(separator + 1)..].Trim();
                switch (line[..separator].Trim())
                {
                    case "ExecStart":
                        if (value.Length == 0) { argv = null; break; }
                        if (argv != null) throw new InvalidDataException();
                        argv = Split(value);
                        break;
                    case "WorkingDirectory":
                        if (value.Length == 0) workingDirectory = null;
                        else if (Split(value) is [var path] && Path.IsPathFullyQualified(path)) workingDirectory = path;
                        else throw new InvalidDataException();
                        break;
                    case "RootDirectory" or "RootImage" or "BindPaths" or "BindReadOnlyPaths" or "TemporaryFileSystem":
                        if (value.Length != 0) throw new InvalidDataException();
                        break;
                }
            }
        }
        return From(argv, workingDirectory);
    }

    private static string[] Split(string text)
    {
        if (text.IndexOfAny(['$', '%', '\\', '\0']) >= 0) throw new InvalidDataException();
        var parts = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] is ' ' or '\t') { i++; continue; }
            if (parts.Count >= 33) throw new InvalidDataException();
            var quote = text[i] is '"' or '\'' ? text[i++] : '\0';
            var start = i;
            while (i < text.Length && (quote != '\0' ? text[i] != quote : text[i] is not (' ' or '\t')))
            {
                if (quote == '\0' && text[i] is '"' or '\'') throw new InvalidDataException();
                i++;
            }
            parts.Add(text[start..i]);
            if (quote == '\0') continue;
            if (i == text.Length || ++i < text.Length && text[i] is not (' ' or '\t')) throw new InvalidDataException();
        }
        return parts.ToArray();
    }

    internal static NginxServiceArguments Windows(string imagePath)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (string.IsNullOrWhiteSpace(imagePath) || imagePath.Length > 32767 || imagePath.Any(char.IsControl)
            || imagePath.Contains('%') || imagePath.Count(c => c == '"') % 2 != 0) throw new InvalidDataException();
        var args = CommandLineToArgvW(imagePath, out var count);
        if (args == 0) throw new InvalidDataException();
        try
        {
            if (count is < 1 or > 33) throw new InvalidDataException();
            var argv = Enumerable.Range(0, count).Select(i =>
                Marshal.PtrToStringUni(Marshal.ReadIntPtr(args, i * IntPtr.Size)) ?? throw new InvalidDataException()).ToArray();
            return From(argv, null);
        }
        finally { LocalFree(args); }
    }

    private static NginxServiceArguments From(string[]? argv, string? workingDirectory)
    {
        if (argv is not [var executable, ..] || !Path.IsPathFullyQualified(executable)
            || !string.Equals(Path.GetFileName(executable), OperatingSystem.IsWindows() ? "nginx.exe" : "nginx",
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException();
        return new(Path.GetFullPath(executable), workingDirectory, argv[1..]);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint handle);
}
