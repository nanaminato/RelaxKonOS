using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;
using System.Text.Json.Nodes;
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
            var snapshot = new TailscaleInstallerSnapshot(new(state,
                [new(ComponentSourceMode.NativeInstaller, "windows", true, null, "msi")], [], id, null), id);
            CheckSnapshot(snapshot);
            CheckSnapshot(snapshot with
            {
                Facts = snapshot.Facts with { State = state with { Ownership = RuntimeOwnership.Managed, ActiveVersion = "1.2.3" } },
                InstalledRelease = new("1.2.3", "win-x64", "https://example.invalid/test.msi", "test.msi", "msi", new string('a', 64))
            });
            CheckSnapshot(snapshot with { Facts = snapshot.Facts with
            {
                State = state with { RecoveryRequired = true }, PendingOperationId = Guid.NewGuid()
            } });
            CheckSnapshot(new(snapshot.Facts with { CommittedOperationId = null }));
            Console.WriteLine("Read-only control root, exclusion, evidence and installer contract checks passed.");
        }
        finally { root.Delete(true); }
    }

    private static void CheckSnapshot(TailscaleInstallerSnapshot snapshot)
    {
        var frame = PrivilegedOperationFrame.Completed(new PrivilegedOperationResult(true, TailscaleInstallerSnapshot: snapshot));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(frame);
        var received = JsonSerializer.Deserialize<PrivilegedOperationFrame>(bytes);
        if (received?.IsValid() != true) throw new Exception("Invalid Helper result frame.");
        var decoded = received.Result?.TailscaleInstallerSnapshot;
        if (decoded is null || decoded.Facts.State != snapshot.Facts.State || decoded.VerifiedOperationId != snapshot.VerifiedOperationId
            || decoded.Facts.PendingOperationId != snapshot.Facts.PendingOperationId
            || decoded.Facts.CommittedOperationId != snapshot.Facts.CommittedOperationId
            || decoded.InstalledRelease != snapshot.InstalledRelease)
            throw new Exception("Helper facts lost their original receipt.");

        void Invalid(string name, Action<JsonObject> edit)
        {
            var body = JsonNode.Parse(bytes)!;
            edit(body["Result"]!["tailscaleInstallerSnapshot"]!.AsObject());
            try { body.Deserialize<PrivilegedOperationFrame>(); }
            catch (JsonException) { return; }
            throw new Exception($"Accepted invalid installer snapshot: {name}");
        }
        Invalid("legacy view", s => { s.Remove("Facts"); s["View"] = new JsonObject(); });
        Invalid("mixed view", s => s["View"] = new JsonObject());
        Invalid("null facts", s => s["Facts"] = null);
        Invalid("authorization", s => s["Facts"]!["Actions"] = new JsonArray());
        Invalid("summary", s => s["Facts"]!["Observation"] = new JsonObject());
        Invalid("component", s => s["Facts"]!["State"]!["ComponentId"] = "git");
        Invalid("target", s => s["Facts"]!["State"]!["Target"]!["Os"] = "linux");
        Invalid("modes", s => s["Facts"]!["Modes"] = new JsonArray());
        Invalid("recovery", s => s["Facts"]!["State"]!["RecoveryRequired"] = !snapshot.Facts.State.RecoveryRequired);
        Invalid("receipt", s => s["VerifiedOperationId"] = Guid.NewGuid());
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (IOException) { return; }
        throw new Exception("Conflicting control evidence was accepted.");
    }
}
