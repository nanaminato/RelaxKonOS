using System.Security.Claims;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.UserExecution;

internal static class ComposeUserSourceChecks
{
    internal static async Task RunAsync(ObservationScopeFactory scopes, ClaimsPrincipal principal)
    {
        var root = Directory.CreateTempSubdirectory("compose-user-");
        try
        {
            var identity = (ClaimsIdentity)principal.Identity!;
            var transport = new Transport();
            var access = new ComposeUserSourceAccess(principal, scopes, transport);
            var scope = await scopes.CreateAsync(principal, ObservationPolicy.Docker, default) ?? throw new Exception();
            Task<PinnedInputSet> Read() => access.ReadAsUserAsync(scope, root.FullName, ["base.yml", "selected.env"], default);
            await Denied(Read);
            TestAssert.Assert(transport.Calls == 0, "Docker observation alone authorized source access");
            var read = new Claim(RelaxKonOsAuthSchemes.ScopeClaim, FileAuthorizationPolicies.ScopeForPolicy(FileAuthorizationPolicies.Read));
            identity.AddClaim(read);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "base.yml"), "services: {}");
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "selected.env"), "TEST=fixture");
            await Denied(() => access.ReadAsUserAsync(scope with { DeviceId = Guid.NewGuid() }, root.FullName, ["base.yml"], default));
            await Denied(() => access.ReadAsUserAsync(scope, root.FullName, ["../other"], default));
            TestAssert.Assert(transport.Calls == 0, "Invalid source request dispatched");
            var inputs = await Read();
            TestAssert.Assert(inputs.Inputs.Count == 2 && inputs.Inputs[0].Content.AsSpan().SequenceEqual("services: {}"u8) &&
                transport.Calls == 1, "Pinned set lost order or content");
            var req = transport.Last!;
            foreach (var bad in new[] {
                req with { Operation = UserExecutionOperationKind.FileReadText }, req with { OperationId = null },
                req with { PinnedPaths = [] }, req with { PinnedPaths = ["a", "a"] },
                req with { PinnedPaths = ["./file"] }, req with { PinnedPaths = ["a/../b"] },
                req with { PinnedPaths = [root.FullName] }, req with { PinnedPaths = Enumerable.Range(0,33).Select(i => i.ToString()).ToArray() },
                req with { Identity = req.Identity with { StableIdentity = "0" } },
                req with { Identity = req.Identity with { StableIdentity = "S-1-5-18" } },
                req with { Version = "1.17" }, req with { Overwrite = true }, req with { ContentBase64 = "YQ==" }
            })
                TestAssert.Assert(!UserExecutionRequestPolicy.IsValid(bad, false), "Open request shape accepted");
            TestAssert.Assert(!UserExecutionRequestPolicy.IsValid(req, true), "Pinned file read escaped into terminal");

            foreach (var mode in new[] { "denied", "reordered", "version", "invalid" })
            {
                transport.Mode = mode;
                var before = transport.Calls;
                try { await Read(); throw new Exception("Untrusted Helper output accepted"); }
                catch (DockerReadException e) when (e.ProblemCode == "docker.source_unavailable") { }
                TestAssert.Assert(transport.Calls == before + 1, "Failed read retried with another identity");
            }
            transport.Mode = "";
            transport.Revoke = () => identity.RemoveClaim(identity.FindFirst(c => c.Type == read.Type && c.Value == read.Value)!);
            await Denied(Read);
            await File.WriteAllBytesAsync(Path.Combine(root.FullName, "base.yml"), new byte[PinnedInputSet.MaximumBytes]);
            try
            {
                await PinnedInputSetReader.ReadAsync(root.FullName, ["base.yml", "selected.env"], default);
                throw new Exception("Combined input size limit ignored");
            }
            catch (IOException) { }
            Console.WriteLine("PASS Compose file authorization, closed pinned input protocol, bounded reads, reply validation and revocation.");
        }
        finally { root.Delete(true); }
    }

    private static async Task Denied(Func<Task> action)
    {
        try { await action(); }
        catch (UnauthorizedAccessException) { return; }
        throw new Exception("Unauthorized Compose source access");
    }

    internal sealed class Transport : IUserExecutionTransport
    {
        internal UserExecutionRequest? Last;
        internal int Calls;
        internal string Mode = "";
        internal Action? Revoke;
        public async Task<UserExecutionResult> ExecuteAsync(UserExecutionRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            Last = request;
            TestAssert.Assert(request.Operation == UserExecutionOperationKind.FileReadPinnedSet &&
                UserExecutionRequestPolicy.IsValid(request, false) && request.Identity.StableIdentity == "test",
                "Wrong identity or request shape");
            if (Mode == "denied") return new(false, ProblemCode: UserExecutionProblemCode.AccessDenied);
            var set = await PinnedInputSetReader.ReadAsync(request.Path!, request.PinnedPaths!, cancellationToken);
            Revoke?.Invoke();
            if (Mode == "reordered") set = set with { Inputs = set.Inputs.Reverse().ToArray() };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(set, RelaxKonOsJsonOptions.Default);
            return new(true, Mode == "invalid" ? "bad" : Convert.ToBase64String(bytes),
                Version: Mode == "version" ? "1.17" : UserExecutionProtocol.Version);
        }
    }
}
