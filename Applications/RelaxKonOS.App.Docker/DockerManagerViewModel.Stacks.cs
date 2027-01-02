using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.App.Docker;

public sealed partial class DockerManagerViewModel
{
    [RelayCommand] private Task ValidateStackAsync() => PreviewStackAsync();

    /// <summary>
    /// Parses the definition with the server's Compose parser and reports what it would run. Nothing is
    /// applied, so the operator reviews the same document that a deployment will later carry.
    /// </summary>
    private async Task PreviewStackAsync()
    {
        if (IsLoading || !HasStackInput) return;
        var revision = _draftRevision;
        _approvedDraft = null;
        NotifyReviewChanged();
        SetStackPreview(default);
        if (!await EnsureDockerAvailableAsync())
        {
            SetStackPreview(StatusText);
            return;
        }
        IsLoading = true;
        try
        {
            var preview = await resources.PreviewStackAsync(new DockerStackDefinitionDto(StackName.Trim(), ComposeYaml));
            if (revision != _draftRevision) return;
            if (preview.ProjectName != StackName.Trim() || preview.DefinitionVersion is not { Length: >= 12 })
                throw new InvalidDataException();
            _approvedDraft = preview;
            NotifyReviewChanged();
            SetStackPreview(new DockerLabel(() => FormatPreview(preview)));
            StatusText = text.Ref("docker.stack.preview_succeeded", preview.ProjectName, preview.Services.Count, preview.Volumes.Count, preview.Networks.Count);
        }
        catch (Exception exception)
        {
            if (revision != _draftRevision) return;
            StatusText = exception is DockerStackRequestException refusal
                ? StackFailure("docker.stack.validate", refusal.ProblemCode, "docker.stack.validation_failed")
                : text.Ref("docker.stack.validation_failed");
            SetStackPreview(StatusText);
        }
        finally { IsLoading = false; }
    }

    /// <summary>Closes the editor only after the server returns a deployment receipt.</summary>
    public async Task<bool> TryDeployStackAsync()
    {
        if (IsLoading) return false;
        if (HasStackInput && !CanDeployDraft)
        {
            if (NeedsHistoryReview) SetStackPreview(ReviewReminder());
            return false;
        }
        var reviewed = _approvedDraft;
        if (!HasStackInput)
        {
            SetStackPreview(text.Ref("docker.stack.required"));
            return false;
        }
        if (!await EnsureDockerAvailableAsync())
        {
            SetStackPreview(StatusText);
            return false;
        }
        if (reviewed == null || !ReferenceEquals(reviewed, _approvedDraft) || !CanDeployDraft || IsLoading) return false;
        _approvedDraft = null;
        NotifyReviewChanged();
        SetStackPreview(default);
        var name = StackName.Trim();
        var title = text.Format("docker.operation.stack", OperationText("deploy"), name);
        IsLoading = true;
        BeginOperation(title);
        var definition = new DockerStackDefinitionDto(name, ComposeYaml);
        DeploymentReview? submitting = null;
        try
        {
            // Never replace the revision the operator saw with a new preview at submit time.
            AppendOperationLog(Lines(FormatPreview(reviewed)));
            var version = reviewed.DefinitionVersion;
            var key = _deployments.TryGetValue(name, out var prior) && prior.OperationId is null && prior.Version == version
                ? prior.Key : StackKey(DockerStackOperationKind.Deploy, name, version);
            submitting = new DeploymentReview(key, version);
            var operation = await resources.DeployStackAsync(new DockerStackDeployRequest(definition, version), key);
            ForgetConfirmedRequest(key);
            _deployments.Remove(name);
            _ = TrackAcceptedDeploymentAsync(operation);
            return true;
        }
        catch (Exception exception)
        {
            if (exception is DockerStackRequestException refusal)
            {
                StatusText = StackFailure("docker.stack.deploy", refusal.ProblemCode, "docker.stack.refused");
                await ShowUnavailableForProblemAsync(refusal.ProblemCode);
            }
            else
            {
                if (submitting != null) SetReview(name, submitting);
                // A status probe cannot establish whether the server recorded this deployment.
                StatusText = text.Ref(submitting != null ? "docker.stack.receipt_unknown" : "docker.stack.validation_failed");
            }
            SetStackPreview(StatusText);
            CompleteOperation(StatusText);
            IsOperationRunning = false;
            IsLoading = false;
            return false;
        }
    }

