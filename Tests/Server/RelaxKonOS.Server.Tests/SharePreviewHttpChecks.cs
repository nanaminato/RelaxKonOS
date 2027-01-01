using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Server.Observations;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.FileServices;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;

internal static class SharePreviewHttpChecks
{
    private sealed class Source : ISambaSource
    {
        public SambaInput? Read(SambaInput? parent, string path, int remainingBytes, CancellationToken ct) =>
            new("fixture", "v1", "[team]\npath=/private/fixture\ncomment=initial\nread only=yes\n"u8.ToArray());
        public bool Unchanged(SambaInput file, CancellationToken ct) => true;
    }

    private sealed class LocalHelper : IPrivilegedOperationTransport
    {
        private readonly SambaSourceGraph _graph = SambaSourceGraph.Read(new Source(), "/etc/samba/smb.conf", default);
        private readonly SambaServiceEntry _entry = new("/etc/samba/smb.conf", 12, "generation", "fixture");
        internal int Reads;
        internal int Previews;
        internal Action? BeforeReply;

        public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
        {
            object response;
            if (request.Operation == PrivilegedOperationKind.SmbDetect)
                response = new FileServiceStatusDto(FileServiceProtocol.Smb, FileServiceRuntimeState.Running,
                    "fixture", true, true);
            else if (request.Operation == PrivilegedOperationKind.SmbReadUsers)
                response = Array.Empty<FileServiceUserDto>();
            else if (request.Operation == PrivilegedOperationKind.SmbObserveLinuxShares)
            {
                Reads++;
                response = SambaNativeObservation.Project(_graph, cancellationToken, _entry);
            }
            else if (request.Operation == PrivilegedOperationKind.SmbPreviewLinuxPatch && request.SmbLinuxPatch is { } patch)
            {
                Previews++;
                response = SambaNativeObservation.Preview(_graph, _entry, patch, cancellationToken);
            }
            else throw new Exception("Unexpected operation during a read-only preview.");
            BeforeReply?.Invoke();
            return Task.FromResult(new PrivilegedOperationResult(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(response))));
        }
    }

    internal static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("smb-http-");
        try { await CheckAsync(root.FullName); }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(true);
        }
    }

    private static async Task CheckAsync(string root)
    {
        var builder = WebApplication.CreateBuilder();
        var database = Path.Combine(root, "receipts.db");
        builder.Configuration["Storage:Provider"] = "sqlite";
        builder.Configuration["Storage:DatabasePath"] = database;
        await HostGlobalMigrationRunner.MigrateAsync($"Data Source={database}", default);
        builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(root));
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(o =>
        {
            o.AddPolicy("FileServicesRead", p => p.RequireRole("reader", "manager"));
            o.AddPolicy("FileServicesManage", p => p.RequireRole("manager"));
        });
        FileServicesLiveChecks.RegisterShareSession(builder.Services);
        builder.Services.AddSingleton<IServerModeResolver, ProgressTestMode>();
        var grant = new FileServicesLiveChecks.ManagementGrant(true);
        var audit = new FileServicesLiveChecks.ManagementAudit();
        builder.Services.AddSingleton<IFileServiceAudit>(audit);
        builder.Services.AddSingleton<IHostElevationSessionStore>(grant);
        var helper = new LocalHelper();
        var provider = new LinuxSambaFileServiceProvider(new LinuxSambaPlatformAdapter(new PrivilegedSmbOperations(helper)));
        builder.Services.AddSingleton<IPrivilegedSmbOperations>(new PrivilegedSmbOperations(helper));
        builder.Services.AddSingleton<IFileServiceManager>(new FileServiceManager(new FixedResolver(provider)));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapFileServiceEndpoints();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        async Task<HttpResponseMessage> ReadHost(string path)
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, path);
            message.Headers.Add("X-Test-Role", "reader");
            return await client.SendAsync(message);
        }
        List<string> hostRoutes = [FileServiceApiRoutes.Status, FileServiceApiRoutes.Capabilities, FileServiceApiRoutes.Connection];
        if (OperatingSystem.IsLinux()) hostRoutes.Add(FileServiceApiRoutes.Users);
        foreach (var route in hostRoutes)
        {
            using var current = await ReadHost(route);
            TestAssert.Assert(current.StatusCode == HttpStatusCode.OK && current.Headers.CacheControl?.NoStore == true,
                "SMB host read lost the session or allowed caching.");
        }
        using (var create = new HttpRequestMessage(HttpMethod.Post, FileServiceApiRoutes.Shares))
        {
            create.Headers.Add("X-Test-Role", "manager");
            using var rejected = await client.SendAsync(create);
            TestAssert.Assert(rejected.StatusCode == HttpStatusCode.MethodNotAllowed,
                "A manager can still bypass creation review.");
        }
        using (var replace = new HttpRequestMessage(HttpMethod.Put, FileServiceApiRoutes.Shares + "/fixture"))
        {
            replace.Headers.Add("X-Test-Role", "manager");
            using var rejected = await client.SendAsync(replace);
            TestAssert.Assert(rejected.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound,
                "A manager can still submit full share replacements.");
        }
        using (var direct = new HttpRequestMessage(HttpMethod.Delete, FileServiceApiRoutes.Shares + "/fixture"))
        {
            direct.Headers.Add("X-Test-Role", "manager");
            using var rejected = await client.SendAsync(direct);
            TestAssert.Assert(rejected.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound,
                "An authenticated manager still has an unreviewed share deletion route.");
        }
        async Task<HttpResponseMessage> Preview(string role, string body, string route = FileServiceApiRoutes.SharePreview)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, route)
                { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            message.Headers.Add("X-Test-Role", role);
            return await client.SendAsync(message);
        }
        var location = JsonSerializer.Serialize(new ShareCreationLocation("New", Path.GetFullPath("fixture")));
        using var readerCreation = await Preview("reader", location, FileServiceApiRoutes.ShareCreationContext);
        using var duplicateName = await Preview("manager", """{"name":"one","name":"two","path":"/test"}""",
            FileServiceApiRoutes.ShareCreationContext);
        using var relative = await Preview("manager", """{"name":"New","path":"relative"}""",
            FileServiceApiRoutes.ShareCreationContext);
        TestAssert.Assert(readerCreation.StatusCode == HttpStatusCode.Forbidden &&
            duplicateName.StatusCode == HttpStatusCode.BadRequest && relative.StatusCode == HttpStatusCode.BadRequest &&
            helper.Reads == 0, "Unauthorized or invalid creation lookup reached native enumeration.");
        using var request = new HttpRequestMessage(HttpMethod.Get, FileServiceApiRoutes.Shares);
        request.Headers.Add("X-Test-Role", "manager");
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var observation = await response.Content.ReadFromJsonAsync<Observation<FileShareItem>>(RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(observation!.Items.Single().Ownership == ShareOwnershipEvidence.NoRecord &&
            !observation.Items.Single().Resource.Value.Managed, "Native external row was not eligible for client preview.");
        var resource = observation.Items.Single().Resource;
        var intent = new ShareChangeIntent(ShareChangeKind.Patch, resource.ResourceKey, resource.Revision, new("updated", false));
        var payload = JsonSerializer.Serialize(intent, RelaxKonOsJsonOptions.Default);
        using var denied = await Preview("reader", payload);
        using var duplicate = await Preview("manager", payload.Replace("\"readOnly\":false", "\"readOnly\":true,\"readOnly\":false"));
        using var path = await Preview("manager", payload.Replace("\"description\"", "\"path\""));
        TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden && duplicate.StatusCode == HttpStatusCode.BadRequest &&
            path.StatusCode == HttpStatusCode.BadRequest && helper.Reads == 1 && helper.Previews == 0,
            "Invalid or unauthorized preview reached the native boundary.");
        var permissionRoute = FileServiceApiRoutes.SharePermissionPreview.Replace("{shareRef}", resource.ResourceKey);
        var permissionIntent = new SharePermissionIntent(new string('A', 64), new string('B', 64),
            [new("S-1-5-21-11-22-33-1001", null, FileShareAccess.Read)]);
        var permissionBody = JsonSerializer.Serialize(permissionIntent, RelaxKonOsJsonOptions.Default);
        using var unauthorized = await Preview("reader", permissionBody, permissionRoute);
        using var missingPermission = await Preview("manager", JsonSerializer.Serialize(permissionIntent with { PermissionRevision = null }), permissionRoute);
        TestAssert.Assert(unauthorized.StatusCode == HttpStatusCode.Forbidden && (int)missingPermission.StatusCode == 428,
            "Permission preview lost authorization or revision requirements.");
        foreach (var invalidPermission in new[]
        {
            permissionBody.Replace("\"before\":null,", ""),
            permissionBody.Replace("\"before\":null", "\"before\":null,\"before\":null"),
            permissionBody.Replace("\"read\"", "0"),
            permissionBody.Replace("\"changes\"", "\"directoryAcl\":{},\"changes\""),
            permissionBody.Replace("\"sid\"", "\"password\":\"invalid\",\"sid\"")
        })
        {
            using var bad = await Preview("manager", invalidPermission, permissionRoute);
            TestAssert.Assert(bad.StatusCode == HttpStatusCode.BadRequest, "Permission preview accepted a malformed SID delta.");
        }
        TestAssert.Assert(helper.Reads == 1 && helper.Previews == 0, "Malformed permission review reached the Helper.");
        using var accepted = await Preview("manager", payload);
        accepted.EnsureSuccessStatusCode();
        var json = await accepted.Content.ReadAsStringAsync();
        var review = JsonSerializer.Deserialize<ShareChangePreview>(json, RelaxKonOsJsonOptions.Default)!;
        TestAssert.Assert(review.Differences.Count == 2 && review.ReloadRequired == true && review.AccessMayChange &&
            review.Apply.Availability == ActionAvailability.Denied && review.Blockers.Contains("candidate_validation_required") &&
            !review.Blockers.Contains("ownership_unverified") && !json.Contains("/private/fixture") && helper.Previews == 1 && helper.Reads == 3,
            "Preview did not verify the Linux patch or disclosed a private path.");
        using var services = app.Services.CreateScope();
        var principal = await services.ServiceProvider.GetRequiredService<IClaimsTransformation>().TransformAsync(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "manager")], "test")));
        var owner = (await services.ServiceProvider.GetRequiredService<ObservationScopeFactory>()
            .CreateAsync(principal, ObservationPolicy.Smb, default))!;
        var journal = services.ServiceProvider.GetRequiredService<ShareOperationJournal>();
        var operation = Guid.NewGuid();
        var reserved = await journal.ReserveAsync(owner, operation, intent, review.ReviewId,
            new("samba.disk", "team", "before-private", true, resource.Revision!, "candidate"), default);
        async Task<HttpResponseMessage> Lookup(string role, Guid id)
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, FileServiceApiRoutes.Operation(id));
            message.Headers.Add("X-Test-Role", role);
            return await client.SendAsync(message);
        }
        async Task<HttpResponseMessage> Discover(string role, Guid? after)
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, FileServiceApiRoutes.PendingOperations(after));
            message.Headers.Add("X-Test-Role", role);
            return await client.SendAsync(message);
        }
        using var deniedDiscovery = await Discover("reader", null);
        using var invalidCursor = await Discover("manager", Guid.Empty);
        using var discovery = await Discover("manager", null);
        using var tail = await Discover("manager", operation);
        TestAssert.Assert(deniedDiscovery.StatusCode == HttpStatusCode.Forbidden &&
            invalidCursor.StatusCode == HttpStatusCode.BadRequest && discovery.Headers.CacheControl?.NoStore == true &&
            (await discovery.Content.ReadFromJsonAsync<Guid[]>())!.SequenceEqual([operation]) &&
            (await tail.Content.ReadFromJsonAsync<Guid[]>())!.Length == 0,
            "Pending operation HTTP access, cursor or receipt isolation failed.");
        using var readOnly = await Lookup("reader", operation);
        using var missing = await Lookup("manager", Guid.NewGuid());
        using var pending = await Lookup("manager", operation);
        var body = await pending.Content.ReadAsStringAsync();
        TestAssert.Assert(readOnly.StatusCode == HttpStatusCode.Forbidden && missing.StatusCode == HttpStatusCode.NotFound &&
            pending.StatusCode == HttpStatusCode.Accepted && pending.Headers.Location?.OriginalString == FileServiceApiRoutes.Operation(operation)
            && !body.Contains("before-private") && !body.Contains(review.ReviewId) &&
            JsonSerializer.Deserialize<ShareChangeResult>(body, RelaxKonOsJsonOptions.Default) == reserved.Entry!.Result,
            "SMB operation lookup leaked recovery evidence or lost pending state.");
        var sent = await journal.AdvanceAsync(reserved.Entry!, reserved.Entry!.Result with
            { Stage = ShareOperationStage.Dispatching, NativeCommitted = null }, default);
        await journal.AdvanceAsync(sent, sent.Result with { Stage = ShareOperationStage.Unknown }, default);
        using var unknown = await Lookup("manager", operation);
        var queried = await unknown.Content.ReadFromJsonAsync<ShareChangeResult>(RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(unknown.StatusCode == HttpStatusCode.OK && queried is
            { Stage: ShareOperationStage.Unknown, NativeCommitted: null, Reobserve: true } &&
            helper.Previews == 1 && helper.Reads == 3, "Query replayed an indeterminate operation.");
        var previousRun = new ShareOperationJournal(app.Configuration, app.Environment,
            app.Services.GetRequiredService<IDataProtectionProvider>());
        var abandonedId = Guid.NewGuid();
        var abandoned = await previousRun.ReserveAsync(owner, abandonedId, intent, "abandoned",
            new("samba.disk", "abandoned", null, true, resource.Revision!, "candidate"), default);
        await previousRun.AdvanceAsync(abandoned.Entry!, abandoned.Entry!.Result with
            { Stage = ShareOperationStage.Dispatching, NativeCommitted = null }, default);
        using var afterRestart = await Lookup("manager", abandonedId);
        var recovery = await afterRestart.Content.ReadFromJsonAsync<ShareChangeResult>(RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(afterRestart.StatusCode == HttpStatusCode.OK && recovery is
            { Stage: ShareOperationStage.Unknown, NativeCommitted: null, RecoveryObservation: ShareRecoveryObservation.Unavailable }
            && helper.Previews == 1 && helper.Reads == 4, "Restart polled forever or treated partial coverage as absence.");
        var applyRoute = FileServiceApiRoutes.SharePermissionApply.Replace("{shareRef}", resource.ResourceKey);
        var permissionSubmission = new ApplySharePermissions(Guid.NewGuid(), "sp_" + new string('A', 43), permissionIntent);
        var permissionEnvelope = JsonSerializer.Serialize(permissionSubmission, RelaxKonOsJsonOptions.Default);
        using var wrongDomain = await Preview("manager", permissionEnvelope.Replace("sp_", "sr_"), applyRoute);
        using var repeated = await Preview("manager", permissionEnvelope.Replace("\"intent\":", "\"intent\":null,\"intent\":"), applyRoute);
        using var noPermissionGrant = await Preview("manager", permissionEnvelope, applyRoute);
        TestAssert.Assert(wrongDomain.StatusCode == HttpStatusCode.BadRequest && repeated.StatusCode == HttpStatusCode.BadRequest &&
            noPermissionGrant.StatusCode == HttpStatusCode.Forbidden && helper.Reads == 4 &&
            await journal.FindAsync(owner, permissionSubmission.OperationId, default) == null,
            "Invalid or non-elevated permission submission reached the Helper or journal.");
        var submission = new ApplyShareChange(Guid.NewGuid(), review.ReviewId, intent);
        var envelope = JsonSerializer.Serialize(submission, RelaxKonOsJsonOptions.Default);
        using var invalid = await Preview("manager", envelope.Replace("\"intent\":", "\"operationId\":null,\"intent\":"), FileServiceApiRoutes.ShareApply);
        using var noGrant = await Preview("manager", envelope, FileServiceApiRoutes.ShareApply);
        TestAssert.Assert(invalid.StatusCode == HttpStatusCode.BadRequest && noGrant.StatusCode == HttpStatusCode.Forbidden &&
            helper.Previews == 1, "Invalid or non-elevated apply reached the native review.");
        grant.Grant(principal, HostElevationCapability.SmbManage, "smb:managed", false, "system");
        using var blocked = await Preview("manager", envelope, FileServiceApiRoutes.ShareApply);
        TestAssert.Assert(blocked.StatusCode == HttpStatusCode.Conflict && helper.Previews == 2 &&
            audit.CompletedAction == null && await journal.FindAsync(owner, submission.OperationId, default) == null,
            "Unverified candidate was dispatched or recorded as accepted.");
        grant.Revoke(principal);
        foreach (var control in new[] { FileServiceApiRoutes.Start, FileServiceApiRoutes.Stop, FileServiceApiRoutes.Restart })
        {
            using var refused = await Preview("manager", "{}", control);
            TestAssert.Assert(refused.StatusCode == HttpStatusCode.Forbidden && refused.Headers.CacheControl?.NoStore == true,
                "SMB service control lost its elevation requirement.");
        }
        helper.BeforeReply = () => services.ServiceProvider.GetRequiredService<RelaxKonOS.Server.Identity.SessionValidityService>()
            .ExpireSession(principal);
        using var revoked = await ReadHost(OperatingSystem.IsLinux() ? FileServiceApiRoutes.Users : FileServiceApiRoutes.Shares);
        TestAssert.Assert(revoked.StatusCode == HttpStatusCode.Forbidden, "Late SMB response survived session revocation.");
        foreach (var route in hostRoutes)
        {
            using var expired = await ReadHost(route);
            TestAssert.Assert(expired.StatusCode == HttpStatusCode.Forbidden,
                "Expired SMB session retained access to a host read.");
        }
        Console.WriteLine($"PASS SMB HTTP {hostRoutes.Count} host reads, service elevation and revocation during Helper read.");
        await app.StopAsync();
        Console.WriteLine("PASS SMB loopback preview authorization, strict JSON and Linux candidate isolation.");
    }

    private sealed class FixedResolver(IFileServiceProvider provider) : IFileServiceProviderResolver
    {
        public IFileServiceProvider? Resolve(FileServiceProtocol protocol) => provider;
    }
}
