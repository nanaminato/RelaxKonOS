using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.App.Explorer;

/// <summary>A presentation only: cloud IDs never become local filesystem paths.</summary>
internal sealed record ComputerDriveCard(string Name, string Detail, string Capacity, double? UsedPercent,
    string? Path, Guid? ConnectionId)
{
    public static ComputerDriveCard Local(FileSystemEntryDto entry, Func<string, string> localize, Func<FileSystemEntryDto, string> formatCapacity)
    {
        var known = entry.Size is > 0 && entry.AvailableFreeSpace is >= 0 && entry.AvailableFreeSpace <= entry.Size;
        return new ComputerDriveCard(entry.Name, entry.Path,
            (entry.Size is >= 0 || entry.AvailableFreeSpace is >= 0) ? formatCapacity(entry) : localize("explorer.capacity_unknown"),
            known ? 100d * (entry.Size!.Value - entry.AvailableFreeSpace!.Value) / entry.Size.Value : null,
            entry.Path, null);
    }

    public static ComputerDriveCard Cloud(CloudConnectionDto account, Func<string, string> localize) => new(account.Name,
        $"{account.Protocol} · {account.Id.ToString()[..8]}", localize("explorer.capacity_unknown"), null, null, account.Id);
}
