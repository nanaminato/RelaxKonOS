using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using RelaxKonOS.Protocol.Privileged;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.ManagedRuntimes.ComponentPackages;
using RelaxKonOS.Server.Tunnels;

namespace RelaxKonOS.PrivilegedHelper;

internal sealed record FrpcSystemdState(int Pid, Guid Invocation)
{
    internal const string Properties = "Id,LoadState,ActiveState,SubState,MainPID,InvocationID,NeedDaemonReload," +
        "FragmentPath,DropInPaths,User,Group,RootDirectory,RootImage,ControlGroup";

    internal static FrpcSystemdState Parse(string output, string unit, string account)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = line.IndexOf('=');
            if (i < 1 || !fields.TryAdd(line[..i], line[(i + 1)..])) throw new InvalidDataException();
        }
        var keys = Properties.Split(',');
        if (fields.Count != keys.Length || !keys.All(fields.ContainsKey) ||
            fields["Id"] != unit || fields["FragmentPath"] != "/etc/systemd/system/" + unit ||
            fields["User"] != account || fields["Group"] != account ||
            fields["ControlGroup"] != "/system.slice/" + unit ||
            fields["DropInPaths"] != "" || fields["RootImage"] != "" || fields["RootDirectory"] is not ("" or "/") ||
            fields["NeedDaemonReload"] != "no" || fields["LoadState"] != "loaded" ||
            fields["ActiveState"] != "active" || fields["SubState"] != "running" ||
            !int.TryParse(fields["MainPID"], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 1 ||
            !Guid.TryParseExact(fields["InvocationID"], "N", out var invocation) || invocation == Guid.Empty)
            throw new InvalidDataException();
        return new(pid, invocation);
    }

    internal long CheckProcess(string stat, string command, string cgroup, string unit, string binary, string config)
    {
        var prefix = Pid.ToString(CultureInfo.InvariantCulture) + " (frpc) ";
        if (!stat.StartsWith(prefix, StringComparison.Ordinal) || command != $"{binary}\0-c\0{config}\0" ||
            cgroup != $"0::/system.slice/{unit}\n") throw new InvalidDataException();
        var fields = stat[prefix.Length..].Split(' ');
        if (fields.Length < 20 || fields[0] is not ("R" or "S" or "D") ||
            !long.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || ticks <= 0)
            throw new InvalidDataException();
        return ticks;
    }

    internal static string Digest(string manifest)
    {
        var hashes = JsonSerializer.Deserialize<Dictionary<string, string>>(manifest,
            new JsonSerializerOptions { AllowDuplicateProperties = false });
        if (hashes == null || hashes.Count != 2 || !hashes.ContainsKey("frpc") || !hashes.ContainsKey("frps") ||
            hashes.Values.Any(hash => hash is not { Length: 64 } || !hash.All(char.IsAsciiHexDigitUpper)))
            throw new InvalidDataException();
        return hashes["frpc"];
    }
}

internal static partial class LinuxFrpServiceManager
{
    internal static string ClientUnit(Guid id) => Unit("frpc-" + id.ToString("N"));

    // Called only with a server-authorized target. Never enter the lifecycle handler,
    // create a lock file, read journal logs or return configuration bytes.
    internal static async Task<(FrpcSample Sample, FrpcConfiguration? Projection)> ObserveClientAsync(
        Guid id, ReadOnlyMemory<byte> scopeKey, CancellationToken ct)
    {
        if (id == Guid.Empty || scopeKey.Length != 32) throw new ArgumentException();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        return await ClientReader.ReadAsync(id, scopeKey, deadline.Token);
    }

