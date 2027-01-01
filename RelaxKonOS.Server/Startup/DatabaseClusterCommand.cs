using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Startup;

// Offline transport of a trusted, cleanly stopped cluster. No SQL, service
// registration, remote authentication or replacement of an existing data directory.
internal static class DatabaseClusterCommand
{
    private static bool Hash(string s) => s.Length == 64 && s.All(char.IsAsciiHexDigitUpper);

    internal static int Run(string[] args)
    {
        DatabaseClusterLayout layout = args[0] switch
        {
            "postgresql-cluster" => new PostgreSqlClusterLayout(),
            "mysql-cluster" => new MySqlClusterLayout(),
            _ => throw new ArgumentException(nameof(args))
        };
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            !Console.IsOutputRedirected) return 64;
        if (args is ["mysql-cluster", "inspect", var expected, var prefix, var directory])
        {
            if (!Hash(expected) || !Path.IsPathFullyQualified(prefix) || !Path.IsPathFullyQualified(directory))
                return 64;
            try
            {
                if (geteuid() == 0) return 66;
                RequirePrivate(directory);
                using var held = layout.HoldSource(directory);
                var digest = DatabaseClusterArchive.Inventory(directory, layout);
                layout.Verify(directory, digest, prefix, expected);
                Console.WriteLine(digest);
                return 0;
            }
            catch (Exception)
            {
                Console.Error.WriteLine("mysql.cluster_refused");
                return 66;
            }
        }
        if (!Console.IsInputRedirected || args is not [_, "export" or "restore", var source, var target, var subject,
                var control, var tools, var fingerprint, var bin, var path] ||
            !Hash(source) || !Hash(target) || source == target || !Hash(control) || !Hash(tools) || !Hash(fingerprint) ||
            !Guid.TryParseExact(subject, "D", out var batch) || batch == Guid.Empty ||
            !Path.IsPathFullyQualified(bin) || !Path.IsPathFullyQualified(path)) return 64;

        var key = new byte[32];
        try
        {
            if (geteuid() == 0) return 66;
            bool sending = args[1] == "export";
            string host = File.ReadAllText("/etc/machine-id").Trim();
            if (!Guid.TryParseExact(host, "N", out var machine) || machine == Guid.Empty ||
                Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(host))) != (sending ? source : target))
                return 66;
            using var input = Console.OpenStandardInput();
            input.ReadExactly(key);
            if (!EncryptedBusinessStateVault.ValidKey(key) || EncryptedBusinessStateVault.KeyFingerprint(key) != fingerprint) return 66;
            var archive = new DatabaseClusterArchive(layout,
                $"transfer.{layout.Engine}.cluster.linux-x64.{layout.Version}/{source}/{control}/{tools}", target, batch, key);
            if (sending)
            {
                if (input.ReadByte() != -1) return 66;
                RequirePrivate(path);
                using var held = layout.HoldSource(path);
                using var output = Console.OpenStandardOutput();
                archive.Export(path, output, () => layout.Verify(path, control, bin, tools));
            }
            else
                Restore(layout, archive, path, input, control, bin, tools);
            return 0;
        }
        catch (Exception)
        {
            Console.Error.WriteLine($"{layout.Engine}.cluster_refused");
            return 66;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int renameat2(int from, string oldPath, int to, string newPath, uint flags);
    [DllImport("libc")]
    private static extern uint geteuid();
    [DllImport("libc", SetLastError = true)]
    private static extern int mkdir(string path, uint mode);

    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    [SupportedOSPlatform("linux")]
    private static void RequirePrivate(string path)
    {
        new PinnedDirectoryReader([path]).IdentifyDirectory(path);
        if (File.GetUnixFileMode(path) != Private) throw new InvalidDataException();
    }

    [SupportedOSPlatform("linux")]
    private static void Restore(DatabaseClusterLayout layout, DatabaseClusterArchive archive, string path, Stream input,
        string control, string bin, string tools)
    {
        var parent = Path.GetDirectoryName(path) ?? throw new InvalidDataException();
        if (Path.GetFullPath(path) != path || string.IsNullOrEmpty(Path.GetFileName(path)) || Path.Exists(path))
            throw new InvalidDataException();
        RequirePrivate(parent);
        var guard = new PinnedDirectoryReader([parent]);
        var staging = Path.Combine(parent, layout.StagingPrefix + Guid.NewGuid().ToString("N"));
        if (mkdir(staging, (uint)Private) != 0) throw new IOException();
        var identity = guard.IdentifyDirectory(staging);
        try
        {
            var data = Directory.CreateDirectory(Path.Combine(staging, "data"), Private).FullName;
            var settings = Directory.CreateDirectory(Path.Combine(staging, "source-settings"), Private).FullName;
            var tree = new RestoredClusterTree(staging, data, settings);
            archive.Restore(data, input, tree);
            layout.Verify(data, control, bin, tools);
            foreach (var name in layout.Settings)
            {
                var source = Path.Combine(data, name);
                tree.Separate(source, Path.Combine(settings, name));
            }
            tree.Verify();
            RequirePrivate(parent);
            if (guard.IdentifyDirectory(staging) != identity) throw new InvalidDataException();
            // Publish only after the final authenticated marker, EOF and offline engine checks.
            const int cwd = -100;
            const uint noReplace = 1;
            if (renameat2(cwd, staging, cwd, path, noReplace) != 0) throw new IOException();
        }
        catch
        {
            if (guard.IdentifyDirectory(staging) == identity) Directory.Delete(staging, true);
            throw;
        }
    }
}

internal abstract class DatabaseClusterLayout
{
    internal abstract string Engine { get; }
    internal abstract string Version { get; }
    internal abstract string StagingPrefix { get; }
    internal abstract IReadOnlyList<string> Settings { get; }
    internal virtual IDisposable? HoldSource(string data) => null;
    internal abstract void CheckPath(string name, bool directory);
    internal abstract void Verify(string data, string control, string bin, string tools);

    private sealed class ToolDirectory(string bin) : PinnedDirectoryReader([bin])
    {
        internal void Verify(string tools, string[] names)
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            foreach (var name in names)
            {
                using var pinned = Authorized(Path.Combine(bin, name), false);
                using var file = new FileStream(pinned.Handle, FileAccess.Read);
                var length = file.Length;
                if (length is <= 0 or > 1L << 30) throw new InvalidDataException();
                int count;
                while ((count = file.Read(buffer)) != 0) sha.AppendData(buffer, 0, count);
                if (file.Position != length || file.Length != length) throw new InvalidDataException();
            }
            if (Convert.ToHexString(sha.GetHashAndReset()) != tools) throw new InvalidDataException();
        }
    }

    protected static void VerifyTools(string bin, string tools, params string[] names) =>
        new ToolDirectory(bin).Verify(tools, names);

    protected static string Inspect(string bin, string name, params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(bin, name))
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true, WorkingDirectory = bin
        };
        start.Environment["LC_ALL"] = "C";
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var child = Process.Start(start) ?? throw new IOException();
        child.StandardInput.Close();
        var stdout = child.StandardOutput.ReadToEndAsync();
        var stderr = child.StandardError.ReadToEndAsync();
        if (!child.WaitForExit(600_000)) { child.Kill(true); throw new TimeoutException(); }
        stderr.GetAwaiter().GetResult();
        if (child.ExitCode != 0) throw new InvalidDataException();
        return stdout.GetAwaiter().GetResult();
    }
}
