using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Kind = RelaxKonOS.Protocol.Privileged.PrivilegedOperationKind;

internal static class TailscaleDispatchChecks
{
    internal static async Task RunAsync()
    {
        Kind[] commits = [Kind.TailscaleControlExecute, Kind.TailscaleRecoveryClose, Kind.TailscaleLoginBegin,
            Kind.TailscaleLoginClose, Kind.TailscaleInstallerExecute, Kind.TailscaleInstallerRecover];
        foreach (var kind in Enum.GetValues<Kind>().Where(k => k.ToString().StartsWith("Tailscale", StringComparison.Ordinal)))
        {
            using var caller = new CancellationTokenSource();
            using var deadline = TailscaleDispatchDeadline.Start(kind, caller.Token, new());
            caller.Cancel();
            TestAssert.Assert(deadline != null && deadline.IsCancellationRequested != commits.Contains(kind),
                $"Wrong cancellation ownership for {kind}");
            if (!commits.Contains(kind)) continue;
            try
            {
                using var rejected = TailscaleDispatchDeadline.Start(kind, caller.Token, new());
                throw new Exception("Already cancelled change admitted");
            }
            catch (OperationCanceledException) { }
            await ExerciseAsync(kind, "commit");
        }
        await ExerciseAsync(Kind.TailscaleLoginChallenge, "cancel-read");
        await ExerciseAsync(Kind.TailscaleObserveNode, "cancel-send");
        await ExerciseAsync(Kind.TailscaleControlRead, "deadline");
    }

    // Only the transport is under test. No request reaches an installed Helper.
    private static async Task ExerciseAsync(Kind kind, string scenario)
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        var name = "rkts-" + Guid.NewGuid().ToString("N");
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var ct = guard.Token;
        using var caller = new CancellationTokenSource();
        if (OperatingSystem.IsWindows())
        {
            await using var peer = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 4096, 4096);
            var connected = peer.WaitForConnectionAsync(ct);
            var op = Start(new WindowsNamedPipePrivilegedOperationTransport(new()
                { PipeName = name, SharedSecret = Convert.ToBase64String(secret) },
                NullLogger<WindowsNamedPipePrivilegedOperationTransport>.Instance));
            await connected;
            await Exchange(peer, op);
        }
        else
        {
            var path = Path.Combine(Path.GetTempPath(), name);
            using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen(1);
            var op = Start(new UnixSocketPrivilegedOperationTransport(new() { SocketPath = path },
                NullLogger<UnixSocketPrivilegedOperationTransport>.Instance));
            using var peer = await listener.AcceptAsync(ct);
            await using var stream = new NetworkStream(peer);
            var hello = await PrivilegedHelperSocketFraming.ReadAsync(stream, 65536, ct);
            TestAssert.Assert(JsonSerializer.Deserialize<PrivilegedHelperHandshake>(hello!)?.IsValid() == true, "Invalid hello");
            await PrivilegedHelperSocketFraming.WriteAsync(stream, JsonSerializer.SerializeToUtf8Bytes(PrivilegedHelperHandshake.Welcome()), ct);
            await Exchange(stream, op);
        }

        Task<PrivilegedOperationResult> Start(IPrivilegedOperationTransport transport) =>
            transport.ExecuteAsync(new(kind, Path: scenario == "cancel-send" ? new string('x', 4 * 1024 * 1024) : null), caller.Token);

        async Task Exchange(Stream stream, Task<PrivilegedOperationResult> op)
        {
            var header = new byte[4];
            await stream.ReadExactlyAsync(header, ct);
            var length = BitConverter.ToInt32(header);
            TestAssert.Assert(length is > 0 and <= PrivilegedOperationProtocol.MaximumRequestBytes, "Invalid header");
            if (scenario == "cancel-send")
                TestAssert.Assert(length > 4 * 1024 * 1024, "Backpressure fixture too small");
            else
                await stream.ReadExactlyAsync(new byte[length], ct);
            if (scenario == "commit")
            {
                caller.Cancel();
                await Task.Delay(100, ct);
                TestAssert.Assert(!op.IsCompleted, "Caller abandoned a dispatched mutation");
                var payload = JsonSerializer.SerializeToUtf8Bytes(PrivilegedOperationFrame.Completed(new(true, OutputBase64: "AQ==")));
                if (OperatingSystem.IsWindows())
                    payload = JsonSerializer.SerializeToUtf8Bytes(new { PayloadBase64 = Convert.ToBase64String(payload),
                        SignatureBase64 = Convert.ToBase64String(HMACSHA256.HashData(secret, payload)) });
                await PrivilegedHelperSocketFraming.WriteAsync(stream, payload, ct);
                TestAssert.Assert(await op.WaitAsync(ct) is { Success: true, OutputBase64: "AQ==" }, "Lost terminal result");
            }
            else
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                if (scenario != "cancel-send") await stream.WriteAsync(BitConverter.GetBytes(128), ct);
                if (scenario != "deadline") caller.Cancel();
                var result = await op.WaitAsync(scenario == "deadline" ? TimeSpan.FromSeconds(60) : TimeSpan.FromSeconds(4), ct);
                TestAssert.Assert(result is { Success: false, ProblemCode: PrivilegedProblemCode.TimedOut, OutputBase64: null }
                    && (scenario != "deadline" || timer.Elapsed.TotalSeconds >= 48), "Stall returned data or wrong deadline");
            }
            Console.WriteLine($"PASS {kind} {scenario}");
        }
    }
}
