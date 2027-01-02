using System.Diagnostics;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Secrets;

public static partial class UploadSessionChecks
{
    private static async Task VerifyProtectedIndexAsync(string root, Action<bool, string> check)
    {
        var (service, store, _, _, _) = Build(root, "protected-index");
        var user = Principal("protected-user");
        var request = new CreateUploadRequest(root, "private-resume.bin", 4);
        const string key = "private-idempotency-value";
        var session = await service.CreateAsync(user, request, key, default);
        var path = store.IndexPath;
        var envelope = File.ReadAllText(path);
        check(!envelope.Contains(session.UploadId) && !envelope.Contains(request.FileName) && !envelope.Contains(key),
            "Protected index hides session id, destination and idempotency key");
        var environment = new TestHostEnvironment(Path.Combine(root, "protected-index"));
        void Refuse(IDataProtectionProvider provider)
        {
            var snapshot = File.ReadAllBytes(path);
            var blocked = new UploadSessionStore(environment, BuildOptions(), provider, NullLogger<UploadSessionStore>.Instance);
            try { blocked.Add(store.Snapshot().Single()); throw new Exception("Replaced unavailable upload index."); }
            catch (UploadSessionException e) when (e.StatusCode == 503 && e.ProblemCode == FileUploadProblemCodes.IndexUnavailable) { }
            check(blocked.Snapshot().Count == 0 && snapshot.SequenceEqual(File.ReadAllBytes(path)),
                "Unavailable index refuses mutation and offers no sweep targets");
        }
        Refuse(new EphemeralDataProtectionProvider());
        File.WriteAllText(path, envelope[..(envelope.Length / 2)] + "!" + envelope[(envelope.Length / 2 + 1)..]);
        Refuse(Protection);
        File.WriteAllText(path, "[]");
        Refuse(Protection);
        File.WriteAllText(path, envelope);
        var recovered = new UploadSessionStore(environment, BuildOptions(), Protection, NullLogger<UploadSessionStore>.Instance);
        check(recovered.Snapshot().Single() == store.Snapshot().Single(), "Original protected upload record reopens after wrong key, damage and plaintext rejection");

        ClaimsPrincipal AsApp(string app)
        {
            var identity = new ClaimsIdentity(user.Identity!);
            identity.AddClaims([new(RelaxKonOsAuthSchemes.TokenTypeClaim, RelaxKonOsAuthSchemes.FileCapabilityTokenType),
                new("app_id", app), new(RelaxKonOsAuthSchemes.ScopeClaim, "files.write")]);
            return new(identity);
        }
        var app = AsApp("fixture.one");
        var other = AsApp("fixture.two");
        var owned = await service.CreateAsync(app, request, key, default);
        check(owned.UploadId != session.UploadId &&
            (await service.CreateAsync(AsApp("fixture.one"), request, key, default)).UploadId == owned.UploadId,
            "Idempotency distinguishes ordinary and application credentials and survives renewal");
        var limited = await ThrowsAsync(() => service.CreateAsync(other, request, key, default));
        check(limited?.StatusCode == 429, "Sibling applications cannot multiply the user's session quota");
        foreach (var claim in new[] { "device_id", "workspace_id" })
        {
            var identity = new ClaimsIdentity(user.Identity!);
            identity.RemoveClaim(identity.FindFirst(claim)!);
            identity.AddClaim(new(claim, Guid.NewGuid().ToString()));
            try { service.Get(new(identity), session.UploadId); throw new Exception("Foreign upload offset visible."); }
            catch (UploadSessionException e) when (e.StatusCode == 404) { }
        }
        await service.AbortAsync(other, owned.UploadId, default);
        var denied = await ThrowsAsync(() => service.AppendAsync(other, owned.UploadId, 0, 4, Content(4, 1), default));
        check(denied?.StatusCode == 404 && service.Get(app, owned.UploadId).Offset == 0,
            "Workspace, device and sibling app isolation includes lookup, append and silent abort");
        var workspace = Workspaces.FindById(UploadSessionService.OwnerOf(user).WorkspaceId)!;
        var device = workspace.ControllerDeviceId;
        void Handoff() => workspace.ControllerDeviceId = Guid.NewGuid();
        var stale = await ThrowsAsync(() => service.AppendAsync(app, owned.UploadId, 0, 4,
            new HandoffStream([1, 2, 3, 4], Handoff), default));
        check(stale?.StatusCode == 403 && service.Get(app, owned.UploadId).Offset == 0,
            "Controller handoff during staging cannot advance the recorded offset");
        workspace.ControllerDeviceId = device;
        await service.AppendAsync(app, owned.UploadId, 0, 4, new MemoryStream([5, 6, 7, 8]), default);
        Handoff();
        var commit = await ThrowsAsync(() => service.CommitAsync(app, owned.UploadId, null, default));
        var abort = await ThrowsAsync(() => service.AbortAsync(app, owned.UploadId, default));
        check(commit?.StatusCode == 403 && abort?.StatusCode == 403 && !File.Exists(Path.Combine(root, request.FileName)),
            "Former controller cannot commit or delete staged bytes");
        workspace.ControllerDeviceId = device;
        var entry = await service.CommitAsync(app, owned.UploadId, null, default);
        check(File.ReadAllBytes(entry.Path).SequenceEqual(new byte[] { 5, 6, 7, 8 }), "Retry replaced unconfirmed tail with exact bytes");
        await service.AbortAsync(user, session.UploadId, default);
    }

