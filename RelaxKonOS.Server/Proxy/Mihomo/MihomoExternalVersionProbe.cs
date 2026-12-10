using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.ServerModule.Terminal;

namespace RelaxKonOS.Server.Proxy.Mihomo;

/// <summary>Retains the original worker and dispatch fence until native exit and both pipes are confirmed.</summary>
internal sealed class MihomoExternalVersionProbe(IProxyPlatformPaths paths, IServerModeResolver mode, IPrivilegedOperationTransport helper) : IAsyncDisposable
{
    private sealed record Dispatch(Guid OperationId, int? WorkerPid = null, DateTimeOffset? WorkerStartedAt = null,
        MihomoProbeHostIdentity? Host = null);

    private static readonly SemaphoreSlim Admission = new(1, 1);
    private readonly string _marker = Marker(paths);
    private readonly Guid _operationId = Guid.NewGuid();
    private Process? _worker;
    private SafeFileHandle? _job;
    private Task? _drain;
    private bool _ownsMarker;
    private bool UsesHost => OperatingSystem.IsLinux() && mode.Mode == ServerMode.System;

    internal async Task<ProxyRuntimeDto> DetectAsync(string engineId, string executable, CancellationToken ct)
    {
        if (engineId != MihomoEngine.Id)
            return new ProxyRuntimeDto(engineId, ProxyRuntimeMode.None, ProxyRuntimeState.Failed, null, null, false, false, ProxyProblemCodes.NotSupported);
        if (!MihomoVersionWorker.TryResolveExternalExecutable(executable, out var path)) return Invalid();
        ct.ThrowIfCancellationRequested();
        if (!await Admission.WaitAsync(0, ct)) return Invalid(ProxyProblemCodes.RecoveryRequired);
        try
        {
            if (!TryReserve())
            {
                if (UsesHost) await ReconcileAsync(ct);
                return Invalid(ProxyProblemCodes.RecoveryRequired);
            }
            var (version, startReplyLost) = UsesHost ? await ProbeHostedAsync(path, ct) : (await ProbeAsync(path, ct), false);
            ct.ThrowIfCancellationRequested();
            if (startReplyLost) return Invalid(ProxyProblemCodes.RecoveryRequired);
            return string.IsNullOrEmpty(version) ? Invalid()
                : new ProxyRuntimeDto(MihomoEngine.Id, ProxyRuntimeMode.External, ProxyRuntimeState.Stopped, version, null, false, true);
        }
        finally { Admission.Release(); }
    }

