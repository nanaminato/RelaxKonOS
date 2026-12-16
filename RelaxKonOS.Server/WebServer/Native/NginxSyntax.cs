using System.Text;

namespace RelaxKonOS.Server.WebServer.Native;

// Offsets are UTF-8 byte offsets, including any quoting. Trivia lives in the gaps of Source.
// Decoded values are for inspection only. Never render the tree back into a configuration.
internal sealed record NginxWord(int Start, int End, string Value, bool Quoted, bool Escaped)
{
    internal bool IsLiteral => !Escaped && !Value.Contains('$');
}

internal sealed record NginxDirective(NginxWord Name, IReadOnlyList<NginxWord> Arguments,
    int Delimiter, int End, IReadOnlyList<NginxDirective>? Block);

internal sealed record NginxSyntax(ReadOnlyMemory<byte> Source, IReadOnlyList<NginxDirective> Directives)
{
    internal static NginxSyntax Parse(ReadOnlyMemory<byte> source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (source.Length > 16 * 1024 * 1024 || source.Span.Contains((byte)0))
            throw new InvalidDataException("nginx.syntax_input");
        try
        {
            var utf8 = new UTF8Encoding(false, true);
            _ = utf8.GetCharCount(source.Span);
            var reader = new Reader(source, utf8, ct);
            return new(source, reader.ReadBlock(0));
        }
        catch (DecoderFallbackException) { throw new InvalidDataException("nginx.syntax_encoding"); }
    }

    private sealed class Reader(ReadOnlyMemory<byte> source, Encoding encoding, CancellationToken ct)
    {
        private int _at;
        private int _words;
        private char Current => _at == source.Length ? '\0' : (char)source.Span[_at];
        private void Advance()
        {
            if ((++_at & 4095) == 0) ct.ThrowIfCancellationRequested();
        }
        private static bool Space(char c) => c is ' ' or '\t' or '\r' or '\n';
        private void SkipTrivia()
        {
            while (true)
            {
                while (Space(Current)) Advance();
                if (Current != '#') return;
                while (Current is not ('\n' or '\0')) Advance();
            }
        }

        internal IReadOnlyList<NginxDirective> ReadBlock(int depth)
        {
            if (depth > 64) throw new InvalidDataException("nginx.syntax_depth");
            List<NginxDirective> directives = [];
            while (true)
            {
                SkipTrivia();
                if (Current == '\0' && depth == 0) return directives;
                if (Current == '}' && depth > 0)
                {
                    Advance();
                    return directives;
                }
                var name = Word();
                if (name.Value.Length == 0) throw new InvalidDataException("nginx.syntax_name");
                List<NginxWord> args = [];
                SkipTrivia();
                while (Current is not (';' or '{'))
                {
                    args.Add(Word());
                    SkipTrivia();
                }
                var delimiter = _at;
                var nested = Current == '{';
                Advance();
                var children = nested ? ReadBlock(depth + 1) : null;
                directives.Add(new(name, args, delimiter, _at, children));
            }
        }

        private NginxWord Word()
        {
            if (++_words > 131072) throw new InvalidDataException("nginx.syntax_budget");
            if (Current is '\0' or ';' or '{' or '}') throw new InvalidDataException("nginx.syntax_delimiter");
            var start = _at;
            var quote = Current is '\'' or '"' ? Current : '\0';
            if (quote != '\0') Advance();
            var segment = _at;
            StringBuilder? value = null;
            string Segment() => encoding.GetString(source.Span[segment.._at]);
            while (true)
            {
                var c = Current;
                if (_at - start > 65536) throw new InvalidDataException("nginx.syntax_word");
                if (c == '\0') throw new InvalidDataException("nginx.syntax_eof");
                if (quote == '\0' ? Space(c) || c is ';' or '{' : c == quote)
                {
                    var decoded = value == null ? Segment() : value.Append(Segment()).ToString();
                    if (quote != '\0')
                    {
                        Advance();
                        if (!Space(Current) && Current is not (';' or '{' or ')'))
                            throw new InvalidDataException("nginx.syntax_quote");
                    }
                    return new(start, _at, decoded, quote != '\0', value != null);
                }
                if (c == '\\')
                {
                    value ??= new StringBuilder();
                    value.Append(Segment());
                    Advance();
                    if (Current == '\0') throw new InvalidDataException("nginx.syntax_escape");
                    if (Current is not ('\\' or '\'' or '"' or 't' or 'r' or 'n')) value.Append('\\');
                    value.Append(Current switch { 't' => '\t', 'r' => '\r', 'n' => '\n', _ => Current });
                    Advance();
                    segment = _at;
                    continue;
                }
                Advance();
                if (quote == '\0' && c == '$' && Current == '{') Advance();
            }
        }
    }
}
