using System.Text.Json;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Server.Privileged;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class WindowsPersonalHelperProbe
{
    internal static WindowsNamedPipePrivilegedOperationTransport Connect(ILoggerFactory logging)
    {
        var sid = RelaxKonOS.Server.WebServer.PersonalNginxRetention.OwnerSid;
        var root = RelaxKonOS.Server.WebServer.NginxRetainedTree.PersonalRoot(sid);
        var file = Path.Combine(root, "helper.json");
        RelaxKonOS.Server.WebServer.NginxRetainedTree.RequireProtected(root, true);
        RelaxKonOS.Server.WebServer.NginxRetainedTree.RequireProtected(file, false);
        var reader = new RelaxKonOS.Server.Files.PinnedDirectoryReader([root]);
        using var config = JsonDocument.Parse(reader.ReadPinned(file, 1024 * 1024).Bytes);
        string? Read(string key) => config.RootElement.GetProperty(key).GetString();
        var pipe = "relaxkonos-personal-" + sid;
        if (Read("personalOwnerSid") != sid || Read("serverServiceSid") != sid ||
            Read("serviceName") != "RelaxKonOSPersonalHelper-" + sid || Read("pipeName") != pipe ||
            Read("sharedSecret") is not { Length: > 0 } secret)
            throw new InvalidDataException("Personal Helper identity mismatch.");
        return new WindowsNamedPipePrivilegedOperationTransport(
            new PrivilegedHelperOptions { PipeName = pipe, SharedSecret = secret },
            logging.CreateLogger<WindowsNamedPipePrivilegedOperationTransport>());
    }
}
