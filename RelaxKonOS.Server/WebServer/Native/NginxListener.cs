using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.Server.WebServer.Native;

internal static class NginxListener
{
    internal static bool AllowedAddress(string address) =>
        address is "127.0.0.1" or "::1" || NativeNginxAddress.IsPrivateIPv4(address)
        || NativeNginxAddress.IsLocalUla(address);

    internal static string Host(string address) => address.Contains(':') ? $"[{address}]" : address;

    // A private literal alone is never evidence that a probe stays on this machine.
    internal static bool IsLocal(string address)
    {
        if (address is "127.0.0.1" or "::1") return true;
        var ula = NativeNginxAddress.IsLocalUla(address);
        if (!ula && !NativeNginxAddress.IsPrivateIPv4(address)) return false;
        try
        {
            var ip = IPAddress.Parse(address);
            var found = false;
            foreach (var device in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (device.OperationalStatus != OperationalStatus.Up || device.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var entry in device.GetIPProperties().UnicastAddresses)
                {
                    if (!entry.Address.Equals(ip)) continue;
                    if (found || (ula ? entry.PrefixLength is < 8 or > 128 : entry.PrefixLength is < 1 or > 32)) return false;
                    if (OperatingSystem.IsWindows() && entry.DuplicateAddressDetectionState != DuplicateAddressDetectionState.Preferred)
                        return false;
                    if (ula && OperatingSystem.IsLinux() && !PreferredUla(ip, device.Name)) return false;
                    if (!ula && entry.PrefixLength < 31)
                    {
                        var hostMask = uint.MaxValue >> entry.PrefixLength;
                        var host = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes()) & hostMask;
                        if (host == 0 || host == hostMask) return false;
                    }
                    found = true;
                }
            }
            return found;
        }
        catch (Exception error) when (error is NetworkInformationException or PlatformNotSupportedException
            or IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException) { return false; }
    }

    // Linux UnicastIPAddressInformation does not expose duplicate address detection.
    // Require the same address and device in this network namespace and reject
    // DAD failure, deprecated and tentative addresses, including optimistic DAD.
    private static bool PreferredUla(IPAddress address, string device)
    {
        var expected = Convert.ToHexStringLower(address.GetAddressBytes());
        foreach (var line in File.ReadLines("/proc/net/if_inet6"))
        {
            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 6 && fields[0] == expected && fields[5] == device)
                return uint.TryParse(fields[4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var flags)
                    && (flags & (0x08 | 0x20 | 0x40)) == 0;
        }
        return false;
    }

    internal static bool TryListenPort(string listener, out ushort port)
    {
        port = 0;
        var separator = listener.LastIndexOf(':');
        if (separator >= 0 && !NativeNginxAddress.IsListenerHost(listener[..separator])) return false;
        return ushort.TryParse(listener.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out port)
            && port > 0;
    }
}
