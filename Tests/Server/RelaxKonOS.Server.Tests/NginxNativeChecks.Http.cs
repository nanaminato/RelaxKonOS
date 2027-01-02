using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.WebServer;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    private sealed class FixtureExecutions(string root, PinnedValidation? validator) : INativeSiteExecutionFactory
    {
        internal readonly TempPlatform Target = new(Path.Combine(root, "conf", "nginx.conf"), validator);
        private readonly NginxDirectorySource _files = new([Path.Combine(root, "conf")]);
        private readonly IDataProtectionProvider _keys = DataProtectionProvider.Create(
            Directory.CreateDirectory(Path.Combine(root, "keys")));

        public INativeSiteExecution Bind(ObservationScope scope, string instanceRef, ApplySiteChangeRequest request) =>
            new NginxLocalSiteExecution(request.OperationId, _files,
                new NginxRecoveryVault(Path.Combine(root, "data"), scope.HostId, scope.SubjectId.ToString("N"),
                    _keys, TimeProvider.System), Target, TimeProvider.System);
    }

    // Test-only, single temporary file. No service or actual platform exchange is available here.
    private sealed class TempPlatform(string entry, PinnedValidation? validator = null) : INginxPlatformSession
    {
        internal readonly List<string> Calls = [];
        internal Func<CancellationToken, Task>? BeforePrepare;
        internal bool FailValidation;
        internal bool InvalidCandidate;
        internal Action<Guid, bool>? BeforeValidate;
        public async Task<bool> ValidateIsolatedAsync(NginxRecoveryImage snapshot, NginxPlannedChange plan, CancellationToken ct)
        {
            if (snapshot.Path != entry) throw new InvalidOperationException();
            if (BeforePrepare != null) await BeforePrepare(ct);
            Calls.Add("prepare");
            if (InvalidCandidate)
                return validator != null && await validator.ValidateAsync("events {} http { invalid_test_directive; }"u8.ToArray(), ct);
            return NginxSyntax.Parse(plan.Patch.Candidate, ct).Directives.Count > 0
                && (validator == null || await validator.ValidateAsync(plan.Patch.Candidate, ct));
        }

        public async Task<SiteExchange> ExchangeIfUnchangedAsync(NginxRecoveryImage snapshot, NginxFileImage expected,
            ReadOnlyMemory<byte> replacement, bool restore, CancellationToken ct)
        {
            if (snapshot.Path != entry) throw new InvalidOperationException();
            Calls.Add(restore ? "undo" : "swap");
            if (OperatingSystem.IsWindows())
                return await new NginxDirectorySource([Path.GetDirectoryName(entry)!])
                    .ExchangeWindowsAsync(snapshot, expected, replacement, restore, ct);
            await using var file = new FileStream(entry, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var original = new byte[checked((int)file.Length)];
            await file.ReadExactlyAsync(original, ct);
            if (!original.AsSpan().SequenceEqual(expected.Bytes)) return SiteExchange.Conflict;
            file.Position = 0;
            await file.WriteAsync(replacement, ct);
            file.SetLength(replacement.Length);
            file.Flush(true);
            return SiteExchange.Applied;
        }

        public async Task<bool> ValidateEntryAsync(Guid id, bool original, CancellationToken ct)
        {
            BeforeValidate?.Invoke(id, original);
            Calls.Add(original ? "old-test" : "test");
            var reader = new NginxConfigurationReader(new NginxDirectorySource([Path.GetDirectoryName(entry)!]), TimeProvider.System);
            if (validator != null && !await validator.ValidateAsync(null, ct)) return false;
            return (original || !FailValidation) && (await reader.ReadGraphAsync("fixture", entry, ct)).Revision != null;
        }
        public Task<SiteReload> ReloadAsync(Guid id, bool original, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> OwnsListenersAsync(Guid id, IReadOnlyList<NginxRouteCheck> checks, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FixtureAuthority(NginxReviewContext context) : INginxReviewAuthority
    {
        internal int Calls;
        internal bool Drift;
        public Task<NginxReviewContext?> AuthorizeAsync(ObservationScope scope, string instanceRef,
            SiteChangeIntent intent, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<NginxReviewContext?>(Drift ? context with { PlanStamp = Guid.NewGuid().ToString() } : context);
        }
    }

    private static async Task HttpAsync(NginxReadSession api, ClaimsPrincipal user, string reference, string root,
        NginxPreviewSession preview, FixtureAuthority authority, NginxSiteDirectories directories, PinnedValidation? validator,
        RelaxKonOS.Server.Storage.ISessionRepository sessions)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test")
            .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IServerModeResolver>(new UploadSessionChecks.SystemMode());
        builder.Services.AddSingleton(api);
        builder.Services.AddSingleton(preview);
        builder.Services.AddSingleton(directories);
        using var state = new HostElevationSessionState();
        var elevations = new HostElevationSessionStore(new TestHostAccountPrivilegeService(),
            new UploadSessionChecks.SystemMode(), state);
        var environment = new TestHostEnvironment(root);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Provider"] = "memory" }).Build();
        using var operations = new WebServerOperationStore(environment, new HostOperationJournal(environment, config),
            NullLogger<WebServerOperationStore>.Instance, new TestResidentBackgroundLeases());
        await operations.StartAsync(default);
        Directory.CreateDirectory(Path.Combine(root, "data"));
        var executions = new FixtureExecutions(root, validator);
        builder.Services.AddSingleton(new NginxApplySession(api, preview, elevations, operations, executions));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.Use(async (context, next) => { context.User = user; await next(); });
        app.UseAuthorization();
        app.MapNativeNginx();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var json = RelaxKonOsJsonOptions.Default;
        using var retired = await client.PostAsync(WebServerApiRoutes.Native + "/discover", null);
        TestAssert.Assert(retired.StatusCode == HttpStatusCode.MethodNotAllowed,
            "Retired native discovery POST still accepts requests.");
        using var discovered = await client.GetAsync(WebServerApiRoutes.Native);
        Console.WriteLine("PASS native Nginx inventory GET and retired discovery POST rejection.");
        discovered.EnsureSuccessStatusCode();
        var raw = await discovered.Content.ReadAsStringAsync();
        var inventory = JsonSerializer.Deserialize<Observation<WebServerInstanceItem>>(raw, json)!;
        var list = await client.GetFromJsonAsync<Observation<WebServerInstanceItem>>(WebServerApiRoutes.Native, json);
        var detail = await client.GetFromJsonAsync<Observation<WebServerInstanceItem>>(
            WebServerApiRoutes.NativeById.Replace("{id}", reference), json);
        TestAssert.Assert(!raw.Contains(Path.GetFileName(root), StringComparison.Ordinal)
            && inventory.Items.Single().ProcessState == WebServerProcessState.Stopped
            && inventory.Items.Single().InstanceRef == reference && list!.Items.Single().InstanceRef == reference
            && detail!.Items.Single().InstanceRef == reference, "HTTP discovery, list and detail use the same private reference.");
        var sitesRoute = WebServerApiRoutes.NativeSites.Replace("{id}", reference);
        var sites = await client.GetFromJsonAsync<WebServerSiteObservation>(sitesRoute, json);
        TestAssert.Assert(sites!.Summary.Outcome == ObservationOutcome.Complete && sites.CreateTargetRef == null
            && sites.Items.Single().Actions.Single(a => a.Action == "preview").Availability == ActionAvailability.Denied
            && sites.Items.Single().Listeners.Single().Value == "8000", "HTTP finds native listeners without platform metadata.");
        using var obsolete = await client.GetAsync(WebServerApiRoutes.NativeSites.Replace("{id}", new string('a', 32)));
        using var write = await client.PostAsync(sitesRoute, null);
        TestAssert.Assert(obsolete.StatusCode == HttpStatusCode.NotFound && write.StatusCode == HttpStatusCode.BadRequest,
            "Old executable identifiers and unreviewed writes cannot enter the isolated reader.");
        var identity = (ClaimsIdentity)user.Identity!;
        var row = sites.Items.Single();
        var intent = new SiteChangeIntent(SiteChangeKind.Update, row.Revision, row.SiteRef,
            Changes: [new(row.Listeners.Single().FieldRef, SiteFieldKind.ListenPort, Port: 8010)]);
        var route = WebServerApiRoutes.SitePreview.Replace("{id}", reference);
        using var unauthorized = await client.PostAsJsonAsync(route, intent, json);
        TestAssert.Assert(unauthorized.StatusCode == HttpStatusCode.Forbidden && authority.Calls == 0,
            "Read-only access never reaches the host-wide inventory.");
        var writeClaim = new Claim("write", "true");
        identity.AddClaim(writeClaim);
        using var response = await client.PostAsJsonAsync(route, intent, json);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<SiteChangePreview>(json);
        TestAssert.Assert(result?.Differences is [{ Before: "8000", After: "8010" }] && authority.Calls == 2,
            "HTTP preview reauthorizes the complete plan.");
        authority.Drift = true;
        using var drift = await client.PostAsJsonAsync(route, intent, json);
        TestAssert.Assert(drift.StatusCode == HttpStatusCode.Conflict
            && await File.ReadAllTextAsync(Path.Combine(root, "conf", "nginx.conf")) == "events {} http { server { listen 8000; } }",
            "A changed authorization plan invalidates preview without changing the entry.");
        authority.Drift = false;
        identity.AddClaim(new("jti", Guid.NewGuid().ToString()));
        var request = new ApplySiteChangeRequest(Guid.NewGuid(), result!.ReviewId, intent);
        var query = WebServerApiRoutes.NativeOperations.Replace("{operationId}", request.OperationId.ToString());
        elevations.Grant(user, HostElevationCapability.NginxConfigurationWrite, "other", false, "fixture");
        using var denied = await client.PostAsJsonAsync(sitesRoute, request, json);
        TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden && executions.Target.Calls.Count == 0,
            "Another instance's elevation must not authorize the reviewed write.");
        elevations.Grant(user, HostElevationCapability.NginxConfigurationWrite, reference, false, "fixture");
        using var missing = await client.PostAsJsonAsync(sitesRoute,
            request with { Intent = intent with { ExpectedRevision = null } }, json);
        TestAssert.Assert((int)missing.StatusCode == 428, "Missing native revision is a precondition failure.");
        executions.Target.InvalidCandidate = true;
        using var invalid = await client.PostAsJsonAsync(sitesRoute, request with { OperationId = Guid.NewGuid() }, json);
        TestAssert.Assert(invalid.StatusCode == HttpStatusCode.UnprocessableEntity
            && await invalid.Content.ReadFromJsonAsync<SiteChangeResult>(json)
                is { Outcome: SiteChangeOutcome.ValidationFailed, ValidationPassed: false, Switched: false }
            && executions.Target.Calls is ["prepare"]
            && (await client.GetFromJsonAsync<WebServerSiteObservation>(sitesRoute, json))!.Revision == row.Revision,
            "An invalid candidate must report preflight failure without elevation retry or configuration change.");
        executions.Target.InvalidCandidate = false;
        executions.Target.Calls.Clear();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        executions.Target.BeforePrepare = async ct =>
        {
            started.TrySetResult();
            await resume.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
        };
        executions.Target.BeforeValidate = (id, original) => SnapshotLedger(root, id, original);
        var applying = client.PostAsJsonAsync(sitesRoute, request, json);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var pending = await client.PostAsJsonAsync(sitesRoute, request, json);
            TestAssert.Assert(pending.StatusCode == HttpStatusCode.Accepted
                && pending.Headers.Location?.OriginalString == query
                && await pending.Content.ReadFromJsonAsync<SiteChangeResult>(json)
                    is { Outcome: SiteChangeOutcome.InProgress, Switched: null },
                "A duplicate in flight returns the operation location without waiting for the writer.");
        }
        finally { resume.TrySetResult(); }
        using var applied = await applying;
        executions.Target.BeforePrepare = null;
        applied.EnsureSuccessStatusCode();
        var receipt = await applied.Content.ReadFromJsonAsync<SiteChangeResult>(json);
        using var duplicate = await client.PostAsJsonAsync(sitesRoute, request, json);
        using var collision = await client.PostAsJsonAsync(sitesRoute,
            request with { ReviewId = "nr_" + new string('0', 80) }, json);
        TestAssert.Assert(receipt is { Outcome: SiteChangeOutcome.DiskVerified, Switched: true, ValidationPassed: true,
                ReloadConfirmed: null, ProbePassed: null } && receipt.OperationId == request.OperationId
            && receipt == await duplicate.Content.ReadFromJsonAsync<SiteChangeResult>(json)
            && receipt == await client.GetFromJsonAsync<SiteChangeResult>(query, json)
            && collision.StatusCode == HttpStatusCode.Conflict && executions.Target.Calls is ["prepare", "swap", "test"],
            "A scoped operation can be queried and repeated without redispatch.");
        var scope = await api.CaptureAsync(user, default) ?? throw new InvalidOperationException();
        await VerifySealedRecoveryAsync(root, scope, request.OperationId, false);
        using var stale = await client.PostAsJsonAsync(route, intent, json);
        var refreshed = await client.GetFromJsonAsync<WebServerSiteObservation>(sitesRoute, json);
        row = refreshed!.Items.Single();
        TestAssert.Assert(stale.StatusCode == HttpStatusCode.Conflict && row.Listeners.Single().Value == "8010"
            && row.Revision != intent.ExpectedRevision, "HTTP reads the changed temporary configuration and rejects stale edits.");
        var delete = new SiteChangeIntent(SiteChangeKind.Delete, row.Revision, row.SiteRef);
        using var deletePreview = await client.PostAsJsonAsync(route, delete, json);
        deletePreview.EnsureSuccessStatusCode();
        var deleteRequest = new ApplySiteChangeRequest(Guid.NewGuid(),
            (await deletePreview.Content.ReadFromJsonAsync<SiteChangePreview>(json))!.ReviewId, delete);
        async Task<HttpResponseMessage> DeleteAsync(string site)
        {
            using var message = new HttpRequestMessage(HttpMethod.Delete,
                WebServerApiRoutes.NativeSiteById.Replace("{id}", reference).Replace("{siteId}", site))
                { Content = JsonContent.Create(deleteRequest, options: json) };
            return await client.SendAsync(message);
        }
        using var mismatch = await DeleteAsync("ns_" + new string('0', 64));
        using var wrongVerb = await client.PostAsJsonAsync(sitesRoute, deleteRequest, json);
        executions.Target.FailValidation = true;
        using var compensated = await DeleteAsync(row.SiteRef);
        var restored = await client.GetFromJsonAsync<WebServerSiteObservation>(sitesRoute, json);
        TestAssert.Assert(await compensated.Content.ReadFromJsonAsync<SiteChangeResult>(json)
                is { Outcome: SiteChangeOutcome.Restored, ValidationPassed: false }
            && restored!.Items.Single().Revision == row.Revision, "Failed validation restores the authenticated original.");
        await VerifySealedRecoveryAsync(root, scope, deleteRequest.OperationId, true);
        executions.Target.BeforeValidate = null;
        executions.Target.FailValidation = false;
        deleteRequest = deleteRequest with { OperationId = Guid.NewGuid() };
        using var deleted = await DeleteAsync(row.SiteRef);
        TestAssert.Assert(mismatch.StatusCode == HttpStatusCode.BadRequest && wrongVerb.StatusCode == HttpStatusCode.BadRequest
            && deleted.IsSuccessStatusCode && executions.Target.Calls.Count == 11
            && (await client.GetFromJsonAsync<WebServerSiteObservation>(sitesRoute, json))!.Items.Count == 0,
            "Only the reviewed delete route may dispatch removal.");
        var empty = await client.GetFromJsonAsync<WebServerSiteObservation>(sitesRoute, json);
        TestAssert.Assert(empty is { Revision: not null, CreateTargetRef: not null, Items.Count: 0 },
            "An empty graph has its own revision and a proposed insertion point.");
        var pick = WebServerApiRoutes.SiteDirectory.Replace("{id}", reference);
        var path = Path.Combine(root, "www");
        Task<HttpResponseMessage> Choose(string selected) => client.PostAsJsonAsync(pick, new SiteDirectorySelection(selected), json);
        using var noList = await Choose(path);
        identity.AddClaim(new("list", "true"));
        using var outside = await Choose(Path.Combine(root, "conf"));
        using var choice = await Choose(path);
        choice.EnsureSuccessStatusCode();
        var ticket = await choice.Content.ReadFromJsonAsync<SiteDirectoryReference>(json);
        TestAssert.Assert(noList.StatusCode == HttpStatusCode.Forbidden && outside.StatusCode == HttpStatusCode.Forbidden
            && ticket != null && !(await choice.Content.ReadAsStringAsync()).Contains(Path.GetFileName(root)),
            "File list and publication scope are independent and path disclosure is unnecessary.");
        var create = new SiteChangeIntent(SiteChangeKind.Create, empty!.Revision, CreateTargetRef: empty.CreateTargetRef,
            NewSite: new("created.example", 8090, ticket!.RootRef));
        identity.RemoveClaim(identity.FindFirst("list")!);
        using var revoked = await client.PostAsJsonAsync(route, create, json);
        identity.AddClaim(new("list", "true"));
        Directory.Move(path, path + ".old");
        Directory.CreateDirectory(path);
        using var replaced = await client.PostAsJsonAsync(route, create, json);
        TestAssert.Assert(revoked.StatusCode == HttpStatusCode.Forbidden && replaced.StatusCode == HttpStatusCode.Forbidden,
            "Neither revoked access nor a replacement at the same path inherits the grant.");
        Directory.Delete(path);
        Directory.Move(path + ".old", path);
        using var proposed = await client.PostAsJsonAsync(route, create, json);
        proposed.EnsureSuccessStatusCode();
        var approved = await proposed.Content.ReadFromJsonAsync<SiteChangePreview>(json);
        using var created = await client.PostAsJsonAsync(sitesRoute,
            new ApplySiteChangeRequest(Guid.NewGuid(), approved!.ReviewId, create), json);
        created.EnsureSuccessStatusCode();
        var current = await client.GetFromJsonAsync<WebServerSiteObservation>(sitesRoute, json);
        TestAssert.Assert(current!.Revision != empty.Revision && current.Items.Single().Names.Single().Value == "created.example"
            && current.Items.Single().Actions.Single(a => a.Action == "preview").Availability == ActionAvailability.Allowed
            && current.Items.Single().Actions.Single(a => a.Action == "update").Availability == ActionAvailability.Denied,
            "Preview is distinct from write authorization, including for the first site.");
        identity.RemoveClaim(identity.FindFirst("write")!);
        var workspace = identity.FindFirst("workspace_id")!;
        var sid = identity.FindFirst("sid")!;
        var peer = sessions.Add(new()
        {
            Id = Guid.NewGuid(), UserId = Guid.Parse(identity.FindFirst("sub")!.Value),
            WorkspaceId = Guid.NewGuid(), DeviceId = Guid.Parse(identity.FindFirst("device_id")!.Value),
            AuthenticationMethod = "system", Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Active
        });
        identity.RemoveClaim(workspace);
        identity.AddClaim(new("workspace_id", peer.WorkspaceId.ToString()));
        try
        {
            using var swappedWorkspace = await client.GetAsync(query);
            TestAssert.Assert(swappedWorkspace.StatusCode == HttpStatusCode.Forbidden, $"A changed workspace cannot borrow the old login ({swappedWorkspace.StatusCode}).");
            identity.RemoveClaim(sid);
            identity.AddClaim(new("sid", peer.Id.ToString()));
            using var foreign = await client.GetAsync(query);
            TestAssert.Assert(foreign.StatusCode == HttpStatusCode.NotFound, "Operation queries are workspace-bound.");
            using var other = await client.GetAsync(sitesRoute);
            TestAssert.Assert(other.StatusCode == HttpStatusCode.NotFound, "The HTTP reader never reuses another workspace's reference.");
            Console.WriteLine("PASS Nginx mismatched workspace 403, distinct live login in other workspace 404 for receipt and site reference.");
        }
        finally
        {
            identity.RemoveClaim(identity.FindFirst("workspace_id")!);
            identity.AddClaim(workspace);
            identity.RemoveClaim(identity.FindFirst("sid")!);
            identity.AddClaim(sid);
            await operations.StopAsync(default);
        }
    }
}
