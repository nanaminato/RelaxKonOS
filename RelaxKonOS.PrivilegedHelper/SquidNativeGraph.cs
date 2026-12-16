using System.Security.Cryptography;
using System.Text;

namespace RelaxKonOS.PrivilegedHelper;

// Implementations enforce the root boundary on opened handles. Match order is significant.
internal interface ISquidSource
{
    Task<SquidSourceFile> ReadAsync(string path, int remainingBytes, CancellationToken ct);
    Task<IReadOnlyList<string>> MatchAsync(string pattern, int remainingFiles, CancellationToken ct);
}

internal sealed record SquidSourceFile(string Identity, byte[] Bytes, string? Stamp = null)
{
    public override string ToString() => "Squid source";
}

internal sealed record SquidDeclaration(string Path, int Start, int Length, int Line, string Name,
    string[] Arguments, bool Continued, int ArgumentOffset)
{
    public override string ToString() => $"Squid declaration at line {Line}";
}

// Private evidence, never a wire contract. Original bytes include comments and line endings.
internal sealed class SquidNativeGraph
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly Dictionary<string, SquidSourceFile> files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> expansions = new(StringComparer.Ordinal);
    internal IReadOnlyDictionary<string, string[]> Expansions => expansions;
    private readonly List<SquidDeclaration> declarations = [];
    private readonly HashSet<string> gaps = new(StringComparer.Ordinal);
    private readonly HashSet<string> active = new(StringComparer.Ordinal);
    private int remainingPatterns = 128, remainingFiles = 128, remainingBytes = 4 * 1024 * 1024, remainingLines = 32768;
    internal IReadOnlyDictionary<string, SquidSourceFile> Sources => files;
    internal IReadOnlyList<SquidDeclaration> Declarations => declarations;
    internal IReadOnlySet<string> Gaps => gaps;
    internal string? Revision { get; private set; }

    internal static async Task<SquidNativeGraph> ObserveAsync(ISquidSource source, string entry, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var graph = new SquidNativeGraph();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            await graph.VisitAsync(source, entry, 0, hash, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            if (graph.gaps.Count == 0) graph.Revision = Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            graph.gaps.Add("timeout");
        }
        ct.ThrowIfCancellationRequested();
        return graph;
    }

    private static void Append(IncrementalHash hash, ReadOnlySpan<byte> data)
    {
        Span<byte> size = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
        hash.AppendData(size);
        hash.AppendData(data);
    }

    private const string Root = "/etc/squid/";
    internal static bool Safe(string path, bool pattern = false)
    {
        if (path.Length > 4096 || !path.StartsWith(Root, StringComparison.Ordinal)) return false;
        if (pattern && path.IndexOf('*') != path.LastIndexOf('*')) return false;
        var parts = path[Root.Length..].Split('/');
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i] is "" or "." or ".." || parts[i].Length > 255) return false;
            foreach (var c in parts[i])
                if (!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.') &&
                    !(pattern && i == parts.Length - 1 && c == '*')) return false;
        }
        return true;
    }

    private async Task VisitAsync(ISquidSource source, string path, int depth, IncrementalHash hash, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Safe(path)) { gaps.Add("outside_or_dynamic"); return; }
        if (depth > 12 || remainingFiles <= 0 || remainingBytes <= 0) { gaps.Add("limit"); return; }
        remainingFiles--;
        try
        {
            var file = await source.ReadAsync(path, remainingBytes, ct).WaitAsync(ct);
            if (file.Bytes.Length > remainingBytes) { gaps.Add("limit"); return; }
            remainingBytes -= file.Bytes.Length;
            if (string.IsNullOrWhiteSpace(file.Identity)) { gaps.Add("unknown_identity"); return; }
            if (!active.Add(file.Identity)) { gaps.Add("cycle"); return; }
            try
            {
                if (files.TryGetValue(path, out var seen) &&
                    (seen.Identity != file.Identity || seen.Stamp != file.Stamp || !seen.Bytes.AsSpan().SequenceEqual(file.Bytes)))
                { gaps.Add("changed"); return; }
                files[path] = file;
                Append(hash, "file"u8);
                Append(hash, Utf8.GetBytes(path));
                Append(hash, Utf8.GetBytes(file.Identity));
                Append(hash, Utf8.GetBytes(file.Stamp ?? ""));
                Append(hash, file.Bytes);
                foreach (var item in Parse(path, file.Bytes, ct))
                {
                    declarations.Add(item);
                    if (item.Name != "include") continue;
                    if (item.Arguments.Length == 0) { gaps.Add("missing_include"); continue; }
                    foreach (var pattern in item.Arguments)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!Safe(pattern, true)) { gaps.Add("outside_or_dynamic"); continue; }
                        if (remainingFiles <= 0) { gaps.Add("limit"); return; }
                        if (!pattern.Contains('*'))
                        {
                            await VisitAsync(source, pattern, depth + 1, hash, ct);
                            continue;
                        }
                        if (--remainingPatterns < 0) { gaps.Add("limit"); return; }
                        var matches = await source.MatchAsync(pattern, remainingFiles, ct).WaitAsync(ct);
                        if (matches.Count > remainingFiles) { gaps.Add("limit"); return; }
                        if (matches.Count == 0) gaps.Add("empty_match");
                        if (expansions.TryGetValue(pattern, out var prior) && !prior.SequenceEqual(matches))
                        { gaps.Add("changed"); continue; }
                        expansions[pattern] = matches.ToArray();
                        Append(hash, "matches"u8);
                        Append(hash, Utf8.GetBytes(pattern));
                        var directory = pattern[..(pattern.LastIndexOf('/') + 1)];
                        var expression = pattern[directory.Length..];
                        var unique = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var match in matches)
                        {
                            if (!Safe(match) || !match.StartsWith(directory, StringComparison.Ordinal) ||
                                match.LastIndexOf('/') != directory.Length - 1 ||
                                match[directory.Length] == '.' && expression[0] != '.' ||
                                !System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(expression,
                                    match.AsSpan(directory.Length), ignoreCase: false) || !unique.Add(match))
                            { gaps.Add("invalid_match"); continue; }
                            Append(hash, Utf8.GetBytes(match));
                            await VisitAsync(source, match, depth + 1, hash, ct);
                        }
                        Append(hash, "end_matches"u8);
                    }
                }
                Append(hash, "end_file"u8);
            }
            finally { active.Remove(file.Identity); }
        }
        catch (UnauthorizedAccessException) { gaps.Add("denied"); }
        catch (SquidSourceLimitException) { gaps.Add("limit"); }
        catch (IOException) { gaps.Add("unreadable"); }
        catch (DecoderFallbackException) { gaps.Add("encoding"); }
    }

    private IEnumerable<SquidDeclaration> Parse(string path, byte[] bytes, CancellationToken ct)
    {
        int cursor = 0, line = 0;
        while (cursor < bytes.Length)
        {
            int start = cursor, firstLine = line + 1;
            var logical = new StringBuilder();
            bool more;
            do
            {
                ct.ThrowIfCancellationRequested();
                if (--remainingLines < 0) { gaps.Add("limit"); yield break; }
                var end = Array.IndexOf(bytes, (byte)'\n', cursor);
                if (end < 0) end = bytes.Length;
                var length = end - cursor;
                if (length > 0 && bytes[end - 1] == '\r') length--;
                if (end - start > 65536) { gaps.Add("limit"); yield break; }
                var physical = Utf8.GetString(bytes, cursor, length);
                cursor = end == bytes.Length ? end : end + 1;
                line++;
                if (physical.Any(c => char.IsControl(c) && c != '\t') || physical.Contains('\uFEFF'))
                { gaps.Add("encoding"); yield break; }
                var comment = physical.IndexOf('#');
                if (comment >= 0) physical = physical[..comment];
                physical = physical.TrimEnd(' ', '\t');
                more = physical.EndsWith('\\');
                if (more && cursor == bytes.Length) { gaps.Add("continuation"); yield break; }
                if (more && (physical.Length < 2 || physical[^2] is not (' ' or '\t') || comment >= 0))
                    gaps.Add("continuation");
                logical.Append(more ? physical[..^1] : physical);
            } while (more);

            var content = logical.ToString();
            var tokens = content.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) continue;
            var name = tokens[0];
            if (name.Equals("include", StringComparison.OrdinalIgnoreCase) && name != "include")
                gaps.Add("unsupported_syntax");
            if (content.IndexOfAny(['"', '\'', '\\', '$', '\u0060']) >= 0 ||
                name is "if" or "else" or "endif" or "include_optional" ||
                name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            {
                gaps.Add("unsupported_syntax");
                yield return new(path, start, cursor - start, firstLine, "opaque", [], line != firstLine, -1);
                continue;
            }
            var offset = -1;
            if (line == firstLine && tokens.Length > 1)
            {
                var position = content.IndexOf(name, StringComparison.Ordinal) + name.Length;
                while (content[position] is ' ' or '\t') position++;
                offset = start + Utf8.GetByteCount(content.AsSpan(0, position));
            }
            yield return new(path, start, cursor - start, firstLine, name, tokens[1..], line != firstLine, offset);
        }
    }
}
