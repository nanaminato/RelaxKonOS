using RelaxKonOS.AppSDK;
using System.Collections.ObjectModel;
using System.Globalization;
using RelaxKonOS.Protocol.Hubs;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.ApplicationDeployments;

namespace RelaxKonOS.App.ApplicationDeployments.ViewModels;

/// <summary>Which of the three wizard intents is being carried out.</summary>
public enum DeploymentWizardIntent
{
    /// <summary>Define a new application, and optionally publish its first revision.</summary>
    Create,
    /// <summary>Change the stored definition only. No revision is published.</summary>
    EditDefinition,
    /// <summary>Publish a new revision of an existing application from a new source.</summary>
    DeployNewRevision,
}

/// <summary>
/// One selectable enum value with its localized caption. The caption is resolved when the list is
/// built, which is correct for a wizard: a wizard is short-lived and is rebuilt in the current
/// language the next time it opens.
/// </summary>
public sealed record DeploymentOption<TValue>(TValue Value, string Label) where TValue : struct;

/// <summary>
/// A locally selected deployment archive. The picker owns the storage handle, so upload reads its
/// stream directly instead of requiring an optional local filesystem path.
/// </summary>
public sealed record LocalDeploymentArchive(string FileName, Func<Task<Stream>> OpenReadAsync);

/// <summary>The ordered wizard steps, matching the order the design fixes for the deployment flow.</summary>
public enum DeploymentWizardStep
{
    Source,
    Entry,
    Runtime,
    Configuration,
    Proxy,
    Preview,
    Progress,
}

