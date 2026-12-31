using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

// Login evidence belongs to one frpc process. It does not prove that a proxy is reachable.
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
        if (line.Contains("connect to server error:", StringComparison.OrdinalIgnoreCase))
            return FrpcLoginState.ConnectionFailed;
        if (line.Contains("login to server failed", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("authentication failed", StringComparison.OrdinalIgnoreCase))
            return FrpcLoginState.AuthenticationFailed;
        return line.Contains("login to server success", StringComparison.OrdinalIgnoreCase)
            ? FrpcLoginState.Connected : FrpcLoginState.Unknown;
    }

    private static string Describe(FrpcLoginState signal) => signal switch
    {
        FrpcLoginState.AuthenticationFailed => "FRP authentication failed.",
        FrpcLoginState.ConnectionFailed => "FRP connection failed.",
        FrpcLoginState.Connected => "FRP connected.",
        _ => "FRP runtime activity."
    };
}
