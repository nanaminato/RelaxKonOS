using System.Windows.Input;
using Avalonia.Threading;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.Diagnostics;
using RelaxKonOS.Client.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

/// <summary>Developer features are a top-level Settings category, separate from Applications.</summary>
public sealed class DeveloperPageViewModel : SettingsPageViewModel, IDeveloperPage
{
    public DeveloperPageViewModel(ShellSettings settings, DeveloperModeService developerMode,
        NetworkInspectorWindowService networkInspector, LocalizationService localization, IAuthSession session, Action? save)
        : base(settings, save)
    {
        Labels = key => localization.Get(key, key);
        DeveloperMode = new DeveloperModeViewModel(developerMode);
        NetworkInspector = new NetworkInspectorLauncherViewModel(developerMode, networkInspector, localization, session);
    }

    protected override void DisposeCore()
    {
        DeveloperMode.Dispose();
        NetworkInspector.Dispose();
    }

    public override string Route => "developer";
    public override string DisplayNameKey => "settings.page.developer";
    public override string DisplayName => "Developer";
    public Func<string, string> Labels { get; }
    IDeveloperModePresentation IDeveloperPage.DeveloperMode => DeveloperMode;
    INetworkInspectorLauncher IDeveloperPage.NetworkInspector => NetworkInspector;

    protected override void OnLanguageChanged(object? sender, RelaxKonOS.AppSDK.SystemLanguageChangedEventArgs e)
    {
        base.OnLanguageChanged(sender, e);
        DeveloperMode.RefreshText();
        OnPropertyChanged(nameof(Labels));
    }

    public DeveloperModeViewModel DeveloperMode { get; }
    public NetworkInspectorLauncherViewModel NetworkInspector { get; }
}

public sealed partial class NetworkInspectorLauncherViewModel : ObservableObject, IDisposable, INetworkInspectorLauncher
{
    private readonly DeveloperModeService _developerMode;
    private readonly NetworkInspectorWindowService _networkInspector;
    private readonly LocalizationService _localization;
    private readonly IAuthSession _session;

    public NetworkInspectorLauncherViewModel(DeveloperModeService developerMode, NetworkInspectorWindowService networkInspector,
        LocalizationService localization, IAuthSession session)
    {
        _session = session;
        _session.StateChanged += SessionChanged;
        _developerMode = developerMode;
        _networkInspector = networkInspector;
        _localization = localization;
        _developerMode.Changed += OnDeveloperModeChanged;
        _localization.LanguageChanged += OnLanguageChanged;
    }

    ICommand INetworkInspectorLauncher.OpenCommand => OpenCommand;

    public bool CanOpen => _networkInspector.CanOpen;
    public string Status => !_developerMode.IsEnabled ? LocalizedText.Get("settings.network_inspector.requires_developer_mode")
        : CanOpen ? LocalizedText.Get("settings.network_inspector.ready")
        : LocalizedText.Get("settings.network_inspector.sign_in");

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void Open() => _networkInspector.Open();

    public void Dispose()
    {
        _session.StateChanged -= SessionChanged;
        _developerMode.Changed -= OnDeveloperModeChanged;
        _localization.LanguageChanged -= OnLanguageChanged;
    }

    private void SessionChanged(object? sender, AuthSessionStateChangedEventArgs e) => Dispatcher.UIThread.Post(Refresh);
    private void OnDeveloperModeChanged(object? sender, EventArgs e) => Refresh();
    private void OnLanguageChanged(object? sender, RelaxKonOS.AppSDK.SystemLanguageChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        OnPropertyChanged(nameof(CanOpen));
        OnPropertyChanged(nameof(Status));
        OpenCommand.NotifyCanExecuteChanged();
    }
}

public sealed partial class DeveloperModeViewModel : ObservableObject, IDeveloperModePresentation, IDisposable
{
    private readonly DeveloperModeService _developerMode;
    private string? _statusKey;
    private bool _disposed;

    public DeveloperModeViewModel(DeveloperModeService developerMode)
    {
        _developerMode = developerMode;
        _developerMode.Changed += ModeChanged;
    }

    ICommand IDeveloperModePresentation.RegeneratePairingTokenCommand => RegeneratePairingTokenCommand;
    public bool IsEnabled
    {
        get => _developerMode.IsEnabled;
        set
        {
            if (_disposed || value == IsEnabled) return;
            TrySave(() => _developerMode.SetEnabled(value), null);
        }
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(PairingToken))]
    private bool _showToken;
    [ObservableProperty] private bool _confirmRegenerate;
    public string Endpoint => _developerMode.Endpoint;
    public string PairingToken => IsEnabled && ShowToken ? _developerMode.PairingToken : "";
    public string Status => _statusKey is null ? "" : LocalizedText.Get(_statusKey);
    internal void RefreshText() => OnPropertyChanged(nameof(Status));

    [RelayCommand]
    private void RegeneratePairingToken()
    {
        if (_disposed || !IsEnabled || !ConfirmRegenerate) return;
        TrySave(_developerMode.RegeneratePairingToken, "settings.developer_mode.regenerated");
    }

    private void TrySave(Action update, string? success)
    {
        try
        {
            update();
            _statusKey = success;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _statusKey = "settings.developer_mode.failed";
            Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(IsEnabled)));
        }
        RefreshText();
    }

    private void ModeChanged(object? sender, EventArgs args)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => ModeChanged(sender, args)); return; }
        if (_disposed) return;
        ShowToken = ConfirmRegenerate = false;
        _statusKey = null;
        OnPropertyChanged(string.Empty);
    }

    public void Dispose()
    {
        _disposed = true;
        _developerMode.Changed -= ModeChanged;
        ShowToken = ConfirmRegenerate = false;
    }
}
