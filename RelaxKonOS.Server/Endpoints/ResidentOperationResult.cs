using RelaxKonOS.Server.Residency;

namespace RelaxKonOS.Server.Endpoints;

internal sealed class ResidentOperationResult(string moduleId, IResult result, Func<Task<bool>>? canDeliver = null) : IResult
{
    public async Task ExecuteAsync(HttpContext context)
    {
        var request = context.RequestAborted;
        using var lease = await context.RequestServices.GetRequiredService<IResidentModuleWorkLeaseSource>()
            .AcquireAsync(moduleId, request);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(request, lease.Stopping);
        stopping.Token.ThrowIfCancellationRequested();
        context.RequestAborted = stopping.Token;
        try
        {
            var response = canDeliver == null || await canDeliver() ? result : Results.Forbid();
            stopping.Token.ThrowIfCancellationRequested();
            await response.ExecuteAsync(context);
        }
        finally { context.RequestAborted = request; }
    }
}
