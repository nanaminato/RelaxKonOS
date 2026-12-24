namespace RelaxKonOS.Protocol.Docker;

/// <summary>Compose input kept structured at the API boundary; it is never treated as shell input.</summary>
public sealed record DockerStackDefinitionDto(string Name, string ComposeYaml);
/// <summary>The impact of one whole-project action on the observed Engine.</summary>
public sealed record DockerStackActionReview(string ProjectName, string Action, string Revision,
    int Containers, int Networks, int Volumes, string ReviewId);

public sealed record DockerStackActionRequest(string ExpectedRevision, string ReviewId, bool Confirmed);

/// <summary>
/// Compose project reported by the local Docker CLI.  The source location is deliberately
/// included so an operator can audit and open the Compose file in RemoteExplorer.
/// </summary>
public sealed record DockerStackDto(string Name, string Status, string ConfigFiles, string ConfigDirectory);

/// <summary>A Compose-managed container, grouped by its Compose service.</summary>
public sealed record DockerStackServiceDto(string Service, string Container, string Image, string State, string Status);
