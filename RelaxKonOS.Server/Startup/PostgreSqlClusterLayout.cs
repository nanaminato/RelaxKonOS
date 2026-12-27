using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.Startup;

internal sealed class PostgreSqlClusterLayout : DatabaseClusterLayout
{
    internal override string Engine => "postgresql";
    internal override string Version => "18";
    internal override string StagingPrefix => ".pg-recovery-";

    // Ordinary initdb layout only. Shared storage, logs and external secrets are not portable.
    private static IReadOnlyList<string> DataDirectories { get; } =
    [
        "base", "global", "pg_commit_ts", "pg_dynshmem", "pg_logical", "pg_multixact", "pg_notify",
        "pg_replslot", "pg_serial", "pg_snapshots", "pg_stat", "pg_stat_tmp", "pg_subtrans", "pg_tblspc",
        "pg_twophase", "pg_wal", "pg_xact"
    ];

    internal override IReadOnlyList<string> Settings { get; } =
        ["postgresql.conf", "postgresql.auto.conf", "pg_hba.conf", "pg_ident.conf", "postmaster.opts"];

    internal override void CheckPath(string name, bool directory)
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

    internal override void Verify(string data, string control, string bin, string tools)
    {
        var root = new PinnedDirectoryReader([data]);
        foreach (var directory in DataDirectories)
            root.IdentifyDirectory(Path.Combine(data, directory));
        var path = Path.Combine(data, "global", "pg_control");
        if (root.Digest(path, root.Identify(path), 8192) != control ||
            !root.ReadPinned(Path.Combine(data, "PG_VERSION"), 8).Bytes.Span.SequenceEqual("18\n"u8) ||
            File.Exists(Path.Combine(data, "postmaster.pid"))) throw new InvalidDataException();

        VerifyTools(bin, tools, "postgres", "pg_controldata", "pg_checksums");

        var status = Inspect(bin, "pg_controldata", "-D", data).Split('\n');
        string Field(string name) => status.Single(line => line.StartsWith(name + ":", StringComparison.Ordinal))
            .Split(':', 2)[1].Trim();
        var redo = Field("Latest checkpoint's REDO WAL file");
        if (!Inspect(bin, "postgres", "--version").StartsWith("postgres (PostgreSQL) 18.", StringComparison.Ordinal) ||
            Field("Database cluster state") != "shut down" || Field("Data page checksum version") != "1" ||
            redo.Length != 24 || !redo.All(char.IsAsciiHexDigitUpper) ||
            !int.TryParse(Field("Bytes per WAL segment"), out var segment) || segment <= 0)
            throw new InvalidDataException();
        var wal = Path.Combine(data, "pg_wal", redo);
        root.Identify(wal);
        if (new FileInfo(wal).Length != segment) throw new InvalidDataException();
        Inspect(bin, "pg_checksums", "--check", "-D", data);
    }
}
