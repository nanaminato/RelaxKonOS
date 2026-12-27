using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Startup;

// Same Linux x64 build, single self-contained InnoDB data directory, slow shutdown.
// Neither restore nor inspection starts the server or opens an SQL connection.
internal sealed class MySqlClusterLayout : DatabaseClusterLayout
{
    internal override string Engine => "mysql";
    internal override string Version => "8.4";
    internal override string StagingPrefix => ".mysql-recovery-";
    internal override IReadOnlyList<string> Settings { get; } =
    [
        "auto.cnf", "mysqld-auto.cnf", "ca-key.pem", "ca.pem", "client-cert.pem", "client-key.pem",
        "private_key.pem", "public_key.pem", "server-cert.pem", "server-key.pem"
    ];

    private static readonly string[] Required = ["ibdata1", "mysql.ibd", "undo_001", "undo_002"];
    private static bool Match(string value, string pattern) =>
        Regex.IsMatch(value, @"\A" + pattern + @"\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal override void CheckPath(string name, bool directory)
    {
        if (name.Length is 0 or > 512 || name.Split('/') is not { Length: 1 or 2 } parts ||
            parts.Any(p => p.Length is 0 or > 255)) throw new InvalidDataException();

        var top = parts[0];
        if (parts.Length == 1 && !directory)
        {
            if (Required.Contains(top) || Settings.Contains(top) ||
                top is "mysql_upgrade_history" or "ib_buffer_pool" ||
                Match(top, @"#ib_16384_[01]\.dblwr")) return;
        }
        else if (parts.Length == 1 || !directory)
        {
            var leaf = parts[^1];
            bool allowed = top switch
            {
                "#innodb_temp" => directory,
                "#innodb_redo" => directory || Match(leaf, @"#ib_redo[0-9]+(_tmp)?"),
                "performance_schema" => directory || Match(leaf, @"[a-zA-Z0-9_]+\.sdi"),
                "mysql" => directory || Match(leaf, @"(general_log|slow_log)(\.CS[MV]|_[0-9]+\.sdi)"),
                _ => Match(top, "[a-zA-Z0-9_]+") && (directory || Match(leaf, @"[a-zA-Z0-9_]+\.ibd"))
            };
            if (allowed) return;
        }
        throw new InvalidDataException();
    }

    // Linux F_OFD_SETLK, F_RDLCK from byte zero to EOF. A process-scoped lock
    // would be dropped by closing the separate handles used to hash ibdata1.
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct ReadLock
    {
        [FieldOffset(0)] public short Type;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int fcntl(SafeFileHandle fd, int command, ref ReadLock value);

    private sealed class InnoDbSource(string data) : PinnedDirectoryReader([data])
    {
        internal IDisposable Acquire()
        {
            var file = Authorized(Path.Combine(data, "ibdata1"), false);
            var request = new ReadLock();
            if (fcntl(file.Handle, 37, ref request) == 0) return file;
            file.Dispose();
            throw new IOException("Cannot acquire the offline data file.");
        }
    }

    internal override IDisposable HoldSource(string data) => new InnoDbSource(data).Acquire();

    internal override void Verify(string data, string control, string bin, string tools)
    {
        if (DatabaseClusterArchive.Inventory(data, this) != control) throw new InvalidDataException();
        var root = new PinnedDirectoryReader([data]);
        foreach (var name in new[] { "mysql", "sys", "performance_schema", "#innodb_temp", "#innodb_redo" })
            root.IdentifyDirectory(Path.Combine(data, name));

        string[] identity = Encoding.ASCII.GetString(root.ReadPinned(Path.Combine(data, "auto.cnf"), 256).Bytes.Span)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        const string prefix = "server-uuid=";
        if (identity is not ["[auto]", var line] || !line.StartsWith(prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(line[prefix.Length..], "D", out var id) || id == Guid.Empty)
            throw new InvalidDataException();
        using var history = JsonDocument.Parse(root.ReadPinned(Path.Combine(data, "mysql_upgrade_history"), 1 << 20).Bytes);
        var last = history.RootElement.GetProperty("upgrade_history").EnumerateArray().Last();
        var version = last.GetProperty("version").GetString();
        if (version is null || !version.StartsWith("8.4.", StringComparison.Ordinal))
            throw new InvalidDataException();
        VerifyTools(bin, tools, "sbin/mysqld", "bin/innochecksum");
        var server = Inspect(bin, "sbin/mysqld", "--no-defaults", "--version");
        if (!server.Contains($"  Ver {version} ", StringComparison.Ordinal) ||
            !Inspect(bin, "bin/innochecksum", "--version").Contains($"  Ver {version} ", StringComparison.Ordinal))
            throw new InvalidDataException();

        var redo = Path.Combine(data, "#innodb_redo");
        if (!Directory.EnumerateFiles(redo).Any(f => !f.EndsWith("_tmp", StringComparison.Ordinal) &&
                new FileInfo(f).Length > 0)) throw new InvalidDataException();
        var files = Required.Select(name => Path.Combine(data, name))
            .Concat(Directory.EnumerateDirectories(data).SelectMany(d => Directory.EnumerateFiles(d, "*.ibd")));
        foreach (var batch in files.Chunk(32))
        {
            foreach (var file in batch)
            {
                root.Identify(file);
                var size = new FileInfo(file).Length;
                if (size < 16384 || size % 16384 != 0)
                    throw new InvalidDataException();
            }
            Inspect(bin, "bin/innochecksum", batch);
        }
    }
}
