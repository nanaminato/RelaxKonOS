using System.Security.Claims;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.UserExecution;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Server.FileServices;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.Server.Files;

internal static class ShareReadSessionChecks
{
    private static void CheckLocalDirectories()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("smb-acl-");
        try
        {
            var first = root.CreateSubdirectory("first");
            var second = root.CreateSubdirectory("second");
            var original = ShareDirectorySecurity.Read(first.FullName);
            if (OperatingSystem.IsWindows())
            {
                var moved = Path.Combine(root.FullName, "moved");
                using (var pinned = ShareDirectorySecurity.PinForPublication(first.FullName))
                {
                    TestAssert.Assert(pinned.Identity == original.Identity, "Creation pinned a different directory.");
                    try { Directory.Move(first.FullName, moved); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    TestAssert.Assert(!Directory.Exists(moved), "Pinned directory could be replaced.");
                }
                Directory.Move(first.FullName, moved);
                Directory.Move(moved, first.FullName);
            }
            TestAssert.Assert(original == ShareDirectorySecurity.Read(first.FullName) &&
                original.Identity != ShareDirectorySecurity.Read(second.FullName).Identity &&
                (OperatingSystem.IsWindows() ? original.Windows != null && original.Unix == null :
                    original.Windows == null && original.Unix != null), "Directory evidence was unstable or lost identity.");
            var request = new UserExecutionRequest(new(OperatingSystem.IsWindows() ? HostPlatformKind.Windows :
                HostPlatformKind.Linux, "test", "test", root.FullName), UserExecutionOperationKind.FileDirectorySecurity,
                first.FullName, OperationId: Guid.NewGuid());
            TestAssert.Assert(UserExecutionRequestPolicy.IsValid(request, false) &&
                !UserExecutionRequestPolicy.IsValid(request with { UnixMode = 511 }, false) &&
                !UserExecutionRequestPolicy.IsValid(request with { Version = "1.16" }, false) &&
                !UserExecutionRequestPolicy.IsValid(request with { DestinationPath = second.FullName }, false),
                "Directory inspection accepted a mutation or previous protocol.");
            var file = Path.Combine(root.FullName, "file");
            File.WriteAllText(file, "ordinary");
            foreach (var path in new[] { file, Path.Combine(root.FullName, "first", "..", "second"), "relative" })
            {
                try { ShareDirectorySecurity.Read(path); }
                catch (UnauthorizedAccessException) { continue; }
                throw new Exception("Invalid directory target returned permission evidence.");
            }
            Console.WriteLine("PASS local SMB directory evidence and closed request shape.");
        }
        finally { root.Delete(true); }
    }

    private sealed class DirectoryFixture : IShareDirectoryReader
    {
        internal DirectorySecurityEvidence? Evidence;
        internal int Reads;
        internal bool Change;
        public Task<DirectorySecurityEvidence?> ReadAsync(ClaimsPrincipal principal, ObservationScope scope,
            string path, CancellationToken ct)
        {
            Reads++;
            return Task.FromResult(Evidence != null && Change && Reads % 2 == 0
                ? Evidence with { Identity = "replaced" } : Evidence);
        }
    }

    private sealed class UserFixture(Guid id) : IUserExecutionContextResolver
    {
        public UserExecutionContext Resolve(ClaimsPrincipal principal) =>
            new(id, new(HostPlatformKind.Windows, "S-1-5-21-1-2-3-1001", "sample", "home"));
    }

    private sealed class Transport : IUserExecutionTransport
    {
        public int Reads;
        public Task<UserExecutionResult> ExecuteAsync(UserExecutionRequest request, CancellationToken cancellationToken = default)
        {
            Reads++;
            TestAssert.Assert(request.Operation == UserExecutionOperationKind.FileDirectorySecurity &&
                request.Identity.StableIdentity == "S-1-5-21-1-2-3-1001" && UserExecutionRequestPolicy.IsValid(request, false),
                "Directory ACL request bypassed ordinary user scope.");
            return Task.FromResult(new UserExecutionResult(false, ProblemCode: UserExecutionProblemCode.AccessDenied));
        }
    }

