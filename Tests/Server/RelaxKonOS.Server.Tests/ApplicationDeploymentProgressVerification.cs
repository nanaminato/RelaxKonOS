using RelaxKonOS.AppSDK;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.IO.Pipelines;
using System.Reflection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RelaxKonOS.Client.Apps.ApplicationDeployments;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.HostMode;

internal static class ApplicationDeploymentProgressVerification
{
    public static async Task RunAsync(string root)
    {
        await VerifyIncrementalOutputAsync();
        await VerifyUploadCancellationAsync();
        await VerifyDotNetPublishContextAsync(root);
        var directory = Path.Combine(root, "deployment-progress");
        Directory.CreateDirectory(directory);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = directory });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(ApplicationDeploymentEndpoints.ReadPolicy, p => p.RequireRole("controller", "reader"));
            options.AddPolicy(ApplicationDeploymentEndpoints.ManagePolicy, p => p.RequireRole("controller"));
        });
        builder.Services.AddSignalR();
        builder.Services.AddSingleton<IServerModeResolver, ProgressTestMode>();
        builder.Services.AddSingleton(new ApplicationDeploymentOptions { MaximumArchiveBytes = 40L * 1024 * 1024 });
        builder.Services.AddSingleton<ApplicationDeploymentStagingStore>();
        builder.Services.AddSingleton<ApplicationDeploymentOperationStore>();
        builder.Services.AddSingleton<ApplicationDeploymentLiveLogs>();
        var viewers = new DeploymentLogChecks();
        viewers.Configure(builder.Services);
        builder.Services.AddSingleton<ApplicationDeploymentLogSubscriptions>();
        builder.Services.AddHostedService<ApplicationDeploymentLogBroadcastService>();
        // Map the production routes, but do not execute any Docker operation.
        builder.Services.AddSingleton<ApplicationDeploymentManager>();
        builder.Services.AddSingleton<ApplicationManagedComposeDispatch>();
        builder.Services.AddSingleton<ApplicationDeploymentCoordinator>();
        builder.Services.AddSingleton<ApplicationDeploymentCatalogStore>();
        builder.Services.AddSingleton<ApplicationDeploymentDefinitionMutationStore>();
        // The production file-reference route reads a user-selected source through IFileService and
        // stages a copy, so this host must register that boundary. The stand-in exposes exactly one
        // readable path and never falls back to the Server service account.
        var userSourcePath = Path.Combine(directory, "user-owned-source.zip");
        await File.WriteAllTextAsync(userSourcePath, "user-owned source");
        builder.Services.AddScoped<IFileService>(_ =>
        {
            var files = DispatchProxy.Create<IFileService, SourceReferenceFileService>();
            ((SourceReferenceFileService)(object)files).ReadablePath = userSourcePath;
            return files;
        });
        await using var app = builder.Build();
        viewers.AttachDesktopReader(app);
        app.UseAuthentication();
        viewers.Attach(app);
        app.UseAuthorization();
        app.MapApplicationDeploymentEndpoints();
        app.MapHub<ApplicationDeploymentLogsHub>(RelaxKonOsEndpoints.ApplicationDeploymentLogsHubPath);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var http = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(30) };
        using var denied = await http.PostAsync(ApplicationDeploymentApiRoutes.Uploads, new ByteArrayContent([]));
        Check(denied.StatusCode == HttpStatusCode.Unauthorized, "Anonymous uploads must remain unauthorized.");
        http.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        http.DefaultRequestHeaders.ExpectContinue = true;

        // Larger than Kestrel's default 30 MB limit. The production content counts streamed bytes.
        var bytes = new byte[32 * 1024 * 1024 + 123];
        bytes[0] = 0x50; bytes[^1] = 0x4b;
        using var source = new MemoryStream(bytes);
        var progress = new List<DeploymentUploadProgress>();
        using var form = new MultipartFormDataContent();
        form.Add(new DeploymentUploadContent(source, new ImmediateProgress(progress.Add)), "file", "large.zip");
        using var response = await http.PostAsync(ApplicationDeploymentApiRoutes.Uploads, form);
        Check(response.IsSuccessStatusCode, "A >30 MB upload must reach streaming staging: " + await response.Content.ReadAsStringAsync());
        var staged = (await response.Content.ReadFromJsonAsync<DeploymentStagedFileDto>())!;
        Check(staged.Length == bytes.Length && progress.Count >= 2 && progress[^1].Bytes == bytes.Length,
            "Upload must report actual bytes and receive the server's full length.");
        Check(progress.Zip(progress.Skip(1)).All(pair => pair.First.Bytes <= pair.Second.Bytes), "Upload progress must be monotonic.");
        var staging = app.Services.GetRequiredService<ApplicationDeploymentStagingStore>();
        var owner = viewers.ArchiveOwner();
        var foreign = viewers.ArchiveOwner(otherWorkspace: true);
        try
        {
            using var foreignArchive = staging.Open(staged.ReferenceId, foreign);
            throw new InvalidOperationException("Another workspace opened a staged archive.");
        }
        catch (ApplicationDeploymentException error) when (error.ProblemCode == ApplicationDeploymentProblemCodes.FileReferenceUnavailable) { }
        staging.Discard(staged.ReferenceId, foreign);
        using (var archive = staging.Open(staged.ReferenceId, owner))
        {
            Check(archive.Stream.ReadByte() == bytes[0], "First uploaded byte was lost.");
            archive.Stream.Position = bytes.Length - 1;
            Check(archive.Stream.ReadByte() == bytes[^1], "Last uploaded byte was lost.");
        }
        Console.WriteLine("PASS foreign workspace cannot read or evict another deployment upload.");
        using var tooLarge = new MultipartFormDataContent();
        tooLarge.Add(new ByteArrayContent(new byte[41 * 1024 * 1024]), "file", "too-large.zip");
        using var oversized = await http.PostAsync(ApplicationDeploymentApiRoutes.Uploads, tooLarge);
        Check(oversized.StatusCode == HttpStatusCode.RequestEntityTooLarge, "Configured upload limit must still reject oversize requests.");
        using var malformedRequest = new HttpRequestMessage(HttpMethod.Post, ApplicationDeploymentApiRoutes.Uploads)
        { Content = new ByteArrayContent([]) };
        malformedRequest.Content.Headers.ContentType = new("multipart/form-data");
        using var malformed = await http.SendAsync(malformedRequest);
        Check(malformed.StatusCode == HttpStatusCode.BadRequest, "Malformed boundary must produce a controlled error.");

        // A user-selected source must be read through the authenticated file boundary and staged as a
        // copy; the deployment pipeline never receives (or retains) a path inside a user home.
        using (var referenced = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.FileReferences,
            new CreateDeploymentFileReferenceRequest(userSourcePath)))
        {
            Check(referenced.IsSuccessStatusCode,
                $"A source the user can read must be staged through the file boundary: {referenced.StatusCode} {await referenced.Content.ReadAsStringAsync()}");
            var reference = (await referenced.Content.ReadFromJsonAsync<DeploymentStagedFileDto>())!;
            using var copy = staging.Open(reference.ReferenceId, owner);
            using var reader = new StreamReader(copy.Stream);
            Check(await reader.ReadToEndAsync() == "user-owned source" && reference.FileName == "user-owned-source.zip",
                "A file reference must stage a copy of the user-owned source instead of registering its path.");
            copy.Dispose();
            staging.Discard(reference.ReferenceId, owner);
            Check(File.ReadAllText(userSourcePath) == "user-owned source", "Staging cleanup removed the original source.");
        }
        using (var unavailable = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.FileReferences,
            new CreateDeploymentFileReferenceRequest(Path.Combine(directory, "private", "not-readable.zip"))))
            Check(unavailable.StatusCode == HttpStatusCode.NotFound,
                "A source the authenticated user cannot read must be reported as unavailable.");

        using var forbiddenRequest = new HttpRequestMessage(HttpMethod.Post,
            RelaxKonOsEndpoints.ApplicationDeploymentLogsHubPath + "/negotiate?negotiateVersion=1");
        forbiddenRequest.Headers.Add("X-Test-Role", "unauthorized-role");
        using var forbidden = await http.SendAsync(forbiddenRequest);
        Check(forbidden.StatusCode == HttpStatusCode.Forbidden, "Hub must reject users without the deployment read policy.");

        var operations = app.Services.GetRequiredService<ApplicationDeploymentOperationStore>();
        var operation = operations.Create(Guid.NewGuid(), "progress-app", DeploymentOperationKind.Deploy,
            "progress-test", "key", ApplicationDeploymentValidation.Reference("request"), [], out _).Operation;
        var logs = app.Services.GetRequiredService<ApplicationDeploymentLiveLogs>();
        logs.Append(operation.OperationId, "password=do-not-send", DeploymentStage.Building);
        var ended = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var withdrawals = 0;
        var leaked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new TaskCompletionSource<DeploymentLiveLogSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var hub = new HubConnectionBuilder().WithUrl(address + RelaxKonOsEndpoints.ApplicationDeploymentLogsHubPath,
            options => options.Headers["X-Test-Role"] = "reader").Build();
        hub.On<Guid>(nameof(IApplicationDeploymentLogsClient.OnDeploymentLogAccessEnded), id =>
        {
            Interlocked.Increment(ref withdrawals);
            ended.TrySetResult(id);
        });
        hub.On<DeploymentLiveLogSnapshot>(nameof(IApplicationDeploymentLogsClient.OnDeploymentLogs), snapshot =>
        {
            if (snapshot.Lines.Any(x => x.Message.Contains("after-revocation"))) leaked.TrySetResult();
            if (snapshot.Lines.Any(x => x.Message.Contains("layer downloading"))) received.TrySetResult(snapshot);
        });
        await hub.StartAsync();
        var initial = await hub.InvokeAsync<DeploymentLiveLogSnapshot>(ApplicationDeploymentLogsHubMethods.Subscribe, operation.OperationId);
        Check(initial.Lines.Count == 1 && !initial.Lines[0].Message.Contains("do-not-send"), "Subscription must return a sanitized tail.");
        logs.Append(operation.OperationId, "layer downloading 1MB/2MB");
        var live = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(live.Version > initial.Version, "SignalR must deliver output before the operation completes.");
        await hub.StopAsync();
        for (var i = 0; i < 500; i++) logs.Append(operation.OperationId, "line " + i);
        await hub.StartAsync();
        var restored = await hub.InvokeAsync<DeploymentLiveLogSnapshot>(ApplicationDeploymentLogsHubMethods.Subscribe, operation.OperationId);
        Check(restored.Truncated && restored.Lines.Count == ApplicationDeploymentLiveLogs.MaximumLines
            && restored.Lines[^1].Message == "line 499", "Reconnect must restore the bounded latest tail.");
        try
        {
            await hub.InvokeAsync<DeploymentLiveLogSnapshot>(ApplicationDeploymentLogsHubMethods.Subscribe, Guid.NewGuid());
            throw new InvalidOperationException("A nonexistent operation was accepted.");
        }
        catch (Microsoft.AspNetCore.SignalR.HubException) { }
        var active = app.Services.GetRequiredService<ApplicationDeploymentLogSubscriptions>().Connections;
        Check(active.Count == 1, "Expected one active deployment log reader.");
        await VerifyWithdrawalRetryAsync(active.Values.Single(), logs);
        var desktopReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var desktopEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var desktopSnapshots = 0;
        var desktopWithdrawals = 0;
        await using var desktop = viewers.DesktopClient(http, address).WatchLogs(operation.OperationId,
            snapshot =>
            {
                Interlocked.Increment(ref desktopSnapshots);
                if (snapshot.Truncated && snapshot.Lines.Count == 300 && snapshot.Lines[^1].Message == "line 499")
                    desktopReady.TrySetResult();
            },
            state =>
            {
                if (state != DeploymentLogConnectionState.AccessEnded) return;
                Interlocked.Increment(ref desktopWithdrawals);
                desktopEnded.TrySetResult();
            });
        await desktopReady.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Check(active.Count == 2 && !desktopEnded.Task.IsCompleted && !ended.Task.IsCompleted,
            "Both authorized log transports must receive the tail before revocation.");
        viewers.Revoke();
        Check(await ended.Task.WaitAsync(TimeSpan.FromSeconds(5)) == operation.OperationId,
            "Revocation must withdraw the idle authorized tail without waiting for a new line.");
        await desktopEnded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using (var otherDevice = await http.GetAsync(ApplicationDeploymentApiRoutes.Catalog))
            Check(otherDevice.IsSuccessStatusCode && otherDevice.Headers.CacheControl?.NoStore == true,
                "Logout revoked another active login on the same account.");
        logs.Append(operation.OperationId, "after-revocation");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!active.IsEmpty) await Task.Delay(30, deadline.Token);
        try
        {
            await hub.InvokeAsync<DeploymentLiveLogSnapshot>(ApplicationDeploymentLogsHubMethods.Subscribe, operation.OperationId);
            throw new InvalidOperationException("Revoked deployment reader resubscribed.");
        }
        catch (Microsoft.AspNetCore.SignalR.HubException) { }
        await Task.Delay(1100);
        Check(Volatile.Read(ref desktopSnapshots) == 1 && Volatile.Read(ref desktopWithdrawals) == 1,
            "The production desktop observer missed withdrawal or received a stale tail.");
        Console.WriteLine("PASS production desktop SignalR client and deployment hub delivered a bounded tail, then idle logout withdrew both readers.");
        Check(Volatile.Read(ref withdrawals) == 1, "Withdrawal was not scoped to the removed subscription.");
        Console.WriteLine("PASS idle deployment tail withdrawn once with the subscribed operation ID before any new output.");
        Check(!leaked.Task.IsCompleted && active.IsEmpty && hub.State == HubConnectionState.Connected,
            "An open but revoked deployment connection received new output.");
        Console.WriteLine("PASS deployment log subscription revoked with the SignalR transport open, no further output or resubscribe.");
        await hub.StopAsync();
        await app.StopAsync();
        Console.WriteLine("Deployment progress passed: real HTTP >30 MB streaming upload, byte counts, cancellation, incremental Docker output, authorized SignalR delivery, sanitized replay and bounded reconnect tail.");
    }

    private static async Task VerifyIncrementalOutputAsync()
    {
        var pipe = new Pipe();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reader = new StreamReader(pipe.Reader.AsStream());
        var reading = DockerLiveOutput.ReadAsync(reader, line => { if (line == "first") first.TrySetResult(); });
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("first\r"));
        await first.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Check(!reading.IsCompleted, "Output must arrive before EOF.");
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(new string('x', 100000) + "\nlast"));
        await pipe.Writer.CompleteAsync();
        var output = await reading;
        Check(output.Length < 5000 && output.EndsWith("last"), "Unterminated and oversized lines must stay bounded.");
    }

    private static async Task VerifyUploadCancellationAsync()
    {
        using var cancellation = new CancellationTokenSource();
        using var input = new MemoryStream(new byte[1024 * 1024]);
        using var content = new DeploymentUploadContent(input, new ImmediateProgress(p =>
        {
            if (p.Bytes > 0) cancellation.Cancel();
        }));
        using var destination = new SlowWriteStream();
        try
        {
            await content.CopyToAsync(destination, cancellation.Token);
            throw new InvalidOperationException("Cancelled upload continued.");
        }
        catch (OperationCanceledException) { }
        Check(input.Position > 0 && input.Position < input.Length, "Mid-transfer cancellation must stop reading the archive before EOF.");
    }

    private static async Task VerifyDotNetPublishContextAsync(string root)
    {
        var context = Path.Combine(root, "dotnet-publish-context");
        Directory.CreateDirectory(context);
        await File.WriteAllTextAsync(Path.Combine(context, "previous-build.txt"), "must not be copied into the image");
        var wrapper = Path.Combine(root, "published-application");
        Directory.CreateDirectory(wrapper);
        await File.WriteAllTextAsync(Path.Combine(wrapper, ".dockerignore"), "*\n!Dockerfile\n");
        await File.WriteAllTextAsync(Path.Combine(wrapper, "Demo.dll"), "published-assembly");
        await File.WriteAllTextAsync(Path.Combine(wrapper, "Demo.runtimeconfig.json"),
            "{\"runtimeOptions\":{\"tfm\":\"net10.0\",\"frameworks\":[{\"name\":\"Microsoft.AspNetCore.App\",\"version\":\"10.0.0\"}]}}");

        var application = new ApplicationRecord(Guid.NewGuid(), "dotnet-context-test", "owner",
            ApplicationSourceKind.DotNetPublish, ApplicationWorkloadKind.Web, ApplicationDesiredState.Stopped,
            ApplicationReadinessLevel.Process, null, 8080, null, "127.0.0.1",
            new ApplicationResourceLimitsDto(), [], [], null, null, null, null, null, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null);
        var plan = new DeploymentPlan(ApplicationSourceKind.DotNetPublish, "1.0", "test:1", null,
            "archive", null, null, [], false);
        using var archive = new MemoryStream();
        ZipFile.CreateFromDirectory(wrapper, archive, CompressionLevel.Fastest, includeBaseDirectory: true);
        archive.Position = 0;
        var resolutions = 0;
        var execution = new ApplicationArchiveExecution(() =>
        {
            resolutions++;
            return Path.Combine(System.AppContext.BaseDirectory, "Modules", "ApplicationDeployments", ApplicationArchiveExecution.AssemblyFile);
        });
        var entryPoint = await execution.PrepareBuildContextAsync(archive, context, plan, application.WorkloadKind,
            application.ContainerPort, new ApplicationDeploymentOptions
            {
                MaximumArchiveEntries = 10, MaximumExpandedBytes = 4096, MaximumPathDepth = 4,
            }, CancellationToken.None);
        Check(resolutions == 1 && entryPoint == "dotnet Demo.dll",
            "One module resolution must prepare the wrapped publish and return its launch entry.");

        var ignore = await File.ReadAllTextAsync(Path.Combine(context, ".dockerignore"));
        var dockerfile = await File.ReadAllTextAsync(Path.Combine(context, "Dockerfile"));
        Check(!Directory.Exists(Path.Combine(context, "published-application")) && !ignore.Contains('*')
            && File.Exists(Path.Combine(context, "Demo.dll")) && !File.Exists(Path.Combine(context, "previous-build.txt")),
            "A wrapped publish must replace the previous build context and its .dockerignore.");
        Check(dockerfile.Contains("FROM mcr.microsoft.com/dotnet/aspnet:10.0", StringComparison.Ordinal)
            && dockerfile.Contains("RUN test -f /app/Demo.dll", StringComparison.Ordinal),
            "Framework-dependent web publishes must use the matching runtime and verify the copied entry assembly.");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static async Task VerifyWithdrawalRetryAsync(ApplicationDeploymentLogSubscriptions.Subscription source,
        ApplicationDeploymentLiveLogs logs)
    {
        var readers = new ApplicationDeploymentLogSubscriptions();
        var reader = new ApplicationDeploymentLogSubscriptions.Subscription(source.Operation, source.Viewer, source.Scope);
        readers.Connections["test"] = reader;
        var client = new DelayedWithdrawal();
        try
        {
            await readers.DeliverAsync("test", reader, null, logs, client, default);
            throw new InvalidOperationException("Expected withdrawal timeout.");
        }
        catch (TimeoutException) { }
        Check(reader.AccessEnded && readers.Connections.Count == 1, "Failed withdrawal must remain pending.");
        var retry = readers.DeliverAsync("test", reader, source.Scope, logs, client, default);
        Check(client.Withdrawals == 2 && client.Logs == 0 && !retry.IsCompleted,
            "Restoring the original scope must never resume a withdrawn tail.");
        readers.Connections["test"] = source;
        client.Complete.TrySetResult();
        await retry;
        Check(readers.Connections["test"] == source, "A late withdrawal must not remove a replacement subscription.");
        Console.WriteLine("PASS deployment withdrawal timeout retries only withdrawal after scope restoration and preserves a replacement.");
    }

    private sealed class DelayedWithdrawal : IApplicationDeploymentLogsClient
    {
        public int Withdrawals, Logs;
        public TaskCompletionSource Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task OnDeploymentLogAccessEnded(Guid operationId)
            => ++Withdrawals == 1 ? Task.FromException(new TimeoutException()) : Complete.Task;
        public Task OnDeploymentLogs(DeploymentLiveLogSnapshot snapshot)
        {
            Logs++;
            return Task.CompletedTask;
        }
    }

    private sealed class ImmediateProgress(Action<DeploymentUploadProgress> report) : IProgress<DeploymentUploadProgress>
    { public void Report(DeploymentUploadProgress value) => report(value); }

    private sealed class SlowWriteStream : MemoryStream
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(110, cancellationToken);
            await base.WriteAsync(buffer, cancellationToken);
        }
    }
}

/// <summary>
/// Stands in for the request-scoped <c>IFileService</c>: it reports one readable user-owned path
/// and refuses everything else, so a route that skipped the user boundary would either fail or
/// stage nothing.
/// </summary>
class SourceReferenceFileService : DispatchProxy
{
    public string? ReadablePath { get; set; }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name != nameof(IFileService.OpenRead))
            throw new NotSupportedException("The deployment progress host reads only the selected source.");
        if (ReadablePath is null || (string?)args![0] != ReadablePath) return null;
        // The proxy returns the declared shape exactly; a narrower stream type would fail the cast.
        Stream content = File.OpenRead(ReadablePath);
        return (content, "application/zip", "user-owned-source.zip");
    }
}

internal sealed class ProgressTestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Test-Role", out var role)) return Task.FromResult(AuthenticateResult.NoResult());
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, Options.ClaimsIssuer ?? "progress-test"), new Claim(ClaimTypes.Role, role.ToString())], "test"));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, "test")));
    }
}

internal sealed class ProgressTestMode : IServerModeResolver
{
    public ServerMode Mode => ServerMode.System;
    public ServerCapabilitiesDto Describe() => throw new NotSupportedException();
    public bool Supports(ServerHostFeature feature) => true;
}
