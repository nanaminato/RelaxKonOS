using RelaxKonOS.Protocol.Settings;

namespace RelaxKonOS.Settings.Contracts;

public interface IWorkspaceEnvironmentEditorSession
{
    bool IsWindows { get; }
    event EventHandler? ConnectionChanged;
    IWorkspaceEnvironmentEditorConnection CaptureConnection();
}

public interface IWorkspaceEnvironmentEditorConnection
{
    bool IsCurrent { get; }
    Task<WorkspaceEnvironmentSnapshot> ReadAsync(CancellationToken cancellationToken);
    Task<WorkspaceEnvironmentSnapshot> SaveAsync(WorkspaceEnvironmentUpdate update, CancellationToken cancellationToken);
}

public sealed class WorkspaceEnvironmentWriteRejectedException(bool isConflict) : Exception
{
    public bool IsConflict { get; } = isConflict;
}
