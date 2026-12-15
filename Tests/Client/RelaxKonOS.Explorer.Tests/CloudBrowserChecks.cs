using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.App.Explorer;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Files;

/// <summary>
/// The provider vocabulary sits in the shared models, so it is stated here without loading the
/// view. The workspace's own layout is checked by the desktop layout suite, which references the
/// client assembly and can open the real view.
/// </summary>
internal static class CloudBrowserChecks
{
    public static void Run(Action<bool, string> check)
    {
        check(CloudProtocolText.FormIndex("baidu-netdisk") == 2
              && CloudProtocolText.FormIndex("s3") == 1
              && CloudProtocolText.FormIndex("webdav") == 0
              && CloudProtocolText.FormIndex("minio") == 0,
            "Cloud providers map to their own form and an unknown one keeps the generic endpoint form");
        check(CloudProtocolText.UsesAuthorization("baidu-netdisk")
              && !CloudProtocolText.UsesAuthorization("s3")
              && !CloudProtocolText.UsesAuthorization("webdav"),
            "Only OAuth providers ask for authorization instead of stored credentials");
        check(CloudProtocolText.Name("baidu-netdisk").Length > 0
              && CloudProtocolText.Name("baidu-netdisk") != "baidu-netdisk"
              && CloudProtocolText.Name("minio") == "minio",
            "A known cloud provider is named in the current language and an unknown one keeps its identifier");

        var folder = new CloudEntryRow(new("ref-1", "Photos", true, 4096, null), key => LocalizedText.Get(key), FileTransferMetrics.FormatBytes);
        var file = new CloudEntryRow(new("ref-2", "report.pdf", false, 3 * 1024 * 1024,
            new DateTimeOffset(2026, 11, 12, 10, 30, 0, TimeSpan.Zero)), key => LocalizedText.Get(key), FileTransferMetrics.FormatBytes);
        var unknownSize = new CloudEntryRow(new("ref-3", "blob", false, null, null), key => LocalizedText.Get(key), FileTransferMetrics.FormatBytes);
        check(folder.SizeText.Length == 0 && folder.EntryType == FileSystemEntryType.Directory,
            "A cloud folder states no size");
        check(file.SizeText == "3 MB" && file.EntryType == FileSystemEntryType.File
              && file.ModifiedText.StartsWith("2026/11/12", StringComparison.Ordinal),
            "A cloud object formats its size and modification time");
        check(unknownSize.SizeText.Length == 0 && unknownSize.ModifiedText.Length == 0,
            "An object that reports neither size nor time prints neither");

        var account = new CloudAccountRow(new(Guid.NewGuid(), "Personal", "baidu-netdisk", true), CloudProtocolText.Name, key => LocalizedText.Get(key));
        var readonlyAccount = new CloudAccountRow(new(Guid.NewGuid(), "Archive", "s3", false), CloudProtocolText.Name, key => LocalizedText.Get(key));
        check(account.CanWrite && account.AccessText != readonlyAccount.AccessText,
            "An account row states the provider and the write access it was granted");
        check(account.KindText == CloudProtocolText.Name("baidu-netdisk"),
            "The account rail and the connection form name a provider the same way");

        var now = DateTimeOffset.UtcNow;
        var cache = new CloudDirectoryCache(() => now);
        var page = new CloudDirectoryDto([file.Entry], "next-page");
        cache.Put(account.Id, null, page);
        cache.Put(account.Id, folder.Reference, page);
        cache.Put(readonlyAccount.Id, null, new([], null));
        check(cache.TryGet(account.Id, null, out var root) && root == page
            && cache.TryGet(readonlyAccount.Id, null, out var archive) && archive.Entries.Count == 0,
            "Cloud directory cache isolates account roots and retains pagination");
        cache.Remove(account.Id, null);
        check(!cache.TryGet(account.Id, null, out _) && cache.TryGet(account.Id, folder.Reference, out _),
            "Invalidating a cloud directory preserves other directories");
        cache.RemoveConnection(account.Id);
        check(!cache.TryGet(account.Id, folder.Reference, out _) && cache.TryGet(readonlyAccount.Id, null, out _),
            "Credential changes invalidate only the affected cloud connection");
        cache.Put(account.Id, null, page);
        cache.RetainConnections([account.Id]);
        check(!cache.TryGet(readonlyAccount.Id, null, out _), "Removed accounts leave no cached directory listings");
        now += TimeSpan.FromMinutes(4);
        cache.Append(account.Id, null, "other", new([folder.Entry], null));
        check(cache.TryGet(account.Id, null, out var unchanged) && unchanged == page,
            "A mismatched cursor cannot append to a cached cloud listing");
        cache.Append(account.Id, null, "next-page", new([folder.Entry], "third"));
        check(cache.TryGet(account.Id, null, out var expanded) && expanded.NextCursor == "third" &&
            expanded.Entries.SequenceEqual([file.Entry, folder.Entry]), "Returning to a cloud directory retains loaded pages in order");
        now += TimeSpan.FromMinutes(1);
        cache.Append(account.Id, null, "third", new([], null));
        check(!cache.TryGet(account.Id, null, out _), "Cloud listings expire after five minutes");

        var crumbs = CloudBreadcrumb.Build("Personal", [
            new("id-a", "Photos", true, null, null), new("id-b", "Photos", true, null, null)
        ]);
        check(crumbs[0].DisplayPath == "Personal" && crumbs[1].DisplayPath == "Personal › Photos" &&
            crumbs[2].DisplayPath == "Personal › Photos › Photos" && !crumbs[1].IsLast && crumbs[2].IsLast,
            "Cloud paths distinguish repeated names without exposing provider references");
        check(crumbs[0].Depth == 0 && crumbs[^1].Depth == 2,
            "A crumb counts the folders below the connection root so the first crumb returns to it");
    }
}
