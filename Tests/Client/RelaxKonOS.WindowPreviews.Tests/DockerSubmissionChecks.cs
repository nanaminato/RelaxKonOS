using Avalonia.Threading;
using RelaxKonOS.App.Docker;
using RelaxKonOS.AppSDK;
using System.Reflection;
using RelaxKonOS.Client.Apps.Docker;
using RelaxKonOS.Protocol.Docker;

internal static class DockerSubmissionChecks
{
    public static void Run(ISystemLanguage language)
    {
        var client = DispatchProxy.Create<IRemoteDockerClient, DockerSubmissionStub>();
        var stub = (DockerSubmissionStub)(object)client;
        var vm = new DockerManagerViewModel(client, DockerLocalization.ForLanguage(language)) { IsDockerAvailable = true, StackName = "draft", ComposeYaml = "services: {}" };
        Task.Run(() => CheckImageArchivesAsync(vm.Labels)).GetAwaiter().GetResult();
        CheckEngineReview(vm.Labels);
        CheckResolution(vm.Labels);
        Console.WriteLine("PASS Docker resolution rejection, revocation and single original receipt lookup.");
        CheckContainerReview(vm.Labels);
        vm.ValidateStackCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.HasStackPreview, "Successful validation exposes the preview.");
        vm.StackName = "next";
        Check(!vm.HasStackPreview, "Changing the project name invalidates validation.");
        stub.PendingPreview = new();
        var validating = vm.ValidateStackCommand.ExecuteAsync(null);
        vm.ComposeYaml = "services: { app: {} }";
        stub.PendingPreview.SetResult(new("next", new string('b', 64), [], [], []));
        validating.GetAwaiter().GetResult();
        Check(!vm.HasStackPreview, "A late preview cannot describe a newer document.");
        stub.PendingPreview = new();
        validating = vm.ValidateStackCommand.ExecuteAsync(null);
        stub.PendingPreview.SetException(new DockerStackRequestException("docker.stack_invalid_compose"));
        validating.GetAwaiter().GetResult();
        Check(vm.StackPreviewText.Contains(vm.Labels.Get("docker.problem.stack_invalid_compose")) && !vm.IsLoading,
            "Invalid Compose syntax shows an inline translated error.");
        stub.PendingPreview = null;
        vm.StackName = "draft";
        vm.ComposeYaml = "services: {}";
        Check(!vm.CanDeployDraft && !vm.TryDeployStackAsync().GetAwaiter().GetResult() && stub.Submissions == 0,
            "A changed source requires another visible preview.");
        vm.ValidateStackCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        var submitting = vm.TryDeployStackAsync();
        Check(!submitting.IsCompleted && vm.IsLoading, "Editor waits for a durable submission receipt.");
        Check(!vm.TryDeployStackAsync().GetAwaiter().GetResult() && stub.Submissions == 1, "Duplicate submission is blocked.");
        Check(stub.Request!.Definition.Name == "draft" && stub.Request.Definition.ComposeYaml == "services: {}", "Submission uses the frozen draft and preview version.");
        stub.Pending.SetException(new DockerStackRequestException("docker.test_refused"));
        Check(!submitting.GetAwaiter().GetResult() && !vm.IsLoading, "Rejected submission keeps the editor open and unlocks recovery.");
        Check(vm.StackName == "draft" && vm.ComposeYaml == "services: {}", "Rejection preserves the draft.");
        stub.Pending = new();
        vm.ValidateStackCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        submitting = vm.TryDeployStackAsync();
        stub.Pending.SetResult(new(Guid.NewGuid(), "draft", DockerStackOperationKind.Deploy,
            DockerStackOperationState.Succeeded, default, null, null, "test", DateTimeOffset.UtcNow,
            null, DateTimeOffset.UtcNow, false, []));
        Check(submitting.GetAwaiter().GetResult(), "A receipt permits closing the editor.");
        var acceptedKey = stub.DeploymentKey;
        stub.Pending = new();
        vm.ValidateStackCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        var nextDeployment = vm.TryDeployStackAsync();
        Check(stub.Submissions == 3 && stub.DeploymentKey != acceptedKey,
            "A deployment after a confirmed receipt starts a distinct operation for the same document.");
        stub.Pending.SetException(new DockerStackRequestException("docker.test_refused"));
        Check(!nextDeployment.GetAwaiter().GetResult(), "Refusal keeps the second deployment editable.");
        CheckLostTracking(language);
        var restartClient = DispatchProxy.Create<IRemoteDockerClient, DockerSubmissionStub>();
        var restartStub = (DockerSubmissionStub)(object)restartClient;
        var restarts = new List<string>();
        restartStub.StackAction = (name, kind, key) =>
        {
            restarts.Add(key);
            return Task.FromResult(new DockerStackOperationDto(Guid.NewGuid(), name, kind,
                DockerStackOperationState.Succeeded, default, null, null, "test", DateTimeOffset.UtcNow,
                null, DateTimeOffset.UtcNow, false, []));
        };
        var restartModel = new DockerManagerViewModel(restartClient, vm.Labels) { IsDockerAvailable = true };
        var project = new DockerStackDto("draft", "running", "/srv/app/compose.yaml", "/srv/app");
        restartStub.Stacks = [project];
        restartModel.SelectedStack = project;
        restartModel.RestartStackCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(restarts.Count == 0, "A missing confirmation cannot restart a project.");
        var decision = new TaskCompletionSource<bool>();
        var reviews = new List<(string Message, string Label)>();
        restartModel.RequestStackConfirmationAsync = (message, label) => { reviews.Add((message, label)); return decision.Task; };
        var stop = restartModel.StopStackCommand.ExecuteAsync(null);
        Check(!stop.IsCompleted && !restartModel.RestartStackCommand.CanExecute(null) &&
            !restartModel.DeleteStackCommand.CanExecute(null) && !restartModel.StartStackCommand.CanExecute(null) &&
            reviews.Single().Message.Contains(project.ConfigFiles) && reviews.Single().Message.Contains(project.Name) &&
            reviews.Single().Label == vm.Labels.Get("docker.action.stop"), "Stop reviews project and source before any write.");
        restartModel.RestartStackCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        decision.SetResult(false);
        stop.GetAwaiter().GetResult();
        Check(restarts.Count == 0 && reviews.Count == 1 && restartModel.StartStackCommand.CanExecute(null),
            "Cancellation restores project actions without submitting.");
        decision = new();
        var removal = restartModel.DeleteStackCommand.ExecuteAsync(null);
        restartModel.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        decision.SetResult(true);
        removal.GetAwaiter().GetResult();
        Check(restarts.Count == 0 && restartModel.SelectedStack == project && reviews.Last().Label == vm.Labels.Get("common.delete"),
            "Refreshing the same project invalidates deletion.");
        decision = new();
        var review = restartModel.RestartStackCommand.ExecuteAsync(null);
        restartModel.LoadStackServicesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        decision.SetResult(true);
        review.GetAwaiter().GetResult();
        Check(restarts.Count == 0 && reviews.Last().Label == vm.Labels.Get("docker.action.restart"),
            "Refreshing project details invalidates restart.");
        for (var i = 0; i < 2; i++)
        {
            restartModel.IsDockerAvailable = true;
            restartModel.SelectedStack = new("draft", "running", "", "");
            restartModel.RestartStackCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        }
        Check(restarts.Count == 2 && restarts[0] != restarts[1] && restartStub.StackConfirmations.SequenceEqual([true, true]),
            "Two explicit restarts after confirmed receipts get independent operation keys.");
        restartModel.StartStackCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(reviews.Count == 6 && reviews.Last().Message.Contains("AAAAAAAAAAAA") && restartStub.StackConfirmations.SequenceEqual([true, true, true]),
            "Start requires confirmation of the reviewed revision.");
        restartModel.SelectedStack = null;
        restartModel.IsDockerAvailable = true;
        restartModel.DiscardProject = "retired";
        decision = new();
        var discard = restartModel.DiscardSourceCommand.ExecuteAsync(null);
        restartModel.DiscardProject = "other";
        decision.SetResult(true);
        discard.GetAwaiter().GetResult();
        Check(restartStub.StackConfirmations.Count == 3, "Editing the name must invalidate the discard review.");
        restartModel.DiscardSourceCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(reviews.Last().Message.Contains("other") && reviews.Last().Label == vm.Labels.Get("docker.action.discard")
            && restartStub.StackConfirmations.Count == 4, "Discard must target the typed name independently of live projects.");
        Console.WriteLine("PASS Desktop Compose source discard, edited target invalidation and independent confirmation.");
        restartModel.ManagementAccess = () => true;
        var shown = 0;
        restartModel.ShowSourceAuthorizationAsync = (grants, current) =>
        {
            var grant = grants.Single();
            if (current() && grant.AuthorizationId == DockerSubmissionStub.SourceId &&
                grant.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(5)) shown++;
            restartModel.DiscardProject = "changed";
            if (!current()) restartStub.Invalidated = true;
            restartModel.DiscardProject = "other";
            return Task.CompletedTask;
        };
        Task Authorize() => restartModel.AuthorizeSourceUninstallCommand.ExecuteAsync(null);
        decision = new();
        var pendingGrant = Authorize();
        restartModel.DiscardProject = "changed";
        restartModel.DiscardProject = "other";
        decision.SetResult(true);
        pendingGrant.GetAwaiter().GetResult();
        Check(restartStub.Authorizations == 0, "Editing then restoring a name must invalidate a pending review.");
        Authorize().GetAwaiter().GetResult();
        Check(shown == 1 && restartStub.Invalidated && restartStub.Revocations == 1 &&
            reviews.Last().Message.Contains("other") && reviews.Last().Message.Contains("uplan-") &&
            restartModel.StatusText.Resolve() == vm.Labels.Get("docker.uninstall_closed"), "Grant binding or close failed.");
        restartStub.GrantFault = "long";
        Authorize().GetAwaiter().GetResult();
        Check(restartStub.Authorizations == 1, "Excessive review lifetime was accepted.");
        Console.WriteLine("PASS Desktop Compose small clock offset, local five-minute display cap and excessive lifetime refusal.");
        restartStub.GrantFault = "plan";
        Authorize().GetAwaiter().GetResult();
        restartStub.GrantFault = "expired";
        Authorize().GetAwaiter().GetResult();
        restartStub.GrantFault = "project";
        Authorize().GetAwaiter().GetResult();
        Check(shown == 1 && restartStub.Revocations == 3, "A mismatched or expired grant was shown or a foreign grant revoked.");
        restartStub.GrantFault = "lost";
        Authorize().GetAwaiter().GetResult();
        Check(shown == 1 && restartStub.Authorizations == 5 && restartStub.Revocations == 3 &&
            restartModel.StatusText.Resolve() == vm.Labels.Get("docker.uninstall_uncertain"), "Ambiguous issue retried or disclosed.");
        restartStub.GrantFault = "revoke";
        Authorize().GetAwaiter().GetResult();
        Check(shown == 2 && restartStub.Authorizations == 6 && restartStub.Revocations == 4 &&
            restartModel.StatusText.Resolve() == vm.Labels.Get("docker.uninstall_uncertain"), "Lost revoke was retried or misreported.");
        Console.WriteLine("PASS Desktop Compose uninstall target edits, project binding, expiry, close and ambiguous issue/revoke.");
        restartStub.GrantFault = "";
        var issued = restartStub.Authorizations;
        var confirmations = 0;
        var batches = 0;
        var acceptLast = false;
        restartModel.RequestStackConfirmationAsync = (message, _) =>
        {
            confirmations++;
            Check(restartStub.Authorizations == issued && message.Contains(confirmations == 1 ? "other" : "second") &&
                message.StartsWith($"({confirmations}/2)"), "All reviews must precede issuance.");
            return Task.FromResult(confirmations == 1 || acceptLast);
        };
        restartModel.ShowSourceAuthorizationAsync = (grants, current) =>
        {
            if (current() && grants.Select(g => g.ProjectName).SequenceEqual(["other", "second"]) &&
                grants.Select(g => g.ExpiresAt).Distinct().Count() == 1) batches++;
            return Task.CompletedTask;
        };
        var sixteen = string.Join(",", Enumerable.Range(1, 16).Select(i => $"project{i}"));
        restartModel.DiscardProject = sixteen;
        Check(restartModel.AuthorizeSourceUninstallCommand.CanExecute(null), "Sixteen unique names rejected.");
        foreach (var invalid in new[] { sixteen + ",extra", "other, other", "other,", ",other", "other,,second", "other,Oops", "other," + new string('a', 64) })
        {
            restartModel.DiscardProject = invalid;
            Check(!restartModel.AuthorizeSourceUninstallCommand.CanExecute(null), "Bad project list enabled.");
            Authorize().GetAwaiter().GetResult();
        }
        Check(confirmations == 0 && restartStub.Authorizations == issued, "Bad batch reached confirmation.");
        restartModel.DiscardProject = "other, second";
        Check(!restartModel.DiscardSourceCommand.CanExecute(null) && restartModel.AuthorizeSourceUninstallCommand.CanExecute(null),
            "Batch must be restricted to system uninstall.");
        Authorize().GetAwaiter().GetResult();
        Check(confirmations == 2 && issued == restartStub.Authorizations && batches == 0, "Cancelled batch issued codes.");
        acceptLast = true;
        confirmations = 0;
        restartStub.RevokedIds.Clear();
        restartStub.GrantFault = "lost-second";
        Authorize().GetAwaiter().GetResult();
        Check(restartStub.Authorizations == issued + 2 && batches == 0 &&
            restartStub.RevokedIds.SequenceEqual([DockerSubmissionStub.SourceId]) &&
            restartModel.StatusText.Resolve() == vm.Labels.Get("docker.uninstall_uncertain"), "Lost second grant leaked first code.");
        foreach (var fault in new[] { "", "revoke" })
        {
            confirmations = 0;
            issued = restartStub.Authorizations;
            restartStub.RevokedIds.Clear();
            restartStub.GrantFault = fault;
            Authorize().GetAwaiter().GetResult();
            Check(restartStub.Authorizations == issued + 2 && confirmations == 2 &&
                restartStub.RevokedIds.SequenceEqual([DockerSubmissionStub.SourceId, DockerSubmissionStub.SourceFor("second")]) &&
                restartModel.StatusText.Resolve() == vm.Labels.Get(fault == "" ? "docker.uninstall_closed" : "docker.uninstall_uncertain"),
                "A failed revoke suppressed a remaining request or reported success.");
        }
        Check(batches == 2, "Unexpected number of complete batches.");
        Console.WriteLine("PASS Desktop Compose ordered batch, cancel before issue, lost second grant and independent revocations.");
        Console.WriteLine("Compose project review, cancellation, refresh invalidation and independent restarts passed.");
        var actions = new DockerManagerViewModel(client, vm.Labels)
        {
            IsDockerAvailable = true,
            SelectedContainer = new("first", "app", "image", "exited", "ok"),
            SelectedStack = new("first", "running", "", "")
        };
        var confirmation = new TaskCompletionSource<bool>();
        actions.RequestDeletionConfirmationAsync = _ => confirmation.Task;
        actions.RequestContainerConfirmationAsync = (_, _) => confirmation.Task;
        actions.RequestStackConfirmationAsync = (_, _) => confirmation.Task;
        var deleting = actions.DeleteContainerCommand.ExecuteAsync(null);
        Check(!deleting.IsCompleted, "Container deletion waits for confirmation.");
        actions.SelectedContainer = new("replacement", "app", "image", "running", "ok");
        confirmation.SetResult(true);
        deleting.GetAwaiter().GetResult();
        Check(stub.ActionRequests == 0, "Confirmation cannot delete a replacement with the same container name.");
        confirmation = new();
        deleting = actions.DeleteStackCommand.ExecuteAsync(null);
        Check(!deleting.IsCompleted, "Stack deletion waits for confirmation.");
        actions.SelectedStack = new("another", "running", "", "");
        confirmation.SetResult(true);
        deleting.GetAwaiter().GetResult();
        Check(stub.ActionRequests == 0, "Confirmation cannot transfer to another Compose project.");
        actions.SelectedImage = new("short-id", "sample", "stable", "", "");
        Check(!actions.DeleteImageCommand.CanExecute(null), "Short image IDs cannot authorize deletion.");
        var exactId = "sha256:" + new string('a', 64);
        actions.SelectedImage = new(exactId, "sample", "stable", "10MB", "yesterday");
        actions.SelectedNetwork = new("network-id", "default", "bridge", "local");
        actions.SelectedVolume = new("data", "local", "/old");
        stub.Images = [new(exactId, "sample", "edge", "10MB", "today"),
            new(exactId, "sample", "stable", "10MB", "today")];
        stub.Networks = [new("different", "default", "bridge", "local"), new("network-id", "renamed", "bridge", "local")];
        stub.Volumes = [new("data", "local", "/new")];
        stub.Inventory = [new("replacement", "renamed", "image", "exited", "ok")];
        actions.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(ReferenceEquals(actions.SelectedContainer, stub.Inventory[0]) && !actions.ShowEmptyContainers,
            "Refresh selects the current record for the same ID.");
        Check(ReferenceEquals(actions.SelectedImage, stub.Images[1]) && ReferenceEquals(actions.SelectedNetwork, stub.Networks[1])
            && ReferenceEquals(actions.SelectedVolume, stub.Volumes[0]), "Refresh matches the exact image tag, network ID and volume name.");
        var warning = "";
        actions.RequestDeletionConfirmationAsync = message => { warning = message; return Task.FromResult(false); };
        actions.DeleteImageCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(warning.Contains("sample:stable") && warning.Contains(exactId), "Delete names the tag and ID being removed.");
        Check(warning.Contains(stub.ImageProof!.OperationId.ToString()) && stub.ImageApplies == 0, "Image review must precede confirmation.");
        actions.RequestDeletionConfirmationAsync = _ => { actions.SelectedImage = stub.Images[0]; return Task.FromResult(true); };
        actions.DeleteImageCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.ImageApplies == 0, "An alternate tag inherited an approval.");
        actions.SelectedImage = stub.Images[1];
        actions.RequestDeletionConfirmationAsync = _ =>
        {
            actions.SelectedImage = stub.Images[0];
            actions.SelectedImage = stub.Images[1];
            return Task.FromResult(true);
        };
        actions.DeleteImageCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.ImageApplies == 0, "Returning to the original tag must require a fresh review.");
        actions.SelectedImage = stub.Images[1];
        actions.RequestDeletionConfirmationAsync = _ => Task.FromResult(true);
        actions.DeleteImageCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.ImageApplies == 1 && stub.ImageLookups == 1, "A timeout must query the original image operation once.");
        actions.RequestDeletionConfirmationAsync = message => { warning = message; return Task.FromResult(false); };
        Check(!actions.DeleteNetworkCommand.CanExecute(null), "A short network identity cannot authorize deletion.");
        var networkId = new string('a', 64);
        actions.SelectedNetwork = new(networkId, "bridge", "bridge", "local");
        Check(!actions.DeleteNetworkCommand.CanExecute(null), "Built-in networks cannot be deleted.");
        actions.SelectedNetwork = new(networkId, "standalone", "bridge", "local");
        Check(actions.DeleteNetworkCommand.CanExecute(null), "A full standalone identity should be reviewable.");
        actions.DeleteNetworkCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(warning.Contains("standalone") && warning.Contains(networkId) && warning.Contains(stub.NetworkProof!.OperationId.ToString())
            && stub.NetworkApplies == 0, "Network confirmation must identify the exact target and review before cancellation.");
        actions.RequestDeletionConfirmationAsync = _ =>
        {
            actions.SelectedNetwork = new(new string('b', 64), "standalone", "bridge", "local");
            return Task.FromResult(true);
        };
        actions.DeleteNetworkCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.NetworkApplies == 0, "A replacement network inherited an earlier approval.");
        actions.RequestDeletionConfirmationAsync = _ => Task.FromResult(true);
        actions.DeleteNetworkCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.NetworkApplies == 1 && stub.NetworkLookups == 1, "Network timeout must only query the approved operation.");
        actions.RequestDeletionConfirmationAsync = message => { warning = message; return Task.FromResult(false); };
        actions.SelectedNetwork = stub.Networks[1];
        stub.FailInventory = true;
        actions.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(actions.InventoryRefreshFailed && actions.Containers.Count == 1 &&
            !actions.DeleteContainerCommand.CanExecute(null) && !actions.LoadContainerDetailsCommand.CanExecute(null),
            "Stale rows stay visible but cannot be acted on.");
        Check(!actions.DeleteImageCommand.CanExecute(null) && !actions.DeleteNetworkCommand.CanExecute(null)
            && !actions.DeleteVolumeCommand.CanExecute(null) && !actions.LoadNetworkDetailsCommand.CanExecute(null)
            && !actions.LoadVolumeDetailsCommand.CanExecute(null), "Refresh failure disables all stale resource targets.");
        stub.FailInventory = false;
        actions.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!actions.InventoryRefreshFailed && actions.DeleteContainerCommand.CanExecute(null),
            "A successful refresh re-enables actions.");
        var logs = actions.LoadContainerLogsCommand.ExecuteAsync(null);
        actions.SelectedContainer = new("other", "other", "image", "running", "ok");
        actions.SelectedContainer = stub.Inventory[0];
        stub.Logs.SetResult(new(["previous"], false));
        logs.GetAwaiter().GetResult();
        Check(!actions.HasContainerLogs, "Old logs cannot attach after returning to the same container.");
        actions.SelectedContainer = new("other", "other", "image", "running", "ok");
        var stats = actions.LoadContainerStatsCommand.ExecuteAsync(null);
        actions.SelectedContainer = stub.Inventory[0];
        stub.Stats.SetResult(new("other", "10%", "1", "2", "3"));
        stats.GetAwaiter().GetResult();
        Check(!actions.HasContainerStats, "Old metrics cannot attach to a new selection.");
        stub.DenyInventory = true;
        actions.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(actions.InventoryRefreshFailed && !actions.InventoryLoaded && !actions.ShowEmptyContainers &&
            actions.Containers.Count + actions.Images.Count + actions.Networks.Count + actions.Volumes.Count +
            actions.Stacks.Count + actions.AvailableNetworks.Count == 0 && actions.SelectedContainer == null &&
            actions.SelectedImage == null && actions.SelectedVolume == null && actions.SelectedNetwork == null &&
            actions.SelectedStack == null && !actions.StartEngineCommand.CanExecute(null),
            "Authorization denial must retire displayed resources and controls, not present an empty success.");
        stub.DenyInventory = false;
        actions.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(actions.InventoryLoaded && actions.Containers.Count == 1 && actions.SelectedContainer == null,
            "Fresh authorized inventory restored an old selection.");
        Console.WriteLine("PASS desktop Docker denial clears rows and selection, transient failures keep disabled rows.");
        stub.Images = [stub.Images[0]];
        stub.Networks = [];
        stub.Volumes = [];
        stub.Inventory = [];
        actions.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(actions.SelectedContainer is null && actions.ShowEmptyContainers,
            "Successful empty refresh clears selection and shows an empty state.");
        Check(actions.SelectedImage is null && !actions.ShowEmptyImages && actions.SelectedNetwork is null &&
            actions.ShowEmptyNetworks && actions.SelectedVolume is null && actions.ShowEmptyVolumes,
            "Removing one tag never selects another tag of the same image. Empty lists clear stale targets.");
        var pendingHistory = new TaskCompletionSource<IReadOnlyList<DockerStackOperationDto>>();
        stub.History = name => name == "old" ? pendingHistory.Task : Task.FromResult<IReadOnlyList<DockerStackOperationDto>>(
            [new(Guid.NewGuid(), name, DockerStackOperationKind.Deploy, DockerStackOperationState.Succeeded,
                default, null, null, "test", DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow, false, [])]);
        actions.SelectedStack = new("old", "running", "", "");
        Check(actions.LoadingStackDetails && actions.StackServices.Count == 0 && !actions.IsLoading,
            "A pending history read must not publish partial services or block other project selections.");
        var paths = new List<string>();
        actions.TryOpenFileBrowser = path => { paths.Add(path); return paths.Count == 2; };
        Check(!actions.OpenSelectedStackSourceCommand.CanExecute(null), "No folder action without a path.");
        actions.SelectedStack = new("current", "running", "", "/srv/current");
        pendingHistory.SetResult([]);
        Check(!actions.LoadingStackDetails && actions.StackServices.Single().Service == "current" &&
            actions.StackOperations.Count == 1, "Late history must not replace the new project's services or operations.");
        stub.History = _ => Task.FromException<IReadOnlyList<DockerStackOperationDto>>(new IOException("offline"));
        var status = actions.StatusText;
        actions.OpenSelectedStackSourceCommand.Execute(null);
        Check(actions.OpenSourceFailed && actions.StatusText == status, "Folder errors preserve project status.");
        actions.OpenSelectedStackSourceCommand.Execute(null);
        Check(!actions.OpenSourceFailed && paths.SequenceEqual(["/srv/current", "/srv/current"]), "Retry opens the same folder.");
        actions.OpenSelectedStackSourceCommand.Execute(null);
        actions.SelectedStack = new("broken", "running", "", "");
        Check(!actions.OpenSourceFailed, "Switching projects clears the folder error.");
        Check(actions.StackServices.Count == 0 && actions.StackOperations.Count == 0 && actions.StackDetailsFailed &&
            actions.LoadStackServicesCommand.CanExecute(null), "Failed project reads clear previous data and allow retry.");
        stub.History = _ => Task.FromResult<IReadOnlyList<DockerStackOperationDto>>([]);
        actions.LoadStackServicesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!actions.StackDetailsFailed && actions.StackServices.Single().Service == "broken", "Retry updates the current project.");
        actions.SelectedStack = null;
        Check(!actions.ShowStackDetails && actions.StackServices.Count == 0 && actions.StackOperations.Count == 0,
            "Clearing the project hides and clears both tables.");
        Console.WriteLine("Docker submission, deletion target, selection and refresh checks passed.");
    }

    private static void CheckLostTracking(ISystemLanguage language)
    {
        foreach (var mode in new[] { "missing", "offline", "unrelated", "completed" })
        {
            var client = DispatchProxy.Create<IRemoteDockerClient, DockerSubmissionStub>();
            var stub = (DockerSubmissionStub)(object)client;
            var vm = new DockerManagerViewModel(client, DockerLocalization.ForLanguage(language))
                { IsDockerAvailable = true, StackName = "draft", ComposeYaml = "services: {}" };
            var receipt = new DockerStackOperationDto(Guid.NewGuid(), "draft", DockerStackOperationKind.Deploy,
                DockerStackOperationState.Queued, default, null, null, "test", DateTimeOffset.UtcNow, null, null, false, []);
            stub.Pending.SetResult(receipt);
            stub.Progress = mode switch
            {
                "offline" => Task.FromException<DockerStackOperationDto?>(new IOException("private provider error")),
                "unrelated" => Task.FromResult<DockerStackOperationDto?>(receipt with { OperationId = Guid.NewGuid(), State = DockerStackOperationState.Succeeded }),
                "completed" => Task.FromResult<DockerStackOperationDto?>(receipt with { State = DockerStackOperationState.Succeeded }),
                _ => Task.FromResult<DockerStackOperationDto?>(null)
            };
            vm.ValidateStackCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(vm.TryDeployStackAsync().GetAwaiter().GetResult(), "A queued receipt closes the editor.");
            Check(SpinWait.SpinUntil(() =>
            {
                // The full suite runs on Avalonia's dispatcher, where the delayed poll resumes.
                if (Dispatcher.UIThread.CheckAccess()) Dispatcher.UIThread.RunJobs();
                return !vm.IsOperationRunning && !vm.IsLoading;
            }, 5000) &&
                stub.ProgressReads == 1 && stub.Submissions == 1, $"{mode}: polling stops without resubmission.");
            Check(vm.OperationLog.Contains(receipt.OperationId.ToString("D")) &&
                !vm.OperationLog.Contains("private provider error"), $"{mode}: keep the receipt without provider details.");
            var unknown = vm.Labels.Get("docker.stack.tracking_lost");
            if (mode == "completed")
                Check(stub.DiagnosticReads == 1 &&
                    vm.OperationStatus.Resolve() == vm.Labels.Format("docker.stack.succeeded", vm.Labels.Get("docker.stack.deploy"), "draft") &&
                    vm.OperationLog.Contains(vm.Labels.Get("docker.stack.diagnostics_unavailable")),
                    "A diagnostics failure preserves the reported outcome.");
            else
                Check(stub.DiagnosticReads == 0 && vm.OperationStatus.Resolve() == unknown && vm.OperationLog.Contains(unknown) &&
                    !vm.OperationLog.Contains(vm.Labels.Format("docker.operation.finished", unknown)),
                    $"{mode}: an accepted request with no usable progress has no terminal outcome.");
        }
    }

    private static async Task CheckImageArchivesAsync(DockerText text)
    {
        var client = DispatchProxy.Create<IRemoteDockerClient, DockerSubmissionStub>();
        var stub = (DockerSubmissionStub)(object)client;
        var access = true;
        var model = new DockerManagerViewModel(client, text) { IsDockerAvailable = true, ManagementAccess = () => access };
        var layer = new byte[10240];
        var config = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            os = "linux", architecture = "amd64", config = new { Env = new[] { "test-secret" } },
            rootfs = new { type = "layers", diff_ids = new[] { "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(layer)) } }
        });
        using var buffer = new MemoryStream();
        using (var tar = new System.Formats.Tar.TarWriter(buffer, System.Formats.Tar.TarEntryFormat.Ustar, true))
        {
            void Add(string path, byte[] bytes)
            {
                using var input = new MemoryStream(bytes);
                tar.WriteEntry(new System.Formats.Tar.UstarTarEntry(System.Formats.Tar.TarEntryType.RegularFile, path) { DataStream = input });
            }
            Add("settings", config);
            Add("layer", layer);
            Add("manifest.json", """[{"Config":"settings","RepoTags":["ignored:latest"],"Layers":["layer"]}]"""u8.ToArray());
        }
        var bytes = buffer.ToArray();
        var archive = DockerImportArchive.Read(bytes)!;
        var image = new DockerImageDto(archive.ImageId, "demo", "local", "", "");
        model.SelectedImage = image;
        var saved = 0;
        model.SaveArchive = (id, payload, current) =>
        {
            Check(id == image.Id && payload.SequenceEqual(archive.Payload) && current(), "Export payload or selection changed");
            saved++;
            return Task.FromResult(true);
        };
        var export = model.ExportImageCommand.ExecuteAsync(null);
        model.SelectedImage = null;
        model.SelectedImage = image;
        stub.Exported.SetResult(new(image.Id, Convert.ToBase64String(archive.Payload)));
        await export;
        Check(saved == 0, "Stale export survived selection change");
        await model.ExportImageCommand.ExecuteAsync(null);
        Check(saved == 1, "Current canonical archive was not saved");
        model.PickArchive = _ => Task.FromResult<byte[]?>(bytes);
        model.ConfirmArchive = (_, _) => Task.FromResult(false);
        await model.ImportImageCommand.ExecuteAsync(null);
        Check(stub.ImportReview == null, "Cancelled upload disclosed the archive");
        var prompts = new List<string>();
        model.ConfirmArchive = (message, _) => { prompts.Add(message); return Task.FromResult(prompts.Count == 1); };
        await model.ImportImageCommand.ExecuteAsync(null);
        Check(prompts.Count == 2 && prompts.Last().Contains(image.Id) && prompts.Last().Contains(archive.Digest) &&
            !prompts.Last().Contains("test-secret") && stub.ImportWrites == 0, "Review did not bind the archive or exposed secrets");
        model.ConfirmArchive = (message, _) => { if (message.Contains(archive.Digest)) access = false; return Task.FromResult(true); };
        await model.ImportImageCommand.ExecuteAsync(null);
        Check(!access && stub.ImportWrites == 0, "Revocation during confirmation did not stop import");
        access = true;
        model.ConfirmArchive = (_, _) => Task.FromResult(true);
        await model.ImportImageCommand.ExecuteAsync(null);
        Check(stub.ImportWrites == 1 && stub.ImportReads == 1 && !model.IsLoading,
            "Lost import response must trigger one lookup without a second load");
        using var context = new MemoryStream();
        using (var tar = new System.Formats.Tar.TarWriter(context, System.Formats.Tar.TarEntryFormat.Ustar, true))
            tar.WriteEntry(new System.Formats.Tar.UstarTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "Dockerfile")
            { DataStream = new MemoryStream("FROM scratch AS build\nRUN echo test-secret\nFROM scratch\nCOPY --from=build /demo /demo\n"u8.ToArray()) });
        model.IsDockerAvailable = true;
        model.PickArchive = _ => Task.FromResult<byte[]?>(context.ToArray());
        model.ConfirmArchive = (_, _) => Task.FromResult(false);
        await model.BuildImageCommand.ExecuteAsync(null);
        Check(stub.BuildReview == null, "Build context was disclosed before consent.");
        prompts.Clear();
        model.ConfirmArchive = (message, _) => { prompts.Add(message); return Task.FromResult(prompts.Count == 1); };
        await model.BuildImageCommand.ExecuteAsync(null);
        Check(prompts.Count == 2 && prompts.Last().Contains(stub.BuildReview!.Change.Reference) &&
            prompts.Last().Contains("[0] scratch") && prompts.Last().Contains("[1] scratch") &&
            prompts.Last().Contains(text.Get("docker.build.run")) && !prompts.Last().Contains("test-secret") &&
            stub.BuildWrites == 0, "Build confirmation missed the target, command warning or cancellation.");
        model.ConfirmArchive = (_, _) => Task.FromResult(true);
        await model.BuildImageCommand.ExecuteAsync(null);
        Check(stub.BuildWrites == 1 && stub.BuildReads == 1 && !model.IsLoading,
            "Lost build response must trigger one lookup without building twice.");
        Console.WriteLine("PASS build upload consent, target, RUN warning, cancellation and original receipt.");
        Console.WriteLine("PASS archive selection, upload consent, redacted review, revocation and receipt recovery");
    }

    private static void CheckResolution(DockerText text)
    {
        var client = DispatchProxy.Create<IRemoteDockerClient, DockerSubmissionStub>();
        var stub = (DockerSubmissionStub)(object)client;
        var access = true;
        var vm = new DockerManagerViewModel(client, text) { ManagementAccess = () => access };
        void Load() => vm.ListPendingResolutionsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        void Review() => vm.ReviewResolutionCommand.ExecuteAsync(stub.ResolutionTarget).GetAwaiter().GetResult();
        Load();
        Check(vm.PendingResolutions.Single() == stub.ResolutionTarget, "ResolutionTarget operation is visible on request.");
        var dialogs = 0;
        vm.RequestResolutionConfirmationAsync = (message, _) =>
        {
            dialogs++;
            return Task.FromResult(false);
        };
        stub.Mismatch = true;
        Review();
        Check(dialogs == 0 && stub.Acceptances == 0, "Another operation cannot be accepted.");
        stub.Mismatch = false;
        Review();
        Check(dialogs == 1 && stub.Acceptances == 0, "Cancellation keeps the reservation.");
        vm.RequestResolutionConfirmationAsync = (_, _) => { access = false; return Task.FromResult(true); };
        Review();
        Check(vm.PendingResolutions.Count == 0 && stub.Acceptances == 0, "Revocation discards the review.");
        access = true;
        Load();
        string shown = "";
        vm.RequestResolutionConfirmationAsync = (message, _) => { shown = message; return Task.FromResult(true); };
        Review();
        Check(shown.Contains(text.Get("docker.resolution.diverged")) && shown.Contains(stub.ResolutionTarget.OperationId.ToString()) && shown.Contains("renamed") && shown.Contains("running") &&
              stub.Acceptances == 1 && stub.ContainerLookups.SequenceEqual([stub.ResolutionTarget.OperationId]) &&
              stub.ContainerWrites.Count == 0 && vm.PendingResolutions.Count == 0 &&
              vm.ResolutionStatus.Resolve().Contains(stub.ResolutionTarget.OperationId.ToString()),
              "Lost response queries the original operation once without another Engine command.");
    }

    private static void CheckContainerReview(DockerText text)
    {
        var client = DispatchProxy.Create<IRemoteDockerClient, DockerSubmissionStub>();
        var stub = (DockerSubmissionStub)(object)client;
        var container = new DockerContainerDto(new string('a', 64), "web", "sample", "running", "up");
        stub.Inventory = [container];
        var vm = new DockerManagerViewModel(client, text) { IsDockerAvailable = true, SelectedContainer = container };
        Check(!vm.StartContainerCommand.CanExecute(null) && vm.PauseContainerCommand.CanExecute(null) &&
            !vm.UnpauseContainerCommand.CanExecute(null), "Running container exposes pause but not start or resume.");
        vm.StopContainerCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.ActionRequests == 0, "Missing confirmation cannot stop a container.");
        var decision = new TaskCompletionSource<bool>();
        var reviews = new List<(string Message, string Action)>();
        vm.RequestContainerConfirmationAsync = (message, action) => { reviews.Add((message, action)); return decision.Task; };
        var stop = vm.StopContainerCommand.ExecuteAsync(null);
        Check(!vm.RestartContainerCommand.CanExecute(null) && !vm.DeleteContainerCommand.CanExecute(null) &&
            reviews.Single().Message.Contains(container.Id) && reviews.Single().Message.Contains(container.Names) &&
            reviews.Single().Action == text.Get("docker.action.stop"), "Stop identifies the exact target and excludes competing changes.");
        vm.SelectedContainer = null;
        vm.SelectedContainer = container;
        decision.SetResult(true);
        stop.GetAwaiter().GetResult();
        Check(stub.ActionRequests == 0, "Returning to the original row cannot revive a review.");
        decision = new();
        Check(!vm.DeleteContainerCommand.CanExecute(null), "Running containers must stop before non-forced deletion.");
        vm.SelectedContainer = container with { State = "exited" };
        var deleting = vm.DeleteContainerCommand.ExecuteAsync(null);
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        decision.SetResult(true);
        deleting.GetAwaiter().GetResult();
        Check(stub.ActionRequests == 0 && reviews.Last().Action == text.Get("common.delete") &&
            reviews.Last().Message.Contains(container.Id), "Inventory refresh invalidates deletion even for the same ID.");
        decision = new();
        var pause = vm.PauseContainerCommand.ExecuteAsync(null);
        decision.SetResult(false);
        pause.GetAwaiter().GetResult();
        Check(stub.ActionRequests == 0 && reviews.Last().Action == text.Get("docker.action.pause"), "Cancelling pause sends nothing.");
        decision = new();
        decision.SetResult(true);
        stub.InterruptedContainerPhase = "reconcile";
        vm.RestartContainerCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.ContainerLookups.Count == 1 && stub.ContainerLookups.Single() == stub.LastContainerOperation,
            "A pending reply must only query the original operation.");
        Check(stub.ContainerWrites.Single() == (container.Id, "restart", true) &&
            reviews.Last().Action == text.Get("docker.action.restart"), "Confirmed restart submits the reviewed target once.");
        vm.SelectedContainer = container with { State = "paused" };
        Check(!vm.PauseContainerCommand.CanExecute(null) && vm.UnpauseContainerCommand.CanExecute(null), "Paused containers can resume.");
        stub.InterruptedContainerPhase = "unavailable";
        vm.UnpauseContainerCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.ContainerLookups.Count == 2 && stub.ContainerLookups.Last() == stub.LastContainerOperation,
            "A terminal storage error must not cause a second mutation.");
        stub.InterruptedContainerPhase = null;
        vm.SelectedContainer = container with { State = "exited" };
        Check(!vm.StopContainerCommand.CanExecute(null) && vm.StartContainerCommand.CanExecute(null), "Stopped containers can start.");
        vm.StartContainerCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.ContainerLookups.Count == 2 && reviews.Count == 6 && stub.ContainerWrites.Skip(1).SequenceEqual([(container.Id, "unpause", true), (container.Id, "start", true)]),
            "Resume and start each require a separate review.");
        Console.WriteLine("Docker container actions, exact targets, cancellation and refresh invalidation passed.");
    }

    private static void CheckEngineReview(DockerText text)
    {
        var client = DispatchProxy.Create<IRemoteDockerClient, DockerSubmissionStub>();
        var stub = (DockerSubmissionStub)(object)client;
        var manage = true;
        var model = new DockerManagerViewModel(client, text) { ManagementAccess = () => manage };
        Check(!model.StartEngineCommand.CanExecute(null), "Unknown initial status must not enable start.");
        model.StartAsync().GetAwaiter().GetResult();
        stub.StatusReads = 0;
        model.StopEngineCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.EngineWrites.Count == 0 && model.EngineActionText.Resolve() == text.Get("docker.engine.problem.confirmation_required"),
            "Missing engine confirmation must not authorize a stop.");
        var decision = new TaskCompletionSource<bool>();
        var reviews = new List<(string, string)>();
        model.RequestEngineConfirmationAsync = (message, action) => { reviews.Add((message, action)); return decision.Task; };
        var stop = model.StopEngineCommand.ExecuteAsync(null);
        Check(!model.RestartEngineCommand.CanExecute(null) && !model.StartEngineCommand.CanExecute(null) &&
            reviews.Single() == (text.Get("docker.engine.confirm.stop"), text.Get("docker.engine.stop")),
            "A stop names the action and blocks concurrent engine commands.");
        model.RestartEngineCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        decision.SetResult(false);
        stop.GetAwaiter().GetResult();
        Check(reviews.Count == 1 && stub.EngineWrites.Count == 0 && stub.StatusReads == 0 && model.RestartEngineCommand.CanExecute(null),
            "Cancellation restores controls without a write or refresh.");
        decision = new();
        var stale = model.RestartEngineCommand.ExecuteAsync(null);
        model.IsDockerAvailable = false;
        decision.SetResult(true);
        stale.GetAwaiter().GetResult();
        Check(stub.EngineWrites.Count == 0, "A stopped engine cannot consume a stale restart.");
        model.IsDockerAvailable = true;
        var verification = new TaskCompletionSource<DockerStatusDto>();
        stub.AfterEngineAction = () => stub.StatusCheck = verification;
        var restart = model.RestartEngineCommand.ExecuteAsync(null);
        Check(reviews.Last() == (text.Get("docker.engine.confirm.restart"), text.Get("docker.engine.restart")) &&
            stub.EngineWrites.SequenceEqual([(DockerEngineAction.Restart, true)]) && stub.StatusReads == 2 &&
            !model.StopEngineCommand.CanExecute(null), "Restart stays exclusive through status verification.");
        verification.SetResult(new(true, "", "test", "test", "test"));
        restart.GetAwaiter().GetResult();
        stub.AfterEngineAction = null;
        stub.FailInventory = true;
        stub.StatusCheck = null;
        Check(model.EngineActionText.Resolve() == text.Get("docker.engine.status.completed"), "A matching restart was not verified.");
        model.StopEngineCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.EngineWrites.Count == 2 && stub.EngineWrites.Last() == (DockerEngineAction.Stop, true) &&
            model.InventoryRefreshFailed && model.StartEngineCommand.CanExecute(null) && !model.StopEngineCommand.CanExecute(null),
            "A stopped engine can be started even when its inventory is unavailable.");
        stub.FailInventory = false;
        Check(model.EngineActionText.Resolve() == text.Get("docker.engine.status.completed"), "A matching stop was not verified.");
        model.StartEngineCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.EngineWrites.Count == 3 && stub.EngineWrites.Last().Action == DockerEngineAction.Start &&
            reviews.Count == 4 && !model.StartEngineCommand.CanExecute(null) && model.StopEngineCommand.CanExecute(null),
            "Start needs no interruption review and follows the refreshed engine status.");
        stub.FailInventory = true;
        model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(model.InventoryRefreshFailed && !model.EngineStatusFailed && model.StopEngineCommand.CanExecute(null),
            "A list failure must not hide a verified engine.");
        stub.StatusCheck = new();
        stub.StatusCheck.SetException(new IOException("status unavailable"));
        model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(model.EngineStatusFailed && model.StatusText.Resolve().Contains("status unavailable") &&
            !model.StartEngineCommand.CanExecute(null) && !model.StopEngineCommand.CanExecute(null) &&
            !model.RestartEngineCommand.CanExecute(null), "Unknown status cannot authorize engine actions.");
        stub.StatusCheck = null;
        stub.FailInventory = false;
        model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!model.EngineStatusFailed && model.RestartEngineCommand.CanExecute(null), "Refresh restores engine commands.");
        decision = new();
        var pending = model.RestartEngineCommand.ExecuteAsync(null);
        model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        decision.SetResult(true);
        pending.GetAwaiter().GetResult();
        Check(stub.EngineWrites.Count == 3, "Even a same-value refresh invalidates the open confirmation.");
        decision = new();
        pending = model.StopEngineCommand.ExecuteAsync(null);
        manage = false;
        decision.SetResult(true);
        pending.GetAwaiter().GetResult();
        Check(stub.EngineWrites.Count == 3, "A revoked management grant cannot consume an open confirmation.");
        manage = true;
        stub.StatusCheck = new();
        pending = model.StopEngineCommand.ExecuteAsync(null);
        stub.StatusCheck.SetResult(new(true, "", "replacement", "test", "test"));
        pending.GetAwaiter().GetResult();
        Check(stub.EngineWrites.Count == 3 && model.EngineActionText.Resolve() == text.Get("docker.engine.status.changed"),
            "A changed version must not receive the reviewed command.");
        stub.StatusCheck = null;
        model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        stub.AfterEngineAction = () => stub.EngineAvailable = true;
        model.StopEngineCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.EngineWrites.Count == 4 && model.EngineActionText.Resolve() == text.Get("docker.engine.status.unverified"),
            "A successful stop followed by a reachable engine must not be reported as completed.");
        stub.StatusCheck = new();
        stub.StatusCheck.SetResult(new(false, "docker.permission_denied", null, null, null));
        model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!model.StartEngineCommand.CanExecute(null), "A permission failure is not a stopped engine.");
        Console.WriteLine("Docker engine confirmation, cancellation, exclusion and status verification passed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

public class DockerSubmissionStub : DispatchProxy
{
    public static readonly string SourceId = SourceFor("other");
    public static string SourceFor(string name) => "cps-" + Convert.ToHexStringLower(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name)))[..32] + "-" + new string('b', 64);
    public int Authorizations, Revocations;
    public List<string> RevokedIds = [];
    public bool Invalidated;
    public string GrantFault = "";
    public TaskCompletionSource<DockerStackOperationDto> Pending = new();
    public DockerStackDeployRequest? Request;
    public string? DeploymentKey;
    public Func<string, DockerStackOperationDto?> Lookup = _ => null;
    public TaskCompletionSource<DockerStackPreviewDto>? PendingPreview;
    public Task<DockerStackOperationDto?>? Progress;
    public bool EmptyServices;
    public int ProgressReads;
    public int DiagnosticReads;
    public int Submissions;
    public int ActionRequests;
    public IReadOnlyList<DockerStackDto> Stacks = [];
    public List<bool> StackConfirmations = [];
    public DockerResolutionTarget ResolutionTarget = new("container", Guid.NewGuid());
    public bool Mismatch;
    public int Acceptances;
    public List<Guid> ContainerLookups = [];
    public Guid LastContainerOperation;
    public string? InterruptedContainerPhase;
    public List<(string Id, string Action, bool Confirmed)> ContainerWrites = [];
    public Func<string, DockerStackOperationKind, string, Task<DockerStackOperationDto>>? StackAction;
    public TaskCompletionSource<DockerProxyStatusDto> Proxy = new();
    public int ProxyReads;
    public TaskCompletionSource<DockerStatusDto>? StatusCheck;
    public int StatusReads;
    public TaskCompletionSource<DockerOperationResult> ResourceResult = new();
    public List<object> ResourceRequests = [];
    public List<string> Inspected = [];
    public IReadOnlyList<DockerContainerDto> Inventory = [];
    public IReadOnlyList<DockerImageDto> Images = [];
    public int ImageApplies, ImageLookups;
    public DockerChangeReview<DockerImageRemoval>? ImageProof;
    public int NetworkApplies, NetworkLookups;
    public DockerChangeReview<DockerNetworkRemoval>? NetworkProof;
    public IReadOnlyList<DockerNetworkDto> Networks = [];
    public IReadOnlyList<DockerVolumeDto> Volumes = [];
    public Func<string, Task<IReadOnlyList<DockerStackOperationDto>>> History =
        _ => Task.FromResult<IReadOnlyList<DockerStackOperationDto>>([]);
    public bool FailInventory;
    public bool DenyInventory;
    public bool EngineAvailable = true;
    public Action? AfterEngineAction;
    private DockerStatusDto Status() => new(EngineAvailable, EngineAvailable ? "" : "docker.unavailable", "test", "test", "test");
    public List<(DockerEngineAction Action, bool Confirmed)> EngineWrites = [];
    public TaskCompletionSource<DockerContainerLogsDto?> Logs = new();
    public TaskCompletionSource<DockerContainerStatsDto?> Stats = new();
    public TaskCompletionSource<DockerOperationResult> CreateResult = new();
    public List<DockerContainerCreateRequest> Created = [];
    private DockerContainerCreationReview? creation;
    private async Task<DockerChangeReceipt> FinishCreationAsync(DockerChangeCommit<DockerContainerCreateRequest> commit)
    {
        if (!commit.Confirmed || creation?.Bind(commit.Review.Change) != commit.Review) throw new InvalidOperationException();
        Created.Add(commit.Review.Change);
        var result = await CreateResult.Task;
        return new(commit.Review.OperationId, result.Success ? "verified" : "refused", result.Success, result.ProblemCode);
    }
    public TaskCompletionSource<DockerOperationResult> RenameResult = new();
    public List<(string Id, string Name)> Renames = [];

    private async Task<DockerChangeReceipt> FinishRenameAsync(Guid id)
    {
        var result = await RenameResult.Task;
        return new(id, result.Success ? "verified" : "refused", result.Success, result.ProblemCode);
    }
    private async Task<DockerChangeReceipt> FinishNetworkCreationAsync(DockerChangeCommit<DockerNetworkCreateRequest> commit)
    {
        if (!commit.Confirmed || commit.Review != CreationProof) throw new InvalidOperationException("Unapproved creation.");
        ResourceRequests.Add(commit.Review.Change);
        var result = await ResourceResult.Task;
        return new(commit.Review.OperationId, result.Success ? "verified" : "refused", result.Success, result.ProblemCode);
    }
    public DockerChangeReview<DockerNetworkCreateRequest>? CreationProof;
    private async Task<DockerChangeReceipt> FinishVolumeAsync(DockerChangeCommit<DockerVolumeChange> commit)
    {
        if (!commit.Confirmed || commit.Review != VolumeProof) throw new InvalidOperationException("Unapproved creation.");
        ResourceRequests.Add(commit.Review.Change);
        var result = await ResourceResult.Task;
        return new(commit.Review.OperationId, result.Success ? "verified" : "refused", result.Success, result.ProblemCode);
    }
    public DockerChangeReview<DockerVolumeChange>? VolumeProof;
    private async Task<DockerChangeReceipt> FinishImagePullAsync(DockerChangeCommit<DockerImageOperationRequest> commit)
    {
        if (!commit.Confirmed || commit.Review != ImagePullProof) throw new InvalidOperationException("Unapproved pull.");
        ResourceRequests.Add(commit.Review.Change);
        var result = await ResourceResult.Task;
        return new(commit.Review.OperationId, result.Success ? "verified" : "refused", result.Success, result.ProblemCode);
    }
    public TaskCompletionSource<DockerImageImport> Exported = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public DockerChangeReview<DockerImageImport>? ImportReview;
    public DockerChangeReview<DockerImageBuild>? BuildReview;
    public int BuildWrites, BuildReads;
    public int ImportWrites, ImportReads;
    public int PullLookups;
    public DockerChangeReview<DockerImageOperationRequest>? ImagePullProof;
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == "ReviewNetworkCreationAsync")
            return Task.FromResult(CreationProof = new DockerChangeReview<DockerNetworkCreateRequest>(
                Guid.NewGuid(), (DockerNetworkCreateRequest)args![0]!, new string('B', 64),
                DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), new string('C', 64)));
        if (method.Name == "ApplyNetworkCreationAsync")
            return FinishNetworkCreationAsync((DockerChangeCommit<DockerNetworkCreateRequest>)args![0]!);
        if (method.Name == "ReviewVolumeAsync")
            return Task.FromResult(VolumeProof = new DockerChangeReview<DockerVolumeChange>(
                Guid.NewGuid(), (DockerVolumeChange)args![0]!, new string('B', 64),
                DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), new string('C', 64)));
        if (method.Name == "ApplyVolumeAsync")
            return FinishVolumeAsync((DockerChangeCommit<DockerVolumeChange>)args![0]!);
        if (method.Name == "ListStacksAsync") return Task.FromResult(Stacks);
        if (method.Name == "ReviewSourceUninstallAsync")
        {
            var expiry = DateTimeOffset.UtcNow.AddSeconds(GrantFault == "long" ? 310 : 302).ToUnixTimeSeconds();
            var name = (string)args![0]!;
            return Task.FromResult(new DockerSourceUninstallReview(name, "uplan-" + SourceFor(name)[4..36],
                new string('A', 64), expiry + "." + new string('B', 64), DateTimeOffset.FromUnixTimeSeconds(expiry)));
        }
        if (method.Name == "AuthorizeSourceUninstallAsync")
        {
            Authorizations++;
            var request = (DockerSourceUninstallRequest)args![1]!;
            var name = (string)args[0]!;
            if (name != request.Review.ProjectName || !request.Confirmed || GrantFault == "lost" ||
                GrantFault == "lost-second" && name == "second") throw new IOException(SourceId);
            return Task.FromResult(new DockerSourceUninstallAuthorization(GrantFault == "plan" ? "" : request.Review.PlanId,
                name, GrantFault == "project" ? "cps-" + new string('0', 32) + SourceId[36..] : SourceFor(name),
                GrantFault == "expired" ? DateTimeOffset.UtcNow.AddSeconds(-1) : request.Review.ExpiresAt));
        }
        if (method.Name == "RevokeSourceUninstallAsync")
        {
            Revocations++;
            var id = (string)args![0]!;
            RevokedIds.Add(id);
            if (id == SourceId && GrantFault == "revoke") throw new IOException(SourceId);
            return Task.CompletedTask;
        }
        if (method.Name == "ReviewStackActionAsync")
        {
            var kind = (DockerStackOperationKind)args![1]!;
            var discard = kind == DockerStackOperationKind.Discard;
            return Task.FromResult(new DockerStackActionReview((string)args[0]!,
                DockerStackActionRoutes.Segment(kind), new string('A', 64), discard ? 0 : 2, discard ? 0 : 1, 0, new string('B', 75)));
        }
        if (method.Name == "ApplyStackActionAsync" && StackAction != null)
        {
            StackConfirmations.Add(((DockerStackActionRequest)args![2]!).Confirmed);
            return StackAction((string)args[0]!, (DockerStackOperationKind)args[1]!, (string)args[3]!);
        }
        if (method.Name == "ReviewImageRemovalAsync")
            return Task.FromResult(ImageProof = new DockerChangeReview<DockerImageRemoval>(
                Guid.NewGuid(), (DockerImageRemoval)args![0]!, new string('B', 64),
                DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), new string('C', 64)));
        if (method.Name == "ApplyImageRemovalAsync")
        {
            ImageApplies++;
            var commit = (DockerChangeCommit<DockerImageRemoval>)args![0]!;
            if (!commit.Confirmed || commit.Review != ImageProof) throw new InvalidOperationException("Image approval changed.");
            throw new TimeoutException();
        }
        if (method.Name == "GetImageOperationAsync")
        {
            ImageLookups++;
            var id = (Guid)args![0]!;
            if (id != ImageProof?.OperationId) throw new InvalidOperationException("Image lookup changed.");
            return Task.FromResult(new DockerChangeReceipt(id, "verified", true, ""));
        }
        if (method.Name == "ReviewNetworkRemovalAsync")
            return Task.FromResult(NetworkProof = new DockerChangeReview<DockerNetworkRemoval>(
                Guid.NewGuid(), (DockerNetworkRemoval)args![0]!, new string('B', 64),
                DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), new string('C', 64)));
        if (method.Name == "ApplyNetworkRemovalAsync")
        {
            NetworkApplies++;
            var commit = (DockerChangeCommit<DockerNetworkRemoval>)args![0]!;
            if (!commit.Confirmed || commit.Review != NetworkProof) throw new InvalidOperationException("Network approval changed.");
            throw new TimeoutException();
        }
        if (method.Name == "GetNetworkOperationAsync")
        {
            NetworkLookups++;
            var id = (Guid)args![0]!;
            if (id != NetworkProof?.OperationId) throw new InvalidOperationException("Network lookup changed.");
            return Task.FromResult(new DockerChangeReceipt(id, "verified", true, ""));
        }
        if (method.Name == "ListPendingResolutionsAsync")
            return Task.FromResult<IReadOnlyList<DockerResolutionTarget>>([ResolutionTarget]);
        if (method.Name == "ReviewResolutionAsync")
            return Task.FromResult(new DockerChangeReview<DockerResolution>(ResolutionTarget.OperationId,
                new(Mismatch ? ResolutionTarget with { Resource = "network" } : ResolutionTarget, "rename", "abc", "running", "abc", "renamed",
                    new string('1', 64), new string('2', 64), "diverged"), new string('3', 64),
                DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), new string('4', 64)));
        if (method.Name == "ApplyResolutionAsync")
        {
            var commit = (DockerChangeCommit<DockerResolution>)args![0]!;
            if (!commit.Confirmed || commit.Review.Change.Target != ResolutionTarget) throw new InvalidOperationException();
            Acceptances++;
            throw new IOException("Dropped response");
        }
        if (method.Name == "ReviewContainerChangeAsync")
            return Task.FromResult(new DockerChangeReview<DockerContainerChange>(Guid.NewGuid(), (DockerContainerChange)args![0]!,
                new string('A', 64), DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), new string('B', 64)));
        if (method.Name == "GetContainerOperationAsync")
        {
            var id = (Guid)args![0]!;
            ContainerLookups.Add(id);
            if (id == ResolutionTarget.OperationId)
                return Task.FromResult(new DockerChangeReceipt(id, "resolved", false, "docker.current_state_accepted"));
            return Task.FromResult(new DockerChangeReceipt(id, "verified", true, ""));
        }
        if (method.Name == "ApplyContainerChangeAsync")
        {
            var commit = (DockerChangeCommit<DockerContainerChange>)args![0]!;
            var change = commit.Review.Change;
            if (change.Action == "rename")
            {
                Renames.Add((change.ContainerId, change.NewName!));
                return FinishRenameAsync(commit.Review.OperationId);
            }
            ActionRequests++;
            ContainerWrites.Add((change.ContainerId, change.Action, commit.Confirmed));
            LastContainerOperation = commit.Review.OperationId;
            if (InterruptedContainerPhase == "unavailable")
                throw new DockerStackRequestException("docker.operation_unavailable");
            if (InterruptedContainerPhase == "reconcile")
                return Task.FromResult(new DockerChangeReceipt(LastContainerOperation, "reconcile", false, "docker.operation_unavailable"));
            return Task.FromResult(new DockerChangeReceipt(commit.Review.OperationId, "verified", true, ""));
        }
        if (method.Name == "ApplyStackActionAsync")
        {
            ActionRequests++;
            throw new InvalidOperationException("Unexpected Docker action.");
        }
        if (method.Name == "GetProxyStatusAsync")
        {
            ProxyReads++;
            return Proxy.Task;
        }
        if (method.Name == "ListStackServicesAsync")
            return Task.FromResult<IReadOnlyList<DockerStackServiceDto>>(EmptyServices ? [] : [new((string)args![0]!, "app", "image", "running", "ok")]);
        if (method.Name == "GetStackOperationByRequestAsync") return Task.FromResult(Lookup((string)args![0]!));
        if (method.Name == "ListStackOperationsAsync") return History((string)args![0]!);
        if (method.Name == "GetNetworkAsync")
        {
            Inspected.Add((string)args![0]!);
            return Task.FromResult<DockerNetworkDetailsDto?>(null);
        }
        if (method.Name == "GetVolumeAsync")
        {
            Inspected.Add((string)args![0]!);
            return Task.FromResult<DockerVolumeDetailsDto?>(null);
        }
        if (method.Name == "GetCatalogAsync")
            return DenyInventory ? Task.FromException<DockerResourceCatalog>(new UnauthorizedAccessException()) :
                FailInventory ? Task.FromException<DockerResourceCatalog>(new IOException("offline")) :
                Task.FromResult(new DockerResourceCatalog(Inventory, Images, Networks, Volumes));
        if (method.Name == "GetContainerAsync")
        {
            Inspected.Add((string)args![0]!);
            return Task.FromResult<DockerContainerDetailsDto?>(null);
        }
        if (method.Name == "GetContainerLogsAsync") return Logs.Task;
        if (method.Name == "GetContainerStatsAsync") return Stats.Task;
        if (method.Name == "ExportImageAsync") return Exported.Task;
        if (method.Name == "ReviewImageBuildAsync")
        {
            var change = (DockerImageBuild)args![0]!;
            var archive = DockerBuildContext.Read(Convert.FromBase64String(change.ContentBase64))!;
            var review = new DockerImageBuildReview(Guid.NewGuid(), archive.Digest, change.Reference, archive.StageBases, archive.FileCount, archive.RunsCommands,
                new string('B', 64), DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), new string('C', 64));
            BuildReview = review.Bind(change);
            return Task.FromResult(review);
        }
        if (method.Name == "ApplyImageBuildAsync")
        {
            var commit = (DockerChangeCommit<DockerImageBuild>)args![0]!;
            if (!commit.Confirmed || commit.Review != BuildReview) throw new InvalidOperationException("Archive request changed");
            BuildWrites++;
            throw new TimeoutException();
        }
        if (method.Name == "GetImageBuildOperationAsync")
        {
            if ((Guid)args![0]! != BuildReview!.OperationId) throw new InvalidOperationException("Archive lookup changed");
            BuildReads++;
            return Task.FromResult(new DockerChangeReceipt(BuildReview.OperationId, "verified", true, ""));
        }
        if (method.Name == "ReviewImageImportAsync")
        {
            var change = (DockerImageImport)args![0]!;
            var archive = DockerImportArchive.Read(change.ImageId, change.ContentBase64)!;
            var review = new DockerImageImportReview(Guid.NewGuid(), archive.ImageId, archive.Digest, archive.LayerCount,
                new string('B', 64), DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), new string('C', 64));
            ImportReview = review.Bind(change);
            return Task.FromResult(review);
        }
        if (method.Name == "ApplyImageImportAsync")
        {
            var commit = (DockerChangeCommit<DockerImageImport>)args![0]!;
            if (!commit.Confirmed || commit.Review != ImportReview) throw new InvalidOperationException("Archive request changed");
            ImportWrites++;
            throw new TimeoutException();
        }
        if (method.Name == "GetImageImportOperationAsync")
        {
            if ((Guid)args![0]! != ImportReview!.OperationId) throw new InvalidOperationException("Archive lookup changed");
            ImportReads++;
            return Task.FromResult(new DockerChangeReceipt(ImportReview.OperationId, "verified", true, ""));
        }
        if (method.Name == "ReviewImagePullAsync")
            return Task.FromResult(ImagePullProof = new DockerChangeReview<DockerImageOperationRequest>(
                Guid.NewGuid(), (DockerImageOperationRequest)args![0]!, new string('B', 64),
                DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), new string('C', 64)));
        if (method.Name == "GetImagePullOperationAsync")
        {
            if ((Guid)args![0]! != ImagePullProof!.OperationId) throw new InvalidOperationException("Unexpected pull ID.");
            PullLookups++;
            return Task.FromResult(new DockerChangeReceipt(ImagePullProof.OperationId, "verified", true, ""));
        }
        if (method.Name == "ApplyImagePullAsync")
            return FinishImagePullAsync((DockerChangeCommit<DockerImageOperationRequest>)args![0]!);
        if (method.Name == "ReviewContainerCreationAsync")
            return Task.FromResult(creation = new DockerContainerCreationReview(Guid.NewGuid(), "sha256:" + new string('a', 64),
                new string('b', 64), new string('B', 64), DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), new string('C', 64)));
        if (method.Name == "ApplyContainerCreationAsync")
            return FinishCreationAsync((DockerChangeCommit<DockerContainerCreateRequest>)args![0]!);
        if (method.Name == "GetStackOperationAsync" && Progress is not null)
        {
            ProgressReads++;
            return Progress;
        }
        if (method.Name == "GetStackOperationDiagnosticsAsync" && Progress is not null)
        {
            DiagnosticReads++;
            return Task.FromException<DockerStackOperationDiagnosticsDto?>(new IOException("private provider error"));
        }
        if (method.Name == "PreviewStackAsync")
        {
            if (PendingPreview is not null) return PendingPreview.Task;
            var definition = (DockerStackDefinitionDto)args![0]!;
            return Task.FromResult(new DockerStackPreviewDto(definition.Name, new string('a', 64), [], [], []));
        }
        if (method.Name == "DeployStackAsync")
        {
            Request = (DockerStackDeployRequest)args![0]!;
            DeploymentKey = (string)args[1]!;
            Submissions++;
            return Pending.Task;
        }
        if (method.Name == "ReviewEngineChangeAsync")
            return Task.FromResult(new DockerChangeReview<DockerEngineChange>(Guid.NewGuid(), (DockerEngineChange)args![0]!,
                new string('a', 64), DateTimeOffset.UtcNow.AddMinutes(3).ToUnixTimeSeconds(), new string('B', 64)));
        if (method.Name == "ApplyEngineChangeAsync")
        {
            var command = (DockerChangeCommit<DockerEngineChange>)args![0]!;
            if (!DockerEngineActionRoutes.TryParse(command.Review.Change.Action, out var engineAction) ||
                command.Review.Change.StopActivationSocket != (engineAction == DockerEngineAction.Stop))
                throw new InvalidOperationException();
            EngineWrites.Add((engineAction, command.Confirmed));
            EngineAvailable = EngineWrites.Last().Action != DockerEngineAction.Stop;
            AfterEngineAction?.Invoke();
            return Task.FromResult(new DockerChangeReceipt(command.Review.OperationId, "verified", true, ""));
        }
        if (method.Name == "GetStatusAsync")
        {
            StatusReads++;
            return StatusCheck?.Task ?? Task.FromResult(Status());
        }
        var type = method.ReturnType.GetGenericArguments().Single();
        object? value = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
            ? Array.CreateInstance(type.GetGenericArguments()[0], 0) : null;
        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(type).Invoke(null, [value]);
    }
}
