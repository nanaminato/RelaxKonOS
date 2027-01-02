using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Principal;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Startup;

internal static class GuardianDeviceRecoveryChecks
{
    private sealed class NoElevation : IHostAdministratorAuthenticator
    {
        public HostAdministratorAuthenticationResult Authenticate(string currentUsername, string? administratorUsername, string? password)
            => throw new InvalidOperationException("Recovery must never request elevation.");
    }

    public static async Task RunAsync(string executable, string[] addresses)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var emulator = addresses is ["--emulator-picker"];
        if (emulator && (!Console.IsInputRedirected || !Console.IsOutputRedirected))
            throw new ArgumentException("Use the isolated picker test driver.");
        var device = addresses.Length == 2 || emulator;
        if (!emulator && addresses.Length != 0 && (!device || addresses[0] == addresses[1]))
            throw new ArgumentException("Supply separate host and tablet addresses.");
        var listen = device && !emulator ? SubscriptionRecoveryChecks.PrivateAddress(addresses[0]) : IPAddress.Loopback;
        var peer = device && !emulator ? SubscriptionRecoveryChecks.PrivateAddress(addresses[1]) : IPAddress.Loopback;
        using var current = WindowsIdentity.GetCurrent();
        var owner = current.Name;
        var sid = current.User!.Value;
        var root = Directory.CreateTempSubdirectory("rk-guardian-recovery-");
        var children = new List<Process>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = timeout.Token;
        var keyFile = Path.Combine(root.FullName, "operator.key");
        var host = Guid.NewGuid();
        var subject = Guid.NewGuid();
        var review = Guid.NewGuid().ToString("N");
        var id = Guid.NewGuid().ToString("D");
        var work = root.CreateSubdirectory("work").FullName;
        var definition = new ProcessDefinitionDto(id, "Review " + id, Path.Combine(Environment.SystemDirectory, "whoami.exe"),
            ["/user"], work, EnabledOnBoot: false, RunAs: owner, RunAsIdentity: sid);
        var backupRoute = ProcessGuardianApiRoutes.Backup.Replace("{id}", id);
        var scriptId = Guid.NewGuid().ToString("D");
        var scriptRoute = ProcessGuardianApiRoutes.Script.Replace("{id}", scriptId);
        var script = new SubmitScriptTaskRequest(Path.Combine(Environment.SystemDirectory, "ping.exe"),
            ["-n", "6", "127.0.0.1"], Environment.SystemDirectory, new Dictionary<string, string>(), 30, null);
        var user = Guid.NewGuid();
        int exports = 0, imports = 0, reads = 0, revokeAfter = 0;
        try
        {
            BusinessRecoveryKeyChecks.Create(keyFile, RandomNumberGenerator.GetBytes(32));
            var original = await AgentAsync("original", true);
            var fresh = await AgentAsync("fresh", false);
            if ((await fresh.ListWorkloadsAsync(ct)).Count != 0) throw new InvalidOperationException("Target is not empty.");
            await using var source = await StartAsync(original, true);
            await using var target = await StartAsync(fresh, false);
            var from = new Uri(source.Urls.Single());
            var to = new Uri(target.Urls.Single());
            if (device)
            {
                Console.WriteLine($"READY {id} {from.Port} {to.Port} {review}");
                var command = await Task.Run(Console.ReadLine).WaitAsync(ct);
                if (command == null) throw new EndOfStreamException("Recovery test interrupted.");
                if (command != "DONE") throw new InvalidOperationException("Interrupted.");
            }
            else
            {
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
                using var forbidden = await client.PostAsync(new Uri(from, backupRoute), null, ct);
                if (forbidden.StatusCode != HttpStatusCode.Forbidden) throw new InvalidOperationException("Missing bearer accepted.");
                client.DefaultRequestHeaders.Authorization = new("Bearer", "review-" + review);
                revokeAfter = 4;
                using (var stale = await client.PostAsync(new Uri(from, backupRoute), null, ct))
                    if (stale.StatusCode != HttpStatusCode.Forbidden) throw new InvalidOperationException("Late export accepted.");
                using var export = await client.PostAsync(new Uri(from, backupRoute), null, ct);
                var backup = await export.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<GuardianBackup>(ct);
                var restore = new Uri(to, ProcessGuardianApiRoutes.Restore);
                var marked = new GuardianBackup(BusinessTransferChecks.WithCredentialWatermark(backup!.Data, keyFile));
                using (var rejected = await client.PostAsJsonAsync(restore, marked, ct))
                    if (rejected.StatusCode != HttpStatusCode.Conflict ||
                        !(await rejected.Content.ReadAsStringAsync(ct)).Contains("RevocationConflict") ||
                        (await fresh.ListWorkloadsAsync(ct)).Count != 0)
                        throw new InvalidOperationException("Marked definition reached the Agent.");
                Console.WriteLine("PASS Guardian authenticated nonzero watermark rejected before Agent write.");
                revokeAfter = 3;
                using (var stale = await client.PostAsJsonAsync(restore, backup, ct))
                    if (stale.StatusCode != HttpStatusCode.Forbidden || (await fresh.ListWorkloadsAsync(ct)).Count != 0)
                        throw new InvalidOperationException("Late restore reached the Agent.");
                Console.WriteLine("PASS Guardian denied late export and restore before writing target Agent.");
                using var imported = await client.PostAsJsonAsync(restore, backup, ct);
                if ((await imported.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<GuardianRestoreReceipt>(ct))?.WorkloadId != id)
                    throw new InvalidOperationException("Unexpected receipt.");
                using var repeated = await client.PostAsJsonAsync(restore, backup, ct);
                if (repeated.StatusCode != HttpStatusCode.Conflict) throw new InvalidOperationException("Duplicate restore accepted.");
                using var read = await client.GetAsync(new Uri(to, ProcessGuardianApiRoutes.Workloads), ct);
                read.EnsureSuccessStatusCode();
                var originalPath = Path.Combine(root.FullName, "original", "workloads.json");
                await File.WriteAllBytesAsync(originalPath, JsonSerializer.SerializeToUtf8Bytes(
                    new[] { definition with { Name = "Externally changed" } }, RelaxKonOsJsonOptions.Default), ct);
                using var staleSource = await client.PostAsync(new Uri(from, backupRoute), null, ct);
                if (staleSource.StatusCode != HttpStatusCode.ServiceUnavailable ||
                    staleSource.Headers.CacheControl?.NoStore != true)
                    throw new InvalidOperationException("Stale Agent exported an obsolete definition or claimed absence.");
                Console.WriteLine("PASS Guardian changed source snapshot returned HTTP 503 and no-store on backup.");
                client.DefaultRequestHeaders.Add("Idempotency-Key", scriptId);
                using var admission = await client.PostAsJsonAsync(new Uri(to, ProcessGuardianApiRoutes.Scripts), script, ct);
                var accepted = await admission.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<GuardianAgentResponse>(ct);
                if (accepted is not { Success: true }) throw new InvalidOperationException("HTTP script admission failed: " + accepted?.ProblemCode);
                while ((await fresh.GetScriptAsync(sid, scriptId, ct)).ScriptTask?.State != "running") await Task.Delay(50, ct);
            }
            await source.StopAsync(ct);
            await target.StopAsync(ct);
            var persisted = await fresh.GetDefinitionAsync(id, ct);
            if (exports != (device ? 1 : 3) || imports != (device ? 1 : 4) || reads < 1 ||
                !persisted.Success || JsonSerializer.Serialize(persisted.Definition) != JsonSerializer.Serialize(definition) ||
                await fresh.ListWorkloadsAsync(ct) is not [{ DesiredState: "Stopped", ActualState: "Stopped",
                    ProcessId: null, EnabledOnBoot: false, RestartCount: 0 } workload] || workload.Id != id)
                throw new InvalidOperationException("Guardian recovery definition, request count or stopped state mismatch.");
            Console.WriteLine($"PASS {(device ? "device" : "loopback")} guardian recovery across two isolated Agents, restored once and stopped.");
            if (!device)
            {
                // Both HTTP hosts and the submitting client have gone away.
                if ((await fresh.GetScriptAsync(sid, scriptId, ct)).ScriptTask is not { State: "running" } active)
                    throw new InvalidOperationException("No running script after client and HTTP host shutdown.");
                ScriptTaskDto? finished;
                do
                {
                    await Task.Delay(100, ct);
                    finished = (await fresh.GetScriptAsync(sid, scriptId, ct)).ScriptTask;
                } while (finished?.State == "running");
                if (finished is not { State: "succeeded", ExitCode: 0, FinishedAt: not null } ||
                    finished.CreatedAt != active.CreatedAt) throw new InvalidOperationException("Detached execution failed.");
                await using (var resumed = await StartAsync(fresh, false))
                {
                    using var peerClient = new HttpClient { BaseAddress = new Uri(resumed.Urls.Single()) };
                    peerClient.DefaultRequestHeaders.Authorization = new("Bearer", "review-" + review);
                    peerClient.DefaultRequestHeaders.Add("Idempotency-Key", scriptId);
                    using var query = await peerClient.GetAsync(scriptRoute, ct);
                    using var replay = await peerClient.PostAsJsonAsync(ProcessGuardianApiRoutes.Scripts, script, ct);
                    foreach (var reply in new[] { query, replay })
                    {
                        var receipt = await reply.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<GuardianAgentResponse>(ct);
                        if (reply.Headers.CacheControl?.NoStore != true || receipt is not { Success: true, ScriptTask: { } row } ||
                            row.Id != finished.Id || row.CreatedAt != finished.CreatedAt || row.FinishedAt != finished.FinishedAt ||
                            row.State != "succeeded" || !row.Output.SequenceEqual(finished.Output))
                            throw new InvalidOperationException("New login lost the original task receipt.");
                    }
                }
                Console.WriteLine("PASS Guardian HTTP client and both hosts stopped while script running, independent Agent completed and new device read and replayed identical receipt.");
                foreach (var changed in new[] { definition with { Arguments = ["/groups"] },
                    definition with { EnabledOnBoot = true }, definition with { ExecutablePath = "other" },
                    definition with { WorkingDirectory = root.FullName }, definition with { RunAsIdentity = "other" },
                    definition with { HealthCheck = new("process") }, definition with { MaxRestartAttempts = 9 } })
                    if (ProcessGuardianEndpoints.MatchesRestore(new(true, "", Definition: changed), definition))
                        throw new InvalidOperationException("A different saved definition acknowledged recovery.");
                Console.WriteLine("PASS Guardian restore receipt requires the complete stopped definition.");

                async Task RestartTargetAsync()
                {
                    var child = children[^1];
                    child.Kill();
                    await child.WaitForExitAsync(ct);
                    fresh = await AgentAsync("fresh", false);
                }

                // Both paths are fixed children of this test's unique temporary directory.
                var offline = Path.Combine(root.FullName, "offline");
                Directory.Move(work, offline);
                await RestartTargetAsync();
                if (await fresh.ListWorkloadsAsync(ct) is not [{ Id: var retained, ProcessId: null,
                        LastProblemCode: "guardian.validation_working_directory" }] || retained != id ||
                    (await fresh.ApplyActionAsync(id, "start", ct)).ProblemCode != "guardian.validation_working_directory" ||
                    (await fresh.RestoreAsync(definition, ct)).ProblemCode != "guardian.definition_conflict")
                    throw new InvalidOperationException("Unavailable directory released the restored ID or allowed launch.");
                var other = definition with { Id = Guid.NewGuid().ToString("D"), Name = "Other",
                    WorkingDirectory = root.FullName };
                if (!(await fresh.UpsertAsync(other, ct)).Success) throw new InvalidOperationException("Unrelated save failed.");
                Directory.Move(offline, work);
                await RestartTargetAsync();
                if (!ProcessGuardianEndpoints.MatchesRestore(await fresh.GetDefinitionAsync(id, ct), definition) ||
                    (await fresh.ListWorkloadsAsync(ct)).Count != 2 ||
                    (await fresh.RestoreAsync(definition, ct)).ProblemCode != "guardian.definition_conflict")
                    throw new InvalidOperationException("A second save or restart lost the restored definition.");
                Console.WriteLine("PASS Guardian encrypted restore survived missing working directory, unrelated save and two target Agent restarts.");

                var snapshot = Path.Combine(root.FullName, "fresh", "workloads.json");
                var bytes = await File.ReadAllBytesAsync(snapshot, ct);
                var third = other with { Id = Guid.NewGuid().ToString("D"), Name = "Third" };
                async Task RejectStaleAsync(byte[] expected)
                {
                    if ((await fresh.GetDefinitionAsync(id, ct)).Success ||
                        (await fresh.ApplyActionAsync(id, "start", ct)).ProblemCode != "guardian.definitions_unavailable" ||
                        (await fresh.ApplyActionAsync(id, "restart", ct)).ProblemCode != "guardian.definitions_unavailable" ||
                        (await fresh.RestoreAsync(third, ct)).Success ||
                        (await fresh.UpsertAsync(third, ct)).Success ||
                        (await fresh.DeleteAsync(other.Id, ct)).Success ||
                        !(await File.ReadAllBytesAsync(snapshot, ct)).SequenceEqual(expected))
                        throw new InvalidOperationException("Stale definition write replaced a different snapshot.");
                }
                var modified = JsonSerializer.SerializeToUtf8Bytes(new[] { definition, other with { Name = "Changed" } },
                    RelaxKonOsJsonOptions.Default);
                await File.WriteAllBytesAsync(snapshot, modified, ct);
                await RejectStaleAsync(modified);
                var replacement = Path.Combine(root.FullName, "replacement.json");
                await File.WriteAllBytesAsync(replacement, bytes, ct);
                File.Move(replacement, snapshot, overwrite: true);
                await RejectStaleAsync(bytes);
                await RestartTargetAsync();
                if (!ProcessGuardianEndpoints.MatchesRestore(await fresh.RestoreAsync(third, ct), third))
                    throw new InvalidOperationException("A fresh Agent could not load the verified replacement.");
                Console.WriteLine("PASS Guardian refused stale reads, launches, restore, upsert and delete after in-place changes and byte-identical file replacement.");

                var missing = third with { ExecutablePath = Path.Combine(work, "not-installed.exe"), EnabledOnBoot = true };
                await File.WriteAllBytesAsync(snapshot, JsonSerializer.SerializeToUtf8Bytes(
                    new[] { definition, other, missing }, RelaxKonOsJsonOptions.Default), ct);
                await RestartTargetAsync();
                var rows = await fresh.ListWorkloadsAsync(ct);
                if (rows.Single(w => w.Id == missing.Id) is not { ActualState: "Failed", ProcessId: null,
                        LastProblemCode: "guardian.validation_executable" } ||
                    !(await fresh.DeleteAsync(other.Id, ct)).Success)
                    throw new InvalidOperationException("Missing executable was dropped or affected independent definitions.");
                await RestartTargetAsync();
                if ((await fresh.GetDefinitionAsync(missing.Id, ct)).Definition?.ExecutablePath != missing.ExecutablePath ||
                    (await fresh.ListWorkloadsAsync(ct)).Count != 2)
                    throw new InvalidOperationException("Missing executable was lost on unrelated delete.");
                Console.WriteLine("PASS Guardian missing executable stayed visible and failed without a PID across unrelated delete and restart.");
            }
        }
        finally
        {
            foreach (var child in children)
            {
                if (!child.HasExited) child.Kill();
                await child.WaitForExitAsync();
                child.Dispose();
            }
            root.Delete(recursive: true);
        }

