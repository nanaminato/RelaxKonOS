using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.WorkspaceSettings;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Settings;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings;

public sealed class WorkspaceEnvironmentEditorSession : IWorkspaceEnvironmentEditorSession, IDisposable
{
    private readonly IWorkspaceEnvironmentClient _client;
    private readonly IAuthSession _session;

    public WorkspaceEnvironmentEditorSession(IWorkspaceEnvironmentClient client, IAuthSession session)
    {
        _client = client;
        _session = session;
        session.StateChanged += OnStateChanged;
    }

    public bool IsWindows => _session.CurrentServer?.Platform == HostPlatformKind.Windows;
    public event EventHandler? ConnectionChanged;
    public IWorkspaceEnvironmentEditorConnection CaptureConnection() => new Connection(_client, _client.CaptureConnection());

    private void OnStateChanged(object? sender, AuthSessionStateChangedEventArgs args) =>
        ConnectionChanged?.Invoke(this, EventArgs.Empty);

    public void Dispose() => _session.StateChanged -= OnStateChanged;

    private sealed class Connection(IWorkspaceEnvironmentClient client, WorkspaceEnvironmentConnection connection)
        : IWorkspaceEnvironmentEditorConnection
    {
        public bool IsCurrent => client.IsCurrent(connection);

        public Task<WorkspaceEnvironmentSnapshot> ReadAsync(CancellationToken cancellationToken) =>
            client.ReadAsync(connection, cancellationToken);

        public async Task<WorkspaceEnvironmentSnapshot> SaveAsync(WorkspaceEnvironmentUpdate update, CancellationToken cancellationToken)
        {
            try
            {
                return await client.SaveAsync(connection, update, cancellationToken);
            }
            catch (RelaxKonOsAuthException error) when (error.Status is >= 400 and < 500)
            {
                throw new WorkspaceEnvironmentWriteRejectedException(error.Status == 409);
            }
        }
    }
}
