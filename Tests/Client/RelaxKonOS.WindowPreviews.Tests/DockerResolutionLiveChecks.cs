using RelaxKonOS.App.Docker;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Docker;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Docker;

internal static class DockerResolutionLiveChecks
{
    internal static async Task<int> RunAsync(HttpClient http, AuthSession session, ISystemLanguage language, CancellationToken ct)
    {
        var app = new AppId("relaxkonos.docker");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerDockerRead);
        permissions.Granted.Add(AppPermissions.ServerDockerManage);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"docker-{Guid.NewGuid():N}.json"));
        var remote = new RemoteDockerClient(http, session);
        var sdk = new ServerDockerResourcesCapability(app, permissions, memory.Capture(session), remote,
            new DockerImageMirrorClient(http, session), null);
        var target = (await sdk.GetCatalogAsync(ct)).Containers.Single(c => c.Names == "desktop-before");
        var review = await sdk.ReviewContainerChangeAsync(new(target.Id, target.Names, target.State, "rename", "desktop-after"), ct);
        try { await sdk.ApplyContainerChangeAsync(new(review, true), ct); return 81; }
        catch (DockerStackRequestException) { }
        if ((await sdk.GetContainerOperationAsync(review.OperationId, ct)).Phase != "dispatching") return 82;
        var labels = DockerLocalization.ForLanguage(language);
        var model = new DockerManagerViewModel(sdk, labels) { ManagementAccess = () => true };
        await model.ListPendingResolutionsCommand.ExecuteAsync(null);
        var row = model.PendingResolutions.Single();
        if (row != new DockerResolutionTarget("container", review.OperationId)) return 83;
        // Wait for the fixture's external rename and private daemon turnover. Never resend the change.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(40));
        while (true)
        {
            try
            {
                var observed = await sdk.ReviewResolutionAsync(row, deadline.Token);
                if (observed.Change is { Effect: "diverged", ObservedName: "desktop-external" }) break;
            }
            catch (DockerStackRequestException) { }
            await Task.Delay(400, deadline.Token);
        }
        model.RequestResolutionConfirmationAsync = (message, _) => Task.FromResult(message.Contains(target.Id) &&
            message.Contains("desktop-external") && message.Contains(labels.Get("docker.resolution.diverged")) && message.Contains(review.OperationId.ToString()));
        await model.ReviewResolutionCommand.ExecuteAsync(row);
        if (model.PendingResolutions.Count != 0 || !model.ResolutionStatus.Resolve().Contains(row.OperationId.ToString()) ||
            await sdk.GetContainerOperationAsync(row.OperationId, ct) is not
                { Phase: "resolved", Success: false, ProblemCode: "docker.current_state_accepted" }) return 84;
        var volume = new DockerVolumeChange("rk-shared", "rkfixture", "create");
        var approval = await sdk.ReviewVolumeAsync(volume, ct);
        if (!volume.Matches(approval.Change) || approval.Revision.Length != 64 ||
            !(await sdk.ApplyVolumeAsync(new(approval, true), ct)).Success ||
            await sdk.GetVolumeAsync(volume.Name, ct) is not { Driver: "rkfixture", UsedBy.Count: 0 }) return 86;
        using var buffer = new MemoryStream();
        using (var writer = new System.Formats.Tar.TarWriter(buffer, System.Formats.Tar.TarEntryFormat.Ustar, true))
            writer.WriteEntry(new System.Formats.Tar.UstarTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "Dockerfile")
            {
                DataStream = new MemoryStream("FROM scratch AS first\nENV RK_DESKTOP=present\nFROM first\nCMD [\"/demo\"]\n"u8.ToArray())
            });
        var archive = buffer.ToArray();
        var digest = DockerBuildContext.Read(archive)!.Digest;
        await model.StartAsync();
        var prompts = 0;
        model.PickArchive = _ => Task.FromResult<byte[]?>(archive);
        model.ConfirmArchive = (message, _) => Task.FromResult(++prompts == 1 ? message.Contains(digest) :
            message.Contains("rk-build:" + digest) && message.Contains("[0] scratch") && message.Contains("[1] scratch"));
        await model.BuildImageCommand.ExecuteAsync(null);
        if (prompts != 2 || !(await sdk.GetCatalogAsync(ct)).Images.Any(image =>
                image.Repository == "rk-build" && image.Tag == digest && DockerImageRemoval.FullId(image.Id))) return 87;
        Console.WriteLine($"verified {row.OperationId:D}");
        Console.Out.Flush();
        if (!Guid.TryParseExact(await Console.In.ReadLineAsync(ct), "D", out var other) || other == row.OperationId) return 85;
        try { await remote.GetContainerOperationAsync(other, ct); return 86; }
        catch (DockerStackRequestException) { }
        await session.LogoutAsync(ct);
        Console.WriteLine("PASS desktop observed rejection of Android operation lookup after handoff");
        return 0;
    }
}
