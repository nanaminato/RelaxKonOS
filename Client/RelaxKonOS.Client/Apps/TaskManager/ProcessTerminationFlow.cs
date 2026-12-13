using RelaxKonOS.Protocol.SystemMonitor;

namespace RelaxKonOS.Client.Apps.TaskManager;

/// <summary>Only an explicit permission failure may escalate a termination request.</summary>
internal static class ProcessTerminationFlow
{
    public static async Task<KillProcessResultDto> ExecuteAsync(bool administratorMode,
        Func<bool, Task<KillProcessResultDto>> terminate,
        Func<Func<Task<KillProcessResultDto>>, Task<KillProcessResultDto>> withElevation,
        Func<bool> isCurrent, Func<Exception, bool>? isGrantRequired = null)
    {
        void RequireCurrent()
        {
            if (!isCurrent()) throw new OperationCanceledException();
        }

        var elevatedAttempt = 0;
        async Task<KillProcessResultDto> Attempt(bool elevated)
        {
            RequireCurrent();
            if (elevated && Interlocked.Exchange(ref elevatedAttempt, 1) != 0)
                throw new InvalidOperationException("Process termination already submitted.");
            KillProcessResultDto result;
            try { result = await terminate(elevated); }
            catch (Exception error) when (elevated && isGrantRequired?.Invoke(error) == true)
            {
                // Only the broker's explicit pre-execution rejection permits a fresh grant.
                Interlocked.Exchange(ref elevatedAttempt, 0);
                throw;
            }
            RequireCurrent();
            return result;
        }

        RequireCurrent();
        if (!administratorMode)
        {
            var result = await Attempt(false);
            if (result is not { Success: false, RequiresElevation: true, ProblemCode: "process.permission_denied" })
                return result;
        }
        RequireCurrent();
        var receipt = await withElevation(() => Attempt(true));
        RequireCurrent();
        return receipt;
    }
}
