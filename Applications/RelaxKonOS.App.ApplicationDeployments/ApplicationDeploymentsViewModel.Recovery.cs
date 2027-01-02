using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Protocol.Stateless;

namespace RelaxKonOS.App.ApplicationDeployments;

public sealed partial class ApplicationDeploymentsViewModel
{
    public Func<bool>? CanTransferDescriptor { get; set; }
    public Func<Guid, byte[], Task<bool>>? SaveDescriptorFile { get; set; }
    public Func<Task<byte[]?>>? OpenDescriptorFile { get; set; }

    private bool CanTransfer => CanRead && CanManage && !IsLoading && !IsOperationRunning && CanTransferDescriptor?.Invoke() == true;

    // Only a routing hint. No path or host is taken from the file. The server checks
    // the authenticated manifest and native identity before reconstructing the catalog.
    private static (Guid Application, Guid Bundle) DescriptorHint(byte[] bytes)
    {
        const string prefix = "application-deployments.descriptor.";
        var manifest = DefinitionEnvelope.Inspect(bytes, DeploymentDescriptorBackup.MaximumBytes);
        if (!manifest.Domain.StartsWith(prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(manifest.Domain[prefix.Length..], "D", out var id) ||
            id == Guid.Empty || manifest.Domain != prefix + id.ToString("D")) throw new InvalidDataException();
        return (id, manifest.BundleId);
    }

    [RelayCommand]
    private async Task ExportDescriptorAsync()
    {
        if (!CanActOnSelection || !CanTransfer || SaveDescriptorFile == null || SelectedApplication is not { } row) return;
        IsBusy = true;
        ErrorText = DeploymentMessage.Literal(string.Empty);
        try
        {
            var response = await _client.ExportDescriptorAsync(row.Id);
            if (!CanTransfer || row != SelectedApplication) return;
            if (DescriptorHint(response.Data).Application != row.Id) throw new InvalidDataException();
            if (await SaveDescriptorFile(row.Id, response.Data) && CanTransfer)
                StatusText = Message(DeploymentText.Prefix + ".descriptor_saved");
        }
        catch (Exception) { DescriptorFailed(); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RestoreDescriptorAsync()
    {
        if (!CanAct || !CanTransfer || OpenDescriptorFile == null || ConfirmAsync == null) return;
        IsBusy = true;
        ErrorText = DeploymentMessage.Literal(string.Empty);
        try
        {
            var file = await OpenDescriptorFile();
            if (file == null || !CanTransfer) return;
            if (file.Length > DeploymentDescriptorBackup.MaximumBytes) throw new InvalidDataException();
            // The picker owns its buffer. Confirm and send the same snapshot.
            var data = file.ToArray();
            var (id, bundle) = DescriptorHint(data);
            if (Applications.Any(row => row.Id == id)) throw new InvalidDataException();
            if (!await ConfirmAsync(Message(DeploymentText.Prefix + ".descriptor_confirm", id.ToString("D"))) ||
                !CanTransfer || Applications.Any(row => row.Id == id)) return;
            var restored = await _client.RestoreDescriptorAsync(id, new(data, Confirmed: true), bundle.ToString("N"));
            if (!CanTransfer) return;
            if (restored.Id != id) throw new InvalidDataException();
            await LoadAsync(id);
            if (CanTransfer && Applications.All(row => row.Id != id)) DescriptorFailed();
        }
        catch (Exception) { DescriptorFailed(); }
        finally { IsBusy = false; }
    }

    private void DescriptorFailed()
    {
        if (CanTransfer) ErrorText = Message(DeploymentText.Prefix + ".descriptor_failed");
    }
}
