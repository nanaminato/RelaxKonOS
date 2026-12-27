using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.PrivilegedHelper;

// Only a closed, standalone HTTP configuration may be passed to the elevated validator.
// The first server owns the fallback on both loopback sockets. Only the second is editable.
internal sealed record NginxStaticSitePolicy(string First, string Second, string DefaultHost, int Port, int? AlternatePort,
    string ExecutableSha256)
{
    internal sealed record Selection(string NextName, int? NextPort);

    private static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static NginxStaticSitePolicy Read(ReadOnlySpan<byte> data)
    {
        var policy = JsonSerializer.Deserialize<NginxStaticSitePolicy>(data, Json) ?? throw new InvalidDataException();
        var names = new[] { policy.First, policy.Second, policy.DefaultHost };
        if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length ||
            names.Any(n => string.IsNullOrEmpty(n) || !NginxFieldValidation.IsValidServerName(n)
                || n.EndsWith('.') || !n.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')) ||
            policy.Port is < 1024 or > 65535 || policy.AlternatePort is < 1024 or > 65535 ||
            policy.Port == policy.AlternatePort || policy.ExecutableSha256 is not { Length: 64 } hash ||
            !hash.All(char.IsAsciiHexDigitLower))
            throw new InvalidDataException();
        return policy;
    }

    internal Selection Inspect(ReadOnlyMemory<byte> entry, CancellationToken ct)
    {
        var syntax = NginxSyntax.Parse(entry, ct);
        static bool Simple(NginxWord word) => word.IsLiteral && !word.Quoted;
        if (syntax.Directives is not [
            { Name.Value: "worker_processes", Arguments: [{ Value: "1" }], Block: null } workers,
            { Name.Value: "events", Arguments: [], Block: [] } events,
            { Name.Value: "http", Arguments: [], Block: [var control, var target] } http] ||
            !Simple(workers.Name) || !Simple(workers.Arguments[0]) || !Simple(events.Name) || !Simple(http.Name))
            throw new InvalidDataException();

        static string Socket(int port) => "127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        static (string Name, string[] Listeners) Site(NginxDirective site)
        {
            if (site.Name.Value != "server" || !Simple(site.Name) || site.Arguments.Count != 0 ||
                site.Block is not { } fields || fields.Any(f => !Simple(f.Name) || f.Block != null ||
                    f.Arguments.Count != 1 || !Simple(f.Arguments[0]) ||
                    f.Name.Value is not ("listen" or "server_name" or "root")))
                throw new InvalidDataException();
            string[] Values(string name) => fields.Where(f => f.Name.Value == name).Select(f => f.Arguments[0].Value).ToArray();
            if (Values("root") is not [var root] || root.Length is 0 or > 64 ||
                !root.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
                Values("server_name") is not [var name]) throw new InvalidDataException();
            return (name, Values("listen"));
        }

        var fallback = Site(control);
        var selected = Site(target);
        var sockets = AlternatePort is { } second ? new[] { Socket(Port), Socket(second) } : [Socket(Port)];
        if (fallback.Name != DefaultHost || !fallback.Listeners.Order().SequenceEqual(sockets.Order()) ||
            selected.Listeners is not [var socket] || !sockets.Contains(socket) ||
            selected.Name != First && selected.Name != Second) throw new InvalidDataException();
        return new(selected.Name == First ? Second : First, socket == Socket(Port) ? AlternatePort : Port);
    }
}
