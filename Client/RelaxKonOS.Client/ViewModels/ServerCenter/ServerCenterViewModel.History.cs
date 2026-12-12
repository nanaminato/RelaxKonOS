using RelaxKonOS.UI.ServerInstallation;
using RelaxKonOS.UI;
using System.Collections.ObjectModel;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.AppSDK;
using System.Collections;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

namespace RelaxKonOS.Client.ViewModels.ServerCenter;

public partial class ServerCenterViewModel
{
    private long _historyGeneration;
    [ObservableProperty] private bool _historyEmpty;
    public bool HasSelectedOperation => SelectedOperation is not null;
    public string HistoryPlatformLabel => T("server_center.history.platform", "Operating system");
    public string HistoryEmptyText => T("server_center.history.empty", "No local records for this host.");
    public Func<string, string, string, Task<bool>>? ConfirmClearHistoryAsync { get; set; }

    private bool CanClearHistory() => CanLoadOperationHistory() &&
        Operations.Any(item => item.HostId == SelectedHost?.HostId && ServerDeploymentLifecycle.IsTerminalState(item.State));

    [RelayCommand(CanExecute = nameof(CanLoadOperationHistory))]
    private async Task LoadOperationHistoryAsync(CancellationToken cancellationToken = default)
    {
        if (SelectedHost is not { } target || IsBusy) return;
        var generation = _historyGeneration;
        IsBusy = true;
        ErrorMessage = string.Empty;
        HistoryEmpty = false;
        try
        {
            await ReloadOperationHistoryAsync(target.HostId, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception)
        {
            if (generation == _historyGeneration)
                ErrorMessage = T("server_center.history_load_failed", "Unable to read the local operation history.");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanClearHistory))]
    private async Task ClearOperationHistoryAsync(CancellationToken cancellationToken = default)
    {
        if (!CanClearHistory() || SelectedHost is not { } target || ConfirmClearHistoryAsync is null) return;
        var generation = _historyGeneration;
        var message = T("server_center.history.confirm", "Only completed local records will be removed. Server receipts and unfinished operations will remain.");
        if (!await ConfirmClearHistoryAsync(ClearOperationHistoryText, $"{target.DisplayName}\n{message}", ClearOperationHistoryText)
            || generation != _historyGeneration || cancellationToken.IsCancellationRequested || !CanClearHistory()) return;
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            await _operationJournal.ClearCompletedAsync(target.HostId, cancellationToken).ConfigureAwait(true);
            if (generation != _historyGeneration) return;
            foreach (var record in Operations.Where(item => ServerDeploymentLifecycle.IsTerminalState(item.State)).ToArray())
                Operations.Remove(record);
            if (SelectedOperation is { } selected && ServerDeploymentLifecycle.IsTerminalState(selected.State)) SelectedOperation = null;
            HistoryEmpty = Operations.Count == 0;
            OnPropertyChanged(nameof(HasOperations));
            StatusMessage = T("server_center.history_cleared", "Completed local records cleared.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception)
        {
            if (generation == _historyGeneration)
                ErrorMessage = T("server_center.history_clear_failed", "Unable to clear local operation records.");
        }
        finally { IsBusy = false; }
    }

    private async Task ReloadOperationHistoryAsync(string hostId, CancellationToken cancellationToken)
    {
        var generation = _historyGeneration;
        var records = await _operationJournal.LoadAsync(hostId, cancellationToken).ConfigureAwait(true);
        if (generation != _historyGeneration || SelectedHost?.HostId != hostId || cancellationToken.IsCancellationRequested) return;
        var previous = SelectedOperation;
        var diagnostics = OperationDiagnostics;
        SelectedOperation = null;
        Operations.Clear();
        foreach (var item in records.Where(item => item.HostId == hostId)) Operations.Add(item);
        if (previous is not null)
        {
            SelectedOperation = Operations.FirstOrDefault(item => item.OperationId == previous.OperationId);
            if (SelectedOperation == previous) OperationDiagnostics = diagnostics;
        }
        HistoryEmpty = Operations.Count == 0;
        OnPropertyChanged(nameof(HasOperations));
    }
}
