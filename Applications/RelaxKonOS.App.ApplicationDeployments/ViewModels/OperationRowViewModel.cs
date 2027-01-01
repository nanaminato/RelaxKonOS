using RelaxKonOS.AppSDK;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.ApplicationDeployments;

namespace RelaxKonOS.App.ApplicationDeployments.ViewModels;

/// <summary>
/// One durable operation of an application. <see cref="ProgressText"/> distinguishes verified work
/// from an unknown denominator rather than fabricating a percentage the server never reported.
///
/// <see cref="DiagnosticsText"/> is the output of the step that produced the outcome, loaded on demand:
/// a problem code names a failure, but only the command's own text explains it, and the wizard's error
/// is gone the moment it is closed.
/// </summary>
public sealed partial class OperationRowViewModel(
    DeploymentOperationDto operation,
    Func<string, string> localize,
    Func<Guid, CancellationToken, Task<DeploymentOperationDiagnosticsDto?>>? loadDiagnostics = null) : ObservableObject
{
    private CancellationTokenSource? _loading;

    public DeploymentOperationDto Model { get; } = operation;

    public Guid Id => Model.OperationId;
    public string KindText => localize(DeploymentText.Enum(DeploymentText.KindPrefix, Model.Kind));
    public string StateText => localize(DeploymentText.Enum(DeploymentText.StatePrefix, Model.State));
    public string StageText => localize(DeploymentText.Enum(DeploymentText.StagePrefix, Model.Stage));

    public string RevisionText => Model.TargetRevisionNumber is { } number
        ? "#" + number.ToString(CultureInfo.CurrentCulture)
        : "—";

    /// <summary>Null progress means no reliable denominator exists, so no percentage is shown.</summary>
    public string ProgressText => Model.Progress is { } percent
        ? percent.ToString(CultureInfo.CurrentCulture) + "%"
        : localize(DeploymentText.Prefix + ".progress_unknown");

    public string StartedText => (Model.StartedAt ?? Model.CreatedAt).ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public string FinishedText => Model.CompletedAt is { } completed
        ? completed.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
        : localize(DeploymentText.Prefix + ".operation_in_progress");

    public bool HasProblem => !string.IsNullOrWhiteSpace(Model.ProblemCode);
    public string ProblemText => DeploymentText.Problem(Model.ProblemCode, localize);

    /// <summary>A failed recovery is reported on its own line, next to the original failure.</summary>
    public bool HasRecoveryProblem => !string.IsNullOrWhiteSpace(Model.RecoveryProblemCode);
    public string RecoveryText => DeploymentText.Problem(Model.RecoveryProblemCode, localize);

    public bool IsActive => Model.State is DeploymentOperationState.Queued or DeploymentOperationState.Running;
    public bool CanCancel => Model.Cancellable && IsActive;

    /// <summary>Tone flags for the state pill. A cancelled or interrupted run is not a success, and an
    /// in-flight one is neither, so three tones cover the six states without a fourth colour family.</summary>
    public bool StateRunning => IsActive;
    public bool StateSucceeded => Model.State == DeploymentOperationState.Succeeded;
    public bool StateFailed => Model.State is DeploymentOperationState.Failed
        or DeploymentOperationState.Cancelled or DeploymentOperationState.Interrupted;

    public string IdentifierText => Model.OperationId.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>Only a terminal operation with a recorded outcome can have output to show, and only a
    /// list that was given a way to fetch it offers the action at all.</summary>
    public bool CanLoadDiagnostics => loadDiagnostics is not null && !IsActive;

    [ObservableProperty] private string _diagnosticsText = string.Empty;
    [ObservableProperty] private bool _isDiagnosticsTruncated;
    [ObservableProperty] private bool _isLoadingDiagnostics;

    /// <summary>The pane is revealed only once there is something in it, so it never appears blank.</summary>
    public bool HasDiagnostics => DiagnosticsText.Length > 0;
    public bool ShowDiagnosticsAction => CanLoadDiagnostics && !HasDiagnostics;

    partial void OnDiagnosticsTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasDiagnostics));
        OnPropertyChanged(nameof(ShowDiagnosticsAction));
    }

    [RelayCommand]
    private async Task LoadDiagnosticsAsync()
    {
        if (loadDiagnostics is null || HasDiagnostics || IsLoadingDiagnostics) return;
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = new CancellationTokenSource();
        IsLoadingDiagnostics = true;
        try
        {
            var diagnostics = await loadDiagnostics(Model.OperationId, _loading.Token);
            if (_loading.IsCancellationRequested || diagnostics is not { Lines.Count: > 0 } ||
                diagnostics.OperationId != Model.OperationId || diagnostics.ApplicationId != Model.ApplicationId ||
                diagnostics.Kind != Model.Kind) return;
            // The server already sanitized and length-limited every line; the client adds no framing.
            DiagnosticsText = string.Join(Environment.NewLine, diagnostics.Lines);
            IsDiagnosticsTruncated = diagnostics.Truncated;
        }
        catch (Exception exception) when (exception
            is ApplicationDeploymentClientException or HttpRequestException or InvalidOperationException
            or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            // The diagnosis is supplementary, so a failed load must not surface as an error of its own.
        }
        finally
        {
            IsLoadingDiagnostics = false;
        }
    }
}