        async Task<IProcessGuardianService> AgentAsync(string name, bool seed)
        {
            var folder = root.CreateSubdirectory(name);
            var (start, options) = GuardianReadChecks.AgentStart(executable, folder);
            if (seed) await File.WriteAllTextAsync(Path.Combine(folder.FullName, "workloads.json"),
                JsonSerializer.Serialize(new[] { definition }, RelaxKonOsJsonOptions.Default), ct);
            start.RedirectStandardOutput = true;
            var agent = Process.Start(start) ?? throw new InvalidOperationException("Agent start failed.");
            children.Add(agent);
            agent.BeginOutputReadLine();
            var service = new NamedPipeProcessGuardianService(options);
            while (!(await service.GetStatusAsync(ct)).IsRunning)
            {
                if (agent.HasExited) throw new InvalidOperationException("Agent exited.");
                await Task.Delay(100, ct);
            }
            return service;
        }

        async Task<WebApplication> StartAsync(IProcessGuardianService service, bool source)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root.FullName });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls($"http://{listen}:0");
            builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = GuardianBackup.MaximumBytes * 2);
            var login = new GuardianAccessChecks(builder,
                new() { Id = user, Username = owner, Platform = HostPlatformKind.Windows, PlatformIdentity = sid },
                () => revokeAfter == 0 || --revokeAfter > 0);
            var binding = $"BusinessRecovery:Subjects:Windows:{sid}:";
            builder.Configuration["BusinessRecovery:HostId"] = host.ToString("D");
            builder.Configuration[binding + "Username"] = owner;
            builder.Configuration[binding + "SubjectId"] = subject.ToString("D");
            builder.Configuration[binding + "KeyFile"] = keyFile;
            builder.Services.AddSingleton(service);
            builder.Services.AddSingleton<IUserExecutionContextResolver>(new ArchiveContexts(new UserExecutionContext(
                user, new(HostPlatformKind.Windows, sid, owner, root.FullName))));
            builder.Services.AddSingleton<IRunAsAuthorizationService>(new RunAsAuthorizationService(
                new WindowsLogonProvider(), new ArchiveSystemMode(), new NoElevation()));
            builder.Services.AddSingleton<INativeServiceAdapter>(_ => throw new NotSupportedException());
            builder.Services.AddSingleton<IGuardianAgentInstaller>(_ => throw new NotSupportedException());
            builder.Services.AddSingleton<IHostElevationSessionStore>(_ => throw new NotSupportedException());
            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                var request = context.Request;
                var allowed = context.Connection.RemoteIpAddress?.Equals(peer) == true &&
                    request.Headers.Authorization.ToString() == "Bearer review-" + review &&
                    !request.Headers.ContainsKey("X-Test-Role") && !request.QueryString.HasValue;
                if (allowed && source && request.Method == "POST" && request.Path.Value == backupRoute)
                    Interlocked.Increment(ref exports);
                else if (allowed && !source && request.Method == "POST" && request.Path.Value == ProcessGuardianApiRoutes.Restore)
                    Interlocked.Increment(ref imports);
                else if (allowed && !device && !source &&
                    (request.Method == "GET" && request.Path.Value == scriptRoute ||
                     request.Method == "POST" && request.Path.Value == ProcessGuardianApiRoutes.Scripts &&
                     request.Headers["Idempotency-Key"].ToString() == scriptId))
                {
                    // Only this local test client can exercise the temporary script endpoint.
                }
                else if (allowed && !source && request.Method == "GET" && request.Path.Value == ProcessGuardianApiRoutes.Workloads)
                    Interlocked.Increment(ref reads);
                else
                {
                    context.Response.StatusCode = 403;
                    return;
                }
                request.Headers["X-Test-Role"] = "controller";
                await next();
            });
            login.Use(app);
            app.MapProcessGuardianEndpoints();
            await app.StartAsync(ct);
            return app;
        }
    }
}
