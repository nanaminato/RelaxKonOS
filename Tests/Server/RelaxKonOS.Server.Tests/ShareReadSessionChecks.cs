using System.Security.Claims;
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

internal static class ShareReadSessionChecks
{
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static async Task RunAsync(IFileServiceProvider fixture, Action<Action> intercept)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(o =>
        {
            o.AddPolicy("FileServicesRead", p => p.RequireRole("reader"));
            o.AddPolicy("FileServicesManage", p => p.RequireRole("manager"));
        });
        services.AddSingleton<IServerModeResolver, ProgressTestMode>();
        FileServicesLiveChecks.RegisterShareSession(services);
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
        clock.Now = clock.Now.AddMinutes(5);
        TestAssert.Assert(await session.ReadAsync(http, key, default) is NotFound && calls == 2,
            "Expired share reference reached the provider.");
        intercept(() => resolve.GetRequiredService<SessionValidityService>().ExpireSession(http.User));
        TestAssert.Assert(await session.ReadAsync(http, null, default) is ForbidHttpResult,
            "Session revoked during observation received share data.");
        Console.WriteLine("PASS SMB scoped references, independent permissions, expiry and post-read revocation.");
    }
}
