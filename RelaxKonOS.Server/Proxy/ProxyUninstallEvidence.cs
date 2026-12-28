using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Proxy;

// Captured under the online publication gate. Never load protection keys,
// provision a proxy host or use an ambient path from the offline coordinator.
internal sealed record ProxyUninstallEvidence(string State, string Audit, string? Operations, string? Publication)
{
    internal static string StateDirectory(string directory) =>
        Path.Combine(Path.GetDirectoryName(directory)!, OperatingSystem.IsWindows() ? "Proxy" : "proxy", "state");

    internal static ProxyUninstallEvidence Capture(string directory)
    {
        var root = Path.GetDirectoryName(directory)!;
        var reader = new PinnedDirectoryReader([root]);
        var state = StateDirectory(directory);
        var stamp = reader.IdentifyDirectory(state);
        var evidence = ProxyPurgeEvidence.Inspect(reader, root);
        if (evidence.Pending) throw new InvalidDataException("Pending proxy operation.");
        string? FileRevision(string name)
        {
            var path = Path.Combine(state, name);
            try { File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            var pinned = reader.ReadPinned(path, ProxyOperationStore.MaximumLedgerBytes);
            return pinned.PathStamp + ":" + Convert.ToHexString(SHA256.HashData(pinned.Bytes.Span));
        }

        var audit = reader.IdentifySharedFile(Path.Combine(state, "proxy-audit.jsonl"));
        var operations = FileRevision(ProxyOperationStore.LedgerFileName);
        var publication = FileRevision("mihomo-publication.protected");
        if (reader.IdentifyDirectory(state) != stamp) throw new IOException();
        return new(stamp, audit, operations, publication);
    }

    // Only append to the same physical audit file opened by the live host.
    internal void Record(string directory, Guid actor, ProxyRemovalSelection selection, string result)
    {
        var reader = new PinnedDirectoryReader([Path.GetDirectoryName(directory)!]);
        var state = StateDirectory(directory);
        var path = Path.Combine(state, "proxy-audit.jsonl");
        if (reader.IdentifyDirectory(state) != State || reader.IdentifySharedFile(path) != Audit)
            throw new IOException("Proxy audit identity changed.");
        using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
        reader.VerifySharedFile(path, file.SafeFileHandle, Audit);
        var entry = new
        {
            actor = actor.ToString("D"),
            action = selection.DataId == RecordRemovalDriver.Profile.Target ? "profile.remove" : "subscription.remove",
            result, problemCode = result == "failed" ? "uninstall.record_conflict" : null,
            occurredAt = DateTimeOffset.UtcNow, planId = selection.PlanId
        };
        file.Seek(0, SeekOrigin.End);
        file.Write(JsonSerializer.SerializeToUtf8Bytes(entry));
        file.WriteByte(10);
        file.Flush(true);
        reader.VerifySharedFile(path, file.SafeFileHandle, Audit);
    }
}
