using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.ServerModule.Proxy.Contracts;

namespace RelaxKonOS.Server.Proxy.Mihomo;

internal sealed class MihomoDirectPublicationCode(ProxyExecutionCodeGate.Lease code, IMihomoDirectPublicationExecutor executor) : IDisposable
{
    internal static ProxyExecutionCodeGate BundledGate { get; } = new("direct-publication");
    internal const string EntryType = "RelaxKonOS.ServerModule.Proxy.MihomoDirectPublicationExecutor";
    private static readonly DirectPublicationProblems Problems = new(ProxyProblemCodes.RecoveryRequired, ProxyProblemCodes.ConfigApplyFailed,
        ProxyProblemCodes.ControllerUnavailable, ProxyProblemCodes.PrivilegedOperationUnavailable, ProxyProblemCodes.SystemProxyConflict);

    private IMihomoDirectPublicationExecutor? _execution = executor;

    internal static MihomoDirectPublicationCode Acquire(ProxyExecutionCodeGate gate)
    {
        var code = gate.Acquire();
        try
        {
            return new MihomoDirectPublicationCode(code, code.Create<IMihomoDirectPublicationExecutor>(EntryType));
        }
        catch
        {
            code.Dispose();
            throw;
        }
    }

    private IMihomoDirectPublicationExecutor Execution =>
        _execution ?? throw new ObjectDisposedException(nameof(MihomoDirectPublicationCode));

    internal Task<string?> PublishProfileAsync(DirectProfileExecution operation) =>
        RunAsync(() => Execution.PublishProfileAsync(operation, Problems));

    internal Task<string?> PublishSettingsAsync(DirectSettingsExecution operation) =>
        RunAsync(() => Execution.PublishSettingsAsync(operation, Problems));

    public void Dispose()
    {
        _execution = null;
        code.Dispose();
    }

    private static async Task<string?> RunAsync(Func<Task<string?>> publish)
    {
        try { return await publish(); }
        catch (RuntimePolicyException error) { throw new RuntimePolicyException(error.ProblemCode); }
        catch (InvalidDataException) { throw new InvalidDataException("Mihomo publication data could not be verified."); }
        catch (IOException) { throw new IOException("Mihomo publication file operation failed."); }
        catch (UnauthorizedAccessException) { throw new UnauthorizedAccessException("Mihomo publication access was denied."); }
        catch (ArgumentException) { throw new ArgumentException("Mihomo publication input was rejected."); }
        catch (ProxyControllerSecretException) { throw new ProxyControllerSecretException(); }
        catch (OperationCanceledException) { throw new OperationCanceledException(); }
        catch (Exception) { throw new InvalidOperationException("Mihomo direct publication execution failed."); }
    }
}
