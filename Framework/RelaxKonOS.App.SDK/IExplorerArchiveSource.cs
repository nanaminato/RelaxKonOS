using Avalonia.Controls;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.AppSDK;

/// <summary>Read-only access to the archive selected in the desktop file browser.</summary>
public interface IExplorerArchiveSource
{
    Task<IReadOnlyList<ArchiveEntryDto>> ListAsync(CancellationToken cancellationToken);
    Task<byte[]> ReadEntryAsync(string member, CancellationToken cancellationToken);
}

public interface IExplorerArchiveView : IDisposable
{
    Control Content { get; }
    Task LoadAsync();
}
