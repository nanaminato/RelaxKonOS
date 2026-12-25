using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

/// <summary>Keep standalone writes outside application and Compose ownership boundaries.</summary>
internal static class DockerApplicationResourcePolicy
{
    public const string ManagedResource = DockerStackProblem.ApplicationResourceManaged;

    public static bool IsReservedName(string? name) => DockerStackValidation.IsApplicationResourceName(name);

    public static void RequireUnmanagedProject(string name)
    {
        if (IsReservedName(name)) throw new DockerStackException(ManagedResource);
    }

    public static bool IsManagedContainer(DockerContainerDetailsDto container) => IsManaged(container.Name, container.Labels);

    internal static bool IsOwnedLabel(string key) =>
        key.StartsWith("relaxkonos.", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("com.docker.compose.", StringComparison.OrdinalIgnoreCase);

    private static bool IsManaged(string name, IReadOnlyDictionary<string, string> labels) =>
        IsReservedName(name)
        || labels.TryGetValue(ApplicationDeploymentValidation.OwnerLabel, out var owner) && owner == ApplicationDeploymentValidation.OwnerValue
        || labels.TryGetValue(DockerStackValidation.ComposeProjectLabel, out var project) && IsReservedName(project);
}
