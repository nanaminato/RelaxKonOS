namespace RelaxKonOS.PrivilegedHelper;

// Login evidence belongs to one frpc process. It does not prove that a proxy is reachable.
internal enum FrpcLoginState { Unknown, Connected, Failed }

internal sealed class FrpcLogin
{
    internal FrpcLoginState State { get; private set; }

    internal string Observe(string line)
    {
        var signal = Read(line);
        if (signal != FrpcLoginState.Unknown) State = signal;
        return Describe(signal);
    }

    private static FrpcLoginState Read(string line)
    {
        if (line.Contains("login to server failed", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("authentication failed", StringComparison.OrdinalIgnoreCase))
            return FrpcLoginState.Failed;
        return line.Contains("login to server success", StringComparison.OrdinalIgnoreCase)
            ? FrpcLoginState.Connected : FrpcLoginState.Unknown;
    }

    private static string Describe(FrpcLoginState signal) => signal switch
    {
        FrpcLoginState.Failed => "FRP authentication failed.",
        FrpcLoginState.Connected => "FRP connected.",
        _ => "FRP runtime activity."
    };
}
