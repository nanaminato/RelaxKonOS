using System.Globalization;
using System.Text;

namespace RelaxKonOS.Server.WebServer.Native;

// Trusted, in-memory edit primitive. The caller resolves references, authorizes the physical
// file, checks all consumers and supplies root paths only from a server-owned directory grant.
internal sealed record NginxReplacement(NginxWord Word, string Value);
internal sealed record NginxDocumentPatch(NginxOrigin Origin, ReadOnlyMemory<byte> Candidate, NginxSyntax Parsed)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private static string Literal(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))
            || value.IndexOfAny(['"', '\'', ';', '#', '{', '}', '$', '\\']) >= 0)
            throw new InvalidDataException("nginx.invalid_literal");
        return value;
    }

    internal static string Domain(string value) =>
        NginxFieldValidation.IsValidServerName(Literal(value)) ? value : throw new InvalidDataException("nginx.invalid_name");

    internal static string Port(int value) => value is >= 1 and <= 65535
        ? value.ToString(CultureInfo.InvariantCulture) : throw new InvalidDataException("nginx.invalid_port");

    internal static NginxReplacement ChangePort(NginxWord listener, int port)
    {
        if (!NginxListener.TryListenPort(listener.Value, out _)) throw new InvalidDataException("nginx.complex_listen");
        return new(listener, listener.Value[..(listener.Value.LastIndexOf(':') + 1)] + Port(port));
    }

    internal static string Root(string authorized)
    {
        if (!NginxFieldValidation.TryNormalizeRootPath(authorized, out var path, requireAccessibleDirectory: true)
            || path == null || Path.GetDirectoryName(path) == null || path != authorized)
            throw new InvalidDataException("nginx.invalid_root");
        return Literal(path.Replace(Path.DirectorySeparatorChar, '/'));
    }

    internal static string Upstream(string value)
    {
        if (!NginxFieldValidation.TryNormalizeUpstream(Literal(value), out _)
            || value.Contains('?') || value.Contains('@')) throw new InvalidDataException("nginx.invalid_proxy");
        return value; // Preserve the trailing slash: proxy_pass URI semantics depend on it.
    }

    internal static NginxDocumentPatch Update(NginxHttpSite site, IReadOnlyList<NginxReplacement> replacements,
        CancellationToken ct)
    {
        if (site.ReadOnlyReasons.Count != 0 || replacements.Count is 0 or > 64)
            throw new InvalidDataException("nginx.readonly");
        var allowed = new HashSet<NginxWord>(ReferenceEqualityComparer.Instance);
        foreach (var field in site.Names.Concat(site.Roots))
            foreach (var word in field.Directive.Arguments) allowed.Add(word);
        foreach (var listener in site.Listeners) allowed.Add(listener.Directive.Arguments[0]);
        foreach (var location in site.Locations)
            if (location.Directive.Arguments is [var route] && NginxFieldValidation.IsValidRoutePath(route.Value)
                && location.Children is [{ Directive.Name.Value: "proxy_pass", Directive.Arguments: [var destination] }])
                allowed.Add(destination);

        var source = site.Block.Origin.Syntax.Source;
        var edits = new List<(int Start, int End, string Replacement)>();
        foreach (var change in replacements)
        {
            var word = change.Word;
            if (!allowed.Remove(word) || !word.IsLiteral || word.Start <= site.Block.Directive.Delimiter
                || word.End >= site.Block.Directive.End) throw new InvalidDataException("nginx.invalid_field");
            if (site.Listeners.Any(n => ReferenceEquals(n.Directive.Arguments[0], word))
                && (!NginxListener.TryListenPort(change.Value, out var port) || ChangePort(word, port).Value != change.Value))
                throw new InvalidDataException("nginx.invalid_listener");
            var value = Literal(change.Value);
            if (word.Quoted)
            {
                var delimiter = (char)source.Span[word.Start];
                value = delimiter + value + delimiter;
            }
            edits.Add((word.Start, word.End, value));
        }
        return Replace(site.Block.Origin, edits, ct);
    }

    // Keep TLS tokens out of the generic field editor. Both paths come from
    // the same privileged grant and are exchanged in one configuration image.
    internal static (NginxDocumentPatch Patch, int First, int Last) SwitchCertificate(
        NginxHttpSite site, NginxCertificateSwitch pair, CancellationToken ct)
    {
        if (!site.ExplicitTls || site.ReadOnlyReasons.Count != 0) throw new UnauthorizedAccessException();
        (int Start, int End, string Text) Edit(string name, string before, string after)
        {
            var nodes = site.Block.Children!.Where(n => n.Directive.Name.Value == name).ToArray();
            if (nodes is not [var node] || node.Origin != site.Block.Origin ||
                node.Directive.Arguments is not [{ IsLiteral: true } word] || word.Value != before ||
                word.Start <= site.Block.Directive.Delimiter || word.End >= site.Block.Directive.End)
                throw new UnauthorizedAccessException();
            var value = Literal(after);
            if (word.Quoted)
            {
                var quote = (char)node.Origin.Syntax.Source.Span[word.Start];
                value = quote + value + quote;
            }
            return (word.Start, word.End, value);
        }
        var chain = Edit("ssl_certificate", pair.OriginalChain, pair.ReplacementChain);
        var key = Edit("ssl_certificate_key", pair.OriginalKey, pair.ReplacementKey);
        return (Replace(site.Block.Origin, [chain, key], ct), Math.Min(chain.Start, key.Start), Math.Max(chain.End, key.End));
    }

    internal static NginxDocumentPatch Delete(NginxHttpSite site, CancellationToken ct)
    {
        if (site.ReadOnlyReasons.Count != 0) throw new InvalidDataException("nginx.readonly");
        var directive = site.Block.Directive;
        return Replace(site.Block.Origin, [(directive.Name.Start, directive.End, "")], ct);
    }

    internal static NginxDocumentPatch Create(NginxNode http, string domain, int port, string authorizedRoot, CancellationToken ct)
    {
        if (http.Directive.Name.Value != "http" || http.Children == null || http.Directive.Arguments.Count != 0)
            throw new InvalidDataException("nginx.invalid_target");
        var insertion = http.Directive.End - 1;
        var eol = http.Origin.Syntax.Source.Span.IndexOf("\r\n"u8) >= 0 ? "\r\n" : "\n";
        var text = string.Join(eol, "", "    server {", $"        listen {Port(port)};",
            $"        server_name {Domain(domain)};", $"        root {Root(authorizedRoot)};", "    }", "");
        return Replace(http.Origin, [(insertion, insertion, text)], ct);
    }

    private static NginxDocumentPatch Replace(NginxOrigin origin,
        List<(int Start, int End, string Replacement)> edits, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Splice immutable source ranges in one pass. No later offset depends on replacement length.
        var source = origin.Syntax.Source.Span;
        var position = 0;
        using var output = new MemoryStream();
        foreach (var edit in edits.OrderBy(e => e.Start))
        {
            if (edit.Start < position || edit.End < edit.Start || edit.End > source.Length)
                throw new InvalidDataException("nginx.overlap");
            output.Write(source[position..edit.Start]);
            output.Write(Utf8.GetBytes(edit.Replacement));
            position = edit.End;
        }
        output.Write(source[position..]);
        var bytes = output.ToArray();
        if (source.SequenceEqual(bytes)) throw new InvalidDataException("nginx.unchanged");
        return new(origin, bytes, NginxSyntax.Parse(bytes, ct));
    }
}
