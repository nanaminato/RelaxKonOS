using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.PrivilegedHelper;

// Only a closed, standalone HTTP or pinned HTTPS configuration may be passed to the elevated validator.
// The first server owns the fallback on both loopback sockets. Only the second is editable.
internal sealed record NginxStaticSitePolicy(string First, string Second, string DefaultHost, int Port, int? AlternatePort,
    string ExecutableSha256)
{
    internal sealed record Selection(string Name, int Port, string NextName, int? NextPort, string ControlRoot, string SiteRoot);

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

    // A separate admin-owned grant is required to probe and reload a live process.
    internal sealed record Leaves(string ControlSha256, string SiteSha256);
    internal sealed record Probes(string ControlSha256, string SiteSha256, Leaves? Tls)
    {
        internal NginxRouteCheck[] Checks(NginxStaticSitePolicy policy, Selection current, bool movePort)
        {
            if (movePort && current.NextPort == null) throw new InvalidDataException();
            var nextName = movePort ? current.Name : current.NextName;
            var nextPort = movePort ? current.NextPort!.Value : current.Port;
            var control = new NginxRouteMarker(200, ControlSha256, Tls?.ControlSha256);
            var site = new NginxRouteMarker(200, SiteSha256, Tls?.SiteSha256);
            int[] ports = policy.AlternatePort is int second ? [policy.Port, second] : [policy.Port];
            var checks = (from port in ports
                          from host in new[] { policy.DefaultHost, policy.First, policy.Second }
                          let before = host == current.Name && port == current.Port
                          let after = host == nextName && port == nextPort
                          select new NginxRouteCheck(host, port, "/relaxkonos-probe", false,
                              !before && !after, before ? site : control, after ? site : control)).ToArray();
            if (!NginxRouteChecks.Valid(checks)) throw new InvalidDataException();
            return checks;
        }
    }

    internal static string BindTls(string grantStamp, string materialStamp) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { grantStamp, materialStamp })));

    internal static Probes ReadProbes(ReadOnlySpan<byte> data)
    {
        var probes = JsonSerializer.Deserialize<Probes>(data, Json) ?? throw new InvalidDataException();
        static bool Valid(string? digest) => digest is { Length: 64 } && digest.All(char.IsAsciiHexDigitLower);
        if (!Valid(probes.SiteSha256) || !Valid(probes.ControlSha256) || probes.SiteSha256 == probes.ControlSha256 ||
            probes.Tls is { } tls && (!Valid(tls.ControlSha256) || !Valid(tls.SiteSha256)))
            throw new InvalidDataException();
        return probes;
    }

    internal Selection Inspect(ReadOnlyMemory<byte> entry, CancellationToken ct, string? tlsDirectory = null)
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
        (string Name, string[] Listeners, string Root) Site(NginxDirective site, string slot)
        {
            if (site.Name.Value != "server" || !Simple(site.Name) || site.Arguments.Count != 0 ||
                site.Block is not { } fields || fields.Any(f => !Simple(f.Name) || f.Block != null ||
                    f.Arguments.Any(a => !Simple(a)) ||
                    (f.Name.Value == "listen" && tlsDirectory != null
                        ? f.Arguments is not [_, { Value: "ssl" }] : f.Arguments.Count != 1) ||
                    f.Name.Value is not ("listen" or "server_name" or "root") &&
                    (tlsDirectory == null || f.Name.Value is not ("ssl_certificate" or "ssl_certificate_key"))))
                throw new InvalidDataException();
            string[] Values(string name) => fields.Where(f => f.Name.Value == name).Select(f => f.Arguments[0].Value).ToArray();
            if (Values("root") is not [var root] || root.Length is 0 or > 64 ||
                !root.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
                Values("server_name") is not [var name]) throw new InvalidDataException();
            if (tlsDirectory != null && (root.Equals("conf", StringComparison.OrdinalIgnoreCase) ||
                Values("ssl_certificate") is not [var chain] ||
                Values("ssl_certificate_key") is not [var key] ||
                chain != $"{tlsDirectory}/{slot}.pem" || key != $"{tlsDirectory}/{slot}.key"))
                throw new InvalidDataException();
            return (name, Values("listen"), root);
        }

        var fallback = Site(control, "fallback");
        var selected = Site(target, "site");
        var sockets = AlternatePort is { } second ? new[] { Socket(Port), Socket(second) } : [Socket(Port)];
        if (fallback.Name != DefaultHost || !fallback.Listeners.Order().SequenceEqual(sockets.Order()) ||
            selected.Listeners is not [var socket] || !sockets.Contains(socket) ||
            selected.Name != First && selected.Name != Second) throw new InvalidDataException();
        return new(selected.Name, socket == Socket(Port) ? Port : AlternatePort!.Value,
            selected.Name == First ? Second : First, socket == Socket(Port) ? AlternatePort : Port,
            fallback.Root, selected.Root);
    }
}
