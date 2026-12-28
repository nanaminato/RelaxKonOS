using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Server.Databases;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.ServerModule.Database.Contracts;

internal static class InstallationAuthorizationChecks
{
    internal static async Task RunAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        var live = true;
        builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(
            options, (_, control) => live && !control));
        builder.Services.AddSingleton<IServerModeResolver, ProgressTestMode>();
        // A rejected request must not resolve any service that can access a receipt,
        // accept an upload, stage credentials or begin a privileged operation.
        void Guard<T>() where T : class =>
            builder.Services.AddSingleton<T>(_ => throw new InvalidOperationException(typeof(T).Name));
        Guard<InstallationCoordinator>();
        Guard<InstallationFileReferenceStore>();
        Guard<IHostElevationSessionStore>();
        Guard<PostgreSqlCredentialStore>();
        Guard<IDatabaseQueryHost>();

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapInstallationEndpoints();
        app.MapDatabaseCredentialEndpoints();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        client.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        const InstallationServiceId database = InstallationServiceId.PostgreSql;
        foreach (var path in new[]
        {
            InstallationApiRoutes.Start(database, InstallationOperationKind.Configure),
            InstallationApiRoutes.FileReference(InstallationServiceId.Frp),
            InstallationApiRoutes.Package(InstallationServiceId.Mihomo),
            InstallationApiRoutes.Cancel(Guid.NewGuid()),
            PostgreSqlRoutes.Credentials, MySqlRoutes.Credentials
        })
        {
            using var response = await client.PostAsJsonAsync(path, new { });
            if (response.StatusCode != HttpStatusCode.Forbidden)
                throw new Exception($"Installation write survived controller handoff: {path}, {response.StatusCode}");
        }
        live = false;
        foreach (var path in new[] { InstallationApiRoutes.Operation(Guid.NewGuid()), InstallationApiRoutes.Active(database) })
        {
            using var response = await client.GetAsync(path);
            if (response.StatusCode != HttpStatusCode.Forbidden)
                throw new Exception($"Expired installation session: {path}, {response.StatusCode}");
        }
        Console.WriteLine("PASS six installation and credential writes after handoff, two expired receipt reads denied.");
    }
}
