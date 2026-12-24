using System.Globalization;

namespace RelaxKonOS.Server.WebServer.Native;

internal static class NginxListener
{
    internal static bool TryListenPort(string listener, out ushort port)
    {
        port = 0;
        var separator = listener.LastIndexOf(':');
        if (separator >= 0 && listener[..separator] is not ("127.0.0.1" or "[::1]")) return false;
        return ushort.TryParse(listener.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out port)
            && port > 0;
    }
}
