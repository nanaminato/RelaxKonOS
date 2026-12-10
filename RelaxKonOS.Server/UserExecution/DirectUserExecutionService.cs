using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.HostMode;

namespace RelaxKonOS.Server.UserExecution;

/// <summary>Validates the User Mode direct channel without ever changing process identity.</summary>
public sealed class DirectUserExecutionService(IServerModeResolver serverMode) : IUserExecutionService
{
    public UserExecutionResult Validate(UserExecutionContext context, UserExecutionRequest request)
    {
        if (request.Version != UserExecutionProtocol.Version || request.OperationId is not { } id || id == Guid.Empty)
            return new UserExecutionResult(false, Error: "invalid user-execution request", ProblemCode: UserExecutionProblemCode.InvalidRequest);
        if (request.Identity != context.Identity)
            return new UserExecutionResult(false, Error: "user-execution identity mismatch", ProblemCode: UserExecutionProblemCode.IdentityMismatch);
        if (!Enum.IsDefined(request.Operation))
            return new UserExecutionResult(false, Error: "unsupported user-execution operation", ProblemCode: UserExecutionProblemCode.InvalidRequest);
        if (serverMode.Mode == ServerMode.System)
            return new UserExecutionResult(false, Error: "the System Mode user-execution Helper is not installed", ProblemCode: UserExecutionProblemCode.HelperUnavailable);
        if (context.Identity.Platform == HostPlatformKind.Windows && OperatingSystem.IsWindows())
            return context.Identity.StableIdentity == ServerProcessIdentity.CurrentStableIdentity()
                ? new UserExecutionResult(true) : new UserExecutionResult(false, ProblemCode: UserExecutionProblemCode.IdentityMismatch);
        if (context.Identity.Platform != HostPlatformKind.Linux)
            return new UserExecutionResult(false, Error: "User Mode execution is supported only on Linux", ProblemCode: UserExecutionProblemCode.UnsupportedPlatform);
        return new UserExecutionResult(true);
    }
}
