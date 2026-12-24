using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Tunnels;
using RelaxKonOS.Server.UserExecution;
using System.Security.Cryptography;

internal static class FrpcLinuxLiveChecks
{
    // Run only from run-frpc-isolated-linux.py, which creates a random target,
    // private Helper socket and loopback frps, then verifies and removes that unit.
    internal static async Task RunAsync(string service, int control, int origin, int remote)
    {
        if (!OperatingSystem.IsLinux() || !Guid.TryParseExact(service, "N", out var id) || id == Guid.Empty ||
            File.ReadAllText("target").Trim() != service) throw new InvalidOperationException();
        var socket = Path.GetFullPath("ipc/helper.sock");
        var transport = new UnixSocketPrivilegedOperationTransport(new PrivilegedHelperOptions { SocketPath = socket },
            NullLogger<UnixSocketPrivilegedOperationTransport>.Instance);
        var mode = new ServerModeResolver(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Storage:Provider"] = "sqlite" }).Build(), UserExecutionBackend.Helper);
        var client = new FrpcServiceConfiguration("127.0.0.1", control, TunnelTlsMode.Default,
            File.ReadAllText("auth").Trim(), [new("isolated", TunnelProtocol.Tcp, "127.0.0.1", origin, remote, null, false, false)]);
        var runtime = new ManagedRuntimeOperations(transport);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = deadline.Token;
        var started = await runtime.ExecuteAsync(new ManagedRuntimeRequest(ManagedRuntime.Frpc, ManagedRuntimeAction.Start,
            "v0.71.0", id, Client: client, AppliedIdentity: Convert.ToHexString(RandomNumberGenerator.GetBytes(32))), ct);
        if (!started.Success || started.ComponentProcess?.Running != true)
            throw new InvalidOperationException($"FRPC IPC start failed: {started.ProblemCode}");
        var reader = new FrpcServiceReader(transport, mode);
        var target = new FrpcTarget(FrpcOwner.LinuxSystemd, service);
        var key = File.ReadAllBytes("scope");
        var previous = File.Exists("instance") ? File.ReadAllText("instance") : null;
        var observation = await reader.ReadAsync(target, key, null, ct);
        if (observation?.Configuration is not { TokenDeclared: true, Proxies: [var proxy] } config ||
            config.ServerPort != control || proxy.LocalPort != origin || proxy.RemotePort != remote)
            throw new InvalidOperationException("No matching IPC projection of the running systemd client.");
        var current = observation.Instance.InstanceRef;
        if ((await reader.ReadAsync(target, key, current, ct))?.Instance != observation.Instance ||
            previous != null && (previous == current || await reader.ReadAsync(target, key, previous, ct) != null))
            throw new InvalidOperationException("Unstable receipt or stale invocation accepted.");
        File.WriteAllText("instance", current);
        Console.WriteLine("PASS real Helper socket, systemd invocation, scoped native projection and repeat observation.");
    }
}
