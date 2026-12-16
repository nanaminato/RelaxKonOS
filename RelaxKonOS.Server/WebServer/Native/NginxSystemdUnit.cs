using System.Security.Cryptography;
using System.Text.Json;

namespace RelaxKonOS.Server.WebServer.Native;

// Inputs are the server's ordered, authorized systemd search roots (highest priority first).
// Read files directly so a missing bus, a shell script or a candidate executable is never launched.
internal static class NginxSystemdUnit
{
    internal static async Task<NginxLaunch?> ReadAsync(string service, IReadOnlyList<string> roots,
        string? prefix, string? config, CancellationToken ct)
    {
        if (service.Length is 0 or > 128 || !service.EndsWith(".service", StringComparison.Ordinal)
            || service.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_'))
            || roots.Count is 0 or > 16) throw new InvalidDataException();
        var parts = new List<ReadOnlyMemory<byte>>();
        var stamps = new List<string>();
        var remaining = 1024 * 1024;
        var inspected = 0;
        async Task AddAsync(string path, NginxDirectorySource files)
        {
            if (parts.Count >= 128) throw new InvalidDataException();
            var file = await files.ReadAsync(path, remaining, ct);
            remaining -= file.Bytes.Length;
            parts.Add(file.Bytes);
            stamps.Add(path);
            stamps.Add(file.PathStamp);
            stamps.Add(Convert.ToHexStringLower(SHA256.HashData(file.Bytes.Span)));
        }

        var dropIns = new SortedDictionary<string, (string Path, NginxDirectorySource Files)>(StringComparer.Ordinal);
        var typeDefaults = new Dictionary<string, (string Path, NginxDirectorySource Files)>(StringComparer.Ordinal);
        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            if (!Exists(root, directory: true)) continue;
            var files = new NginxDirectorySource([root]);
            var unit = Path.Combine(root, service);
            if (parts.Count == 0 && Exists(unit, directory: false)) await AddAsync(unit, files);
            // Type-wide defaults also participate in the service definition.
            foreach (var folder in new[] { service + ".d", "service.d" })
            {
                var directory = Path.Combine(root, folder);
                if (!Exists(directory, directory: true)) continue;
                var matches = await files.MatchAsync(Path.Combine(directory, "*.conf"), 2048 - inspected, ct);
                inspected += matches.Examined;
                stamps.Add(matches.DirectoryStamp);
                foreach (var match in matches.Paths)
                {
                    var name = Path.GetFileName(match);
                    if (!name.All(char.IsAscii)) throw new InvalidDataException();
                    if (folder == "service.d") typeDefaults.TryAdd(name, (match, files));
                    else dropIns.TryAdd(name, (match, files));
                }
            }
        }
        if (parts.Count == 0) return dropIns.Count == 0 ? null : throw new InvalidDataException();
        foreach (var (name, item) in typeDefaults) dropIns.TryAdd(name, item);
        foreach (var (_, (path, files)) in dropIns) await AddAsync(path, files);
        var launch = NginxServiceArguments.Systemd(parts, ct);
        var generation = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(stamps)));
        return new(NginxEvidenceKind.Service, "systemd:" + service, generation, launch.Executable,
            launch.WorkingDirectory, prefix, config, launch.Arguments);
    }

    private static bool Exists(string path, bool directory)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        if ((attributes & FileAttributes.ReparsePoint) != 0
            || ((attributes & FileAttributes.Directory) != 0) != directory) throw new InvalidDataException();
        return true;
    }
}
