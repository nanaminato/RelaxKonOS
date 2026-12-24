using RoyalTerminal.Terminal;

namespace RelaxKonOS.Server.Terminal;

public interface IUserTerminalPtyFactory
{
    IPty Create(UserExecution.UserExecutionContext context, bool administrator);
}

/// <summary>Select a PTY for the authenticated hub owner, independent of the SignalR transport.</summary>
public sealed class PlatformPtyFactory(IServiceScopeFactory scopes, HostMode.IServerModeResolver mode,
    UserExecution.UserExecutionBackendSelection userExecution, Privileged.PrivilegedHelperOptions helper,
    IPtyFactory local) : IUserTerminalPtyFactory
{
    public IPty Create(UserExecution.UserExecutionContext context, bool administrator)
    {
        using var scope = scopes.CreateScope();
        if (administrator && mode.Mode == RelaxKonOS.Protocol.Common.ServerMode.User && OperatingSystem.IsWindows())
            return new WindowsUserTerminalPty(context,
                scope.ServiceProvider.GetRequiredService<UserExecution.WindowsNamedPipeUserExecutionTransport>());
        // In-process whenever the process already is the effective user: User Mode has always worked
        // that way, and the local-identity backend is only permitted while that equality holds.
        if (mode.Mode != RelaxKonOS.Protocol.Common.ServerMode.System || userExecution.Backend == RelaxKonOS.Server.UserExecution.UserExecutionBackend.LocalIdentity)
            return new LocalUserTerminalPty(local.Create(), context);
        if (userExecution.Backend != RelaxKonOS.Server.UserExecution.UserExecutionBackend.Helper)
            throw new InvalidOperationException("User terminal execution is disabled.");
        if (OperatingSystem.IsWindows())
            return new WindowsUserTerminalPty(context,
                scope.ServiceProvider.GetRequiredService<RelaxKonOS.Server.UserExecution.WindowsNamedPipeUserExecutionTransport>());
        if (OperatingSystem.IsLinux()) return new LinuxUserTerminalPty(context, helper);
        throw new PlatformNotSupportedException("System Mode user terminals are not implemented on this platform.");
    }
}
