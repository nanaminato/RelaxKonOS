namespace RelaxKonOS.ServerModule.Docker.Contracts;

public sealed record DockerEngineProxyState(string HttpProxy, string HttpsProxy, string NoProxy);
