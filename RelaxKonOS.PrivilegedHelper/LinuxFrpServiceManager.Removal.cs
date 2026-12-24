using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using System.Text.RegularExpressions;
using RelaxKonOS.ManagedRuntimes.ComponentPackages;

namespace RelaxKonOS.PrivilegedHelper;

internal static partial class LinuxFrpServiceManager
{
    // Called only while the component lifecycle lock is held. Unknown files never
    // confer ownership. Keep the configuration tree private after detaching it.
    private sealed class Removal : LinuxTrustedFiles
    {
        private const string Parent = "/var/lib/relaxkonos-components";
        private const string Intent = Parent + "/frp-removal.json";
        private const string Units = "/etc/systemd/system";
        private const string Release = "/versions/" + Version;
        private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        private sealed record Service(string Key, string MetadataHash, string ConfigurationHash, string State, string Startup);
        private sealed record Plan(Guid Id, string Package, string Client, string Server, Service[] Services);

        private static void Require(bool ok)
        {
            if (!ok) throw new UnauthorizedAccessException();
        }

        private static bool Exists(string path, bool directory = false)
        {
            try
            {
                using var handle = Open(path, directory, default);
                return true;
            }
            catch (FileNotFoundException) { return false; }
        }

        internal static bool Pending() => Exists(Intent);
        private static Task Sync(string directory) => RunAsync("/usr/bin/sync", [directory]);

        private static string[] Entries(string directory)
        {
            Require(Exists(directory, true));
            return Directory.EnumerateFileSystemEntries(directory).Select(path => Path.GetFileName(path))
                .Order(StringComparer.Ordinal).ToArray();
        }

        private static async Task<string> Hash(string path, ulong limit)
        {
            using var handle = Open(path, false, default);
            var before = Inspect(handle, false);
            Require(before.Size is > 0 && before.Size <= limit);
            await using var input = File.OpenRead(Pinned(handle));
            var digest = Convert.ToHexString(await SHA256.HashDataAsync(input));
            Recheck(path, handle, false, before.Stamp, default);
            return digest;
        }

        private static async Task<string> Text(string path)
        {
            using var handle = Open(path, false, default);
            var before = Inspect(handle, false);
            Require(before.Size is > 0 and <= 65536);
            await using var input = File.OpenRead(Pinned(handle));
            var value = await ReadTextAsync(input, default);
            Recheck(path, handle, false, before.Stamp, default);
            return value;
        }

        private static string Package => RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => PinnedArchives.LinuxFrp(false).Sha256,
            Architecture.Arm64 => PinnedArchives.LinuxFrp(true).Sha256,
            _ => throw new InvalidOperationException()
        };

        private static void RequireKey(string key) =>
            Require(key == "frps" || Regex.IsMatch(key, @"\Afrpc-[a-f0-9]{32}\z"));

