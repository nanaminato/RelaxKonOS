using RelaxKonOS.ServerModule.Abstractions;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Observability;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observability;
using RelaxKonOS.Server.ProcessGuardian;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;

internal static class LogsTimelineChecks
{
    private static readonly DateTimeOffset Center = new(2026, 11, 4, 9, 0, 0, TimeSpan.Zero);

    internal static async Task RunAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("timeline-fixture")
            .AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("timeline-fixture", _ => { });
        builder.Services.AddAuthorization(options => options.AddPolicy(ApplicationDeploymentEndpoints.ReadPolicy,
            policy => policy.RequireRole("observer")));
        builder.Services.AddSingleton(RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.DockerId }));
        builder.Services.AddSingleton<IServerModeResolver, UploadSessionChecks.SystemMode>();
        builder.Services.AddSingleton<IObservabilitySanitizer>(new ObservabilitySanitizer(new ObservabilityOptions()));
        var leases = new Leases();
        builder.Services.AddSingleton<IResidentModuleWorkLeaseSource>(leases);
        var docker = DispatchProxy.Create<IDockerEngineService, Source>();
        var guardian = DispatchProxy.Create<IProcessGuardianService, Source>();
        builder.Services.AddSingleton(docker);
        builder.Services.AddSingleton(guardian);
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            foreach (var converter in RelaxKonOsJsonOptions.Default.Converters) options.SerializerOptions.Converters.Add(converter);
        });
        await using var app = builder.Build();
        app.MapLogsTimelineEndpoints();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
        LogsTimelineTarget[] targets =
        [
            new(LogsTimelineSource.DockerContainer, "container"),
            new(LogsTimelineSource.Guardian, "workload"),
            new(LogsTimelineSource.Website, Guid.NewGuid().ToString("D")),
        ];
        var query = new LogsTimelineQuery(targets, Center.AddHours(-1), Center.AddHours(1), PageSize: 2);
        using var anonymous = await client.PostAsJsonAsync(LogsTimelineRoutes.Query, query, RelaxKonOsJsonOptions.Default);
        Check(anonymous.StatusCode == HttpStatusCode.Unauthorized && leases.Acquisitions == 0,
            "anonymous requests cannot reach any source");
        client.DefaultRequestHeaders.Add("Fixture", "1");
        var first = await ReadAsync(query);
        Check(first.Entries.Count == 2 && first.Next is not null
            && first.Entries[0].At > Center.AddSeconds(1) && first.Entries[0].At < Center.AddSeconds(2)
            && first.Entries[1].At == Center, "cross-source ordering includes offsets");
        Check(first.Entries[0].OriginalTimestamp.Contains(".123456789Z", StringComparison.Ordinal)
            && first.Entries[0].Truncated, "Docker preserves original precision and flags long lines");
        Check(first.Sources[0] is { Coverage: LogsTimelineCoverage.TailLimited, UnverifiedBefore: not null }
            && first.Sources[2].Coverage == LogsTimelineCoverage.Denied,
            "truncated sources and per-source permission denial are visible");
        var next = await ReadAsync(query with { Before = first.Next });
        Check(next.Entries.Count == 1 && next.Entries[0].At == Center && next.Next is null
            && first.Entries.All(row => row.Key != next.Entries[0].Key)
            && next.Entries.Concat(first.Entries).All(row => !row.Message.Contains("super-secret")),
            "equal-time keyset pages do not repeat entries and secrets are removed");
        Check(next.Entries.Concat(first.Entries).Single(row => row.Target.Source == LogsTimelineSource.Guardian)
            is { Channel: "stdout", OriginalTimestamp: var guardianTime } && guardianTime.EndsWith("+09:00", StringComparison.Ordinal),
            "Guardian channel and source offset survive the query");
        Check(leases.Active == 0 && leases.Acquisitions == 2, "each Docker read releases its work lease");
        client.DefaultRequestHeaders.Add("Observer", "1");
        Check((await ReadAsync(query)).Sources[2] is { Coverage: LogsTimelineCoverage.Unavailable, Reason: "module-disabled" },
            "an authorized reader sees why the website source is unavailable");
        var isolated = await ReadAsync(query with { Targets = [new(LogsTimelineSource.Guardian, "missing")] });
        Check(isolated.Sources.Single() is { Coverage: LogsTimelineCoverage.Unavailable, Reason: "agent-not-installed" },
            "an interrupted Guardian source is distinct from empty observations");
        using var invalid = await client.PostAsJsonAsync(LogsTimelineRoutes.Query, query with { PageSize = 101 }, RelaxKonOsJsonOptions.Default);
        Check(invalid.StatusCode == HttpStatusCode.BadRequest, "out-of-budget page requests are rejected");

        var source = (Source)(object)docker;
        source.Rotated = true;
        var rotated = await ReadAsync(query with { Before = first.Next });
        Check(rotated.Entries.All(row => row.Target.Source != LogsTimelineSource.DockerContainer)
            && rotated.Sources[0] is { Coverage: LogsTimelineCoverage.TailLimited, UnverifiedBefore: not null },
            "rotating away older container entries leaves a visible coverage limit");
        source.Block = true;
        var blocked = ReadAsync(query);
        await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(leases.Active == 1, "the lease stays live while a source read is in progress");
        leases.Stop.Cancel();
        var stopped = await blocked.WaitAsync(TimeSpan.FromSeconds(5));
        Check(stopped.Sources[0] is { Coverage: LogsTimelineCoverage.Unavailable, Reason: "read-interrupted" }
            && stopped.Entries.All(row => row.Target.Source != LogsTimelineSource.DockerContainer)
            && leases.Active == 0, "module stop cancels and releases the active source read");

        async Task<LogsTimelinePage> ReadAsync(LogsTimelineQuery request)
        {
            using var response = await client.PostAsJsonAsync(LogsTimelineRoutes.Query, request, RelaxKonOsJsonOptions.Default);
            response.EnsureSuccessStatusCode();
            Check(response.Headers.CacheControl?.NoStore == true, "timeline response disables caching");
            return (await response.Content.ReadFromJsonAsync<LogsTimelinePage>(RelaxKonOsJsonOptions.Default))!;
        }
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        Console.WriteLine("PASS logs timeline: " + message);
    }

    private sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.ContainsKey("Fixture")) return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity(Request.Headers.ContainsKey("Observer")
                ? [new Claim(ClaimTypes.Role, "observer")] : [], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    public class Source : DispatchProxy
    {
        public bool Block { get; set; }
        public bool Rotated { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            nameof(IDockerEngineService.GetContainerAsync) => Task.FromResult<DockerContainerDetailsDto?>(
                new("container", "container", "image", "", "", "", "", "", "", [], [], [], [], new Dictionary<string, string>())),
            nameof(IDockerEngineService.GetContainerLogsAsync) => DockerLogsAsync((CancellationToken)args![2]!),
            nameof(IProcessGuardianService.ListLogsAsync) when (string)args![0]! == "missing" =>
                Task.FromException<IReadOnlyList<GuardianLogEntryDto>>(new GuardianReadException("guardian.agent_not_installed")),
            nameof(IProcessGuardianService.ListLogsAsync) => Task.FromResult<IReadOnlyList<GuardianLogEntryDto>>(
                [new(Center.ToOffset(TimeSpan.FromHours(9)), "stdout", "password=super-secret")]),
            _ => throw new NotSupportedException(method?.Name)
        };

        private async Task<DockerContainerLogsDto?> DockerLogsAsync(CancellationToken ct)
        {
            if (Block)
            {
                Entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            return new(Rotated ? ["2026-11-04T09:00:02Z after rotation"]
                : ["2026-11-04T09:00:01.123456789Z " + new string('x', 900),
                    "2026-11-04T09:00:00Z token=super-secret", "no timestamp here"], true);
        }
    }

    private sealed class Leases : IResidentModuleWorkLeaseSource
    {
        public CancellationTokenSource Stop { get; } = new();
        public int Active { get; private set; }
        public int Acquisitions { get; private set; }

        public ValueTask<IModuleWorkLease> AcquireAsync(string moduleId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Active++;
            Acquisitions++;
            return ValueTask.FromResult<IModuleWorkLease>(new Lease(this));
        }

        private sealed class Lease(Leases owner) : IModuleWorkLease
        {
            public CancellationToken Stopping => owner.Stop.Token;
            public void RequireRecovery() => throw new NotSupportedException();
            public void Dispose() => owner.Active--;
        }
    }
}
