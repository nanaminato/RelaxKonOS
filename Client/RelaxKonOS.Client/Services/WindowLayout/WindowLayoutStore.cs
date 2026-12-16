using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.Client.Services.WindowLayout;

/// <summary>Window sizes belong to one login. The shell flushes before logout, never after it.</summary>
public sealed class WindowLayoutStore : IWindowLayoutStore, IDisposable
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(2);
    private readonly object _gate = new();
    private readonly IAuthSession _session;
    private readonly IWindowLayoutClient _client;
    private readonly SshDesktopSession _ssh;
    private LayoutSession? _active;
    private bool _disposed;

    private sealed record Owner(string Service, Guid User, Guid Workspace, Guid Session, Guid Device);

    private sealed class LayoutSession(Owner owner)
    {
        public Owner Owner { get; } = owner;
        public readonly Dictionary<string, Size> Sizes = new(StringComparer.Ordinal);
        public readonly SemaphoreSlim Saves = new(1, 1);
        public readonly CancellationTokenSource Lifetime = new();
        public CancellationTokenSource? Delay;
        public long? Revision;
        public long Version;
        public bool Dirty;
        public bool Conflict;
    }

    public WindowLayoutStore(IAuthSession session, IWindowLayoutClient client, SshDesktopSession ssh)
    {
        _session = session;
        _client = client;
        _ssh = ssh;
        _ssh.Connected += OnDesktopChanged;
        _ssh.Disconnected += OnDesktopChanged;
        _session.StateChanged += OnSessionStateChanged;
        BindSession();
    }

    private Owner? CurrentOwner() =>
        !_ssh.IsConnected && _session is { State: AuthSessionState.Authenticated, ServiceId: { } service,
            CurrentWorkspace: { } workspace, CurrentSession: { } login, Tokens: not null, EffectiveBaseUrl: not null }
        && login.WorkspaceId == workspace.Id && login.UserId == workspace.UserId
            ? new(service, workspace.UserId, workspace.Id, login.Id, login.DeviceId) : null;

    private bool IsCurrent(LayoutSession state) =>
        !_disposed && ReferenceEquals(state, _active) && state.Owner == CurrentOwner();

    public Size? GetSize(string key)
    {
        lock (_gate)
            return _active is { } state && IsCurrent(state) && state.Sizes.TryGetValue(key, out var size) ? size : null;
    }

    public void RecordSize(string key, Size size)
    {
        if (string.IsNullOrWhiteSpace(key) || size.Width <= 0 || size.Height <= 0) return;
        lock (_gate)
        {
            if (_active is not { } state || !IsCurrent(state)) return;
            state.Sizes[key] = size;
            state.Dirty = true;
            state.Version++;
            ScheduleSave(state);
        }
    }

    private void OnSessionStateChanged(object? sender, AuthSessionStateChangedEventArgs e) => BindSession();
    private void OnDesktopChanged(object? sender, EventArgs e) => BindSession();

    private void BindSession()
    {
        LayoutSession? previous;
        LayoutSession? next;
        lock (_gate)
        {
            var owner = CurrentOwner();
            if (_disposed || _active?.Owner == owner) return;
            previous = _active;
            next = _active = owner is null ? null : new LayoutSession(owner);
        }
        previous?.Lifetime.Cancel();
        if (next is not null) _ = LoadAsync(next);
    }

    private async Task LoadAsync(LayoutSession state)
    {
        try
        {
            var url = _session.EffectiveBaseUrl;
            var token = _session.Tokens?.AccessToken;
            lock (_gate)
                if (url is null || token is null || !IsCurrent(state)) return;
            var snapshot = await _client.GetAsync(url, token, state.Owner.Workspace, state.Lifetime.Token);
            if (snapshot.Revision < 0 || snapshot.Value?.Windows is not { } windows) return;
            var loaded = windows.ToDictionary(x => x.Key, x => new Size(x.Width, x.Height), StringComparer.Ordinal);
            lock (_gate)
            {
                if (!IsCurrent(state)) return;
                foreach (var pair in loaded) state.Sizes.TryAdd(pair.Key, pair.Value);
                state.Revision = snapshot.Revision;
                if (state.Dirty) ScheduleSave(state);
            }
        }
        catch
        {
            // A failed read is never authority to replace a root at revision zero.
        }
    }

    private void ScheduleSave(LayoutSession state)
    {
        if (state.Revision is null || state.Conflict) return;
        state.Delay?.Cancel();
        state.Delay = CancellationTokenSource.CreateLinkedTokenSource(state.Lifetime.Token);
        _ = SaveWhenIdleAsync(state, state.Delay);
    }

    private async Task SaveWhenIdleAsync(LayoutSession state, CancellationTokenSource delay)
    {
        try
        {
            await Task.Delay(SaveDelay, delay.Token);
            lock (_gate)
            {
                if (!ReferenceEquals(state.Delay, delay) || !IsCurrent(state)) return;
                state.Delay = null;
            }
            // Later resizes may reschedule the timer but must not cancel a submitted write.
            await SaveAsync(state, state.Lifetime.Token);
        }
        catch
        {
            // Preserve the local sizes for this login, including on a revision conflict.
        }
        finally
        {
            lock (_gate)
                if (ReferenceEquals(state.Delay, delay)) state.Delay = null;
            delay.Dispose();
        }
    }

    public async Task FlushAsync(CancellationToken ct = default)
    {
        LayoutSession? state;
        lock (_gate)
        {
            state = _active;
            if (state is null || !IsCurrent(state)) return;
            state.Delay?.Cancel();
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, state.Lifetime.Token);
        await SaveAsync(state, linked.Token);
    }

    private async Task SaveAsync(LayoutSession state, CancellationToken ct)
    {
        await state.Saves.WaitAsync(ct);
        try
        {
            var url = _session.EffectiveBaseUrl;
            var token = _session.Tokens?.AccessToken;
            WorkspaceSettingsUpdate<WorkspaceWindowLayoutDto> update;
            long version;
            lock (_gate)
            {
                if (url is null || token is null || !IsCurrent(state) || !state.Dirty || state.Conflict
                    || state.Revision is not { } revision) return;
                version = state.Version;
                var sizes = state.Sizes.Select(x => new WindowSizeDto(x.Key, x.Value.Width, x.Value.Height)).ToArray();
                update = new(new(sizes), revision);
            }

            var saved = await _client.SaveAsync(url, token, state.Owner.Workspace, update, ct);
            lock (_gate)
            {
                if (!IsCurrent(state)) return;
                if (saved.Revision <= state.Revision) throw new InvalidDataException("Invalid layout revision.");
                state.Revision = saved.Revision;
                if (state.Version == version) state.Dirty = false;
            }
        }
        catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            lock (_gate) state.Conflict = true;
            throw;
        }
        finally { state.Saves.Release(); }
    }

    public void Dispose()
    {
        _session.StateChanged -= OnSessionStateChanged;
        _ssh.Connected -= OnDesktopChanged;
        _ssh.Disconnected -= OnDesktopChanged;
        LayoutSession? previous;
        lock (_gate)
        {
            _disposed = true;
            previous = _active;
            _active = null;
        }
        previous?.Lifetime.Cancel();
    }
}
