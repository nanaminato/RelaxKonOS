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
    [RelayCommand(CanExecute = nameof(CanLoadOperationHistory))]
    private async Task LoadOperationHistoryAsync(CancellationToken cancellationToken = default)
    {
        var target = SelectedHost;
        if (target is null) return;
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            await ReloadOperationHistoryAsync(target.HostId, cancellationToken).ConfigureAwait(true);
        }
        catch (Exception)
        {
            ErrorMessage = T("server_center.history_load_failed", "Unable to read the local operation history.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanLoadOperationHistory))]
    private async Task ClearOperationHistoryAsync(CancellationToken cancellationToken = default)
    {
        var target = SelectedHost;
        if (target is null) return;
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            await _operationJournal.ClearCompletedAsync(target.HostId, cancellationToken).ConfigureAwait(true);
            if (SelectedHost?.HostId == target.HostId)
            {
                SelectedOperation = null;
                await ReloadOperationHistoryAsync(target.HostId, cancellationToken).ConfigureAwait(true);
            }
            StatusMessage = T("server_center.history_cleared", "Completed local records were cleared; unfinished operations and server receipts were retained.");
        }
        catch (Exception)
        {
            ErrorMessage = T("server_center.history_clear_failed", "Unable to clear local operation records.");
        }
        finally { IsBusy = false; }
    }

    private async Task ReloadOperationHistoryAsync(string hostId, CancellationToken cancellationToken)
    {
        var records = await _operationJournal.LoadAsync(hostId, cancellationToken).ConfigureAwait(true);
        Operations.Clear();
        foreach (var item in records) Operations.Add(item);
        OnPropertyChanged(nameof(HasOperations));
    }
}
