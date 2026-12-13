using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Tailscale;
using System.Text.Json;

internal static class ReadOnlyControlGateChecks
{
    public static void Run()
    {
        var root = Directory.CreateTempSubdirectory("rk-read-gate-");
        try
        {
            var control = Path.Combine(root.FullName, "control");
            var path = Path.Combine(control, "native.lock");
            var record = Path.Combine(control, "pending.json");
            IEnumerable<string> Files() => Directory.Exists(control)
                ? Directory.EnumerateFiles(control, "*.json") : [];
            ReadOnlyControlGate Open() => new(path, Files, _ => { }, 16);

            using (var empty = Open())
            {
                empty.Verify();
                if (Directory.Exists(control)) throw new Exception("Observation created a control root.");
                Directory.CreateDirectory(control);
                File.WriteAllText(path, "");
                Reject(empty.Verify);
            }

            File.WriteAllText(record, "before");
            using (var stable = Open())
            {
                stable.Verify();
                Reject(() => File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());
                File.WriteAllText(record, "change");
                Reject(stable.Verify);
            }
            using (var changing = Open())
            {
                File.WriteAllText(Path.Combine(control, "other.json"), "new");
                Reject(changing.Verify);
            }
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Reject(() => Open().Dispose());
            File.Delete(path);
            Reject(() => Open().Dispose());
            if (File.Exists(path) || File.ReadAllText(record) != "change")
                throw new Exception("Read repaired or discarded evidence.");

            var state = new ComponentState(ComponentIds.Tailscale, "host", 1, RuntimeOwnership.External,
                ComponentSourceMode.NativeInstaller, new("windows", "x64", null, null, RuntimeInstallMode.NativeInstaller, "scm"),
                null, false);
            var id = Guid.NewGuid();
            var snapshot = new TailscaleInstallerSnapshot(new(state, [], [], id, id), id);
            var json = JsonSerializer.SerializeToElement(snapshot);
            if (json.TryGetProperty("View", out _) || json.Deserialize<TailscaleInstallerSnapshot>() is not { } decoded
                || decoded.Facts.State != state || decoded.VerifiedOperationId != id || decoded.Facts.PendingOperationId != id)
                throw new Exception("Helper facts lost their original receipt.");
            Console.WriteLine("Read-only control root, exclusion, evidence and installer contract checks passed.");
        }
        finally { root.Delete(true); }
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (IOException) { return; }
        throw new Exception("Conflicting control evidence was accepted.");
    }
}
