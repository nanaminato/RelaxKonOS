using System.IO.Pipes;
using GuardianRuntime = RelaxKonOS.Guardian.Agent;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.App.ProcessGuardian;

public static class GuardianReadChecks
{
    internal static (System.Diagnostics.ProcessStartInfo Start, GuardianAgentOptions Options) AgentStart(
        string executable, DirectoryInfo root)
    {
        var pipe = "rk-guardian-agent-" + Guid.NewGuid().ToString("N");
        var secret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var start = new System.Diagnostics.ProcessStartInfo(Path.GetFullPath(executable))
        {
            WorkingDirectory = root.FullName,
            UseShellExecute = false,
        };
        start.Environment["RELAXKONOS_GUARDIAN_PIPE"] = pipe;
        start.Environment["RELAXKONOS_GUARDIAN_SHARED_SECRET"] = secret;
        start.Environment["RELAXKONOS_GUARDIAN_DATA_DIR"] = root.FullName;
        // Windows ships Guardian only in system mode. No service or watchdog is
        // configured here. The isolated child inherits this test user's token.
        start.Environment["RELAXKONOS_GUARDIAN_MODE"] = OperatingSystem.IsWindows() ? "system" : "user";
        start.Environment["RELAXKONOS_GUARDIAN_CONFIG"] = Path.Combine(root.FullName, "guardian.json");
        start.Environment.Remove("RELAXKONOS_GUARDIAN_SERVER_SERVICE");
        start.Environment.Remove("RELAXKONOS_GUARDIAN_SERVER_HEALTH_URL");
        start.CreateNoWindow = true;
        return (start, new GuardianAgentOptions { PipeName = pipe, SharedSecret = secret });
    }

    private static async Task CheckScriptUninstallAsync(string executable)
    {
        var root = Directory.CreateTempSubdirectory("rk-guardian-script-uninstall-");
        var (start, options) = AgentStart(executable, root);
        var service = new NamedPipeProcessGuardianService(options);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var owner = RelaxKonOS.Server.UserExecution.ServerProcessIdentity.CurrentStableIdentity()!;
        var script = new ScriptTaskDefinitionDto(Guid.NewGuid().ToString("D"), owner,
            OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "ping.exe") : "/usr/bin/sleep",
            OperatingSystem.IsWindows() ? ["-n", "5", "127.0.0.1"] : ["4"],
            OperatingSystem.IsWindows() ? Environment.SystemDirectory : "/usr/bin",
            new Dictionary<string, string>(), 30, Environment.UserName, owner);

        async Task RunAsync(bool submit)
        {
            using var agent = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException();
            try
            {
                while (!(await service.GetStatusAsync(ct)).IsRunning)
                {
                    if (agent.HasExited) throw new InvalidOperationException("Script test Agent exited.");
                    await Task.Delay(80, ct);
                }
                if (!submit) return;
                if (!(await service.SubmitScriptAsync(script, ct)).Success) throw new InvalidOperationException("Admission failed.");
                while ((await service.GetScriptAsync(owner, script.Id, ct)).ScriptTask?.State != "running")
                    await Task.Delay(30, ct);
            }
            finally
            {
                if (!agent.HasExited) agent.Kill();
                await agent.WaitForExitAsync();
            }
        }

        async Task CheckAsync(bool allowed)
        {
            foreach (var mode in new[] { "keep", "remove" })
            {
                var probe = new System.Diagnostics.ProcessStartInfo(start.FileName)
                {
                    WorkingDirectory = root.FullName, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    ArgumentList = { "--check-uninstall", mode, root.FullName }
                };
                using var child = System.Diagnostics.Process.Start(probe) ?? throw new InvalidOperationException();
                var stdout = child.StandardOutput.ReadToEndAsync(ct);
                var stderr = child.StandardError.ReadToEndAsync(ct);
                await child.WaitForExitAsync(ct);
                var result = (await stdout + await stderr).Trim();
                if (child.ExitCode != (allowed ? 0 : 66) ||
                    result != (allowed ? "guardian-uninstall-ok" : "guardian.uninstall_unverified"))
                    throw new InvalidOperationException($"Unexpected uninstall {mode} result {child.ExitCode}: {result}");
            }
        }

