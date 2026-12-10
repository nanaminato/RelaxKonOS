namespace RelaxKonOS.ServerModule.Tunnels.Contracts;

public sealed class TunnelValidationException(string problemCode) : Exception(problemCode) { public string ProblemCode { get; } = problemCode; }
