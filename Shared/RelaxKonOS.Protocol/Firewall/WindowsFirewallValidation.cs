using System.Net;
using System.Net.Sockets;

namespace RelaxKonOS.Protocol.Firewall;

public static class WindowsFirewallValidation
{
    public static bool IsAddress(string? value)
    {
        if (value == "any") return true;
        if (value is null || value.Length > 64 || value.Contains('%')) return false;
        var parts = value.Split('/');
        return parts.Length <= 2 && IPAddress.TryParse(parts[0], out var address)
            && (parts.Length == 1 || int.TryParse(parts[1], out var bits) && bits >= 0
                && bits <= (address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128));
    }

    public static bool IsPort(string? value)
    {
        if (value == "any") return true;
        if (value is null || value.Length > 11) return false;
        var parts = value.Split(':');
        return parts.Length <= 2 && int.TryParse(parts[0], out var first) && first is > 0 and <= 65535
            && (parts.Length == 1 || int.TryParse(parts[1], out var last) && last >= first && last <= 65535);
    }
}
