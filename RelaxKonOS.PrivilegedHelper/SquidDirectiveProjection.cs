using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace RelaxKonOS.PrivilegedHelper;

internal enum SquidDirectiveKind { Include, Listener, Acl, Access, Authentication, Other }
internal enum SquidAuthenticationSource { Undeclared, NcsaFile, Unknown }
internal sealed record SquidCondition(int Group, bool Negated, string? BuiltIn);
internal sealed record SquidDirective(int Order, int Source, int Line, SquidDirectiveKind Kind,
    string? Category = null, int? Port = null, int? Group = null, SquidCondition[]? Conditions = null);

// A declaration describes configuration only. It is not an observed account, active socket or access decision.
internal sealed record SquidDirectiveProjection(IReadOnlyList<SquidDirective> Items,
    SquidAuthenticationSource Authentication, IReadOnlySet<string> Gaps)
{
    internal static SquidDirectiveProjection Create(SquidNativeGraph graph)
    {
        var items = new List<SquidDirective>();
        var gaps = new HashSet<string>(graph.Gaps, StringComparer.Ordinal);
        var sources = new Dictionary<string, int>(StringComparer.Ordinal);
        var groups = new Dictionary<string, int>(StringComparer.Ordinal);
        var definitions = new Dictionary<int, string>();
        var authentication = SquidAuthenticationSource.Undeclared;
        var requiresAuth = false;
        var authParameters = false;

        // Stable within this ordered observation. No raw ACL names, helper arguments or credentials.
        int Group(string name)
        {
            if (!groups.TryGetValue(name, out var number)) groups.Add(name, number = groups.Count + 1);
            return number;
        }
        static bool Identifier(string name) => name.Length is > 0 and <= 128 &&
            name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

        foreach (var declaration in graph.Declarations)
        {
            if (!sources.TryGetValue(declaration.Path, out var file)) sources.Add(declaration.Path, file = sources.Count + 1);
            var item = new SquidDirective(items.Count + 1, file, declaration.Line, SquidDirectiveKind.Other);
            var args = declaration.Arguments;
            switch (declaration.Name)
            {
                case "include":
                    item = item with { Kind = SquidDirectiveKind.Include };
                    break;
                case "http_port":
                case "https_port":
                    var port = args.Length == 0 ? null : LiteralPort(args[0]);
                    item = item with { Kind = SquidDirectiveKind.Listener, Category = declaration.Name, Port = port };
                    if (port == null || args.Length != 1 || declaration.Name != "http_port" || declaration.Continued)
                        gaps.Add("complex_listener");
                    break;
                case "acl":
                    item = item with { Kind = SquidDirectiveKind.Acl };
                    if (args.Length < 3 || !Identifier(args[0])) { gaps.Add("unsupported_acl"); break; }
                    var group = Group(args[0]);
                    var type = args[1] is "src" or "dst" or "dstdomain" or "port" or "method" or "proxy_auth"
                        ? args[1] : "unknown";
                    if (type == "unknown" || args.Skip(2).Any(a => a.StartsWith('/') || a.StartsWith('-')))
                        gaps.Add("unsupported_acl");
                    if (definitions.TryGetValue(group, out var prior) && prior != type) gaps.Add("conflicting_acl");
                    definitions[group] = type;
                    requiresAuth |= type == "proxy_auth";
                    item = item with { Group = group, Category = type };
                    break;
                case "http_access":
                    item = item with { Kind = SquidDirectiveKind.Access };
                    if (args.Length is < 2 or > 129 || args[0] is not ("allow" or "deny"))
                    { gaps.Add("unsupported_access"); break; }
                    var conditions = new List<SquidCondition>();
                    foreach (var token in args.Skip(1))
                    {
                        var negated = token.StartsWith('!');
                        var name = negated ? token[1..] : token;
                        if (!Identifier(name)) { gaps.Add("unsupported_access"); conditions.Clear(); break; }
                        var key = Group(name);
                        var builtin = name is "all" or "manager" ? name : null;
                        if (!definitions.ContainsKey(key) && builtin == null) gaps.Add("unresolved_acl");
                        conditions.Add(new(key, negated, builtin));
                    }
                    if (conditions.Count != 0) item = item with { Category = args[0], Conditions = conditions.ToArray() };
                    break;
                case "auth_param":
                    authParameters = true;
                    item = item with { Kind = SquidDirectiveKind.Authentication };
                    if (args is ["basic", "program", "/usr/lib/squid/basic_ncsa_auth", "/etc/squid/relaxkonos.passwd"]
                        && authentication == SquidAuthenticationSource.Undeclared)
                    {
                        authentication = SquidAuthenticationSource.NcsaFile;
                        item = item with { Category = "basic_ncsa" };
                    }
                    else if (args is ["basic", "realm" or "credentialsttl" or "casesensitive", _, ..])
                        item = item with { Category = "basic_option" };
                    else authentication = SquidAuthenticationSource.Unknown;
                    break;
                case "external_acl_type":
                    authentication = SquidAuthenticationSource.Unknown;
                    item = item with { Kind = SquidDirectiveKind.Authentication };
                    break;
                default:
                    gaps.Add("unclassified_directive");
                    break;
            }
            items.Add(item);
        }
        if (graph.Gaps.Count != 0 || (authParameters || requiresAuth) && authentication == SquidAuthenticationSource.Undeclared)
            authentication = SquidAuthenticationSource.Unknown;
        if (authentication == SquidAuthenticationSource.Unknown) gaps.Add("authentication_unknown");
        return new(items, authentication, gaps);
    }

    internal static int? LiteralPort(string value)
    {
        var colon = value.LastIndexOf(':');
        if (colon >= 0)
        {
            var host = value[..colon];
            if (host.Contains('%') || !IPAddress.TryParse(host, out var address) ||
                (address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]" : address.ToString()) != host)
                return null;
        }
        var literal = value[(colon + 1)..];
        return int.TryParse(literal, NumberStyles.None, CultureInfo.InvariantCulture, out var port) &&
            port is >= 1 and <= 65535 && literal == port.ToString(CultureInfo.InvariantCulture) ? port : null;
    }
}