    private sealed class PreviewTransport : RelaxKonOS.Server.Privileged.IPrivilegedOperationTransport
    {
        internal int Calls;
        public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            TestAssert.Assert(request.Operation == PrivilegedOperationKind.SmbPreviewLinuxPatch &&
                request.SmbLinuxPatch?.IsValid() == true && request.SmbShare == null,
                "A preview attempted a mutation or an unbounded read.");
            var proof = new SmbLinuxPatchEvidence(new string('A', 64), new string('B', 64), true, null);
            return Task.FromResult(new PrivilegedOperationResult(true, OutputBase64:
                Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(proof))));
        }
    }

    private static void CheckIntentWire()
    {
        var intent = new ShareChangeIntent(ShareChangeKind.Patch, "key", "rev", new("", false));
        var payload = JsonSerializer.Serialize(intent, RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(JsonSerializer.Deserialize<ShareChangeIntent>(payload, RelaxKonOsJsonOptions.Default) == intent,
            "Clearing a description or setting false was lost.");
        foreach (var invalid in new[]
        {
            payload.Replace("\"readOnly\":false", "\"readOnly\":true,\"readOnly\":false"),
            payload.Replace("\"readOnly\"", "\"ReadOnly\""), payload.Replace("\"description\"", "\"path\""),
            payload.Replace("\"patch\":{", "\"patch\":{\"permissions\":[],"),
            payload.Replace("\"patch\"", "\"removeDefinition\""),
            payload.Replace("\"readOnly\":false", "\"readOnly\":null"),
            payload.Replace("\"description\":\"\",\"readOnly\":false", "")
        })
        {
            try { JsonSerializer.Deserialize<ShareChangeIntent>(invalid, RelaxKonOsJsonOptions.Default); }
            catch (JsonException) { continue; }
            throw new Exception("Unsafe property intent accepted.");
        }
    }

    private sealed class SwapAfterRead(RelaxKonOS.Server.Privileged.IPrivilegedOperationTransport transport,
        HttpContext context) : RelaxKonOS.Server.Privileged.IPrivilegedOperationTransport
    {
        internal int Reads;
        public async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request.Operation != PrivilegedOperationKind.SmbObserveWindowsShares)
                throw new InvalidOperationException("Unexpected native operation.");
            var result = await transport.ExecuteAsync(request, cancellationToken);
            if (result.Success && ++Reads == 2) context.User = context.User.Clone();
            return result;
        }
    }

    internal static async Task CheckNativeCallerAsync(RelaxKonOS.Server.Privileged.IPrivilegedOperationTransport transport,
        WindowsSmbOwnershipLedger ledger, CancellationToken ct)
    {
        var http = new DefaultHttpContext();
        var probe = new SwapAfterRead(transport, http);
        var windows = new WindowsSmbFileServiceProvider(new WindowsSmbPlatformAdapter(new PrivilegedSmbOperations(probe)), ledger);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(o =>
        {
            o.AddPolicy("FileServicesRead", p => p.RequireAuthenticatedUser());
            o.AddPolicy("FileServicesManage", p => p.RequireRole("manager"));
        });
        services.AddSingleton<IServerModeResolver, ProgressTestMode>();
        FileServicesLiveChecks.RegisterShareSession(services);
        services.AddSingleton<IFileServiceManager>(new FileServiceManager(new FileServiceProviderResolver([windows])));
        using var provider = services.BuildServiceProvider();
        using var request = provider.CreateScope();
        var session = request.ServiceProvider.GetRequiredService<ShareReadSession>();
        http.User = await request.ServiceProvider.GetRequiredService<IClaimsTransformation>().TransformAsync(
            new ClaimsPrincipal(new ClaimsIdentity([], "test")));
        var original = http.User;
        var first = new DefaultHttpContext { User = original };
        TestAssert.Assert(await session.ReadAsync(first, null, ct) is Ok<Observation<FileShareItem>> && probe.Reads == 1,
            "Original login did not receive the Windows inventory.");
        TestAssert.Assert(await session.ReadAsync(http, null, ct) is ForbidHttpResult && probe.Reads == 2 &&
            !ReferenceEquals(original, http.User) && http.Response.Headers.CacheControl == "no-store",
            "Native Windows inventory leaked to a same-login replacement principal.");
        Console.WriteLine("PASS Windows native SMB listing delivered once, same-login swap after second Helper read forbidden.");
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static async Task RunAsync(IFileServiceProvider fixture, Action<Action> intercept)
    {
        CheckLocalDirectories();
        CheckIntentWire();
        var services = new ServiceCollection();
        services.AddLogging();
        Action? onManage = null;
        services.AddAuthorization(o =>
        {
            o.AddPolicy(FileAuthorizationPolicies.Read, p => p.RequireClaim("read-directory"));
            o.AddPolicy("FileServicesRead", p => p.RequireRole("reader"));
            o.AddPolicy("FileServicesManage", p => p.RequireRole("manager").RequireAssertion(_ =>
            {
                onManage?.Invoke();
                return true;
            }));
        });
        services.AddSingleton<IServerModeResolver, ProgressTestMode>();
        FileServicesLiveChecks.RegisterShareSession(services);
        var previewTransport = new PreviewTransport();
        services.AddSingleton<IPrivilegedSmbOperations>(new PrivilegedSmbOperations(previewTransport));
        var directories = new DirectoryFixture();
        services.AddSingleton<IShareDirectoryReader>(directories);
        var clock = new Clock();
        var references = new RelaxKonOS.Server.FileServices.ShareReferences(clock);
        services.AddSingleton(references);
        services.AddSingleton<IFileServiceManager>(new FileServiceManager(new FileServiceProviderResolver([fixture])));
        using var provider = services.BuildServiceProvider();
        using var request = provider.CreateScope();
        var resolve = request.ServiceProvider;
        var session = resolve.GetRequiredService<ShareReadSession>();
        var http = new DefaultHttpContext();
        var calls = 0;
        intercept(() => calls++);
        TestAssert.Assert(await session.ReadAsync(http, null, default) is ForbidHttpResult && calls == 0,
            "Unauthorized listing contacted a provider.");
        http.User = await resolve.GetRequiredService<IClaimsTransformation>().TransformAsync(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "reader")], "test")));
        var scope = (await resolve.GetRequiredService<ObservationScopeFactory>().CreateAsync(http.User, ObservationPolicy.Smb, default))!;
        var listed = (Ok<Observation<FileShareItem>>)await session.ReadAsync(http, null, default);
        var item = listed.Value!.Items.Single();
        var key = item.Resource.ResourceKey;
        TestAssert.Assert(references.Valid(scope, key) && !references.Valid(scope with { HostId = "other" }, key)
            && !references.Valid(scope with { DeviceId = Guid.NewGuid() }, key)
            && !references.Valid(scope with { WorkspaceId = Guid.NewGuid() }, key)
            && !references.Valid(scope with { SessionId = Guid.NewGuid() }, key)
            && !references.Valid(scope with { SubjectId = Guid.NewGuid() }, key)
            && references.Resolve(scope, key, listed.Value with { Items = [item with
                { Resource = item.Resource with { Revision = "different" } }] }) == null,
            "Share reference did not bind scope or observed revision.");
        TestAssert.Assert(await session.ReadAsync(http, "Team", default) is NotFound && calls == 1,
            "A display name triggered a provider read.");
        var result = (Ok<SharePermissionDetails>)await session.ReadAsync(http, key, default);
        TestAssert.Assert(result.Value is { DirectoryAcl: null, PermissionRevision: null, ShareAcl.HasDeny: true,
            ShareAcl.HasInherited: true, ChangePermissions.Availability: ActionAvailability.Unknown } && calls == 2,
            "Share ACL was mistaken for directory permissions.");
        var transport = new Transport();
        var fileScopes = new ObservationScopeFactory(resolve.GetRequiredService<Microsoft.AspNetCore.Authorization.IAuthorizationService>(),
            new ProgressTestMode(), resolve.GetRequiredService<SessionValidityService>(), new UserFixture(scope.SubjectId));
        var reader = new ShareDirectoryReader(fileScopes, transport);
        TestAssert.Assert(await reader.ReadAsync(http.User, scope, Path.GetTempPath(), default) == null && transport.Reads == 0,
            "SMB read alone reached directory metadata.");
        ((ClaimsIdentity)http.User.Identity!).AddClaim(new Claim("read-directory", "yes"));
        TestAssert.Assert(await reader.ReadAsync(http.User, scope, Path.GetTempPath(), default) == null && transport.Reads == 1,
            "Denied directory access retried or elevated.");
        directories.Reads = 0;
        directories.Evidence = new("directory", "acl", new(ShareAclKind.Empty, false, false), null);
        var complete = (Ok<SharePermissionDetails>)await session.ReadAsync(http, key, default);
        TestAssert.Assert(complete.Value is { DirectoryAcl.Kind: ShareAclKind.Empty, PermissionRevision.Length: 64,
            ChangePermissions.Availability: ActionAvailability.Denied } && directories.Reads == 2,
            "Directory evidence was not independently revalidated.");
        directories.Change = true;
        TestAssert.Assert(await session.ReadAsync(http, key, default) is Conflict,
            "Replaced directory retained its permission revision.");
        directories.Change = false;
        var review = resolve.GetRequiredService<ShareChangeReview>();
        var intent = new ShareChangeIntent(ShareChangeKind.Patch, key, item.Resource.Revision, new("new"));
        var before = calls;
        TestAssert.Assert(await review.PreviewAsync(http, intent, default) is ForbidHttpResult && calls == before,
            "Read-only user triggered a preview.");
        ((ClaimsIdentity)http.User.Identity!).AddClaim(new Claim(ClaimTypes.Role, "manager"));
        TestAssert.Assert(await review.PreviewAsync(http, intent with { ExpectedRevision = null }, default)
            is IStatusCodeHttpResult { StatusCode: 428 } && calls == before &&
            await review.PreviewAsync(http, intent with { ExpectedRevision = "stale" }, default) is Conflict,
            "Missing or stale preview revision accepted.");
        var patch = ((Ok<ShareChangePreview>)await review.PreviewAsync(http, intent, default)).Value!;
        var changed = ((Ok<ShareChangePreview>)await review.PreviewAsync(http, intent with { Patch = new("different") }, default)).Value!;
        var removal = ((Ok<ShareChangePreview>)await review.PreviewAsync(http,
            intent with { Kind = ShareChangeKind.RemoveDefinition, Patch = null }, default)).Value!;
        TestAssert.Assert(patch.ReviewId != changed.ReviewId && removal.ReviewId != patch.ReviewId &&
            patch.Differences.Single() == new SharePropertyDifference("description", null, "new") &&
            removal.DirectoryPreserved && removal.AccessMayChange && removal.Blockers.Contains("creation_continuity_unverified")
            && removal.Apply.Availability == ActionAvailability.Denied && previewTransport.Calls == 0,
            "Review lost its target, action or property boundaries.");
        var priorReads = calls;
        clock.Now = clock.Now.AddMinutes(5);
        TestAssert.Assert(await session.ReadAsync(http, key, default) is NotFound &&
            await review.PreviewAsync(http, intent, default) is NotFound && calls == priorReads,
            "Expired share reference reached the provider.");
        var manager = http.User;
        intercept(() => http.User = manager.Clone());
        TestAssert.Assert(await session.ReadAsync(http, null, default) is ForbidHttpResult,
            "A different principal with identical session claims received a share listing.");
        http.User = manager;
        TestAssert.Assert(await RelaxKonOS.Server.Endpoints.FileServiceEndpoints.ReadAsync(http, session, () =>
        {
            http.User = manager.Clone();
            return Task.FromResult(true);
        }, default) is ForbidHttpResult, "A replacement principal received host status.");
        http.User = manager;
        intercept(() => calls++);
        Console.WriteLine("PASS SMB rejects same-login principal swaps during native listing and host status.");
        onManage = () => http.User = new ClaimsPrincipal();
        TestAssert.Assert(await session.ReadAsync(http, null, default) is ForbidHttpResult,
            "Replacing the actor during management authorization disclosed a listing.");
        http.User = manager;
        TestAssert.Assert(await session.CaptureManagementAsync(http, default) == null,
            "A management scope survived principal replacement.");
        http.User = manager;
        onManage = null;
        Console.WriteLine("PASS SMB rejects principal replacement during management authorization before disclosing share references.");
        intercept(() => resolve.GetRequiredService<SessionValidityService>().ExpireSession(http.User));
        TestAssert.Assert(await session.ReadAsync(http, null, default) is ForbidHttpResult,
            "Session revoked during observation received share data.");
        Console.WriteLine("PASS SMB scoped references, independent permissions, expiry and post-read revocation.");
    }
}