        try
        {
            await RunAsync(false);
            await CheckAsync(true);
            await RunAsync(true);
            await CheckAsync(false);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "scripts.json"), "[]", ct);
            await RunAsync(false);
            using var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(root.FullName, "script-claims.db"), Pooling = false,
                Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly
            }.ToString());
            db.Open();
            using var check = db.CreateCommand();
            check.CommandText = "SELECT state FROM claims WHERE id=$id";
            check.Parameters.AddWithValue("$id", script.Id);
            if (check.ExecuteScalar() is not "interrupted") throw new InvalidOperationException("Missing interrupted claim.");
            db.Close();
            await CheckAsync(false);
            var ledger = Path.Combine(root.FullName, "script-claims.db");
            File.Move(ledger, ledger + ".held");
            await RunAsync(false);
            if (File.Exists(ledger)) throw new InvalidOperationException("Empty history reset the missing script ledger.");
            await CheckAsync(false);
            Console.WriteLine("PASS Guardian missing claim ledger with empty history stayed missing and blocked keep/remove.");
            Console.WriteLine("PASS Guardian --check-uninstall keep/remove: empty 0/0, hard exit during script 66/66, empty history and same-boot Agent takeover 66/66.");
        }
        finally { root.Delete(recursive: true); }
    }

    public static async Task RunAgentAsync(string executable, string[] desktopArgs)
    {
        await CheckScriptUninstallAsync(executable);
        if (desktopArgs.Length is not (0 or 2)) throw new ArgumentException("Expected a desktop test runner and an official .roapp.");
        var root = Directory.CreateTempSubdirectory("rk-guardian-agent-");
        var (start, options) = AgentStart(executable, root);
        var pipe = options.PipeName;
        var secret = options.SharedSecret;
        try
        {
            var workloadName = "Guardian acceptance " + Guid.NewGuid().ToString("N");
            var definition = new ProcessDefinitionDto("acceptance", workloadName, Path.GetFullPath(executable), [], root.FullName,
                RunAs: Environment.UserName, RunAsIdentity: RelaxKonOS.Server.UserExecution.ServerProcessIdentity.CurrentStableIdentity());
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "workloads.json"),
                JsonSerializer.Serialize(new[] { definition }, RelaxKonOsJsonOptions.Default));
            var script = new ScriptTaskDefinitionDto(Guid.NewGuid().ToString("D"), definition.RunAsIdentity!,
                OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "whoami.exe") : "/usr/bin/true",
                [], root.FullName, new Dictionary<string, string> { ["RK_ONE"] = "alpha", ["RK_TWO"] = "beta" },
                30, definition.RunAs!, definition.RunAsIdentity!);
            ScriptTaskDto completed;
            var continuous = definition with
            {
                Id = Guid.NewGuid().ToString("N"), EnabledOnBoot = true,
                ExecutablePath = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "ping.exe") : "/usr/bin/python3",
                Arguments = OperatingSystem.IsWindows() ? ["-n", "45", "127.0.0.1"] :
                    ["-u", "-c", "import time; [(print(i),time.sleep(.2)) for i in range(225)]"]
            };
            int originalPid;
            DateTime originalStart;
            GuardianLogEntryDto firstLine;
            using var agent = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Guardian did not start.");
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var service = new NamedPipeProcessGuardianService(new GuardianAgentOptions { PipeName = pipe, SharedSecret = secret });
                GuardianStatusDto status;
                do
                {
                    if (agent.HasExited) throw new InvalidOperationException($"Guardian exited with code {agent.ExitCode}.");
                    status = await service.GetStatusAsync(timeout.Token);
                    if (!status.IsRunning) await Task.Delay(100, timeout.Token);
                } while (!status.IsRunning);
                var inherited = Environment.GetEnvironmentVariable("GuardianAgent__Enabled");
                try
                {
                    Environment.SetEnvironmentVariable("GuardianAgent__Enabled", "false");
                    var json = Path.Combine(root.FullName, "appsettings.host.json");
                    var env = Path.Combine(root.FullName, "server.env");
                    foreach (var (enabled, key, expected) in new[] { (true, secret, 0), (false, secret, 70), (true, "wrong", 70) })
                    {
                        await File.WriteAllTextAsync(json, JsonSerializer.Serialize(new
                            { GuardianAgent = new { Enabled = enabled, PipeName = pipe, SharedSecret = key } }));
                        await File.WriteAllLinesAsync(env, [$"GuardianAgent__Enabled={enabled}",
                            $"GuardianAgent__PipeName={pipe}", $"GuardianAgent__SharedSecret={key}"]);
                        if (await GuardianHealthCommand.RunAsync(["guardian-health", "--host-config", json]) != expected ||
                            await GuardianHealthCommand.RunAsync(["guardian-health", "--environment-file", env]) != expected)
                            throw new InvalidOperationException("Guardian deployment configuration was not authoritative.");
                    }
                    if (await GuardianHealthCommand.RunAsync(["guardian-health"]) != 70)
                        throw new InvalidOperationException("Disabled Agent passed the explicit health check.");
                    Console.WriteLine("PASS: Guardian health requires the selected endpoint and authenticated response.");
                }
                finally { Environment.SetEnvironmentVariable("GuardianAgent__Enabled", inherited); }
                await using (var abandoned = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
                    await abandoned.ConnectAsync(timeout.Token);
                var reads = Enumerable.Range(0, 4).Select(async _ =>
                {
                    var independent = new NamedPipeProcessGuardianService(new GuardianAgentOptions { PipeName = pipe, SharedSecret = secret });
                    for (var i = 0; i < 16; ++i)
                        if (!(await independent.GetStatusAsync(timeout.Token)).IsRunning)
                            throw new InvalidOperationException("Concurrent Guardian status request lost.");
                });
                await Task.WhenAll(reads);
                Console.WriteLine("PASS: Guardian continued serving 64 overlapping status reads after an abandoned connection.");
                if (!status.IsInstalled || string.IsNullOrWhiteSpace(status.Version)
                    || (await service.ListWorkloadsAsync(timeout.Token)) is not
                        [{ Id: "acceptance", DesiredState: "Stopped", ProcessId: null } workload] || workload.Name != workloadName
                    || (await service.ListAuditAsync(timeout.Token)).Count != 0)
                    throw new InvalidOperationException("Unexpected state from the isolated Guardian Agent.");
                Console.WriteLine($"PASS: Guardian Agent {status.Version} returned live status, workload and audit reads through Core IPC.");
                if (desktopArgs is [var runner, var package]) await RunDesktopAsync(service, root.FullName, status.Version!, workloadName, runner, package);
                var id = Guid.NewGuid();
                var crash = definition with
                {
                    Id = id.ToString("N"), Name = "Brief failure", MaxRestartAttempts = 0,
                    ExecutablePath = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "where.exe") : "/usr/bin/false",
                    Arguments = OperatingSystem.IsWindows() ? [Path.Combine(root.FullName, id.ToString("N"))] : []
                };
                using var eventTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var ct = eventTimeout.Token;
                var saved = await service.UpsertAsync(crash, ct);
                if (!saved.Success) throw new InvalidOperationException($"Could not register controlled failure: {saved.ProblemCode}");
                if ((await service.UpsertAsync(crash with { Id = id.ToString("D") }, ct)).ProblemCode != "guardian.definition_conflict")
                    throw new InvalidOperationException("Upsert allowed an equivalent workload identity.");
                var launched = await service.ApplyActionAsync(crash.Id, "start", ct);
                if (!launched.Success) throw new InvalidOperationException($"Could not launch controlled failure: {launched.ProblemCode}");
                var zero = new GuardianEventCursor(Guid.Empty, 0);
                var batch = await service.ReadEventsAsync(zero, ct);
                while (batch.Items.Count == 0)
                {
                    await Task.Delay(100, ct);
                    batch = await service.ReadEventsAsync(zero, ct);
                }
                var replay = await service.ReadEventsAsync(zero, ct);
                if (batch.Source == Guid.Empty || batch.Source != replay.Source || batch.AcknowledgedThrough != 0 ||
                    batch.Items is not [{ Workload: var workloadId, Sequence: 1, Recovered: false }] || workloadId != id ||
                    !batch.Items.SequenceEqual(replay.Items) ||
                    await service.ReadEventsAsync(new(batch.Source, 1), ct) is not { AcknowledgedThrough: 1, Items.Count: 0 })
                    throw new InvalidOperationException("Agent could not replay and retire a failed workload transition.");
                Console.WriteLine("PASS: Live Guardian recorded one failed workload, replayed it and processed acknowledgement.");
                if (OperatingSystem.IsWindows() &&
                    ((await service.SubmitScriptAsync(script with { RunAs = "rk-wrong-" + Guid.NewGuid().ToString("N") }, ct))
                         .ProblemCode != "guardian.run_as_platform_not_supported" ||
                     (await service.SubmitScriptAsync(script with { RunAsIdentity = "S-1-0-0" }, ct))
                         .ProblemCode != "guardian.run_as_identity_mismatch"))
                    throw new InvalidOperationException("Windows launch did not require both the token account and SID.");
                var submitted = await service.SubmitScriptAsync(script, ct);
                if (!submitted.Success) throw new InvalidOperationException("Script admission failed " + submitted.ProblemCode);
                do
                {
                    await Task.Delay(100, ct);
                    completed = (await service.GetScriptAsync(script.OwnerIdentity, script.Id, ct)).ScriptTask
                        ?? throw new InvalidOperationException("Missing admitted script.");
                } while (completed.State is "running" or "queued");
                if (completed is not { State: "succeeded", ExitCode: 0 } ||
                    (await service.SubmitScriptAsync(script with { TimeoutSeconds = 31 }, ct)).ProblemCode != "guardian.script_conflict" ||
                    (await service.GetScriptAsync("another-owner", script.Id, ct)).ProblemCode != "guardian.script_not_found")
                    throw new InvalidOperationException("Script identity or owner isolation failed.");
                using var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                    { DataSource = Path.Combine(root.FullName, "script-claims.db"), Pooling = false,
                        Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly }.ToString());
                db.Open();
                using var check = db.CreateCommand();
                check.CommandText = "SELECT count(*) FROM claims WHERE state='settled'";
                while ((long)check.ExecuteScalar()! != 1) await Task.Delay(50, ct);
                if (!(await service.UpsertAsync(continuous, ct)).Success ||
                    !(await service.ApplyActionAsync(continuous.Id, "start", ct)).Success)
                    throw new InvalidOperationException("Continuous launch failed.");
                originalPid = (await service.ListWorkloadsAsync(ct)).Single(w => w.Id == continuous.Id).ProcessId!.Value;
                using var originalProcess = System.Diagnostics.Process.GetProcessById(originalPid);
                originalStart = originalProcess.StartTime;
                while ((await service.ListLogsAsync(continuous.Id, ct)).Count == 0) await Task.Delay(100, ct);
                firstLine = (await service.ListLogsAsync(continuous.Id, ct))[0];
            }
            finally
            {
                if (!agent.HasExited) agent.Kill();
                await agent.WaitForExitAsync();
            }

            using var replacement = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var service = new NamedPipeProcessGuardianService(options);
                while (!(await service.GetStatusAsync(timeout.Token)).IsRunning)
                {
                    if (replacement.HasExited) throw new InvalidOperationException("Replacement Agent exited.");
                    await Task.Delay(100, timeout.Token);
                }
                var ct = timeout.Token;
                using var survivor = System.Diagnostics.Process.GetProcessById(originalPid);
                if (survivor.StartTime != originalStart ||
                    !(await service.ApplyActionAsync(continuous.Id, "start", ct)).Success ||
                    (await service.ListWorkloadsAsync(ct)).Single(w => w.Id == continuous.Id).ProcessId != originalPid ||
                    (await service.UpsertAsync(continuous, ct)).ProblemCode != "guardian.workload_running")
                    throw new InvalidOperationException("Replacement lost or duplicated the workload.");
                var after = DateTimeOffset.UtcNow;
                while (!(await service.ListLogsAsync(continuous.Id, ct)).Any(x => x.Timestamp > after)) await Task.Delay(100, ct);
                await LogsTimelineChecks.RunAsync(new(service, continuous.Id, firstLine, after));
                if ((await service.ListLogsAsync(continuous.Id, ct))[0] != firstLine ||
                    !(await service.DeleteAsync(continuous.Id, ct)).Success)
                    throw new InvalidOperationException("Workload logs or control did not survive handoff.");
                await survivor.WaitForExitAsync(ct);
                Console.WriteLine("PASS controller hard exit, stable PID and creation time, continuous output, idempotent start and verified delete.");
                var result = await service.SubmitScriptAsync(script with
                {
                    Environment = new Dictionary<string, string> { ["RK_TWO"] = "beta", ["RK_ONE"] = "alpha" }
                }, timeout.Token);
                if (!result.Success || result.ScriptTask is not { State: "succeeded" } replay ||
                    replay.Id != completed.Id || replay.CreatedAt != completed.CreatedAt ||
                    replay.FinishedAt != completed.FinishedAt || !replay.Output.SequenceEqual(completed.Output) ||
                    (await service.SubmitScriptAsync(script with { OwnerIdentity = "another-owner" },
                        timeout.Token)).ProblemCode != "guardian.script_conflict")
                    throw new InvalidOperationException("Replacement Agent did not return the exact original script receipt.");
                Console.WriteLine("PASS Guardian script receipt across Agent replacement, reordered environment, owner and intent conflicts.");
            }
            finally
            {
                if (!replacement.HasExited) replacement.Kill();
                await replacement.WaitForExitAsync();
            }

            var snapshot = Path.Combine(root.FullName, "workloads.json");
            var original = await File.ReadAllBytesAsync(snapshot);
            var workloadKey = Guid.NewGuid();
            var duplicate = definition with
            {
                Id = workloadKey.ToString("D"), EnabledOnBoot = true, MaxRestartAttempts = 0,
                ExecutablePath = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "where.exe") : "/usr/bin/false",
                Arguments = OperatingSystem.IsWindows() ? [Path.Combine(root.FullName, workloadKey.ToString("N"))] : []
            };
            byte[] Duplicates(string second) => JsonSerializer.SerializeToUtf8Bytes(
                new[] { duplicate, duplicate with { Id = second, Name = "Conflicting workload" } }, RelaxKonOsJsonOptions.Default);
            // Recreate the failure window between authorization and Process.Start
            // in a separate journal, then start the real Agent with boot enabled.
            var journalPath = Path.Combine(root.FullName, "workload-runs.db");
            async Task<FileStream> AcquireFixtureLeaseAsync()
            {
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        return File.Open(Path.Combine(root.FullName, ".owner.lock"), FileMode.OpenOrCreate,
                            FileAccess.ReadWrite, FileShare.None);
                    }
                    catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 32 && attempt < 20)
                    {
                        await Task.Delay(100);
                    }
                }
            }
            using var owner = await AcquireFixtureLeaseAsync();
            File.Move(journalPath, journalPath + ".original");
            var journalOptions = new GuardianRuntime.GuardianAgentOptions(pipe, secret, root.FullName,
                !OperatingSystem.IsWindows(), new GuardianRuntime.ProtectedServerMonitorOptions());
            var journal = new GuardianRuntime.WorkloadJournal(journalOptions, new(owner));
            await journal.TakeOverAsync(new Dictionary<string, ProcessDefinitionDto>(), CancellationToken.None);
            var unused = journal.Reserve(definition, 0);
            var consumed = journal.Reserve(duplicate, 0);
            using (var db = GuardianRuntime.WorkloadJournal.Open(root.FullName))
            using (var cmd = db.CreateCommand())
            {
                if (!GuardianRuntime.WorkloadJournal.TryClaim(cmd, consumed)) throw new InvalidOperationException();
                cmd.CommandText = "UPDATE runs SET state='pending' WHERE run=$run AND state='starting' AND proof IS NULL";
                if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("Launch proof was not consumed.");
            }
            owner.Dispose();
            foreach (var (conflicting, problem) in new[]
            {
                (Duplicates(duplicate.Id), "guardian.definition_conflict"),
                (Duplicates(workloadKey.ToString("N")), "guardian.definition_conflict"),
                ("[{"u8.ToArray(), "guardian.definitions_unavailable"),
                (JsonSerializer.SerializeToUtf8Bytes(new[] { definition, duplicate with { StopTimeoutSeconds = 0 } },
                    RelaxKonOsJsonOptions.Default), "guardian.definitions_unavailable"),
                (JsonSerializer.SerializeToUtf8Bytes(new[] { definition, duplicate with { HealthCheck = new(null!) } },
                    RelaxKonOsJsonOptions.Default), "guardian.definitions_unavailable"),
                (JsonSerializer.SerializeToUtf8Bytes(new[] { definition, duplicate }, RelaxKonOsJsonOptions.Default),
                    "guardian.workload_ledger_unavailable")
            })
            {
                await File.WriteAllBytesAsync(snapshot, conflicting);
                using var ambiguous = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException();
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    var ct = timeout.Token;
                    var service = new NamedPipeProcessGuardianService(options);
                    while (!(await service.GetStatusAsync(ct)).IsRunning)
                    {
                        if (ambiguous.HasExited) throw new InvalidOperationException("Ambiguous workload stopped the Agent.");
                        await Task.Delay(100, ct);
                    }
                    if ((await service.GetStatusAsync(ct)).ProblemCode != problem)
                        throw new InvalidOperationException("Agent did not expose the definition problem.");
                    try
                    {
                        await service.ListWorkloadsAsync(ct);
                        throw new InvalidOperationException("Ambiguous workload snapshot appeared healthy.");
                    }
                    catch (GuardianReadException ex) when (ex.ProblemCode == problem) { }
                    if ((await service.RestoreAsync(duplicate, ct)).ProblemCode != problem ||
                        (await service.UpsertAsync(definition, ct)).ProblemCode != problem ||
                        (await service.ApplyActionAsync(duplicate.Id, "start", ct)).ProblemCode != problem ||
                        (await service.DeleteAsync(duplicate.Id, ct)).ProblemCode != problem ||
                        (await service.GetScriptAsync(script.OwnerIdentity, script.Id, ct)).ScriptTask?.FinishedAt != completed.FinishedAt ||
                        !(await File.ReadAllBytesAsync(snapshot, ct)).SequenceEqual(conflicting))
                        throw new InvalidOperationException("Workload conflict was not isolated.");
                    await Task.Delay(500, ct);
                    if ((await service.ReadEventsAsync(new(Guid.Empty, 0), ct)).Items.Count != 0)
                        throw new InvalidOperationException("A conflicting workload ran before validation.");
                }
                finally
                {
                    if (!ambiguous.HasExited) ambiguous.Kill(entireProcessTree: true);
                    await ambiguous.WaitForExitAsync();
                }
            }
            using (var db = GuardianRuntime.WorkloadJournal.Open(root.FullName))
            using (var cmd = db.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT count(*) FROM runs,supervisor WHERE state='pending' AND executor=$issuer AND generation=1
                    AND ((run=$unused AND proof IS NOT NULL) OR (run=$consumed AND proof IS NULL))
                    """;
                cmd.Parameters.AddWithValue("$issuer", unused.Controller);
                cmd.Parameters.AddWithValue("$unused", unused.Run);
                cmd.Parameters.AddWithValue("$consumed", consumed.Run);
                if ((long)cmd.ExecuteScalar()! != 2) throw new InvalidOperationException("Partial launch revocation.");
            }
            Console.WriteLine("PASS consumed authorization reverted to pending blocks Agent boot launches and writes, preserving both runs and original controller.");
            File.Move(journalPath + ".original", journalPath, overwrite: true);
            await File.WriteAllBytesAsync(snapshot, original);
            Console.WriteLine("PASS malformed snapshots, duplicate and equivalent workload IDs block boot and writes, preserving definitions and script receipts.");

            // Remove only the isolated test journal from view. Retained snapshots alone
            // cannot establish original intent. Other Guardian capabilities must survive.
            var ledger = Path.Combine(root.FullName, "script-claims.db");
            File.Move(ledger, ledger + ".saved");
            using var degraded = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var service = new NamedPipeProcessGuardianService(options);
                while (!(await service.GetStatusAsync(timeout.Token)).IsRunning)
                {
                    if (degraded.HasExited) throw new InvalidOperationException("Missing journal stopped the Agent.");
                    await Task.Delay(100, timeout.Token);
                }
                if ((await service.SubmitScriptAsync(script, timeout.Token)).ProblemCode != "guardian.script_ledger_unavailable" ||
                    (await service.SubmitScriptAsync(script with { Id = Guid.NewGuid().ToString("D") }, timeout.Token))
                        .ProblemCode != "guardian.script_ledger_unavailable" ||
                    !(await service.ListWorkloadsAsync(timeout.Token)).Any(w => w.Id == definition.Id) || File.Exists(ledger))
                    throw new InvalidOperationException("Missing claim protection or workload isolation failed.");
                Console.WriteLine("PASS missing script ledger blocks old and new submissions without replacing state or disabling workload reads.");
            }
            finally
            {
                if (!degraded.HasExited) degraded.Kill();
                await degraded.WaitForExitAsync();
            }
        }
        finally
        {
            for (var attempt = 0; ; attempt++)
            {
                try { root.Delete(recursive: true); break; }
                catch (IOException) when (OperatingSystem.IsWindows() && attempt < 10)
                {
                    await Task.Delay(100);
                }
            }
        }
    }

    private static async Task RunDesktopAsync(IProcessGuardianService service, string contentRoot, string version, string workload, string runner, string package)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = contentRoot });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(options =>
            RelaxKonOS.Server.Startup.AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true));
        builder.Services.AddSingleton(service);
        builder.Services.AddSingleton<RelaxKonOS.Server.UserExecution.IUserExecutionContextResolver>(_ => throw new NotSupportedException());
        builder.Services.AddSingleton<IRunAsAuthorizationService>(_ => throw new NotSupportedException());
        builder.Services.AddSingleton<INativeServiceAdapter>(_ => throw new NotSupportedException());
        builder.Services.AddSingleton<IGuardianAgentInstaller>(_ => throw new NotSupportedException());
        builder.Services.AddSingleton<RelaxKonOS.Server.Privileged.IHostElevationSessionStore>(_ => throw new NotSupportedException());
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapProcessGuardianEndpoints();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var isDll = Path.GetExtension(runner).Equals(".dll", StringComparison.OrdinalIgnoreCase);
        var start = new System.Diagnostics.ProcessStartInfo(isDll ? "dotnet" : Path.GetFullPath(runner)) { UseShellExecute = false };
        if (isDll) start.ArgumentList.Add(Path.GetFullPath(runner));
        start.ArgumentList.Add("--official-roapp-only");
        start.ArgumentList.Add(Path.GetFullPath(package));
        start.Environment["RK_TEST_GUARDIAN_PORT"] = new Uri(address).Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["RK_TEST_GUARDIAN_VERSION"] = version;
        start.Environment["RK_TEST_GUARDIAN_WORKLOAD"] = workload;
        using var desktop = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Desktop test did not start.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try { await desktop.WaitForExitAsync(timeout.Token); }
        finally
        {
            if (!desktop.HasExited) desktop.Kill();
            await desktop.WaitForExitAsync();
        }
        if (desktop.ExitCode != 0) throw new InvalidOperationException($"Desktop test exited with code {desktop.ExitCode}.");
    }

    public static async Task RunAsync()
    {
        var count = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception(label); Console.WriteLine($"PASS GUARDIAN {++count}: {label}"); }
        async Task Reject(Func<Task> read, string code, string label)
        {
            try { await read(); }
            catch (GuardianReadException exception) { Check(exception.ProblemCode == code, label); return; }
            throw new Exception(label);
        }
        async Task WithResponse(GuardianAgentResponse response, string command, Func<IProcessGuardianService, Task> read)
        {
            var pipeName = "relaxkonos-guardian-test-" + Guid.NewGuid().ToString("N");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            var responder = Task.Run(async () =>
            {
                await pipe.WaitForConnectionAsync(timeout.Token);
                using var reader = new StreamReader(pipe, leaveOpen: true);
                await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                var request = JsonSerializer.Deserialize<GuardianAgentRequest>((await reader.ReadLineAsync(timeout.Token))!, RelaxKonOsJsonOptions.Default)!;
                if (request.Command != command || request.SharedSecret != "test-secret") throw new Exception("Unexpected isolated IPC request.");
                await writer.WriteLineAsync(JsonSerializer.Serialize(response, RelaxKonOsJsonOptions.Default));
            }, timeout.Token);
            await read(new NamedPipeProcessGuardianService(new GuardianAgentOptions { PipeName = pipeName, SharedSecret = "test-secret" }));
            await responder;
        }
        var reads = new (string Command, Func<IProcessGuardianService, Task> Read)[]
        {
            ("list", async service => { await service.ListWorkloadsAsync(); }),
            ("logs", async service => { await service.ListLogsAsync("job"); }),
            ("audit", async service => { await service.ListAuditAsync(); }),
        };
        foreach (var (command, read) in reads)
        {
            await WithResponse(new GuardianAgentResponse(false, "guardian.agent_timeout"), command,
                service => Reject(() => read(service), "guardian.agent_timeout", command + " failure does not become an empty collection"));
            await WithResponse(new GuardianAgentResponse(true, ""), command,
                service => Reject(() => read(service), "guardian.agent_invalid_response", command + " missing successful payload rejected"));
            await Reject(() => read(new UnavailableProcessGuardianService()), "guardian.agent_not_installed", command + " unavailable provider rejected");
        }
        await WithResponse(new GuardianAgentResponse(true, "", Workloads: []), "list", async service =>
            Check((await service.ListWorkloadsAsync()).Count == 0, "Authoritative empty workload list remains valid"));
        await WithResponse(new GuardianAgentResponse(true, "", Logs: []), "logs", async service =>
            Check((await service.ListLogsAsync("job")).Count == 0, "Authoritative empty log snapshot remains valid"));
        await WithResponse(new GuardianAgentResponse(true, "", Audits: []), "audit", async service =>
            Check((await service.ListAuditAsync()).Count == 0, "Authoritative empty audit list remains valid"));
        var definition = new ProcessDefinitionDto("job", "Job", "/bin/job", ["", " spaced ", "a\nb"], "/work", true, 49, 17,
            new GuardianHealthCheckDto("http", "https://host/health", 37, 11, 9), "alice", "uid:1042");
        ProcessDefinitionDto Edit(string text, string account = "alice", bool windows = false) => GuardianDefinitionEditor.Merge(definition,
            "job", "Renamed", "/bin/job", text, "/work", true, account, windows);
        var merged = Edit(string.Join(Environment.NewLine, definition.Arguments));
        Check(merged.Arguments.SequenceEqual(definition.Arguments), "Desktop unedited empty and multiline argument array preserved");
        Check(merged.StopTimeoutSeconds == 49 && merged.MaxRestartAttempts == 17 && merged.HealthCheck == definition.HealthCheck && merged.RunAsIdentity == definition.RunAsIdentity &&
            GuardianDefinitionEditor.Merge(definition, "job", "Name", "/bin/job", "", "/work with trailing space ", false, "alice", false).WorkingDirectory == "/work with trailing space ",
            "Desktop editing preserves stop timeout, restart policy, all health fields and stable identity");
        Check(Edit(" one \r\n\r\nlast\n").Arguments.SequenceEqual(new[] { " one ", "", "last", "" }), "Desktop edited line arguments preserve empty values and whitespace");
        Check(Edit("", "ALICE").RunAsIdentity is null && Edit("", "ALICE", true).RunAsIdentity == "uid:1042", "Desktop identity follows host case comparison");
        var rejectedTarget = false;
        try { GuardianDefinitionEditor.Merge(definition, "another", "Name", "/bin/job", "", "/work", false, "alice", false); }
        catch (InvalidOperationException) { rejectedTarget = true; }
        Check(rejectedTarget, "Desktop immutable editor target cannot change");
        var noConfiguration = new NamedPipeProcessGuardianService(new GuardianAgentOptions());
        var notSelected = new NamedPipeProcessGuardianService(new GuardianAgentOptions { Enabled = false });
        Check((await notSelected.GetStatusAsync()).ProblemCode == "guardian.agent_not_installed", "Optional Guardian is reported as not installed without attempting IPC");
        await Reject(async () => { await notSelected.ListWorkloadsAsync(); }, "guardian.agent_not_installed", "Unselected Guardian does not return a fabricated workload list");
        await Reject(async () => { await noConfiguration.ListWorkloadsAsync(); }, "guardian.agent_not_configured", "Missing IPC configuration remains explicit");
        if (OperatingSystem.IsWindows())
        {
            var activeBlocked = false;
            try { GuardianRuntime.WindowsWorkloadRecovery.RequireAbsent(Environment.ProcessId); }
            catch (InvalidDataException) { activeBlocked = true; }
            Check(activeBlocked, "An independently observed live Windows PID blocks offline retirement");
            var runId = Guid.NewGuid().ToString("N");
            Check(GuardianRuntime.WorkloadJournal.ReconcileOffline(["--retire-interrupted-workload", runId]) == 64 &&
                GuardianRuntime.WorkloadJournal.ReconcileOffline(["--retire-interrupted-workload", runId, "--force"]) == 64 &&
                GuardianRuntime.WorkloadJournal.ReconcileOffline(["--retire-interrupted-workload", Guid.Empty.ToString("N"),
                    "--verified-exit-and-effects"]) == 64,
                "An exact run ID and explicit exit and effects acknowledgement are mandatory");
            var root = Path.Combine(Path.GetTempPath(), "relaxkonos-guardian-definition-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                var options = new RelaxKonOS.Guardian.Agent.GuardianAgentOptions("unused", "test-secret", root, false,
                    new RelaxKonOS.Guardian.Agent.ProtectedServerMonitorOptions());
                using var ownership = File.Open(Path.Combine(root, ".owner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                var agent = new RelaxKonOS.Guardian.Agent.WorkloadSupervisor(options,
                    new RelaxKonOS.Guardian.Agent.GuardianEventJournal(root), new(ownership));
                await agent.RestoreEnabledWorkloadsAsync(CancellationToken.None);
                var request = definition with { ExecutablePath = Environment.ProcessPath!, WorkingDirectory = root,
                    EnabledOnBoot = false, RunAs = identity.Name, RunAsIdentity = identity.User!.Value };
                var response = await agent.HandleAsync(new GuardianAgentRequest("test-secret", "upsert", Definition: request), CancellationToken.None);
                Check(response.Success && response.Definition is not null, "Actual Agent upsert receipt includes its saved declaration without starting a process");
                var receipt = response.Definition!;
                Check(receipt.Arguments.SequenceEqual(request.Arguments) && receipt.HealthCheck == request.HealthCheck && receipt.RunAsIdentity == request.RunAsIdentity,
                    "Actual Agent receipt preserves arguments, health configuration and approved SID");
                var readback = await agent.HandleAsync(new GuardianAgentRequest("test-secret", "definition", request.Id), CancellationToken.None);
                Check(JsonSerializer.Serialize(receipt, RelaxKonOsJsonOptions.Default) == JsonSerializer.Serialize(readback.Definition, RelaxKonOsJsonOptions.Default),
                    "Actual Agent definition readback matches this save receipt exactly");
                var persisted = JsonSerializer.Deserialize<ProcessDefinitionDto[]>(await File.ReadAllTextAsync(Path.Combine(root, "workloads.json")), RelaxKonOsJsonOptions.Default)!;
                Check(persisted.Length == 1 && JsonSerializer.Serialize(persisted[0], RelaxKonOsJsonOptions.Default) == JsonSerializer.Serialize(receipt, RelaxKonOsJsonOptions.Default),
                    "Actual Agent persisted definition matches the receipt");

                // A second controller takes the lease in the same test process. The
                // executor fence must reject even a stale writer still holding the handle.
                var lease = new GuardianRuntime.GuardianControllerLease(ownership);
                var first = new GuardianRuntime.WorkloadJournal(options, lease);
                var definitions = new Dictionary<string, ProcessDefinitionDto> { [receipt.Id] = receipt };
                var ct = CancellationToken.None;
                await first.TakeOverAsync(definitions, ct);
                var scriptJournal = new GuardianRuntime.ScriptClaimJournal(options);
                await scriptJournal.TakeOverAsync([], ct);
                bool Ready(bool keep = false)
                {
                    try
                    {
                        GuardianRuntime.WorkloadJournal.VerifyUninstall(root, keep, () => (options, "test-scope"));
                        return true;
                    }
                    catch (Exception ex) when (GuardianRuntime.WorkloadJournal.Failed(ex)) { return false; }
                }
                Check(Ready() && Ready(true), "Empty registered queues allow uninstall after the snapshot check");
                var claimsPath = Path.Combine(root, "script-claims.db");
                void QueueChange(string sql)
                {
                    using var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                        { DataSource = claimsPath, Pooling = false }.ToString());
                    db.Open();
                    using var cmd = db.CreateCommand();
                    cmd.CommandText = sql;
                    cmd.ExecuteNonQuery();
                }
                var script = new ScriptTaskDefinitionDto(Guid.NewGuid().ToString("D"), identity.User!.Value,
                    receipt.ExecutablePath, [], root, new Dictionary<string, string>(), 30, identity.Name, identity.User.Value);
                Check(scriptJournal.Claim(script) == GuardianRuntime.ScriptClaimJournal.Admission.New &&
                    !Ready() && !Ready(true), "Admission before script snapshot blocks both uninstall selections");
                QueueChange("UPDATE claims SET state='settled',closure=zeroblob(32)");
                Check(!Ready() && !Ready(true), "A forged settlement cannot bypass either uninstall selection");
                QueueChange("UPDATE claims SET state='claimed',closure=NULL");
                scriptJournal.Finish(script.Id, true);
                Check(Ready() && Ready(true), "Settled claim can outlive the bounded result history");
                var lost = script with { Id = Guid.NewGuid().ToString("D") };
                Check(scriptJournal.Claim(lost) == GuardianRuntime.ScriptClaimJournal.Admission.New,
                    "Independent script admission recorded");
                var replacement = new GuardianRuntime.ScriptClaimJournal(options);
                await replacement.TakeOverAsync([], ct);
                Check(!Ready() && !Ready(true) &&
                    replacement.Claim(lost) == GuardianRuntime.ScriptClaimJournal.Admission.Replay,
                    "Same-boot Agent replacement cannot authorize removal or replay an interrupted script");
                var other = script with { Id = Guid.NewGuid().ToString("D") };
                replacement.Claim(other);
                replacement.Finish(other.Id, false);
                Check(!Ready() && !Ready(true), "Unverified process exit remains an uninstall blocker");
                QueueChange("UPDATE claims SET state='retired' WHERE state='interrupted'");
                Check(!Ready() && !Ready(true), "Retirement during the admitting boot cannot authorize uninstall");
                QueueChange("UPDATE claims SET state='interrupted' WHERE state='retired'");
                var priorBoot = Guid.NewGuid().ToString("N");
                QueueChange($"UPDATE claims SET boot='{priorBoot}' WHERE state='interrupted'");
                var rebooted = new GuardianRuntime.ScriptClaimJournal(options);
                try
                {
                    await rebooted.TakeOverAsync([], ct);
                    throw new InvalidOperationException("Unverified boot change accepted.");
                }
                catch (InvalidDataException)
                {
                    Check(!Ready() && !Ready(true) && replacement.Claim(lost) == GuardianRuntime.ScriptClaimJournal.Admission.Replay,
                        "Changed boot without proof rolls back script takeover and keeps both uninstall choices blocked");
                }
                using (var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                    { DataSource = claimsPath, Pooling = false }.ToString()))
                {
                    db.Open();
                    foreach (var job in new[] { lost, other })
                    {
                        using var cmd = db.CreateCommand();
                        cmd.CommandText = "SELECT q.id,c.signature,c.executor FROM claims c CROSS JOIN queue q WHERE c.id=$id";
                        cmd.Parameters.AddWithValue("$id", job.Id);
                        using var row = cmd.ExecuteReader();
                        if (!row.Read()) throw new InvalidDataException();
                        var proof = GuardianRuntime.ScriptClaimJournal.BootProof(options.SharedSecret, Guid.Parse(row.GetString(0)),
                            job.Id, (byte[])row[1], row.GetString(2), priorBoot);
                        row.Close();
                        cmd.CommandText = "UPDATE claims SET boot_proof=$proof WHERE id=$id";
                        cmd.Parameters.AddWithValue("$proof", proof);
                        cmd.ExecuteNonQuery();
                    }
                }
                await rebooted.TakeOverAsync([], ct);
                Check(Ready() && Ready(true) && rebooted.Claim(lost) == GuardianRuntime.ScriptClaimJournal.Admission.Replay &&
                    rebooted.Claim(other with { TimeoutSeconds = 12 }) == GuardianRuntime.ScriptClaimJournal.Admission.Conflict,
                    "Simulated verified boot change retires interrupted scripts without freeing task IDs");
                var sealPath = Path.Combine(root, "script-claims.key");
                File.Move(sealPath, sealPath + ".saved");
                Check(!Ready() && !Ready(true) && !File.Exists(sealPath), "Uninstall never regenerates a missing script closure key");
                File.WriteAllBytes(sealPath, System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
                Check(!Ready() && !Ready(true), "A different queue key cannot confirm completed scripts");
                File.Move(sealPath + ".saved", sealPath, overwrite: true);
                QueueChange("CREATE TABLE saved AS SELECT id,closure FROM claims; UPDATE claims SET closure=(SELECT closure FROM saved WHERE id='" +
                    script.Id + "') WHERE state='retired'");
                Check(!Ready() && !Ready(true), "A settled proof cannot certify a different retired script");
                try
                {
                    await new GuardianRuntime.ScriptClaimJournal(options).TakeOverAsync([], ct);
                    throw new InvalidOperationException("Invalid closure accepted during handoff.");
                }
                catch (InvalidDataException)
                {
                    Check(rebooted.Claim(script) == GuardianRuntime.ScriptClaimJournal.Admission.Replay,
                        "Invalid closure rolls back takeover without releasing the previous executor");
                }
                QueueChange("UPDATE claims SET closure=(SELECT closure FROM saved WHERE saved.id=claims.id); DROP TABLE saved");
                Check(Ready() && Ready(true), "Restoring the matching queue proofs permits both selections");
                File.Move(claimsPath, claimsPath + ".saved");
                Check(!Ready() && !File.Exists(claimsPath), "Missing queue is never recreated by uninstall");
                File.Move(claimsPath + ".saved", claimsPath);
                [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode,
                    ExactSpelling = true)]
                static extern bool CreateHardLinkW(string path, string existing, IntPtr security);
                Check(CreateHardLinkW(claimsPath + ".alias", claimsPath, IntPtr.Zero), "Prepared linked journal");
                Check(!Ready(), "Hard-linked Guardian journal refused");
                File.Delete(claimsPath + ".alias");
                foreach (var suffix in new[] { "-journal", "-shm", "-wal" })
                {
                    Check(CreateHardLinkW(claimsPath + suffix, claimsPath, IntPtr.Zero), "Prepared linked sidecar");
                    Check(!Ready(), "Linked SQLite sidecar refused");
                    File.Delete(claimsPath + suffix);
                }
                QueueChange("ALTER TABLE claims RENAME TO hidden; CREATE VIEW claims AS SELECT * FROM hidden WHERE 0");
                Check(!Ready(), "An empty view cannot stand in for the admission ledger");
                QueueChange("DROP VIEW claims; DROP TABLE hidden");
                File.Delete(claimsPath);
                File.Delete(Path.Combine(root, "script-claims.key"));
                await new GuardianRuntime.ScriptClaimJournal(options).TakeOverAsync([], ct);
                var pending = first.Reserve(receipt, 0);
                Check(!Ready() && !Ready(true), "Unclaimed launch blocks uninstall even without a live PID");
                var next = new GuardianRuntime.WorkloadJournal(options, lease);
                await next.TakeOverAsync(definitions, ct);
                Check(next.Read(receipt) == null, "Pending launch permission is revoked on takeover");
                try
                {
                    first.RequestStop(pending.Run, receipt, 0);
                    throw new InvalidOperationException("Obsolete controller still has authority.");
                }
                catch (InvalidDataException) { Check(true, "Obsolete controller cannot send a stop"); }
                var interrupted = next.Reserve(receipt, 1);
                Check(Guid.TryParseExact(interrupted.Boot, "N", out var boot) && boot != Guid.Empty &&
                    pending.Boot == interrupted.Boot, "Reservations use a stable Windows boot identity");
                var otherBoot = Guid.NewGuid().ToString("N");
                void SetEvidence(byte[] proof)
                {
                    using var db = GuardianRuntime.WorkloadJournal.Open(root);
                    using var mark = db.CreateCommand();
                    mark.CommandText = "UPDATE runs SET state='starting',proof=NULL,boot=$boot,intent=$proof WHERE run=$run";
                    mark.Parameters.AddWithValue("$run", interrupted.Run);
                    mark.Parameters.AddWithValue("$boot", otherBoot);
                    mark.Parameters.AddWithValue("$proof", proof);
                    Check(mark.ExecuteNonQuery() == 1, "Prepared interrupted boot evidence");
                }
                async Task ExpectRefusal(string message)
                {
                    try
                    {
                        await new GuardianRuntime.WorkloadJournal(options, lease).TakeOverAsync(definitions, ct);
                        throw new InvalidOperationException("Retired an uncertain launch.");
                    }
                    catch (InvalidDataException) { Check(true, message); }
                }
                SetEvidence(GuardianRuntime.WorkloadJournal.Proof(interrupted.Key, "intent:" + interrupted.Boot));
                await ExpectRefusal("Changed boot ID alone does not retire a launch");
                SetEvidence(GuardianRuntime.WorkloadJournal.Proof(interrupted.Key, "intent:" + otherBoot));
                var holder = Path.Combine(root, ".run-" + interrupted.Run);
                using (File.Open(holder, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                    await ExpectRefusal("A live holder contradicts a different boot identity");
                next = new GuardianRuntime.WorkloadJournal(options, lease);
                await next.TakeOverAsync(definitions, ct);
                Check(next.Read(receipt) == null, "Verified different boot with no holder retires an interrupted launch");
                bool Claim(GuardianRuntime.WorkloadJournal.Reservation ticket)
                {
                    using var db = GuardianRuntime.WorkloadJournal.Open(root);
                    using var cmd = db.CreateCommand();
                    return GuardianRuntime.WorkloadJournal.TryClaim(cmd, ticket);
                }
                var cancelled = next.Reserve(receipt, 2);
                var runFile = Path.Combine(root, ".run-" + cancelled.Run);
                File.WriteAllBytes(runFile, []);
                await ExpectRefusal("A retained run file contradicts even a valid pending ticket");
                Check(!next.RequestStop(cancelled.Run, receipt, 2), "Contradictory run file blocks cancellation");
                File.Delete(runFile);
                Check(!next.RequestStop(cancelled.Run, receipt, 1) && next.RequestStop(cancelled.Run, receipt, 2) &&
                    !Claim(cancelled), "Only the matching pending reservation can be revoked and it cannot launch later");

                var live = next.Reserve(receipt, 1);
                void ChangeRow(string fields)
                {
                    using var db = GuardianRuntime.WorkloadJournal.Open(root);
                    using var mark = db.CreateCommand();
                    mark.CommandText = $"UPDATE runs SET {fields} WHERE run=$run";
                    mark.Parameters.AddWithValue("$run", live.Run);
                    Check(mark.ExecuteNonQuery() == 1, "Prepared inconsistent reservation");
                }
                ChangeRow("restarts=2");
                await ExpectRefusal("A changed restart count cannot be revoked on takeover");
                Check(!Claim(live with { Restarts = 2 }), "Restart count is authenticated");
                ChangeRow("restarts=1,pid=42");
                await ExpectRefusal("A pending row with a PID blocks takeover");
                Check(!Claim(live), "Residual process evidence blocks launch");
                ChangeRow("pid=NULL");
                Check(Claim(live) && !Claim(live), "Launch permission can be consumed only once");
                ChangeRow("state='pending'");
                Check(!Claim(live) && !next.RequestStop(live.Run, receipt, 1),
                    "Reverting the state alone cannot reissue or revoke a consumed ticket");
                await ExpectRefusal("Unverified pending launch blocks controller transfer");
                Check(next.Read(receipt)?.Run == live.Run, "Rejected transfer preserves the run and executor");
                ChangeRow("state='starting'");
                Check(!Ready() && !Ready(true), "Unknown launch outcome cannot be detached or discarded");
                var changed = new GuardianRuntime.WorkloadJournal(options, lease);
                try
                {
                    await changed.TakeOverAsync(new Dictionary<string, ProcessDefinitionDto>
                        { [receipt.Id] = receipt with { Arguments = ["changed"] } }, ct);
                    throw new InvalidOperationException("Changed command accepted.");
                }
                catch (InvalidDataException)
                {
                    Check(next.Read(receipt)?.Run == live.Run, "Unmatched execution intent rolls back controller transfer");
                }
                var uncertain = new GuardianRuntime.WorkloadSupervisor(options, new GuardianRuntime.GuardianEventJournal(root), lease);
                await uncertain.RestoreEnabledWorkloadsAsync(ct);
                foreach (var command in new[] { "start", "restart", "delete" })
                {
                    var refused = await uncertain.HandleAsync(new GuardianAgentRequest("test-secret", command, receipt.Id), ct);
                    Check(!refused.Success && refused.ProblemCode == "guardian.workload_unverified",
                        $"Unacknowledged launch blocks {command}");
                }
                Check(!(await uncertain.HandleAsync(new GuardianAgentRequest("test-secret", "upsert", Definition: receipt), ct)).Success &&
                    (await uncertain.HandleAsync(new GuardianAgentRequest("test-secret", "list"), ct)).Workloads is
                        [{ ActualState: "Failed", ProcessId: null }], "Unknown run remains visible and cannot be replaced");
            }
            finally { Directory.Delete(root, recursive: true); }
        }
        Console.WriteLine($"Guardian read and desktop definition checks passed: {count}.");
    }
}
