using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.UserExecution;
using Modules = RelaxKonOS.Server.Startup.ServerModules;
using Labels = RelaxKonOS.Server.ApplicationDeployments.ApplicationDeploymentValidation;

internal sealed class DeploymentLogChecks
{
    private readonly InMemoryUserRepository _users = new();
    private readonly Guid _subject = Guid.NewGuid();
    private readonly Guid _session = Guid.NewGuid();
    private readonly Guid _device = Guid.NewGuid();
    private readonly Guid _workspace = Guid.NewGuid();

    internal void Configure(IServiceCollection services)
    {
        _users.Add(new() { Id = _subject, SecurityVersion = 1 });
        services.AddSingleton<IUserRepository>(_users);
        services.AddSingleton<IUserExecutionContextResolver>(new EditorHttpChecks.CurrentUser(_subject));
        services.AddSingleton<SessionValidityService>();
        services.AddScoped<ObservationScopeFactory>();
    }

    internal void Attach(WebApplication app) => app.Use(async (http, next) =>
    {
        if (http.User.Identity is ClaimsIdentity { IsAuthenticated: true } claims &&
            (http.Request.Headers.ContainsKey("X-Log-Read") ||
             http.Request.Path.StartsWithSegments(RelaxKonOsEndpoints.ApplicationDeploymentLogsHubPath)))
            claims.AddClaims([new("sub", _subject.ToString()), new("sid", _session.ToString()),
                new("workspace_id", _workspace.ToString()), new("device_id", _device.ToString()),
                new("amr", "system"), new("auth_time", "1"), new("security_version", "1")]);
        await next();
    });

    internal void Revoke()
    {
        var user = _users.FindById(_subject)!;
        user.SecurityVersion++;
        _users.Update(user);
    }

    private readonly IDockerEngineService _engine = DispatchProxy.Create<IDockerEngineService, LogSource>();
    private string _engineId = "engine";

    internal void ConfigureRoutes(IServiceCollection services)
    {
        Configure(services);
        services.ConfigureHttpJsonOptions(options =>
        {
            foreach (var converter in RelaxKonOsJsonOptions.Default.Converters)
                options.SerializerOptions.Converters.Add(converter);
        });
        services.AddSingleton(Modules.CreateManaged(new HashSet<string> { Modules.ApplicationDeploymentsId }));
        services.AddSingleton<IResidentModuleWorkLeaseSource>(new TestResidentBackgroundLeases());
        services.AddSingleton<IObservabilitySanitizer>(new ObservabilitySanitizer(new ObservabilityOptions()));
        services.AddSingleton<ApplicationDeploymentLiveLogs>();
        services.AddSingleton(new DeploymentObservationEngine(_ => Task.FromResult(("fixture", _engineId)),
            endpoint => endpoint == "fixture" ? _engine : throw new InvalidOperationException()));
    }

