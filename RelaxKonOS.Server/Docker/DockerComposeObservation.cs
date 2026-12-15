using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Server.Docker;

internal sealed record DockerInventorySnapshot(
    Observation<ObservedResource<DockerResourceItem>> Resources,
    Observation<ObservedResource<DockerProjectItem>> Projects);

internal sealed record DockerProjectMember(string ContainerRef, string? Service, string State);
internal sealed record DockerProjectItem(string? Name, IReadOnlyList<DockerProjectMember> Members,
    bool AssociationConflict, IReadOnlyList<string> MissingInputs);

internal sealed partial class DockerEngineObservation
{
    private sealed record Candidate(string? Name, string? Service, string Group,
        bool HasRoot, bool HasFiles, ObservedResource<DockerResourceItem> Resource);

    // Project labels describe running or stopped members, never an authorized source directory.
    // Without a root and ordered file evidence even same-name containers remain independent.
    private Observation<ObservedResource<DockerProjectItem>> ObserveProjects(ObservationSummary inventory,
        IReadOnlyList<EngineFact> facts, IReadOnlyList<ObservedResource<DockerResourceItem>> resources,
        CancellationToken ct)
    {
        var source = inventory.Sources.Single(s => s.SourceId == "docker.container");
        var summary = ObservationSummary.Create(inventory.ObservedAtUtc, [source]);
        if (source.Status != ObservationSourceStatus.Succeeded) return new(summary, []);

        var candidates = new List<Candidate>();
        for (int i = 0; i < facts.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (facts[i] is not { Kind: EngineResourceKind.Container, Compose: { } hint }) continue;
            var resource = resources[i];
            var name = LabelName(hint.Project);
            var service = LabelName(hint.Service);
            bool root = !string.IsNullOrWhiteSpace(hint.WorkingDirectory);
            bool files = !string.IsNullOrWhiteSpace(hint.OrderedFiles);
            var group = name != null && root && files && service != null
                ? Digest("compose.hint", name, hint.WorkingDirectory, hint.OrderedFiles)
                : Digest("compose.single", resource.ResourceKey);
            candidates.Add(new(name, service, group, root, files, resource));
        }

        var conflicts = candidates.Where(c => c.Name != null).GroupBy(c => c.Name, StringComparer.Ordinal)
            .Where(g => g.Select(c => c.Group).Distinct().Skip(1).Any()).Select(g => g.Key).ToHashSet();
        var projects = new List<ObservedResource<DockerProjectItem>>();
        foreach (var group in candidates.GroupBy(c => c.Group))
        {
            ct.ThrowIfCancellationRequested();
            var ordered = group.OrderBy(c => c.Resource.ResourceKey, StringComparer.Ordinal).ToArray();
            var first = ordered[0];
            var conflict = first.Name == null || first.Service == null || conflicts.Contains(first.Name);
            var missing = new List<string> { "authorized_source", "render_inputs" };
            if (!first.HasRoot) missing.Add("working_directory_hint");
            if (!first.HasFiles) missing.Add("ordered_files_hint");
            if (first.Service == null) missing.Add("service_hint");
            if (first.Name == null) missing.Add("project_hint");

            var members = ordered.Select(c => new DockerProjectMember(c.Resource.ResourceKey, c.Service,
                c.Resource.Value.State)).ToArray();
            var key = Digest("compose.project", group.Key, members.Select(m => m.ContainerRef).ToArray());
            var revision = Digest(key, conflict, ordered.Select(c => c.Resource.Revision).ToArray());
            var reason = conflict ? "association_conflict" : "source_unverified";
            projects.Add(new("docker.compose", key, "native", revision,
                new(first.Name, members, conflict, missing),
                [new("deploy", ActionAvailability.Denied, reason),
                 new("remove", ActionAvailability.Denied, reason)]));
        }
        return new(summary, projects.OrderBy(p => p.ResourceKey, StringComparer.Ordinal).ToArray());
    }

    private static string? LabelName(string text) =>
        text is { Length: > 0 and <= 128 } && char.IsAsciiLetterOrDigit(text[0]) &&
        text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') ? text : null;
}
