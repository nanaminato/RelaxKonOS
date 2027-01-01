using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ProcessGuardian;

namespace RelaxKonOS.Guardian.Agent;

/// <summary>Owns child processes, their restart generations, and the minimal replayable snapshot.</summary>
internal sealed partial class WorkloadSupervisor
{
    private readonly GuardianAgentOptions _options;
    private readonly Dictionary<string, ManagedWorkload> _workloads = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _definitionProblem;
    private string DefinitionsPath => Path.Combine(_options.DataDirectory, "workloads.json");
    private string AuditPath => Path.Combine(_options.DataDirectory, "audit.jsonl");

    private readonly GuardianEventJournal _events;
    private readonly WorkloadJournal _journal;
    public WorkloadSupervisor(GuardianAgentOptions options, GuardianEventJournal events, GuardianControllerLease lease)
    {
        _options = options;
        _journal = new(options, lease);
        _events = events;
    }

    private GuardianAgentResponse ReadEvents(GuardianEventCursor cursor)
    {
        try { return new(true, string.Empty, Events: _events.Read(cursor)); }
        catch (Exception ex) when (GuardianEventJournal.StorageFailure(ex))
        { return new(false, "guardian.event_journal_unavailable"); }
    }

    private void ObserveHealth(ManagedWorkload workload, bool healthy)
    {
        if (workload.ReportedHealthy == healthy ||
            !Guid.TryParse(workload.Definition.Id, out var id) || id == Guid.Empty) return;
        try
        {
            _events.Observe(id, healthy);
            workload.ReportedHealthy = healthy;
        }
        catch (Exception ex) when (GuardianEventJournal.StorageFailure(ex))
        {
            workload.LastProblemCode = "guardian.event_journal_unavailable";
            workload.ReportedHealthy = null;
        }
    }

    public async Task RestoreEnabledWorkloadsAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_options.DataDirectory);
        IReadOnlyList<ProcessDefinitionDto> definitions;
        try
        {
            var (stamp, bytes) = await ReadDefinitionsAsync(DefinitionsPath, cancellationToken);
            _loadedDefinitions = stamp;
            definitions = stamp == null ? [] : JsonSerializer.Deserialize<IReadOnlyList<ProcessDefinitionDto>>(
                bytes, RelaxKonOsJsonOptions.Default) ?? throw new JsonException();
        }
        catch (Exception ex) when (WorkloadJournal.Failed(ex))
        {
            _definitionProblem = "guardian.definitions_unavailable";
            return;
        }

        // Check the entire snapshot before any child starts. GUID spellings share
        // one event identity, while non-GUID workload names are ordinal.
        var names = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<Guid>();
        foreach (var definition in definitions)
        {
            if (definition is null || string.IsNullOrWhiteSpace(definition.Id) ||
                definition.Arguments is null || definition.Arguments.Any(a => a is null))
            {
                _definitionProblem = "guardian.definitions_unavailable";
                return;
            }
            if (!names.Add(definition.Id) || Guid.TryParse(definition.Id, out var id) && !ids.Add(id))
            {
                _definitionProblem = "guardian.definition_conflict";
                return;
            }
        }
        var requiresPersist = false;
        foreach (var definition in definitions)
        {
            if (!TryNormalizeExecutablePath(definition, out var normalizedDefinition, out _)
                || !ValidateDefinition(normalizedDefinition, out _))
            {
                _definitionProblem = "guardian.definitions_unavailable";
                return;
            }
            // A missing mount does not remove a definition or free its ID. Keep
            // journal ownership and recheck the actual resources on every start.
            var workload = new ManagedWorkload(normalizedDefinition)
            {
                DesiredState = normalizedDefinition.EnabledOnBoot ? "Running" : "Stopped",
                LastProblemCode = MissingResource(normalizedDefinition)
            };
            _workloads[normalizedDefinition.Id] = workload;
            requiresPersist |= !string.Equals(normalizedDefinition.ExecutablePath, definition.ExecutablePath, StringComparison.Ordinal);
        }
        try
        {
            await _journal.TakeOverAsync(_workloads.ToDictionary(x => x.Key, x => x.Value.Definition), cancellationToken);
            var deadline = Environment.TickCount64 + 4000;
            foreach (var workload in _workloads.Values)
            {
                if (_journal.Read(workload.Definition) is not { } snapshot) continue;
                workload.Run = snapshot.Run;
                workload.DesiredState = snapshot.Stop ? "Stopped" : "Running";
                await WaitForReportAsync(workload, deadline, cancellationToken);
            }
            if (requiresPersist) await PersistAsync(cancellationToken);
            foreach (var workload in _workloads.Values)
                if (workload.Definition.EnabledOnBoot && workload.Run == null && workload.ExitCode == null)
                    await StartAsync(workload, cancellationToken);
        }
        catch (Exception ex) when (WorkloadJournal.Failed(ex))
        {
            _definitionProblem = "guardian.workload_ledger_unavailable";
        }
    }

    /// <summary>Stops children started by this Agent before an intentional development or service shutdown.</summary>
    public async Task StopAllAsync()
    {
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            foreach (var workload in _workloads.Values.ToArray())
            {
                try { await StopAsync(workload, CancellationToken.None); }
                catch (Exception e) when (WorkloadJournal.Failed(e)) { MarkUnverified(workload); }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GuardianAgentResponse> HandleAsync(GuardianAgentRequest request, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            GuardianAgentResponse response = request.Command switch
            {
                "events-read-v1" when request.EventCursor is { Sequence: >= 0 } cursor => ReadEvents(cursor),
                "status" => new GuardianAgentResponse(true, string.Empty, new GuardianStatusDto(true, true, _definitionProblem ?? string.Empty, "0.1.0")),
                "audit" => await ReadAuditAsync(cancellationToken),
                _ when _definitionProblem is not null => new(false, _definitionProblem),
                // A stale snapshot cannot authorize export, launch or a destructive stop
                // as part of restart/delete. Explicit stop remains available.
                "definition" or "list" or "upsert" or "restore" or "restart" or "delete"
                    when !await DefinitionsCurrentAsync(cancellationToken) => new(false, "guardian.definitions_unavailable"),
                "list" => new GuardianAgentResponse(true, string.Empty, Workloads: _workloads.Values.Select(ToDto).ToArray()),
                "definition" => Definition(request.WorkloadId),
                "upsert" => await UpsertAsync(request.Definition, cancellationToken),
                "restore" => await UpsertAsync(request.Definition, cancellationToken, restoring: true),
                "delete" => await DeleteAsync(request.WorkloadId, cancellationToken),
                "start" => await ApplyAsync(request.WorkloadId, StartAsync, cancellationToken),
                "stop" => await ApplyAsync(request.WorkloadId, StopAsync, cancellationToken),
                "restart" => await RestartAsync(request.WorkloadId, cancellationToken),
                "logs" => Logs(request.WorkloadId),
                _ => new GuardianAgentResponse(false, "guardian.ipc_invalid_command"),
            };
            if (request.Command is "upsert" or "restore" or "delete" or "start" or "stop" or "restart")
                await WriteAuditAsync(request.Command, request.WorkloadId ?? request.Definition?.Id, response, cancellationToken);
            return response;
        }
        catch (Exception ex) when (WorkloadJournal.Failed(ex))
        {
            return new(false, "guardian.workload_ledger_unavailable");
        }
        finally { _gate.Release(); }
    }

    private async Task<GuardianAgentResponse> UpsertAsync(ProcessDefinitionDto? definition, CancellationToken cancellationToken,
        bool restoring = false)
    {
        if (definition?.Arguments == null || definition.Arguments.Any(a => a == null))
            return new GuardianAgentResponse(false, "guardian.validation_failed");
        if (restoring)
        {
            if (!Guid.TryParse(definition.Id, out var id) || id == Guid.Empty || definition.EnabledOnBoot ||
                !Path.IsPathFullyQualified(definition.ExecutablePath ?? string.Empty))
                return new(false, "guardian.validation_failed");
        }
        if (Guid.TryParse(definition.Id, out var candidate) &&
            _workloads.Keys.Any(key => (restoring || key != definition.Id) &&
                Guid.TryParse(key, out var existingId) && existingId == candidate))
            return new(false, "guardian.definition_conflict");
        if (_options.UserMode && !IsCurrentUnixAccount(definition.RunAs))
            return new GuardianAgentResponse(false, "guardian.cross_user_unavailable");
        if (!TryNormalizeExecutablePath(definition, out var normalizedDefinition, out var problem)
            || !ValidateDefinition(normalizedDefinition, out problem)
            || (problem = MissingResource(normalizedDefinition)) != null
            || restoring && normalizedDefinition.ExecutablePath != definition.ExecutablePath)
            return new GuardianAgentResponse(false, problem ?? "guardian.validation_failed");
        if (_workloads.TryGetValue(normalizedDefinition.Id, out var existing) && existing.Run != null)
            return new GuardianAgentResponse(false, "guardian.workload_running");
        var next = new ManagedWorkload(normalizedDefinition) { DesiredState = normalizedDefinition.EnabledOnBoot ? "Running" : "Stopped" };
        await PersistAsync(cancellationToken, _workloads.Values.Where(item => item.Definition.Id != normalizedDefinition.Id)
            .Select(item => item.Definition).Append(normalizedDefinition));
        _workloads[normalizedDefinition.Id] = next;
        return new GuardianAgentResponse(true, string.Empty, Definition: normalizedDefinition);
    }

    private async Task<GuardianAgentResponse> ApplyAsync(string? workloadId, Func<ManagedWorkload, CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(workloadId) || !_workloads.TryGetValue(workloadId, out var workload)) return new GuardianAgentResponse(false, "guardian.workload_not_found");
        await action(workload, cancellationToken);
        return string.IsNullOrEmpty(workload.LastProblemCode)
            ? new GuardianAgentResponse(true, string.Empty)
            : new GuardianAgentResponse(false, workload.LastProblemCode);
    }

    private async Task<GuardianAgentResponse> RestartAsync(string? workloadId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(workloadId) || !_workloads.TryGetValue(workloadId, out var workload)) return new GuardianAgentResponse(false, "guardian.workload_not_found");
        await StopAsync(workload, cancellationToken);
        if (workload.Run != null) return new(false, Unverified);
        await StartAsync(workload, cancellationToken);
        return string.IsNullOrEmpty(workload.LastProblemCode)
            ? new GuardianAgentResponse(true, string.Empty)
            : new GuardianAgentResponse(false, workload.LastProblemCode);
    }

    private GuardianAgentResponse Logs(string? workloadId)
    {
        if (string.IsNullOrWhiteSpace(workloadId) || !_workloads.TryGetValue(workloadId, out var workload)) return new GuardianAgentResponse(false, "guardian.workload_not_found");
        return new GuardianAgentResponse(true, string.Empty, Logs: workload.Run == null ? workload.Logs : _journal.Read(workload.Definition, includeLogs: true)?.Logs ?? []);
    }

    private GuardianAgentResponse Definition(string? workloadId)
    {
        if (string.IsNullOrWhiteSpace(workloadId) || !_workloads.TryGetValue(workloadId, out var workload))
            return new GuardianAgentResponse(false, "guardian.workload_not_found");
        return new GuardianAgentResponse(true, string.Empty, Definition: workload.Definition);
    }

    private async Task<GuardianAgentResponse> DeleteAsync(string? workloadId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(workloadId) || !_workloads.TryGetValue(workloadId, out var workload))
            return new GuardianAgentResponse(false, "guardian.workload_not_found");
        await StopAsync(workload, cancellationToken);
        if (workload.Run != null) return new(false, Unverified);
        await PersistAsync(cancellationToken, _workloads.Values.Where(item => item != workload).Select(item => item.Definition));
        _workloads.Remove(workloadId);
        return new GuardianAgentResponse(true, string.Empty);
    }

    private const string Unverified = "guardian.workload_unverified";

    private async Task StartAsync(ManagedWorkload workload, CancellationToken cancellationToken)
    {
        if (workload.Run != null)
        {
            Refresh(workload, _journal.Read(workload.Definition));
            if (workload.Run != null)
            {
                if (workload.ActualState == "Stopping") workload.LastProblemCode = "guardian.workload_running";
                return;
            }
        }
        if (!await DefinitionsCurrentAsync(cancellationToken))
        {
            workload.RestartAfter = null;
            workload.LastProblemCode = "guardian.definitions_unavailable";
            return;
        }
        workload.LastProblemCode = null;
        workload.RestartAfter = null;
        workload.DesiredState = "Running";
        workload.ActualState = "Starting";
        workload.ExitCode = null;
        if (!ValidateDefinition(workload.Definition, out var problem) ||
            (problem = MissingResource(workload.Definition)) != null ||
            CreateStartInfo(workload.Definition, out problem) is null)
        {
            workload.LastProblemCode = problem ?? "guardian.run_as_launch_failed";
            workload.ActualState = "Failed";
            return;
        }
        var ticket = _journal.Reserve(workload.Definition, workload.RestartCount);
        workload.Run = ticket.Run;
        try
        {
            await WorkloadHost.LaunchAsync(ticket, cancellationToken);
            await WaitForReportAsync(workload, Environment.TickCount64 + 2000, cancellationToken);
        }
        catch (Exception ex) when (WorkloadJournal.Failed(ex) || ex is InvalidOperationException)
        {
            MarkUnverified(workload);
            if (_journal.RequestStop(ticket.Run, ticket.Definition, ticket.Restarts))
            {
                workload.Run = null;
                workload.LastProblemCode = "guardian.run_as_launch_failed";
            }
        }
    }

    private async Task WaitForReportAsync(ManagedWorkload workload, long deadline, CancellationToken ct)
    {
        while (true)
        {
            var snapshot = _journal.Read(workload.Definition);
            if (snapshot?.Run != workload.Run || snapshot?.State is "running" or "finished" ||
                Environment.TickCount64 >= deadline)
            {
                Refresh(workload, snapshot);
                return;
            }
            await Task.Delay(60, ct);
        }
    }

    private static void MarkUnverified(ManagedWorkload workload)
    {
        workload.ProcessId = null;
        workload.ActualState = "Failed";
        workload.LastProblemCode = Unverified;
    }

    private void Refresh(ManagedWorkload workload, WorkloadJournal.Snapshot? snapshot)
    {
        if (snapshot == null || snapshot.Run != workload.Run || snapshot.State is not ("running" or "finished"))
        {
            MarkUnverified(workload);
            return;
        }
        workload.LastProblemCode = null;
        workload.RestartCount = snapshot.Restarts;
        if (snapshot.Stop) workload.DesiredState = "Stopped";
        if (snapshot.State == "running")
        {
            workload.ProcessId = snapshot.Pid;
            if (snapshot.Stop) workload.ActualState = "Stopping";
            else if (workload.ActualState != "Degraded") workload.ActualState = "Running";
            return;
        }

        workload.Logs = _journal.Read(workload.Definition, includeLogs: true)?.Logs ?? [];
        _journal.Release(snapshot.Run);
        workload.Run = null;
        workload.ProcessId = null;
        workload.ExitCode = snapshot.Exit;
        if (workload.DesiredState != "Running" || snapshot.Exit == 0)
            workload.ActualState = "Stopped";
        else if (snapshot.Pid == null)
        {
            workload.ActualState = "Failed";
            workload.LastProblemCode = "guardian.run_as_launch_failed";
        }
        else if (workload.RestartCount >= workload.Definition.MaxRestartAttempts)
        {
            workload.ActualState = "CrashLoop";
            ObserveHealth(workload, false);
        }
        else
        {
            workload.RestartCount++;
            workload.ActualState = "Backoff";
            workload.RestartAfter = DateTimeOffset.UtcNow.AddSeconds(Math.Min(30, workload.RestartCount));
        }
    }

    private async Task StopAsync(ManagedWorkload workload, CancellationToken cancellationToken)
    {
        workload.DesiredState = "Stopped";
        workload.RestartAfter = null;
        if (workload.Run is { } run)
        {
            if (!_journal.RequestStop(run, workload.Definition, workload.RestartCount))
            {
                var deadline = Environment.TickCount64 + workload.Definition.StopTimeoutSeconds * 1000L + 3000;
                do
                {
                    Refresh(workload, _journal.Read(workload.Definition));
                    if (workload.Run == null) break;
                    if (workload.LastProblemCode == Unverified || Environment.TickCount64 >= deadline)
                    {
                        MarkUnverified(workload);
                        return;
                    }
                    await Task.Delay(80, cancellationToken);
                } while (true);
            }
            workload.Run = null;
        }
        workload.ProcessId = null;
        workload.LastProblemCode = null;
        workload.ActualState = "Stopped";
    }

    /// <summary>
    /// Builds a shell-free launch command. Linux uses util-linux runuser, which performs the
    /// UID/GID and supplementary-group transition in the child only. Windows deliberately
    /// refuses cross-account launches until a non-interactive token broker is available;
    /// accepting a target password here would violate the Guardian credential boundary.
    /// </summary>
    internal static ProcessStartInfo? CreateStartInfo(ProcessDefinitionDto definition, out string? problem,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        problem = null;
        var runAs = definition.RunAs!;
        var currentUser = Environment.UserName;
        if (OperatingSystem.IsWindows())
        {
            // A service's environment username can describe the machine account.
            // Both the account name and the SID must identify the actual launch token.
            using var token = System.Security.Principal.WindowsIdentity.GetCurrent();
            var qualified = token.Name;
            var name = qualified[(qualified.LastIndexOf('\\') + 1)..];
            if (token.User is null || !string.Equals(token.User.Value, definition.RunAsIdentity, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(runAs, name, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(runAs, qualified, StringComparison.OrdinalIgnoreCase))
            {
                problem = "guardian.run_as_platform_not_supported";
                return null;
            }
        }

        if (OperatingSystem.IsLinux() && !string.Equals(runAs, currentUser, StringComparison.Ordinal))
        {
            if (!string.Equals(currentUser, "root", StringComparison.Ordinal))
            {
                problem = "guardian.run_as_permission_denied";
                return null;
            }
            var runUser = File.Exists("/usr/sbin/runuser") ? "/usr/sbin/runuser"
                : File.Exists("/usr/bin/runuser") ? "/usr/bin/runuser"
                : null;
            if (runUser is null)
            {
                problem = "guardian.run_as_launcher_unavailable";
                return null;
            }
            var start = CreateBaseStartInfo(runUser, definition.WorkingDirectory);
            start.ArgumentList.Add("--user");
            start.ArgumentList.Add(runAs);
            start.ArgumentList.Add("--");
            if (environment is { Count: > 0 })
            {
                // Apply variables after runuser has dropped privileges, never to the root launcher.
                if (!File.Exists("/usr/bin/env")) { problem = "guardian.script_launcher_unavailable"; return null; }
                start.ArgumentList.Add("/usr/bin/env");
                start.ArgumentList.Add("--");
                foreach (var (key, value) in environment) start.ArgumentList.Add($"{key}={value}");
            }
            start.ArgumentList.Add(definition.ExecutablePath);
            foreach (var argument in definition.Arguments) start.ArgumentList.Add(argument);
            return start;
        }

        var direct = CreateBaseStartInfo(definition.ExecutablePath, definition.WorkingDirectory);
        if (environment is not null)
            foreach (var (key, value) in environment) direct.Environment[key] = value;
        foreach (var argument in definition.Arguments) direct.ArgumentList.Add(argument);
        return direct;
    }

    private static bool IsCurrentUnixAccount(string? runAs) => OperatingSystem.IsLinux()
        && !string.IsNullOrWhiteSpace(runAs)
        && string.Equals(runAs.Trim(), Environment.UserName, StringComparison.Ordinal);

    internal static ProcessStartInfo CreateBaseStartInfo(string fileName, string workingDirectory)
    {
        var start = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var key in start.Environment.Keys.Where(k =>
            k.StartsWith("RELAXKONOS_GUARDIAN_", StringComparison.OrdinalIgnoreCase) ||
            k.StartsWith("GuardianAgent__", StringComparison.OrdinalIgnoreCase) ||
            k.StartsWith("Jwt__", StringComparison.OrdinalIgnoreCase) ||
            k.StartsWith("BusinessRecovery__", StringComparison.OrdinalIgnoreCase) ||
            k.StartsWith("Observability__", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        return start;
    }

    /// <summary>Runs independently of HTTP availability and only changes actual state from observed checks.</summary>
    public async Task RunHealthChecksAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                await _gate.WaitAsync(cancellationToken);
                try
                {
                    if (_definitionProblem != null) continue;
                    foreach (var workload in _workloads.Values)
                    {
                        try
                        {
                            if (workload.Run != null) Refresh(workload, _journal.Read(workload.Definition));
                            if (workload.RestartAfter <= DateTimeOffset.UtcNow)
                                await StartAsync(workload, cancellationToken);
                        }
                        catch (Exception e) when (WorkloadJournal.Failed(e)) { MarkUnverified(workload); }
                    }
                    foreach (var workload in _workloads.Values.Where(item => item.ProcessId != null && item.Definition.HealthCheck is not null && DateTimeOffset.UtcNow >= item.NextHealthCheckAt))
                    {
                        var check = workload.Definition.HealthCheck!;
                        workload.NextHealthCheckAt = DateTimeOffset.UtcNow.AddSeconds(check.IntervalSeconds);
                        var healthy = await CheckHealthAsync(check, cancellationToken);
                        workload.HealthStatus = healthy ? "Healthy" : "Unhealthy";
                        workload.HealthFailureCount = healthy ? 0 : workload.HealthFailureCount + 1;
                        if (healthy)
                        {
                            if (workload.ActualState == "Degraded") workload.ActualState = "Running";
                            ObserveHealth(workload, true);
                        }
                        else if (workload.HealthFailureCount >= check.FailureThreshold)
                        {
                            workload.ActualState = "Degraded";
                            ObserveHealth(workload, false);
                            await WriteAuditAsync("health_check", workload.Definition.Id, new GuardianAgentResponse(false, "guardian.health_check_failed"), cancellationToken);
                        }
                    }
                }
                finally { _gate.Release(); }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch { /* A failed probe must never terminate the Agent. */ }
        }
    }

    private static async Task<bool> CheckHealthAsync(GuardianHealthCheckDto check, CancellationToken cancellationToken)
    {
        if (check.Type.Equals("process", StringComparison.OrdinalIgnoreCase)) return true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(check.TimeoutSeconds));
        try
        {
            if (check.Type.Equals("http", StringComparison.OrdinalIgnoreCase))
            {
                using var client = new HttpClient();
                using var response = await client.GetAsync(check.Target!, timeout.Token);
                return response.IsSuccessStatusCode;
            }
            if (check.Type.Equals("tcp", StringComparison.OrdinalIgnoreCase))
            {
                var uri = new Uri(check.Target!);
                using var client = new TcpClient();
                await client.ConnectAsync(uri.Host, uri.Port, timeout.Token);
                return true;
            }
        }
        catch { /* The result is represented as an unhealthy workload state. */ }
        return false;
    }

    internal static string SanitizeLogLine(string line)
    {
        var bounded = line.Length <= 4096 ? line : line[..4096];
        return SensitiveValuePattern().Replace(bounded, "${key}=[REDACTED]");
    }

    [GeneratedRegex("(?<key>(?:password|passwd|token|secret|api[_-]?key)\\s*)=\\s*[^\\s,;]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveValuePattern();

    private static string? MissingResource(ProcessDefinitionDto definition) =>
        !File.Exists(definition.ExecutablePath) ? "guardian.validation_executable" :
        !Directory.Exists(definition.WorkingDirectory) ? "guardian.validation_working_directory" : null;

    private static bool ValidateDefinition(ProcessDefinitionDto definition, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(definition.RunAs)) { problem = "guardian.run_as_migration_required"; return false; }
        if (definition.RunAs.IndexOf('\0') >= 0 || definition.RunAs.StartsWith('-')) { problem = "guardian.run_as_invalid_account"; return false; }
        if (!ValidateStableRunAsIdentity(definition, out problem)) return false;
        if (string.IsNullOrWhiteSpace(definition.Id) || string.IsNullOrWhiteSpace(definition.Name) || !Path.IsPathFullyQualified(definition.ExecutablePath)) { problem = "guardian.validation_executable"; return false; }
        if (string.IsNullOrWhiteSpace(definition.WorkingDirectory) || definition.WorkingDirectory.Contains('\0') || !Path.IsPathFullyQualified(definition.WorkingDirectory)) { problem = "guardian.validation_working_directory"; return false; }
        var executableName = Path.GetFileNameWithoutExtension(definition.ExecutablePath);
        if (executableName.Equals("cmd", StringComparison.OrdinalIgnoreCase) || executableName.Equals("powershell", StringComparison.OrdinalIgnoreCase) || executableName is "sh" or "bash") { problem = "guardian.validation_shell_not_allowed"; return false; }
        if (definition.Arguments.Any(argument => argument.Contains('\0')) || definition.StopTimeoutSeconds is < 1 or > 300 || definition.MaxRestartAttempts is < 0 or > 100 || !ValidateHealthCheck(definition.HealthCheck)) { problem = "guardian.validation_failed"; return false; }
        return true;
    }

    /// <summary>
    /// Re-resolves the authorised account immediately before accepting and before launching a
    /// workload. A mutable account name alone is not an authority: Linux validates its NSS UID,
    /// while Windows accepts only the current process token's SID (cross-account Windows launch
    /// is intentionally unsupported until a token broker exists).
    /// </summary>
    internal static bool ValidateStableRunAsIdentity(ProcessDefinitionDto definition, out string? problem)
    {
        if (string.IsNullOrWhiteSpace(definition.RunAsIdentity))
        {
            problem = "guardian.run_as_identity_migration_required";
            return false;
        }

        if (OperatingSystem.IsLinux())
        {
            if (!uint.TryParse(definition.RunAsIdentity, out var expectedUid)
                || !TryGetLinuxUserId(definition.RunAs!, out var actualUid)
                || actualUid != expectedUid)
            {
                problem = "guardian.run_as_identity_mismatch";
                return false;
            }
            problem = null;
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            using var token = System.Security.Principal.WindowsIdentity.GetCurrent();
            var currentSid = token.User?.Value;
            if (!string.Equals(definition.RunAsIdentity, currentSid, StringComparison.OrdinalIgnoreCase))
            {
                problem = "guardian.run_as_identity_mismatch";
                return false;
            }
            problem = null;
            return true;
        }

        problem = "guardian.run_as_platform_not_supported";
        return false;
    }

    private static bool TryGetLinuxUserId(string username, out uint uid)
    {
        uid = 0;
        if (string.IsNullOrWhiteSpace(username) || username.IndexOf('\0') >= 0) return false;
        var buffer = Marshal.AllocHGlobal(65_536);
        try
        {
            if (getpwnam_r(username, out var entry, buffer, 65_536, out var result) != 0 || result == IntPtr.Zero)
                return false;
            uid = entry.Uid;
            return true;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Passwd
    {
        public IntPtr Name, Password;
        public uint Uid, Gid;
        public IntPtr Gecos, Home, Shell;
    }

    [DllImport("libc.so.6", CallingConvention = CallingConvention.Cdecl)]
    private static extern int getpwnam_r(string name, out Passwd entry, IntPtr buffer, nuint length, out IntPtr result);

    /// <summary>
    /// Converts a bare program name to the concrete executable selected from the Agent launch
    /// environment's PATH. The resulting absolute path is persisted, so later restarts neither
    /// depend on PATH ordering nor pick up a replacement with the same name. The Agent does not
    /// load an interactive shell or a user's profile; that would make service launches ambiguous.
    /// On Linux, runuser inherits this environment for the launched child.
    /// </summary>
    private static bool TryNormalizeExecutablePath(ProcessDefinitionDto definition, out ProcessDefinitionDto normalizedDefinition, out string? problem)
    {
        normalizedDefinition = definition;
        problem = null;
        var executable = definition.ExecutablePath;
        if (string.IsNullOrWhiteSpace(executable))
        {
            problem = "guardian.validation_executable";
            return false;
        }

        if (Path.IsPathFullyQualified(executable))
        {
            try
            {
                normalizedDefinition = definition with { ExecutablePath = Path.GetFullPath(executable) };
                return true;
            }
            catch (ArgumentException)
            {
                problem = "guardian.validation_executable";
                return false;
            }
            catch (NotSupportedException)
            {
                problem = "guardian.validation_executable";
                return false;
            }
        }

        if (executable.IndexOfAny(['/', '\\', '\0']) >= 0 || executable.StartsWith('-'))
        {
            problem = "guardian.validation_executable";
            return false;
        }

        if (!TryResolveFromPath(executable, out var resolvedPath))
        {
            problem = "guardian.validation_executable";
            return false;
        }

        normalizedDefinition = definition with { ExecutablePath = resolvedPath };
        return true;
    }

    private static bool TryResolveFromPath(string executableName, out string resolvedPath)
    {
        resolvedPath = string.Empty;
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path)) return false;

        var suffixes = GetExecutableSuffixes(executableName);
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // Relative and empty PATH entries make resolution depend on an incidental working
            // directory. Skip them so accepting a bare name remains deterministic.
            if (!Path.IsPathFullyQualified(directory)) continue;
            foreach (var suffix in suffixes)
            {
                try
                {
                    var candidate = Path.GetFullPath(Path.Combine(directory, executableName + suffix));
                    if (!File.Exists(candidate)) continue;
                    resolvedPath = candidate;
                    return true;
                }
                catch (ArgumentException)
                {
                    // A malformed PATH entry cannot be used to launch a workload.
                }
                catch (NotSupportedException)
                {
                    // A malformed PATH entry cannot be used to launch a workload.
                }
            }
        }
        return false;
    }

    private static IReadOnlyList<string> GetExecutableSuffixes(string executableName)
    {
        if (!OperatingSystem.IsWindows() || Path.HasExtension(executableName)) return [string.Empty];
        var configured = Environment.GetEnvironmentVariable("PATHEXT");
        var extensions = string.IsNullOrWhiteSpace(configured)
            ? [".COM", ".EXE", ".BAT", ".CMD"]
            : configured.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [string.Empty, .. extensions.Where(extension => extension.StartsWith('.'))];
    }

    private static bool ValidateHealthCheck(GuardianHealthCheckDto? check)
    {
        if (check is null) return true;
        if (string.IsNullOrWhiteSpace(check.Type) || check.IntervalSeconds is < 1 or > 3600 || check.TimeoutSeconds is < 1 or > 60 || check.FailureThreshold is < 1 or > 100) return false;
        if (check.Type.Equals("process", StringComparison.OrdinalIgnoreCase)) return string.IsNullOrWhiteSpace(check.Target);
        if (check.Type.Equals("http", StringComparison.OrdinalIgnoreCase))
            return Uri.TryCreate(check.Target, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0 && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        return check.Type.Equals("tcp", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(check.Target, UriKind.Absolute, out var tcpUri) && tcpUri.UserInfo.Length == 0 && tcpUri.Scheme == "tcp" && tcpUri.Port is > 0 and <= 65535;
    }

    // WorkloadJournal's retained-run check uses the same 16 MiB limit.
    private const int MaximumDefinitionBytes = 16 * 1024 * 1024;
    private sealed record DefinitionStamp((ulong Device, ulong Id) File, string Digest);
    private DefinitionStamp? _loadedDefinitions;

    private static async Task<(DefinitionStamp? Stamp, byte[] Bytes)> ReadDefinitionsAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) when (new FileInfo(path).LinkTarget == null) { return (null, []); }

        var identity = WorkloadJournal.JournalIdentity(path);
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var length = input.Length;
        if (WorkloadJournal.JournalIdentity(path, input.SafeFileHandle) != identity ||
            length is <= 0 or > MaximumDefinitionBytes) throw new InvalidDataException();
        var bytes = new byte[checked((int)length)];
        await input.ReadExactlyAsync(bytes, ct);
        if (input.ReadByte() != -1 || WorkloadJournal.JournalIdentity(path) != identity)
            throw new InvalidDataException();
        return (new(identity, Convert.ToHexString(SHA256.HashData(bytes))), bytes);
    }

    private async Task<bool> DefinitionsCurrentAsync(CancellationToken ct)
    {
        try { return (await ReadDefinitionsAsync(DefinitionsPath, ct)).Stamp == _loadedDefinitions; }
        catch (Exception ex) when (WorkloadJournal.Failed(ex)) { return false; }
    }

    private async Task PersistAsync(CancellationToken cancellationToken, IEnumerable<ProcessDefinitionDto>? snapshot = null)
    {
        Directory.CreateDirectory(_options.DataDirectory);
        var temp = DefinitionsPath + "." + Guid.NewGuid().ToString("N");
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot ?? _workloads.Values.Select(item => item.Definition),
                RelaxKonOsJsonOptions.Default);
            if (bytes.Length > MaximumDefinitionBytes) throw new InvalidDataException();
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(file.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                await file.WriteAsync(bytes, cancellationToken);
                file.Flush(flushToDisk: true);
            }
            var proposed = new DefinitionStamp(WorkloadJournal.JournalIdentity(temp), Convert.ToHexString(SHA256.HashData(bytes)));
            if ((await ReadDefinitionsAsync(DefinitionsPath, cancellationToken)).Stamp != _loadedDefinitions)
                throw new InvalidDataException();
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, DefinitionsPath, overwrite: _loadedDefinitions != null);
            // After publication the caller cannot cancel verification of the committed state.
            if ((await ReadDefinitionsAsync(DefinitionsPath, CancellationToken.None)).Stamp != proposed)
                throw new InvalidDataException();
            _loadedDefinitions = proposed;
        }
        finally { File.Delete(temp); }
    }

    private async Task WriteAuditAsync(string action, string? workloadId, GuardianAgentResponse response, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_options.DataDirectory);
        var runAs = workloadId is not null && _workloads.TryGetValue(workloadId, out var workload)
            ? workload.Definition.RunAs
            : null;
        var entry = new GuardianAuditEntryDto(DateTimeOffset.UtcNow, action, workloadId, response.Success ? "success" : "failed", response.ProblemCode, runAs);
        await File.AppendAllTextAsync(AuditPath, JsonSerializer.Serialize(entry, RelaxKonOsJsonOptions.Default) + Environment.NewLine, cancellationToken);
    }

    private async Task<GuardianAgentResponse> ReadAuditAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(AuditPath)) return new GuardianAgentResponse(true, string.Empty, Audits: []);
        var lines = await File.ReadAllLinesAsync(AuditPath, cancellationToken);
        var entries = lines.TakeLast(500).Select(line =>
        {
            try { return JsonSerializer.Deserialize<GuardianAuditEntryDto>(line, RelaxKonOsJsonOptions.Default); }
            catch (JsonException) { return null; }
        }).Where(entry => entry is not null).Select(entry => entry!).ToArray();
        return new GuardianAgentResponse(true, string.Empty, Audits: entries);
    }

    private static GuardianWorkloadDto ToDto(ManagedWorkload workload) => new(
        workload.Definition.Id,
        workload.Definition.Name,
        workload.DesiredState,
        workload.ActualState,
        workload.ProcessId,
        workload.RestartCount,
        workload.HealthStatus,
        workload.HealthFailureCount,
        workload.Definition.ExecutablePath,
        workload.Definition.WorkingDirectory,
        workload.Definition.EnabledOnBoot,
        workload.Definition.RunAs,
        workload.ExitCode,
        workload.LastProblemCode);

    private sealed class ManagedWorkload(ProcessDefinitionDto definition)
    {
        public ProcessDefinitionDto Definition { get; } = definition;
        public int? ProcessId { get; set; }
        public string DesiredState { get; set; } = "Stopped";
        public string ActualState { get; set; } = "Stopped";
        public int? ExitCode { get; set; }
        public string? Run { get; set; }
        public DateTimeOffset? RestartAfter { get; set; }
        public int RestartCount { get; set; }
        public bool? ReportedHealthy { get; set; }
        public string HealthStatus { get; set; } = definition.HealthCheck is null ? "NotConfigured" : "Unknown";
        public int HealthFailureCount { get; set; }
        public DateTimeOffset NextHealthCheckAt { get; set; } = DateTimeOffset.UtcNow;
        public string? LastProblemCode { get; set; }
        public GuardianLogEntryDto[] Logs { get; set; } = [];
    }
}
