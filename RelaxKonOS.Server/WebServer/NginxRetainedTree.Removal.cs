using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.WebServer;

// Only the elevated, offline coordinator creates and removes these files.
// Core can read the protected journal, but a restart cannot execute it.
internal sealed partial class NginxRetainedTree
{
    internal const string JournalPrefix = "nginx-removing-";
    private const int JournalLimit = 320 * 1024;
    internal sealed record Intent(Receipt Original, string PlanId, string Owner, string WitnessStamp, string[] Members)
    {
        internal static string Fingerprint(Entry entry) =>
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(entry)));

        internal bool Covers(Snapshot snapshot)
        {
            var allowed = Members.ToHashSet(StringComparer.Ordinal);
            return snapshot.Tree.RootStamp == Original.Tree.RootStamp &&
                allowed.Count == Members.Length && snapshot.Entries.All(e => allowed.Remove(Fingerprint(e)));
        }
    }

    internal sealed record Pending(Intent Intent, string Stamp, string Digest)
    {
        internal string Revision => Convert.ToHexString(SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Stamp + Digest)));
    }

    private string Journal(Guid id) => Path.Combine(parent, JournalPrefix + id.ToString("N") + ".json");

    internal IEnumerable<Guid> Targets()
    {
        RequireProtected(parent, true);
        using var pin = Authorized(parent, true);
        var ids = new HashSet<Guid>();
        foreach (var path in Directory.EnumerateFileSystemEntries(parent))
        {
            var name = Path.GetFileName(path);
            var journal = name.StartsWith(JournalPrefix, StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal);
            var leaf = journal ? name[JournalPrefix.Length..^5] :
                name.StartsWith(Prefix, StringComparison.Ordinal) ? name[Prefix.Length..] : "";
            if (!Guid.TryParseExact(leaf, "N", out var id) || id == Guid.Empty ||
                (journal ? Journal(id) : RetainedPath(id)) != path ||
                (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) !=
                    (journal ? 0 : FileAttributes.Directory))
                throw new InvalidDataException();
            if (ids.Add(id) && ids.Count > 128) throw new InvalidDataException();
        }
        return ids;
    }

    private static bool Present(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
    }

    internal Pending? ReadIntent(Guid id, string owner)
    {
        var path = Journal(id);
        using var pin = Authorized(parent, true);
        RequireProtected(parent, true);
        if (!Present(path)) return null;
        using var opened = Authorized(path, false);
        RequireProtected(path, false);
        RequirePlainStreams(opened.Handle, false);
        var file = ReadPinned(path, JournalLimit);
        var value = JsonSerializer.Deserialize<Intent>(file.Bytes.Span);
        if (opened.Stamp != file.PathStamp || value?.Original?.Id != id ||
            !ValidSummary(value.Original.Tree) || value.Owner != owner || !BrowserApiRoutes.IsRemovalPlanId(value.PlanId) ||
            value.WitnessStamp is not { Length: 64 } || value.Members == null ||
            value.Members.Length != value.Original.Tree.Files + value.Original.Tree.Directories ||
            value.Members.Any(m => m is not { Length: 64 } || !m.All(char.IsAsciiHexDigitUpper)) ||
            !file.Bytes.Span.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(value))) throw new InvalidDataException();
        return new(value, file.PathStamp, Convert.ToHexString(SHA256.HashData(file.Bytes.Span)));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool MoveFileExW(string source, string destination, uint flags);

    private FileSecurity JournalSecurity(string witness, string witnessStamp)
    {
        // The Helper assigned read access to the installed Core SID. Inherit
        // neither the elevated caller's default ACL nor an empty DACL.
        RequireProtected(witness, false);
        if (Identify(witness) != witnessStamp) throw new InvalidDataException();
        var security = new FileInfo(witness).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        security.SetAccessRuleProtection(true, true);
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        return security;
    }

    private Pending Publish(Intent intent, FileSecurity security)
    {
        var document = JsonSerializer.SerializeToUtf8Bytes(intent);
        if (document.Length > JournalLimit) throw new InvalidDataException();
        using var pin = Authorized(parent, true);
        RequireProtected(parent, true);
        var tmp = Path.Combine(parent, ".removing-" + Guid.NewGuid().ToString("N"));
        using (var stream = new FileInfo(tmp).Create(FileMode.CreateNew, FileSystemRights.Write,
                   FileShare.None, 16384, FileOptions.WriteThrough, security))
        {
            stream.Write(document);
            stream.Flush(true);
        }
        const uint WriteThrough = 8;
        if (!MoveFileExW(tmp, Journal(intent.Original.Id), WriteThrough))
            throw new IOException("Nginx removal intent could not be published.");
        var pending = ReadIntent(intent.Original.Id, intent.Owner);
        if (pending == null || pending.Digest != Convert.ToHexString(SHA256.HashData(document)))
            throw new InvalidDataException();
        return pending;
    }

    internal bool CanConfirmRemoval(Guid id) => !Present(RetainedPath(id));

    internal bool Finish(Pending pending)
    {
        var id = pending.Intent.Original.Id;
        if (Present(RetainedPath(id))) return false;
        var current = ReadIntent(id, pending.Intent.Owner);
        return current?.Digest == pending.Digest && current.Stamp == pending.Stamp &&
            UnlinkVerified(Journal(id), pending.Stamp, pending.Digest, JournalLimit) &&
            !Present(Journal(id)) && !Present(RetainedPath(id));
    }

    // Match the reservation in Remove. Opening with DELETE tests sharing, without
    // requesting delete-on-close or marking the file for deletion. The actual
    // removal must still reserve and revalidate all handles after shutdown.
    private static Microsoft.Win32.SafeHandles.SafeFileHandle OpenRemovalCandidate(string path) =>
        CreateFileW(path, 0x80010000, 1, 0, 3, 0x00200000, 0);

    private Snapshot? Remaining(Pending pending, CancellationToken ct)
    {
        var intent = pending.Intent;
        var approved = intent.Original;
        var root = RetainedPath(approved.Id);
        if (!Present(root)) return null;
        RequireProtected(root, true);
        var marker = Path.Combine(root, Witness);
        var hasWitness = Present(marker);
        var result = Capture(root, false, hasWitness, ct, checkRemovalAccess: true);
        if (!intent.Covers(result) ||
            (hasWitness ? ReadReceipt(approved.Id) != approved || Identify(marker) != intent.WitnessStamp :
                result.Entries.Count != 0))
            throw new InvalidDataException();
        return result;
    }

    // Return only an equality result. Never transfer file names, paths, ACLs or contents.
    internal bool Inspect(PersonalNginxInspection inspection, CancellationToken ct)
    {
        if (inspection is not { Owner.Length: 64, Target: { Id: var id, Revision.Length: 64 } target } ||
            id == Guid.Empty || !inspection.Owner.All(char.IsAsciiHexDigitUpper) ||
            !target.Revision.All(char.IsAsciiHexDigitUpper) || !Targets().Contains(id)) return false;
        var pending = ReadIntent(id, inspection.Owner);
        var original = (pending?.Intent.Original ?? ReadReceipt(id)).Tree;
        if (target.Revision != original.Revision || target.Files != original.Files ||
            target.Directories != original.Directories || target.Bytes != original.Bytes) return false;
        if (pending == null)
            return target.Recovery == null && Capture(RetainedPath(id), false, true, ct, checkRemovalAccess: true).Tree == original;
        return target.Recovery is { } recovery && pending.Intent.PlanId == recovery.OriginalPlanId &&
            pending.Revision == recovery.Digest && (Remaining(pending, ct) == null || !recovery.ReceiptCommitted);
    }

    internal bool CanResume(Pending pending, bool completed) =>
        Remaining(pending, default) == null || !completed;

    internal Pending? Remove(Guid id, string revision, string planId, string owner, string? recovery,
        bool completed, Func<bool> current, Action starting, CancellationToken ct)
    {
        var pending = ReadIntent(id, owner);
        if (pending?.Revision != recovery) return null;
        var root = RetainedPath(id);
        var approved = pending?.Intent.Original ?? ReadReceipt(id);
        if (approved.Tree.Revision != revision) return null;
        var snapshot = pending == null ? Capture(root, false, true, ct) : Remaining(pending, ct);
        if (snapshot == null) return current() ? pending : null;
        if (completed || pending == null && snapshot.Tree != approved.Tree) return null;
        RequireProtected(root, true);
        var marker = Path.Combine(root, Witness);
        var witnessStamp = pending?.Intent.WitnessStamp ?? Identify(marker);
        var hasWitness = Present(marker);
        if (!hasWitness && (pending == null || snapshot.Entries.Count > 0)) return null;
        var security = pending == null ? JournalSecurity(marker, witnessStamp) : null;
        var held = new List<Opened>();
        var buffer = new byte[16384];
        try
        {
            void Reserve(Entry item)
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(root, item.Relative);
                RequireProtected(path, item.Digest == null);
                if (item.Digest == null) return;
                var leaf = Authorized(path, false, OpenRemovalCandidate);
                held.Add(leaf);
                RequirePlainStreams(leaf.Handle, false);
                if (leaf.Stamp != item.Stamp || RandomAccess.GetLength(leaf.Handle) != item.Size)
                    throw new IOException("Retained file replaced.");
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long offset = 0;
                while (offset < item.Size)
                {
                    ct.ThrowIfCancellationRequested();
                    var count = RandomAccess.Read(leaf.Handle, buffer, offset);
                    if (count == 0) throw new IOException("Retained file truncated.");
                    hash.AppendData(buffer.AsSpan(0, count));
                    offset += count;
                }
                if (Convert.ToHexString(hash.GetHashAndReset()) != item.Digest)
                    throw new IOException("Retained file changed.");
            }
            foreach (var item in snapshot.Entries) Reserve(item);
            if (hasWitness)
            {
                var document = JsonSerializer.SerializeToUtf8Bytes(approved);
                Reserve(new(Witness, witnessStamp, Convert.ToHexString(SHA256.HashData(document)), document.Length));
            }
            var expected = snapshot.Entries.Select(e => e.Relative).ToHashSet(StringComparer.Ordinal);
            if (hasWitness) expected.Add(Witness);
            foreach (var folder in snapshot.Entries.Where(e => e.Digest == null).Prepend(new("", approved.Tree.RootStamp, null, 0)))
            {
                var path = folder.Relative == "" ? root : Path.Combine(root, folder.Relative);
                using var hold = Authorized(path, true);
                if (hold.Stamp != folder.Stamp) return null;
                RequirePlainStreams(hold.Handle, true);
                foreach (var child in Directory.EnumerateFileSystemEntries(path))
                    if (!expected.Remove(Path.GetRelativePath(root, child))) return null;
            }
            if (expected.Count != 0 || !current()) return null;
            ct.ThrowIfCancellationRequested();
            starting();
            pending ??= Publish(new(approved, planId, owner, witnessStamp, snapshot.Entries.Select(Intent.Fingerprint).ToArray()), security!);
            if (ReadIntent(id, owner)?.Revision != pending.Revision || !current()) return null;
            byte delete = 1;
            // Close each verified business file before unpinning the witness.
            // Unexpected children can only prevent a directory from being removed.
            for (int i = 0; i < snapshot.Tree.Files; i++)
            {
                if (!SetFileInformationByHandle(held[i].Handle, 4, ref delete, 1)) return null;
                held[i].Dispose();
            }
            foreach (var item in snapshot.Entries.Reverse())
                if (item.Digest == null && !RemoveEmptyChild(Path.Combine(root, item.Relative), item.Stamp)) return null;
            if (hasWitness && !SetFileInformationByHandle(held[^1].Handle, 4, ref delete, 1)) return null;
        }
        finally { foreach (var leaf in held) leaf.Dispose(); }
        return RemoveEmptyChild(root, approved.Tree.RootStamp) && !Present(root) ? pending : null;
    }
}
