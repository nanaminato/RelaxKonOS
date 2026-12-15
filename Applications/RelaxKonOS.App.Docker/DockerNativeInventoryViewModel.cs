using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.App.Docker;

public sealed record DockerInventoryRow(string Name, string Category, string Detail, ComposeSourceTarget? Target = null);

// One instance belongs to one captured SDK connection. Retire it before switching identities.
public sealed partial class DockerNativeInventoryViewModel(IServerDockerResources resources, DockerText text,
    IServerFiles? files = null, IExternalAppWindowHandle? owner = null) : ObservableObject
{
    private CancellationTokenSource? pending;
    private DockerInventorySnapshot? snapshot;
    private bool retired;
    private bool failed;
    public DockerText Labels => new(text.Get);
    public string ResourceStatus => Status(snapshot?.Resources.Summary, Resources.Count);
    public string ProjectStatus => Status(snapshot?.Projects.Summary, Projects.Count);
    public IReadOnlyList<DockerInventoryRow> Resources { get; private set; } = [];
    public IReadOnlyList<DockerInventoryRow> Projects { get; private set; } = [];

    private string Status(ObservationSummary? summary, int count) => text.Get(
        pending != null ? "docker.status.loading" : failed ? "docker.native.unavailable" :
        summary?.Outcome switch
        {
            ObservationOutcome.Complete => count == 0 ? "docker.native.empty" : "docker.native.complete",
            ObservationOutcome.Partial => "docker.native.partial",
            ObservationOutcome.Unsupported => "docker.native.unsupported",
            ObservationOutcome.Unavailable => "docker.native.unavailable",
            _ => "docker.native.not_loaded"
        });

    [RelayCommand(AllowConcurrentExecutions = true)]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (retired) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var previous = pending;
        pending = request;
        previous?.Cancel();
        CloseSource();
        SelectedProject = null;
        failed = false;
        NotifyStatus();
        try
        {
            var next = await resources.ObserveInventoryAsync(request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (pending != request) return;
            next.OnDeserialized();
            snapshot = next;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception)
        {
            if (pending == request)
            {
                snapshot = null;
                failed = true;
            }
        }
        finally
        {
            if (pending == request)
            {
                pending = null;
                RefreshLocalization();
            }
        }
    }

    public void Retire()
    {
        retired = true;
        ForgetOperation();
        CloseSource();
        SelectedProject = null;
        var request = pending;
        pending = null;
        request?.Cancel();
        snapshot = null;
        failed = false;
        RefreshLocalization();
    }

    public void RefreshLocalization()
    {
        Resources = [];
        Projects = [];
        if (snapshot is { } data)
        {
            var containers = data.Resources.Items.Where(x => x.Value.Kind == EngineResourceKind.Container)
                .ToDictionary(x => x.ResourceKey, x => x.Value.Name, StringComparer.Ordinal);
            var coverage = data.Resources.Summary.Sources.SingleOrDefault(s => s.SourceId == "docker.container");
            var known = coverage is { Status: ObservationSourceStatus.Succeeded, Issues.Count: 0 };
            Resources = data.Resources.Items.OrderBy(x => x.Value.Kind).ThenBy(x => x.Value.Name, StringComparer.Ordinal)
                .Select(r => new DockerInventoryRow(r.Value.Name, text.Get(r.Value.Kind switch
                {
                    EngineResourceKind.Container => "docker.containers",
                    EngineResourceKind.Image => "docker.images",
                    EngineResourceKind.Network => "docker.networks",
                    EngineResourceKind.Volume => "docker.volumes",
                    _ => throw new InvalidDataException()
                }), r.Value.Kind != EngineResourceKind.Volume ? r.Value.State :
                    r.Value.VolumeConsumers.Count != 0 ? text.Format("docker.native.consumers",
                        string.Join(", ", r.Value.VolumeConsumers.Select(key => containers[key]))) :
                    text.Get(known ? "docker.native.no_consumers" : "docker.native.unknown_consumers"))).ToArray();
            Projects = data.Projects.Items.OrderBy(p => p.Value.Name, StringComparer.Ordinal)
                .Select(p => new DockerInventoryRow(p.Value.Name ?? text.Get("docker.native.unnamed"),
                    text.Get(p.Value.AssociationConflict ? "docker.native.conflict" :
                        p.Value.MissingInputs.Count > 0 ? "docker.native.missing" : "docker.native.read_only"),
                    string.Join("\n", p.Value.Members.Select(m =>
                        $"{m.Service ?? "—"} · {containers[m.ContainerRef]} · {m.State}")),
                    !p.Value.AssociationConflict && !string.IsNullOrWhiteSpace(p.Revision) &&
                    data.Resources.Summary.Outcome == ObservationOutcome.Complete &&
                    data.Projects.Summary.Outcome == ObservationOutcome.Complete
                        ? new ComposeSourceTarget(p.ResourceKey, p.Revision) : null)).ToArray();
        }
        OnPropertyChanged(nameof(Labels));
        OnPropertyChanged(nameof(Resources));
        OnPropertyChanged(nameof(Projects));
        NotifyEditor();
        NotifyStatus();
    }

    private void NotifyStatus()
    {
        OnPropertyChanged(nameof(ResourceStatus));
        OnPropertyChanged(nameof(ProjectStatus));
    }
}
