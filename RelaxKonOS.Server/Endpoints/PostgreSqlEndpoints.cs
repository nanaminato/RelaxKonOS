using RelaxKonOS.ServerModule.Database.Contracts;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Server.Components;

namespace RelaxKonOS.Server.Endpoints;

public static class PostgreSqlEndpoints
{
    internal static void MapPostgreSqlObservationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(PostgreSqlRoutes.State, async (IDatabaseQueries queries, Guid? instance, CancellationToken ct) =>
        {
            try { return Results.Ok(await queries.ReadPostgreSqlAsync(instance, ct)); }
            catch (ComponentLifecycleException ex) { return Results.Problem(statusCode: 503, extensions: new Dictionary<string, object?> { ["code"] = ex.ProblemCode }); }
        }).ProtectDatabaseRead();
        app.MapGet(PostgreSqlRoutes.MaintenancePlan, async (IDatabaseQueryHost queries, CancellationToken ct) =>
        {
            try { return Results.Ok(await queries.ReadPostgreSqlMaintenancePlanAsync(ct)); }
            catch(ComponentLifecycleException ex) {return Results.Problem(statusCode:503,extensions:new Dictionary<string,object?>{{"code",ex.ProblemCode}});}
        }).ProtectDatabaseRead();
        app.MapGet(PostgreSqlRoutes.MigrationPlan, async (IDatabaseQueryHost queries, CancellationToken ct) =>
        {
            try { return Results.Ok(await queries.ReadPostgreSqlMigrationPlanAsync(ct)); }
            catch(ComponentLifecycleException ex) {return Results.Problem(statusCode:503,extensions:new Dictionary<string,object?>{{"code",ex.ProblemCode}});}
        }).ProtectDatabaseRead();
    }
}
