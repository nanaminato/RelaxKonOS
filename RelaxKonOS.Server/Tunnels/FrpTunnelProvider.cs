using RelaxKonOS.ServerModule.Tunnels;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.Runtimes;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.ServerModule.Tunnels.Contracts;

namespace RelaxKonOS.Server.Tunnels;

/// <summary>Applies validated desired state to isolated frpc child processes. It never downloads FRP or forwards traffic.</summary>
public sealed partial class FrpTunnelProvider(IServiceScopeFactory scopes, IHostEnvironment environment, IRuntimeManager runtimes,
    ManagedRuntimeOperations windowsRuntime, Func<ITunnelExecution> execution,
    Microsoft.Extensions.Options.IOptions<FrpRuntimeOptions> runtimeOptions) : ITunnelProvider, IHostedService
{
    private readonly FrpcChildTrust _childTrust = new(runtimeOptions.Value);
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _profileLocks = new();
    private readonly ConcurrentDictionary<Guid, ManagedProcess> _processes = new();
    private readonly ConcurrentDictionary<Guid, RuntimeSnapshot> _states = new();
    private readonly ConcurrentDictionary<Guid, string> _applied = new();
    private readonly ConcurrentDictionary<Guid, ConcurrentQueue<TunnelLogEntryDto>> _logs = new();
    private readonly string _configurationRoot = Path.Combine(environment.ContentRootPath, "data", "tunnels", "frp");
    public string ProviderId => "frp";

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // Stop only child handles owned by this Server. Windows managed processes belong
        // to Helper, whose shutdown handles them independently. Never replay old PIDs.
        foreach (var profileId in _processes.Keys.ToArray())
        {
            var gate = _profileLocks.GetOrAdd(profileId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try { await StopCoreAsync(profileId); }
            finally { gate.Release(); }
        }
    }

    public Task<TunnelRuntimeDto> GetStatusAsync(CancellationToken ct) => runtimes.GetManagedFrpcStatusAsync(ct);
    public async Task<IReadOnlyList<TunnelDefinitionDto>> ListAsync(string userId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>();
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            foreach (var id in await db.TunnelServerProfiles.AsNoTracking().Where(x => x.UserId == userId && x.RuntimeMode == TunnelRuntimeMode.Managed).Select(x => x.Id).ToListAsync(ct))
            {
                var result = await windowsRuntime.ExecuteAsync(new ManagedRuntimeRequest(ManagedRuntime.Frpc, ManagedRuntimeAction.Status, ProfileId: id), ct);
                var snapshot = result.ComponentProcess;
                if (snapshot?.AppliedIdentity is { } proof) _applied[id] = proof; else _applied.TryRemove(id, out _);
                _states[id] = !result.Success ? new RuntimeSnapshot(TunnelConnectionState.RuntimeUnavailable, ManagedRuntimeOperations.Problem(result))
                    : snapshot?.Login == FrpcLoginState.AuthenticationFailed ? new RuntimeSnapshot(TunnelConnectionState.Disconnected, "tunnel.authentication_failed")
                    : snapshot?.Login == FrpcLoginState.ConnectionFailed ? new RuntimeSnapshot(TunnelConnectionState.Disconnected, "tunnel.connection_failed")
                    : snapshot?.Login == FrpcLoginState.Connected ? new RuntimeSnapshot(TunnelConnectionState.Connected, "")
                    : snapshot?.Running == true ? new RuntimeSnapshot(TunnelConnectionState.Starting, "") : new RuntimeSnapshot(TunnelConnectionState.SavedNotApplied, "");
            }
        }
        var profiles = await db.TunnelServerProfiles.AsNoTracking().Where(x => x.UserId == userId).ToDictionaryAsync(x => x.Id, ct);
        var definitions = await db.TunnelDefinitions.AsNoTracking().Where(x => x.UserId == userId).OrderBy(x => x.Name).ToListAsync(ct);
        var tokens = await db.TunnelSecrets.AsNoTracking().Where(x => profiles.Keys.Contains(x.ServerProfileId) && x.Purpose == "token").ToDictionaryAsync(x => x.ServerProfileId, x => x.ProtectedValue, ct);
        var desired = profiles.ToDictionary(x => x.Key, x => FrpcAppliedState.Fingerprint(x.Value, definitions.Where(item => item.ServerProfileId == x.Key), tokens.GetValueOrDefault(x.Key)));
        return definitions.Select(x =>
        {
            var runtime = _states.GetValueOrDefault(x.ServerProfileId);
            var projected = FrpcAppliedState.Project(runtime?.State ?? TunnelConnectionState.SavedNotApplied,
                _applied.GetValueOrDefault(x.ServerProfileId), desired.GetValueOrDefault(x.ServerProfileId) ?? "", x.Enabled);
            return ToDto(x) with { State = projected, ProblemCode = projected == TunnelConnectionState.Unknown ? "tunnel.applied_revision_unknown"
                : projected == TunnelConnectionState.SavedNotApplied && runtime?.State is TunnelConnectionState.Starting or TunnelConnectionState.Connected ? "tunnel.definition_not_applied" : runtime?.ProblemCode ?? "" };
        }).ToArray();
    }

    public async Task<TunnelOperationResultDto> ApplyAsync(Guid profileId, string userId, Func<TunnelRuntimeMode, Task<bool>> authorize, CancellationToken ct)
    {
        var gate = _profileLocks.GetOrAdd(profileId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>();
            var secrets = scope.ServiceProvider.GetRequiredService<DataProtectionSecretStore>();
            // One SQLite statement per snapshot, including the secret and every definition.
            var desired = db.TunnelServerProfiles.AsNoTracking().AsSingleQuery()
                .Where(p => p.Id == profileId && p.UserId == userId)
                .Select(p => new
                {
                    Profile = p,
                    Definitions = db.TunnelDefinitions.Where(d => d.ServerProfileId == p.Id && d.UserId == userId).ToList(),
                    Ciphertext = db.TunnelSecrets.Where(t => t.ServerProfileId == p.Id && t.Purpose == "token")
                        .Select(t => t.ProtectedValue).SingleOrDefault()
                });
            var snapshot = await desired.SingleOrDefaultAsync(ct);
            if (snapshot == null) return new TunnelOperationResultDto(false, TunnelConnectionState.Unknown, "tunnel.profile_not_found");
            var profile = snapshot.Profile;
            if (!await authorize(profile.RuntimeMode)) throw new TunnelAccessDeniedException();
            var definitions = snapshot.Definitions;
            var protectedToken = snapshot.Ciphertext;
            var appliedIdentity = FrpcAppliedState.Fingerprint(profile, definitions, protectedToken);
            // Use the same ciphertext for the Helper payload and the applied identity.
            string? Token() => profile.AuthKind == TunnelAuthKind.Token && protectedToken != null
                ? secrets.UnprotectSnapshot(protectedToken) : null;

            async Task CheckDispatchAsync()
            {
                if (!await authorize(profile.RuntimeMode)) throw new TunnelAccessDeniedException();
                var current = await desired.SingleOrDefaultAsync(ct);
                if (current == null || current.Profile.RuntimeMode != profile.RuntimeMode ||
                    FrpcAppliedState.Fingerprint(current.Profile, current.Definitions, current.Ciphertext) != appliedIdentity)
                    throw new TunnelRevisionConflictException();
                ct.ThrowIfCancellationRequested();
            }
            if ((OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) && profile.RuntimeMode == TunnelRuntimeMode.Managed)
            {
                var runtime = await runtimes.GetManagedFrpcStatusAsync(ct);
                if (runtime.State != TunnelRuntimeState.Available) return await CompleteAsync(db, profileId, userId, new TunnelOperationResultDto(false, TunnelConnectionState.RuntimeUnavailable, "tunnel.managed_runtime_not_installed"), ct);
                await CheckDispatchAsync();
                var helperConfiguration = new FrpcServiceConfiguration(profile.Host, profile.Port, profile.TlsMode, Token(),
                    definitions.Where(x => x.Enabled).Select(x => new FrpServiceProxy(x.Name, x.Protocol, x.LocalHost, x.LocalPort,
                        x.RemotePort, x.Domain, x.Encryption, x.Compression)).ToArray());
                var result = await windowsRuntime.ExecuteAsync(new ManagedRuntimeRequest(ManagedRuntime.Frpc, ManagedRuntimeAction.Start,
                    runtime.Version, profileId, Client: helperConfiguration, AppliedIdentity: appliedIdentity), CancellationToken.None);
                var state = result.ComponentProcess?.Login == FrpcLoginState.Connected ? TunnelConnectionState.Connected : TunnelConnectionState.Starting;
                if (result.Success) _applied[profileId] = appliedIdentity;
                return await CompleteAsync(db, profileId, userId, result.Success ? new TunnelOperationResultDto(true, state)
                    : new TunnelOperationResultDto(false, TunnelConnectionState.RuntimeUnavailable, ManagedRuntimeOperations.Problem(result)), CancellationToken.None);
            }
            var executable = await ResolveExecutableAsync(profile, ct);
            if (executable is null) return await CompleteAsync(db, profileId, userId, new TunnelOperationResultDto(false, TunnelConnectionState.RuntimeUnavailable, profile.RuntimeMode == TunnelRuntimeMode.Managed ? "tunnel.managed_runtime_not_installed" : "tunnel.external_invalid"), ct);
            var folder = Path.Combine(_configurationRoot, profile.Id.ToString("N")); Directory.CreateDirectory(folder); SetPrivateDirectory(folder);
            var configuration = Path.Combine(folder, "frpc.toml"); var temporary = Path.Combine(folder, $".frpc.{Guid.NewGuid():N}.tmp"); var backup = Path.Combine(folder, $".frpc.{Guid.NewGuid():N}.previous.toml");
            var dto = new TunnelServerProfileDto(profile.Id, profile.Name, profile.Host, profile.Port, profile.AuthKind,
                protectedToken != null, profile.TlsMode, profile.RuntimeMode, profile.ExternalExecutablePath, profile.Revision, profile.CreatedAt, profile.UpdatedAt);
            var replaced = false;
            try
            {
                await CheckDispatchAsync();
                await File.WriteAllTextAsync(temporary, execution().GenerateConfiguration(dto, definitions.Select(ToDto), Token()), ct);
                SetPrivateFile(temporary);
                if (!await authorize(profile.RuntimeMode)) throw new TunnelAccessDeniedException();
                if (!await VerifyAsync(executable, temporary, ct))
                {
                    ct.ThrowIfCancellationRequested();
                    return await CompleteAsync(db, profileId, userId,
                        new TunnelOperationResultDto(false, TunnelConnectionState.SavedNotApplied, "tunnel.config_verify_failed"), ct);
                }
                await CheckDispatchAsync();
                if (File.Exists(configuration)) { File.Copy(configuration, backup, overwrite: true); SetPrivateFile(backup); }
                File.Move(temporary, configuration, overwrite: true);
                replaced = true;
                SetPrivateFile(configuration);
                await StopCoreAsync(profileId);
                // Mark the previous process as no longer connected before starting its
                // replacement.  The new process can report a successful login before
                // the 200 ms startup check below completes.
                _states[profileId] = new RuntimeSnapshot(TunnelConnectionState.Starting, "");
                var started = await StartChildAsync(profileId, executable, configuration, profile.RuntimeMode == TunnelRuntimeMode.Managed, CancellationToken.None);
                _processes[profileId] = started;
                await Task.Delay(200, CancellationToken.None);
                if (started.Process.HasExited) throw new InvalidOperationException();
                _applied[profileId] = appliedIdentity;
                // Audit or cleanup failure must not roll back a running replacement.
                replaced = false;
                return await CompleteAsync(db, profileId, userId, new TunnelOperationResultDto(true, TunnelConnectionState.Starting), CancellationToken.None);
            }
            catch when (replaced)
            {
                await StopCoreAsync(profileId);
                if (!File.Exists(backup)) File.Delete(configuration);
                else
                {
                    File.Move(backup, configuration, overwrite: true);
                    try
                    {
                        var restored = await StartChildAsync(profileId, executable, configuration, profile.RuntimeMode == TunnelRuntimeMode.Managed, CancellationToken.None);
                        _processes[profileId] = restored;
                        await Task.Delay(200, CancellationToken.None);
                        if (!restored.Process.HasExited) AppendLog(profileId, "information", "Previous verified configuration was restored after apply failure.");
                    }
                    catch { AppendLog(profileId, "error", "Previous configuration could not be restarted after apply failure."); }
                }
                return await CompleteAsync(db, profileId, userId, new TunnelOperationResultDto(false, TunnelConnectionState.SavedNotApplied, "tunnel.runtime_start_failed"), CancellationToken.None);
            }
            finally
            {
                File.Delete(temporary);
                if (!replaced) File.Delete(backup);
            }
        }
        catch (SecretValidationException ex) { _states[profileId] = new RuntimeSnapshot(TunnelConnectionState.SavedNotApplied, ex.ProblemCode); return new TunnelOperationResultDto(false, TunnelConnectionState.SavedNotApplied, ex.ProblemCode); }
        finally { gate.Release(); }
    }

    public async Task<TunnelOperationResultDto> StopAsync(Guid profileId, string userId, Func<TunnelRuntimeMode, Task<bool>> authorize, CancellationToken ct)
    {
        var gate = _profileLocks.GetOrAdd(profileId, _ => new SemaphoreSlim(1, 1)); await gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>();
            var profile = await db.TunnelServerProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == profileId && x.UserId == userId, ct);
            if (profile is null) return new TunnelOperationResultDto(false, TunnelConnectionState.Unknown, "tunnel.profile_not_found");
            if (!await authorize(profile.RuntimeMode)) throw new TunnelAccessDeniedException();
            if (!await db.TunnelServerProfiles.AnyAsync(p => p.Id == profileId && p.UserId == userId &&
                p.RuntimeMode == profile.RuntimeMode && p.Revision == profile.Revision, ct))
                throw new TunnelRevisionConflictException();
            ct.ThrowIfCancellationRequested();
            if ((OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) && profile.RuntimeMode == TunnelRuntimeMode.Managed)
            {
                var result = await windowsRuntime.ExecuteAsync(new ManagedRuntimeRequest(ManagedRuntime.Frpc, ManagedRuntimeAction.Stop, ProfileId: profileId), CancellationToken.None);
                if (result.Success) _states[profileId] = new RuntimeSnapshot(TunnelConnectionState.Disconnected, "");
                return await CompleteAsync(db, profileId, userId, new TunnelOperationResultDto(result.Success,
                    result.Success ? TunnelConnectionState.Disconnected : TunnelConnectionState.RuntimeUnavailable,
                    result.Success ? "" : ManagedRuntimeOperations.Problem(result)), CancellationToken.None, stopping: true);
            }
            await StopCoreAsync(profileId); return await CompleteAsync(db, profileId, userId, new TunnelOperationResultDto(true, TunnelConnectionState.Disconnected), CancellationToken.None, stopping: true);
        }
        finally { gate.Release(); }
    }

    /// <summary>Stops all host-local child processes before their managed runtime is removed.</summary>
    public async Task StopManagedProcessesAsync(CancellationToken ct)
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>();
            foreach (var id in await db.TunnelServerProfiles.AsNoTracking().Where(x => x.RuntimeMode == TunnelRuntimeMode.Managed).Select(x => x.Id).ToListAsync(ct))
            {
                var result = await windowsRuntime.ExecuteAsync(new ManagedRuntimeRequest(ManagedRuntime.Frpc, ManagedRuntimeAction.Stop, ProfileId: id), ct);
                if (!result.Success) throw new RuntimeInstallException(ManagedRuntimeOperations.Problem(result));
                _states[id] = new RuntimeSnapshot(TunnelConnectionState.Disconnected, "");
            }
        }
        foreach (var profileId in _processes.Where(x => x.Value.IsManaged).Select(x => x.Key).ToArray())
        {
            var gate = _profileLocks.GetOrAdd(profileId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct);
            try
            {
                await StopCoreAsync(profileId);
                _states[profileId] = new RuntimeSnapshot(TunnelConnectionState.Disconnected, "");
            }
            finally { gate.Release(); }
        }
    }

    public async Task<IReadOnlyList<TunnelLogEntryDto>?> GetLogsAsync(Guid profileId, string userId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>();
        if (!await db.TunnelServerProfiles.AsNoTracking().AnyAsync(x => x.Id == profileId && x.UserId == userId, ct)) return null;
        if ((OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) && await db.TunnelServerProfiles.AsNoTracking().AnyAsync(x => x.Id == profileId && x.RuntimeMode == TunnelRuntimeMode.Managed, ct))
        {
            var result = await windowsRuntime.ExecuteAsync(new ManagedRuntimeRequest(ManagedRuntime.Frpc, ManagedRuntimeAction.Status, ProfileId: profileId), ct);
            return result.Success ? result.ComponentProcess?.Logs ?? [] : [new TunnelLogEntryDto(DateTimeOffset.UtcNow, "error", ManagedRuntimeOperations.Problem(result))];
        }
        return _logs.TryGetValue(profileId, out var records) ? records.ToArray() : [];
    }

    private async Task<string?> ResolveExecutableAsync(RelaxKonOS.Server.Domain.TunnelServerProfile profile, CancellationToken ct)
    {
        if (profile.RuntimeMode == TunnelRuntimeMode.Managed)
        {
            var managedStatus = await runtimes.GetManagedFrpcStatusAsync(ct); return managedStatus.State == TunnelRuntimeState.Available ? managedStatus.ExecutablePath : null;
        }
        var externalStatus = await runtimes.DetectExternalFrpcAsync(profile.ExternalExecutablePath!, ct); return externalStatus.State == TunnelRuntimeState.Available ? externalStatus.ExecutablePath : null;
    }
    private static async Task<bool> VerifyAsync(string executable, string config, CancellationToken ct)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true } };
        process.StartInfo.ArgumentList.Add("verify"); process.StartInfo.ArgumentList.Add("-c"); process.StartInfo.ArgumentList.Add(config);
        try
        {
            process.Start(); using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await Task.WhenAll(output, error, process.WaitForExitAsync(timeout.Token));
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
            catch (InvalidOperationException) { }
            ct.ThrowIfCancellationRequested();
            return false;
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
    private async Task<ManagedProcess> StartChildAsync(Guid profileId, string executable, string config, bool isManaged, CancellationToken ct)
    {
        var process = new Process { StartInfo = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true }, EnableRaisingEvents = true };
        process.StartInfo.ArgumentList.Add("-c"); process.StartInfo.ArgumentList.Add(config);
        bool IsCurrent() => _processes.TryGetValue(profileId, out var current) && ReferenceEquals(current.Process, process);
        process.OutputDataReceived += (_, eventArgs) => { if (IsCurrent()) AppendLog(profileId, "information", eventArgs.Data); };
        process.ErrorDataReceived += (_, eventArgs) => { if (IsCurrent()) AppendLog(profileId, "error", eventArgs.Data); };
        process.Exited += (_, _) => { if (IsCurrent()) _states[profileId] = new RuntimeSnapshot(TunnelConnectionState.Disconnected, "tunnel.runtime_exited"); };
        try { await _childTrust.StartAsync(process, ct); }
        catch
        {
            // StartVerified may reject the image after the OS has created the process.
            try
            {
                if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            }
            catch (InvalidOperationException) { }
            finally { process.Dispose(); }
            throw;
        }
        var managed = new ManagedProcess(process, process.Id, process.StartTime.ToUniversalTime(), isManaged);
        _processes[profileId] = managed;
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        return managed;
    }
    private async Task StopCoreAsync(Guid profileId)
    {
        if (!_processes.TryRemove(profileId, out var managed)) return;
        try
        {
            if (!managed.Process.HasExited && managed.Process.Id == managed.ProcessId && managed.Process.StartTime.ToUniversalTime() == managed.StartedAt)
            {
                managed.Process.Kill(entireProcessTree: true); await managed.Process.WaitForExitAsync();
            }
        }
        catch (InvalidOperationException) { }
        finally { managed.Process.Dispose(); }
    }
    private static TunnelDefinitionDto ToDto(RelaxKonOS.Server.Domain.TunnelDefinition x) => new(x.Id, x.ServerProfileId, x.Name, x.ProviderId, x.Protocol, x.LocalHost, x.LocalPort, x.RemotePort, x.Domain, x.Enabled, x.Encryption, x.Compression, x.Revision, x.CreatedAt, x.UpdatedAt);
    private async Task<TunnelOperationResultDto> CompleteAsync(RelaxKonOsDbContext db, Guid profileId, string userId, TunnelOperationResultDto result, CancellationToken ct, bool stopping = false)
    {
        var snapshot = new RuntimeSnapshot(result.State, result.ProblemCode);
        _states.AddOrUpdate(
            profileId,
            snapshot,
            (_, current) => result.State == TunnelConnectionState.Starting && current.State == TunnelConnectionState.Connected
                ? current
                : snapshot);
        using var auditScope = scopes.CreateScope();
        var action = stopping ? "profile.stop" : "profile.apply";
        await auditScope.ServiceProvider.GetRequiredService<ITunnelAudit>().RecordAsync(userId, result.Succeeded ? action : action + "_failed", profileId, result.Succeeded ? "succeeded" : "failed", result.ProblemCode, ct);
        return result;
    }
    private void AppendLog(Guid profileId, string level, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        if (raw.Contains("login to server success", StringComparison.OrdinalIgnoreCase))
            _states[profileId] = new RuntimeSnapshot(TunnelConnectionState.Connected, "");
        else if (raw.Contains("login to server failed", StringComparison.OrdinalIgnoreCase)
                 || raw.Contains("authentication failed", StringComparison.OrdinalIgnoreCase))
            _states[profileId] = new RuntimeSnapshot(TunnelConnectionState.Disconnected, "tunnel.authentication_failed");
        var message = Regex.Replace(raw, "(?i)(token|secret|password)\\s*[:=]\\s*[^\\s,]+", "$1=<redacted>");
        message = message.Replace('\r', ' ').Replace('\n', ' ').Trim(); if (message.Length > 1024) message = message[..1024];
        var queue = _logs.GetOrAdd(profileId, _ => new ConcurrentQueue<TunnelLogEntryDto>()); queue.Enqueue(new TunnelLogEntryDto(DateTimeOffset.UtcNow, level, message)); while (queue.Count > 200) queue.TryDequeue(out _);
    }
    private static void SetPrivateDirectory(string path) { if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    private static void SetPrivateFile(string path) { if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
    private sealed record ManagedProcess(Process Process, int ProcessId, DateTime StartedAt, bool IsManaged)
    {
        internal Guid Generation { get; } = Guid.NewGuid();
    }
    private sealed record RuntimeSnapshot(TunnelConnectionState State, string ProblemCode);
}
