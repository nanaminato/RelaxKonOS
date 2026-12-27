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
    internal static bool Hash(string s) => s.Length == 64 && s.All(char.IsAsciiHexDigitUpper);

    internal static int Run(string[] args)
    {
        DatabaseClusterLayout layout = args[0] switch
        {
            "postgresql-cluster" => new PostgreSqlClusterLayout(),
            _ => throw new ArgumentException(nameof(args))
        };
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            !Console.IsInputRedirected || !Console.IsOutputRedirected ||
            args is not [_, "export" or "restore", var source, var target, var subject,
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
            if (key.All(b => b == 0) || EncryptedBusinessStateVault.KeyFingerprint(key) != fingerprint) return 66;
            var archive = new DatabaseClusterArchive(layout,
                $"transfer.{layout.Engine}.cluster.linux-x64.{layout.Version}/{source}/{control}/{tools}", target, batch, key);
            if (sending)
            {
                if (input.ReadByte() != -1) return 66;
                RequirePrivate(path);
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
        var staging = Path.Combine(parent, layout.StagingPrefix + Guid.NewGuid().ToString("N"));
        if (mkdir(staging, (uint)Private) != 0) throw new IOException();
        try
        {
            var data = Directory.CreateDirectory(Path.Combine(staging, "data"), Private).FullName;
            var settings = Directory.CreateDirectory(Path.Combine(staging, "source-settings"), Private).FullName;
            archive.Restore(data, input);
            layout.Verify(data, control, bin, tools);
            foreach (var name in layout.Settings)
            {
                var source = Path.Combine(data, name);
                if (File.Exists(source)) File.Move(source, Path.Combine(settings, name));
            }
            // Publish only after the final authenticated marker, EOF and offline engine checks.
            const int cwd = -100;
            const uint noReplace = 1;
            if (renameat2(cwd, staging, cwd, path, noReplace) != 0) throw new IOException();
        }
        catch
        {
            Directory.Delete(staging, true);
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
    internal abstract void CheckPath(string name, bool directory);
    internal abstract void Verify(string data, string control, string bin, string tools);

    protected static void VerifyTools(string bin, string tools, params string[] names)
    {
        var executables = new PinnedDirectoryReader([bin]);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var tool in names)
            sha.AppendData(executables.ReadPinned(Path.Combine(bin, tool), 64 << 20).Bytes.Span);
        if (Convert.ToHexString(sha.GetHashAndReset()) != tools) throw new InvalidDataException();
    }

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