    internal async Task VerifyAsync(Uri address, ApplicationDeploymentCatalogStore catalog, Guid id)
    {
        var source = (LogSource)(object)_engine;
        var container = new string('d', 64);
        var name = Labels.ContainerName(id);
        var app = catalog.BindRuntime(id, name, container, null);
        var labels = new Dictionary<string, string>
        {
            [Labels.ManagedLabel] = "true", [Labels.OwnerLabel] = Labels.OwnerValue,
            [Labels.ApplicationIdLabel] = id.ToString("D"),
            [Labels.RevisionIdLabel] = app.CurrentRevisionId!.Value.ToString("D"), [Labels.RoleLabel] = Labels.RoleCandidate
        };
        var details = new DockerContainerDetailsDto(container, name, "image", "", "", "", "", "", "", [], [], [], [], labels);
        source.Details = details;
        using var client = new HttpClient { BaseAddress = address };
        client.DefaultRequestHeaders.Add("X-Log-Read", "1");
        client.DefaultRequestHeaders.Add("X-Test-Role", "reader");
        var url = ApplicationDeploymentApiRoutes.Logs(id);
        async Task<DeploymentLogDto> Read()
        {
            using var response = await client.GetAsync(url);
            response.EnsureSuccessStatusCode();
            TestAssert.Assert(response.Headers.CacheControl?.NoStore == true, "Log caching enabled.");
            return (await response.Content.ReadFromJsonAsync<DeploymentLogDto>(RelaxKonOsJsonOptions.Default))!;
        }
        async Task<bool> Withheld(string code)
        {
            using var response = await client.GetAsync(url);
            var body = await response.Content.ReadAsStringAsync();
            return response.StatusCode == HttpStatusCode.Conflict && response.Headers.CacheControl?.NoStore == true &&
                body.Contains(code) && !body.Contains("running");
        }
        async Task<LogsTimelinePage> Timeline()
        {
            var now = DateTimeOffset.UtcNow;
            var query = new LogsTimelineQuery([new(LogsTimelineSource.Deployment, id.ToString("D"))],
                now.AddMinutes(-10), now.AddMinutes(1));
            using var response = await client.PostAsJsonAsync(LogsTimelineRoutes.Query, query, RelaxKonOsJsonOptions.Default);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<LogsTimelinePage>(RelaxKonOsJsonOptions.Default))!;
        }
        var first = await Read();
        TestAssert.Assert(first.ContainerId == container && first.RevisionId == app.CurrentRevisionId &&
            first.Lines.Single().Contains("running") && !first.Lines.Single().Contains("never-disclose") &&
            (await Timeline()).Entries.Any(entry => entry.Message.Contains("running") && !entry.Message.Contains("never-disclose")),
            "Both routes must expose the sanitized owned log tail without Docker management.");
        Console.WriteLine("PASS deployment and timeline read the owned sanitized tail without the Docker management module.");
        TestAssert.Assert(!ApplicationContainerObservation.MatchesInspection(new(container[..12], name, "", "", ""), details, name),
            "Abbreviated container identity accepted.");
        var reads = source.Reads;
        source.Details = details with { Id = container[..12] };
        TestAssert.Assert(await Withheld(ApplicationDeploymentProblemCodes.DriftUnownedResource) && source.Reads == reads, "Short inspection dispatched logs.");
        source.Details = details;
        source.AfterRead = () => source.Details = details with { Name = name + "-prev" };
        TestAssert.Assert(await Withheld(ApplicationDeploymentProblemCodes.DriftUnownedResource), "Renamed container escaped readback.");
        source.Details = details;
        source.AfterRead = () => _engineId = Guid.NewGuid().ToString();
        TestAssert.Assert(await Withheld(ApplicationDeploymentProblemCodes.EngineUnavailable) &&
            (await Timeline()) is { Sources: [{ Reason: "deployment-log-tail-unverified" }] } interrupted &&
            !interrupted.Entries.Any(row => row.Message.Contains("running")),
            "Engine replacement leaked log output.");
        source.AfterRead = () => catalog.BindRuntime(id, name, new string('c', 64), null);
        using var stale = await client.GetAsync(url);
        TestAssert.Assert(stale.StatusCode == HttpStatusCode.Conflict && !(await stale.Content.ReadAsStringAsync()).Contains("running"),
            "Changed catalog binding disclosed logs.");
        Console.WriteLine("PASS short ID, renamed container, changed engine and rebound application withheld output.");
        catalog.BindRuntime(id, name, container, null);
        source.AfterRead = Revoke;
        using var revoked = await client.GetAsync(url);
        TestAssert.Assert(revoked.StatusCode == HttpStatusCode.Forbidden && !(await revoked.Content.ReadAsStringAsync()).Contains("running")
            && (await Timeline()).Sources.Single().Coverage == LogsTimelineCoverage.Denied, "Revoked viewer retrieved logs.");
        Console.WriteLine("PASS revocation during deployment log I/O denied the response and subsequent timeline.");
    }

    public class LogSource : DispatchProxy
    {
        internal DockerContainerDetailsDto Details = null!;
        internal Action? AfterRead;
        internal int Reads;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IDockerEngineService.GetContainerAsync)) return Task.FromResult(Details);
            if (method.Name != nameof(IDockerEngineService.GetContainerLogsAsync) || !Equals(args![0], Details.Id))
                throw new NotSupportedException();
            Reads++;
            AfterRead?.Invoke();
            return Task.FromResult(new DockerContainerLogsDto([$"{DateTimeOffset.UtcNow:O} running password=never-disclose"], false));
        }
    }
}
