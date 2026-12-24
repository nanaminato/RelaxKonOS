extern alias modulehelper;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.Privileged;
using modulehelper::RelaxKonOS.PrivilegedHelper;

internal static class WindowsExpiryPipeChecks
{
    internal static async Task RunAsync()
    {
        var apply = new ProxyServerHelperRequest(Material: new(new(1, []), [], []));
        foreach (var kind in Enum.GetValues<PrivilegedOperationKind>())
        {
            var request = new PrivilegedOperationRequest(kind);
            if (WindowsPrivilegedPipeServer.AllowsProxyExpiry(request) !=
                    (kind is PrivilegedOperationKind.ProxyServerStatus or PrivilegedOperationKind.ProxyServerPublicationReceipt)
                || WindowsPrivilegedPipeServer.AllowsProxyExpiry(request with { ProxyServer = apply }) !=
                    (kind == PrivilegedOperationKind.ProxyServerApply)
                || WindowsPrivilegedPipeServer.AllowsProxyExpiry(request with { ProxyServer = apply with { Action = ProxyServerAction.Stop } }))
                throw new InvalidOperationException($"Unexpected expiry operation policy for {kind}.");
        }

        using var caller = WindowsIdentity.GetCurrent();
        var pipe = "RelaxKonOS.Expiry.Acceptance." + Guid.NewGuid().ToString("N");
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        var channel = new WindowsProxyExpiryChannel("S-1-5-80-1-2-3-4-5", key);
        var configuration = new WindowsHelperServiceConfiguration(pipe, Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
            "S-1-5-80-1-2-3-4-6", [Path.GetTempPath()], ["test"], new string('a', 64), ProxyExpiry: channel);
        foreach (var invalid in new[]
        {
            configuration with { PersonalOwnerSid = caller.User!.Value },
            configuration with { ServerServiceSid = channel.ServiceSid },
            configuration with { SharedSecret = key },
            configuration with { ProxyExpiry = channel with { ServiceSid = caller.User!.Value } }
        })
        {
            try { invalid.Validate(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("expiry service", StringComparison.Ordinal)) { continue; }
            throw new InvalidOperationException("Accepted overlapping service authorities.");
        }

        await using var helper = new WindowsPrivilegedPipeServer(new(pipe, key, [], [], caller.User!.Value),
            error => Console.Error.WriteLine(error.GetType().Name), expiryOnly: true);
        helper.Start();
        var client = new WindowsNamedPipePrivilegedOperationTransport(new PrivilegedHelperOptions
            { PipeName = pipe, SharedSecret = key }, NullLogger<WindowsNamedPipePrivilegedOperationTransport>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var denied = await client.ExecuteAsync(new(PrivilegedOperationKind.HostTimeRead), timeout.Token);
        if (denied.Success || denied.ProblemCode != PrivilegedProblemCode.InvalidRequest || denied.OutputBase64 is not null)
            throw new InvalidOperationException("Expiry pipe failed to reject an unrelated read.");
        Console.WriteLine("PASS Windows proxy expiry authenticated pipe isolation and operation allowlist");
    }
}