    private sealed class ClientReader : LinuxTrustedFiles
    {
        internal static async Task<(FrpcSample, FrpcConfiguration?)> ReadAsync(
            Guid id, ReadOnlyMemory<byte> scopeKey, CancellationToken ct)
        {
            var key = "frpc-" + id.ToString("N");
            var unit = Unit(key);
            var folder = DirectoryFor(key);
            var binary = Executable(Version, false);
            var versionRoot = Path.GetDirectoryName(binary)!;
            var config = folder + "/active.toml";
            var archive = PinnedArchives.LinuxFrp(RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => false, Architecture.Arm64 => true, _ => throw new PlatformNotSupportedException()
            });
            var stamps = new Dictionary<string, string>();
            async Task<string> Text(string path)
            {
                using var handle = Open(path, false, ct);
                var metadata = Inspect(handle, false);
                if (metadata.Size > 16384) throw new InvalidDataException();
                stamps.Add(path, metadata.Stamp);
                using var stream = File.OpenRead(Pinned(handle));
                var text = await ReadTextAsync(stream, ct);
                Recheck(path, handle, false, metadata.Stamp, ct);
                return text;
            }
            var instance = JsonSerializer.Deserialize<Instance>(await Text(folder + "/instance.json"),
                new JsonSerializerOptions
                {
                    AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
                });
            if (instance?.Version != Version || instance.AppliedIdentity is not { Length: 64 } ||
                !instance.AppliedIdentity.All(char.IsAsciiHexDigitUpper) ||
                await Text("/etc/systemd/system/" + unit) != UnitText(key, instance) ||
                await Text(versionRoot + "/.verified-package") != archive.Sha256) throw new InvalidDataException();
            var digest = FrpcSystemdState.Digest(await Text(versionRoot + "/.helper-integrity.json"));
            using var executable = Open(binary, false, ct);
            var image = Inspect(executable, false);
            if (image.Size is 0 or > 134217728 || (image.Mode & 0xC00) != 0) throw new InvalidDataException();
            using (var stream = File.OpenRead(Pinned(executable)))
                if (Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)) != digest) throw new InvalidDataException();

            using var active = Open(config, false, ct);
            var file = Inspect(active, false);
            if (file.Size is 0 or > 1048576 || (file.Mode & 0xfff) != 0x1a0) throw new InvalidDataException();

            async Task<(FrpcSystemdState State, long Ticks)> Running()
            {
                var state = FrpcSystemdState.Parse(await CommandAsync("/usr/bin/systemctl",
                    ["show", "--all", "--no-pager", "--property=" + FrpcSystemdState.Properties, unit], ct), unit, Account);
                var proc = "/proc/" + state.Pid.ToString(CultureInfo.InvariantCulture);
                using var process = OpenProcessImage(state.Pid);
                if (process == null || Inspect(process, false).Stamp != image.Stamp ||
                    new FileInfo(proc + "/exe").LinkTarget != binary ||
                    !ProcessSeesFile(state.Pid, config, file.Stamp)) throw new InvalidDataException();
                async Task<string> Field(string name)
                {
                    using var stream = File.OpenRead(proc + "/" + name);
                    return await ReadTextAsync(stream, ct);
                }
                return (state, state.CheckProcess(await Field("stat"), await Field("cmdline"),
                    await Field("cgroup"), unit, binary, config));
            }

            var before = await Running();
            var bytes = new byte[(int)file.Size];
            try
            {
                using var stream = File.OpenRead(Pinned(active));
                await stream.ReadExactlyAsync(bytes, ct);
                var projection = FrpcConfigurationReader.Read(bytes, scopeKey.Span);
                if (await Running() != before) throw new IOException();
                Recheck(config, active, false, file.Stamp, ct);
                Recheck(binary, executable, false, image.Stamp, ct);
                foreach (var (path, stamp) in stamps)
                {
                    using var latest = Open(path, false, ct);
                    if (Inspect(latest, false).Stamp != stamp) throw new IOException();
                }
                var sample = new FrpcSample(FrpcOwner.LinuxSystemd, unit, before.State.Invocation.ToString("N"),
                    before.State.Pid, before.Ticks, image.Stamp, file.Identity, Convert.ToHexString(SHA256.HashData(bytes)),
                    config, ["-c", config], true, true);
                return (sample, projection);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
    }
}
