using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Server.WebServer.Native;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.PrivilegedHelper;

internal enum NginxStaticEdit { ListenPort = 1, ServerName = 2, Certificate = 5, NameAndPort = 6 }

// Only a closed, standalone HTTP or pinned HTTPS configuration may be passed to the elevated validator.
// The first server owns the fallback on both authorized sockets. Only the second is editable.
internal sealed record NginxStaticSitePolicy(string First, string Second, string DefaultHost, string ListenAddress,
    int Port, int? AlternatePort,
    string ExecutableSha256, bool AllowNamePort)
{
    internal static NginxStaticEdit EditFor(SiteChangeIntent intent)
    {
        if (!intent.IsStaticUpdate()) throw new UnauthorizedAccessException();
        return intent.Changes switch
        {
            [{ Kind: SiteFieldKind.ServerName }] => NginxStaticEdit.ServerName,
            [{ Kind: SiteFieldKind.ListenPort }] => NginxStaticEdit.ListenPort,
            [{ Kind: SiteFieldKind.Certificate }] => NginxStaticEdit.Certificate,
            [{ Kind: SiteFieldKind.ServerName }, { Kind: SiteFieldKind.ListenPort }] => NginxStaticEdit.NameAndPort,
            _ => throw new UnauthorizedAccessException()
        };
    }

    internal sealed record Selection(string Name, int Port, string NextName, int? NextPort, string ControlRoot,
        string SiteRoot, int WorkerCount, string? Slot, string? NextSlot)
    {
        internal NginxCertificateSwitch Switch(string siteRef, string directory)
        {
            if (Slot == null || NextSlot == null) throw new UnauthorizedAccessException();
            var before = directory + (Slot == "primary" ? "/site" : "/alternate");
            var after = directory + (NextSlot == "primary" ? "/site" : "/alternate");
            return new(siteRef, Slot, NextSlot, before + ".pem", before + ".key", after + ".pem", after + ".key");
        }
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static NginxStaticSitePolicy Read(ReadOnlySpan<byte> data)
    {
        var policy = JsonSerializer.Deserialize<NginxStaticSitePolicy>(data, Json) ?? throw new InvalidDataException();
        var names = new[] { policy.First, policy.Second, policy.DefaultHost };
        if (!NginxListener.AllowedAddress(policy.ListenAddress) ||
            names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length ||
            names.Any(n => string.IsNullOrEmpty(n) || !NginxFieldValidation.IsValidServerName(n)
                || n.EndsWith('.') || !n.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')) ||
            policy.Port is < 1024 or > 65535 || policy.AlternatePort is < 1024 or > 65535 ||
            policy.AllowNamePort && policy.AlternatePort == null || policy.Port == policy.AlternatePort || policy.ExecutableSha256 is not { Length: 64 } hash ||
            !hash.All(char.IsAsciiHexDigitLower))
            throw new InvalidDataException();
        return policy;
    }

    // A separate admin-owned grant is required to probe and reload a live process.
    internal sealed record Leaves(string ControlSha256, string SiteSha256, string? AlternateSha256);
    internal sealed record Probes(string ControlSha256, string SiteSha256, Leaves? Tls)
    {
        internal NginxRouteCheck[] Checks(NginxStaticSitePolicy policy, Selection current, NginxStaticEdit kind)
        {
            var nextName = current.Name;
            var nextPort = current.Port;
            var nextSlot = current.Slot;
            switch (kind)
            {
                case NginxStaticEdit.NameAndPort when policy.AllowNamePort:
                    nextName = current.NextName;
                    goto case NginxStaticEdit.ListenPort;
                case NginxStaticEdit.ListenPort: nextPort = current.NextPort ?? throw new InvalidDataException(); break;
                case NginxStaticEdit.ServerName: nextName = current.NextName; break;
                case NginxStaticEdit.Certificate when Tls?.AlternateSha256 != null && current.NextSlot != null:
                    nextSlot = current.NextSlot;
                    break;
                default: throw new InvalidDataException();
            }
            NginxRouteMarker Target(string? slot) =>
                new(200, SiteSha256, slot == "alternate" ? Tls?.AlternateSha256 : Tls?.SiteSha256);
            var control = new NginxRouteMarker(200, ControlSha256, Tls?.ControlSha256);
            var site = Target(current.Slot);
            var candidate = Target(nextSlot);
            int[] ports = policy.AlternatePort is int second ? [policy.Port, second] : [policy.Port];
            var checks = (from port in ports
                          from host in new[] { policy.DefaultHost, policy.First, policy.Second }
                          let before = host == current.Name && port == current.Port
                          let after = host == nextName && port == nextPort
                          select new NginxRouteCheck(host, port, "/relaxkonos-probe", policy.ListenAddress,
                              !before && !after, before ? site : control, after ? candidate : control,
                              CertificateOnly: before && after)).ToArray();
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
            probes.Tls is { } tls && (!Valid(tls.ControlSha256) || !Valid(tls.SiteSha256) ||
                tls.AlternateSha256 is { } alternate && (!Valid(alternate) || alternate == tls.SiteSha256 ||
                    alternate == tls.ControlSha256)))
            throw new InvalidDataException();
        return probes;
    }

    internal Selection Inspect(ReadOnlyMemory<byte> entry, CancellationToken ct, string? tlsDirectory = null, bool allowAlternate = false)
    {
        var syntax = NginxSyntax.Parse(entry, ct);
        static bool Simple(NginxWord word) => word.IsLiteral && !word.Quoted;
        if (syntax.Directives is not [
            { Name.Value: "worker_processes", Arguments: [var count], Block: null } workers,
            { Name.Value: "events", Arguments: [], Block: [] } events,
            { Name.Value: "http", Arguments: [], Block: [var control, var target] } http] ||
            !Simple(workers.Name) || !Simple(count) || count.Value.Length is < 1 or > 2 ||
            count.Value[0] == '0' || !count.Value.All(char.IsAsciiDigit) ||
            !int.TryParse(count.Value, out var workerCount) || workerCount is < 1 or > 32 ||
            !Simple(events.Name) || !Simple(http.Name))
            throw new InvalidDataException();

        string Socket(int port) => (ListenAddress == "::1" ? "[::1]:" : ListenAddress + ":") +
            port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string? current = null;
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
            if (tlsDirectory != null)
            {
                if (root.Equals("conf", StringComparison.OrdinalIgnoreCase) ||
                    Values("ssl_certificate") is not [var chain] || Values("ssl_certificate_key") is not [var key])
                    throw new InvalidDataException();
                if (slot == "site")
                {
                    if (allowAlternate && chain == $"{tlsDirectory}/alternate.pem") slot = "alternate";
                    current = slot == "site" ? "primary" : "alternate";
                }
                if (chain != $"{tlsDirectory}/{slot}.pem" || key != $"{tlsDirectory}/{slot}.key")
                    throw new InvalidDataException();
            }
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
            fallback.Root, selected.Root, workerCount, current,
            !allowAlternate || current == null ? null : current == "primary" ? "alternate" : "primary");
    }
}
