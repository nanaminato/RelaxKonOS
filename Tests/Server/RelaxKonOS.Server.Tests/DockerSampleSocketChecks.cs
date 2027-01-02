using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.Privileged;

internal static class DockerSampleSocketChecks
{
    internal static async Task RunAsync(Func<IPrivilegedOperationTransport, DockerAvailabilityMonitor> create,
        DockerServiceSample sample)
    {
        var path = Path.Combine(Path.GetTempPath(), "rk-ds-" + Guid.NewGuid().ToString("N"));
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);
        using var monitor = create(new UnixSocketPrivilegedOperationTransport(new() { SocketPath = path },
            NullLogger<UnixSocketPrivilegedOperationTransport>.Instance));
        var valid = new PrivilegedOperationResult(true, DockerAvailability: sample);
        var completed = PrivilegedOperationFrame.Completed(valid);
        foreach (var scenario in new[] { "stall", "progress", "cancellable", "mixed", "clean" })
        {
            using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var ct = guard.Token;
            var read = monitor.SampleAsync(default);
            using var peer = await listener.AcceptAsync(ct);
            await using var stream = new NetworkStream(peer);
            async Task<T?> Receive<T>() => JsonSerializer.Deserialize<T>(
                await PrivilegedHelperSocketFraming.ReadAsync(stream, 65536, ct) ?? throw new EndOfStreamException());
            TestAssert.Assert((await Receive<PrivilegedHelperHandshake>())?.IsValid() == true, "Invalid Docker handshake");
            await PrivilegedHelperSocketFraming.WriteAsync(stream,
                JsonSerializer.SerializeToUtf8Bytes(PrivilegedHelperHandshake.Welcome()), ct);
            var request = await Receive<PrivilegedOperationRequest>();
            TestAssert.Assert(request?.Operation == PrivilegedOperationKind.DockerEngineAvailability, "Unexpected Docker verb");
            if (scenario == "stall")
                await stream.WriteAsync(BitConverter.GetBytes(128), ct);
            else
            {
                var frame = scenario switch
                {
                    "progress" => PrivilegedOperationFrame.Report(InstallationStage.Installing),
                    "cancellable" => completed with { Cancellable = true },
                    "mixed" => PrivilegedOperationFrame.Completed(valid with { OutputBase64 = "AQ==" }),
                    _ => completed
                };
                await PrivilegedHelperSocketFraming.WriteAsync(stream, JsonSerializer.SerializeToUtf8Bytes(frame), ct);
            }
            var actual = await read.WaitAsync(TimeSpan.FromSeconds(scenario == "stall" ? 5 : 1), ct);
            TestAssert.Assert(actual == (scenario == "clean" ? sample : null), "Wrong Docker sample for " + scenario);
            Console.WriteLine("PASS Linux Docker service socket " + scenario);
        }
    }
}
