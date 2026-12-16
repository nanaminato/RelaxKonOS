using System.Globalization;
using RelaxKonOS.AppSDK;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.App.Terminal;

/// <summary>
/// One view-model owns exactly one terminal session; a workspace can host several session tabs.
/// RoyalTerminal is the only desktop engine, so the view-model owns the transport lifetime and
/// hosts the single surface the factory builds.
/// </summary>
public partial class TerminalViewModel : TerminalTabViewModel
{
    private readonly ITerminalDevicePreferences? _devicePreferences;
    protected override void OnVtEngineEdited(string value) =>
        _devicePreferences?.SetVtEngine(value);
    private readonly ITerminalWorkspacePreferences? _preferences;
    private IDisposable? _preferenceObservation;
    private long? _appearanceRevision;
    public override RelaxKonOS.Protocol.Registry.TerminalPaddingSettings Padding => _preferences?.Padding ?? RelaxKonOS.Protocol.Registry.TerminalPaddingSettings.Default;
    private void OnPreferencesChanged()
    {
        OnPropertyChanged(nameof(Padding));
        if (_preferences is null || SavingAppearance || SaveFailed) return;
        _appearanceRevision = _preferences.AppearanceRevision;
        if (Appearance == _preferences.Appearance) return;
        ApplyAppearance(_preferences.Appearance);
        Surface?.ApplyAppearance(Appearance);
    }

    private readonly IExternalTerminal _terminal;
    private string? _resumeSessionId;
    private string? _reservedSessionId;
    private readonly string? _initialWorkingDirectory;
    private IExternalTerminalSession? _connection;
    private bool _attached;
    private long _attachmentGeneration;

    private string _statusKey = "terminal.status.ready";
    private object?[] _statusArguments = [];

    private void SetStatus(string key, params object?[] arguments)
    {
        _statusKey = key;
        _statusArguments = arguments;
        OnPropertyChanged(nameof(StatusText));
    }

    [ObservableProperty] private bool _hasExited;
    public override string DisplayTitle
    {
        get
        {
            if (!Title.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || !(Title.Contains(":\\", StringComparison.Ordinal) || Title.StartsWith('/'))) return Title;
            var name = Title[(Math.Max(Title.LastIndexOf('\\'), Title.LastIndexOf('/')) + 1)..];
            return IsAdministrator ? string.Format(CultureInfo.CurrentCulture, Label("terminal.administrator_shell"), name) : name;
        }
    }
    public bool IsAdministrator { get; }
    public override bool CanOpenAdministratorTerminal => _terminal.CanOpenAdministratorTerminal;

    public override ITerminalSurface? Surface => _connection?.Surface;

    /// <summary>Raised after <see cref="Surface"/> was replaced; the view re-hosts the session control.</summary>
    public override event EventHandler? SurfaceChanged;

    /// <summary>
    /// True while closing the window would kill a live server PTY. Desktop teardown and logout
    /// bypass the window guard and run with an unauthenticated session, so the process survives
    /// and stays available for the next workspace restore — only a deliberate close prompts and
    /// kills it.
    /// </summary>
    private bool _disconnected;
    public override bool HasLiveSession => !_disconnected && !HasExited && _connection?.HasAuthenticatedServer == true;

    public TerminalViewModel(
        ISystemLanguage? language,
        IExternalTerminal terminal,
        string? initialSessionId = null,
        string? initialWorkingDirectory = null,
        bool isAdministrator = false,
        ITerminalWorkspacePreferences? preferences = null,
        ITerminalDevicePreferences? devicePreferences = null)
        : base(language,
            devicePreferences?.VtEngine ?? "Auto")
    {
        _devicePreferences = devicePreferences;
        _preferences = preferences;
        _appearanceRevision = preferences?.AppearanceRevision;
        if (_appearanceRevision.HasValue) ApplyAppearance(preferences!.Appearance);
        _terminal = terminal;
        _resumeSessionId = initialSessionId;
        _reservedSessionId = initialSessionId;
        _initialWorkingDirectory = initialWorkingDirectory;
        IsAdministrator = isAdministrator;
        Title = Label(isAdministrator ? "terminal.administrator_title" : "terminal.window_title");
    }

    /// <summary>Called once when the terminal control is loaded.</summary>
    public override async Task AttachAsync()
    {
        if (_attached) return;
        _attached = true;
        var generation = ++_attachmentGeneration;

        if (_preferences is not null)
        {
            _preferenceObservation = _preferences.Observe(OnPreferencesChanged);
            try { await _preferences.LoadAsync(); }
            catch { /* Keep the last valid appearance; connecting the PTY reports its own connection failure. */ }
            if (generation == _attachmentGeneration) OnPreferencesChanged();
        }
        if (!_attached || generation != _attachmentGeneration) return;

        try
        {
            CreateSurface();
        }
        catch (Exception ex)
        {
            ReleaseReservation();
            HasExited = true;
            SetStatus("terminal.status.start_failed", ex.Message);
            return;
        }
        await StartSessionAsync(generation);
    }

