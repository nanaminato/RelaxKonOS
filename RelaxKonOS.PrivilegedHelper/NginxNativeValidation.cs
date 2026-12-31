using System.Diagnostics;
using System.Runtime.InteropServices;
using RelaxKonOS.ManagedRuntimes.ComponentPackages;
using RelaxKonOS.Server.WebServer.Native;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.PrivilegedHelper;

internal sealed partial class NginxNativePublication
{
    private const string Sandbox = "/usr/bin/bwrap";

    private static async Task<bool> ValidateAsync(Inspection plan, byte[] expected, byte[] candidate, CancellationToken ct)
    {
        var owners = (await CommandAsync("/usr/bin/dpkg-query", ["-S", Binary, Sandbox], ct))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        bool Owned(string name, string path) => owners.Any(s => s == name + ": " + path
            || s == name + ":amd64: " + path || s == name + ":arm64: " + path);
        Require(owners.Length == 2 && Owned("nginx", Binary) && Owned("bubblewrap", Sandbox));
        var bwrap = Stamp(Sandbox, ct);
        Require(PackageIdentityPolicy.OnlyConfigurationChanges(
            await CommandAsync("/usr/bin/dpkg", ["--verify", "nginx", "bubblewrap"], ct)));
        using var parent = Open("/run", true, ct);
        var root = "/run/nginx-check-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(root, (UnixFileMode)0x1c0);
        try
        {
            var staged = root + "/etc";
            Directory.CreateDirectory(staged + "/nginx/conf.d");
            var mounts = new List<string>();
            if (plan.Grant.Policy.Tls != null) Directory.CreateDirectory(root + TlsDirectory);
            foreach (var path in plan.Grant.Inputs.Keys.Where(p => p != Binary))
            {
                if (path.StartsWith(TlsDirectory, StringComparison.Ordinal))
                {
                    // Mount only the approved files, never the TLS directory or a
                    // staged configuration copy of a private key.
                    File.Create(root + path).Dispose();
                    mounts.Add(path);
                    continue;
                }
                var file = await plan.Configs.CaptureAsync(path, ct);
                var data = file.Bytes;
                if (path == Root + "/conf.d/" + plan.Grant.Policy.Target)
                {
                    if (!data.AsSpan().SequenceEqual(expected)) return false;
                    data = candidate;
                }
                var location = root + path;
                await File.WriteAllBytesAsync(location, data, ct);
                File.SetUnixFileMode(location, (UnixFileMode)0x1a4);
            }
            await File.WriteAllTextAsync(staged + "/passwd", "www-data:x:33:33:www-data:/:/usr/sbin/nologin\n", ct);
            await File.WriteAllTextAsync(staged + "/group", "www-data:x:33:\n", ct);
            var start = new ProcessStartInfo(Sandbox)
            {
                WorkingDirectory = "/", UseShellExecute = false, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.Environment.Clear();
            string[] args = ["--die-with-parent", "--new-session", "--unshare-user", "--uid", "65534", "--gid", "65534",
                "--unshare-ipc", "--unshare-pid", "--unshare-uts", "--cap-drop", "ALL",
                "--clearenv", "--setenv", "LC_ALL", "C", "--hostname", "nginx-validator",
                "--ro-bind", "/usr", "/usr", "--symlink", "usr/lib", "/lib", "--symlink", "usr/lib64", "/lib64",
                "--ro-bind", staged, "/etc", .. mounts.SelectMany(path => new[] { "--ro-bind", path, path }),
                "--dev", "/dev", "--dir", "/run",
                "--dir", "/var/log/nginx", "--dir", "/var/lib/nginx", "--dir", "/tmp",
                "--chdir", "/", "--", Binary, "-t", "-c", Entry];
            foreach (var arg in args) start.ArgumentList.Add(arg);
            bool PinnedInputs() => Stamp(Binary, ct) == plan.Grant.Inputs[Binary] && Stamp(Sandbox, ct) == bwrap
                && mounts.All(path => Stamp(path, ct) == plan.Grant.Inputs[path]);
            Require(PinnedInputs());
            using var process = NginxValidatorNetwork.Start(start, plan.Grant.Policy.ListenAddress);
            try
            {
                process.StandardInput.Close();
                var output = ReadTextAsync(process.StandardOutput.BaseStream, ct);
                var error = ReadTextAsync(process.StandardError.BaseStream, ct);
                await Task.WhenAll(output, error, process.WaitForExitAsync(ct)).WaitAsync(ct);
                var lines = (await error).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                return process.ExitCode == 0 && string.IsNullOrWhiteSpace(await output)
                    && lines.LastOrDefault() == "nginx: configuration file " + Entry + " test is successful"
                    && lines.All(line => line == "nginx: the configuration file " + Entry + " syntax is ok"
                        || line == "nginx: configuration file " + Entry + " test is successful"
                        || System.Text.RegularExpressions.Regex.IsMatch(line,
                            """^(?:nginx: \[warn\]|[0-9]{4}/[0-9]{2}/[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2} \[warn\] [0-9]+#[0-9]+:) the "user" directive makes sense only if the master process runs with super-user privileges, ignored in /etc/nginx/nginx\.conf:[0-9]+$"""))
                    && PinnedInputs();
            }
            finally { if (!process.HasExited) process.Kill(); }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task<int> OwnerAsync(Inspection plan, CancellationToken ct)
    {
        var issues = new HashSet<string>();
        var instances = await NginxNativeInventory.DiscoverAsync(plan.Configs, issues, ct);
        if (instances.Length != 1 || instances[0].Stamp != plan.Instance.Stamp || issues.Count != 0)
            throw new InvalidOperationException();
        var raw = await CommandAsync(Systemctl, ["show", "-p", "MainPID", "--value", Unit], ct);
        if (!int.TryParse(raw.Trim(), out var pid)) throw new IOException();
        var address = plan.Grant.Policy.ListenAddress;
        Require(NginxListener.IsLocal(address) && plan.Grant.Checks.All(c => c.Address == address));
        if (plan.Instance.ProcessState == WebServerProcessState.Stopped)
        {
            if (pid != 0) throw new IOException();
            return 0;
        }
        Require(pid > 1);
        // procfs prints each native-endian 32-bit word separately. Check both
        // tables so an extra listener on the opposite family still blocks edits.
        var bytes = System.Net.IPAddress.Parse(address).GetAddressBytes();
        var expectedTable = bytes.Length == 16 ? "tcp6" : "tcp";
        var expectedAddress = string.Concat(bytes.Chunk(4).Select(word => BitConverter.ToUInt32(word).ToString("X8")));
        var listeners = plan.Grant.Checks.Select(c => c.Port).Distinct().ToDictionary(p => $"{p:X4}", _ => new List<string>());
        foreach (var table in new[] { "tcp", "tcp6" })
        {
            foreach (var line in File.ReadLines("/proc/net/" + table).Skip(1))
            {
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length < 10 || fields[3] != "0A") continue;
                var port = fields[1][(fields[1].LastIndexOf(':') + 1)..];
                if (!listeners.TryGetValue(port, out var sockets)) continue;
                Require(table == expectedTable && fields[1] == $"{expectedAddress}:{port}" && fields[9] != "0");
                sockets.Add("socket:[" + fields[9] + "]");
            }
        }
        var owned = Directory.EnumerateFiles($"/proc/{pid}/fd")
            .Select(f => new FileInfo(f).LinkTarget).ToHashSet(StringComparer.Ordinal);
        Require(listeners.Values.All(sockets => sockets.Count == 1 && owned.Contains(sockets[0])));
        foreach (var path in plan.Grant.Inputs.Keys)
            Require(ProcessSeesFile(pid, path, Stamp(path, ct)));
        return pid;
    }

    // systemctl can return while the old workers still accept connections.
    // A successful request to a new worker alone does not prove cutover.
    private static HashSet<(int Pid, ulong Start)> Workers(int master)
    {
        var path = $"/proc/{master}/task/{master}/children";
        var children = File.ReadAllText(path);
        HashSet<(int, ulong)> workers = [];
        try
        {
            foreach (var child in children.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!int.TryParse(child, out var pid) || pid <= 1) throw new InvalidDataException();
                var stat = $"/proc/{pid}/stat";
                var start = NginxLinuxMaster.StartTicks(pid, File.ReadAllText(stat));
                var title = File.ReadAllText($"/proc/{pid}/cmdline").TrimEnd('\0', ' ');
                if (title == "nginx: worker process") workers.Add((pid, start));
                if (start != NginxLinuxMaster.StartTicks(pid, File.ReadAllText(stat))) return [];
            }
        }
        catch (IOException) { return []; }
        catch (InvalidDataException) { return []; }
        return children == File.ReadAllText(path) ? workers : [];
    }

    private static async Task<bool> ProbeAsync(Inspection plan, bool original, int pid, CancellationToken ct,
        HashSet<(int Pid, ulong Start)>? previous = null)
    {
        for (var i = 0; i < 20; i++)
        {
            if (await OwnerAsync(plan, ct) != pid) return false;
            var workers = Workers(pid);
            if (workers.Count > 0 && (previous == null || !workers.Overlaps(previous))
                && await NginxRouteChecks.VerifyAsync(plan.Grant.Checks, original, ct)
                && await OwnerAsync(plan, ct) == pid && workers.SetEquals(Workers(pid))) return true;
            if (previous == null) return false;
            await Task.Delay(150, ct);
        }
        return false;
    }
}