/// <summary>
/// The deployment wizard. It owns the whole submission — create the definition, then queue the
/// deployment — because the final step is the operation's own progress; the wizard is what turns a
/// form into one durable operation and then observes it to a terminal state.
///
/// It derives from <see cref="DeploymentObservableObject"/> so validation and problem text held as
/// resource keys re-resolve when the display language changes while the wizard is open.
/// </summary>
public sealed partial class DeploymentWizardViewModel : DeploymentObservableObject
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1.5);
    private readonly IServerApplicationDeployments _client;
    private readonly Guid? _applicationId;
    private readonly ApplicationDto? _existing;
    private readonly string _definitionIdempotencyKey = Guid.NewGuid().ToString("N");
    private readonly string _deploymentIdempotencyKey = Guid.NewGuid().ToString("N");
    private CancellationTokenSource? _polling;
    private bool _closed;
    private CancellationTokenSource? _upload;
    private long _liveVersion = -1;

    public DeploymentWizardViewModel(
        IServerApplicationDeployments client,
        DeploymentWizardIntent intent,
        IReadOnlyList<ApplicationDeploymentTemplateDto> templates,
        Func<string, string> localize,
        ApplicationDto? existing = null) : base(localize)
    {
        this._client = client;
        this._existing = existing;
        _applicationId = existing?.Id;
        Intent = intent;
        foreach (var template in templates) Templates.Add(template);

        SourceKinds = Options<ApplicationSourceKind>(DeploymentText.SourcePrefix);
        WorkloadKinds = Options<ApplicationWorkloadKind>(DeploymentText.WorkloadPrefix);
        ReadinessLevels = Options<ApplicationReadinessLevel>(DeploymentText.ReadinessPrefix);

        // A pick-list binds the whole option object, so the three selections are resolved here and the
        // enum each one carries stays a read-only projection. The scalar fields are filled afterwards so
        // the worker rule below cannot erase a value that was read back from the stored definition.
        _initializing = true;
        try
        {
            SelectedSourceKind = Match(SourceKinds, existing?.SourceKind ?? ApplicationSourceKind.Image);
            SelectedWorkloadKind = Match(WorkloadKinds, existing?.WorkloadKind ?? ApplicationWorkloadKind.Web);
            SelectedReadinessLevel = Match(ReadinessLevels, existing?.ReadinessLevel ?? ApplicationReadinessLevel.Http);

            if (existing is not null)
            {
                Name = existing.Name;
                HealthCheckPath = existing.HealthCheckPath ?? string.Empty;
                ContainerPort = existing.ContainerPort.ToString(CultureInfo.CurrentCulture);
                HostPort = existing.HostPort?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
                BindAddress = existing.BindAddress;
                CpuCores = existing.Limits.CpuCores?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
                MemoryMegabytes = existing.Limits.MemoryBytes is { } bytes
                    ? (bytes / (1024 * 1024)).ToString(CultureInfo.CurrentCulture)
                    : string.Empty;
                PidsLimit = existing.Limits.PidsLimit?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
                SiteId = existing.SiteId ?? string.Empty;
                VolumesText = string.Join('\n', existing.Volumes.Select(volume =>
                    $"{volume.Name}:{volume.ContainerPath}{(volume.ReadOnly ? ":ro" : string.Empty)}"));
                // Populate the editor with the current protected configuration values.
                SecretConfigText = string.Join('\n', existing.Configuration.Where(entry => entry.IsSecret).Select(entry => $"{entry.Name}={entry.Value}"));
                ConfigText = string.Join('\n', existing.Configuration
                    .Where(entry => !entry.IsSecret && entry.Value is not null)
                    .Select(entry => $"{entry.Name}={entry.Value}"));
            }
        }
        finally
        {
            _initializing = false;
        }

        _deployNow = intent != DeploymentWizardIntent.EditDefinition;
        ValidateCurrentStep();
    }

    private IReadOnlyList<DeploymentOption<TValue>> Options<TValue>(string prefix) where TValue : struct, Enum =>
        Enum.GetValues<TValue>().Select(value => new DeploymentOption<TValue>(value, Localize(DeploymentText.Enum(prefix, value)))).ToArray();

    private static DeploymentOption<TValue> Match<TValue>(IReadOnlyList<DeploymentOption<TValue>> options, TValue value)
        where TValue : struct =>
        options.FirstOrDefault(option => EqualityComparer<TValue>.Default.Equals(option.Value, value)) ?? options[0];

    public DeploymentWizardIntent Intent { get; }
    public ObservableCollection<ApplicationDeploymentTemplateDto> Templates { get; } = [];

    /// <summary>Localized pick-lists for the three enum choices the wizard presents.</summary>
    public IReadOnlyList<DeploymentOption<ApplicationSourceKind>> SourceKinds { get; }

    public IReadOnlyList<DeploymentOption<ApplicationWorkloadKind>> WorkloadKinds { get; }

    public IReadOnlyList<DeploymentOption<ApplicationReadinessLevel>> ReadinessLevels { get; }

    /// <summary>Assigned by the app shell to pick a local archive and return a readable stream for upload.</summary>
    public Func<Task<LocalDeploymentArchive?>>? PickLocalArchiveAsync { get; set; }
    /// <summary>Assigned by the app shell to pick an archive that already lives on the server.</summary>
    public Func<Task<string?>>? PickServerArchiveAsync { get; set; }
    /// <summary>Assigned by the app shell so the wizard can ask to be closed.</summary>
    public Action? CloseRequested { get; set; }

    [ObservableProperty] private int _stepIndex;
    [ObservableProperty] private DeploymentMessage _statusText;
    [ObservableProperty] private DeploymentMessage _errorText;
    [ObservableProperty] private bool _isBusy;

    // --- Definition ---------------------------------------------------------------------------
    [ObservableProperty] private string _name = string.Empty;
    // The bound surface is the option object; the enum is read back from it so a pick-list selection
    // can never disagree with what the form actually submits.
    [ObservableProperty] private DeploymentOption<ApplicationSourceKind>? _selectedSourceKind;
    [ObservableProperty] private DeploymentOption<ApplicationWorkloadKind>? _selectedWorkloadKind;
    [ObservableProperty] private DeploymentOption<ApplicationReadinessLevel>? _selectedReadinessLevel;

    /// <summary>Set while the constructor fills the form, so the worker rule does not run before the
    /// stored definition has been read back.</summary>
    private bool _initializing;

    public ApplicationSourceKind SourceKind => SelectedSourceKind?.Value ?? ApplicationSourceKind.Image;
    public ApplicationWorkloadKind WorkloadKind => SelectedWorkloadKind?.Value ?? ApplicationWorkloadKind.Web;
    public ApplicationReadinessLevel ReadinessLevel => SelectedReadinessLevel?.Value ?? ApplicationReadinessLevel.Http;

    // --- Source -------------------------------------------------------------------------------
    [ObservableProperty] private string _imageReference = string.Empty;
    public ObservableCollection<ApplicationImageTagDto> ImageTags { get; } = [];
    [ObservableProperty] private ApplicationImageTagDto? _selectedImageTag;
    [ObservableProperty] private bool _isImageTagLookupRunning;
    [ObservableProperty] private string _imageTagLookupText = string.Empty;
    public bool HasImageTags => ImageTags.Count > 0;
    public bool HasImageTagLookupText => ImageTagLookupText.Length > 0;
    private bool _applyingImageTag;
    [ObservableProperty] private string _baseImage = string.Empty;
    [ObservableProperty] private string _runtimeVersion = string.Empty;
    [ObservableProperty] private string _programEntry = string.Empty;
    [ObservableProperty] private string _argumentsText = string.Empty;
    [ObservableProperty] private bool _selfContained;
    [ObservableProperty] private string _archiveReferenceId = string.Empty;
    [ObservableProperty] private string _archiveFileName = string.Empty;

    // --- Ports and network --------------------------------------------------------------------
    [ObservableProperty] private string _containerPort = "8080";
    [ObservableProperty] private string _hostPort = string.Empty;
    [ObservableProperty] private string _bindAddress = "127.0.0.1";
    [ObservableProperty] private string _healthCheckPath = "/";

    // --- Configuration, volumes and resources -------------------------------------------------
    [ObservableProperty] private string _configText = string.Empty;
    [ObservableProperty] private string _secretConfigText = string.Empty;
    [ObservableProperty] private string _volumesText = string.Empty;
    [ObservableProperty] private string _cpuCores = string.Empty;
    [ObservableProperty] private string _memoryMegabytes = string.Empty;
    [ObservableProperty] private string _pidsLimit = string.Empty;

    // --- Optional reverse proxy ---------------------------------------------------------------
    [ObservableProperty] private string _siteId = string.Empty;

    // --- Preview and progress -----------------------------------------------------------------
    private bool _deployNow;
    public bool DeployNow
    {
        get => _deployNow;
        set
        {
            if (!IsCreating || !IsFirstStep || IsBusy || !SetProperty(ref _deployNow, value)) return;
            OnPropertyChanged(nameof(PublishesRevision));
            OnPropertyChanged(nameof(StepCount));
            OnPropertyChanged(nameof(StepCounterText));
            OnPropertyChanged(nameof(SubmitLabel));
        }
    }
    [ObservableProperty] private DeploymentMessage _previewText;
    [ObservableProperty] private DeploymentMessage _operationText;
    [ObservableProperty] private string _progressText = string.Empty;
    [ObservableProperty] private string _liveLogText = string.Empty;
    [ObservableProperty] private DeploymentMessage _liveLogStatus;
    [ObservableProperty] private bool _isLiveLogTruncated;
    [ObservableProperty] private bool _isUploading;
    [ObservableProperty] private double _uploadPercent;
    [ObservableProperty] private bool _uploadIndeterminate;
    [ObservableProperty] private string _uploadProgressText = string.Empty;

    /// <summary>What the step that failed actually printed. It is the difference between "构建镜像失败。"
    /// and an operator knowing which layer, which file, or which registry refused.</summary>
    [ObservableProperty] private string _diagnosticsText = string.Empty;
    [ObservableProperty] private bool _isDiagnosticsTruncated;
    [ObservableProperty] private bool _isFinished;
    [ObservableProperty] private bool _submitted;

    private static readonly DeploymentWizardStep[] AllSteps = Enum.GetValues<DeploymentWizardStep>();
    private static readonly DeploymentWizardStep[] DefinitionSteps =
        AllSteps.Where(step => step != DeploymentWizardStep.Entry).ToArray();
    private static readonly DeploymentWizardStep[] RevisionSteps =
        [DeploymentWizardStep.Entry, DeploymentWizardStep.Preview, DeploymentWizardStep.Progress];

    private DeploymentWizardStep[] Steps => IsRevision ? RevisionSteps : PublishesRevision ? AllSteps : DefinitionSteps;
    private DeploymentWizardStep CurrentStep => Steps[StepIndex];
    public int StepCount => Steps.Length;
    public bool IsFirstStep => StepIndex == 0;
    public bool IsPreviewStep => CurrentStep == DeploymentWizardStep.Preview;
    public bool IsProgressStep => CurrentStep == DeploymentWizardStep.Progress;
    public bool CanGoBack => StepIndex > 0 && !IsProgressStep;
    public bool CanGoForward => !IsPreviewStep && !IsProgressStep;
    public bool HasError => !ErrorText.IsEmpty;
    public bool HasStatus => !StatusText.IsEmpty;
    /// <summary>True only once a failed step's own output has actually been loaded, so the pane is
    /// never revealed empty while the request is still in flight.</summary>
    public bool HasDiagnostics => DiagnosticsText.Length > 0;

    // One visibility flag per step. The wizard keeps every step in the same view and reveals the
    // current one, so a partially filled form survives stepping backwards without extra state.
    public bool ShowSourceStep => CurrentStep == DeploymentWizardStep.Source;
    public bool ShowEntryStep => CurrentStep == DeploymentWizardStep.Entry;
    public bool ShowRuntimeStep => CurrentStep == DeploymentWizardStep.Runtime;
    public bool ShowConfigurationStep => CurrentStep == DeploymentWizardStep.Configuration;
    public bool ShowProxyStep => CurrentStep == DeploymentWizardStep.Proxy;
    public bool ShowPreviewStep => IsPreviewStep;
    public bool ShowProgressStep => IsProgressStep;

    public bool IsWebWorkload => WorkloadKind == ApplicationWorkloadKind.Web;
    public bool IsReadinessHttp => ReadinessLevel == ApplicationReadinessLevel.Http;
    /// <summary>True once an archive has been staged, so the wizard can show its name instead of a hint.</summary>
    public bool HasArchive => ArchiveFileName.Length > 0;
    public bool RequiresArchive => SelectedTemplate?.RequiresArchive ?? SourceKind != ApplicationSourceKind.Image;
    public bool RequiresImageReference => SelectedTemplate?.RequiresImageReference ?? SourceKind == ApplicationSourceKind.Image;
    public bool SupportsSelfContained => SelectedTemplate?.SupportsSelfContained ?? SourceKind == ApplicationSourceKind.DotNetPublish;

    public ApplicationDeploymentTemplateDto? SelectedTemplate => Templates.FirstOrDefault(template => template.SourceKind == SourceKind);

    public string StepTitle => !PublishesRevision && (IsPreviewStep || IsProgressStep)
        ? Localize(DeploymentText.Prefix + (IsPreviewStep ? ".wizard.review_definition" : ".wizard.definition_result"))
        : Localize(DeploymentText.Prefix + ".wizard.step_" +
        CurrentStep.ToString().ToLowerInvariant());
    public string StepCounterText => string.Format(CultureInfo.CurrentCulture, "{0} / {1}",
        (StepIndex + 1).ToString(CultureInfo.CurrentCulture), StepCount.ToString(CultureInfo.CurrentCulture));

    /// <summary>The queued operation, exposed so the shell can select it after the wizard closes.</summary>
    public DeploymentOperationDto? Operation { get; private set; }

    /// <summary>
    /// True only when submitting will queue a revision. Editing a definition publishes nothing, which
    /// is what keeps a definition edit from silently replacing a running instance.
    /// </summary>
    public bool PublishesRevision => IsRevision || (IsCreating && DeployNow);
    public bool IsCreating => Intent == DeploymentWizardIntent.Create;
    public bool IsRevision => Intent == DeploymentWizardIntent.DeployNewRevision;
    public string SubmitLabel => Localize(DeploymentText.Prefix + (PublishesRevision
        ? ".wizard.submit" : IsCreating ? ".wizard.create" : ".wizard.save"));

    /// <summary>A step's output arrives after the failure it explains, so the pane's own visibility
    /// follows the text rather than the operation's state.</summary>
    partial void OnDiagnosticsTextChanged(string value) => OnPropertyChanged(nameof(HasDiagnostics));

    partial void OnStepIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsFirstStep));
        OnPropertyChanged(nameof(IsPreviewStep));
        OnPropertyChanged(nameof(IsProgressStep));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(ShowSourceStep));
        OnPropertyChanged(nameof(ShowEntryStep));
        OnPropertyChanged(nameof(ShowRuntimeStep));
        OnPropertyChanged(nameof(ShowConfigurationStep));
        OnPropertyChanged(nameof(ShowProxyStep));
        OnPropertyChanged(nameof(ShowPreviewStep));
        OnPropertyChanged(nameof(ShowProgressStep));
        OnPropertyChanged(nameof(StepTitle));
        OnPropertyChanged(nameof(StepCounterText));
        // The preview is composed from every earlier step, so it is rebuilt when it becomes visible.
        if (IsPreviewStep) RefreshPreview();
    }

    partial void OnSelectedWorkloadKindChanged(DeploymentOption<ApplicationWorkloadKind>? value)
    {
        OnPropertyChanged(nameof(WorkloadKind));
        OnPropertyChanged(nameof(IsWebWorkload));
        // A worker publishes no HTTP endpoint, so HTTP readiness and a host port stop applying.
        if (!_initializing && !IsWebWorkload && IsReadinessHttp)
        {
            SelectedReadinessLevel = Match(ReadinessLevels, ApplicationReadinessLevel.Process);
            HealthCheckPath = string.Empty;
        }
        ValidateCurrentStep();
    }

    partial void OnSelectedReadinessLevelChanged(DeploymentOption<ApplicationReadinessLevel>? value)
    {
        OnPropertyChanged(nameof(ReadinessLevel));
        OnPropertyChanged(nameof(IsReadinessHttp));
        ValidateCurrentStep();
    }

    partial void OnSelectedSourceKindChanged(DeploymentOption<ApplicationSourceKind>? value)
    {
        OnPropertyChanged(nameof(SourceKind));
        OnPropertyChanged(nameof(SelectedTemplate));
        OnPropertyChanged(nameof(RequiresArchive));
        OnPropertyChanged(nameof(RequiresImageReference));
        OnPropertyChanged(nameof(SupportsSelfContained));
        if (!RequiresImageReference) ResetImageTags();
        if (!RequiresArchive)
        {
            ArchiveReferenceId = string.Empty;
            ArchiveFileName = string.Empty;
            StatusText = DeploymentMessage.Literal(string.Empty);
        }
        ValidateCurrentStep();
    }

    partial void OnImageReferenceChanged(string value)
    {
        if (!_applyingImageTag) ResetImageTags();
        ValidateCurrentStep();
    }

    private void ResetImageTags()
    {
        LoadImageTagsCommand.Cancel();
        IsImageTagLookupRunning = false;
        ImageTags.Clear();
        SelectedImageTag = null;
        ImageTagLookupText = string.Empty;
        OnPropertyChanged(nameof(HasImageTags));
    }

    partial void OnSelectedImageTagChanged(ApplicationImageTagDto? value)
    {
        if (value is null) return;
        _applyingImageTag = true;
        try { ImageReference = value.ImageReference; }
        finally { _applyingImageTag = false; }
    }

    partial void OnImageTagLookupTextChanged(string value) => OnPropertyChanged(nameof(HasImageTagLookupText));

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task LoadImageTagsAsync(CancellationToken token)
    {
        if (IsImageTagLookupRunning || !RequiresImageReference || string.IsNullOrWhiteSpace(ImageReference)) return;
        IsImageTagLookupRunning = true;
        ImageTagLookupText = Localize(DeploymentText.Prefix + ".image_tags_loading");
        try
        {
            var result = await _client.ListImageTagsAsync(ImageReference.Trim(), token);
            if (token.IsCancellationRequested) return;
            ImageTags.Clear();
            foreach (var tag in result.Tags) ImageTags.Add(tag);
            OnPropertyChanged(nameof(HasImageTags));
            ImageTagLookupText = result.Available
                ? result.Tags.Count > 0
                    ? Format(DeploymentText.Prefix + ".image_tags_found", result.Tags.Count)
                    : Localize(DeploymentText.Prefix + ".image_tags_empty")
                : Localize(DeploymentText.Prefix + ".image_tags_unavailable");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (token.IsCancellationRequested) return;
            ImageTags.Clear();
            OnPropertyChanged(nameof(HasImageTags));
            ImageTagLookupText = Localize(DeploymentText.Prefix + ".image_tags_unavailable");
        }
        finally { if (!token.IsCancellationRequested) IsImageTagLookupRunning = false; }
    }

    partial void OnArchiveFileNameChanged(string value) => OnPropertyChanged(nameof(HasArchive));

    [RelayCommand]
    private async Task ChooseLocalArchiveAsync()
    {
        if (PickLocalArchiveAsync is not { } pick) return;
        await StageAsync(async token =>
        {
            var archive = await pick();
            if (archive is null) return null;
            token.ThrowIfCancellationRequested();
            UploadPercent = 0;
            UploadIndeterminate = true;
            UploadProgressText = Localize(DeploymentText.Prefix + ".upload_starting");
            IsUploading = true;
            await using var stream = await archive.OpenReadAsync();
            token.ThrowIfCancellationRequested();
            var progress = new ArchiveProgress(value =>
            {
                if (_upload?.Token == token && !token.IsCancellationRequested) ReportUpload(value);
            });
            return await _client.UploadArchiveAsync(archive.FileName, stream, progress, token);
        });
    }

    private sealed class ArchiveProgress(Action<DeploymentUploadProgress> report) : IProgress<DeploymentUploadProgress>
    {
        public void Report(DeploymentUploadProgress value) => report(value);
    }

    private void ReportUpload(DeploymentUploadProgress progress)
    {
        if (!IsUploading) return;
        UploadIndeterminate = progress.TotalBytes is not > 0;
        UploadPercent = progress.TotalBytes is > 0 ? Math.Clamp(100d * progress.Bytes / progress.TotalBytes.Value, 0, 100) : 0;
        var speed = progress.Bytes / Math.Max(0.001, progress.Elapsed.TotalSeconds);
        UploadProgressText = progress.TotalBytes is > 0 && progress.Bytes >= progress.TotalBytes.Value
            ? Localize(DeploymentText.Prefix + ".upload_staging")
            : progress.TotalBytes is null ? Format(DeploymentText.Prefix + ".upload_progress_bytes", FormatBytes(progress.Bytes), FormatBytes(speed))
            : Format(DeploymentText.Prefix + ".upload_progress", FormatBytes(progress.Bytes),
                progress.TotalBytes is { } total ? FormatBytes(total) : "—", UploadPercent.ToString("F1", CultureInfo.CurrentCulture), FormatBytes(speed));
    }

    private static string FormatBytes(double bytes) => bytes >= 1024 * 1024
        ? $"{bytes / (1024 * 1024):F1} MiB" : $"{bytes / 1024:F1} KiB";

    [RelayCommand] private void CancelUpload() => _upload?.Cancel();

    public void StopObserving()
    {
        _closed = true;
        LoadImageTagsCommand.Cancel();
        _upload?.Cancel();
        _polling?.Cancel();
        ClearOutput();
    }

    [RelayCommand]
    private async Task ChooseServerArchiveAsync()
    {
        if (PickServerArchiveAsync is not { } pick) return;
        await StageAsync(async token =>
        {
            var path = await pick();
            if (string.IsNullOrWhiteSpace(path)) return null;
            token.ThrowIfCancellationRequested();
            return await _client.CreateFileReferenceAsync(path, token);
        });
    }

    [RelayCommand]
    private void Next()
    {
        if (IsBusy || !TryValidateCurrentStep()) return;
        // The preview is the last step the operator can leave forward: submitting is what moves on.
        if (IsPreviewStep || IsProgressStep) return;
        // Moving the index re-runs the validation for the step that just became visible.
        StepIndex++;
    }

    [RelayCommand]
    private void Back()
    {
        if (IsBusy || !CanGoBack) return;
        StepIndex--;
        ValidateCurrentStep();
    }

    /// <summary>
    /// Performs the submission: create the definition when starting from nothing, update it when
    /// editing, then queue the deployment. Each mutating call is idempotent, so a retry after a
    /// transport failure resolves to the same operation instead of publishing a second revision.
    /// </summary>
    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (_closed || IsBusy || Submitted || !IsPreviewStep) return;
        if (!ValidateAll()) return;
        _polling?.Cancel();
        _polling?.Dispose();
        _polling = new CancellationTokenSource();
        var token = _polling.Token;
        IsBusy = true;
        try
        {
            var targetId = _applicationId;
            var expectedUpdatedAt = _existing?.UpdatedAt;
            switch (Intent)
            {
                case DeploymentWizardIntent.Create:
                {
                    var created = await _client.CreateApplicationAsync(BuildCreateRequest(), _definitionIdempotencyKey, token);
                    targetId = created.Id;
                    expectedUpdatedAt = created.UpdatedAt;
                    break;
                }
                case DeploymentWizardIntent.EditDefinition:
                    await _client.UpdateApplicationAsync(_applicationId!.Value, BuildUpdateRequest(), _definitionIdempotencyKey, token);
                    break;
            }

            // A definition may have committed after the dialog closed. Never queue a
            // second write or subscribe to its operation after that boundary.
            if (token.IsCancellationRequested) return;
            StepIndex = StepCount - 1;
            if (!PublishesRevision)
            {
                Submitted = true;
                IsFinished = true;
                OperationText = Message(Intent == DeploymentWizardIntent.EditDefinition
                    ? DeploymentText.Prefix + ".definition_saved"
                    : DeploymentText.Prefix + ".definition_created");
                return;
            }

            OperationText = Message(DeploymentText.Prefix + ".queuing");
            token.ThrowIfCancellationRequested();
            var operation = await _client.DeployAsync(targetId!.Value,
                new DeployApplicationRequest(BuildSource(), expectedUpdatedAt!.Value, Confirmed: true), _deploymentIdempotencyKey, token);
            if (token.IsCancellationRequested) return;
            if (operation.ApplicationId != targetId || operation.OperationId == Guid.Empty ||
                operation.Kind != DeploymentOperationKind.Deploy) throw new InvalidOperationException();
            Submitted = true;
            await PollAsync(operation, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (token.IsCancellationRequested) return;
            ErrorText = Describe(exception);
            StepIndex = StepCount - 1;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Close()
    {
        StopObserving();
        CloseRequested?.Invoke();
    }

    /// <summary>
    /// Follows the durable operation to a terminal state. Polling the operation — rather than the HTTP
    /// request that created it — is what makes progress survive a client reconnect.
    /// </summary>
    private async Task PollAsync(DeploymentOperationDto operation, CancellationToken token)
    {
        var current = operation;
        _liveVersion = -1;
        var accessEnded = false;
        void WithdrawLogs()
        {
            if (accessEnded) return;
            accessEnded = true;
            _polling?.Cancel();
            ClearOutput();
            if (!IsFinished)
            {
                Operation = current with { Cancellable = false };
                ProgressText = Localize(DeploymentText.Prefix + ".progress_unavailable");
            }
            LiveLogStatus = Message(DeploymentText.Prefix + ".logs_access_ended");
        }
        LiveLogStatus = Message(DeploymentText.Prefix + ".logs_connecting");
        await using var live = _client.WatchLogs(operation.OperationId,
            snapshot =>
            {
                if (accessEnded || token.IsCancellationRequested || snapshot.OperationId != operation.OperationId || snapshot.Version <= _liveVersion) return;
                _liveVersion = snapshot.Version;
                LiveLogText = string.Join(Environment.NewLine, snapshot.Lines.Select(line =>
                    $"{line.Timestamp.LocalDateTime:HH:mm:ss} {(line.Stage is { } stage ? Localize(DeploymentText.Enum(DeploymentText.StagePrefix, stage)) + " " : string.Empty)}{line.Message}"));
                IsLiveLogTruncated = snapshot.Truncated;
            }, state =>
            {
                if (token.IsCancellationRequested || accessEnded) return;
                if (state == DeploymentLogConnectionState.AccessEnded) { WithdrawLogs(); return; }
                if (!IsFinished) LiveLogStatus = Message(DeploymentText.Prefix +
                    (state == DeploymentLogConnectionState.Live ? ".logs_live" : ".logs_connecting"));
            }, token);
        if (token.IsCancellationRequested) return;
        while (current.State is DeploymentOperationState.Queued or DeploymentOperationState.Running)
        {
            ReportStage(current);
            try { await Task.Delay(PollInterval, token); }
            catch (OperationCanceledException) { return; }
            try
            {
                var refreshed = await _client.GetOperationAsync(current.OperationId, token);
                if (token.IsCancellationRequested) return;
                if (refreshed is null || refreshed.OperationId != operation.OperationId ||
                    refreshed.ApplicationId != operation.ApplicationId || refreshed.Kind != operation.Kind)
                {
                    WithdrawLogs();
                    return;
                }
                current = refreshed;
                ErrorText = DeploymentMessage.Literal(string.Empty);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception exception) when (!Denied(exception) && exception is HttpRequestException or IOException or OperationCanceledException)
            {
                if (token.IsCancellationRequested) return;
                // Keep the SignalR observer alive during transient REST failures too. The durable
                // operation continues on the server; only a new read can establish its outcome.
                ErrorText = Describe(exception);
                ProgressText = Localize(DeploymentText.Prefix + ".progress_unavailable");
                Operation = current;
                continue;
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                if (token.IsCancellationRequested) return;
                WithdrawLogs();
                ErrorText = Describe(exception);
                return;
            }
        }

        Operation = current;
        IsFinished = true;
        if (!accessEnded) LiveLogStatus = Message(DeploymentText.Prefix + ".logs_finished");
        ReportStage(current);
        if (current.ProblemCode is { Length: > 0 } problem)
        {
            ErrorText = current.RecoveryProblemCode is { Length: > 0 } outcome
                ? DeploymentMessage.Join(Environment.NewLine, [Message(problem), Message(outcome)])
                : Message(problem);
            // The problem code names the failure; the step's own output is what explains it. Fetching it
            // here means the operator never has to know that a second request exists.
            await LoadDiagnosticsAsync(current, token, WithdrawLogs);
        }
        else if (current.RecoveryProblemCode is { Length: > 0 } recovery)
        {
            ErrorText = Message(recovery);
        }
    }

    /// <summary>
    /// Loads the output of the step that produced the failure. A load failure stays silent on purpose:
    /// the diagnosis is supplementary, so it must never replace the failure the operator already sees
    /// with a transport error of its own.
    /// </summary>
    private async Task LoadDiagnosticsAsync(DeploymentOperationDto operation, CancellationToken token, Action withdraw)
    {
        try
        {
            var diagnostics = await _client.GetOperationDiagnosticsAsync(operation.OperationId, token);
            if (token.IsCancellationRequested || diagnostics is not { Lines.Count: > 0 } ||
                diagnostics.OperationId != operation.OperationId || diagnostics.ApplicationId != operation.ApplicationId ||
                diagnostics.Kind != operation.Kind || diagnostics.Stage != operation.Stage ||
                diagnostics.ProblemCode != operation.ProblemCode) return;
            // The server already sanitized and length-limited every line; the client adds no framing.
            DiagnosticsText = string.Join(Environment.NewLine, diagnostics.Lines);
            IsDiagnosticsTruncated = diagnostics.Truncated;
        }
        catch (Exception exception) when (Denied(exception))
        {
            if (!token.IsCancellationRequested) withdraw();
        }
        catch (Exception exception) when (IsExpected(exception)) { }
    }

    private static bool Denied(Exception error) => error is UnauthorizedAccessException
        or ApplicationDeploymentClientException { StatusCode: 401 or 403 }
        or HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden };

    private void ClearOutput()
    {
        LiveLogText = DiagnosticsText = string.Empty;
        IsLiveLogTruncated = IsDiagnosticsTruncated = false;
    }

    private void ReportStage(DeploymentOperationDto operation)
    {
        ProgressText = operation.Progress is { } percent
            ? percent.ToString(CultureInfo.CurrentCulture) + "%"
            : string.Empty;
        if (operation.State is DeploymentOperationState.Queued or DeploymentOperationState.Running)
            OperationText = Message(DeploymentText.Enum(DeploymentText.StagePrefix, operation.Stage));
        else
            OperationText = Message(DeploymentText.Enum(DeploymentText.StatePrefix, operation.State));
    }

    private async Task StageAsync(Func<CancellationToken, Task<DeploymentStagedFileDto?>> stage)
    {
        if (IsBusy || !RequiresArchive || Submitted) return;
        using var cancellation = new CancellationTokenSource();
        _upload = cancellation;
        IsBusy = true;
        ErrorText = StatusText = DeploymentMessage.Literal(string.Empty);
        try
        {
            var staged = await stage(cancellation.Token);
            // A picker or a server may finish after the dialog closes or the upload is cancelled.
            cancellation.Token.ThrowIfCancellationRequested();
            if (staged is null) return;
            ArchiveReferenceId = staged.ReferenceId;
            ArchiveFileName = staged.FileName;
            ValidateCurrentStep();
        }
        catch (Exception exception) when (cancellation.IsCancellationRequested &&
            (exception is OperationCanceledException || IsExpected(exception)))
        {
            if (IsUploading) StatusText = Message(DeploymentText.Prefix + ".upload_cancelled");
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = Describe(exception);
        }
        finally
        {
            _upload = null;
            IsUploading = false;
            UploadIndeterminate = false;
            UploadProgressText = string.Empty;
            IsBusy = false;
        }
    }

    private CreateApplicationRequest BuildCreateRequest() => new(
        Name.Trim(),
        SourceKind,
        WorkloadKind,
        ReadinessLevel,
        IsReadinessHttp ? HealthCheckPath.Trim() : null,
        ParsePort(ContainerPort) ?? 8080,
        ParseOptionalPort(HostPort),
        BindAddress,
        BuildLimits(),
        BuildVolumes(),
        BuildConfiguration(),
        NullIfBlank(SiteId));

    private UpdateApplicationRequest BuildUpdateRequest() => new(
        Name.Trim(),
        WorkloadKind,
        ReadinessLevel,
        _existing!.UpdatedAt,
        IsReadinessHttp ? HealthCheckPath.Trim() : null,
        ParsePort(ContainerPort) ?? 8080,
        ParseOptionalPort(HostPort),
        BindAddress,
        BuildLimits(),
        BuildVolumes(),
        BuildConfiguration(),
        NullIfBlank(SiteId));

    private DeploymentSourceInputDto BuildSource() => new(
        RequiresImageReference ? NullIfBlank(ImageReference) : null,
        RequiresArchive ? NullIfBlank(BaseImage) : null,
        RequiresArchive ? NullIfBlank(ArchiveReferenceId) : null,
        RequiresArchive ? NullIfBlank(RuntimeVersion) : null,
        RequiresArchive ? NullIfBlank(ProgramEntry) : null,
        ParseArguments(),
        SupportsSelfContained && SelfContained);

    private ApplicationResourceLimitsDto? BuildLimits()
    {
        var cpu = ParseDouble(CpuCores);
        var memory = ParseLong(MemoryMegabytes);
        var pids = ParsePort(PidsLimit);
        return cpu is null && memory is null && pids is null
            ? null
            : new ApplicationResourceLimitsDto(cpu, memory is { } megabytes ? megabytes * 1024 * 1024 : null, pids);
    }

    private IReadOnlyList<ApplicationVolumeDto>? BuildVolumes()
    {
        var lines = SplitLines(VolumesText);
        if (lines.Length == 0) return null;
        var volumes = new List<ApplicationVolumeDto>(lines.Length);
        foreach (var line in lines)
        {
            var parts = line.Split(':', StringSplitOptions.TrimEntries);
            if (parts.Length is < 2 or > 3) return null;
            volumes.Add(new ApplicationVolumeDto(parts[0], parts[1], parts.Length == 3 && parts[2].Equals("ro", StringComparison.OrdinalIgnoreCase)));
        }
        return volumes;
    }

    /// <summary>
    /// Reads the plain and secret editors. A name listed in the secret editor without a value keeps the
    /// version the server already stores, which is what lets the operator edit a definition without
    /// re-typing a credential.
    /// </summary>
    private IReadOnlyList<ApplicationConfigEntryDto>? BuildConfiguration()
    {
        var entries = new List<ApplicationConfigEntryDto>();
        foreach (var line in SplitLines(ConfigText))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0) return null;
            entries.Add(new ApplicationConfigEntryDto(line[..separator].Trim(), line[(separator + 1)..], false, null));
        }
        foreach (var line in SplitLines(SecretConfigText))
        {
            var separator = line.IndexOf('=');
            var name = separator <= 0 ? line.Trim() : line[..separator].Trim();
            var value = separator <= 0 ? null : line[(separator + 1)..];
            var version = _existing?.Configuration
                .FirstOrDefault(entry => entry.IsSecret && string.Equals(entry.Name, name, StringComparison.Ordinal))?.SecretVersion;
            entries.Add(new ApplicationConfigEntryDto(name, string.IsNullOrEmpty(value) ? null : value, true, version));
        }
        return entries.Count == 0 ? null : entries;
    }

    private bool ValidateAll()
    {
        foreach (var step in Steps)
        {
            if (step is DeploymentWizardStep.Preview or DeploymentWizardStep.Progress) continue;
            if (Validate(step) is { } problem)
            {
                ErrorText = Message(problem);
                return false;
            }
        }
        if (PublishesRevision && ValidatePreviewReadiness() is { } previewProblem)
        {
            ErrorText = Message(previewProblem);
            return false;
        }
        ErrorText = DeploymentMessage.Literal(string.Empty);
        return true;
    }

    private void ValidateCurrentStep() => TryValidateCurrentStep();

    /// <summary>
    /// Reports the current step's problem, if any. <see cref="Next"/> needs the verdict, not just the
    /// side effect, so the message and the boolean are produced in one place.
    /// </summary>
    private bool TryValidateCurrentStep()
    {
        if (Validate(CurrentStep) is { } problem)
        {
            ErrorText = Message(problem);
            return false;
        }
        ErrorText = DeploymentMessage.Literal(string.Empty);
        return true;
    }

    /// <summary>
    /// Validates one step in isolation, so the operator is not blocked by a later step's requirement
    /// while an earlier step is still being filled in.
    /// </summary>
    private string? Validate(DeploymentWizardStep step) => step switch
    {
        DeploymentWizardStep.Source => ValidateSource(),
        DeploymentWizardStep.Entry => ValidateEntry(),
        DeploymentWizardStep.Runtime => ValidateRuntime(),
        DeploymentWizardStep.Configuration => ValidateConfiguration(),
        DeploymentWizardStep.Proxy => ValidateProxy(),
        DeploymentWizardStep.Preview => ValidatePreviewReadiness(),
        _ => null,
    };

    private string? ValidateSource()
    {
        if (Intent == DeploymentWizardIntent.DeployNewRevision) return null;
        var name = Name.Trim();
        if (name.Length == 0) return DeploymentText.Prefix + ".error.name_required";
        if (name.Length is < 3 or > 40 || !char.IsAsciiLetterOrDigit(name[0])
            || name.Any(character => !char.IsAsciiLetterLower(character) && !char.IsAsciiDigit(character) && character is not ('-' or '_')))
            return DeploymentText.Prefix + ".error.name_invalid";
        return null;
    }

    private string? ValidateEntry()
    {
        if (ParseArguments() is { } arguments && (arguments.Count > 64 ||
            arguments.Any(argument => argument.Length > 4096 || argument.Any(char.IsControl))))
            return DeploymentText.Prefix + ".error.argument_invalid";
        if (RequiresArchive && RuntimeVersion.Length > 64) return DeploymentText.Prefix + ".error.runtime_version_invalid";
        if (RequiresImageReference)
        {
            if (string.IsNullOrWhiteSpace(ImageReference)) return DeploymentText.Prefix + ".error.image_required";
            if (!HasExplicitImageVersion(ImageReference)) return DeploymentText.Prefix + ".error.image_version_required";
            return null;
        }
        if (string.IsNullOrWhiteSpace(ArchiveReferenceId)) return DeploymentText.Prefix + ".error.archive_required";
        if (SourceKind == ApplicationSourceKind.PythonProject && string.IsNullOrWhiteSpace(ProgramEntry))
            return DeploymentText.Prefix + ".error.entry_required";
        return null;
    }

    private string? ValidateRuntime()
    {
        if (ParsePort(ContainerPort) is null) return DeploymentText.Prefix + ".error.container_port_invalid";
        if (!string.IsNullOrWhiteSpace(HostPort) && ParsePort(HostPort) is null)
            return DeploymentText.Prefix + ".error.host_port_invalid";
        // HTTP readiness needs a loopback publish to probe, so a host port becomes mandatory.
        if (IsReadinessHttp && IsWebWorkload && string.IsNullOrWhiteSpace(HostPort))
            return DeploymentText.Prefix + ".error.host_port_required_for_http";
        if (IsReadinessHttp && !HealthCheckPath.TrimStart().StartsWith('/'))
            return DeploymentText.Prefix + ".error.health_path_invalid";
        return null;
    }

    private string? ValidateConfiguration()
    {
        // Volumes and configuration are optional. Their builders use null to express an omitted
        // optional value, so only ask them to validate after the operator has supplied a line.
        // Without this guard, opening this step with its placeholder-only editors reports the
        // example format as invalid even though nothing will be sent to the server.
        if (SplitLines(VolumesText).Length > 0 && BuildVolumes() is null)
            return DeploymentText.Prefix + ".error.volume_invalid";
        if ((SplitLines(ConfigText).Length > 0 || SplitLines(SecretConfigText).Length > 0)
            && BuildConfiguration() is null)
            return DeploymentText.Prefix + ".error.configuration_invalid";
        if (!string.IsNullOrWhiteSpace(CpuCores) && ParseDouble(CpuCores) is not (> 0 and <= 64))
            return DeploymentText.Prefix + ".error.cpu_invalid";
        if (!string.IsNullOrWhiteSpace(MemoryMegabytes) && ParseLong(MemoryMegabytes) is not (>= 16 and <= 65536))
            return DeploymentText.Prefix + ".error.memory_invalid";
        if (!string.IsNullOrWhiteSpace(PidsLimit) && ParsePort(PidsLimit) is null)
            return DeploymentText.Prefix + ".error.pids_invalid";
        return null;
    }

    private string? ValidateProxy()
    {
        if (string.IsNullOrWhiteSpace(SiteId)) return null;
        if (SiteId.Length > 128 || !SiteId.All(char.IsAsciiLetterOrDigit))
            return DeploymentText.Prefix + ".error.site_invalid";
        if (string.IsNullOrWhiteSpace(HostPort)) return DeploymentText.Prefix + ".error.site_requires_host_port";
        return null;
    }

    /// <summary>A deployment needs a source even when the source steps were skipped by an edit intent.</summary>
    private string? ValidatePreviewReadiness()
    {
        if (!PublishesRevision) return null;
        if (RequiresImageReference && string.IsNullOrWhiteSpace(ImageReference))
            return DeploymentText.Prefix + ".error.image_required";
        if (RequiresArchive && string.IsNullOrWhiteSpace(ArchiveReferenceId))
            return DeploymentText.Prefix + ".error.archive_required";
        return IsRevision ? null : ValidateRuntime();
    }

    private void RefreshPreview()
    {
        var site = NullIfBlank(SiteId) ?? Localize(DeploymentText.Prefix + ".preview_site_none");
        var kind = Localize(DeploymentText.Enum(DeploymentText.SourcePrefix, SourceKind));
        var readiness = Localize(DeploymentText.Enum(DeploymentText.ReadinessPrefix, ReadinessLevel));
        var lines = new List<DeploymentMessage> { Message(DeploymentText.Prefix + ".preview_name", Name.Trim()) };
        if (PublishesRevision)
        {
            var source = BuildSource();
            lines.Add(Message(DeploymentText.Prefix + ".preview_source", kind, source.ImageReference ?? ArchiveFileName));
            if (source.BaseImage is { } image) AddField("base_image", image);
            if (source.RuntimeVersion is { } runtime) AddField("runtime_version", runtime);
            if (source.ProgramEntry is { } entry) AddField("entry_point", entry);
            if (source.SelfContained) lines.Add(Message(DeploymentText.Prefix + ".field.self_contained"));
            if (source.Arguments is { } args)
                AddField("arguments", string.Join("\n", args.Select((arg, index) => $"{index + 1}. “{arg}”")));
        }
        else lines.Add(Message(DeploymentText.Prefix + ".preview_kind", kind));

        AddField("workload", Localize(DeploymentText.Enum(DeploymentText.WorkloadPrefix, WorkloadKind)));
        lines.Add(ParseOptionalPort(HostPort) is { } port
            ? Message(DeploymentText.Prefix + ".preview_endpoint", BindAddress, port, ContainerPort.Trim())
            : Message(DeploymentText.Prefix + ".preview_unpublished", ContainerPort.Trim()));
        if (IsReadinessHttp) lines.Add(Message(DeploymentText.Prefix + ".preview_readiness", readiness, HealthCheckPath.Trim()));
        else AddField("readiness", readiness);
        var limits = BuildLimits();
        if (limits?.CpuCores is { } cpu) AddField("cpu", cpu);
        if (limits?.MemoryBytes is { } memory) AddField("memory", memory / (1024 * 1024));
        if (limits?.PidsLimit is { } pids) AddField("pids", pids);
        lines.AddRange([
            Message(DeploymentText.Prefix + ".preview_volumes", SplitLines(VolumesText).Length),
            Message(DeploymentText.Prefix + ".preview_configuration",
                SplitLines(ConfigText).Length, SplitLines(SecretConfigText).Length),
            Message(DeploymentText.Prefix + ".preview_site", site),
        ]);
        PreviewText = DeploymentMessage.Join("\n", [.. lines]);

        void AddField(string field, object value) => lines.Add(Message(DeploymentText.Prefix + ".preview_field",
            Localize(DeploymentText.Prefix + ".field." + field), value));
    }

    partial void OnErrorTextChanged(DeploymentMessage value) => OnPropertyChanged(nameof(HasError));

    partial void OnStatusTextChanged(DeploymentMessage value) => OnPropertyChanged(nameof(HasStatus));

    private static bool IsExpected(Exception exception) => exception
        is ApplicationDeploymentClientException or HttpRequestException or InvalidOperationException
        or IOException or UnauthorizedAccessException or TaskCanceledException;

    private DeploymentMessage Describe(Exception exception) => exception switch
    {
        ApplicationDeploymentClientException failure => Message(failure.ProblemCode),
        _ => Message(DeploymentText.Prefix + ".error.transport"),
    };

    private static string[] SplitLines(string text) => string.IsNullOrWhiteSpace(text)
        ? []
        : [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>One argument per line. An empty editor means no arguments, not an empty argument.</summary>
    private IReadOnlyList<string>? ParseArguments()
    {
        return string.IsNullOrEmpty(ArgumentsText) ? null : ArgumentsText.Replace("\r\n", "\n").Split('\n');
    }

    private static string? NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int? ParsePort(string value) => int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var parsed)
        && parsed is >= 1 and <= 65535 ? parsed : null;

    private static int? ParseOptionalPort(string value) => string.IsNullOrWhiteSpace(value) ? null : ParsePort(value);

    /// <summary>Matches the deployment contract: Docker's implicit and explicit latest are both floating.</summary>
    private static bool HasExplicitImageVersion(string value)
    {
        var reference = value.Trim();
        var separator = reference.LastIndexOf(':');
        return separator > reference.LastIndexOf('/') && separator < reference.Length - 1
            && !reference[(separator + 1)..].Equals("latest", StringComparison.OrdinalIgnoreCase);
    }

    private static double? ParseDouble(string value) => double.TryParse(value?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var parsed) ? parsed : null;

    private static long? ParseLong(string value) => long.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var parsed) ? parsed : null;
}