    private async Task TrackAcceptedDeploymentAsync(DockerStackOperationDto operation)
    {
        try { await TrackStackOperationAsync(operation); }
        catch (Exception exception) { await FailStackOperationAsync(exception); }
        finally
        {
            IsOperationRunning = false;
            IsLoading = false;
            await RefreshAsync();
        }
    }

    private long _stackRead;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyServices), nameof(ShowEmptyOperations))]
    private bool _loadingStackDetails;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyServices), nameof(ShowEmptyOperations), nameof(ShowPreviousDetails), nameof(RefreshDetailsLabel))]
    private bool _stackDetailsFailed;
    public bool ShowEmptyServices => !LoadingStackDetails && !StackDetailsFailed && StackServices.Count == 0;
    public bool ShowEmptyOperations => !LoadingStackDetails && !StackDetailsFailed && StackOperations.Count == 0;
    public string RefreshDetailsLabel => text.Get(StackDetailsFailed ? "docker.stack.retry" : "docker.stack.refresh_details");
    public bool ShowPreviousDetails => StackDetailsFailed && (StackServices.Count > 0 || StackOperations.Count > 0);
    public bool ShowStackDetails => SelectedStack is not null && !InventoryRefreshFailed;
    private bool CanRefreshStack => HasSelectedStack && !LoadingStackDetails;

    [RelayCommand(CanExecute = nameof(CanRefreshStack))]
    private async Task LoadStackServicesAsync()
    {
        var stack = SelectedStack;
        if (stack is null || InventoryRefreshFailed || !IsDockerAvailable) return;
        var read = ++_stackRead;
        LoadingStackDetails = true;
        StackDetailsFailed = false;
        LoadStackServicesCommand.NotifyCanExecuteChanged();
        try
        {
            var services = await resources.ListStackServicesAsync(stack.Name);
            if (read != _stackRead) return;
            var operations = await resources.ListStackOperationsAsync(stack.Name);
            if (read != _stackRead) return;
            Replace(StackServices, services);
            Replace(StackOperations, operations.Select(operation =>
                new StackOperationRow(operation, this)));
        }
        catch (Exception error)
        {
            if (read != _stackRead) return;
            if (error is UnauthorizedAccessException) { ForgetInventory(); return; }
            StackDetailsFailed = true;
        }
        finally
        {
            if (read == _stackRead)
            {
                LoadingStackDetails = false;
                LoadStackServicesCommand.NotifyCanExecuteChanged();
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanChangeStack))] private Task StartStackAsync() => ApplySelectedStackActionAsync(DockerStackOperationKind.Start);
    [RelayCommand(CanExecute = nameof(CanChangeStack))] private Task StopStackAsync() => ApplySelectedStackActionAsync(DockerStackOperationKind.Stop);
    [RelayCommand(CanExecute = nameof(CanChangeStack))] private Task RestartStackAsync() => ApplySelectedStackActionAsync(DockerStackOperationKind.Restart);
    [RelayCommand(CanExecute = nameof(CanChangeStack))] private Task DeleteStackAsync() => ApplySelectedStackActionAsync(DockerStackOperationKind.Delete);
    [RelayCommand(CanExecute = nameof(HasSelectedStack))]
    private async Task EditStackAsync()
    {
        var stack = SelectedStack;
        if (stack is null || ShowEditStackAsync is null) return;
        DockerStackDefinitionDto? definition = null;
        await RunQuietReadAsync(text.Get("docker.stack.edit"), async () =>
        {
            definition = await resources.GetStackDefinitionAsync(stack.Name);
            if (SelectedStack?.Name != stack.Name)
            {
                definition = null;
                return true;
            }
            if (definition is null) return false;
            StatusText = text.Ref("docker.stack.source_loaded", stack.Name);
            return true;
        }, text.Get("docker.stack.source_unavailable"));
        if (definition is null) return;
        StackName = definition.Name;
        ComposeYaml = definition.ComposeYaml;
        await ShowEditStackAsync();
    }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenSourceLabel))]
    private bool _openSourceFailed;
    public string OpenSourceLabel => text.Get(OpenSourceFailed ? "docker.stack.retry_source" : "docker.stack.open_source");
    private bool CanOpenStackSource => HasSelectedStack && !string.IsNullOrWhiteSpace(SelectedStack?.ConfigDirectory) && TryOpenFileBrowser is not null;

    [RelayCommand(CanExecute = nameof(CanOpenStackSource))]
    private void OpenSelectedStackSource()
    {
        if (!CanOpenStackSource) return;
        var stack = SelectedStack!;
        var accepted = TryOpenFileBrowser!(stack.ConfigDirectory);
        if (stack == SelectedStack && HasSelectedStack) OpenSourceFailed = !accepted;
    }

    private bool HasSelectedStack => ShowStackDetails && !IsLoading;
    private bool _reviewingStack;
    private bool CanChangeStack => HasSelectedStack && IsDockerAvailable && !IsEngineActionRunning && !_reviewingStack;
    partial void OnSelectedStackChanged(DockerStackDto? value)
    {
        OpenSourceFailed = false;
        ++_stackRead;
        LoadingStackDetails = StackDetailsFailed = false;
        Replace(StackServices, []);
        Replace(StackOperations, []);
        NotifyStackCommands();
        if (value is not null) _ = LoadStackServicesAsync();
    }
    private void NotifyStackCommands()
    {
        OpenStackTimelineCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowStackDetails));
        LoadStackServicesCommand.NotifyCanExecuteChanged();
        StartStackCommand.NotifyCanExecuteChanged(); StopStackCommand.NotifyCanExecuteChanged(); RestartStackCommand.NotifyCanExecuteChanged();
        EditStackCommand.NotifyCanExecuteChanged(); OpenSelectedStackSourceCommand.NotifyCanExecuteChanged();
        DeleteStackCommand.NotifyCanExecuteChanged();
        AuthorizeSourceUninstallCommand.NotifyCanExecuteChanged();
        DiscardSourceCommand.NotifyCanExecuteChanged();
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AuthorizeSourceUninstallCommand))]
    [NotifyCanExecuteChangedFor(nameof(DiscardSourceCommand))]
    private string _discardProject = string.Empty;

    private bool CanReviewSources => IsDockerAvailable && !IsLoading && !IsEngineActionRunning && !_reviewingStack;
    private bool CanDiscardSource => CanReviewSources && ValidSourceProject(DiscardProject);

    private static bool ValidSourceProject(string name) =>
        name is { Length: > 0 and <= 63 } && char.IsAsciiLetterOrDigit(name[0]) &&
        name.All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterLower(c) || c is '_' or '-');

    [RelayCommand(CanExecute = nameof(CanDiscardSource))]
    private Task DiscardSourceAsync() => CanDiscardSource
        ? ReviewProjectAsync(DiscardProject, DockerStackOperationKind.Discard, null) : Task.CompletedTask;

    private Task ApplySelectedStackActionAsync(DockerStackOperationKind kind) =>
        CanChangeStack && SelectedStack is { } stack ? ReviewProjectAsync(stack.Name, kind, stack) : Task.CompletedTask;

    private async Task ReviewProjectAsync(string name, DockerStackOperationKind kind, DockerStackDto? stack)
    {
        var edit = _sourceEdit;
        bool Current() => stack == null ? edit == _sourceEdit && DiscardProject == name : SelectedStack == stack;
        var action = DockerStackActionRoutes.Segment(kind);
        var label = OperationText(action);
        if (RequestStackConfirmationAsync is not { } confirm) return;
        var read = _stackRead;
        _reviewingStack = true;
        NotifyStackCommands();
        DockerStackActionReview review;
        try
        {
            review = await resources.ReviewStackActionAsync(name, kind);
            if (read != _stackRead || !Current()) return;
            if (review.ProjectName != name || review.Action != action ||
                review.Revision is not { Length: 64 } || !review.Revision.All(char.IsAsciiHexDigitUpper) ||
                review.ReviewId is not { Length: 75 } || review.Containers < 0 || review.Networks < 0 || review.Volumes < 0 ||
                kind == DockerStackOperationKind.Discard && (review.Containers != 0 || review.Networks != 0 || review.Volumes != 0))
            {
                StatusText = text.Ref("docker.status.failed", ProblemText("docker.stack_definition_changed"));
                return;
            }
            var message = text.Format($"docker.stack.{action}_confirmation", name) + "\n\n" +
                text.Format("docker.stack.impact", review.Containers, review.Networks, review.Volumes, review.Revision[..12]);
            if (stack != null && !string.IsNullOrWhiteSpace(stack.ConfigFiles))
                message += $"\n\n{text.Get("docker.table.config_files")} · {stack.ConfigFiles}";
            if (!await confirm(message, label)) return;
        }
        catch (Exception error)
        {
            if (read == _stackRead) StatusText = text.Ref("docker.status.failed",
                error is DockerStackRequestException refusal ? ProblemText(refusal.ProblemCode) : text.Error(error));
            return;
        }
        finally
        {
            _reviewingStack = false;
            NotifyStackCommands();
        }
        if (read != _stackRead || !Current() || !(stack == null ? CanDiscardSource : CanChangeStack)) return;
        IsLoading = true;
        BeginOperation(text.Format("docker.operation.stack", label, name));
        _ = ApplyStackActionCoreAsync(name, kind, review);
    }

    private async Task ApplyStackActionCoreAsync(string name, DockerStackOperationKind kind, DockerStackActionReview review)
    {
        try
        {
            var key = StackKey(kind, name, review.Revision);
            var operation = await resources.ApplyStackActionAsync(name, kind, new DockerStackActionRequest(review.Revision, review.ReviewId, true), key);
            ForgetConfirmedRequest(key);
            await TrackStackOperationAsync(operation);
        }
        catch (Exception exception) { await FailStackOperationAsync(exception); }
        finally
        {
            IsOperationRunning = false;
            IsLoading = false;
            await RefreshAsync();
        }
    }

    private async Task<bool> SubmitResourceAsync(string title, Func<Task<DockerOperationResult>> operation,
        Func<DockerOperationResult, DockerLabel> status)
    {
        if (IsLoading || !await EnsureDockerAvailableAsync()) return false;
        IsLoading = true;
        BeginOperation(title);
        return await CompleteOperationAsync(operation, status, null, refreshOnFailure: false);
    }

    internal async Task<bool> TryPullImageAsync(string name, Func<string, Task<bool>> confirm)
    {
        if (IsLoading || !await EnsureDockerAvailableAsync()) return false;
        var change = new DockerImageOperationRequest(name);
        var title = text.Format("docker.operation.pull", name);
        DockerChangeReview<DockerImageOperationRequest> review;
        try
        {
            review = await resources.ReviewImagePullAsync(change);
            if (IsLoading || review.Change != change || review.Revision is not { Length: 64 }) return false;
            var message = title
                + "\n" + text.Format("docker.container.review", review.Revision[..12], review.OperationId);
            if (!await confirm(message))
            {
                StatusText = default;
                return false;
            }
        }
        catch (Exception error)
        {
            StatusText = text.Ref("docker.status.failed", text.Error(error));
            return false;
        }
        return await SubmitResourceAsync(title,
            () => CommitReviewedAsync(() => resources.ApplyImagePullAsync(new(review, true)),
                () => resources.GetImagePullOperationAsync(review.OperationId)),
            result => result.Success ? text.Ref("docker.image.pull_succeeded", name)
                : text.Ref("docker.image.pull_failed", ProblemText(result.ProblemCode)));
    }

    internal async Task<bool> TryCreateContainerAsync(Func<string, Task<bool>> confirm)
    {
        if (IsLoading) return false;
        if (string.IsNullOrWhiteSpace(ContainerName) || string.IsNullOrWhiteSpace(ContainerImage))
        {
            StatusText = text.Ref("docker.container.required");
            return false;
        }
        if (!await EnsureDockerAvailableAsync()) return false;
        var request = new DockerContainerCreateRequest(ContainerName.Trim(), ContainerImage.Trim(),
            Lines(ContainerArguments), Lines(ContainerPorts), Lines(ContainerEnvironment), Lines(ContainerMounts),
            ContainerNetwork, ContainerRestartPolicy);
        var title = text.Format("docker.operation.create_container", request.Name);
        DockerContainerCreationReview proof;
        try
        {
            proof = await resources.ReviewContainerCreationAsync(request);
            if (IsLoading || !DockerImageRemoval.FullId(proof.ImageId) ||
                proof.NetworkId is not { Length: 64 } || proof.Revision is not { Length: 64 }) return false;
            var message = title + "\n" + request.Image + "\n" + proof.ImageId
                + "\n" + text.Get("docker.container.network") + " · " + request.Network + " · " + proof.NetworkId[..12]
                + "\n" + text.Get("docker.container.restart") + " · " + request.RestartPolicy
                + (request.Ports is { Count: > 0 } ? "\n" + text.Get("docker.container.ports") + "\n" + string.Join("\n", request.Ports) : "")
                + (request.Mounts is { Count: > 0 } ? "\n" + text.Get("docker.container.mounts") + "\n" + string.Join("\n", request.Mounts) : "")
                + "\n" + text.Format("docker.container.review", proof.Revision[..12], proof.OperationId);
            if (!await confirm(message) || IsLoading)
            {
                StatusText = default;
                return false;
            }
        }
        catch (Exception error)
        {
            StatusText = text.Ref("docker.status.failed", text.Error(error));
            return false;
        }
        IsLoading = true;
        BeginOperation(title);
        return await CompleteOperationAsync(
            () => CommitReviewedAsync(() => resources.ApplyContainerCreationAsync(new(proof.Bind(request), true)),
                () => resources.GetContainerCreationOperationAsync(proof.OperationId)),
            result => result.Success ? text.Ref("docker.container.created", request.Name) : text.Ref("docker.container.create_failed", ProblemText(result.ProblemCode)),
            onSuccess: () =>
            {
                ContainerName = ContainerImage = ContainerArguments = ContainerPorts = ContainerEnvironment = ContainerMounts = string.Empty;
                ContainerNetwork = "bridge";
                ContainerRestartPolicy = "unless-stopped";
            },
            refreshOnFailure: false);
    }

    /// <summary>
    /// Watches a durable operation until it reaches a terminal state. The ledger, not this loop, is the
    /// authority: keep showing progress until a terminal state is observed; an operation
    /// that outlives the window is still readable from its own record.
    /// </summary>
    private async Task TrackStackOperationAsync(DockerStackOperationDto operation)
    {
        var current = operation;
        var action = OperationText(DockerStackActionRoutes.Segment(current.Kind));
        AppendOperationLog([text.Format("docker.stack.operation_queued", current.OperationId.ToString("D"))]);
        var lastStage = string.Empty;
        var operationPrefix = OperationLog;
        var diagnosticSnapshot = string.Empty;
        while (current.State is DockerStackOperationState.Queued or DockerStackOperationState.Running)
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            DockerStackOperationDto? update;
            try { update = await resources.GetStackOperationAsync(current.OperationId); }
            catch (Exception) { update = null; }
            if (update is null || update.OperationId != current.OperationId)
            {
                // The receipt remains valid even if the operation can no longer be read.
                OperationStatus = StatusText = text.Ref("docker.stack.tracking_lost");
                AppendOperationLog([StatusText.Resolve(), current.OperationId.ToString("D")]);
                return;
            }
            current = update;
            if (current.State is not (DockerStackOperationState.Queued or DockerStackOperationState.Running)) break;
            StatusText = text.Ref("docker.stack.operation_running", action, current.ProjectName, current.Stage.ToString());
            OperationStatus = StatusText;
            if (lastStage != current.Stage.ToString())
            {
                lastStage = current.Stage.ToString();
                operationPrefix += Environment.NewLine + $"[{DateTime.Now:HH:mm:ss}] {StatusText}";
            }
            try
            {
                var live = await resources.GetStackOperationDiagnosticsAsync(current.OperationId);
                if (live is not null) diagnosticSnapshot = string.Join(Environment.NewLine, live.Lines);
            }
            catch (Exception) { /* A diagnostic read must not interrupt tracking the operation. */ }
            OperationLog = string.Join(Environment.NewLine, new[] { operationPrefix, diagnosticSnapshot }.Where(value => !string.IsNullOrEmpty(value)));
        }

        try
        {
            var diagnostics = await resources.GetStackOperationDiagnosticsAsync(current.OperationId);
            if (diagnostics is not null)
                OperationLog = string.Join(Environment.NewLine, new[] { operationPrefix }.Concat(diagnostics.Lines));
        }
        catch (Exception) { AppendOperationLog([text.Get("docker.stack.diagnostics_unavailable")]); }

        // The observed services are the outcome. A partial failure is exactly the case where the
        // operator has to choose between retrying, stopping, or removing the project.
        AppendOperationLog(ServiceOutcomeLines(current));
        StatusText = text.Ref(OutcomeKey(current.State), action, current.ProjectName);
        if (current.State is DockerStackOperationState.Failed) await ShowUnavailableForProblemAsync(current.ProblemCode ?? string.Empty);
        CompleteOperation(StatusText);
    }

    private async Task FailStackOperationAsync(Exception exception)
    {
        var reason = exception is DockerStackRequestException error ? ProblemText(error.ProblemCode) : text.Error(exception);
        StatusText = text.Ref("docker.status.failed", reason);
        AppendOperationLog([reason]);
        if (exception is DockerStackRequestException refusal) await ShowUnavailableForProblemAsync(refusal.ProblemCode);
        else await ShowUnavailableForExceptionAsync();
        CompleteOperation(StatusText);
    }

    private static string OutcomeKey(DockerStackOperationState state) => state switch
    {
        DockerStackOperationState.Succeeded => "docker.stack.succeeded",
        DockerStackOperationState.PartialFailed => "docker.stack.partial_failed",
        DockerStackOperationState.Interrupted => "docker.stack.interrupted",
        DockerStackOperationState.Cancelled => "docker.stack.cancelled",
        _ => "docker.stack.failed",
    };

    private IEnumerable<string> ServiceOutcomeLines(DockerStackOperationDto operation) =>
        operation.Services.Select(service => $"{service.Service} · {service.State} · {service.Status}")
            .Prepend($"{text.Get("docker.stack.observed_services")}:");

    private DockerLabel StackFailure(string actionKey, string problemCode, string fallbackKey) =>
        new(() => text.Format("docker.action.failed", text.Get(actionKey), ProblemText(problemCode, fallbackKey)));

    private string FormatPreview(DockerStackPreviewDto preview) => string.Join(Environment.NewLine, new[]
    {
        $"{text.Get("docker.stack.preview_version")}: {preview.DefinitionVersion[..12]}",
        $"{text.Get("docker.stack.services")}: {string.Join(", ", preview.Services.Select(service => service.Image.Length > 0 ? $"{service.Service} ({service.Image})" : service.Service))}",
        $"{text.Get("docker.stack.preview_volumes")}: {string.Join(", ", preview.Volumes)}",
        $"{text.Get("docker.stack.preview_networks")}: {string.Join(", ", preview.Networks)}",
    });

    // A receipt ends the retry window. A later explicit action must not replay that receipt.
    private void ForgetConfirmedRequest(string key)
    {
        if (_lastStackKey != key) return;
        _lastStackRequest = null;
        _lastStackKey = null;
    }

    private string StackKey(DockerStackOperationKind kind, string name, string reference)
    {
        var request = $"{kind}|{name}|{reference}";
        if (!string.Equals(request, _lastStackRequest, StringComparison.Ordinal))
        {
            _lastStackRequest = request;
            _lastStackKey = Guid.NewGuid().ToString("N");
        }
        return _lastStackKey!;
    }
    private string? _lastStackRequest;
    private string? _lastStackKey;

    private async Task RunQuietOperationAsync<TResult>(Func<Task<TResult>> operation, Func<TResult, bool> isSuccess, Func<TResult, DockerLabel> status)
    {
        if (IsLoading || !await EnsureDockerAvailableAsync()) return;
        IsLoading = true;
        try
        {
            var result = await operation();
            StatusText = status(result);
            if (!isSuccess(result)) await ShowErrorAsync(StatusText);
        }
        catch (Exception exception)
        {
            StatusText = text.Ref("docker.status.failed", text.Error(exception));
            await ShowErrorAsync(StatusText);
        }
        finally { IsLoading = false; }
        await RefreshAsync();
    }
}
