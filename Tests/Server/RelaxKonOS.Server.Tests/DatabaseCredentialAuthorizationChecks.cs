extern alias desktopclient;

using System.Reflection;
using desktopclient::RelaxKonOS.Client.Services.Auth;
using desktopclient::RelaxKonOS.Client.Services.Databases;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Databases;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.ServerModule.Database.Contracts;

internal sealed class DatabaseCredentialAuthorizationChecks : IDatabaseQueryHost, IDatabaseQueries, IHostElevationSessionStore
{
    private readonly Guid instance = Guid.NewGuid();
    private bool elevated = true;
    private Action? afterRead;

    public Task<PostgreSqlState> ReadPostgreSqlAsync(Guid? id, CancellationToken token)
    {
        afterRead?.Invoke();
        return Task.FromResult(new PostgreSqlState(true, true, true, "18", 1, instance, 5432, true, true, null, null, null));
    }
    public Task<PostgreSqlState> ReadPostgreSqlMaintenancePlanAsync(CancellationToken token) => ReadPostgreSqlAsync(null, token);
    public Task<PostgreSqlState> ReadPostgreSqlMigrationPlanAsync(CancellationToken token) => ReadPostgreSqlAsync(null, token);
    public Task<MySqlState> ReadMySqlAsync(CancellationToken token)
    {
        afterRead?.Invoke();
        return Task.FromResult(new MySqlState(true, 1, true, instance, true, true, null, null, null));
    }

    public bool IsGranted(ClaimsPrincipal user, HostElevationCapability capability, string target) => elevated;
    public void Revoke(ClaimsPrincipal user) => throw new NotSupportedException();
    public DateTimeOffset Grant(ClaimsPrincipal user, HostElevationCapability capability, string target,
        bool descendants, string method, string? correlationId = null) => throw new NotSupportedException();

    internal static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var fixture = new DatabaseCredentialAuthorizationChecks();
            var live = true;
            var control = true;
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root.FullName });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
            builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options,
                (_, manage) => live && (!manage || control)));
            builder.Services.AddSingleton<IDatabaseQueries>(fixture);
            builder.Services.AddSingleton<IDatabaseQueryHost>(fixture);
            builder.Services.AddSingleton<IHostElevationSessionStore>(fixture);
            builder.Services.AddSingleton<PostgreSqlCredentialStore>();
            builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapDatabaseObservationEndpoints();
            app.MapDatabaseCredentialEndpoints();
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            client.DefaultRequestHeaders.Add("X-Test-Role", "controller");
            var login = DispatchProxy.Create<IAuthSession, LoopbackDesktopSession>();
            ((LoopbackDesktopSession)(object)login).BaseUrl = client.BaseAddress.AbsoluteUri;
            var postgresClient = new PostgreSqlClient(client, login);
            var mysqlClient = new MySqlClient(client, login);
            foreach (var route in new[] { MySqlRoutes.State, PostgreSqlRoutes.State, PostgreSqlRoutes.MigrationPlan, PostgreSqlRoutes.MaintenancePlan })
            {
                fixture.afterRead = () => live = false;
                using var denied = await client.GetAsync(route);
                if (denied.StatusCode != HttpStatusCode.Forbidden || (await denied.Content.ReadAsStringAsync()).Contains(fixture.instance.ToString()))
                    throw new Exception($"Stale database read on {route}");
                live = true;
                fixture.afterRead = null;
                using var ok = await client.GetAsync(route);
                if (!ok.IsSuccessStatusCode || ok.Headers.CacheControl?.NoStore != true) throw new Exception($"Failed read on {route}");
            }

            var store = app.Services.GetRequiredService<PostgreSqlCredentialStore>();
            var request = new PostgreSqlCredentialRequest(Guid.NewGuid(), fixture.instance, "Fixture-" + Guid.NewGuid() + "!");
            var checks = 0;
            try
            {
                await store.StageAsync(request, "progress-test", () => Task.FromResult(++checks == 1), default);
                throw new Exception("Published after losing control during flush");
            }
            catch (UnauthorizedAccessException) when (checks == 2) { }
            using var stop = new CancellationTokenSource();
            checks = 0;
            try
            {
                await store.StageAsync(request, "progress-test", () =>
                {
                    if (++checks == 2) stop.Cancel();
                    return Task.FromResult(true);
                }, stop.Token);
                throw new Exception("Published after cancellation");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            var secrets = Path.Combine(root.FullName, "data", "database-secrets");
            if (Directory.EnumerateFiles(secrets).Any()) throw new Exception("Unpublished file left behind");

            foreach (var route in new[] { PostgreSqlRoutes.Credentials, MySqlRoutes.Credentials })
            {
                async Task Check(PostgreSqlCredentialRequest payload, HttpStatusCode expected)
                {
                    using var response = await client.PostAsJsonAsync(route, payload);
                    if (response.StatusCode != expected || (await response.Content.ReadAsStringAsync()).Contains(payload.Password)
                        || expected == HttpStatusCode.OK && response.Headers.CacheControl?.NoStore != true)
                        throw new Exception($"Staging on {route} returned {response.StatusCode}, expected {expected}");
                }
                var count = Directory.GetFiles(secrets).Length;
                request = request with { Reference = Guid.NewGuid() };
                await Check(request with { InstanceId = Guid.NewGuid() }, HttpStatusCode.Conflict);
                fixture.afterRead = () => control = false;
                await Check(request, HttpStatusCode.Forbidden);
                control = true;
                fixture.afterRead = () => fixture.elevated = false;
                await Check(request, HttpStatusCode.Forbidden);
                fixture.elevated = true;
                fixture.afterRead = null;
                if (Directory.GetFiles(secrets).Length != count) throw new Exception("Denied staging wrote files");
                if (route == PostgreSqlRoutes.Credentials)
                    await postgresClient.StageCredentialAsync(request, default);
                else
                    await mysqlClient.StageCredentialAsync(request, default);
                await Check(request, HttpStatusCode.OK);
                if (Directory.GetFiles(secrets).Length != count + 1 ||
                    store.Read(request.Reference, fixture.instance, "progress-test") != request.Password ||
                    Directory.GetFiles(secrets).Any(file => File.ReadAllText(file).Contains(request.Password)))
                    throw new Exception("Credential publication mismatch");
            }
            await app.StopAsync();
            Console.WriteLine("PASS both desktop database clients staged over Kestrel, encrypted file reread and exact replay verified.");
            Console.WriteLine("Database read revocation (4), staging revocation, elevation loss, instance mismatch, replay (2 engines), flush cancellation and cleanup passed.");
        }
        finally { root.Delete(true); }
    }
}
