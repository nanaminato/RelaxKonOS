using System.Text;
using RelaxKonOS.ServerModule.Docker.Contracts;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace RelaxKonOS.Server.Docker;

// Admission only. Never merge or substitute Compose files here.
internal sealed record ComposeInputReport(string SourceRevision, IReadOnlyList<string> Issues)
{
    internal bool CanRender => Issues.Count == 0;
}

internal sealed class ComposeInputInspection
{
    private readonly SortedSet<string> issues = new(StringComparer.Ordinal);
    private readonly HashSet<string> variables = new(StringComparer.Ordinal);
    private readonly HashSet<string> profiles = new(StringComparer.Ordinal);
    private readonly HashSet<string> services = new(StringComparer.Ordinal);

    private ComposeInputInspection() { }

    internal static ComposeInputReport Inspect(ComposeSourceSnapshot snapshot, CancellationToken ct)
        => Inspect(snapshot, ct, out _);

    internal static ComposeInputReport Inspect(ComposeSourceSnapshot snapshot, CancellationToken ct,
        out IReadOnlySet<string> declaredServices)
    {
        var check = new ComposeInputInspection();
        declaredServices = check.services;
        try
        {
            foreach (var input in snapshot.Inputs.OrderByDescending(x => x.Environment))
            {
                ct.ThrowIfCancellationRequested();
                var text = new UTF8Encoding(false, true).GetString(input.Bytes.Span).Replace("\r\n", "\n");
                if (text.Contains('\0') || text.Contains('\r')) throw new InvalidDataException();
                if (input.Environment) check.EnvironmentFile(text);
                else check.Document(Parse(text, ct));
            }
            if (check.services.Count == 0) check.issues.Add("services_missing");
            if (snapshot.Profiles.Any(p => !check.profiles.Contains(p))) check.issues.Add("profile_unverified");
        }
        catch (Exception e) when (e is YamlException or InvalidDataException or ArgumentException or OverflowException)
        {
            check.issues.Add("compose_input_invalid");
        }
        ct.ThrowIfCancellationRequested();
        return new(snapshot.Revision, check.issues.ToArray());
    }

    private void EnvironmentFile(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
            var equals = line.IndexOf('=');
            if (equals <= 0 || !Variable(line[..equals]) || line[(equals + 1)..].Any(c =>
                char.IsControl(c) || char.IsWhiteSpace(c) || c is '$' or '\'' or '"' or '\\' or '#' or '\u0060'))
            {
                issues.Add("environment_syntax_unverified");
                continue;
            }
            var name = line[..equals];
            if (name.StartsWith("COMPOSE_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("DOCKER_", StringComparison.OrdinalIgnoreCase) ||
                name.ToUpperInvariant() is "HOME" or "USERPROFILE" or "TEMP" or "TMP" or "TMPDIR" or "SYSTEMROOT" or "PWD")
                issues.Add("environment_control_reserved");
            if (!variables.Add(name)) issues.Add("environment_ambiguous");
        }
    }

    private void Document(YamlNode root)
    {
        foreach (var (key, value) in Map(root))
        {
            switch (key)
            {
                case "services":
                    foreach (var (service, spec) in Map(value))
                    {
                        if (!Identifier(service)) issues.Add("service_identity_unverified");
                        Service(spec);
                        services.Add(service);
                    }
                    break;
                case "volumes" or "networks":
                    foreach (var (name, options) in Map(value))
                    {
                        if (!Identifier(name) ||
                            !(options is YamlMappingNode { Children.Count: 0 } || options is YamlScalarNode { Value: "" or null }))
                            issues.Add("resource_ownership_unverified");
                    }
                    break;
                case "include" or "secrets" or "configs": issues.Add("external_input_unverified"); break;
                default: issues.Add("unsupported_topology"); break;
            }
        }
    }

