namespace RelaxKonOS.Server.SystemPerformance;

/// <summary>Owns actual result execution after the service method has returned shared DTOs or bytes.</summary>
internal sealed class SystemPerformanceResult(IResult result, Func<Task<bool>>? current = null) : IResult
{
    internal SystemPerformanceResult WithAccess(Func<Task<bool>> check) => new(result, check);

    public async Task ExecuteAsync(HttpContext context)
    {
        var request = context.RequestAborted;
        request.ThrowIfCancellationRequested();
        using var work = await context.RequestServices.GetRequiredService<ISystemPerformanceWorkLeaseSource>().AcquireAsync(request);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(request, work.Stopping);
        stopping.Token.ThrowIfCancellationRequested();
        // Result implementations consume RequestAborted while serializing/writing; preserve the caller's token afterwards.
        context.RequestAborted = stopping.Token;
        try
        {
            if (current != null && !await current())
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await result.ExecuteAsync(context);
            stopping.Token.ThrowIfCancellationRequested();
        }
        finally { context.RequestAborted = request; }
    }
}
