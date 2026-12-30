using System.Net;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Installations;

namespace RelaxKonOS.AppSDK;

public sealed record InstallationTaskText(Func<string, string> Get, Func<string?, string> FormatProblemCode,
    Func<string?, bool> IsPrivilegedHelperFailure, Func<Exception, string?> GetAuthorizationProblem);

public sealed partial class InstallationTaskViewModel(InstallationTaskText text, IInstallationOperations client, IExternalAppSettings settings,
    InstallationServiceId service, bool retainFailedReceipt, Func<Task> refresh, Func<Task<bool>> requestElevation, string workspaceKey = "installation") : ObservableObject, IDisposable
{
    private IInstallationPackageOperations PackageOperations => client as IInstallationPackageOperations
        ?? throw new NotSupportedException("Package staging is unavailable for this installation task.");

    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _submitGate = new(1, 1);
    private Task? _observation;
    private long _generation;
    private string? _pendingKey;
    public bool HasPendingSubmission => _pendingKey is not null;
    private CancellationTokenSource? _transferCancellation;
    private InstallationStage _transferStage;
    [ObservableProperty] private bool _isTransferring;
    partial void OnIsTransferringChanged(bool value) => OnOperationChanged(Operation);
    public Func<string?, Task>? ShowPrivilegedHelperUnavailableAsync { get; set; }
    [ObservableProperty] private InstallationOperationDto? _operation;
    [ObservableProperty] private string _connectionText = "";
    [ObservableProperty] private bool _isOperationLogExpanded;
    [ObservableProperty] private string _operationLog = "";
    public string SummaryText => string.IsNullOrWhiteSpace(ConnectionText) ? StageText : ConnectionText;
    private string _lastMessage = "";
    private void RecordProgress()
    {
        OnPropertyChanged(nameof(SummaryText));
        var message = SummaryText;
        if (string.IsNullOrWhiteSpace(message) || message == _lastMessage) return;
        _lastMessage = message;
        OperationLog = string.Join(Environment.NewLine,
            OperationLog.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                .Append($"[{DateTime.Now:HH:mm:ss}] {message}").TakeLast(200));
    }
    public bool IsActive => IsTransferring || Operation?.State is InstallationOperationState.Queued or InstallationOperationState.Running;
    public bool IsIndeterminate => IsTransferring || IsActive && Operation?.Progress is null;
    public int Progress => IsTransferring ? 0 : Operation?.Progress ?? 0;
    public string StageText => IsTransferring ? text.Get("installation.stage." + _transferStage) : Operation is null ? "" : text.Get("installation.stage." + Operation.Stage)
        + (Operation.Progress is { } value ? $" ({value}%)" : "")
        + (Operation.ProblemCode is { Length: > 0 } code ? " · " + text.FormatProblemCode(code) : "");
    public bool HasMessage => !string.IsNullOrWhiteSpace(StageText) || !string.IsNullOrWhiteSpace(ConnectionText);
    private bool CanCancel => IsTransferring || IsActive && Operation?.Cancellable == true;
    partial void OnOperationChanged(InstallationOperationDto? value)
    {
        OnPropertyChanged(nameof(IsActive)); OnPropertyChanged(nameof(IsIndeterminate)); OnPropertyChanged(nameof(Progress)); OnPropertyChanged(nameof(StageText)); OnPropertyChanged(nameof(HasMessage));
        CancelCommand.NotifyCanExecuteChanged();
        RecordProgress();
    }
    partial void OnConnectionTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasMessage));
        RecordProgress();
    }

    /// <summary>
    /// Removes feedback from a completed installation before the host app starts an unrelated
    /// operation. An active installation is deliberately never cleared.
    /// </summary>
    public void DismissInactiveFeedback()
    {
        if (IsActive || _submitGate.CurrentCount == 0) return;
        _generation++;
        Operation = null;
        ConnectionText = string.Empty;
    }

    public async Task SubmitAsync(InstallationOperationKind kind, object options)
    {
        if (!await _submitGate.WaitAsync(0)) return;
        try
        {
            if (IsActive || _lifetime.IsCancellationRequested) return;
            var generation = ++_generation;
            switch (options)
            {
                // Retain the key after an uncertain response; retry can never start a duplicate installer.
                case ManagedRuntimeInstallationRequest { Plan: { } runtimePlan }:
                    _pendingKey = runtimePlan.Request.IdempotencyKey;
                    break;
                case ManagedRuntimeInstallationRequest { FrozenPackage: { } runtimePackage }:
                    _pendingKey = runtimePackage.Request.IdempotencyKey;
                    break;
                case MihomoInstallationRequest { FrozenPackage: { } mihomoPackage }:
                    _pendingKey = mihomoPackage.Request.IdempotencyKey;
                    break;
            }
            switch (options)
            {
                case MihomoInstallationRequest { Plan: { } mihomoPlan }:
                    _pendingKey = mihomoPlan.Request.IdempotencyKey;
                    break;
                case NginxInstallationRequest { FrozenPackage: { } package }:
                    _pendingKey = package.Request.IdempotencyKey;
                    break;
                case FrpInstallationRequest { FrozenArchive: { } bundle }:
                    _pendingKey = bundle.Request.IdempotencyKey;
                    break;
                case RelaxKonOS.Protocol.Databases.PostgreSqlInstallationRequest { FrozenPackage: { } postgresql }:
                    _pendingKey = postgresql.Request.IdempotencyKey;
                    break;
                case SquidInstallationRequest { FrozenPackage: { } squid }:
                    _pendingKey = squid.Request.IdempotencyKey;
                    break;
                case SmbInstallationRequest { FrozenPackage: { } samba }:
                    _pendingKey = samba.Request.IdempotencyKey;
                    break;
                case DockerInstallationRequest { FrozenPackage: { } docker }:
                    _pendingKey = docker.Request.IdempotencyKey;
                    break;
                case TailscaleInstallationRequest { FrozenPackage: { } tailscale }:
                    _pendingKey = tailscale.Request.IdempotencyKey;
                    break;
                default:
                    _pendingKey ??= Guid.NewGuid().ToString("N");
                    break;
            }
            InstallationOperationDto? submitted;
            try { submitted = await client.StartAsync(service, kind, options, _pendingKey, _lifetime.Token); }
            catch (InstallationApiException error) when (error.ProblemCode == "elevation-required")
            {
                if (!IsCurrent(generation) || !await requestElevation() || !IsCurrent(generation)) return;
                submitted = await client.StartAsync(service, kind, options, _pendingKey, _lifetime.Token);
            }
            if (!IsCurrent(generation)) return;
            if (!InstallationReceipt.Matches(submitted, service, kind))
            {
                ConnectionText = text.Get("installation.operation_unavailable");
                return;
            }
            Operation = submitted; _pendingKey = null; ConnectionText = "";
            await TrackAsync(submitted, generation);
        }
        catch (Exception) when (_lifetime.IsCancellationRequested) { }
        catch (InstallationApiException error)
        {
            ConnectionText = text.FormatProblemCode(error.ProblemCode);
            if (error.Status is HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.Forbidden) _pendingKey = null;
            await ShowHelperFailureAsync(error.ProblemCode);
        }
        catch (Exception error) when (text.GetAuthorizationProblem(error) is { } code)
        {
            ConnectionText = text.FormatProblemCode(code);
            await ShowHelperFailureAsync(code);
        }
        catch (OperationCanceledException) { }
        catch { ConnectionText = text.Get("installation.connection_unavailable"); }
        finally { _submitGate.Release(); }
    }

    public async Task<string?> CreateFileReferenceAsync(string path)
    {
        try
        {
            var reference = await PackageOperations.CreateFileReferenceAsync(service, path, _lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            ConnectionText = string.Empty;
            return reference?.Id;
        }
        catch (Exception) when (_lifetime.IsCancellationRequested) { }
        catch (InstallationApiException error)
        {
            ConnectionText = text.FormatProblemCode(error.ProblemCode);
            await ShowHelperFailureAsync(error.ProblemCode);
        }
        catch (OperationCanceledException) { }
        catch { ConnectionText = text.Get("installation.connection_unavailable"); }
        return null;
    }

    /// <summary>Fetches a fixed publisher URL through the desktop host, then uploads the finished
    /// archive to the server's actor-bound installation staging area.</summary>
    public async Task<string?> DownloadAndUploadPackageAsync(string url, string fileName)
        => await TransferPackageAsync(InstallationStage.Downloading,
            token => PackageOperations.DownloadAndUploadPackageAsync(service, url, fileName, token));

    private async Task<string?> TransferPackageAsync(InstallationStage stage,
        Func<CancellationToken, Task<InstallationFileReferenceDto?>> transfer)
    {
        if (IsActive || _lifetime.IsCancellationRequested || _submitGate.CurrentCount == 0) return null;
        _generation++;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _transferCancellation = cancellation;
        _transferStage = stage;
        ConnectionText = string.Empty;
        IsTransferring = true;
        try
        {
            var reference = await transfer(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            ConnectionText = string.Empty;
            return reference?.Id;
        }
        catch (Exception) when (_lifetime.IsCancellationRequested) { }
        catch (InstallationApiException error)
        {
            ConnectionText = text.FormatProblemCode(error.ProblemCode);
            await ShowHelperFailureAsync(error.ProblemCode);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!_lifetime.IsCancellationRequested)
            {
                Operation = null;
                ConnectionText = text.Get("installation.stage." + InstallationStage.Cancelled);
            }
        }
        catch { ConnectionText = text.Get("installation.connection_unavailable"); }
        finally { IsTransferring = false; _transferCancellation = null; }
        return null;
    }

    public async Task<string?> UploadPackageAsync(string fileName, Stream content)
        => await TransferPackageAsync(InstallationStage.Copying,
            token => PackageOperations.UploadPackageAsync(service, fileName, content, token));

    public async Task RestoreAsync()
    {
        if (_lifetime.IsCancellationRequested || IsTransferring || _submitGate.CurrentCount == 0
            || _observation is { IsCompleted: false }) return;
        var generation = ++_generation;
        try
        {
            InstallationOperationDto? remembered = null;
            var saved = await settings.GetAsync(key: workspaceKey, cancellationToken: _lifetime.Token);
            if (!IsCurrent(generation)) return;
            if (saved?.Value.TryGetProperty("operationId", out var value) == true && value.TryGetGuid(out var id)
                && id != Guid.Empty)
            {
                remembered = await client.GetAsync(id, _lifetime.Token);
                if (!IsCurrent(generation)) return;
                if (!InstallationReceipt.Matches(remembered, service, id: id)) remembered = null;
            }
            var active = await client.GetActiveAsync(service, _lifetime.Token);
            if (!IsCurrent(generation)) return;
            if (active is not null && !InstallationReceipt.Matches(active, service,
                    remembered?.OperationId == active.OperationId ? remembered.Kind : null, activeOnly: true))
            {
                ConnectionText = text.Get("installation.operation_unavailable");
                return;
            }
            // A terminal task may be retained in workspace settings for recovery diagnostics, but
            // it must not reappear as the current app's installation banner after navigation.
            Operation = active ?? (remembered?.State is InstallationOperationState.Queued or InstallationOperationState.Running
                || retainFailedReceipt && remembered?.State is InstallationOperationState.Interrupted or InstallationOperationState.Failed
                ? remembered : null);
            if (Operation is { } selected)
                await TrackAsync(selected, generation);
        }
        catch (OperationCanceledException) { }
        catch { if (IsCurrent(generation)) ConnectionText = text.Get("installation.connection_unavailable"); }
    }

    private bool IsCurrent(long generation) => !_lifetime.IsCancellationRequested && generation == _generation;

    private async Task TrackAsync(InstallationOperationDto selected, long generation)
    {
        try
        {
            var existing = await settings.GetAsync(key: workspaceKey, cancellationToken: _lifetime.Token);
            if (!IsCurrent(generation)) return;
            await settings.SetAsync(JsonSerializer.SerializeToElement(new { operationId = selected.OperationId }), key: workspaceKey,
                expectedRevision: existing?.Revision, cancellationToken: _lifetime.Token);
        }
        catch (OperationCanceledException) { }
        catch { if (IsCurrent(generation)) ConnectionText = text.Get("installation.workspace_save_failed"); }
        if (IsCurrent(generation)) _observation = ObserveAsync(selected, generation);
    }

    private async Task ObserveAsync(InstallationOperationDto selected, long generation)
    {
        bool StillSelected() => IsCurrent(generation)
            && InstallationReceipt.Matches(Operation, service, selected.Kind, selected.OperationId);
        var delay = 500;
        try
        {
            while (StillSelected() && IsActive)
            {
                await Task.Delay(delay, _lifetime.Token); delay = Math.Min(delay * 2, 2000);
                if (!StillSelected() || !IsActive) break;
                var observed = Operation;
                try
                {
                    var latest = await client.GetAsync(selected.OperationId, _lifetime.Token);
                    if (!StillSelected()) return;
                    if (!ReferenceEquals(observed, Operation)) continue;
                    if (!InstallationReceipt.Matches(latest, service, selected.Kind, selected.OperationId))
                    {
                        ConnectionText = text.Get("installation.operation_unavailable");
                        return;
                    }
                    Operation = latest; ConnectionText = "";
                }
                catch (InstallationApiException error) when (error.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                {
                    if (!StillSelected() || !ReferenceEquals(observed, Operation)) continue;
                    ConnectionText = text.Get("installation.operation_unavailable");
                    return;
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
                catch
                {
                    if (StillSelected() && ReferenceEquals(observed, Operation))
                        ConnectionText = text.Get("installation.connection_unavailable");
                }
            }
            if (!StillSelected()) return;
            if (Operation?.State is InstallationOperationState.Failed or InstallationOperationState.Interrupted)
                await ShowHelperFailureAsync(Operation.ProblemCode);
            if (StillSelected()) await refresh();
        }
        catch (OperationCanceledException) { }
        catch { if (StillSelected()) ConnectionText = text.Get("installation.refresh_failed"); }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private async Task CancelAsync()
    {
        if (_transferCancellation is { } transfer) { transfer.Cancel(); return; }
        var selected = Operation;
        if (!CanCancel || selected is null || !InstallationReceipt.Matches(selected, service, activeOnly: true)) return;
        var generation = _generation;
        bool StillSelected() => IsCurrent(generation) && ReferenceEquals(selected, Operation);
        if (!StillSelected()) return;
        try
        {
            var result = await client.CancelAsync(selected.OperationId, _lifetime.Token);
            if (!StillSelected()) return;
            if (!InstallationReceipt.Matches(result, service, selected.Kind, selected.OperationId))
            {
                ConnectionText = text.Get("installation.cancel_unavailable");
                return;
            }
            Operation = result;
            ConnectionText = "";
        }
        catch { if (StillSelected()) ConnectionText = text.Get("installation.cancel_unavailable"); }
    }

    private Task ShowHelperFailureAsync(string? problemCode) =>
        text.IsPrivilegedHelperFailure(problemCode)
            ? ShowPrivilegedHelperUnavailableAsync?.Invoke(problemCode) ?? Task.CompletedTask
            : Task.CompletedTask;

    public void Dispose() => _lifetime.Cancel();
}
