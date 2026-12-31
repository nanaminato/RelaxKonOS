extern alias modulehelper;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using modulehelper::RelaxKonOS.PrivilegedHelper;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class WindowsTunnelWatchPipeChecks
{
    internal static async Task RunAsync()
    {
        static string Key() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        using var caller = WindowsIdentity.GetCurrent();
        var pipe = "RelaxKonOS.TunnelWatch.Acceptance." + Guid.NewGuid().ToString("N");
        var id = Guid.NewGuid();
        var channel = new WindowsTunnelWatchChannel(id, Key());
        var expiry = new WindowsProxyExpiryChannel("S-1-5-80-1-2-3-4-5", Key());
        var configuration = new WindowsHelperServiceConfiguration(pipe, Key(), "S-1-5-80-1-2-3-4-6",
            [Path.GetTempPath()], ["test"], new string('a', 64), ProxyExpiry: expiry, TunnelWatch: channel);
        configuration.Validate();
        foreach (var invalid in new[]
        {
            configuration with { PersonalOwnerSid = caller.User!.Value, ProxyExpiry = null },
            configuration with { ServerServiceSid = WindowsTunnelWatchChannel.Sid },
            configuration with { ProxyExpiry = expiry with { ServiceSid = WindowsTunnelWatchChannel.Sid } },
            configuration with { SharedSecret = channel.SharedSecret },
            configuration with { ProxyExpiry = expiry with { SharedSecret = channel.SharedSecret } },
            configuration with { TunnelWatch = channel with { ServiceId = Guid.Empty } },
            configuration with { TunnelWatch = channel with { SharedSecret = "AA==" } }
        })
        {
            try { invalid.Validate(); }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("Tunnel watch", StringComparison.Ordinal)) { continue; }
            throw new InvalidOperationException("Accepted invalid tunnel watch privileges.");
        }

        var policy = new WindowsTunnelWatchProbe(id, Path.GetTempPath());
        var status = new ManagedRuntimeRequest(ManagedRuntime.Frpc, ManagedRuntimeAction.Status, ProfileId: id);
        var request = new PrivilegedOperationRequest(PrivilegedOperationKind.ManagedRuntime, ManagedRuntime: status);
        foreach (var kind in Enum.GetValues<PrivilegedOperationKind>())
            if (policy.Allows(request with { Operation = kind }) != (kind == request.Operation))
                throw new InvalidOperationException("Unexpected tunnel watch operation.");
        foreach (var runtime in Enum.GetValues<ManagedRuntime>())
        foreach (var action in Enum.GetValues<ManagedRuntimeAction>())
            if (policy.Allows(request with { ManagedRuntime = status with { Runtime = runtime, Action = action } })
                != (runtime == status.Runtime && action == status.Action))
                throw new InvalidOperationException("Unexpected tunnel watch action.");

        var source = new ManagedProcessSnapshot(true, FrpcLoginState.Connected, DateTimeOffset.UtcNow,
            [new(DateTimeOffset.UtcNow, "info", "private")], "fingerprint");
        var filtered = WindowsTunnelWatchProbe.Project(source);
        if (filtered != (source with { Logs = filtered.Logs }) || filtered.Logs.Count != 0 ||
            WindowsTunnelWatchProbe.Project(source with { Running = false }) is not
                { Running: false, Login: FrpcLoginState.Unknown, AppliedIdentity: null, StartedAt: null, Logs.Count: 0 })
            throw new InvalidOperationException("Unexpected tunnel watch projection.");

        await using var helper = new WindowsPrivilegedPipeServer(new(pipe, channel.SharedSecret, [], [], caller.User!.Value),
            error => Console.Error.WriteLine(error.GetType().Name), tunnelWatch: policy);
        helper.Start();
        var client = new WindowsNamedPipePrivilegedOperationTransport(new PrivilegedHelperOptions
            { PipeName = pipe, SharedSecret = channel.SharedSecret }, NullLogger<WindowsNamedPipePrivilegedOperationTransport>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        foreach (var invalid in new[]
        {
            new PrivilegedOperationRequest(PrivilegedOperationKind.HostTimeRead),
            request with { ManagedRuntime = status with { ProfileId = Guid.NewGuid() } },
            request with { ManagedRuntime = status with { Action = ManagedRuntimeAction.Start } },
            request with { ManagedRuntime = status with { AppliedIdentity = "untrusted" } },
            request with { Path = "untrusted" }
        })
        {
            var denied = await client.ExecuteAsync(invalid, timeout.Token);
            if (denied is not { Success: false, ProblemCode: PrivilegedProblemCode.InvalidRequest, ComponentProcess: null })
                throw new InvalidOperationException("Unexpected tunnel pipe rejection.");
        }
        if (await client.ExecuteAsync(request, timeout.Token) is not
            { Success: true, ComponentProcess: { Running: false, Login: FrpcLoginState.Unknown, Logs.Count: 0 } })
            throw new InvalidOperationException("Missing service must return an empty observation.");
        Console.WriteLine("PASS FRPC status pipe, one pinned service, independent credentials, denied mixed requests and no logs.");
    }
}