    /// <summary>
    /// A deliberate terminal-window close kills the corresponding server process. During workspace
    /// logout/shutdown the auth session is already unauthenticated, so only the connection closes and
    /// the PTY remains available for the next workspace restore.
    /// </summary>
    public override void Detach()
    {
        ReleaseReservation();
        if (!_attached) return;
        _attached = false;
        ++_attachmentGeneration;
        _preferenceObservation?.Dispose();
        _preferenceObservation = null;
        if (_connection is not { } connection) return;
        _connection = null;
        CanPaste = false;
        connection.Disconnected -= OnDisconnected;
        connection.Surface.ProcessExited -= OnProcessExited;
        connection.Surface.TitleChanged -= OnTitleChanged;
        connection.Dispose();
    }

    public override string StatusText => string.Format(CultureInfo.CurrentCulture, Label(_statusKey), _statusArguments);

    private void CreateSurface()
    {
        var engine = _devicePreferences?.VtEngine ?? VtEngine;
        _connection = _terminal.CreateSession(engine, _resumeSessionId, _initialWorkingDirectory, IsAdministrator);
        _connection.Disconnected += OnDisconnected;
        var surface = _connection.Surface;
        surface.ProcessExited += OnProcessExited;
        surface.TitleChanged += OnTitleChanged;
        surface.ApplyAppearance(Appearance);
        surface.ApplyLabels(SurfaceLabels());
        SurfaceChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task StartSessionAsync(long generation)
    {
        if (_connection is not { } connection) return;
        HasExited = false;
        _disconnected = false;
        CanPaste = false;
        try
        {
            SetStatus(connection.IsRemote ? "terminal.status.connecting" : "terminal.status.local_fallback");
            await connection.StartAsync(CancellationToken.None);
            if (generation != _attachmentGeneration || HasExited || _disconnected) return;
            var id = connection.SessionId;
            if (id is not null) _resumeSessionId = id;
            if (id != _reservedSessionId)
            {
                ReleaseReservation();
                if (id is not null && TerminalSessionReservations.TryReserve(id)) _reservedSessionId = id;
            }
            CanPaste = true;
            SetStatus(IsAdministrator ? "terminal.status.administrator_connected" : "terminal.status.connected");
        }
        catch (Exception ex)
        {
            if (generation != _attachmentGeneration || HasExited || _disconnected) return;
            ReleaseReservation();
            HasExited = true;
            if (_resumeSessionId is not null && ex.Message.Contains("terminal.session_not_found", StringComparison.Ordinal))
                SetStatus("terminal.status.restore_failed");
            else
                SetStatus("terminal.status.start_failed", ex.Message);
        }
    }

    private void ReleaseReservation()
    {
        if (_reservedSessionId is not { } id) return;
        _reservedSessionId = null;
        TerminalSessionReservations.Release(id);
    }

    protected override void OnAppearanceEdited(TerminalSettingsDto settings)
    {
        Surface?.ApplyAppearance(settings);
        _ = SaveAppearanceAsync(settings);
    }

    private TerminalSettingsDto? _pendingAppearance;
    [ObservableProperty] private bool _savingAppearance;
    [ObservableProperty] private bool _saveFailed;
    public string AppearanceScope => Label(_preferences is null ? "terminal.settings.session" : "terminal.settings.description");
    public string SaveFailedLabel => Label("terminal.settings.save_failed");
    public string RetryLabel => Label("terminal.settings.retry");

    [RelayCommand]
    private Task RetrySaveAsync() => SaveFailed ? SaveAppearanceAsync(Appearance) : Task.CompletedTask;

    private async Task SaveAppearanceAsync(TerminalSettingsDto settings)
    {
        if (_preferences is null) return;
        _pendingAppearance = settings;
        if (SavingAppearance) return;
        SavingAppearance = true;
        SaveFailed = false;
        try
        {
            // Keep only the newest edit while a previous workspace write is in flight.
            while (_pendingAppearance is { } next)
            {
                _pendingAppearance = null;
                try
                {
                    if (_appearanceRevision is not { } revision) throw new InvalidOperationException("settings.revision_required");
                    var saved = await _preferences.SaveAsync(new(next, revision));
                    _appearanceRevision = saved.Revision;
                }
                catch
                {
                    _pendingAppearance = null;
                    SaveFailed = true;
                }
            }
        }
        finally { SavingAppearance = false; }
    }

    private void OnDisconnected(object? sender, EventArgs args)
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => OnDisconnected(sender, args));
            return;
        }
        if (_connection is null || !ReferenceEquals(sender, _connection) || HasExited) return;
        _disconnected = true;
        CanPaste = false;
        ReleaseReservation();
        SetStatus("terminal.status.disconnected");
    }

    private void OnProcessExited(object? sender, int exitCode)
    {
        if (Surface is null || !ReferenceEquals(sender, Surface)) return;
        HasExited = true;
        CanPaste = false;
        ReleaseReservation();
        if (exitCode == 0) SetStatus("terminal.status.process_exited");
        else SetStatus("terminal.status.process_exited_with_code", exitCode);
    }

    private void OnTitleChanged(object? sender, string title)
    {
        if (Surface is not null && ReferenceEquals(sender, Surface) && !HasExited && !_disconnected && !string.IsNullOrWhiteSpace(title))
        {
            Title = IsAdministrator ? string.Format(CultureInfo.CurrentCulture, Label("terminal.administrator_shell"), title) : title;
        }
    }
}