        private static async Task CheckUnits(string[] keys)
        {
            var names = keys.Select(Unit).ToHashSet(StringComparer.Ordinal);
            // Filtering by glob in systemctl yields a nonzero status when the last
            // matching unit disappears. Require a successful enumeration instead.
            foreach (var command in new[] { "list-unit-files", "list-units" })
            {
                var output = await RunAsync("/usr/bin/systemctl", [command, "--all", "--no-legend", "--plain",
                    "--no-pager", "--full", "--type=service"]);
                foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var unit = line.Split(' ', 2)[0];
                    if (unit == "relaxkonos-frps.service" || unit.StartsWith("relaxkonos-frpc-", StringComparison.Ordinal))
                        Require(names.Contains(unit));
                }
            }
        }

        private static async Task<Service> InspectService(string key, Service? prior)
        {
            RequireKey(key);
            Require(!Publication.Protected(key, true));
            var directory = DirectoryFor(key);
            Require(Entries(directory).SequenceEqual(["active.toml", "instance.json"]));
            var metadata = directory + "/instance.json";
            var instance = JsonSerializer.Deserialize<Instance>(await Text(metadata)) ?? throw new IOException();
            Require(instance.Version == Version && WindowsRuntimeConfigurationWriter.ValidAppliedIdentity(
                key == "frps" ? ManagedRuntime.Frps : ManagedRuntime.Frpc, instance.AppliedIdentity));
            var meta = await Hash(metadata, 4096);
            var config = await Hash(directory + "/active.toml", 4194304);
            if (prior != null) Require(prior.Key == key && prior.MetadataHash == meta && prior.ConfigurationHash == config);
            var unit = Unit(key);
            var path = Units + "/" + unit;
            var state = (await RunAsync("/usr/bin/systemctl", ["show", unit,
                    "--property=FragmentPath,DropInPaths,ActiveState,MainPID,NeedDaemonReload,UnitFileState,LoadState"]))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split('=', 2))
                .ToDictionary(s => s[0], s => s[1]);
            Require(state["DropInPaths"] == "" && state["NeedDaemonReload"] == "no");
            if (!Exists(path))
            {
                Require(prior != null && state["FragmentPath"] == "" && state["LoadState"] == "not-found"
                    && state["ActiveState"] == "inactive" && state["MainPID"] == "0");
                return prior!;
            }
            Require(await Text(path) == UnitText(key, instance) && state["FragmentPath"] == path &&
                state["LoadState"] == "loaded" && state["UnitFileState"] is "enabled" or "disabled");
            if (state["ActiveState"] == "active")
            {
                Require(int.TryParse(state["MainPID"], out var pid) && pid > 1);
                using var process = OpenProcessImage(pid) ?? throw new IOException();
                using var binary = Open(Executable(Version, key == "frps"), false, default);
                Require(Inspect(process, false).Identity == Inspect(binary, false).Identity);
            }
            else Require(state["ActiveState"] is "inactive" or "failed" && state["MainPID"] == "0");
            return new(key, meta, config, state["ActiveState"], state["UnitFileState"]);
        }

        internal static async Task ExecuteAsync()
        {
            var plan = Pending() ? JsonSerializer.Deserialize<Plan>(await Text(Intent)) ?? throw new IOException() : null;
            if (plan != null)
            {
                Require(plan.Id != Guid.Empty && plan.Package == Package && plan.Services is { Length: <= 128 });
                await RunAsync("/usr/bin/systemctl", ["daemon-reload"]);
            }
            if (Exists(Root, true))
            {
                Require(Entries(Root).SequenceEqual(["instances", "versions"]) &&
                    Entries(Root + "/versions").SequenceEqual([Version]) &&
                    Entries(Root + Release).SequenceEqual([".helper-integrity.json", ".verified-package", "frpc", "frps"]));
                Require(await Text(Root + Release + "/.verified-package") == Package);
                _ = await Text(Root + Release + "/.helper-integrity.json");
                var client = await Hash(Root + Release + "/frpc", 134217728);
                var server = await Hash(Root + Release + "/frps", 134217728);
                Require(await VerifyVersionFilesAsync(Root + Release));
                var keys = Entries(Root + "/instances");
                Require(keys.Length <= 128);
                if (plan != null) Require(client == plan.Client && server == plan.Server &&
                    keys.SequenceEqual(plan.Services.Select(s => s.Key)));
                await CheckUnits(keys);
                var services = new List<Service>();
                for (int i = 0; i < keys.Length; i++)
                    services.Add(await InspectService(keys[i], plan?.Services[i]));
                if (plan == null)
                {
                    plan = new(Guid.NewGuid(), Package, client, server, services.ToArray());
                    var temp = Intent + "." + plan.Id.ToString("N");
                    await WriteDurableRootMetadataAsync(temp, JsonSerializer.Serialize(plan));
                    File.Move(temp, Intent);
                    await Sync(Parent);
                }

                // A retry may encounter any prefix already disabled or removed.
                // Validate the complete set before the first stop, then each unit again.
                foreach (var item in plan.Services)
                {
                    var path = Units + "/" + Unit(item.Key);
                    await InspectService(item.Key, item);
                    if (!Exists(path)) continue;
                    await RunAsync("/usr/bin/systemctl", ["disable", "--now", Unit(item.Key)]);
                    var stopped = await InspectService(item.Key, item);
                    Require(stopped.State == "inactive" && stopped.Startup == "disabled");
                    File.Delete(path);
                    await Sync(Units);
                }
                await RunAsync("/usr/bin/systemctl", ["daemon-reload"]);
                await CheckUnits([]);
                var retained = Archive(plan);
                Directory.CreateDirectory(retained, Private);
                Require(Exists(retained, true) && File.GetUnixFileMode(retained) == Private);
                await Sync(Parent);
                Directory.Move(Root, retained + "/payload");
                await Sync(retained);
                await Sync(Parent);
            }
            else await CheckUnits([]);
            if (plan == null) return;

            // Only remove the two pinned executables. Leave publication material,
            // provenance and the completed plan under the root-only archive.
            var archive = Archive(plan);
            Require(Exists(archive, true) && File.GetUnixFileMode(archive) == Private);
            var release = archive + "/payload" + Release;
            Require(await Text(release + "/.verified-package") == Package);
            foreach (var (name, expected) in new[] { ("frpc", plan.Client), ("frps", plan.Server) })
            {
                var path = release + "/" + name;
                if (!Exists(path)) continue;
                Require(await Hash(path, 134217728) == expected);
                File.Delete(path);
            }
            await Sync(release);
            File.Move(Intent, archive + "/completed.json");
            await Sync(archive);
            await Sync(Parent);
        }

        private static string Archive(Plan plan) => Parent + "/frp-retained-" + plan.Id.ToString("N");
    }
}
