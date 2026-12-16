using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Terminal;
using RelaxKonOS.Protocol.Registry;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ExternalTerminalWorkspacePreferences(ExternalServerConnection connection,
    ClientPresentationPreferences preferences, ITerminalSettingsClient client) : ITerminalWorkspacePreferences
{
    public TerminalSettingsDto Appearance => connection.IsCurrent ? preferences.Terminal : TerminalSettingsDto.Default;
    public TerminalPaddingSettings Padding => connection.IsCurrent ? preferences.TerminalPadding : TerminalPaddingSettings.Default;

    public IDisposable Observe(Action changed) => new Observer(preferences, () =>
    {
        if (connection.IsCurrent) changed();
    });

    public Task LoadAsync() => connection.IsCurrent ? preferences.EnsureLoadedAsync() : Task.CompletedTask;

    public long? AppearanceRevision => connection.IsCurrent ? preferences.TerminalRevision : null;

    public async Task<WorkspaceSettingsSnapshot<TerminalSettingsDto>> SaveAsync(WorkspaceSettingsUpdate<TerminalSettingsDto> update)
    {
        if (!connection.IsCurrent || connection.Session is not
            { EffectiveBaseUrl: { } url, Tokens: { } tokens, CurrentWorkspace.Id: var workspace })
            throw new OperationCanceledException();
        using var lifetime = new CancellationTokenSource();
        using var invalidation = connection.ObserveInvalidation(lifetime.Cancel);
        lifetime.Token.ThrowIfCancellationRequested();
        if (update.ExpectedRevision is null or < 0) throw new InvalidOperationException("settings.revision_required");
        var saved = await client.SaveAsync(url, tokens.AccessToken, workspace, update, lifetime.Token);
        if (!connection.IsCurrent) throw new OperationCanceledException();
        return saved;
    }

    private sealed class Observer : IDisposable
    {
        private ClientPresentationPreferences? _preferences;
        private readonly EventHandler _changed;

        public Observer(ClientPresentationPreferences preferences, Action changed)
        {
            _preferences = preferences;
            _changed = (_, _) => changed();
            preferences.Changed += _changed;
            preferences.Activate();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _preferences, null) is not { } preferences) return;
            preferences.Changed -= _changed;
            preferences.Deactivate();
        }
    }
}
