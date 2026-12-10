using RelaxKonOS.Core.VirtualSystemDrive;

namespace RelaxKonOS.Client.Services.VirtualSystemDrive;

/// <summary>Owns VSD desktop link persistence; a corrupt link is isolated from its neighbours.</summary>
public sealed class ShortcutStore
{
    private readonly VirtualSystemDrive _drive;

    public ShortcutStore(VirtualSystemDrive drive) => _drive = drive;

    public async Task<IReadOnlyList<RelaxKonOsShortcut>> ListAsync(CancellationToken cancellationToken = default)
    {
        var links = new List<RelaxKonOsShortcut>();
        string[] files;
        try
        {
            _drive.EnsureCreated();
            var desktop = _drive.ResolveRootChild($"Users/{_drive.LocalProfileId}/Desktop");
            files = Directory.EnumerateFiles(desktop, "*.relaxkonos-link.json", SearchOption.TopDirectoryOnly).ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or VirtualSystemDriveException)
        {
            // Shortcut links are local decoration; an unreadable VSD must not take the desktop down.
            return links;
        }
        foreach (var file in files)
        {
            try
            {
                var shortcut = await _drive.ReadJsonAsync<RelaxKonOsShortcut>(file, cancellationToken);
                if (RelaxKonOsShortcutValidator.Validate(shortcut).IsValid)
                    links.Add(shortcut);
            }
            catch (VirtualSystemDriveException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return links.OrderBy(link => link.DisplayName, StringComparer.Ordinal).ToArray();
    }

    public async Task<RelaxKonOsShortcut> CreateAsync(RelaxKonOsShortcut shortcut, CancellationToken cancellationToken = default)
    {
        if (!RelaxKonOsShortcutValidator.Validate(shortcut).IsValid)
            throw new VirtualSystemDriveException(VirtualSystemDriveProblemCode.ShortcutInvalid);
        var normalized = shortcut with { Id = shortcut.Id.ToLowerInvariant() };
        await _drive.WriteJsonAtomicallyAsync(PathFor(normalized.Id), normalized, cancellationToken);
        return normalized;
    }

    public Task RenameAsync(string id, string displayName, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(id, out _) || string.IsNullOrWhiteSpace(displayName))
            throw new VirtualSystemDriveException(VirtualSystemDriveProblemCode.ShortcutInvalid);
        return RenameCoreAsync(id, displayName.Trim(), cancellationToken);
    }

    public bool Delete(string id)
    {
        if (!Guid.TryParse(id, out _)) return false;
        var path = PathFor(id);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    private async Task RenameCoreAsync(string id, string displayName, CancellationToken cancellationToken)
    {
        var path = PathFor(id);
        var existing = await _drive.ReadJsonAsync<RelaxKonOsShortcut>(path, cancellationToken);
        await CreateAsync(existing with { DisplayName = displayName }, cancellationToken);
    }

    private string PathFor(string id)
    {
        if (!Guid.TryParse(id, out _)) throw new VirtualSystemDriveException(VirtualSystemDriveProblemCode.ShortcutInvalid);
        return _drive.ResolveRootChild($"Users/{_drive.LocalProfileId}/Desktop/{id.ToLowerInvariant()}.relaxkonos-link.json");
    }
}
