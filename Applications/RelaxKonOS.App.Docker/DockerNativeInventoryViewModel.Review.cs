using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.App.Docker;

public sealed partial class DockerNativeInventoryViewModel
{
    private DockerInventoryRow? editing;
    private CancellationTokenSource? reviewing;
    private ComposePreview? preview;
    private string? problem;
    private long draftVersion;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenSourceCommand))]
    private DockerInventoryRow? selectedProject;
    [ObservableProperty] private string sourceRoot = "";
    [ObservableProperty] private string composeFiles = "";
    [ObservableProperty] private string environmentFiles = "";
    [ObservableProperty] private string profiles = "";

    public bool Editing => editing != null;
    public string ProjectName => editing?.Name ?? "";
    public bool CanBrowse => files != null && owner != null;
    public string ReviewStatus => reviewing != null ? text.Get("docker.review.loading") :
        problem != null ? text.Get(problem) :
        preview?.ExpiresAt is { } expires ? text.Format("docker.review.ready", expires.ToLocalTime()) :
        preview != null ? string.Join("\n", preview.Issues.Select(IssueLabel).Distinct()) : "";

    public IReadOnlyList<string> Impacts => preview?.Services.Select(s => text.Format("docker.review.impact",
        s.Service, text.Get("docker.review." + s.Change), s.ExistingContainers, s.NamedMounts, s.PublishedPorts)).ToArray() ?? [];

    private string IssueLabel(string code) => text.Get(code switch
    {
        "variable_missing" or "interpolation_unverified" or "ambient_environment" or "environment_control_reserved"
            or "environment_syntax_unverified" or "environment_ambiguous" => "docker.review.variables",
        "profile_unverified" => "docker.review.profile_problem",
        "mount_unverified" or "resource_ownership_unverified" or "network_unverified" => "docker.review.storage",
        "build_context_unverified" or "external_input_unverified" => "docker.review.external",
        "inventory_incomplete" => "docker.native.partial",
        _ => "docker.review.invalid"
    });

    partial void OnSourceRootChanged(string value) => InvalidateReview();
    partial void OnComposeFilesChanged(string value) => InvalidateReview();
    partial void OnEnvironmentFilesChanged(string value) => InvalidateReview();
    partial void OnProfilesChanged(string value) => InvalidateReview();

    private bool CanOpenSource() => !retired && pending == null && !Editing && dispatch == null && !unresolved &&
        SelectedProject?.Target != null && Projects.Any(p => ReferenceEquals(p, SelectedProject));

    [RelayCommand(CanExecute = nameof(CanOpenSource))]
    private void OpenSource()
    {
        if (!CanOpenSource()) return;
        editing = SelectedProject;
        NotifyEditor();
    }

    [RelayCommand]
    private void CloseSource()
    {
        editing = null;
        InvalidateReview();
        SourceRoot = ComposeFiles = EnvironmentFiles = Profiles = "";
        NotifyEditor();
    }

    private void NotifyEditor()
    {
        OnPropertyChanged(nameof(Editing));
        OnPropertyChanged(nameof(ProjectName));
        OpenSourceCommand.NotifyCanExecuteChanged();
        NotifyReview();
    }

    private void InvalidateReview()
    {
        dispatch?.Cancel();
        intent = null;
        Confirmed = false;
        draftVersion++;
        var request = reviewing;
        reviewing = null;
        request?.Cancel();
        preview = null;
        problem = null;
        NotifyReview();
    }

    public void ExpireReview(DateTimeOffset now)
    {
        if (preview?.ExpiresAt is not { } expiry || now < expiry) return;
        InvalidateReview();
        problem = "docker.review.stale";
        NotifyReview();
    }

    private void NotifyReview()
    {
        OnPropertyChanged(nameof(ReviewStatus));
        OnPropertyChanged(nameof(Impacts));
        ReviewCommand.NotifyCanExecuteChanged();
        NotifyOperation();
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (files == null || owner == null || !Editing || retired) return;
        var version = draftVersion;
        try
        {
            if (files.IsSshSession || owner.Closed.IsCancellationRequested) throw new UnauthorizedAccessException();
            var result = await files.PickAsync(owner, new(text.Get("docker.review.root"), ServerFilePickerMode.SelectFolder));
            if (version != draftVersion || owner.Closed.IsCancellationRequested) return;
            if (files.IsSshSession || result.Status != AppCapabilityResult.Succeeded) throw new UnauthorizedAccessException();
            if (result.Path != null) SourceRoot = result.Path;
        }
        catch (Exception)
        {
            if (version != draftVersion) return;
            InvalidateReview();
            problem = "docker.review.denied";
            NotifyReview();
        }
    }

    private bool CanReview() => !retired && Editing && reviewing == null && dispatch == null && !unresolved &&
        !string.IsNullOrWhiteSpace(SourceRoot) && !string.IsNullOrWhiteSpace(ComposeFiles);

    private static string[] Lines(string value) => value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    [RelayCommand(CanExecute = nameof(CanReview), AllowConcurrentExecutions = true)]
    public async Task ReviewAsync(CancellationToken ct = default)
    {
        if (!CanReview() || editing?.Target is not { } target) return;
        InvalidateReview();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct, owner?.Closed ?? default);
        reviewing = request;
        NotifyReview();
        try
        {
            if (files?.IsSshSession == true) throw new UnauthorizedAccessException();
            request.Token.ThrowIfCancellationRequested();
            var choice = new ComposeSourceSelection(SourceRoot, Lines(ComposeFiles), Lines(EnvironmentFiles), Lines(Profiles));
            if (choice.Files.Length is 0 or > 16 || choice.EnvironmentFiles.Length > 16 || choice.Profiles.Length > 32 ||
                choice.EnvironmentFiles.Any(line => line.Contains('=')) ||
                choice.Files.Concat(choice.EnvironmentFiles).Any(line =>
                    line.Contains(':') || line.Split('/', '\\').Any(part => part is "" or "." or "..")))
                throw new DockerStackRequestException("docker.source_invalid");
            var source = await resources.SelectComposeSourceAsync(new(target, choice), request.Token);
            request.Token.ThrowIfCancellationRequested();
            source.OnDeserialized();
            if (source.ExpiresAt <= DateTimeOffset.UtcNow) throw new DockerStackRequestException("docker.source_conflict");
            var next = await resources.ReviewComposeSourceAsync(new(target, source.SourceRef), request.Token);
            request.Token.ThrowIfCancellationRequested();
            next.OnDeserialized();
            if (next.SourceRevision != source.SourceRevision || next.ExpiresAt > source.ExpiresAt ||
                next.ExpiresAt <= DateTimeOffset.UtcNow || source.ExpiresAt <= DateTimeOffset.UtcNow)
                throw new DockerStackRequestException("docker.source_conflict");
            if (reviewing == request)
            {
                preview = next;
                if (next.ReviewId is { } review && next.Issues.Count == 0)
                    intent = new(target, source.SourceRef, review);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (reviewing != request) return;
            if (error is InvalidOperationException)
            {
                Retire();
                return;
            }
            problem = error switch
            {
                UnauthorizedAccessException => "docker.review.denied",
                DockerStackRequestException { ProblemCode: "docker.source_conflict" or "docker.revision_required" } => "docker.review.stale",
                DockerStackRequestException { ProblemCode: "docker.source_invalid" } => "docker.review.invalid",
                _ => "docker.native.unavailable"
            };
        }
        finally
        {
            if (reviewing == request)
            {
                reviewing = null;
                NotifyReview();
            }
        }
    }
}