    private async Task<(string? Version, bool StartReplyLost)> ProbeHostedAsync(string executable, CancellationToken ct)
    {
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(MihomoVersionWorker.HostEndpoint(_operationId));
        listener.Listen(1);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(7));
        var started = await helper.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.MihomoProbeHostStart, OperationId: _operationId), budget.Token);
        if (!started.Success || started.MihomoProbeHost is not { } original || original.OperationId != _operationId
            || original.Pid <= 1 || original.BootId == Guid.Empty || original.InvocationId == Guid.Empty || original.StartTicks == 0)
        {
            // Closing the listener allows the original worker to exit without receiving an executable.
            listener.Dispose();
            await FinishHostedAsync(original: null);
            return (null, true);
        }
        PersistDispatch(new Dispatch(_operationId, original.Pid, Host: original));

        using var socket = await listener.AcceptAsync(budget.Token);
        var peer = MihomoVersionWorker.HostPeer(socket);
        if (peer.Pid != original.Pid || peer.Uid != mode.Describe().ExecutionIdentity.Uid
            || MihomoVersionWorker.ReadStartTicks(original.Pid) != original.StartTicks)
            throw new IOException("The fixed external probe connection did not match its original worker.");
        using var stream = new NetworkStream(socket);
        using var input = new StreamReader(stream, leaveOpen: true);
        await using var output = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        var response = input.ReadToEndAsync();
        var cancelled = false;
        try
        {
            var request = JsonSerializer.Serialize(new MihomoVersionWorker.Request(_operationId, executable));
            await output.WriteLineAsync(request.AsMemory(), budget.Token);
            await response.WaitAsync(budget.Token);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        {
            cancelled = true;
            socket.Shutdown(SocketShutdown.Send);
        }
        await response.WaitAsync(TimeSpan.FromSeconds(12));
        var version = cancelled ? null : ReadWorkerVersion(await response);
        await FinishHostedAsync(original);
        return (version, false);
    }

    private async Task FinishHostedAsync(MihomoProbeHostIdentity? original)
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        for (var attempt = 0; attempt < 30; attempt++)
        {
            if (await TryCloseHostedAsync(_operationId, original, cleanup.Token)) return;
            await Task.Delay(75, cleanup.Token);
        }
        throw new IOException("The fixed external probe exit and unit cleanup remain unverified.");
    }

    private async Task ReconcileAsync(CancellationToken ct)
    {
        try
        {
            using var input = File.OpenRead(_marker);
            var dispatch = input.Length <= 1024 ? JsonSerializer.Deserialize<Dispatch>(input) : null;
            if (dispatch is null || dispatch.OperationId == Guid.Empty) return;
            if (dispatch.Host is { } original)
            {
                if (original.OperationId == dispatch.OperationId) await TryCloseHostedAsync(dispatch.OperationId, original, ct);
                return;
            }
            if (dispatch.WorkerPid is not null || dispatch.WorkerStartedAt is not null) return;
            await TryCloseHostedAsync(dispatch.OperationId, original: null, ct);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private async Task<bool> TryCloseHostedAsync(Guid id, MihomoProbeHostIdentity? original, CancellationToken ct)
    {
        var kind = original is null ? PrivilegedOperationKind.MihomoProbeHostConfirmUndispatched : PrivilegedOperationKind.MihomoProbeHostComplete;
        var result = await helper.ExecuteAsync(new PrivilegedOperationRequest(kind, OperationId: id), ct);
        if (!result.Success || result.MihomoProbeExit is not { } exit || exit.OperationId != id
            || exit.BootId == Guid.Empty || exit.InvocationId == Guid.Empty || exit.Pid <= 1 || exit.StartTicks == 0
            || (original is not null && (exit.BootId != original.BootId || exit.InvocationId != original.InvocationId
                || exit.Pid != original.Pid || exit.StartTicks != original.StartTicks))) return false;
        if (original is null) File.Delete(_marker + ".dispatch");
        ClearMarker();
        return true;
    }

    private async Task<string?> ProbeAsync(string executable, CancellationToken ct)
    {
        var host = Environment.ProcessPath ?? throw new IOException("The Server executable path is unavailable.");
        var start = new ProcessStartInfo(host)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        TrustedProcessEnvironment.Apply(start);
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(MihomoVersionWorker).Assembly.Location);
        start.ArgumentList.Add("mihomo-version-worker");
        if (OperatingSystem.IsWindows()) _job = WindowsProcessTreeJob.Create();
        var candidate = new Process { StartInfo = start };
        try
        {
            if (!candidate.Start()) { candidate.Dispose(); ClearMarker(); return null; }
        }
        catch (Win32Exception) { candidate.Dispose(); ClearMarker(); return null; }
        _worker = candidate;
        return await DrainWorkerAsync(candidate, executable, ct);
    }

    private async Task<string?> DrainWorkerAsync(Process process, string executable, CancellationToken ct)
    {
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        _drain = Task.WhenAll(process.WaitForExitAsync(), output, errors);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(5));
        var cancelled = false;
        try
        {
            if (OperatingSystem.IsWindows()) WindowsProcessTreeJob.Attach(_job!, process);
            PersistDispatch(new Dispatch(_operationId, process.Id, process.StartTime.ToUniversalTime()));
            var request = new MihomoVersionWorker.Request(_operationId, executable);
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), budget.Token);
            await process.StandardInput.FlushAsync(budget.Token);
            await _drain.WaitAsync(budget.Token);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested) { cancelled = true; }
        finally { process.StandardInput.Close(); }

        if (OperatingSystem.IsWindows())
            await WindowsProcessTreeJob.ConfirmExitAsync(_job!, CancellationToken.None);
        await _drain.WaitAsync(TimeSpan.FromSeconds(12));
        if (!OperatingSystem.IsWindows() && process.ExitCode is not (0 or MihomoVersionWorker.NoDispatch))
            throw new IOException("The external Mihomo worker did not confirm process tree cleanup.");
        var version = cancelled || process.ExitCode != 0 ? null : ReadWorkerVersion(await output);
        ClearMarker();
        return version;
    }

    private string? ReadWorkerVersion(string output)
    {
        try
        {
            var result = JsonSerializer.Deserialize<MihomoVersionWorker.Result>(output, MihomoVersionWorker.WireJson);
            if (result?.OperationId == _operationId) return result.Version;
        }
        catch (JsonException error) { throw new IOException("The external Mihomo worker reply is invalid.", error); }
        throw new IOException("The external Mihomo worker reply does not match the original operation.");
    }

    private bool TryReserve()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_marker)!);
        try
        {
            using var stream = new FileStream(_marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            _ownsMarker = true;
            WriteRecord(stream, new Dispatch(_operationId));
            SyncDirectory();
            return true;
        }
        catch (IOException) when (!_ownsMarker && InspectResponsibility(paths) is not null) { return false; }
    }

    private void ClearMarker()
    {
        File.Delete(_marker);
        SyncDirectory();
        _ownsMarker = false;
    }

    private void PersistDispatch(Dispatch dispatch)
    {
        var staging = _marker + ".dispatch";
        using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            WriteRecord(stream, dispatch);
        File.Move(staging, _marker, overwrite: true);
        SyncDirectory();
    }

    private static void WriteRecord(FileStream stream, Dispatch record)
    {
        JsonSerializer.Serialize(stream, record);
        stream.Flush(flushToDisk: true);
    }

    private void SyncDirectory()
    {
        if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(Path.GetDirectoryName(_marker)!);
    }

    internal static string? InspectResponsibility(IProxyPlatformPaths paths)
    {
        try
        {
            using var stream = new FileStream(Marker(paths), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var operation = stream.Length <= 1024 ? JsonSerializer.Deserialize<Dispatch>(stream) : null;
            return operation is { OperationId: var id } && id != Guid.Empty
                ? $"External Mihomo version probe {id:D} requires cleanup verification."
                : "External Mihomo version probe ownership is incomplete.";
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { return "External Mihomo version probe ownership could not be inspected."; }
    }

    private static string Marker(IProxyPlatformPaths paths) => Path.Combine(paths.GetStateDirectory(), "mihomo-version-probe.pending");
    private static ProxyRuntimeDto Invalid(string problem = ProxyProblemCodes.ExternalRuntimeInvalid) =>
        new(MihomoEngine.Id, ProxyRuntimeMode.External, ProxyRuntimeState.Failed, null, null, false, true, problem);

    public ValueTask DisposeAsync()
    {
        if (_ownsMarker) throw new IOException("External Mihomo probe cleanup remains unverified.");
        _worker?.Dispose();
        _job?.Dispose();
        return ValueTask.CompletedTask;
    }
}
