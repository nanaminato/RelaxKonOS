using Microsoft.AspNetCore.Http;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Files;
using Op = RelaxKonOS.Protocol.UserExecution.UserExecutionOperationKind;

internal static class EditorExecutionChecks
{
    private sealed class Owner : IUserExecutionContextResolver
    {
        public UserExecutionContext Current = new(Guid.NewGuid(), new(HostPlatformKind.Linux, "1001", "editor", "/home/editor"));
        public UserExecutionContext Resolve(ClaimsPrincipal principal) => Current;
    }

    private sealed class Grants : IHostFileAuthorizationService
    {
        public bool Root;
        public int Attempts;
        public bool IsRoot(ClaimsPrincipal principal) => Root;
        public PrivilegedFileAuthorizationSource? Authorize(ClaimsPrincipal principal, FileElevationCapability capability, params string[] paths)
        {
            Attempts++;
            return PrivilegedFileAuthorizationSource.HostAdministrator;
        }
    }

    private sealed class Transport : IUserExecutionTransport
    {
        public List<Op> Calls { get; } = [];
        public required Func<UserExecutionRequest, CancellationToken, Task<UserExecutionResult>> Respond;
        public Task<UserExecutionResult> ExecuteAsync(UserExecutionRequest request, CancellationToken cancellationToken)
        {
            if (!UserExecutionRequestPolicy.IsValid(request, terminal: false) || request.Overwrite)
                throw new Exception("Invalid editor Helper envelope.");
            Calls.Add(request.Operation);
            return Respond(request, cancellationToken);
        }
    }

    private static UserExecutionResult Success<T>(T value) =>
        new(true, Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value)));

    public static async Task RunAsync(IServerModeResolver mode)
    {
        var owner = new Owner();
        var grants = new Grants();
        var transport = new Transport { Respond = (_, _) => throw new Exception("Unexpected Helper dispatch.") };
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext
            { User = new ClaimsPrincipal(new ClaimsIdentity([], "test")) } };
        var files = new UserExecutionFileService(new LocalFileService(mode), owner, transport, mode, http, grants, null!);
        var editor = new ConditionalFileEditor(files);
        var path = Path.Combine(Path.GetTempPath(), "editor-" + Guid.NewGuid().ToString("N") + ".txt");
        var create = new ConditionalFileWriteRequest(path, [42], null);
        var replace = create with { ExpectedVersion = GitTextFileWrite.Version([7]) };
        async Task Reject<T>(ConditionalFileWriteRequest request, params Op[] expected) where T : Exception
        {
            transport.Calls.Clear();
            try { await editor.SaveAsync(request, default); }
            catch (T)
            {
                if (!transport.Calls.SequenceEqual(expected) || grants.Attempts != 0)
                    throw new Exception("Editor denial reached a different operation or privilege boundary.");
                return;
            }
            throw new Exception("Editor refusal was not propagated.");
        }

        grants.Root = true;
        await Reject<UnauthorizedAccessException>(create);
        await Reject<UnauthorizedAccessException>(replace);
        grants.Root = false;
        foreach (var denied in new[] { Op.FileCreateStaging, Op.FileAppendStaging, Op.FileMove, Op.FileWriteIfMatch })
        {
            transport.Respond = (r, _) => Task.FromResult(r.Operation == denied
                ? new UserExecutionResult(false, ProblemCode: UserExecutionProblemCode.AccessDenied)
                : r.Operation switch
                {
                    Op.FileCreateStaging or Op.FileDeleteStaging => Success(true),
                    Op.FileAppendStaging => Success(1L),
                    _ => throw new Exception("Unexpected fallback")
                });
            if (denied == Op.FileWriteIfMatch) await Reject<UnauthorizedAccessException>(replace, denied);
            else if (denied == Op.FileCreateStaging) await Reject<UnauthorizedAccessException>(create, denied);
            else if (denied == Op.FileAppendStaging)
                await Reject<UnauthorizedAccessException>(create, Op.FileCreateStaging, denied, Op.FileDeleteStaging);
            else await Reject<UnauthorizedAccessException>(create, Op.FileCreateStaging, Op.FileAppendStaging, denied);
        }

        transport.Respond = (_, _) => Task.FromResult(Success(false));
        await Reject<IOException>(create, Op.FileCreateStaging);
        transport.Respond = (_, _) =>
        {
            owner.Current = owner.Current with { RelaxKonOsUserId = Guid.NewGuid() };
            return Task.FromResult(Success(true));
        };
        await Reject<UnauthorizedAccessException>(create, Op.FileCreateStaging);

        using var cancel = new CancellationTokenSource();
        transport.Respond = (r, token) =>
        {
            if (r.Operation != Op.FileWriteIfMatch || r.ExpectedSha256 != replace.ExpectedVersion)
                throw new Exception("Wrong conditional Helper operation.");
            cancel.Cancel();
            token.ThrowIfCancellationRequested();
            throw new Exception("Cancellation did not reach Helper transport.");
        };
        try { await editor.SaveAsync(replace, cancel.Token); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Console.WriteLine("PASS editor Helper boundary: root, denial, staging receipt, owner change and in-flight cancellation.");
            return;
        }
        throw new Exception("Cancelled editor write reported success.");
    }
}
