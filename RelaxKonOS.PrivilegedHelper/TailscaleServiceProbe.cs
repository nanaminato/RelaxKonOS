using System.Diagnostics;
using System.Management;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Tailscale;

namespace RelaxKonOS.PrivilegedHelper;

internal static class TailscaleServiceProbe
{
    private static readonly TailscaleServiceSample Unknown = new(TailscaleServiceState.Unknown, null);

    internal static async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request,
        ITailscaleStatusCommand command, Func<CancellationToken, Task<TailscaleServiceSample>> service)
    {
        var clean = new PrivilegedOperationRequest(PrivilegedOperationKind.TailscaleObserveNode,
            OperationId: request.OperationId, Correlation: request.Correlation);
        if (request != clean || request.OperationId is not { } id || id == Guid.Empty || request.Correlation?.IsValid() != true ||
            request.Correlation.OperationId != id || request.Correlation.Action != "privileged.operation")
            return new(false, 64, ProblemCode: PrivilegedProblemCode.InvalidRequest);

        return new(true, TailscaleNode: await ObserveAsync(command, service, CancellationToken.None));
    }

    internal static async Task<TailscaleNodeSample> ObserveAsync(ITailscaleStatusCommand command,
        Func<CancellationToken, Task<TailscaleServiceSample>> service, CancellationToken ct)
    {
        var observed = await new TailscaleNodeProbe(command, service).ReadAsync(ct);
        var fingerprint = observed.Service.Instance is { } instance
            ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(instance))) : null;
        var sample = new TailscaleNodeSample(observed.State, observed.Service.State, fingerprint, observed.Status,
            observed.PeersComplete, observed.PendingChallenge);
        sample.OnDeserialized();
        return sample;
    }

    internal static async Task<TailscaleServiceSample> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (OperatingSystem.IsWindows()) return Windows();
            if (OperatingSystem.IsLinux()) return await LinuxAsync(ct);
            return new(TailscaleServiceState.Unsupported, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            ct.ThrowIfCancellationRequested();
            return Unknown;
        }
    }

    [SupportedOSPlatform("windows")]
    private static TailscaleServiceSample Windows()
    {
        try
        {
            using var search = new ManagementObjectSearcher("SELECT State, ProcessId FROM Win32_Service WHERE Name='Tailscale'");
            search.Options.Timeout = TimeSpan.FromSeconds(5);
            using var rows = search.Get();
            if (rows.Count == 0) return new(TailscaleServiceState.Absent, null);
            if (rows.Count != 1) return Unknown;
            foreach (ManagementObject row in rows)
            {
                using (row)
                {
                    if (row["State"] is "Stopped") return new(TailscaleServiceState.Stopped, null);
                    if (row["State"] is not "Running" || row["ProcessId"] is not uint pid || pid is 0 or > int.MaxValue)
                        return Unknown;
                    // Query the service PID only. Opening the SYSTEM process handle may be denied to a read-only caller.
                    using var process = new ManagementObjectSearcher(FormattableString.Invariant(
                        $"SELECT CreationDate FROM Win32_Process WHERE Name='tailscaled.exe' AND ProcessId={pid}"));
                    process.Options.Timeout = TimeSpan.FromSeconds(5);
                    using var instances = process.Get();
                    if (instances.Count != 1) return Unknown;
                    foreach (ManagementObject instance in instances)
                    {
                        using (instance)
                        {
                            if (instance["CreationDate"] is not string created || string.IsNullOrWhiteSpace(created))
                                return Unknown;
                            var started = ManagementDateTimeConverter.ToDateTime(created).ToUniversalTime().Ticks;
                            return new(TailscaleServiceState.Running, FormattableString.Invariant($"windows:Tailscale:{pid}:{started}"));
                        }
                    }
                }
            }
        }
        catch (ManagementException) { return Unknown; }
        return Unknown;
    }

    private static async Task<TailscaleServiceSample> LinuxAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var start = new ProcessStartInfo("/usr/bin/systemctl")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "show", "--no-pager", "--property=LoadState,ActiveState,MainPID,InvocationID", "tailscaled.service" }
        };
        start.Environment.Clear();
        start.Environment["LC_ALL"] = "C";
        using var process = Process.Start(start) ?? throw new IOException();
        try
        {
            var stdout = TailscaleStatusCommand.ReadBoundedAsync(process.StandardOutput.BaseStream, timeout);
            var stderr = TailscaleStatusCommand.ReadBoundedAsync(process.StandardError.BaseStream, timeout);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(timeout.Token));
            return process.ExitCode == 0 ? ParseLinux(Encoding.UTF8.GetString(await stdout)) : Unknown;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException(); }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    internal static TailscaleServiceSample ParseLinux(string output)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = line.Split('=', 2);
            if (pair.Length != 2 || !fields.TryAdd(pair[0], pair[1])) return Unknown;
        }
        var load = fields.GetValueOrDefault("LoadState");
        var active = fields.GetValueOrDefault("ActiveState");
        var pid = fields.GetValueOrDefault("MainPID");
        if (active == "inactive" && pid == "0")
        {
            if (load == "not-found") return new(TailscaleServiceState.Absent, null);
            if (load == "loaded") return new(TailscaleServiceState.Stopped, null);
        }
        if (load != "loaded" || active != "active" || pid is not { Length: > 0 } || !pid.All(char.IsAsciiDigit)
            || !int.TryParse(pid, out var processId) || processId <= 0 ||
            !Guid.TryParseExact(fields.GetValueOrDefault("InvocationID"), "N", out var instance) || instance == Guid.Empty)
            return Unknown;
        return new(TailscaleServiceState.Running, $"linux:tailscaled.service:{pid}:{instance:N}");
    }
}
