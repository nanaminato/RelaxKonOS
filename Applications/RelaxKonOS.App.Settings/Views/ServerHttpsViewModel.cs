using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Certificates;

namespace RelaxKonOS.App.Settings.Views;

public sealed partial class ServerHttpsViewModel(IServerCertificates client, IAppPermissionScope permissions,
    Func<string, string> label,
    CancellationToken lifetime = default) : ObservableObject
{
    public ObservableCollection<CertificateDto> Certificates { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedCertificateDomains), nameof(HasSelection), nameof(CanConfirm), nameof(SelectionProblem))]
    [NotifyCanExecuteChangedFor(nameof(DeployCommand))]
    private CertificateDto? _selectedCertificate;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(DeployCommand))]
    [NotifyPropertyChangedFor(nameof(CanConfirm), nameof(SelectionProblem))]
    private bool _isOperationRunning;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeployCommand))]
    private bool _confirmed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirm), nameof(SelectionProblem))]
    [NotifyCanExecuteChangedFor(nameof(DeployCommand))]
    private bool _refreshFailed;

    partial void OnSelectedCertificateChanged(CertificateDto? value) => Confirmed = false;
    public bool HasSelection => SelectedCertificate is not null;
    public bool HasLog => OperationLog.Length > 0;
    public string SelectionProblem => !HasSelection || RefreshFailed || IsOperationRunning ? ""
        : !permissions.IsGranted(AppPermissions.ServerCertificatesManage) ? label("settings.server_https.permission.manage_required")
        : !Usable ? label("settings.server_https.unavailable") : "";
    private bool Usable => SelectedCertificate is { Status: CertificateStatus.Active or CertificateStatus.Issued } item
        && item.NotBefore <= DateTimeOffset.UtcNow && item.NotAfter > DateTimeOffset.UtcNow
        && !string.IsNullOrWhiteSpace(item.FingerprintSha256);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasLog))] private string _operationLog = "";
    [ObservableProperty] private string _statusText = "";

    public string SelectedCertificateDomains => SelectedCertificate is { } certificate
        ? string.Join(", ", certificate.SubjectAlternativeNames)
        : "";

    private bool CanRead => permissions.IsGranted(AppPermissions.ServerCertificatesRead);
    private bool CanRefresh => CanRead && !IsOperationRunning && !lifetime.IsCancellationRequested;
    private bool CanDeploy => Confirmed && CanConfirm;
    public bool CanConfirm => CanRefresh && !RefreshFailed && Usable
        && permissions.IsGranted(AppPermissions.ServerCertificatesManage);

    public async Task StartAsync()
    {
        if (CanRead) await RefreshAsync();
        else StatusText = label("settings.server_https.permission.read_required");
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        if (!CanRefresh) return;
        IsOperationRunning = true;
        Confirmed = false;
        try { await LoadCertificatesAsync(SelectedCertificate?.Id); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { IsOperationRunning = false; }
    }

    private async Task LoadCertificatesAsync(Guid? selection)
    {
        try
        {
            var certificates = await client.ListAsync(lifetime) ?? [];
            lifetime.ThrowIfCancellationRequested();
            RefreshFailed = false;
            Certificates.Clear();
            foreach (var certificate in certificates) Certificates.Add(certificate);
            SelectedCertificate = Certificates.FirstOrDefault(certificate => certificate.Id == selection);
            StatusText = Certificates.Count == 0 ? label("settings.server_https.empty") : "";
        }
        catch (Exception)
        {
            if (lifetime.IsCancellationRequested) return;
            RefreshFailed = true;
            StatusText = Format("settings.server_https.status.failed", label("settings.server_https.error.request_failed"));
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeploy))]
    private async Task DeployAsync()
    {
        if (!CanDeploy || SelectedCertificate is not { } certificate) return;
        IsOperationRunning = true;
        Confirmed = false;
        OperationLog = "";
        var operationLabel = label("settings.server_https.operation.deploy");
        Guid? operationId = null;
        Report(Format("settings.server_https.operation.starting", operationLabel));
        try
        {
            bool Current() => !lifetime.IsCancellationRequested && CanRead &&
                permissions.IsGranted(AppPermissions.ServerCertificatesManage);
            bool Matches(CertificateOperationDto? receipt) => receipt != null &&
                receipt.OperationId == operationId && receipt.CertificateId == certificate.Id && receipt.Kind == "deploy-kestrel";

            var operation = await client.DeployKestrelAsync(certificate.Id, lifetime);
            if (operation is null)
            {
                StopObserving();
                return;
            }
            if (operation.OperationId != Guid.Empty) operationId = operation.OperationId;
            if (!Current())
            {
                StopObserving();
                return;
            }
            if (operationId is null)
            {
                Report(Format("settings.server_https.operation.rejected", Problem(operation.ProblemCode)));
                return;
            }

            if (!Matches(operation))
            {
                StopObserving();
                return;
            }
            while (operation.State is CertificateOperationState.Queued or CertificateOperationState.Running)
            {
                var stageKey = operation.Stage switch
                {
                    "queued" => "settings.server_https.operation.stage.queued",
                    "running" => "settings.server_https.operation.stage.running",
                    "deploy-kestrel" => "settings.server_https.operation.stage.deploying",
                    "cancel-requested" => "settings.server_https.operation.stage.cancel_requested",
                    _ => "settings.server_https.operation.stage.unknown",
                };
                Report(Format("settings.server_https.operation.progress", operationLabel, label(stageKey)));
                await Task.Delay(TimeSpan.FromSeconds(2), lifetime);
                if (!Current())
                {
                    StopObserving();
                    return;
                }
                var updated = await client.GetOperationAsync(operationId.Value, lifetime);
                if (updated is null || !Current() || !Matches(updated))
                {
                    StopObserving();
                    return;
                }
                operation = updated;
            }

            switch (operation.State)
            {
                case CertificateOperationState.Succeeded:
                    await LoadCertificatesAsync(certificate.Id);
                    if (!Current())
                    {
                        StopObserving();
                        return;
                    }
                    Report(Format("settings.server_https.operation.succeeded", operationLabel));
                    if (RefreshFailed) Report(label("settings.server_https.refresh_failed"));
                    break;
                case CertificateOperationState.Cancelled:
                    Report(label("settings.server_https.operation.cancelled"));
                    break;
                default:
                    Report(Format("settings.server_https.operation.failed", operationLabel, Problem(operation.ProblemCode)));
                    break;
            }
        }
        catch (CertificateApiException ex) when (operationId is null && !lifetime.IsCancellationRequested)
        {
            Report(Format("settings.server_https.operation.failed", operationLabel, Problem(ex.ProblemCode)));
        }
        catch (Exception)
        {
            StopObserving();
        }
        finally { IsOperationRunning = false; }

        void StopObserving()
        {
            RefreshFailed = true;
            Report(Format("settings.server_https.operation.observation_stopped", operationId?.ToString("D") ?? "—"));
        }
    }

    private string Problem(string? code)
    {
        if (code == "elevation-required") return label("settings.server_https.permission.manage_required");
        if (code is "certificate.not_usable" or "certificate.revoked") return label("settings.server_https.unavailable");
        var unknown = label("settings.server_https.problem.unknown");
        return code?.StartsWith("certificate.", StringComparison.Ordinal) == true
            ? ProblemLabel(code, unknown)
            : unknown;
    }

    public Func<string, string> Labels
    {
        get
        {
            var resolve = label;
            return key => resolve(key);
        }
    }

    internal void RefreshLabels()
    {
        OnPropertyChanged(nameof(Labels));
        OnPropertyChanged(nameof(SelectionProblem));
        if (Certificates.Count == 0 && CanRead && !RefreshFailed && !HasLog && !IsOperationRunning)
            StatusText = label("settings.server_https.empty");
    }

    private string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, label(key), arguments);

    private string ProblemLabel(string code, string fallback)
    {
        var key = $"settings.server_https.problem.{code["certificate.".Length..]}";
        var text = label(key);
        return text == key ? fallback : text;
    }

    private void Report(string text)
    {
        if (StatusText == text) return;
        StatusText = text;
        OperationLog = string.IsNullOrEmpty(OperationLog) ? text : OperationLog + Environment.NewLine + text;
    }
}
