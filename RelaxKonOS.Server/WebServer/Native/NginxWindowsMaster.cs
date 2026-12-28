using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace RelaxKonOS.Server.WebServer.Native;

[SupportedOSPlatform("windows")]
internal static class NginxWindowsMaster
{
    internal sealed record Service(string State, uint Pid);
    internal sealed record Image(uint Pid, string Executable, string Command, string CreationDate);

    // The original master was alive at capture. A later occupant of its PID
    // proves that generation is gone, even when Windows assigned it to the successor.
    internal static void VerifySuccessor(uint original, uint successor, DateTimeOffset capturedAt)
    {
        if (original is <= 4 or > int.MaxValue || successor is <= 4 or > int.MaxValue)
            throw new InvalidDataException();
        using var current = Process.GetProcessById((int)successor);
        if (current.StartTime.ToUniversalTime() <= capturedAt.UtcDateTime || current.HasExited)
            throw new InvalidDataException();
        if (original == successor) return;

        Process occupant;
        try { occupant = Process.GetProcessById((int)original); }
        catch (ArgumentException) { return; } // Only a missing PID is equivalent to absence.
        using (occupant)
        {
            if (occupant.StartTime.ToUniversalTime() <= capturedAt.UtcDateTime || occupant.HasExited)
                throw new InvalidDataException();
        }
    }

    // Only direct SCM launches are eligible. A wrapper needs independent child evidence.
    internal static NginxLaunch Correlate(NginxLaunch definition, Service before, Image? image, Service after)
    {
        if (before != after || definition.Kind != NginxEvidenceKind.Service) throw new InvalidDataException();
        if (before is { State: "Stopped", Pid: 0 } && image == null)
            return definition with { Kind = NginxEvidenceKind.StoppedService };
        if (before.State != "Running" || before.Pid <= 4 || image == null || image.Pid != before.Pid
            || !string.Equals(image.Executable, definition.Executable, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(image.CreationDate)) throw new InvalidDataException();
        var launch = NginxServiceArguments.Windows(image.Command);
        if (!string.Equals(launch.Executable, image.Executable, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        var stamp = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(image)));
        return definition with
        {
            Kind = NginxEvidenceKind.MasterProcess, Generation = stamp, Arguments = launch.Arguments
        };
    }

    private static T One<T>(string query, Func<ManagementBaseObject, T> read, CancellationToken ct) where T : class
    {
        ct.ThrowIfCancellationRequested();
        using var search = new ManagementObjectSearcher(new ManagementScope(@"root\cimv2"), new ObjectQuery(query),
            new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2), Rewindable = false, ReturnImmediately = true });
        using var rows = search.Get();
        T? value = null;
        foreach (ManagementBaseObject row in rows)
        {
            using (row)
            {
                ct.ThrowIfCancellationRequested();
                if (value != null) throw new InvalidDataException();
                value = read(row);
            }
        }
        return value ?? throw new InvalidDataException();
    }

    internal static Image ReadImage(uint pid, string executable, CancellationToken ct)
    {
        if (pid is <= 4 or > int.MaxValue) throw new InvalidDataException();
        try
        {
            var id = pid.ToString(CultureInfo.InvariantCulture);
            using var process = Process.GetProcessById((int)pid);
            var started = process.StartTime.ToUniversalTime();
            if (!string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            var image = One("SELECT ProcessId,ExecutablePath,CommandLine,CreationDate FROM Win32_Process WHERE ProcessId=" + id,
                row => new Image(row["ProcessId"] is uint processId ? processId : throw new InvalidDataException(),
                    row["ExecutablePath"] as string ?? throw new UnauthorizedAccessException(),
                    row["CommandLine"] as string ?? throw new UnauthorizedAccessException(),
                    row["CreationDate"] as string ?? throw new InvalidDataException()), ct);
            if (process.HasExited || started.Ticks / 10 != ManagementDateTimeConverter.ToDateTime(image.CreationDate)
                .ToUniversalTime().Ticks / 10) throw new InvalidDataException();
            if (image.Pid != pid || !string.Equals(image.Executable, executable, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            return image;
        }
        catch (Exception error) when (error is ManagementException or COMException or InvalidOperationException)
        {
            throw new IOException("nginx.process_unverified", error);
        }
    }

    internal static (NginxLaunch Launch, uint Pid) Observe(string service, NginxLaunch definition, CancellationToken ct)
    {
        if (service != "nginx" || definition.Origin != "scm:NGINX") throw new InvalidDataException();
        try
        {
            Service Query() => One("SELECT State, ProcessId FROM Win32_Service WHERE Name='nginx'",
                row => new Service(row["State"] as string ?? throw new InvalidDataException(),
                    row["ProcessId"] is uint pid ? pid : throw new InvalidDataException()), ct);
            var before = Query();
            Image? image = null;
            if (before is { State: "Running", Pid: > 4 and <= int.MaxValue })
            {
                image = ReadImage(before.Pid, definition.Executable, ct);
            }
            var after = Query();
            var current = NginxWindowsService.Read(service, definition.DefaultPrefix, definition.DefaultConfig, ct);
            if (current?.Generation != definition.Generation) throw new InvalidDataException();
            return (Correlate(definition, before, image, after), before.Pid);
        }
        catch (ManagementException error) when (error.ErrorCode == ManagementStatus.AccessDenied)
        {
            throw new UnauthorizedAccessException();
        }
        catch (Exception error) when (error is ManagementException or COMException or InvalidOperationException)
        {
            throw new IOException("nginx.process_unverified");
        }
    }
}
