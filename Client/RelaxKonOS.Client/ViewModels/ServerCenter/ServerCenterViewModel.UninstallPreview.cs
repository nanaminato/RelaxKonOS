using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

namespace RelaxKonOS.Client.ViewModels.ServerCenter;

public partial class ServerCenterViewModel
{
    private long _previewGeneration;
    private CancellationTokenSource? _previewLifetime;
    private UninstallPreviewCoordinator? _preview;
    private PreviewStatus _previewStatus;
    private UninstallPreviewText PreviewText => new(Text);
    public bool ShowKeepGuardian => SelectedHost?.LastVerified is
        { Mode: ServerInstallMode.LinuxUser or ServerInstallMode.LinuxSystem or ServerInstallMode.WindowsSystem, Installed: true };
    public bool ShowUninstallComponents => SelectedHost?.LastVerified?.Mode != ServerInstallMode.LinuxUser;
    public bool ReadingUninstallPreview => _previewStatus == PreviewStatus.Reading;
    public bool HasUninstallPreview => _preview?.Result is not null;
    public string CheckUninstallText => PreviewText.Label(_previewStatus == PreviewStatus.Idle ? "check" : "refresh");
    public string CancelPreviewText => PreviewText.Label("cancel");
    public string PreviewDetailsText => PreviewText.Label("details");
    public string UninstallPreviewDetails => _preview?.Result is { } result ? PreviewText.Details(result) : "";
    public string UninstallPreviewSummary
    {
        get
        {
            if (SelectedHost?.LastVerified is not { Mode: { } mode } verified) return PreviewText.Label("Unavailable");
            if (_preview?.Result is { } result)
                return PreviewText.Summary(result, mode, verified.InstallationId, CaptureUninstallSelection());
            var note = mode switch
            {
                ServerInstallMode.LinuxUser => PreviewText.Label("linuxuser"),
                ServerInstallMode.WindowsUser => PreviewText.Label("personal"),
                _ => ""
            };
            return string.Join(Environment.NewLine, new[] { PreviewText.Label(_previewStatus.ToString()), note }
                .Where(s => s.Length > 0));
        }
    }

    ICommand IServerCenterManagementPresentation.CheckUninstallCommand => CheckUninstallCommand;
    ICommand IServerCenterManagementPresentation.CancelPreviewCommand => CancelPreviewCommand;

    private bool CanCheckUninstall() => !IsBusy && !ReadingUninstallPreview && !HostKeyChanged && !NeedsHostKeyConfirmation &&
        SelectedHost?.LastVerified is { Installed: true, Mode: { } mode } &&
        (SelectedPlatform is null || SelectedPlatform.Platform == (mode is ServerInstallMode.WindowsUser or ServerInstallMode.WindowsSystem
            ? HostPlatformKind.Windows : HostPlatformKind.Linux));

    private void PublishPreview(PreviewStatus status)
    {
        _previewStatus = status;
        OnPropertyChanged(nameof(ShowUninstallComponents));
        OnPropertyChanged(nameof(ShowKeepGuardian));
        OnPropertyChanged(nameof(ReadingUninstallPreview));
        OnPropertyChanged(nameof(HasUninstallPreview));
        OnPropertyChanged(nameof(CheckUninstallText));
        OnPropertyChanged(nameof(UninstallPreviewSummary));
        OnPropertyChanged(nameof(UninstallPreviewDetails));
        CheckUninstallCommand.NotifyCanExecuteChanged();
    }

    private void ResetPreview(PreviewStatus status)
    {
        _previewGeneration++;
        var previous = _previewLifetime;
        _previewLifetime = null;
        var old = _preview;
        _preview = null;
        // Cancellation can resume awaiters inline. Detach the result and publish first.
        PublishPreview(status);
        previous?.Cancel();
        old?.Dispose();
    }

    internal void CloseUninstallPreview() => ResetPreview(PreviewStatus.Idle);
    private void InvalidatePreview() => ResetPreview(_previewStatus == PreviewStatus.Idle ? PreviewStatus.Idle : PreviewStatus.Stale);
    partial void OnSshPasswordChanged(string value) => InvalidatePreview();

    [RelayCommand]
    private void CancelPreview() => CloseUninstallPreview();

    [RelayCommand(CanExecute = nameof(CanCheckUninstall), AllowConcurrentExecutions = true)]
    private async Task CheckUninstallAsync()
    {
        if (!CanCheckUninstall() || SelectedHost is not { } host) return;
        var selection = CaptureUninstallSelection();
        ResetPreview(PreviewStatus.Reading);
        var generation = _previewGeneration;
        using var lifetime = _previewLifetime = new CancellationTokenSource();
        var reader = new SshEvidenceReader(_targets, _hostKeys, _sshCredentials, _connections, () => SshPassword);
        try
        {
            var binding = await reader.BindAsync(host, generation, lifetime.Token);
            if (generation != _previewGeneration) return;
            var preview = _preview = new UninstallPreviewCoordinator(reader);
            preview.Changed += () =>
            {
                if (generation == _previewGeneration) PublishPreview(preview.Status);
            };
            await preview.RefreshAsync(new(binding, selection, generation), lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (generation == _previewGeneration) ResetPreview(PreviewStatus.Unavailable);
        }
        finally
        {
            if (ReferenceEquals(lifetime, _previewLifetime)) _previewLifetime = null;
        }
    }
}
