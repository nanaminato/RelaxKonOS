using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.WebServer;

[SupportedOSPlatform("windows")]
internal static partial class PersonalNginxRetention
{
    internal static string OwnerSid
    {
        get
        {
            using var current = WindowsIdentity.GetCurrent();
            if (current.User is not { } owner || new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException();
            return owner.Value;
        }
    }

    internal static string DataRoot
    {
        get
        {
            var data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!Path.IsPathFullyQualified(data)) throw new InvalidDataException();
            return Path.Combine(data, "RelaxKonOS-Personal", "data");
        }
    }

    internal static string Parent => Path.Combine(NginxRetainedTree.PersonalRoot(OwnerSid), "webserver");

    // The personal coordinator is not a service and has no host configuration.
    // Use only the owner's protected installation and its authenticated pipe.
    private static PrivilegedHelperOptions Connection(out string executableHash)
    {
        var sid = OwnerSid;
        var root = NginxRetainedTree.PersonalRoot(sid);
        var file = Path.Combine(root, "helper.json");
        var reader = new PinnedDirectoryReader([root]);
        NginxRetainedTree.RequireProtected(root, true);
        NginxRetainedTree.RequireProtected(file, false);
        using var config = JsonDocument.Parse(reader.ReadPinned(file, 1024 * 1024).Bytes);
        string? Read(string name) => config.RootElement.TryGetProperty(name, out var field) ? field.GetString() : null;
        var pipe = "relaxkonos-personal-" + sid;
        if (Read("personalOwnerSid") != sid || Read("serverServiceSid") != sid || Read("pipeName") != pipe ||
            Read("serviceName") != "RelaxKonOSPersonalHelper-" + sid ||
            !string.Equals(Read("nginxRoot"), Path.Combine(root, "webserver", "nginx"), StringComparison.OrdinalIgnoreCase) ||
            Read("sharedSecret") is not { Length: > 0 } secret) throw new InvalidDataException();
        executableHash = Read("helperExecutableSha256") ?? throw new InvalidDataException();
        return new() { PipeName = pipe, SharedSecret = secret };
    }

    internal static bool Inspect(PersonalNginxInspection check)
    {
        var transport = new WindowsNamedPipePrivilegedOperationTransport(Connection(out _),
            NullLogger<WindowsNamedPipePrivilegedOperationTransport>.Instance);
        return transport.ExecuteAsync(new(PrivilegedOperationKind.InspectPersonalNginxRetention, RetainedNginx: check))
            .GetAwaiter().GetResult().Success;
    }
}
