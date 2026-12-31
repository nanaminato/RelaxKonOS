using System.Net;

namespace RelaxKonOS.Protocol.WebServers;

// Syntax only. The execution authority also checks local assignment, policy and socket ownership.
public static class NativeNginxAddress
{
    public static bool IsPrivateIPv4(string? value) =>
        value is { Length: >= 8 and <= 15 } && IPAddress.TryParse(value, out var address)
        && address.ToString() == value && address.GetAddressBytes() is
            [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _];

    // Only locally assigned ULA syntax. Never accept a zone, mapped address, or DNS name.
    public static bool IsLocalUla(string? value) =>
        value is { Length: >= 6 and <= 39 } && value.StartsWith("fd", StringComparison.Ordinal)
        && value.Contains(':') && !value.Contains('%') && IPAddress.TryParse(value, out var ip)
        && ip.GetAddressBytes() is [0xfd, ..] && ip.ToString() == value;

    public static bool IsListenerHost(string host) => host is "127.0.0.1" or "[::1]" || IsPrivateIPv4(host)
        || host is ['[', .., ']'] && IsLocalUla(host[1..^1]);
}
