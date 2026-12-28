using System.Net.Sockets;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class PrivilegedOperationExecutor
{
    // A root-owned, independently started guard chooses the one allowed native edit.
    // Neither the Helper nor Core can choose the probe destinations or start a guard.
    private static async Task<PrivilegedOperationResult> ExecuteUfwGuardAsync(PrivilegedOperationRequest request)
    {
        if (!OperatingSystem.IsLinux() || request.FirewallGuard is not { } command ||
            request != new PrivilegedOperationRequest(PrivilegedOperationKind.FirewallUfwGuard,
                OperationId: request.OperationId, Correlation: request.Correlation, Version: request.Version,
                FirewallGuard: command) || !ValidGuardCommand(command))
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "Invalid firewall guard request");

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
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
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or UnauthorizedAccessException)
        {
            return Fail(69, PrivilegedProblemCode.HelperUnavailable, "Independent firewall guard unavailable");
        }
    }

    private static bool ValidGuardCommand(UfwGuardRequest command) =>
        command == new UfwGuardRequest("inspect") || command == new UfwGuardRequest("inspect-defaults") ||
        command.Id is Guid id && id != Guid.Empty && command.Recovery is { Length: 64 } hash &&
        hash.All(char.IsAsciiHexDigit) && (command.Phase == "apply" ? command.Deadline > 0 :
            command.Deadline == null && command.Phase is "receipt" or "check" or "restore");
}
