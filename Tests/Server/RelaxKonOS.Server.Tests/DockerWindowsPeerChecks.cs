using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.Json;
using RelaxKonOS.Server.Docker;

[SupportedOSPlatform("windows")]
internal static class DockerWindowsPeerChecks
{
    private static string Pipe(Guid id) => $"RelaxKonOS-DockerPeerCheck-{id:N}";

    internal static async Task ServeAsync(Guid id)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        await using var server = new NamedPipeServerStream(Pipe(id), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await server.WaitForConnectionAsync(timeout.Token);
        var data = new byte[1];
        await server.ReadExactlyAsync(data, timeout.Token);
        TestAssert.Assert(data[0] == 42, "Unexpected pipe fixture input.");
    }

    internal static async Task RunAsync(Func<Func<bool>, Func<Task>, Task>? duringExit = null)
    {
        var id = Guid.NewGuid();
        int pid;
        DockerProcessStamp dispatch;
        using (var worker = DockerProcessRecoveryChecks.StartWorker("--docker-peer-witness", id.ToString("N")))
        {
            pid = worker.Id;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await using var pipe = new NamedPipeClientStream(".", Pipe(id), PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
                await pipe.ConnectAsync(timeout.Token);
                var peer = DockerProcessStamp.WindowsPeer(pipe.SafePipeHandle) ?? throw new InvalidDataException();
                TestAssert.Assert(peer.Pid == pid && peer.Created == worker.StartTime.ToUniversalTime().ToFileTimeUtc() &&
                    peer.Session == worker.SessionId && string.Equals(peer.Image, worker.MainModule!.FileName, StringComparison.OrdinalIgnoreCase),
                    "Pipe owner differs from the running child.");
                dispatch = new(null, null, pid, peer.Created);
                var serialized = JsonSerializer.Serialize(dispatch);
                TestAssert.Assert(JsonSerializer.Deserialize<DockerProcessStamp>(serialized) == dispatch &&
                    !serialized.Contains("Boot") && !serialized.Contains("Namespace") && !serialized.Contains(peer.Image),
                    "Unexpected protected Windows process evidence.");
                TestAssert.Assert(!dispatch.WindowsExited(Environment.ProcessId), "Live pipe owner reported exited.");
                TestAssert.Assert(DockerProcessStamp.CaptureWindows(pipe.SafePipeHandle) == null &&
                    !DockerProcessStamp.AbsentFromProcessList(pid, Environment.ProcessId),
                    "An ordinary pipe server cannot prove a daemon or exit.");
                var service = peer with { Image = @"C:\Program Files\Docker\dockerd.exe", Session = 0 };
                TestAssert.Assert(service.IsDirect(pid) && !service.IsDirect(pid + 1) &&
                    !(service with { Image = "com.docker.backend.exe" }).IsDirect(pid) &&
                    !(service with { Session = 1 }).IsDirect(pid) && !(service with { Created = 0 }).IsDirect(pid),
                    "Only the service's own native daemon can supply a process stamp.");
                async Task ExitAsync()
                {
                    await pipe.WriteAsync(new byte[] { 42 }, timeout.Token);
                    await worker.WaitForExitAsync(timeout.Token);
                    // Managed exit notification can precede the final Win32 process signal.
                    // A notification alone must never release a native reservation.
                    while (!dispatch.MatchesExitedProcess(worker.SafeHandle))
                        await Task.Delay(15, timeout.Token);
                }
                if (duringExit == null) await ExitAsync();
                else await duringExit(() => DockerProcessStamp.WindowsPeer(pipe.SafePipeHandle) == peer, ExitAsync);
                TestAssert.Assert(worker.ExitCode == 0 &&
                    !(dispatch with { WindowsCreated = peer.Created + 1 }).MatchesExitedProcess(worker.SafeHandle) &&
                    !(dispatch with { Pid = Environment.ProcessId }).MatchesExitedProcess(worker.SafeHandle),
                    "Pipe worker exit did not bind the signalled handle to its PID and creation time.");
            }
            finally { if (!worker.HasExited) await DockerProcessRecoveryChecks.StopWorkerAsync(worker); }
        }

        using var snapshotTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!DockerProcessStamp.AbsentFromProcessList(pid, Environment.ProcessId))
            await Task.Delay(25, snapshotTimeout.Token);
        TestAssert.Assert(DockerProcessStamp.AbsentFromProcessList(pid, Environment.ProcessId) &&
            !DockerProcessStamp.AbsentFromProcessList(pid, pid), "Expected a complete process snapshot after exit.");
        TestAssert.Assert(dispatch.WindowsExited(Environment.ProcessId) && !dispatch.WindowsExited(pid),
            "A reused PID cannot stand in for the replacement process.");
        var other = new DockerProcessStamp(null, null, Environment.ProcessId, 2);
        TestAssert.Assert(!dispatch.SupersededBy(null) && !dispatch.SupersededBy(dispatch) &&
            !dispatch.SupersededBy(other) && !dispatch.SupersededBy(new(Guid.NewGuid(), "linux", Environment.ProcessId, null)),
            "Exit without a new verified service cannot resolve a mutation.");
        Console.WriteLine("PASS Windows private named pipe, matching process creation time and image, proxy and non-service denial");
        Console.WriteLine("PASS live and exited child checks, process snapshot and missing replacement evidence block unsafe acceptance");
    }
}
