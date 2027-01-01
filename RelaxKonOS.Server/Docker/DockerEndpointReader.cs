using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Docker;

internal sealed record DockerEndpointReader(
    Func<ObservationScope, bool, CancellationToken, Task<DockerReadGrant?>> Authorize,
    Func<string, IDockerEngineService> Pin)
{
    internal static DockerEndpointReader Local(IServiceProvider services)
    {
        var engine = services.GetRequiredService<IDockerEngineService>();
        return new((scope, status, ct) => status
            ? LocalDockerInventoryReader.AuthorizeServiceAsync(engine, scope, ct)
            : LocalDockerInventoryReader.AuthorizeAsync(engine, scope, services.GetService<DockerApiHealth>(), ct),
            endpoint => engine is DockerCliEngineService cli ? cli.PinRead(endpoint)
                : throw new DockerReadException("docker.endpoint_unsupported"));
    }
}
