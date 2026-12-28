using System.Net.Sockets;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class PrivilegedOperationExecutor
{
    // An independently started administrator guard chooses the one allowed native edit.
    // Neither the Helper nor Core can choose the probe destinations or start a guard.
    private static async Task<PrivilegedOperationResult> ExecuteFirewallGuardAsync(PrivilegedOperationRequest request)
    {
        var windows = OperatingSystem.IsWindows() && request.Operation == PrivilegedOperationKind.FirewallWindowsGuard;
        var linux = OperatingSystem.IsLinux() && request.Operation == PrivilegedOperationKind.FirewallUfwGuard;
        if ((!linux && !windows) || request.FirewallGuard is not { } command ||
            request != new PrivilegedOperationRequest(request.Operation,
                OperationId: request.OperationId, Correlation: request.Correlation, Version: request.Version,
                FirewallGuard: command) || !ValidGuardCommand(command) ||
            windows && command.Phase == "inspect-defaults")
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "Invalid firewall guard request");

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(windows && command.Phase == "apply" ? 75 : 25));
            if (OperatingSystem.IsWindows())
            {
                using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                if (!identity.IsSystem) return Fail(64, PrivilegedProblemCode.AccessDenied, "System Helper required");
                var response = await WindowsFirewallGuard.ExchangeAsync(command, timeout.Token);
                return new(true, OutputBase64: Convert.ToBase64String(response));
            }
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint("/run/relaxkonos-ufw/guard.sock"), timeout.Token);
            if (!new LinuxPeerAuthorizer([]).Authorize(socket).Allowed) throw new IOException();
            using var stream = new NetworkStream(socket);
            await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(command, JsonSerializerOptions.Web), timeout.Token);
            socket.Shutdown(SocketShutdown.Send);
            var reply = new byte[4097];
            int used = 0, count;
            while ((count = await stream.ReadAsync(reply.AsMemory(used), timeout.Token)) > 0)
            {
                used += count;
                if (used == reply.Length) throw new IOException();
            }
            if (used == 0) throw new IOException();
            return new(true, OutputBase64: Convert.ToBase64String(reply, 0, used));
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or UnauthorizedAccessException or InvalidDataException)
        {
            return Fail(69, PrivilegedProblemCode.HelperUnavailable, "Independent firewall guard unavailable");
        }
    }

    private static bool ValidGuardCommand(FirewallGuardRequest command) =>
        command == new FirewallGuardRequest("inspect") || command == new FirewallGuardRequest("inspect-defaults") ||
        command.Id is Guid id && id != Guid.Empty && command.Recovery is { Length: 64 } hash &&
        hash.All(char.IsAsciiHexDigit) && (command.Phase == "apply" ? command.Deadline > 0 :
            command.Deadline == null && command.Phase is "receipt" or "check" or "restore");
}