    private void Service(YamlNode node)
    {
        foreach (var (key, value) in Map(node))
        {
            switch (key)
            {
                case "build": issues.Add("build_context_unverified"); break;
                case "env_file" or "extends" or "secrets" or "configs" or "label_file":
                    issues.Add("external_input_unverified"); break;
                case "profiles":
                    foreach (var p in Sequence(value))
                        if (Identifier(p)) profiles.Add(p); else issues.Add("profile_unverified");
                    break;
                case "image":
                    if (!DockerImageReference.IsValid(Text(value))) issues.Add("image_unverified");
                    break;
                case "environment":
                    if (value is YamlSequenceNode)
                    {
                        foreach (var item in Sequence(value))
                        {
                            int split = item.IndexOf('=');
                            if (split < 1 || !Variable(item[..split])) issues.Add("ambient_environment");
                            else References(item[(split + 1)..]);
                        }
                    }
                    else
                    {
                        foreach (var (name, raw) in Map(value))
                        {
                            if (!Variable(name) || raw is YamlScalarNode { Style: ScalarStyle.Plain } plain &&
                                (string.IsNullOrEmpty(plain.Value) || plain.Value == "~" ||
                                 plain.Value.Equals("null", StringComparison.OrdinalIgnoreCase)))
                                issues.Add("ambient_environment");
                            else References(Text(raw));
                        }
                    }
                    break;
                case "ports":
                    if (Sequence(value).Any(p => p.Contains('$'))) issues.Add("port_unverified");
                    break;
                case "volumes":
                    foreach (var mount in Sequence(value))
                    {
                        var parts = mount.Split(':');
                        if (parts.Length is < 2 or > 3 || !Identifier(parts[0]) ||
                            !parts[1].StartsWith('/') || parts[1].Contains('$') ||
                            parts.Length == 3 && parts[2] is not ("ro" or "rw"))
                            issues.Add("mount_unverified");
                    }
                    break;
                case "networks":
                    if (Sequence(value).Any(n => !Identifier(n))) issues.Add("network_unverified");
                    break;
                default: issues.Add("unsupported_service_option"); break;
            }
        }
    }

    private void References(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '$') continue;
            var end = value.IndexOf('}', i);
            if (end < i + 3 || value[i + 1] != '{' || !Variable(value[(i + 2)..end]))
            {
                issues.Add("interpolation_unverified");
                return;
            }
            if (!variables.Contains(value[(i + 2)..end])) issues.Add("variable_missing");
            i = end;
        }
    }

    private static bool Identifier(string s) => s.Length is > 0 and <= 128 && char.IsAsciiLetterOrDigit(s[0])
        && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && !DockerStackValidation.IsApplicationResourceName(s);
    private static bool Variable(string s) => s.Length is > 0 and <= 256 && !char.IsAsciiDigit(s[0])
        && s.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static YamlNode Parse(string text, CancellationToken ct)
    {
        var parser = new Parser(new StringReader(text));
        int depth = 0, events = 0;
        while (parser.MoveNext())
        {
            ct.ThrowIfCancellationRequested();
            if (++events > 32000 || parser.Current is AnchorAlias ||
                parser.Current is NodeEvent n && (!n.Anchor.IsEmpty || !n.Tag.IsEmpty)) throw new InvalidDataException();
            if (parser.Current is MappingStart or SequenceStart && ++depth > 32) throw new InvalidDataException();
            if (parser.Current is MappingEnd or SequenceEnd) depth--;
        }
        var yaml = new YamlStream();
        yaml.Load(new StringReader(text));
        return yaml.Documents.Count == 1 ? yaml.Documents[0].RootNode : throw new InvalidDataException();
    }

    private static IEnumerable<(string, YamlNode)> Map(YamlNode node) => node is YamlMappingNode map
        ? map.Children.Select(e => (Text(e.Key), e.Value)) : throw new InvalidDataException();
    private static IEnumerable<string> Sequence(YamlNode node) => node is YamlSequenceNode seq
        ? seq.Children.Select(Text) : throw new InvalidDataException();
    private static string Text(YamlNode node) => node is YamlScalarNode { Value: { } text } &&
        text.Length <= 8192 && !text.Any(char.IsControl) ? text : throw new InvalidDataException();
}
