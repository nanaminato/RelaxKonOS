using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.App.Docker;

public sealed partial class DockerManagerViewModel
{
    public Func<string, string, Task<bool>>? RequestResolutionConfirmationAsync { get; set; }
    [ObservableProperty] private IReadOnlyList<DockerResolutionTarget> _pendingResolutions = [];
    [ObservableProperty] private DockerLabel _resolutionStatus;
    [ObservableProperty] private bool _checkingResolution;

    [RelayCommand]
    private async Task ListPendingResolutionsAsync()
    {
        if (CheckingResolution || IsLoading) return;
        CheckingResolution = true;
        PendingResolutions = [];
        ResolutionStatus = text.Ref("docker.resolution.unavailable");
        var revision = _engineRevision;
        try
        {
            if (!HasManagementAccess) return;
            var items = await resources.ListPendingResolutionsAsync(WorkspaceLifetime);
            if (!HasManagementAccess || revision != _engineRevision) return;
            PendingResolutions = items;
            ResolutionStatus = items.Count == 0 ? text.Ref("docker.resolution.empty") : default;
        }
        catch (Exception) { ResolutionStatus = text.Ref("docker.resolution.unavailable"); }
        finally { CheckingResolution = false; }
    }

    [RelayCommand]
    private async Task ReviewResolutionAsync(DockerResolutionTarget? target)
    {
        if (CheckingResolution || IsLoading || target is null || !PendingResolutions.Contains(target)) return;
        var revision = _engineRevision;
        bool Current() => HasManagementAccess && revision == _engineRevision && !IsLoading;
        CheckingResolution = true;
        ResolutionStatus = text.Ref("docker.resolution.unavailable");
        try
        {
            if (!Current() || RequestResolutionConfirmationAsync is not { } confirm) return;
            var proof = await resources.ReviewResolutionAsync(target, WorkspaceLifetime);
            var facts = proof.Change;
            bool Valid() => Current() && facts.Target == target && proof.OperationId == target.OperationId &&
                proof.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!Valid()) return;
            if (facts.Effect is not ("expected" or "unchanged" or "diverged")) return;
            var message = text.Get("docker.resolution." + facts.Effect) + Environment.NewLine + Environment.NewLine +
                text.Format("docker.resolution.message", target.Resource, facts.Action, facts.Identity,
                facts.ObservedState, facts.ObservedId ?? "—", facts.ObservedName ?? "—", facts.BeforeRevision,
                facts.CurrentRevision, target.OperationId);
            if (!await confirm(message, text.Get("docker.resolution.accept")))
            {
                ResolutionStatus = text.Ref("docker.engine.status.cancelled");
                return;
            }
            if (!Valid()) return;
            DockerChangeReceipt receipt;
            try { receipt = await resources.ApplyResolutionAsync(new(proof, true), WorkspaceLifetime); }
            catch (Exception) when (Current()) { receipt = await LookupOriginalAsync(target); }
            if (Current() && receipt.OperationId == target.OperationId &&
                receipt is { Phase: "resolved", Success: false, ProblemCode: "docker.current_state_accepted" })
            {
                PendingResolutions = PendingResolutions.Where(row => row != target).ToArray();
                ResolutionStatus = text.Ref("docker.resolution.accepted", target.OperationId);
            }
        }
        catch (Exception) { ResolutionStatus = text.Ref("docker.resolution.unavailable"); }
        finally
        {
            if (!Current()) PendingResolutions = [];
            CheckingResolution = false;
        }
    }

    private Task<DockerChangeReceipt> LookupOriginalAsync(DockerResolutionTarget target) => target.Resource switch
    {
        "container" => resources.GetContainerOperationAsync(target.OperationId, WorkspaceLifetime),
        "container_creation" => resources.GetContainerCreationOperationAsync(target.OperationId, WorkspaceLifetime),
        "image" => resources.GetImageOperationAsync(target.OperationId, WorkspaceLifetime),
        "image_build" => resources.GetImageBuildOperationAsync(target.OperationId, WorkspaceLifetime),
        "image_import" => resources.GetImageImportOperationAsync(target.OperationId, WorkspaceLifetime),
        "image_pull" => resources.GetImagePullOperationAsync(target.OperationId, WorkspaceLifetime),
        "network" => resources.GetNetworkOperationAsync(target.OperationId, WorkspaceLifetime),
        "network_creation" => resources.GetNetworkCreationOperationAsync(target.OperationId, WorkspaceLifetime),
        "volume" => resources.GetVolumeOperationAsync(target.OperationId, WorkspaceLifetime),
        _ => throw new InvalidDataException()
    };
}
