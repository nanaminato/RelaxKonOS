using System.Security.Cryptography;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Stateless;

internal static class BusinessTransferChecks
{
    internal static byte[] Transfer(string kind, bool send, Guid source, Guid owner, Guid destination, Guid recipient,
        byte[] key, byte[] next, byte[] data, bool refuse = false, string? fingerprint = null)
    {
        string[] args = ["business-transfer", send ? "send" : "receive", kind,
            source.ToString("D"), owner.ToString("D"), destination.ToString("D"), recipient.ToString("D"),
            fingerprint ?? EncryptedBusinessStateVault.KeyFingerprint(next)];
        using var input = new MemoryStream([.. key, .. next, .. data]);
        using var output = new MemoryStream();
        var status = BusinessTransferCommand.Transform(args, input, output);
        TestAssert.True(refuse ? status != 0 && output.Length == 0 : status == 0 && output.Length > 0,
            $"Transfer {kind} {args[1]} returned {status}, refuse={refuse}.");
        return output.ToArray();
    }

    internal static void Run()
    {
        var source = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var destination = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        var a = RandomNumberGenerator.GetBytes(32);
        var b = RandomNumberGenerator.GetBytes(32);
        var transit = RandomNumberGenerator.GetBytes(32);
        const string domain = BrowserStateBoundary.BookmarkDomain;
        BrowserExportBundle content = new([new("Private title", "https://transfer.example/bookmark")]);
        byte[] Native(BrowserExportBundle payload, long watermark = 0, string kind = domain) =>
            EncryptedBusinessStateVault.Encode(EncryptedBusinessStateVault.Export(
                kind, source.ToString("D"), owner, watermark, a, payload));
        byte[] Send(byte[] bytes, bool refuse = true) =>
            Transfer("bookmarks", true, source, owner, destination, recipient, a, transit, bytes, refuse);
        var backup = Native(content);
        var sent = Send(backup, false);
        var final = Transfer("bookmarks", false, source, owner, destination, recipient, transit, b, sent);
        foreach (var bytes in new[] { sent, final })
            TestAssert.True(bytes.AsSpan().IndexOf("Private title"u8) < 0 && bytes.AsSpan().IndexOf("transfer.example"u8) < 0,
                "Cleartext in transferred file.");
        StateRestoreResult<BrowserExportBundle> Open(byte[] bytes, Guid host, Guid user, byte[] key) =>
            EncryptedBusinessStateVault.Restore<BrowserExportBundle>(
                EncryptedBusinessStateVault.Decode(bytes), domain, host.ToString("D"), user, 0, key);
        TestAssert.True(Open(final, destination, recipient, b).Value?.Bookmarks.Single() == content.Bookmarks.Single() &&
            Open(sent, destination, recipient, transit).Outcome == StateRestoreOutcome.ScopeMismatch &&
            Open(final, destination, recipient, transit).Outcome == StateRestoreOutcome.KeyUnavailable &&
            Open(final, source, owner, a).Outcome == StateRestoreOutcome.ScopeMismatch &&
            Open(backup, destination, recipient, a).Outcome == StateRestoreOutcome.ScopeMismatch,
            "Native restore accepted an unrelated scope or failed to read a transferred bookmark.");

        foreach (var changed in new[] { (owner, recipient, source, Guid.NewGuid()), (owner, recipient, Guid.NewGuid(), destination),
            (owner, Guid.NewGuid(), source, destination), (Guid.NewGuid(), recipient, source, destination) })
            Transfer("bookmarks", false, changed.Item3, changed.Item1, changed.Item4, changed.Item2, transit, b, sent, true);
        Transfer("bookmarks", true, source, owner, source, recipient, a, transit, backup, true);
        Transfer("bookmarks", true, source, owner, destination, recipient, a, a, backup, true);
        Transfer("bookmarks", true, source, owner, destination, recipient, a, new byte[32], backup, true);
        Transfer("bookmarks", true, source, owner, destination, recipient, a, transit, backup, true,
            EncryptedBusinessStateVault.KeyFingerprint(b));
        Transfer("bookmarks", false, source, owner, destination, recipient, a, b, sent, true);
        Transfer("subscription", false, source, owner, destination, recipient, transit, b, sent, true);
        Transfer("guardian", true, source, owner, destination, recipient, a, transit, backup, true);
        Send(Native(content, watermark: 1));
        Send(Native(content, kind: "guardian.definition"));
        Send(Native(new([new("secret", "https://secret@example.test/")])));
        Send(Native(new([content.Bookmarks[0], content.Bookmarks[0]])));
        Send(new byte[BrowserBackup.MaximumBytes + 1]);
        Send([]);
        Send(backup[..^1]);
        var damaged = EncryptedBusinessStateVault.Decode(sent);
        damaged.Tag[0] ^= 1;
        Transfer("bookmarks", false, source, owner, destination, recipient, transit, b,
            EncryptedBusinessStateVault.Encode(damaged), true);
        Console.WriteLine("PASS cross-host bookmarks, sender and recipient binding, key checks, limits and tamper refusal.");
    }
}
