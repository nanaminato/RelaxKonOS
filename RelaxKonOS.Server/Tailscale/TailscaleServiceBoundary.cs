using System.Security.Claims;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.ServerModule.Tailscale.Contracts;

namespace RelaxKonOS.Server.Tailscale;

// A retained faulted Task must not hold stack frames from a collectible module generation.
// Keep the residency gate inside this boundary so the wrapper never owns a coordinator instance.
internal static class TailscaleServiceBoundary
{
    private static async Task<T> Call<T>(Func<Task<T>> invoke, CancellationToken ct)
    {
        try { return await invoke().ConfigureAwait(false); }
        catch (OperationCanceledException) { throw new OperationCanceledException(ct); }
        catch (ModuleUnavailableException error)
        {
            throw new ModuleUnavailableException(error.Code, error.RetryAfterSeconds, "Tailscale is unavailable.");
        }
        catch (TailscaleControlException error) when (error.StatusCode is >= 400 and <= 599 &&
            error.ProblemCode is { Length: <= 128 } code && code.StartsWith("tailscale.", StringComparison.Ordinal) &&
            code.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            throw new TailscaleControlException(error.StatusCode, error.ProblemCode);
        }
        catch (Exception) { throw new TailscaleControlException(503, "tailscale.operation_unavailable"); }
    }

    internal sealed class Control(ITailscaleControl gate) : ITailscaleControl
    {
        public Task<TailscaleControlSnapshot> ReadAsync(ClaimsPrincipal principal, CancellationToken ct) =>
            Call(() => gate.ReadAsync(principal, ct), ct);
        public Task<TailscaleOperation> PrepareAsync(ClaimsPrincipal principal, TailscalePrepareRequest request, CancellationToken ct) =>
            Call(() => gate.PrepareAsync(principal, request, ct), ct);
        public Task<TailscaleOperation> ExecuteReviewedAsync(ClaimsPrincipal principal, TailscaleScopedExecution execution,
            Func<CancellationToken, Task<string>> revalidate, CancellationToken ct) =>
            Call(() => gate.ExecuteReviewedAsync(principal, execution, revalidate, ct), ct);
        public Task<TailscaleOperation> ExecuteAsync(ClaimsPrincipal principal, Guid operationId, bool confirmed, CancellationToken ct) =>
            Call(() => gate.ExecuteAsync(principal, operationId, confirmed, ct), ct);
        public Task<TailscaleOperation> GetAsync(ClaimsPrincipal principal, Guid operationId, CancellationToken ct) =>
            Call(() => gate.GetAsync(principal, operationId, ct), ct);
        public Task<TailscaleRecoverySnapshot> ReadRecoveryAsync(ClaimsPrincipal principal, Guid operationId, CancellationToken ct) =>
            Call(() => gate.ReadRecoveryAsync(principal, operationId, ct), ct);
        public Task<TailscaleOperation> CloseReviewedAsync(ClaimsPrincipal principal, Guid operationId,
            Func<string, DateTimeOffset, CancellationToken, Task<bool>> verify, CancellationToken ct) =>
            Call(() => gate.CloseReviewedAsync(principal, operationId, verify, ct), ct);
        public Task<TailscaleOperation> CloseAsync(ClaimsPrincipal principal, TailscaleCloseRequest request, CancellationToken ct) =>
            Call(() => gate.CloseAsync(principal, request, ct), ct);
    }

    internal sealed class Login(ITailscaleLogin gate) : ITailscaleLogin
    {
        public Task<TailscaleLoginOperation> PrepareAsync(ClaimsPrincipal principal, TailscaleLoginPrepareRequest request, CancellationToken ct) =>
            Call(() => gate.PrepareAsync(principal, request, ct), ct);
        public Task<TailscaleLoginOperation> ExecuteReviewedAsync(ClaimsPrincipal principal, TailscaleScopedExecution execution,
            Func<CancellationToken, Task<string>> revalidate, CancellationToken ct) =>
            Call(() => gate.ExecuteReviewedAsync(principal, execution, revalidate, ct), ct);
        public Task<TailscaleLoginOperation> ExecuteAsync(ClaimsPrincipal principal, Guid operationId, bool confirmed, CancellationToken ct) =>
            Call(() => gate.ExecuteAsync(principal, operationId, confirmed, ct), ct);
        public Task<TailscaleLoginOperation> GetAsync(ClaimsPrincipal principal, Guid operationId, CancellationToken ct) =>
            Call(() => gate.GetAsync(principal, operationId, ct), ct);
        public Task<TailscaleLoginChallengeResponse> ReadReviewedChallengeAsync(ClaimsPrincipal principal, Guid operationId, string scopeRef, CancellationToken ct) =>
            Call(() => gate.ReadReviewedChallengeAsync(principal, operationId, scopeRef, ct), ct);
        public Task<TailscaleLoginChallengeResponse> ReadChallengeAsync(ClaimsPrincipal principal, Guid operationId, CancellationToken ct) =>
            Call(() => gate.ReadChallengeAsync(principal, operationId, ct), ct);
        public Task<TailscaleLoginRecoverySnapshot> ReadRecoveryAsync(ClaimsPrincipal principal, Guid operationId, CancellationToken ct) =>
            Call(() => gate.ReadRecoveryAsync(principal, operationId, ct), ct);
        public Task<TailscaleLoginOperation> CloseReviewedAsync(ClaimsPrincipal principal, Guid operationId,
            Func<string, DateTimeOffset, CancellationToken, Task<bool>> verify, CancellationToken ct) =>
            Call(() => gate.CloseReviewedAsync(principal, operationId, verify, ct), ct);
        public Task<TailscaleLoginOperation> CloseAsync(ClaimsPrincipal principal, TailscaleLoginCloseRequest request, CancellationToken ct) =>
            Call(() => gate.CloseAsync(principal, request, ct), ct);
    }
}
