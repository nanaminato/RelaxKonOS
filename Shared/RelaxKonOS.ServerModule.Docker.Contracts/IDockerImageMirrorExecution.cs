namespace RelaxKonOS.ServerModule.Docker.Contracts;

public interface IDockerImageMirrorExecution
{
    string Resolve(string endpoint, string imageReference);
}
