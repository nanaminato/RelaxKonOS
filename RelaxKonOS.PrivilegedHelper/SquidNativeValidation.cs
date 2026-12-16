using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RelaxKonOS.ManagedRuntimes.ComponentPackages;

namespace RelaxKonOS.PrivilegedHelper;

internal enum SquidParseOutcome { Unavailable, Rejected, Accepted, Changed, TimedOut }

internal sealed partial class SquidLinuxSource
{
    private const string Sandbox = "/usr/bin/bwrap";
    private const string ValidationRoot = "/run";

    [DllImport("libc", SetLastError = true)]
    private static extern int mkdir([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    internal static string? ValidatorPackage(string owners, string binary)
    {
        if (binary is not (SquidInstanceProbe.Binary or "/usr/sbin/squid-gnutls" or "/usr/sbin/squid-openssl"))
            return null;
        var lines = owners.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length != 2) return null;
        bool Owned(string name, string file) => lines.Any(line => line == name + ": " + file ||
            line == name + ":amd64: " + file || line == name + ":arm64: " + file);
        if (!Owned("bubblewrap", Sandbox)) return null;
        if (Owned("squid", binary)) return "squid";
        return Owned("squid-openssl", binary) ? "squid-openssl" : null;
    }

    internal static ProcessStartInfo ParseCommand(string binary, string stagedEtc, string entry)
    {
        if (!SquidNativeGraph.Safe(entry) || binary is not (SquidInstanceProbe.Binary or
            "/usr/sbin/squid-gnutls" or "/usr/sbin/squid-openssl")) throw new UnauthorizedAccessException();
        var start = new ProcessStartInfo(Sandbox)
        {
            WorkingDirectory = "/", UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment.Clear();
        start.Environment["LC_ALL"] = "C";
        string[] args = [
            "--die-with-parent", "--new-session", "--unshare-user", "--uid", "65534", "--gid", "65534",
            "--unshare-net", "--unshare-ipc", "--unshare-pid", "--unshare-uts", "--cap-drop", "ALL",
            "--clearenv", "--setenv", "LC_ALL", "C", "--hostname", "squid-validator",
            "--ro-bind", "/usr", "/usr", "--symlink", "usr/lib", "/lib", "--symlink", "usr/lib64", "/lib64",
            "--ro-bind", stagedEtc, "/etc", "--dev", "/dev", "--proc", "/proc",
            "--dir", "/run", "--dir", "/var/log/squid", "--dir", "/var/spool/squid", "--dir", "/tmp",
            "--chdir", "/", "--", binary, "-f", entry, "-k", "parse"
        ];
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return start;
    }

    internal static bool Accepted(int exitCode, string stdout, string stderr) =>
        exitCode == 0 && !stdout.Contains("FATAL:", StringComparison.OrdinalIgnoreCase) &&
        !stderr.Contains("FATAL:", StringComparison.OrdinalIgnoreCase) &&
        !stdout.Contains("ERROR:", StringComparison.OrdinalIgnoreCase) &&
        !stderr.Contains("ERROR:", StringComparison.OrdinalIgnoreCase);

    internal static async Task<SquidParseOutcome> ParseAsync(SquidValidationTree tree, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsLinux()) return SquidParseOutcome.Unavailable;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try { return await ParseLinuxAsync(tree, timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return SquidParseOutcome.TimedOut; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or PlatformNotSupportedException or DllNotFoundException or EntryPointNotFoundException
            or System.ComponentModel.Win32Exception)
        { return SquidParseOutcome.Unavailable; }
    }

    [SupportedOSPlatform("linux")]
    private static async Task<SquidParseOutcome> ParseLinuxAsync(SquidValidationTree tree, CancellationToken ct)
    {
        var binary = File.ResolveLinkTarget(SquidInstanceProbe.Binary, true)?.FullName ?? SquidInstanceProbe.Binary;
        if (binary is not (SquidInstanceProbe.Binary or "/usr/sbin/squid-gnutls" or "/usr/sbin/squid-openssl"))
            return SquidParseOutcome.Unavailable;
        using var executable = Open(binary, false, ct);
        using var sandbox = Open(Sandbox, false, ct);
        var sandboxStamp = Inspect(sandbox, false).Stamp;
        if (Inspect(executable, false).Stamp != tree.BinaryStamp) return SquidParseOutcome.Changed;
        var owners = await CommandAsync("/usr/bin/dpkg-query", ["-S", binary, Sandbox], ct);
        if (ValidatorPackage(owners, binary) is not { } package ||
            !PackageIdentityPolicy.OnlyConfigurationChanges(await CommandAsync("/usr/bin/dpkg",
                ["--verify", package, "bubblewrap"], ct))) return SquidParseOutcome.Unavailable;

        using var parent = Open(ValidationRoot, true, ct);
        var root = ValidationRoot + "/squid-check-" + Guid.NewGuid().ToString("N");
        if (mkdir(root, 0x1c0) != 0) throw new IOException(); // exclusive 0700
        try
        {
            var staged = Directory.CreateDirectory(Path.Combine(root, "squid")).FullName;
            await tree.MaterializeAsync(staged, ct);
            // No account database, live /etc, network access or service-management socket in the namespace.
            await File.WriteAllTextAsync(root + "/passwd",
                "proxy:x:13:13:proxy:/:/usr/sbin/nologin\nnobody:x:65534:65534:nobody:/:/usr/sbin/nologin\n", ct);
            await File.WriteAllTextAsync(root + "/group", "proxy:x:13:\nnogroup:x:65534:\n", ct);
            await File.WriteAllTextAsync(root + "/hosts", "127.0.0.1 localhost squid-validator\n", ct);
            Recheck(binary, executable, false, tree.BinaryStamp, ct);
            Recheck(Sandbox, sandbox, false, sandboxStamp, ct);
            using var process = Process.Start(ParseCommand(binary, root, tree.Entry)) ?? throw new IOException();
            try
            {
                process.StandardInput.Close();
                var stdout = ReadTextAsync(process.StandardOutput.BaseStream, ct);
                var stderr = ReadTextAsync(process.StandardError.BaseStream, ct);
                await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(ct)).WaitAsync(ct);
                Recheck(binary, executable, false, tree.BinaryStamp, ct);
                Recheck(Sandbox, sandbox, false, sandboxStamp, ct);
                if ((await stderr).Contains("bwrap:", StringComparison.OrdinalIgnoreCase)) return SquidParseOutcome.Unavailable;
                return Accepted(process.ExitCode, await stdout, await stderr) ? SquidParseOutcome.Accepted : SquidParseOutcome.Rejected;
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
