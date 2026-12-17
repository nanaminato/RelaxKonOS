using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Endpoints;

// Isolated pilot endpoints for P4 continuous task listing and single-executor handoff.
internal static class ContinuousExecutionEndpoints
{
    private static readonly JsonSerializerOptions Wire = new(RelaxKonOsJsonOptions.Default)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    internal static void MapContinuousExecution(this IEndpointRouteBuilder app,
        Func<CancellationToken, Task<IReadOnlyList<ContinuousTaskDescriptor>>> listTasks)
    {
        app.MapGet(ContinuousExecutionRoutes.Tasks, async (HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Query.Count != 0) return Results.BadRequest();
            var tasks = await listTasks(ct);
            return Results.Ok(tasks);
        }).RequireAuthorization();

        app.MapPost(ContinuousExecutionRoutes.Handoff, async (HttpContext http,
            ContinuousTaskHandoffCoordinator coordinator, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Query.Count != 0 || !http.Request.HasJsonContentType()) return Results.BadRequest();
            try
            {
                var req = await http.Request.ReadFromJsonAsync<TaskHandoffRequest>(Wire, ct);
                if (req == null) return Results.BadRequest();
                req.OnDeserialized();
                var tasks = await listTasks(ct);
                var target = tasks.SingleOrDefault(t => t.TaskId == req.TaskId);
                if (target == null) return Results.NotFound();
                var receipt = await coordinator.HandoffAsync(target, req, ct);
                return receipt.Disposition == TaskHandoffDisposition.Blocked
                    ? Results.Conflict(receipt)
                    : Results.Ok(receipt);
            }
            catch (JsonException) { return Results.BadRequest(); }
        }).RequireAuthorization();
    }
}
