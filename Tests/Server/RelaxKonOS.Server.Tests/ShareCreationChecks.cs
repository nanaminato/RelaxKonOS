using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Server.FileServices;

public static partial class FileServiceChecks
{
    private sealed class CreationClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CreationResolver(IFileServiceProvider provider) : IFileServiceProviderResolver
    {
        public IFileServiceProvider Resolve(FileServiceProtocol protocol) => provider;
    }

    private static async Task CheckCreationContextAsync(IServiceProvider services, ClaimsPrincipal user)
    {
        var clock = new CreationClock();
        var refs = new RelaxKonOS.Server.FileServices.ShareReferences(clock);
        var native = new FakeWindowsPlatform();
        var ledger = new FakeWindowsLedger();
        var windows = new WindowsSmbFileServiceProvider(native, ledger);
        var manager = new FileServiceManager(new CreationResolver(windows));
        var reads = ActivatorUtilities.CreateInstance<ShareReadSession>(services, manager, refs);
        var http = new DefaultHttpContext { User = user };
        var scope = (await reads.CaptureAsync(user, default))!;
        var location = new ShareCreationLocation("New", Path.GetFullPath("private-directory"));
        async Task<ShareCreationContext> Issue() =>
            ((Ok<ShareCreationContext>)await reads.CreationContextAsync(http, location, default)).Value!;
        var initial = await Issue();
        var renewed = await Issue();
        var target = refs.ResolveCreation(scope, initial.ParentRef, initial.ExpectedRevision, initial.DirectoryRef);
        Check(target?.Location == location && http.Response.Headers.CacheControl == "no-store" &&
            initial.ExpectedRevision == renewed.ExpectedRevision && initial.ParentRef != renewed.ParentRef &&
            !JsonSerializer.Serialize(initial).Contains("private-directory") && native.Shares.Count == 0 &&
            (await ledger.ListAsync(default)).Count == 0, "Creation discovery exposed a path or reserved a share.");
        Check(refs.ResolveCreation(scope, initial.ParentRef, initial.ExpectedRevision, renewed.DirectoryRef) == null &&
            refs.ResolveCreation(scope with { SessionId = Guid.NewGuid() }, initial.ParentRef, initial.ExpectedRevision, initial.DirectoryRef) == null &&
            refs.ResolveCreation(scope, initial.ParentRef, new string('0', 64), initial.DirectoryRef) == null &&
            refs.ResolveCreation(scope, initial.ParentRef, initial.ExpectedRevision, initial.DirectoryRef + "A") == null &&
            !refs.Valid(scope, "sh_" + initial.ParentRef[3..]), "Creation references could be mixed, replayed or retagged.");
        var existing = new FileShareDto("Existing", "Existing", location.Path, null, true, true, false, [], false);
        native.Shares.Add(existing);
        var changed = await Issue();
        Check(changed.ExpectedRevision != initial.ExpectedRevision &&
            await reads.CreationContextAsync(http, location with { Name = "existing" }, default) is Conflict,
            "Native addition or case-insensitive duplicate ignored.");
        native.Shares.Add(existing with { Id = "Second", Name = "Second" });
        var ordered = await Issue();
        native.Shares.Reverse();
        Check((await Issue()).ExpectedRevision == ordered.ExpectedRevision, "Enumeration order changed parent revision.");
        native.Complete = false;
        Check(await reads.CreationContextAsync(http, location, default) is IStatusCodeHttpResult { StatusCode: 503 },
            "Partial inventory authorized creation.");
        clock.Now = clock.Now.AddMinutes(5);
        Check(refs.ResolveCreation(scope, initial.ParentRef, initial.ExpectedRevision, initial.DirectoryRef) == null,
            "Expired creation scope still resolved.");
        Console.WriteLine("PASS SMB creation references, scope separation, expiry and inventory revisions.");
    }
}
