using System.Text;

namespace RelaxKonOS.Server.FileServices;

internal enum SambaLineKind { Trivia, Section, Assignment, Unknown }

// Offsets are bytes in the original file, including any UTF-8 signature. End is exclusive.
// For continued values the range also covers intervening line endings and indentation.
internal sealed record SambaLine(SambaLineKind Kind, int Start, int End, string Key, string Value,
    int ValueStart, int ValueEnd, bool Continued)
{
    internal string Parameter => Key.Replace(" ", "").Replace("\t", "").ToLowerInvariant();
}

internal sealed record SambaDocument(ReadOnlyMemory<byte> Original, IReadOnlyList<SambaLine> Lines)
{
    private static readonly UTF8Encoding Strict = new(false, true);

    internal static SambaDocument Parse(ReadOnlySpan<byte> input, CancellationToken ct)
    {
        if (input.Length > 16 * 1024 * 1024 || input.Contains((byte)0))
            throw new InvalidDataException("Invalid Samba source.");
        var bytes = input.ToArray();
        var offset = input.StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var lines = new List<SambaLine>();
        while (offset < bytes.Length)
        {
            ct.ThrowIfCancellationRequested();
            if (lines.Count >= 100_000) throw new InvalidDataException("Samba line limit exceeded.");
            var start = offset;
            var firstEnd = -1;
            var lastEnd = -1;
            var logical = new StringBuilder();
            var continued = false;
            var incomplete = false;
            while (true)
            {
                var lf = Array.IndexOf(bytes, (byte)'\n', offset);
                var end = lf < 0 ? bytes.Length : lf;
                if (lf >= 0 && end > offset && bytes[end - 1] == '\r') end--;
                if (end - start > 64 * 1024) throw new InvalidDataException("Samba logical line too long.");
                if (firstEnd < 0) firstEnd = end;
                lastEnd = end;
                var part = Strict.GetString(bytes, offset, end - offset);
                offset = lf < 0 ? bytes.Length : lf + 1;
                if (part.Contains('\r')) incomplete = true;
                var trimmed = part.TrimStart(' ', '\t');
                if (!continued && (trimmed.StartsWith('#') || trimmed.StartsWith(';')))
                {
                    logical.Append(part);
                    break;
                }
                if (!part.EndsWith('\\'))
                {
                    logical.Append(part);
                    break;
                }
                logical.Append(part.AsSpan(0, part.Length - 1));
                continued = true;
                if (offset == bytes.Length)
                {
                    incomplete = true;
                    break;
                }
            }

            var text = logical.ToString().Trim(' ', '\t');
            var kind = SambaLineKind.Unknown;
            var key = "";
            var value = "";
            var valueStart = -1;
            var valueEnd = -1;
            if (!incomplete)
            {
                if (text.Length == 0 || text[0] is '#' or ';') kind = SambaLineKind.Trivia;
                else if (text[0] == '[')
                {
                    if (!continued && text.EndsWith(']') && text.AsSpan(1, text.Length - 2).IndexOfAny('[', ']') < 0)
                    {
                        value = text[1..^1].Trim(' ', '\t');
                        if (value.Length != 0) kind = SambaLineKind.Section;
                    }
                }
                else
                {
                    var eq = Array.IndexOf(bytes, (byte)'=', start, firstEnd - start);
                    if (eq >= 0)
                    {
                        key = Strict.GetString(bytes, start, eq - start).Trim(' ', '\t');
                        if (key.Length != 0)
                        {
                            kind = SambaLineKind.Assignment;
                            value = text[(text.IndexOf('=') + 1)..].Trim(' ', '\t');
                            valueStart = eq + 1;
                            valueEnd = lastEnd;
                            while (valueStart < firstEnd && Space(bytes[valueStart])) valueStart++;
                            while (valueEnd > valueStart && Space(bytes[valueEnd - 1])) valueEnd--;
                        }
                    }
                }
            }
            lines.Add(new(kind, start, offset, key, value, valueStart, valueEnd, continued));
        }
        return new(bytes, lines);
    }

    private static bool Space(byte b) => b is (byte)' ' or (byte)'\t';
}
