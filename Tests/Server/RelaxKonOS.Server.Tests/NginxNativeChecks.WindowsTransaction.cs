using System.Runtime.Versioning;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    [SupportedOSPlatform("windows")]
    private static async Task WindowsTransactionAsync(NginxDirectorySource source, NginxRecoveryImage saved,
        NginxDocumentPatch patch)
    {
        var original = saved.Original;
        var path = saved.Path;
        var candidate = patch.Candidate;
        Task<SiteExchange> Apply() => source.ExchangeWindowsAsync(saved, original, candidate, false, default);
        TestAssert.Assert(await source.ExchangeWindowsAsync(saved, original, "unreviewed"u8.ToArray(), false, default)
            == SiteExchange.Conflict, "Only the exact reviewed bytes may be written.");
        using (var other = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            TestAssert.Assert(await Apply() == SiteExchange.Conflict, "An open writer must block replacement.");
        var attributes = File.GetAttributes(path);
        try
        {
            File.SetAttributes(path, attributes ^ FileAttributes.Hidden);
            TestAssert.Assert(await Apply() == SiteExchange.Conflict, "Attribute drift must block replacement.");
        }
        finally { File.SetAttributes(path, attributes); }
        File.Move(path, path + ".original");
        try
        {
            File.Copy(path + ".original", path);
            TestAssert.Assert(await Apply() == SiteExchange.Conflict
                && (await File.ReadAllBytesAsync(path)).AsSpan().SequenceEqual(original.Bytes),
                "Byte-identical replacements cannot inherit authorization.");
        }
        finally { File.Move(path + ".original", path, true); }

        var entry = saved.Graph.Entry;
        var originalEntry = await File.ReadAllBytesAsync(entry);
        await File.AppendAllTextAsync(entry, " # changed include parent");
        TestAssert.Assert(await Apply() == SiteExchange.Conflict, "Scope includes the parent entry.");
        await File.WriteAllBytesAsync(entry, originalEntry);
        var added = Path.Combine(Path.GetDirectoryName(path)!, "added.conf");
        await File.WriteAllTextAsync(added, "server { listen 9143; }");
        TestAssert.Assert(await Apply() == SiteExchange.Conflict, "Glob membership drift must block commit.");
        File.Delete(added);
        var wrong = saved with { Graph = saved.Graph with { CandidateRevision = new string('0', 64) } };
        TestAssert.Assert(await source.ExchangeWindowsAsync(wrong, original, candidate, false, default)
            == SiteExchange.Conflict && (await File.ReadAllBytesAsync(path)).AsSpan().SequenceEqual(original.Bytes),
            "Staged bytes must roll back when the candidate graph does not match review.");

        TestAssert.Assert(await Apply() == SiteExchange.Applied, "Transactional write must commit.");
        var written = await source.CaptureAsync(path, default);
        TestAssert.Assert(written.Identity == original.Identity && written.Security == original.Security
            && written.Bytes.AsSpan().SequenceEqual(candidate.Span), "Commit must preserve identity and security.");
        Task<SiteExchange> Restore() => source.ExchangeWindowsAsync(saved, written, original.Bytes, true, default);
        await File.WriteAllTextAsync(added, "# unrelated");
        TestAssert.Assert(await Restore() == SiteExchange.Conflict
            && (await File.ReadAllBytesAsync(path)).AsSpan().SequenceEqual(candidate.Span),
            "A changed graph blocks compensation even if the target still matches.");
        File.Delete(added);
        await File.AppendAllTextAsync(path, " # external");
        TestAssert.Assert(await Restore() == SiteExchange.Conflict && (await File.ReadAllTextAsync(path)).EndsWith(" # external"),
            "Compensation must leave a later external edit intact.");
        await File.WriteAllBytesAsync(path, written.Bytes);
        TestAssert.Assert(await Restore() == SiteExchange.Applied
            && (await File.ReadAllBytesAsync(path)).AsSpan().SequenceEqual(original.Bytes), "Exact rollback failed.");
    }
}
