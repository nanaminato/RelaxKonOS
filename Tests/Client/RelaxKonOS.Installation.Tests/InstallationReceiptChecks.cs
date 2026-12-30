using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.AppSettings;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.Protocol.Installations;

internal static class InstallationReceiptChecks
{
    private static readonly InstallationOperationDto Current = new(Guid.NewGuid(), InstallationServiceId.MySql,
        InstallationOperationKind.Configure, InstallationOperationState.Running, InstallationStage.Configuring,
        null, null, DateTimeOffset.UtcNow, null, null, true);
    private static readonly InstallationOperationDto Completed = Current with
    {
        State = InstallationOperationState.Succeeded, Stage = InstallationStage.Completed, Cancellable = false
    };

    public static async Task RunAsync()
    {
        var failures = new List<string>();
        void Check(bool condition, string label)
        {
            Console.WriteLine((condition ? "PASS " : "FAIL ") + label);
            if (!condition) failures.Add(label);
        }

        foreach (var invalid in new[]
                 {
                     Completed with { Service = InstallationServiceId.PostgreSql },
                     Completed with { Kind = InstallationOperationKind.Install },
                     Completed with { OperationId = Guid.Empty }
                 })
        {
            var api = new Transport { Submit = Task.FromResult(invalid) };
            using var task = api.Create();
            await task.SubmitAsync(Current.Kind, new { });
            Check(task.Operation is null && task.HasPendingSubmission && task.HasMessage && api.Writes == 0 && api.Refreshes == 0,
                $"reject unbound submission {invalid.Service} {invalid.Kind} empty={invalid.OperationId == Guid.Empty}");
            api.Submit = Task.FromResult(Completed);
            await task.SubmitAsync(Current.Kind, new { });
            Check(api.Keys.Count == 2 && api.Keys.Distinct().Count() == 1 && task.Operation == Completed &&
                api.Writes == 1 && api.Refreshes == 1, "only a matching retry commits the original submission key");
        }

        foreach (var wrong in new[] { Current with { Service = InstallationServiceId.PostgreSql }, Completed })
        {
            var api = new Transport { Active = Task.FromResult<InstallationOperationDto?>(wrong) };
            using var task = api.Create();
            await task.RestoreAsync();
            Check(task.Operation is null && api.Writes == 0 && api.Refreshes == 0,
                $"reject invalid active task {wrong.Service} {wrong.State}");
        }

        var saved = new Transport { Saved = Guid.NewGuid() };
        using (var task = saved.Create())
        {
            await task.RestoreAsync();
            Check(task.Operation is null && saved.Writes == 0, "remembered task must match the workspace ID");
        }

        var changed = new Transport
        {
            Saved = Current.OperationId,
            Active = Task.FromResult<InstallationOperationDto?>(Current with { Kind = InstallationOperationKind.Install })
        };
        using (var task = changed.Create())
        {
            await task.RestoreAsync();
            Check(task.Operation is null && changed.Writes == 0, "same active ID cannot change the remembered kind");
        }
        var valid = new Transport { Saved = Current.OperationId, Active = Task.FromResult<InstallationOperationDto?>(Current) };
        using (var task = valid.Create())
        {
            await task.RestoreAsync();
            Check(task.Operation == Current && valid.Writes == 1, "matching workspace task resumes observation");
        }

        var active = new TaskCompletionSource<InstallationOperationDto?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var restoreRace = new Transport { Active = active.Task, Submit = Task.FromResult(Completed) };
        using (var task = restoreRace.Create())
        {
            var restore = task.RestoreAsync();
            await task.SubmitAsync(Current.Kind, new { });
            active.SetResult(Current with { OperationId = Guid.NewGuid() });
            await restore;
            Check(task.Operation == Completed && restoreRace.Writes == 1 && restoreRace.Saved == Completed.OperationId,
                "delayed restore cannot replace a new submission");
        }

        var start = new TaskCompletionSource<InstallationOperationDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new Transport { Submit = start.Task };
        using (var task = closed.Create())
        {
            var submit = task.SubmitAsync(Current.Kind, new { });
            task.Dispose();
            start.SetResult(Completed);
            await submit;
            Check(task.Operation is null && closed.Writes == 0 && closed.Refreshes == 0, "closed window rejects late submission");
        }

        var cancelled = new Transport();
        using (var task = cancelled.Create())
        {
            await task.SubmitAsync(Current.Kind, new { });
            cancelled.Cancel = Task.FromResult<InstallationOperationDto?>(Completed with { Kind = InstallationOperationKind.Repair });
            await task.CancelCommand.ExecuteAsync(null);
            Check(task.Operation == Current && task.ConnectionText.Length > 0, "cancel receipt must match original kind");
        }
        var late = new TaskCompletionSource<InstallationOperationDto?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var race = new Transport { Cancel = late.Task };
        using (var task = race.Create())
        {
            await task.SubmitAsync(Current.Kind, new { });
            var cancel = task.CancelCommand.ExecuteAsync(null);
            task.Operation = Completed with { OperationId = Guid.NewGuid() };
            late.SetResult(Completed);
            await cancel;
            Check(task.Operation?.OperationId != Current.OperationId, "late cancellation cannot replace another task");
        }
        var poll = new Transport { Read = Task.FromResult<InstallationOperationDto?>(Completed with { OperationId = Guid.NewGuid() }) };
        using (var task = poll.Create())
        {
            await task.SubmitAsync(Current.Kind, new { });
            await poll.ReadCalled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (var i = 0; i < 100 && task.Operation == Current && task.ConnectionText.Length == 0; i++)
                await Task.Delay(10);
            Check(task.Operation == Current && task.ConnectionText.Length > 0 && poll.Refreshes == 0,
                "poll cannot publish a different operation ID");
        }

        var pendingRead = new TaskCompletionSource<InstallationOperationDto?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var terminal = Completed with { State = InstallationOperationState.Cancelled, Stage = InstallationStage.Cancelled };
        var delayed = new Transport { Read = pendingRead.Task, Cancel = Task.FromResult<InstallationOperationDto?>(terminal) };
        using (var task = delayed.Create())
        {
            await task.SubmitAsync(Current.Kind, new { });
            await delayed.ReadCalled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await task.CancelCommand.ExecuteAsync(null);
            pendingRead.SetResult(Current);
            await delayed.Refreshed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(task.Operation == terminal && delayed.Refreshes == 1, "older poll cannot reopen a cancelled task");
        }

        var session = DispatchProxy.Create<IAuthSession, PreviewSession>();
        var auth = (PreviewSession)(object)session;
        var uploads = 0;
        using var http = new HttpClient(new Handler(_ =>
        {
            uploads++;
            auth.Login = auth.Login with { };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new InstallationFileReferenceDto(
                "fixture", "fixture.zip", 0, DateTimeOffset.UtcNow.AddMinutes(1))) };
        }));
        var client = new InstallationClient(http, session);
        async Task<bool> RejectUpload()
        {
            using var stream = new MemoryStream();
            try { await client.UploadPackageAsync(InstallationServiceId.Nginx, "fixture.zip", stream, default); }
            catch (InstallationApiException error) when (error.Status == HttpStatusCode.Unauthorized) { return true; }
            return false;
        }
        Check(await RejectUpload() && uploads == 1, "login change during upload discards returned reference");
        Check(await RejectUpload() && uploads == 1, "old window cannot upload to replacement session");
        using var validHttp = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri?.AbsolutePath != InstallationApiRoutes.Package(InstallationServiceId.Nginx))
                throw new InvalidOperationException("Unexpected package route");
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new InstallationFileReferenceDto(
                "bound", "fixture.zip", 0, DateTimeOffset.UtcNow.AddMinutes(1))) };
        }));
        using var content = new MemoryStream();
        var validClient = new InstallationClient(validHttp, session);
        var reference = await validClient.UploadPackageAsync(InstallationServiceId.Nginx, "fixture.zip", content, default);
        Check(reference?.Id == "bound", "fresh login receives its own staging reference");
        if (failures.Count > 0) throw new InvalidOperationException($"{failures.Count} receipt checks failed");
    }

    private sealed class Transport : IInstallationOperations
    {
        public Task<InstallationOperationDto> Submit = Task.FromResult(Current);
        public Task<InstallationOperationDto?> Active = Task.FromResult<InstallationOperationDto?>(null);
        public Task<InstallationOperationDto?> Read = Task.FromResult<InstallationOperationDto?>(Current);
        public Task<InstallationOperationDto?> Cancel = Task.FromResult<InstallationOperationDto?>(null);
        public TaskCompletionSource ReadCalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Refreshed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Guid? Saved;
        public int Writes, Refreshes;
        public List<string> Keys = [];

        public InstallationTaskViewModel Create()
        {
            var backend = DispatchProxy.Create<IAppSettingsClient, InstallationSettingsFixture>();
            var fixture = (InstallationSettingsFixture)(object)backend;
            fixture.ReadId = Saved;
            fixture.OnSave = id => { Saved = id; Writes++; };
            return new(DesktopInstallationText.Instance, this, new ExternalAppSettings(new("relaxkonos.database"), backend),
                Current.Service, true, () => { Refreshes++; Refreshed.TrySetResult(); return Task.CompletedTask; }, () => Task.FromResult(false));
        }
        public async Task<InstallationOperationDto?> StartAsync(InstallationServiceId service, InstallationOperationKind kind,
            object options, string key, CancellationToken token) { Keys.Add(key); return await Submit; }
        public Task<InstallationOperationDto?> GetAsync(Guid id, CancellationToken token) { ReadCalled.TrySetResult(); return Read; }
        public Task<InstallationOperationDto?> GetActiveAsync(InstallationServiceId service, CancellationToken token) => Active;
        public Task<InstallationOperationDto?> CancelAsync(Guid id, CancellationToken token) => Cancel;
    }
}