    internal sealed class HandoffStream(byte[] bytes, Action handoff) : MemoryStream(bytes)
    {
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            handoff();
            return base.ReadAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            handoff();
            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    private static string RunDirectory(Guid id) => Path.Combine(
        OperatingSystem.IsWindows() ? Path.GetTempPath() : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".rk-upload-" + id.ToString("N"));

    private static (UploadSessionService Service, UploadSessionStore Store) OpenRun(string root)
    {
        var protection = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "keys")),
            b => b.SetApplicationName(HostDataProtection.ApplicationName));
        var options = BuildOptions();
        var store = new UploadSessionStore(new TestHostEnvironment(root), options, protection, NullLogger<UploadSessionStore>.Instance);
        return (new UploadSessionService(new LocalFileService(new EditorHttpChecks.HostModeFixture()),
            DispatchProxy.Create<IPrivilegedFileService, RecordingPrivilegedFileService>(),
            new TestHostFileAuthorizationService(), store, options, new UploadSessionConcurrency(), Validity,
            NullLogger<UploadSessionService>.Instance), store);
    }

    private static async Task VerifyDetachedRecoveryAsync(Action<bool, string> check)
    {
        var run = Guid.NewGuid();
        var directory = Directory.CreateDirectory(RunDirectory(run));
        try
        {
            var (service, store) = OpenRun(directory.FullName);
            var principal = Principal("detached");
            var dto = await service.CreateAsync(principal, new(directory.FullName, "detached.bin", 6), "detached", default);
            await service.AppendAsync(principal, dto.UploadId, 0, 3, new MemoryStream([1, 2, 3]), default);
            File.AppendAllText(store.Snapshot().Single().StagingPath, "unconfirmed");
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(UploadSessionChecks).Assembly.Location);
            start.ArgumentList.Add("--upload-recovery-reader");
            start.ArgumentList.Add(run.ToString("N"));
            using var reader = Process.Start(start) ?? throw new Exception("Cannot start upload reader.");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            try { await reader.WaitForExitAsync(deadline.Token); }
            catch (OperationCanceledException)
            {
                if (!reader.HasExited) reader.Kill(entireProcessTree: true);
                await reader.WaitForExitAsync();
                throw;
            }
            check(reader.ExitCode == 0 && OpenRun(directory.FullName).Store.Count == 0 &&
                File.ReadAllBytes(Path.Combine(directory.FullName, "detached.bin")).SequenceEqual(new byte[] { 1, 2, 3, 4, 5, 6 }),
                "Separate process recovered protected index with same host key ring, resumed confirmed offset, committed once and cleared the record");
        }
        finally { directory.Delete(recursive: true); }
    }

    internal static async Task ResumeInChildAsync(Guid run)
    {
        var root = RunDirectory(run);
        var (service, store) = OpenRun(root);
        var pending = store.Snapshot().Single();
        if (pending.TargetDirectoryPath != root || pending.FileName != "detached.bin" || pending.Offset != 3 ||
            pending.Length != 6 || pending.Owner.AppId is not null) throw new Exception("Unexpected recovery record.");
        var principal = Register("reader", pending.Owner);
        var offset = service.Get(principal, pending.SessionId).Offset;
        await service.AppendAsync(principal, pending.SessionId, offset, 3, new MemoryStream([4, 5, 6]), default);
        await service.CommitAsync(principal, pending.SessionId, null, default);
    }
}
