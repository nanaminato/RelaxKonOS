using HostSettingsConnection = RelaxKonOS.AppSDK.HostSettingsConnection;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.HostSettings;
using RelaxKonOS.Protocol.Settings;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Client.Services.WorkspaceSettings;

public sealed record WorkspaceEnvironmentConnection(HostSettingsConnection Login, Guid WorkspaceId)
{
    internal SessionDto? LoginInstance { get; init; }
}

public interface IWorkspaceEnvironmentClient
{
    WorkspaceEnvironmentConnection CaptureConnection();
    bool IsCurrent(WorkspaceEnvironmentConnection connection);
    Task<WorkspaceEnvironmentSnapshot> ReadAsync(WorkspaceEnvironmentConnection connection, CancellationToken ct = default);
    Task<WorkspaceEnvironmentSnapshot> SaveAsync(WorkspaceEnvironmentConnection connection, WorkspaceEnvironmentUpdate update, CancellationToken ct = default);
}

/// <summary>Connection-bound writes with no authentication replay or redirects.</summary>
public sealed class WorkspaceEnvironmentClient(HttpClient http, IAuthSession session)
    : HostSettingsService(http, session), IWorkspaceEnvironmentClient
{
    public new WorkspaceEnvironmentConnection CaptureConnection() => new(base.CaptureConnection(),
        Session.CurrentWorkspace?.Id ?? throw new InvalidOperationException("settings.workspace_not_found"))
        { LoginInstance = Session.CurrentSession };
    public bool IsCurrent(WorkspaceEnvironmentConnection connection) => base.IsCurrent(connection.Login)
        && ReferenceEquals(Session.CurrentSession, connection.LoginInstance)
        && Session.CurrentWorkspace?.Id == connection.WorkspaceId;
    public Task<WorkspaceEnvironmentSnapshot> ReadAsync(WorkspaceEnvironmentConnection connection, CancellationToken ct = default)
        => SendWorkspaceAsync(connection, HttpMethod.Get, null, ct);
    public Task<WorkspaceEnvironmentSnapshot> SaveAsync(WorkspaceEnvironmentConnection connection, WorkspaceEnvironmentUpdate update, CancellationToken ct = default)
        => SendWorkspaceAsync(connection, HttpMethod.Put, update, ct);
    private async Task<WorkspaceEnvironmentSnapshot> SendWorkspaceAsync(WorkspaceEnvironmentConnection connection,
        HttpMethod method, WorkspaceEnvironmentUpdate? update, CancellationToken ct)
    {
        Check(connection);
        var result = await SendAsync<WorkspaceEnvironmentSnapshot>(connection.Login, method,
            WorkspaceApiRoutes.Environment.Replace("{id}", connection.WorkspaceId.ToString("D")), update, ct, () => IsCurrent(connection));
        Check(connection);
        if (result.WorkspaceId != connection.WorkspaceId) throw new InvalidOperationException("settings.connection_changed");
        var windows = Session.CurrentServer?.Platform == RelaxKonOS.Protocol.Common.HostPlatformKind.Windows;
        if (!TryRevision(result.Revision, out var revision) || !Enum.IsDefined(result.PathMode)
            || result.Variables is null || result.Variables.Any(v => v is null || v.Source != SettingsScope.Workspace || v.Masked || v.RawValue is null)
            || result.Variables.Count > 0 && EnvironmentValidation.Validate(new EnvironmentChangeSet(result.Variables
                .Select(v => new EnvironmentMutation(v.Name, EnvironmentMutationKind.Set, v.RawValue, v.ValueKind)).ToArray(), true),
                windows) is not null)
            throw new InvalidDataException("settings.environment.invalid_snapshot");
        if (update is not null)
        {
            var values = result.Variables.ToDictionary(v => v.Name, windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            if (!TryRevision(update.ExpectedRevision, out var expected) || revision - expected != 1
                || result.PathMode != update.PathMode || update.Change.Changes.Any(change =>
                    change.Operation == EnvironmentMutationKind.Delete ? values.ContainsKey(change.Name)
                    : !values.TryGetValue(change.Name, out var value) || value.RawValue != change.Value || value.ValueKind != change.ValueKind))
                throw new InvalidDataException("settings.operation_mismatch");
        }
        Check(connection);
        return result;
    }
    private static bool TryRevision(string text, out long revision) =>
        long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out revision)
        && text == revision.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private void Check(WorkspaceEnvironmentConnection connection)
    {
        if (!IsCurrent(connection)) throw new InvalidOperationException("settings.connection_changed");
    }
}
