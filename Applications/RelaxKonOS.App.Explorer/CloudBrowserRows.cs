using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.App.Explorer;

/// <summary>A cloud connection as the account rail reads it: provider, name and write access.</summary>
public sealed class CloudAccountRow(CloudConnectionDto connection, Func<string?, string> providerName, Func<string, string> label)
{
    public CloudConnectionDto Connection { get; } = connection;
    public Guid Id => Connection.Id;
    public string Name => Connection.Name;
    public string Protocol => Connection.Protocol;
    public string KindText => providerName(Connection.Protocol);
    public string AccessText => label(Connection.CanWrite
        ? "explorer.cloud.access_readwrite" : "explorer.cloud.access_readonly");
    public bool CanWrite => Connection.CanWrite;
    public override string ToString() => Name;
}

/// <summary>
/// One directory entry in a cloud listing. Sizes and timestamps are formatted here because the
/// providers report what they can: a folder has no size and an object store may omit the time.
/// </summary>
public sealed class CloudEntryRow(CloudEntryDto entry, Func<string, string> label, Func<double, string> formatBytes)
{
    public CloudEntryDto Entry { get; } = entry;
    public string Reference => Entry.Reference;
    public string Name => Entry.Name;
    public bool IsDirectory => Entry.IsDirectory;
    public FileSystemEntryType EntryType =>
        Entry.IsDirectory ? FileSystemEntryType.Directory : FileSystemEntryType.File;
    public string SizeText => Entry.IsDirectory || Entry.Size is not > 0
        ? string.Empty : formatBytes(Entry.Size.Value);
    public string Summary => string.Join(" · ", new[] { KindText, SizeText, ModifiedText }.Where(value => value.Length > 0));
    public string ModifiedText => Entry.ModifiedAt is { } modified
        ? modified.ToLocalTime().ToString("yyyy/MM/dd HH:mm") : string.Empty;
    public string KindText => label(Entry.IsDirectory
        ? "explorer.entry_type.directory" : "explorer.entry_type.file");
    public override string ToString() => Name;
}

/// <summary>
/// A crumb in the cloud path bar; the depth counts folders below the connection root, so the
/// last crumb is the folder currently open and is the one without a separator after it.
/// </summary>
public sealed record CloudBreadcrumb(string Label, string DisplayPath, int Depth, bool IsLast)
{
    public static IReadOnlyList<CloudBreadcrumb> Build(string account, IReadOnlyList<CloudEntryDto> folders)
    {
        var result = new List<CloudBreadcrumb>(folders.Count + 1) { new(account, account, 0, folders.Count == 0) };
        var path = account;
        for (var index = 0; index < folders.Count; index++)
        {
            var label = folders[index].Name;
            path += " › " + label;
            result.Add(new(label, path, index + 1, index + 1 == folders.Count));
        }
        return result;
    }

    public override string ToString() => Label;
}
